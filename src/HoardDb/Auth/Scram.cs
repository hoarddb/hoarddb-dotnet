// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Boeger IT Sh.p.k
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HoardDb.Auth;

/// <summary>Argon2id work factors of one credential.</summary>
internal readonly record struct ScramParameters(int Iterations, int MemoryKib, int Parallelism);

/// <summary>The keys one derivation yields.</summary>
internal sealed record ScramKeys(byte[] SaltedPassword, byte[] ClientKey, byte[] StoredKey, byte[] ServerKey);

/// <summary>A server-first message that passed every client-side check.</summary>
internal sealed record ServerFirst(string CombinedNonce, byte[] Salt, ScramParameters Parameters);

/// <summary>
/// The scram-argon2id arithmetic and message grammar of the login (GAP-50 sections 2, 4.2 and
/// 6.1). RFC 5802's SCRAM with Argon2id in place of PBKDF2, and two extra server-first
/// attributes: <c>k</c> (memory KiB) and <c>l</c> (lanes).
/// </summary>
internal static class Scram
{
    internal const int MinMemoryKib = 65536;
    internal const int MaxMemoryKib = 131072;
    internal const int MinIterations = 3;
    internal const int MaxIterations = 6;
    internal const int MinParallelism = 1;
    internal const int MaxParallelism = 16;
    internal const int MinSaltLength = 16;
    internal const int MaxSaltLength = 64;

    private const int KeyLength = 32;
    private const int MinServerNonceLength = 24;
    private const int MaxUserBytes = 1021;
    private const string ClientKeyLabel = "Client Key";
    private const string ServerKeyLabel = "Server Key";
    private const string GsHeader = "n,,";
    private const string ChannelBindingAttribute = "c=biws";

    /// <summary>
    /// The window a client derives inside: a hostile node must not be able to make a client
    /// allocate gigabytes or spin for minutes. Null when the parameters are inside it.
    /// </summary>
    internal static string? WindowViolation(ScramParameters parameters, int saltLength)
    {
        if (parameters.MemoryKib < MinMemoryKib || parameters.MemoryKib > MaxMemoryKib)
        {
            return $"its memory cost is {parameters.MemoryKib} KiB and a cluster accepts {MinMemoryKib} to {MaxMemoryKib} KiB";
        }

        if (parameters.Iterations < MinIterations || parameters.Iterations > MaxIterations)
        {
            return $"it takes {parameters.Iterations} iterations and a cluster accepts {MinIterations} to {MaxIterations}";
        }

        if (parameters.Parallelism < MinParallelism || parameters.Parallelism > MaxParallelism)
        {
            return $"its parallelism is {parameters.Parallelism} and a cluster accepts {MinParallelism} to {MaxParallelism}";
        }

        if (saltLength < MinSaltLength || saltLength > MaxSaltLength)
        {
            return $"its salt is {saltLength} bytes and a cluster accepts {MinSaltLength} to {MaxSaltLength}";
        }

        return null;
    }

    /// <summary>Derives the keys of <paramref name="password"/> (UTF-8 as given, no SASLprep).</summary>
    internal static ScramKeys Derive(byte[] password, byte[] salt, ScramParameters parameters) =>
        KeysFromSaltedPassword(Argon2id.Derive(
            password, salt, parameters.Iterations, parameters.MemoryKib, parameters.Parallelism, KeyLength));

    /// <summary>The keys that follow a SaltedPassword; RFC 7677's vector enters here with PBKDF2's output.</summary>
    internal static ScramKeys KeysFromSaltedPassword(byte[] saltedPassword)
    {
        byte[] clientKey = HMACSHA256.HashData(saltedPassword, Encoding.ASCII.GetBytes(ClientKeyLabel));
        byte[] storedKey = SHA256.HashData(clientKey);
        byte[] serverKey = HMACSHA256.HashData(saltedPassword, Encoding.ASCII.GetBytes(ServerKeyLabel));
        return new ScramKeys(saltedPassword, clientKey, storedKey, serverKey);
    }

    /// <summary>The username as RFC 5802 spells it: <c>=</c> as <c>=3D</c>, <c>,</c> as <c>=2C</c>, upper-case hex only.</summary>
    internal static string SaslName(string user)
    {
        if (user.Length == 0 || Encoding.UTF8.GetByteCount(user) > MaxUserBytes || user.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The user name must be 1 to {MaxUserBytes} bytes of UTF-8 with no control character. Fix: pass the name the account was created with.",
                nameof(user));
        }

        return user.Replace("=", "=3D", StringComparison.Ordinal).Replace(",", "=2C", StringComparison.Ordinal);
    }

    /// <summary>The client-first message without its GS2 header: the part AuthMessage holds.</summary>
    internal static string ClientFirstBare(string user, string clientNonce) => $"n={SaslName(user)},r={clientNonce}";

    /// <summary>The first message of the login: no channel binding, no authzid.</summary>
    internal static string ClientFirst(string user, string clientNonce) => GsHeader + ClientFirstBare(user, clientNonce);

    /// <summary>
    /// Checks a server-first message before the client derives or answers (GAP-50 section 4.2):
    /// attributes exactly <c>r, s, i, k, l</c> in that order, the combined nonce starts with
    /// <paramref name="clientNonce"/> and adds a server nonce of at least 24 characters, a
    /// canonical salt, and parameters and salt length inside the window.
    /// </summary>
    /// <exception cref="InvalidDataException">The message breaks a rule; the text names the rule.</exception>
    internal static ServerFirst ParseServerFirst(string serverFirst, string clientNonce)
    {
        string[] attributes = serverFirst.Split(',');
        if (attributes.Length != 5
            || !attributes[0].StartsWith("r=", StringComparison.Ordinal)
            || !attributes[1].StartsWith("s=", StringComparison.Ordinal)
            || !attributes[2].StartsWith("i=", StringComparison.Ordinal)
            || !attributes[3].StartsWith("k=", StringComparison.Ordinal)
            || !attributes[4].StartsWith("l=", StringComparison.Ordinal))
        {
            throw Refused("the server-first message must hold exactly r, s, i, k, l in that order");
        }

        string combinedNonce = attributes[0][2..];
        if (!combinedNonce.StartsWith(clientNonce, StringComparison.Ordinal))
        {
            throw Refused("the server's nonce does not start with the one this client sent");
        }

        if (combinedNonce.Length - clientNonce.Length < MinServerNonceLength)
        {
            throw Refused($"the server added fewer than {MinServerNonceLength} nonce characters of its own");
        }

        if (combinedNonce.Any(character => character < '!' || character > '~'))
        {
            throw Refused("the server's nonce holds a character that is not printable ASCII");
        }

        byte[] salt = DecodeCanonicalBase64(attributes[1][2..])
            ?? throw Refused("the salt is not canonical base64");
        var parameters = new ScramParameters(
            ParseCount(attributes[2][2..], "i"), ParseCount(attributes[3][2..], "k"), ParseCount(attributes[4][2..], "l"));
        string? violation = WindowViolation(parameters, salt.Length);
        if (violation is not null)
        {
            throw Refused($"the server asked for a derivation outside the accepted window: {violation}");
        }

        return new ServerFirst(combinedNonce, salt, parameters);
    }

    /// <summary>AuthMessage: client-first-bare, server-first and the client-final without its proof, comma-joined.</summary>
    internal static string AuthMessage(string clientFirstBare, string serverFirst, string combinedNonce) =>
        $"{clientFirstBare},{serverFirst},{ChannelBindingAttribute},r={combinedNonce}";

    /// <summary>ClientProof = ClientKey XOR HMAC-SHA256(StoredKey, AuthMessage).</summary>
    internal static byte[] ClientProof(byte[] clientKey, byte[] storedKey, string authMessage) =>
        Xor(clientKey, HMACSHA256.HashData(storedKey, Encoding.UTF8.GetBytes(authMessage)));

    /// <summary>The client-final message.</summary>
    internal static string ClientFinal(string combinedNonce, byte[] clientProof) =>
        $"{ChannelBindingAttribute},r={combinedNonce},p={Convert.ToBase64String(clientProof)}";

    /// <summary>ServerSignature = HMAC-SHA256(ServerKey, AuthMessage).</summary>
    internal static byte[] ServerSignature(byte[] serverKey, string authMessage) =>
        HMACSHA256.HashData(serverKey, Encoding.UTF8.GetBytes(authMessage));

    /// <summary>
    /// True only for <c>v=&lt;canonical base64 of 32 bytes&gt;</c> equal to the signature this
    /// client computes; compared in constant time. Anything else, including a server error
    /// attribute, is false.
    /// </summary>
    internal static bool CheckServerFinal(string serverFinal, byte[] serverKey, string authMessage)
    {
        if (!serverFinal.StartsWith("v=", StringComparison.Ordinal))
        {
            return false;
        }

        byte[]? received = DecodeCanonicalBase64(serverFinal[2..]);
        return received is { Length: KeyLength }
            && CryptographicOperations.FixedTimeEquals(received, ServerSignature(serverKey, authMessage));
    }

    /// <summary>
    /// The mask the server XORs over a stored key: HMAC-SHA256(pepperKey, label || 0x00 ||
    /// maskNonce || salt). The driver never masks; the vectors pin the arithmetic so the three
    /// implementations stay equal.
    /// </summary>
    internal static byte[] Mask(string label, byte[] pepperKey, byte[] maskNonce, byte[] salt)
    {
        byte[] labelBytes = Encoding.ASCII.GetBytes(label);
        byte[] input = new byte[labelBytes.Length + 1 + maskNonce.Length + salt.Length];
        labelBytes.CopyTo(input, 0);
        // input[labelBytes.Length] stays 0x00: the label holds none, so the input encodes injectively.
        maskNonce.CopyTo(input, labelBytes.Length + 1);
        salt.CopyTo(input, labelBytes.Length + 1 + maskNonce.Length);
        return HMACSHA256.HashData(pepperKey, input);
    }

    /// <summary>The byte-wise XOR of two equal-length arrays.</summary>
    internal static byte[] Xor(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
        {
            throw new ArgumentException(
                $"XOR needs equal lengths and got {left.Length} and {right.Length}. Fix: both operands are 32-byte keys or digests.");
        }

        byte[] combined = new byte[left.Length];
        for (int position = 0; position < combined.Length; position++)
        {
            combined[position] = (byte)(left[position] ^ right[position]);
        }

        return combined;
    }

    private static InvalidDataException Refused(string rule) => new(
        $"The login exchange was refused by this client: {rule}. Fix: connect to a hoardDB node of this version; a server that answers like this is not one.");

    // One value has one text: a decoder that tolerates whitespace or missing padding would let two
    // texts mean the same salt, so the decode is accepted only if it re-encodes to the input.
    private static byte[]? DecodeCanonicalBase64(string text)
    {
        byte[] buffer = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, buffer, out int written))
        {
            return null;
        }

        byte[] decoded = buffer[..written];
        return string.Equals(Convert.ToBase64String(decoded), text, StringComparison.Ordinal) ? decoded : null;
    }

    private static int ParseCount(string text, string attribute)
    {
        bool plainDecimal = text.Length is >= 1 and <= 9
            && text.All(char.IsAsciiDigit)
            && (text.Length == 1 || text[0] != '0');
        if (!plainDecimal)
        {
            throw Refused($"attribute {attribute} is not a plain decimal number");
        }

        return int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}

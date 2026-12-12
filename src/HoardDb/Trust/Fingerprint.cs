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

using System.Security.Cryptography;
using System.Text;

namespace HoardDb.Trust;

/// <summary>
/// The one fingerprint format a hoardDB node prints at start-up and every client compares:
/// <c>SHA256:</c> followed by the 64 lowercase hex characters of SHA-256 over the raw 32-byte ed25519
/// public key. Not over the certificate's DER, and not over the SubjectPublicKeyInfo structure that
/// wraps the key: over the key bytes alone (clients/handbook/trust.md section 2).
/// </summary>
/// <remarks>
/// One format exists on purpose. A comparison that mixed formats would fail every join, and a loose
/// normalisation (suffix matching, say) would accept an unrelated key. The corpus in
/// <c>trust-vectors/v1.json</c> names two keys with their fingerprints, and this class must produce
/// the identical string for the identical key.
/// </remarks>
public static class Fingerprint
{
    /// <summary>The prefix of the canonical form, <c>SHA256:</c>.</summary>
    public const string Prefix = "SHA256:";

    /// <summary>The size in bytes of the ed25519 public key a fingerprint is computed over.</summary>
    public const int PublicKeySize = 32;

    private const int HexDigits = PublicKeySize * 2;

    /// <summary>The canonical fingerprint of the ed25519 public key <paramref name="publicKey"/>.</summary>
    /// <param name="publicKey">The raw 32 key bytes: the last 32 bytes of the key's SubjectPublicKeyInfo, or the key the leaf certificate carries.</param>
    /// <returns><c>SHA256:</c> plus 64 lowercase hex characters.</returns>
    /// <exception cref="ArgumentException">The key is not 32 bytes; the message names the length it found.</exception>
    public static string Of(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != PublicKeySize)
        {
            throw new ArgumentException(
                $"An ed25519 public key is {PublicKeySize} bytes; this one is {publicKey.Length}. Fix: pass the raw key bytes (the last {PublicKeySize} bytes of the key's SubjectPublicKeyInfo), not the certificate's DER.",
                nameof(publicKey));
        }

        Span<byte> digest = stackalloc byte[PublicKeySize];
        SHA256.HashData(publicKey, digest);
        return Prefix + Convert.ToHexStringLower(digest);
    }

    /// <summary>Canonicalises the fingerprint text <paramref name="text"/>, the form a pin is compared in.</summary>
    /// <param name="text">A fingerprint as a person typed it or a server printed it. The prefix and the hex digits are accepted in either case.</param>
    /// <returns><c>SHA256:</c> plus the 64 hex characters in lower case.</returns>
    /// <exception cref="FormatException">
    /// The text is not exactly one <c>SHA256:</c> prefix and 64 hex digits. The message names the expected
    /// shape and says that the server prints the fingerprint at start-up.
    /// </exception>
    public static string Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        int colon = trimmed.IndexOf(':');
        if (colon < 0 || !trimmed[..colon].Equals("SHA256", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException(
                $"Fingerprint \"{text}\" is not in the expected SHA256:<64 hex characters> form. Fix: copy the fingerprint the server printed at start-up, which begins with \"SHA256:\".");
        }

        string hexPart = trimmed[(colon + 1)..].Trim();
        if (hexPart.Length != HexDigits)
        {
            throw new FormatException(
                $"Fingerprint \"{text}\" has {hexPart.Length} hex characters after the prefix, want {HexDigits} (SHA256:<64 hex characters>). Fix: copy the whole fingerprint the server printed at start-up.");
        }

        foreach (char digit in hexPart)
        {
            if (!char.IsAsciiHexDigit(digit))
            {
                throw new FormatException(
                    $"Fingerprint \"{text}\" has \"{digit}\", which is not a hex digit. Fix: use only 0-9 and a-f in the part after \"SHA256:\".");
            }
        }

        return Prefix + hexPart.ToLowerInvariant();
    }

    /// <summary>Whether the pin <paramref name="pin"/> names the key <paramref name="publicKey"/>.</summary>
    /// <param name="pin">A fingerprint in any accepted spelling; it is canonicalised first.</param>
    /// <param name="publicKey">The raw 32 key bytes the server presented.</param>
    /// <returns><see langword="true"/> when the two fingerprints are equal, compared in constant time.</returns>
    /// <exception cref="FormatException">The pin is not in the one accepted form; the message names the expected shape.</exception>
    public static bool Matches(string pin, ReadOnlySpan<byte> publicKey)
    {
        string presented = Of(publicKey);
        byte[] pinnedBytes = Encoding.ASCII.GetBytes(Parse(pin));
        byte[] presentedBytes = Encoding.ASCII.GetBytes(presented);
        return CryptographicOperations.FixedTimeEquals(pinnedBytes, presentedBytes);
    }
}

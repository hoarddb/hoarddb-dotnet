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

using System.Security.Cryptography.X509Certificates;

namespace HoardDb.Trust;

/// <summary>
/// The decision whether a server's key is the intended one, made inside the TLS handshake before
/// anything is sent. The order is: pins first, then the
/// known-servers file, then <see cref="HoardDbOptions.Insecure"/>; nothing set is refused. A
/// mismatch is final: there is no prompt and no re-trust.
/// </summary>
internal sealed class TrustPolicy
{
    private const string Ed25519Oid = "1.3.101.112";

    private readonly IReadOnlyList<string> pins;
    private readonly string? knownServersPath;
    private readonly bool insecure;
    private int noticeWritten;

    private TrustPolicy(IReadOnlyList<string> pins, string? knownServersPath, bool insecure)
    {
        this.pins = pins;
        this.knownServersPath = knownServersPath;
        this.insecure = insecure;
    }

    /// <summary>Reads the trust options of <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A fingerprint option is not in the SHA256:&lt;64 hex&gt; form; the message names the option and the form.</exception>
    /// <exception cref="TrustException">No trust option is set.</exception>
    internal static TrustPolicy From(HoardDbOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var pins = new List<string>();
        AddPin(pins, nameof(HoardDbOptions.Fingerprint), options.Fingerprint);
        for (int index = 0; index < options.Fingerprints.Count; index++)
        {
            AddPin(pins, $"{nameof(HoardDbOptions.Fingerprints)}[{index}]", options.Fingerprints[index]);
        }

        if (pins.Count > 0)
        {
            return new TrustPolicy(pins, null, insecure: false);
        }

        if (options.KnownServers.Length > 0)
        {
            // KnownServers overrides Insecure: a file a caller named is a stricter ask than "anything".
            return new TrustPolicy(pins, options.KnownServers, insecure: false);
        }

        if (options.Insecure)
        {
            return new TrustPolicy(pins, null, insecure: true);
        }

        throw new TrustException(
            TrustFailure.NoPolicy,
            $"No trust option set for {options.Address}. Set Fingerprint to the key the server printed at start, or KnownServers, or Insecure for a local node.");
    }

    /// <summary>Checks the certificate a server presented.</summary>
    /// <exception cref="TrustException">The certificate is refused; the message names the key and the option that fixes it.</exception>
    internal void Verify(string address, X509Certificate2 leaf)
    {
        ArgumentNullException.ThrowIfNull(leaf);
        if (leaf.PublicKey.Oid.Value != Ed25519Oid)
        {
            throw Unsupported(address, leaf.PublicKey.Oid.Value ?? leaf.PublicKey.Oid.FriendlyName ?? "unknown");
        }

        byte[] key = leaf.PublicKey.EncodedKeyValue.RawData;
        if (key.Length != Fingerprint.PublicKeySize)
        {
            throw Unsupported(address, $"{Ed25519Oid} of {key.Length} bytes");
        }

        VerifyKey(address, key);
    }

    /// <summary>Checks the raw 32-byte ed25519 key a server presented.</summary>
    /// <exception cref="TrustException">The key is refused; the message names the key and the option that fixes it.</exception>
    internal void VerifyKey(string address, ReadOnlySpan<byte> key)
    {
        string presented = Fingerprint.Of(key);
        if (pins.Count > 0)
        {
            CheckPins(address, key, presented);
            return;
        }

        if (knownServersPath is not null)
        {
            CheckKnown(address, key, presented);
            return;
        }

        if (insecure && Interlocked.Exchange(ref noticeWritten, 1) == 0)
        {
            Console.Error.WriteLine(
                $"hoarddb: TLS certificate verification is off for {address} (HoardDbOptions.Insecure); it presented {presented}. Use this for local development only.");
        }
    }

    private static void AddPin(List<string> pins, string place, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            pins.Add(Fingerprint.Parse(text));
        }
        catch (FormatException error)
        {
            throw new ArgumentException($"HoardDbOptions.{place}: {error.Message}", nameof(HoardDbOptions), error);
        }
    }

    private static TrustException Unsupported(string address, string keyType) => new(
        TrustFailure.UnsupportedKey,
        $"The server at {address} presented a key of type {keyType}; hoardDB servers use ed25519, so this may not be a hoardDB server. " +
        "Fix: check the address, and that hoarddb-server is what listens there.");

    private void CheckPins(string address, ReadOnlySpan<byte> key, string presented)
    {
        bool matched = false;
        foreach (string pin in pins)
        {
            // Every pin is compared, so the time taken does not say which one matched.
            if (Fingerprint.Matches(pin, key))
            {
                matched = true;
            }
        }

        if (matched)
        {
            return;
        }

        string verdict = pins.Count > 1
            ? $"none of the {pins.Count} pinned fingerprints is it: {string.Join(", ", pins)}"
            : $"{pins[0]} is pinned";
        throw new TrustException(
            TrustFailure.PinMismatch,
            $"The server at {address} presented {presented} but {verdict}. " +
            "HoardDbOptions.Fingerprint and Fingerprints pin the keys above. If the presented fingerprint is the one that server printed when it started " +
            $"(a node started on a fresh data directory has a new key), replace the pin with it; if not, something else is answering at {address}.",
            presented);
    }

    private void CheckKnown(string address, ReadOnlySpan<byte> key, string presented)
    {
        string path = knownServersPath!;
        KnownServerLookup lookup = KnownServers.Open(path).Lookup(address, key);
        switch (lookup.Match)
        {
            case KnownServerMatch.Known:
                return;
            case KnownServerMatch.Changed:
                throw new TrustException(
                    TrustFailure.KeyChanged,
                    $"The server at {address} presented {presented} but {lookup.RecordedFingerprint} is recorded in {path}. " +
                    $"If the server was reinstalled and the presented fingerprint is the one it printed when it started, delete its line from {path} and trust it again; " +
                    "if not, something else is answering at that address. Fix: remove that line, then set HoardDbOptions.Fingerprint to the key the server printed at start.",
                    presented);
            default:
                // No prompt: a library has no terminal to ask on, so the file is never written here.
                throw new TrustException(
                    TrustFailure.UnknownServer,
                    $"The server at {address} is not trusted yet: it presented {presented} and none is pinned or recorded. " +
                    $"HoardDbOptions.KnownServers is {path} and it has no line for {address}. If the fingerprint above is the one that server printed when it started, " +
                    $"set Fingerprint to it, or run the hoardDB command line tool once against {address} and answer y so the file records it.",
                    presented);
        }
    }
}

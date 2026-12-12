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

using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HoardDb.Trust;

/// <summary>What the trust store knows about a host and the key it presented.</summary>
public enum KnownServerMatch
{
    /// <summary>No key is recorded for the host: this is a first sight.</summary>
    Unknown,

    /// <summary>The presented key is the one recorded for the host.</summary>
    Known,

    /// <summary>A different key is recorded for the host: a changed key, which is never re-trusted silently.</summary>
    Changed,
}

/// <summary>Which save a caller asks for: recording a first-seen server, or accepting a new key.</summary>
public enum KnownServersSave
{
    /// <summary>Record a first-seen server; a different key for a recorded host is refused.</summary>
    Append,

    /// <summary>Accept a new key for the host, replacing the recorded line.</summary>
    Replace,
}

/// <summary>The kind of file a trust path turns out to be, as the safety rules judge it.</summary>
public enum TrustPathKind
{
    /// <summary>A regular file: the only kind of file the trust store is read from or written to.</summary>
    RegularFile,

    /// <summary>A directory: the only kind of directory that may hold the trust store.</summary>
    Directory,

    /// <summary>Anything else: a symbolic link, a FIFO, a socket, a device, or a path of another type.</summary>
    Other,
}

/// <summary>
/// What a trust path is, as the safety rules of clients/handbook/trust.md section 4.3 judge it.
/// The facts are the input to <see cref="KnownServers.CheckTrustPath"/>; collecting them needs the
/// operating system, judging them does not, which is why the corpus can pin every case as data.
/// </summary>
public sealed record TrustPathFacts
{
    /// <summary>The path a refusal names: the trust store, or the directory that holds it.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Whether these facts describe the directory that holds the store rather than the store itself.</summary>
    public bool IsDirectory { get; init; }

    /// <summary>Whether the store is a symbolic link. Ignored for a directory: a linked directory is accepted, and its target is judged.</summary>
    public bool IsSymbolicLink { get; init; }

    /// <summary>The kind of file the path turned out to be.</summary>
    public TrustPathKind Kind { get; init; }

    /// <summary>The permission bits, as <see cref="System.IO.UnixFileMode"/> reports them.</summary>
    public UnixFileMode Mode { get; init; }

    /// <summary>The user id that owns the path.</summary>
    public uint OwnerUid { get; init; }

    /// <summary>The effective user id of the process reading or writing the store.</summary>
    public uint CurrentUid { get; init; }
}

/// <summary>The outcome of <see cref="KnownServers.Lookup"/>: what is recorded, and the two fingerprints a refusal names.</summary>
public sealed class KnownServerLookup
{
    /// <summary>Creates the outcome of one lookup.</summary>
    /// <param name="match">What the store knows about the host and the presented key.</param>
    /// <param name="presentedFingerprint">The fingerprint of the key the server presented.</param>
    /// <param name="recordedFingerprint">The fingerprint of the key recorded for the host, or <see langword="null"/> for a first sight.</param>
    public KnownServerLookup(KnownServerMatch match, string presentedFingerprint, string? recordedFingerprint)
    {
        Match = match;
        PresentedFingerprint = presentedFingerprint;
        RecordedFingerprint = recordedFingerprint;
    }

    /// <summary>What the store knows about the host and the presented key.</summary>
    public KnownServerMatch Match { get; }

    /// <summary>The fingerprint of the key the server presented.</summary>
    public string PresentedFingerprint { get; }

    /// <summary>The fingerprint recorded for the host, or <see langword="null"/> when no key is recorded.</summary>
    public string? RecordedFingerprint { get; }
}

/// <summary>
/// The <c>known_servers</c> trust store: the set of server public keys this machine has consented to,
/// by canonical <c>host:port</c>. Its rules are a contract every driver follows
/// (clients/handbook/trust.md section 4) and are pinned as data in
/// <c>clients/testdata/trust-vectors/v1.json</c>:
/// <list type="bullet">
/// <item>every host is looked up and recorded in one canonical form (<see cref="CanonicalServerAddress"/>);</item>
/// <item>lines end at LF, one trailing CR is stripped, and fields are separated by runs of space and tab only (<see cref="ParseText"/>);</item>
/// <item>the file and its directory must belong to the user or root and must not be group- or world-writable, and the file must not be a link (<see cref="CheckTrustPath"/>);</item>
/// <item>a first-seen server is appended under a file lock after re-reading the file (<see cref="Trust"/>), and a key is replaced through a temporary file and a rename (<see cref="Replace"/>).</item>
/// </list>
/// </summary>
/// <remarks>
/// The rules are pure functions of the file text and of the facts about a path, so the corpus can pin
/// them without a filesystem. <see cref="Open"/>, <see cref="Trust"/> and <see cref="Replace"/> are the
/// wiring: they collect the facts and move the bytes. Ownership, the file type and the lock are read
/// through the C library, which this class does on Linux only; elsewhere it refuses the file store and
/// names the pin to use instead, as clients/handbook/trust.md section 4.3 requires.
/// </remarks>
public sealed class KnownServers
{
    /// <summary>The port an address without one means: the TCP driver port. The canonical form writes it out.</summary>
    public const int DefaultPort = 7433;

    private const int LockWaitMilliseconds = 5000;
    private const int LockRetryMilliseconds = 10;
    private static readonly char[] FieldSeparators = [' ', '\t'];
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private Dictionary<string, string> entries;

    private KnownServers(string path, Dictionary<string, string> entries)
    {
        Path = path;
        this.entries = entries;
    }

    /// <summary>The file this store reads and writes, so a refusal can name the file the developer has to edit.</summary>
    public string Path { get; }

    /// <summary>The recorded keys by canonical <c>host:port</c>, as the lowercase hex the file holds.</summary>
    public IReadOnlyDictionary<string, string> Entries => new ReadOnlyDictionary<string, string>(entries);

    /// <summary>Opens the store backed by the file at <paramref name="path"/>. A missing file is an empty store.</summary>
    /// <param name="path">The file to read, such as <c>~/.hoarddb/known_servers</c>.</param>
    /// <returns>The store, with the entries the file holds.</returns>
    /// <exception cref="UnauthorizedAccessException">
    /// The file or its directory is unsafe: a link, not a regular file, owned by another user, or
    /// writable by its group or by other users. The message names the command that fixes it.
    /// </exception>
    /// <exception cref="InvalidDataException">The file records two different keys for one host, or is not UTF-8 text; the message names the host and the fix.</exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The operating system does not let a driver read the ownership of a file, so the store cannot be
    /// checked. The message names the fingerprint option to use instead.
    /// </exception>
    public static KnownServers Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new KnownServers(path, LoadEntries(ReadStoreText(path).Text, path));
    }

    /// <summary>The store the file text <paramref name="fileText"/> loads to, without touching the filesystem.</summary>
    /// <param name="fileText">The whole file's text, or <see langword="null"/> for a file that does not exist yet.</param>
    /// <param name="source">The file path or other source name a refusal names.</param>
    /// <returns>The store, with the entries the text holds.</returns>
    /// <exception cref="InvalidDataException">The text records two different keys for one host; the message names the host and both fingerprints.</exception>
    public static KnownServers FromText(string? fileText, string source) =>
        new(source, LoadEntries(fileText, source));

    /// <summary>Reads the file text <paramref name="fileText"/> as the entries of the store.</summary>
    /// <param name="fileText">The whole file's text, or <see langword="null"/> for a file that does not exist yet.</param>
    /// <param name="source">The file path or other source name a refusal names.</param>
    /// <returns>Each canonical <c>host:port</c> with the lowercase hex of its key.</returns>
    /// <exception cref="InvalidDataException">The text records two different keys for one host; the message names the host, both fingerprints and the fix.</exception>
    public static IReadOnlyDictionary<string, string> ParseText(string? fileText, string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
        var firstLine = new Dictionary<string, int>(StringComparer.Ordinal);
        IReadOnlyList<StoreLine> lines = SplitLines(fileText ?? string.Empty);
        for (int index = 0; index < lines.Count; index++)
        {
            StoreLine line = lines[index];
            if (line.Host is null)
            {
                continue;
            }

            if (loaded.TryGetValue(line.Host, out string? earlier))
            {
                if (earlier != line.Key)
                {
                    // Choosing either line would be a guess about which key is the real server's, and an
                    // appended line must not outrank the one a person verified.
                    throw new InvalidDataException(
                        $"{source} records two different keys for {line.Host} (line {firstLine[line.Host]}: {FingerprintText(earlier)}, line {index + 1}: {FingerprintText(line.Key)}). " +
                        $"Fix: delete the line for the key you do not trust from {source}, then connect again.");
                }

                continue;
            }

            loaded.Add(line.Host, line.Key);
            firstLine.Add(line.Host, index + 1);
        }

        return loaded;
    }

    /// <summary>
    /// The one form of a server address that the store records and looks up: a name lowercased with
    /// one trailing dot stripped, an IPv4 address in dotted decimal, an IPv6 address in its compressed
    /// RFC 5952 form in brackets, and the port always written out (7433 when the address has none)
    /// without leading zeros. No name is resolved, so <c>127.0.0.1</c> and <c>localhost</c> stay
    /// different names.
    /// </summary>
    /// <param name="address">The address as dialled or written in the file, such as <c>DB.Internal.:07433</c>.</param>
    /// <returns>The canonical <c>host:port</c>.</returns>
    /// <exception cref="FormatException">
    /// The address is empty, has an unclosed or misplaced bracket, a port that is not 1 to 65535, a
    /// host that is not a name or an address, or a name with an empty label. The message names the
    /// address and the form to write.
    /// </exception>
    public static string CanonicalServerAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        (string host, string portText) = SplitServerAddress(address);
        string port = CanonicalPort(address, portText);
        return CanonicalHost(address, host) + ":" + port;
    }

    /// <summary>Looks the address <paramref name="host"/> up and compares the key it presented with the recorded one.</summary>
    /// <param name="host">The address as dialled; it is canonicalised before the lookup.</param>
    /// <param name="publicKey">The raw 32 key bytes the server presented.</param>
    /// <returns>The match, with the presented fingerprint and, when a key is recorded, the recorded one.</returns>
    /// <exception cref="FormatException">The address does not canonicalise; the message names the form to write.</exception>
    /// <exception cref="ArgumentException">The key is not 32 bytes; the message names the length it found.</exception>
    public KnownServerLookup Lookup(string host, ReadOnlySpan<byte> publicKey)
    {
        string canonical = CanonicalServerAddress(host);
        string presentedFingerprint = Fingerprint.Of(publicKey);
        string presentedKey = KeyHex(publicKey);
        if (!entries.TryGetValue(canonical, out string? recorded))
        {
            return new KnownServerLookup(KnownServerMatch.Unknown, presentedFingerprint, null);
        }

        return recorded == presentedKey
            ? new KnownServerLookup(KnownServerMatch.Known, presentedFingerprint, presentedFingerprint)
            : new KnownServerLookup(KnownServerMatch.Changed, presentedFingerprint, FingerprintText(recorded));
    }

    /// <summary>
    /// Records a first-seen server: under the file lock the file is re-read, and one line is appended
    /// unless the host is already recorded. A key another process recorded for the host meanwhile is
    /// compared first, and a different one is refused, never written as a second line.
    /// </summary>
    /// <param name="host">The address as dialled; it is canonicalised before it is written.</param>
    /// <param name="publicKey">The raw 32 key bytes the server presented.</param>
    /// <exception cref="InvalidDataException">A different key is recorded for the host; the message names both fingerprints and the fix.</exception>
    /// <exception cref="TimeoutException">Another process held the lock for more than five seconds; the message names the lock file and how to find the holder.</exception>
    /// <exception cref="UnauthorizedAccessException">The file or its directory is unsafe; the message names the command that fixes it.</exception>
    public void Trust(string host, ReadOnlySpan<byte> publicKey)
    {
        string canonical = CanonicalServerAddress(host);
        EnsureStoreDirectory(Path);
        using SafeFileHandle storeLock = LockStore(Path);
        StoreText current = ReadStoreText(Path);
        string updated = SaveText(current.Text, KnownServersSave.Append, canonical, publicKey, Path);
        if (updated != current.Text)
        {
            AppendToFile(Path, updated.AsSpan(current.Text.Length), current.Existed);
        }

        Reload(updated);
    }

    /// <summary>
    /// Records <paramref name="publicKey"/> as the key for <paramref name="host"/> in place of any
    /// recorded one: the explicit "accept the new key" action. Under the file lock the file is re-read,
    /// and a new file is written through a temporary file and a rename, keeping every other line verbatim.
    /// </summary>
    /// <param name="host">The address as dialled; it is canonicalised before it is written.</param>
    /// <param name="publicKey">The raw 32 key bytes the server presented.</param>
    /// <exception cref="InvalidDataException">The file records two different keys for another host; the message names it and the fix.</exception>
    /// <exception cref="TimeoutException">Another process held the lock for more than five seconds; the message names the lock file and how to find the holder.</exception>
    /// <exception cref="UnauthorizedAccessException">The file or its directory is unsafe; the message names the command that fixes it.</exception>
    public void Replace(string host, ReadOnlySpan<byte> publicKey)
    {
        string canonical = CanonicalServerAddress(host);
        EnsureStoreDirectory(Path);
        using SafeFileHandle storeLock = LockStore(Path);
        StoreText current = ReadStoreText(Path);
        string updated = SaveText(current.Text, KnownServersSave.Replace, canonical, publicKey, Path);
        WriteFileAtomically(Path, updated);
        Reload(updated);
    }

    /// <summary>Applies the safety rules of clients/handbook/trust.md section 4.3 to <paramref name="facts"/>.</summary>
    /// <param name="facts">What the path is: whether it is the store or its directory, its kind, its mode and its owner.</param>
    /// <exception cref="UnauthorizedAccessException">
    /// The path is refused: a store that is a symbolic link or not a regular file, a directory that is
    /// not a directory, an owner that is neither the user nor root, or a path writable by its group or
    /// by other users. The message names the path and the exact command that fixes it, such as
    /// <c>chmod 600 &lt;file&gt;</c>.
    /// </exception>
    public static void CheckTrustPath(TrustPathFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        string what = facts.IsDirectory ? "directory holding known_servers" : "known_servers file";
        if (!facts.IsDirectory && facts.IsSymbolicLink)
        {
            throw new UnauthorizedAccessException(
                $"The known_servers file \"{facts.Path}\" is a symbolic link, and hoardDB does not read or write the trust store through a link: a save would write to the link's target. " +
                $"Fix: replace the link with a copy of the file it points to: cp \"$(readlink -f {facts.Path})\" {facts.Path}.new && mv {facts.Path}.new {facts.Path}");
        }

        if (!facts.IsDirectory && facts.Kind != TrustPathKind.RegularFile)
        {
            throw new UnauthorizedAccessException(
                $"The known_servers file \"{facts.Path}\" is not a regular file. " +
                $"Fix: move it aside and connect again: mv {facts.Path} {facts.Path}.bak");
        }

        if (facts.IsDirectory && facts.Kind != TrustPathKind.Directory)
        {
            throw new UnauthorizedAccessException(
                $"The directory holding known_servers, \"{facts.Path}\", is not a directory. " +
                $"Fix: move it aside and connect again: mv {facts.Path} {facts.Path}.bak");
        }

        var problems = new List<string>();
        var fixes = new List<string>();
        if (facts.OwnerUid != facts.CurrentUid && facts.OwnerUid != 0)
        {
            problems.Add($"is owned by uid {facts.OwnerUid.ToString(CultureInfo.InvariantCulture)}, which is neither you (uid {facts.CurrentUid.ToString(CultureInfo.InvariantCulture)}) nor root");
            fixes.Add($"chown {facts.CurrentUid.ToString(CultureInfo.InvariantCulture)} {facts.Path}");
        }

        if ((facts.Mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            problems.Add($"is writable by its group or by other users (mode {OctalText(facts.Mode)})");
            fixes.Add($"chmod {(facts.IsDirectory ? "700" : "600")} {facts.Path}");
        }

        if (problems.Count == 0)
        {
            return;
        }

        throw new UnauthorizedAccessException(
            $"The {what} \"{facts.Path}\" {string.Join(" and ", problems)}, so another user could change which servers you trust. " +
            $"Fix it with: {string.Join(" && ", fixes)}");
    }

    /// <summary>Applies a save to the file text and returns the whole text afterwards.</summary>
    /// <param name="fileText">The whole file's text as it is now, or <see langword="null"/> when the file does not exist yet.</param>
    /// <param name="action">Whether to record a first-seen server or to accept a new key.</param>
    /// <param name="host">The address to record; it is canonicalised before it is written.</param>
    /// <param name="publicKey">The raw 32 key bytes to record.</param>
    /// <param name="source">The file path or other source name a refusal names.</param>
    /// <returns>The text the file must hold afterwards: the input with one line appended, or a rewritten file.</returns>
    /// <exception cref="InvalidDataException">
    /// <see cref="KnownServersSave.Append"/> was asked for a host that is recorded with a different key,
    /// or the text records two different keys for one host. The message names both fingerprints and the fix.
    /// </exception>
    /// <exception cref="FormatException">The address does not canonicalise; the message names the form to write.</exception>
    /// <exception cref="ArgumentException">The key is not 32 bytes; the message names the length it found.</exception>
    public static string SaveText(string? fileText, KnownServersSave action, string host, ReadOnlySpan<byte> publicKey, string source)
    {
        string text = fileText ?? string.Empty;
        string canonical = CanonicalServerAddress(host);
        string keyHex = KeyHex(publicKey);
        IReadOnlyDictionary<string, string> recorded = ParseText(text, source);
        return action switch
        {
            KnownServersSave.Append => AppendText(text, canonical, keyHex, recorded, source),
            KnownServersSave.Replace => ReplaceText(text, canonical, keyHex),
            _ => throw new ArgumentOutOfRangeException(
                nameof(action),
                action,
                "Fix: pass KnownServersSave.Append to record a first-seen server, or KnownServersSave.Replace to accept a new key."),
        };
    }

    // ---- the canonical host form (trust.md section 4.1) ---------------------

    private static (string Host, string PortText) SplitServerAddress(string address)
    {
        if (address.Length == 0)
        {
            throw new FormatException(
                $"The server address is empty. Fix: write it as host:port, for example db.internal:{DefaultPort}.");
        }

        if (address[0] == '[')
        {
            int end = address.IndexOf(']');
            if (end < 0)
            {
                throw new FormatException(
                    $"Server address \"{address}\" opens a bracket but never closes it. Fix: write an IPv6 address as [::1]:{DefaultPort}.");
            }

            string after = address[(end + 1)..];
            if (after.Length == 0)
            {
                return (address[..(end + 1)], string.Empty);
            }

            if (after[0] != ':')
            {
                throw new FormatException(
                    $"Server address \"{address}\" has \"{after}\" after the bracketed address. Fix: write it as [address]:port.");
            }

            if (after.Length == 1)
            {
                throw new FormatException(
                    $"Server address \"{address}\" ends with ':' but has no port. Fix: write [address]:port, for example [::1]:{DefaultPort}, or leave out the ':' for the default port.");
            }

            return (address[..(end + 1)], after[1..]);
        }

        int colons = address.Count(character => character == ':');
        switch (colons)
        {
            case 0:
                return (address, string.Empty);
            case 1:
                string[] parts = address.Split(':');
                if (parts[1].Length == 0)
                {
                    throw new FormatException(
                        $"Server address \"{address}\" ends with ':' but has no port. Fix: write host:port, for example db.internal:{DefaultPort}.");
                }

                return (parts[0], parts[1]);
            default:
                throw new FormatException(
                    $"Server address \"{address}\" has more than one ':'. Fix: an IPv6 address must be written in brackets, for example [::1]:{DefaultPort}.");
        }
    }

    private static string CanonicalPort(string address, string portText)
    {
        if (portText.Length == 0)
        {
            return DefaultPort.ToString(CultureInfo.InvariantCulture);
        }

        string refusal =
            $"The port of server address \"{address}\" is \"{portText}\", which is not a number from 1 to 65535 (at most five digits). " +
            $"Fix: write a port from 1 to 65535, or leave it out for the default port {DefaultPort}.";
        if (portText.Length > 5)
        {
            throw new FormatException(refusal);
        }

        foreach (char digit in portText)
        {
            if (!char.IsAsciiDigit(digit))
            {
                throw new FormatException(refusal);
            }
        }

        int port = int.Parse(portText, CultureInfo.InvariantCulture);
        if (port is < 1 or > 65535)
        {
            throw new FormatException(refusal);
        }

        return port.ToString(CultureInfo.InvariantCulture);
    }

    private static string CanonicalHost(string address, string host)
    {
        if (host.StartsWith('['))
        {
            return CanonicalBracketedHost(address, host);
        }

        if (host.Length == 0)
        {
            throw new FormatException(
                $"Server address \"{address}\" has no host. Fix: write host:port, for example db.internal:{DefaultPort}.");
        }

        if (IsDigitsAndDots(host))
        {
            return CanonicalIPv4(address, host);
        }

        // The character check runs on the host as written, before any case folding: Unicode
        // lower-casing maps U+0130 to "i" and U+212A (Kelvin) to "k", which would make a non-ASCII
        // name canonicalise to an ASCII one.
        if (!IsHostNameText(host))
        {
            throw new FormatException(
                $"Server address \"{address}\" has the host \"{host}\". Fix: a host name may only hold ASCII letters, digits, '-', '_' and '.'.");
        }

        string name = AsciiLower(host.EndsWith('.') ? host[..^1] : host);
        foreach (string label in name.Split('.'))
        {
            if (label.Length == 0)
            {
                throw new FormatException(
                    $"Server address \"{address}\" has the host \"{host}\", which has an empty label (two dots together, or a leading dot). Fix: write the name without an empty label, such as db.internal:{DefaultPort}.");
            }
        }

        return name;
    }

    private static string CanonicalBracketedHost(string address, string host)
    {
        string literal = host[1..^1];
        string zone = string.Empty;
        int percent = literal.IndexOf('%');
        if (percent >= 0)
        {
            zone = literal[(percent + 1)..];
            literal = literal[..percent];
            if (!IsHostNameText(zone))
            {
                throw new FormatException(
                    $"Server address \"{address}\" has the zone \"{zone}\". Fix: a zone may only hold ASCII letters, digits, '-', '_' and '.'.");
            }
        }

        if (!IPAddress.TryParse(literal, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw new FormatException(
                $"Server address \"{address}\" holds \"{literal}\" in brackets, which is not an IPv6 address. Fix: brackets are for IPv6 only (write an IPv4 address as 127.0.0.1:{DefaultPort}).");
        }

        // IPAddress prints RFC 5952: lowercase hex, the longest run of zero groups as "::", the
        // leftmost run on a tie, no compression of a single group, and a dotted quad for a
        // mapped address.
        string compressed = parsed.ToString();
        return zone.Length == 0 ? $"[{compressed}]" : $"[{compressed}%{zone}]";
    }

    private static string CanonicalIPv4(string address, string host)
    {
        string refusal =
            $"Server address \"{address}\" has the host \"{host}\", which is made of digits and dots but is not an IPv4 address. " +
            "Fix: write four numbers from 0 to 255 without leading zeros, like 127.0.0.1.";
        string[] parts = host.Split('.');
        if (parts.Length != 4)
        {
            throw new FormatException(refusal);
        }

        for (int index = 0; index < parts.Length; index++)
        {
            string part = parts[index];
            if (part.Length == 0 || part.Length > 3 || (part.Length > 1 && part[0] == '0'))
            {
                throw new FormatException(refusal);
            }

            int value = int.Parse(part, CultureInfo.InvariantCulture);
            if (value > 255)
            {
                throw new FormatException(refusal);
            }

            parts[index] = value.ToString(CultureInfo.InvariantCulture);
        }

        return string.Join('.', parts);
    }

    private static bool IsDigitsAndDots(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (!char.IsAsciiDigit(character) && character != '.')
            {
                return false;
            }
        }

        return true;
    }

    // isHostNameText reports whether text holds only ASCII letters, digits, '-', '_' and '.', so a
    // canonical address can never hold a field separator.
    private static bool IsHostNameText(string text)
    {
        foreach (char character in text)
        {
            bool allowed = char.IsAsciiLetter(character) || char.IsAsciiDigit(character) ||
                character is '-' or '_' or '.';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    private static string AsciiLower(string text)
    {
        var lowered = new char[text.Length];
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            lowered[index] = character is >= 'A' and <= 'Z' ? (char)(character + ('a' - 'A')) : character;
        }

        return new string(lowered);
    }

    // ---- the line grammar (trust.md section 4.2) ---------------------------

    // SplitLines splits text at LF only: a last line without LF is still a line, one trailing LF is
    // not a line of its own, and no other character separates lines.
    private static IReadOnlyList<StoreLine> SplitLines(string text)
    {
        var lines = new List<StoreLine>();
        if (text.Length == 0)
        {
            return lines;
        }

        string body = text.EndsWith('\n') ? text[..^1] : text;
        foreach (string raw in body.Split('\n'))
        {
            lines.Add(ParseLine(raw));
        }

        return lines;
    }

    // ParseLine parses one line. Only space and tab separate fields; any other character, a Unicode
    // separator included, is part of a field, so a line that holds one where a separator belongs is
    // malformed. Raw keeps the line as written, without its LF, for a verbatim rewrite.
    private static StoreLine ParseLine(string raw)
    {
        string body = raw.EndsWith('\r') ? raw[..^1] : raw;
        if (body.Length == 0 || body[0] == '#')
        {
            return new StoreLine(raw, null, string.Empty);
        }

        string[] fields = body.Split(FieldSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 2 || fields[1].Length != Fingerprint.PublicKeySize * 2)
        {
            return new StoreLine(raw, null, string.Empty);
        }

        foreach (char digit in fields[1])
        {
            if (!char.IsAsciiHexDigit(digit))
            {
                return new StoreLine(raw, null, string.Empty);
            }
        }

        string canonical;
        try
        {
            canonical = CanonicalServerAddress(fields[0]);
        }
        catch (FormatException)
        {
            // A host that does not canonicalise makes the line malformed: it is skipped on read and
            // kept verbatim on write (trust.md section 4.2), so the refusal is exactly this line's
            // absence from the entries and never an error for the whole file.
            return new StoreLine(raw, null, string.Empty);
        }

        return new StoreLine(raw, canonical, fields[1].ToLowerInvariant());
    }

    // The file records the key itself, as lowercase hex: not its fingerprint, which is a hash and
    // could never be compared with a key a server presents.
    private static string KeyHex(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != Fingerprint.PublicKeySize)
        {
            throw new ArgumentException(
                $"An ed25519 public key is {Fingerprint.PublicKeySize} bytes; this one is {publicKey.Length}. Fix: pass the raw key bytes (the last {Fingerprint.PublicKeySize} bytes of the key's SubjectPublicKeyInfo), not the certificate's DER.",
                nameof(publicKey));
        }

        return Convert.ToHexStringLower(publicKey);
    }

    // A recorded entry holds the key; a refusal names fingerprints, so the key is hashed first.
    private static string FingerprintText(string keyHex) => Fingerprint.Of(Convert.FromHexString(keyHex));

    private static string OctalText(UnixFileMode mode) =>
        Convert.ToString((int)(mode & (UnixFileMode)0x0FFF), 8).PadLeft(4, '0');

    // ---- saving (trust.md section 4.4) -------------------------------------

    private static string AppendText(string text, string canonical, string keyHex, IReadOnlyDictionary<string, string> recorded, string source)
    {
        if (recorded.TryGetValue(canonical, out string? existing))
        {
            if (existing == keyHex)
            {
                return text;
            }

            throw new InvalidDataException(
                $"WARNING: the server key for {canonical} has changed! recorded fingerprint: {FingerprintText(existing)}, presented fingerprint: {FingerprintText(keyHex)}. " +
                "This could indicate a man-in-the-middle attack. " +
                $"Fix: if you replaced the server on purpose, accept the new key; otherwise delete the line for {canonical} from {source} and connect again.");
        }

        string line = $"{canonical} {keyHex}\n";
        return text.Length > 0 && !text.EndsWith('\n') ? text + "\n" + line : text + line;
    }

    private static string ReplaceText(string text, string canonical, string keyHex)
    {
        var rewritten = new StringBuilder();
        string replacement = $"{canonical} {keyHex}\n";
        bool replaced = false;
        foreach (StoreLine line in SplitLines(text))
        {
            if (line.Host is not null && line.Host == canonical)
            {
                if (!replaced)
                {
                    rewritten.Append(replacement);
                    replaced = true;
                }

                continue;
            }

            rewritten.Append(line.Raw).Append('\n');
        }

        if (!replaced)
        {
            rewritten.Append(replacement);
        }

        return rewritten.ToString();
    }

    // ---- the wiring: read, check, lock, write ------------------------------

    private static StoreText ReadStoreText(string path)
    {
        CheckDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        if (!LinuxStat.TryRead(path, followLinks: false, out TrustPathFacts fileFacts))
        {
            return new StoreText(string.Empty, Existed: false);
        }

        CheckTrustPath(fileFacts);
        try
        {
            return new StoreText(Utf8.GetString(File.ReadAllBytes(path)), Existed: true);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException(
                $"{path} is not UTF-8 text, so the trust store cannot be read: {error.Message}. " +
                $"Fix: save it as UTF-8 (it holds only host:port and hex lines), then connect again.", error);
        }
    }

    private static void CheckDirectory(string directory)
    {
        // A directory reached through a symbolic link is accepted, and the checks apply to the
        // directory it resolves to: stat with the links followed.
        if (!LinuxStat.TryRead(directory, followLinks: true, out TrustPathFacts facts))
        {
            return;
        }

        CheckTrustPath(facts with { IsDirectory = true });
    }

    private static void EnsureStoreDirectory(string path)
    {
        string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        if (Directory.Exists(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            // CreateDirectory's mode passes through the umask; the directory must be exactly
            // owner-only whatever the umask is.
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static SafeFileHandle LockStore(string path)
    {
        string lockPath = path + ".lock";
        SafeFileHandle storeLock = File.OpenHandle(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(lockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        long deadline = Environment.TickCount64 + LockWaitMilliseconds;
        while (true)
        {
            if (LinuxStat.TryLockExclusive(storeLock, lockPath))
            {
                return storeLock;
            }

            if (Environment.TickCount64 >= deadline)
            {
                storeLock.Dispose();
                throw new TimeoutException(
                    $"Another process has held the lock on {lockPath} for more than {LockWaitMilliseconds / 1000} seconds while saving known_servers. " +
                    $"Fix: if no other hoardDB client is running, find the holder with: fuser {lockPath}");
            }

            Thread.Sleep(LockRetryMilliseconds);
        }
    }

    private static void AppendToFile(string path, ReadOnlySpan<char> suffix, bool existed)
    {
        byte[] bytes = Utf8.GetBytes(suffix.ToString());
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            if (!existed && !OperatingSystem.IsWindows())
            {
                // A new store is created 0600 whatever the umask (trust.md section 4.3).
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }

    private static void WriteFileAtomically(string path, string text)
    {
        string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        string temporary = System.IO.Path.Combine(directory, $".known_servers-{Guid.NewGuid():N}.tmp");
        bool moved = false;
        try
        {
            byte[] bytes = Utf8.GetBytes(text);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            // A reader sees the old file or the new one, never a partial one.
            File.Move(temporary, path, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                File.Delete(temporary);
            }
        }
    }

    private void Reload(string text) => entries = LoadEntries(text, Path);

    private static Dictionary<string, string> LoadEntries(string? fileText, string source)
    {
        var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> entry in ParseText(fileText, source))
        {
            loaded.Add(entry.Key, entry.Value);
        }

        return loaded;
    }

    /// <summary>One line of the file: its text as written, the host it records and that host's key as lowercase hex.</summary>
    private readonly record struct StoreLine(string Raw, string? Host, string Key);

    /// <summary>The whole file's text and whether the file existed.</summary>
    private readonly record struct StoreText(string Text, bool Existed);

    /// <summary>
    /// The facts the safety rules need, read from the kernel: the file's type, its mode and its owner.
    /// </summary>
    /// <remarks>
    /// <c>statx</c> is used rather than <c>stat</c> because its structure layout is the same on every
    /// Linux architecture, so one buffer reads are correct on x86-64 and on arm64 alike. The .NET file
    /// APIs report the mode but never the owner, so a managed-only check could not apply the owner rule.
    /// Elsewhere the store refuses, naming the pin to use instead; a check that cannot run is not a
    /// check.
    /// </remarks>
    private static class LinuxStat
    {
        private const int AtCurrentWorkingDirectory = -100;
        private const int AtSymlinkNoFollow = 0x100;
        private const uint StatxTypeModeUid = 0x0001 | 0x0002 | 0x0008;
        private const int StatxBufferSize = 256;
        private const int StatxUidOffset = 20;
        private const int StatxModeOffset = 28;
        private const int NoSuchFileOrDirectory = 2;
        private const int NotADirectory = 20;
        private const int WouldBlock = 11;
        private const int LockExclusive = 2;
        private const int LockNonBlocking = 4;
        private const int FileTypeMask = 0xF000;
        private const int FileTypeRegular = 0x8000;
        private const int FileTypeDirectory = 0x4000;
        private const int FileTypeSymbolicLink = 0xA000;
        private const int PermissionMask = 0x0FFF;

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int Statx(int directoryFileDescriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] buffer);

        [DllImport("libc", EntryPoint = "geteuid")]
        private static extern uint GetEffectiveUserId();

        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        private static extern int Flock(int fileDescriptor, int operation);

        public static bool TryRead(string path, bool followLinks, out TrustPathFacts facts)
        {
            RequireLinux();
            var buffer = new byte[StatxBufferSize];
            int flags = followLinks ? 0 : AtSymlinkNoFollow;
            if (Statx(AtCurrentWorkingDirectory, path, flags, StatxTypeModeUid, buffer) != 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is NoSuchFileOrDirectory or NotADirectory)
                {
                    facts = new TrustPathFacts();
                    return false;
                }

                throw new IOException(
                    $"Reading the state of {path} failed with system error {error}. Fix: check that the path and its directory exist and that you may read them.");
            }

            int mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(StatxModeOffset));
            facts = new TrustPathFacts
            {
                Path = path,
                IsSymbolicLink = (mode & FileTypeMask) == FileTypeSymbolicLink,
                Kind = (mode & FileTypeMask) switch
                {
                    FileTypeRegular => TrustPathKind.RegularFile,
                    FileTypeDirectory => TrustPathKind.Directory,
                    _ => TrustPathKind.Other,
                },
                Mode = (UnixFileMode)(mode & PermissionMask),
                OwnerUid = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(StatxUidOffset)),
                CurrentUid = GetEffectiveUserId(),
            };
            return true;
        }

        public static bool TryLockExclusive(SafeFileHandle handle, string lockPath)
        {
            RequireLinux();
            if (Flock(handle.DangerousGetHandle().ToInt32(), LockExclusive | LockNonBlocking) == 0)
            {
                return true;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error == WouldBlock)
            {
                return false;
            }

            throw new IOException(
                $"Locking {lockPath} failed with system error {error}. Fix: check that you may write {lockPath}, then connect again.");
        }

        private static void RequireLinux()
        {
            if (!OperatingSystem.IsLinux())
            {
                throw new PlatformNotSupportedException(
                    "The known_servers trust store needs file ownership and file locking, which this driver reads on Linux only. " +
                    "Fix: set Fingerprint to the fingerprint the server printed at start-up, or pass Insecure for a local node.");
            }
        }
    }
}

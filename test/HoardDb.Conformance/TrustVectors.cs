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

using System.Text.Json;
using HoardDb.Trust;
using Xunit;

namespace HoardDb.Conformance;

// The 113 rows of clients/testdata/trust-vectors/v1.json, plus the two keys they name and
// the file-level behaviour the pure rules are wired into. Every test of the trust layer
// lives in this class so that the step's check, `dotnet test --filter Trust`, selects all
// of them (clients/handbook/trust.md section 4 is the rule the rows pin).
public sealed class TrustVectors
{
    private const string VectorFile = "trust-vectors/v1.json";

    // The row counts of the corpus. A shrunk corpus must fail here rather than pass
    // quietly: a group that lost its rows would otherwise simply run nothing.
    private static readonly Dictionary<string, int> GroupRowCounts = new(StringComparer.Ordinal)
    {
        ["canonical"] = 43,
        ["lookup"] = 9,
        ["parse"] = 29,
        ["safety"] = 21,
        ["save"] = 11,
    };

    [Fact]
    public void TheCorpusHasEveryRow()
    {
        using JsonDocument document = Testdata.Load(VectorFile);
        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        foreach (JsonElement row in document.RootElement.GetProperty("vectors").EnumerateArray())
        {
            string group = row.GetProperty("group").GetString()!;
            counted[group] = counted.GetValueOrDefault(group) + 1;
            total++;
        }

        Assert.Equal(GroupRowCounts.Count, counted.Count);
        foreach (KeyValuePair<string, int> expected in GroupRowCounts)
        {
            Assert.True(
                counted.GetValueOrDefault(expected.Key) == expected.Value,
                $"The \"{expected.Key}\" group has {counted.GetValueOrDefault(expected.Key)} rows, the corpus this driver was built against has {expected.Value}.");
        }

        Assert.Equal(113, total);
    }

    [Fact]
    public void FingerprintsAreOfTheRawPublicKey()
    {
        using JsonDocument document = Testdata.Load(VectorFile);
        int counted = 0;
        foreach (JsonProperty named in document.RootElement.GetProperty("keys").EnumerateObject())
        {
            byte[] publicKey = Hex.ToBytes(named.Value.GetProperty("hex").GetString()!);
            string expected = named.Value.GetProperty("fingerprint").GetString()!;

            Assert.Equal(Fingerprint.PublicKeySize, publicKey.Length);

            string actual = Fingerprint.Of(publicKey);
            Assert.True(actual == expected, $"key \"{named.Name}\": Fingerprint.Of(\"{Hex.FromBytes(publicKey)}\") is \"{actual}\", the corpus says \"{expected}\".");

            Assert.Equal(expected, Fingerprint.Parse(expected));
            Assert.Equal(expected, Fingerprint.Parse(expected.ToUpperInvariant()));

            Assert.True(Fingerprint.Matches(expected.ToUpperInvariant(), publicKey), $"key \"{named.Name}\": an upper-case pin of its own fingerprint did not match.");
            counted++;
        }

        Assert.Equal(2, counted);

        // A pin is compared with the key it names, and a 31-byte slice is not an ed25519 key.
        byte[] first = Hex.ToBytes(document.RootElement.GetProperty("keys").GetProperty("a").GetProperty("hex").GetString()!);
        string second = document.RootElement.GetProperty("keys").GetProperty("b").GetProperty("fingerprint").GetString()!;
        Assert.False(Fingerprint.Matches(second, first));
        Assert.Throws<ArgumentException>(() => Fingerprint.Of(new byte[Fingerprint.PublicKeySize - 1]));
    }

    [Fact]
    public void CanonicalAddresses()
    {
        ForEachRow("canonical", (JsonElement row, string name) =>
        {
            string input = row.GetProperty("input").GetString()!;
            if (IsRefused(row))
            {
                Assert.ThrowsAny<Exception>(() => KnownServers.CanonicalServerAddress(input));
                return;
            }

            string expected = row.GetProperty("canonical").GetString()!;
            string actual = KnownServers.CanonicalServerAddress(input);
            Assert.True(actual == expected, $"\"{input}\" canonicalises to \"{actual}\", the corpus says \"{expected}\".");
        });
    }

    // A pin is compared whole. The corpus's two keys differ in their second hex character, so a
    // comparison shortened to a prefix would still pass every row; a pin that names this key but for
    // its last character must not match, or a typo becomes a trust decision.
    [Fact]
    public void APinThatDiffersInItsLastCharacterDoesNotMatch()
    {
        using JsonDocument document = Testdata.Load(VectorFile);
        byte[] publicKey = Hex.ToBytes(
            document.RootElement.GetProperty("keys").GetProperty("a").GetProperty("hex").GetString()!);
        string fingerprint = Fingerprint.Of(publicKey);
        char last = fingerprint[^1];
        string nearMiss = fingerprint[..^1] + (last == '0' ? '1' : '0');

        Assert.True(Fingerprint.Matches(fingerprint, publicKey));
        Assert.False(Fingerprint.Matches(nearMiss, publicKey), $"a pin one character off, \"{nearMiss}\", matched its key.");
    }

    [Fact]
    public void FileTextLoads()
    {
        ForEachRow("parse", (JsonElement row, string name) =>
        {
            string? fileText = OptionalString(row, "file_text");
            if (row.TryGetProperty("error_contains", out JsonElement wanted))
            {
                Exception error = Assert.ThrowsAny<Exception>(() => KnownServers.ParseText(fileText, "known_servers"));
                foreach (string text in Strings(wanted))
                {
                    Assert.Contains(text, error.Message, StringComparison.Ordinal);
                }

                return;
            }

            IReadOnlyDictionary<string, string> entries = KnownServers.ParseText(fileText, "known_servers");
            JsonElement expected = row.GetProperty("entries");
            Assert.Equal(expected.EnumerateObject().Count(), entries.Count);
            foreach (JsonProperty entry in expected.EnumerateObject())
            {
                Assert.True(entries.TryGetValue(entry.Name, out string? key), $"no entry for \"{entry.Name}\"; loaded: {Describe(entries)}.");
                Assert.True(key == entry.Value.GetString(), $"\"{entry.Name}\" loads as \"{key}\", the corpus says \"{entry.Value.GetString()}\".");
            }
        });
    }

    [Fact]
    public void LookupsMatchTheRecordedKey()
    {
        ForEachRow("lookup", (JsonElement row, string name) =>
        {
            KnownServers store = KnownServers.FromText(OptionalString(row, "file_text"), "known_servers");
            byte[] presented = Hex.ToBytes(row.GetProperty("presented_key").GetString()!);
            KnownServerLookup lookup = store.Lookup(row.GetProperty("host").GetString()!, presented);

            string expect = row.GetProperty("expect").GetString()!;
            switch (expect)
            {
                case "known":
                    Assert.True(lookup.Match == KnownServerMatch.Known, $"the lookup found \"{lookup.Match}\", the corpus says \"known\".");
                    Assert.Equal(Fingerprint.Of(presented), lookup.RecordedFingerprint);
                    break;
                case "unknown":
                    Assert.True(lookup.Match == KnownServerMatch.Unknown, $"the lookup found \"{lookup.Match}\", the corpus says \"unknown\".");
                    Assert.Null(lookup.RecordedFingerprint);
                    break;
                case "changed":
                    Assert.True(lookup.Match == KnownServerMatch.Changed, $"the lookup found \"{lookup.Match}\", the corpus says \"changed\".");
                    Assert.Equal(row.GetProperty("recorded_fingerprint").GetString(), lookup.RecordedFingerprint);
                    Assert.Equal(row.GetProperty("presented_fingerprint").GetString(), lookup.PresentedFingerprint);
                    break;
                default:
                    Assert.Fail($"The corpus row \"{name}\" expects \"{expect}\", which this test does not know. Fix: map it in LookupsMatchTheRecordedKey.");
                    break;
            }
        });
    }

    [Fact]
    public void PathSafetyRefusals()
    {
        ForEachRow("safety", (JsonElement row, string name) =>
        {
            TrustPathFacts facts = FactsOf(row);
            if (row.GetProperty("expect").GetString() == "accept")
            {
                KnownServers.CheckTrustPath(facts);
                return;
            }

            Exception error = Assert.ThrowsAny<Exception>(() => KnownServers.CheckTrustPath(facts));
            foreach (string text in Strings(row.GetProperty("error_contains")))
            {
                Assert.Contains(text, error.Message, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void SavesRewriteTheFile()
    {
        ForEachRow("save", (JsonElement row, string name) =>
        {
            string? fileText = OptionalString(row, "file_text");
            string host = row.GetProperty("host").GetString()!;
            byte[] key = Hex.ToBytes(row.GetProperty("key").GetString()!);
            KnownServersSave action = row.GetProperty("action").GetString() switch
            {
                "append" => KnownServersSave.Append,
                "replace" => KnownServersSave.Replace,
                _ => throw new InvalidOperationException(
                    $"The corpus row \"{name}\" asks for an action this test does not know. Fix: map it in SavesRewriteTheFile."),
            };

            if (row.TryGetProperty("error_contains", out JsonElement wanted))
            {
                Exception error = Assert.ThrowsAny<Exception>(() => KnownServers.SaveText(fileText, action, host, key, "known_servers"));
                foreach (string text in Strings(wanted))
                {
                    Assert.Contains(text, error.Message, StringComparison.Ordinal);
                }

                return;
            }

            string expected = row.GetProperty("result_text").GetString()!;
            string actual = KnownServers.SaveText(fileText, action, host, key, "known_servers");
            Assert.True(actual == expected, $"the save produced \"{actual}\", the corpus says \"{expected}\".");
            KnownServers.ParseText(actual, "known_servers");
        });
    }

    // The four rules of the corpus are wired into a store that reads and writes a real file.
    // This is the leg the vectors cannot carry, and the one a caller actually meets.
    [Fact]
    public void TheStoreReadsTrustsAndReplacesARealFile()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "hoarddb-trust-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string path = Path.Combine(directory, "known_servers");
            byte[] first = Hex.ToBytes("db995fe25169d141cab9bbba92baa01f9f2e1ece7df4cb2ac05190f37fcc1f9d");
            byte[] second = Hex.ToBytes("2152f8d19b791d24453242e15f2eab6cb7cffa7b6a5ed30097960e069881db12");

            // A missing file is an empty store, and the first save writes one line, mode 0600.
            KnownServers store = KnownServers.Open(path);
            Assert.Empty(store.Entries);
            Assert.Equal(KnownServerMatch.Unknown, store.Lookup("DB.Internal.:07433", first).Match);

            store.Trust("DB.Internal.:07433", first);
            Assert.Equal($"db.internal:7433 {Hex.FromBytes(first)}\n", File.ReadAllText(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            // A reopened store knows the server, and trusting the same key again is a no-op.
            KnownServers reopened = KnownServers.Open(path);
            Assert.Equal(KnownServerMatch.Known, reopened.Lookup("db.internal", first).Match);
            reopened.Trust("db.internal", first);
            Assert.Equal($"db.internal:7433 {Hex.FromBytes(first)}\n", File.ReadAllText(path));

            // A changed key is refused with both fingerprints, and the file is unchanged.
            Exception changed = Assert.ThrowsAny<Exception>(() => reopened.Trust("db.internal", second));
            Assert.Contains(Fingerprint.Of(first), changed.Message, StringComparison.Ordinal);
            Assert.Contains(Fingerprint.Of(second), changed.Message, StringComparison.Ordinal);
            Assert.Equal($"db.internal:7433 {Hex.FromBytes(first)}\n", File.ReadAllText(path));

            // Accepting the new key rewrites the line in place.
            reopened.Replace("db.internal", second);
            Assert.Equal($"db.internal:7433 {Hex.FromBytes(second)}\n", File.ReadAllText(path));
            Assert.Equal(KnownServerMatch.Known, KnownServers.Open(path).Lookup("db.internal", second).Match);

            // A world-writable store is refused before it is read.
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
            Exception writable = Assert.ThrowsAny<Exception>(() => KnownServers.Open(path));
            Assert.Contains("chmod 600", writable.Message, StringComparison.Ordinal);

            // A store reached through a symbolic link is refused, whatever it points to.
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            string link = Path.Combine(directory, "linked_known_servers");
            File.CreateSymbolicLink(link, path);
            Exception linked = Assert.ThrowsAny<Exception>(() => KnownServers.Open(link));
            Assert.Contains("symbolic link", linked.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AFingerprintRefusalNamesTheExpectedShape()
    {
        foreach (string refused in new[] { "9a92d2b54a9a5402de3e65a07a5cb12a8dc6758bd8e8c2ec459563d6b2c081c4", "SHA256:abc", "MD5:9a92d2b54a9a5402de3e65a07a5cb12a8dc6758bd8e8c2ec459563d6b2c081c4", "" })
        {
            Exception error = Assert.ThrowsAny<Exception>(() => Fingerprint.Parse(refused));
            Assert.Contains("SHA256:", error.Message, StringComparison.Ordinal);
        }
    }

    private static void ForEachRow(string group, Action<JsonElement, string> check)
    {
        using JsonDocument document = Testdata.Load(VectorFile);
        var failures = new List<string>();
        int counted = 0;
        foreach (JsonElement row in document.RootElement.GetProperty("vectors").EnumerateArray())
        {
            if (row.GetProperty("group").GetString() != group)
            {
                continue;
            }

            counted++;
            string name = row.GetProperty("name").GetString()!;
            try
            {
                check(row, name);
            }
            catch (Exception failure)
            {
                failures.Add($"{name}: {failure.Message}");
            }
        }

        Assert.True(counted > 0, $"The corpus has no \"{group}\" rows. Fix: check the group name against the \"groups\" object of {VectorFile}.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {counted} \"{group}\" rows disagree:\n{string.Join("\n", failures)}");
    }

    private static TrustPathFacts FactsOf(JsonElement row) => new()
    {
        Path = "/home/ada/.hoarddb/known_servers",
        IsDirectory = row.GetProperty("target").GetString() == "directory",
        IsSymbolicLink = row.TryGetProperty("symlink", out JsonElement symlink) && symlink.GetBoolean(),
        Kind = row.GetProperty("kind").GetString() switch
        {
            "regular" => TrustPathKind.RegularFile,
            "directory" => TrustPathKind.Directory,
            _ => TrustPathKind.Other,
        },
        Mode = (UnixFileMode)Convert.ToInt32(row.GetProperty("mode").GetString(), 8),
        OwnerUid = row.GetProperty("owner").GetString() switch
        {
            "self" => 1000,
            "root" => 0,
            _ => 4321,
        },
        CurrentUid = 1000,
    };

    private static bool IsRefused(JsonElement row) =>
        row.TryGetProperty("refused", out JsonElement refused) && refused.GetBoolean();

    private static string? OptionalString(JsonElement row, string property) =>
        row.TryGetProperty(property, out JsonElement element) ? element.GetString() : null;

    private static IEnumerable<string> Strings(JsonElement array) =>
        array.EnumerateArray().Select(element => element.GetString()!);

    private static string Describe(IReadOnlyDictionary<string, string> entries) =>
        entries.Count == 0 ? "nothing" : string.Join(", ", entries.Keys);
}

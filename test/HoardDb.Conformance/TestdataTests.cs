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
using System.Text;
using System.Text.Json;
using Xunit;

namespace HoardDb.Conformance;

// Every test of the vector layer lives in this class so that the step's check,
// `dotnet test --filter Testdata`, selects all of them.
public sealed class TestdataTests
{
    [Fact]
    public void TestdataRootIsFound()
    {
        string root = Testdata.Root;

        Assert.True(Directory.Exists(root), $"Testdata.Root \"{root}\" is not a directory.");
        Assert.True(Directory.Exists(Path.Combine(root, "driver-vectors")), $"Testdata.Root \"{root}\" has no driver-vectors directory.");
        Assert.True(File.Exists(Testdata.Path("driver-vectors/ring-inputs.json")));

        using JsonDocument bsonVectors = Testdata.Load("bson-vectors/v1.json");
        Assert.Equal(JsonValueKind.Object, bsonVectors.RootElement.ValueKind);
    }

    [Fact]
    public void LargeIntegersStayExact()
    {
        using JsonDocument document = Testdata.Load("driver-vectors/ring-inputs.json");

        var bucketIds = new List<JsonElement>();
        CollectBucketIds(document.RootElement, bucketIds);
        Assert.NotEmpty(bucketIds);

        foreach (JsonElement bucketId in bucketIds)
        {
            string raw = Testdata.IntegerText(bucketId);
            Assert.Matches("^[0-9]{19}$", raw);

            ulong exact = Testdata.Ulong(bucketId);
            Assert.Equal(raw, exact.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(raw, Testdata.Decimal(bucketId).ToString(CultureInfo.InvariantCulture));
            if (exact <= long.MaxValue)
            {
                Assert.Equal(raw, Testdata.Long(bucketId).ToString(CultureInfo.InvariantCulture));
            }

            string written = WriteBucketId(raw);
            Assert.Equal($"{{\"bucket_id\":{raw}}}", written);

            using JsonDocument rewritten = JsonDocument.Parse(written);
            Assert.Equal(raw, Testdata.IntegerText(rewritten.RootElement.GetProperty("bucket_id")));
        }
    }

    [Fact]
    public void HexRoundTripsAndRefusesBadInput()
    {
        byte[] bytes = Hex.ToBytes("00ff10aB");
        Assert.Equal(new byte[] { 0x00, 0xff, 0x10, 0xab }, bytes);
        Assert.Equal("00ff10ab", Hex.FromBytes(bytes));
        Assert.Equal(string.Empty, Hex.FromBytes(Array.Empty<byte>()));

        using JsonDocument document = Testdata.Load("driver-vectors/ring-inputs.json");
        foreach (JsonElement row in document.RootElement.GetProperty("rows").EnumerateArray())
        {
            string payloadHex = row.GetProperty("payload_hex").GetString()
                ?? throw new InvalidOperationException("A ring input row has no payload_hex string.");
            Assert.Equal(payloadHex, Hex.FromBytes(Hex.ToBytes(payloadHex)));
        }

        var odd = Assert.Throws<FormatException>(() => Hex.ToBytes("abc"));
        Assert.Contains("odd", odd.Message);

        var notHex = Assert.Throws<FormatException>(() => Hex.ToBytes("0g"));
        Assert.Contains("position 1", notHex.Message);
    }

    [Fact]
    public void EveryRowIsRunOrHeld()
    {
        // The registry's own rules first: one rule per name, one disposition per row, and a hold
        // that must cite a rule already registered.
        var held = new Held();
        HeldRule uriPhaseTwo = held.Rule("uri-phase-2", "The URI vectors are phase 2 (spec section 1).");

        const string RunRow = "driver-vectors/ring-inputs.json:ring list one bucket";
        const string HeldRow = "uri-vectors/v1.json:parse a connection uri";
        const string UnknownRow = "uri-vectors/v1.json:a row nobody decided about";

        held.Run(RunRow, nameof(TestdataRootIsFound));
        held.Hold(HeldRow, uriPhaseTwo);

        Assert.Empty(held.Uncovered(new[] { RunRow, HeldRow }));
        Assert.Equal(new[] { UnknownRow }, held.Uncovered(new[] { RunRow, HeldRow, UnknownRow }));

        var duplicateRule = Assert.Throws<InvalidOperationException>(
            () => held.Rule("uri-phase-2", "A second reason for the same name."));
        Assert.Contains("uri-phase-2", duplicateRule.Message);

        var unregistered = Assert.Throws<InvalidOperationException>(
            () => held.Hold(UnknownRow, new HeldRule("uri-phase-3", "A rule nobody registered.")));
        Assert.Contains("uri-phase-3", unregistered.Message);

        var runTwice = Assert.Throws<InvalidOperationException>(
            () => held.Run(RunRow, nameof(EveryRowIsRunOrHeld)));
        Assert.Contains(RunRow, runTwice.Message);

        // The corpus-wide gate: every row of every file under testdata/ is run by exactly one named
        // test or held by exactly one registered rule, and the per-file counts are pinned so a file
        // that loses rows, or gains one nobody decided about, fails here instead of passing quietly.
        IReadOnlyList<CorpusRow> rows = Corpus.Rows;

        foreach ((string file, int count) in new (string, int)[]
        {
            ("bson-vectors/v1.json", 196),
            ("driver-vectors/consume-constants.json", 11),
            ("driver-vectors/ring-constants.json", 224),
            ("driver-vectors/ring-inputs.json", 195),
            ("driver-vectors/ring-routing.json", 78),
            ("driver-vectors/scram-argon2id.json", 16),
            ("driver-vectors/server-limits.json", 13),
            ("driver-vectors/v1.json", 329),
            ("trust-vectors/v1.json", 113),
            ("uri-vectors/v1.json", 48),
        })
        {
            Assert.Equal(count, rows.Count(row => row.File == file));
        }

        // The held counts are pinned per rule: a row that quietly moves from a run to a hold would
        // still add up per file, and a row whose hold widens would pass without this.
        Assert.Equal(1223, rows.Count);
        foreach ((string rule, int count) in new (string, int)[]
        {
            ("auth-fail-phase-1b", 6),
            ("certificate-fingerprint", 2),
            ("login-phase-1b", 11),
            ("no-request-codec", 4),
            ("not-a-ring-request", 2),
            ("reply-semantics", 6),
            ("server-canonical", 43),
            ("topology-reply", 10),
            ("uri-phase-2", 48),
        })
        {
            Assert.Equal(count, rows.Count(row => row.HeldRule == rule));
        }

        Assert.Equal(132, rows.Count(row => row.HeldRule is not null));
        Assert.Equal(1091, rows.Count(row => row.RunBy is not null));

        var registry = new Held();
        Corpus.Register(registry);
        Assert.Empty(registry.Uncovered(rows.Select(row => row.Key)));

        foreach (string rule in rows.Select(row => row.HeldRule).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            Assert.False(string.IsNullOrWhiteSpace(Corpus.ReasonOf(rule)), $"Held rule \"{rule}\" has no reason.");
        }
    }

    private static void CollectBucketIds(JsonElement element, List<JsonElement> bucketIds)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.NameEquals("bucket_id") && property.Value.ValueKind == JsonValueKind.Number)
                    {
                        bucketIds.Add(property.Value);
                    }

                    CollectBucketIds(property.Value, bucketIds);
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement child in element.EnumerateArray())
                {
                    CollectBucketIds(child, bucketIds);
                }

                break;
        }
    }

    private static string WriteBucketId(string rawNumber)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("bucket_id");
            writer.WriteRawValue(rawNumber);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

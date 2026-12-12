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
using HoardDb.Conformance.RingInputs;
using HoardDb.Trust;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Conformance;

// The nineteen intents of ring-inputs.json: requests a typed caller can build and the wire refuses,
// each with the node's own text. The name carries "Intents" so `dotnet test --filter Intents`
// selects this file; the corpus-wide gate beside it is in TestdataTests.
public sealed class IntentsTests
{
    private const string InputsFile = "driver-vectors/ring-inputs.json";
    private const string VectorsFile = "driver-vectors/v1.json";
    private const string InvalidArgument = "INVALID_ARGUMENT";

    private static readonly JsonDocument Inputs = Testdata.Load(InputsFile);
    private static readonly JsonDocument Vectors = Testdata.Load(VectorsFile);

    internal static List<JsonElement> IntentRows() =>
        Inputs.RootElement.GetProperty("intents").EnumerateArray().ToList();


    internal static List<JsonElement> RefuseRows() =>
        Vectors.RootElement.GetProperty("vectors").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "refuse")
            .ToList();

    [Fact]
    public void TheCorpusHasTheNineteenIntentsThisTestWasWrittenFor()
    {
        List<JsonElement> intents = IntentRows();
        Assert.Equal(19, intents.Count);
        Assert.Equal(19, intents.Select(row => row.GetProperty("row").GetString()).Distinct(StringComparer.Ordinal).Count());
        Assert.All(intents, intent =>
        {
            JsonElement refused = intent.GetProperty("refused");
            Assert.Equal(Intents.InvalidArgument, refused.GetProperty("code").GetInt32());
            Assert.Equal(InvalidArgument, refused.GetProperty("name").GetString());
            Assert.False(string.IsNullOrWhiteSpace(refused.GetProperty("message").GetString()));
        });
    }

    // An intent is not a second reading of the bytes: it is the row's request, byte for byte. The
    // pairing is checked here so a row that gains an intent, or an intent whose payload drifts,
    // fails by name instead of quietly proving nothing.
    [Fact]
    public void EveryIntentIsTheRequestOfItsRefusedRow()
    {
        var byName = RefuseRows().ToDictionary(
            row => row.GetProperty("name").GetString()!, StringComparer.Ordinal);

        Assert.Equal(19, IntentRows().Count(intent =>
        {
            string name = intent.GetProperty("row").GetString()!;
            Assert.True(byName.ContainsKey(name), $"The intent \"{name}\" has no refuse row of the same name in {VectorsFile}.");
            JsonElement row = byName[name];
            Assert.Equal("request", row.GetProperty("refuse").GetProperty("direction").GetString());
            Assert.Equal(
                row.GetProperty("request").GetProperty("payload_hex").GetString(),
                intent.GetProperty("payload_hex").GetString());
            Assert.Equal(
                row.GetProperty("request").GetProperty("opcode").GetInt32(),
                intent.GetProperty("opcode").GetInt32());
            return true;
        }));
    }

    // The step: every intent is refused by the encoder a caller reaches, with the row's text and
    // nothing else. A refusal that is wrapped, or worded by the driver instead, fails by name.
    [Fact]
    public void EveryIntentIsRefusedWithItsMessage()
    {
        foreach (JsonElement intent in IntentRows())
        {
            string name = intent.GetProperty("row").GetString()!;
            string expected = intent.GetProperty("refused").GetProperty("message").GetString()!;

            string? actual = RefusalOf(intent.GetProperty("intent"));
            Assert.True(
                actual is not null,
                $"{name}: the encoder accepted the intent. The wire refuses it with: {expected}");
            Assert.Equal(expected, actual);
        }
    }

    // The encoder the intent's opcode reaches, so the refusal is the one a caller gets and not a
    // second check written for the test.
    private static string? RefusalOf(JsonElement intent)
    {
        try
        {
            Encode(intent);
            return null;
        }
        catch (CanonicalException refusal)
        {
            return refusal.Message;
        }
        catch (KeyedException refusal)
        {
            return refusal.Message;
        }
    }

    private static void Encode(JsonElement intent)
    {
        int opcode = intent.GetProperty("opcode").GetInt32();
        switch (opcode)
        {
            case Constants.Opcode.OpRingList:
                Canonical.EncodeList(ListOf(intent.GetProperty("list")));
                return;

            case Constants.Opcode.OpRingCount:
                Canonical.EncodeCount(CountOf(intent.GetProperty("count")));
                return;

            case Constants.Opcode.OpRingAdmin:
                Canonical.EncodeAdmin(AdminOf(intent.GetProperty("admin")));
                return;

            case Constants.Opcode.OpRingKeyed:
                KeyedRead.Encode(
                    KeyedInputs.PrologueOf(intent.GetProperty("prologue")),
                    KeyedInputs.ReadOf(intent.GetProperty("read")));
                return;

            case Constants.Opcode.OpRingBatch:
                Batch.Encode(new RingBatchRequest
                {
                    Prologue = KeyedInputs.PrologueOf(intent.GetProperty("prologue")),
                    Ops = intent.GetProperty("ops").EnumerateArray().Select(KeyedInputs.WriteOf).ToList(),
                });
                return;

            case Constants.Opcode.OpRingGetMany:
                GetMany.Encode(new RingGetManyRequest
                {
                    Prologue = KeyedInputs.PrologueOf(intent.GetProperty("prologue")),
                    Reads = intent.GetProperty("reads").EnumerateArray().Select(KeyedInputs.ReadOf).ToList(),
                });
                return;

            default:
                throw new InvalidOperationException(
                    $"The intent \"{intent.GetProperty("row").GetString()}\" names opcode {opcode}, which this test does not encode. " +
                    "Fix: add the opcode here with its step, or hold the intent by a rule.");
        }
    }

    private static RingListRequest ListOf(JsonElement list)
    {
        var request = new RingListRequest
        {
            Database = list.GetProperty("database").GetString()!,
            Bucket = list.GetProperty("bucket").GetString()!,
        };

        if (list.TryGetProperty("fields", out JsonElement fields))
        {
            request.Fields = fields.EnumerateArray().Select(name => name.GetString()!).ToList();
        }

        if (list.TryGetProperty("limit", out JsonElement limit))
        {
            request.Limit = (int)Testdata.Long(limit);
        }

        return request;
    }

    private static RingCountRequest CountOf(JsonElement count) => new()
    {
        Database = count.GetProperty("database").GetString()!,
        Bucket = count.GetProperty("bucket").GetString()!,
    };

    private static RingAdminRequest AdminOf(JsonElement admin)
    {
        var request = new RingAdminRequest { Cmd = admin.GetProperty("cmd").GetString()! };
        if (admin.TryGetProperty("database", out JsonElement database))
        {
            request.Database = database.GetString()!;
        }

        if (admin.TryGetProperty("name", out JsonElement name))
        {
            request.Name = name.GetString()!;
        }

        if (admin.TryGetProperty("bucket", out JsonElement bucket))
        {
            request.Bucket = bucket.GetString()!;
        }

        if (admin.TryGetProperty("add", out JsonElement add))
        {
            request.Add = add.EnumerateArray().Select(field => new RingFieldDecl
            {
                Name = field.GetProperty("name").GetString()!,
                Type = field.GetProperty("type").GetString()!,
            }).ToList();
        }

        if (admin.TryGetProperty("drop", out JsonElement drop))
        {
            request.Drop = drop.EnumerateArray().Select(field => field.GetString()!).ToList();
        }

        if (admin.TryGetProperty("slot", out JsonElement slot))
        {
            request.Slot = (int)Testdata.Long(slot);
        }

        if (admin.TryGetProperty("node_id", out JsonElement nodeID))
        {
            request.NodeID = nodeID.GetString()!;
        }

        if (admin.TryGetProperty("data_addr", out JsonElement dataAddr))
        {
            request.DataAddr = dataAddr.GetString()!;
        }

        if (admin.TryGetProperty("witness", out JsonElement witness))
        {
            request.Witness = witness.GetBoolean();
        }

        return request;
    }
}

// The refused rows of v1.json that this step replays: every reply and error the corpus refuses is
// refused by the decoder, and every error frame the corpus decodes is decoded.
public sealed class RefusedRowsTests
{
    private const int ErrorOpcode = 162;
    private const int ClusterProbeReplyOpcode = 155;
    private const string VectorsFile = "driver-vectors/v1.json";

    private static readonly JsonDocument Vectors = Testdata.Load(VectorsFile);

    private static List<JsonElement> Rows() =>
        Vectors.RootElement.GetProperty("vectors").EnumerateArray().ToList();

    [Fact]
    public void EveryRefusedReplyOrErrorIsRefused()
    {
        List<JsonElement> rows = Rows()
            .Where(row => row.GetProperty("kind").GetString() == "refuse"
                && row.GetProperty("refuse").GetProperty("direction").GetString() != "request")
            .ToList();

        // Sixteen of the twenty-eight refuse on a body or a cross-member rule this step does not
        // model; the catalogue holds them by name, and this test replays the other twelve.
        rows = rows.Where(row => !Corpus.TopologyReplyRows.Contains(row.GetProperty("name").GetString()!)
            && !Corpus.ReplySemanticsRows.Contains(row.GetProperty("name").GetString()!)).ToList();

        Assert.Equal(12, rows.Count);
        var accepted = new List<string>();
        foreach (JsonElement row in rows)
        {
            byte[] payload = Hex.ToBytes(row.GetProperty("response").GetProperty("payload_hex").GetString()!);
            int opcode = row.GetProperty("response").GetProperty("opcode").GetInt32();
            try
            {
                if (opcode == Constants.Opcode.OpRingReply)
                {
                    Reply.Decode(payload);
                }
                else if (opcode == ErrorOpcode)
                {
                    ErrorFrame.Decode(payload);
                }
                else if (opcode == ClusterProbeReplyOpcode)
                {
                    ClusterProbeReply.Decode(payload);
                }
                else
                {
                    throw new InvalidOperationException(
                        $"The row \"{row.GetProperty("name").GetString()}\" answers opcode {opcode}, which this test does not decode. " +
                        "Fix: add the decoder here with its step, or hold the row by a rule.");
                }

                accepted.Add(row.GetProperty("name").GetString()!);
            }
            catch (ReplyException)
            {
            }
            catch (ErrorFrameException)
            {
            }
        }

        Assert.True(
            accepted.Count == 0,
            "The corpus refuses these replies and the decoders read them: " + string.Join("; ", accepted));
    }

    // The error frames of the `decode` group: the frame parses and its payload is the error the row
    // names. AUTH_FAIL frames carry no decoder until the login of phase 1b, so they are not here.
    [Fact]
    public void EveryDecodedErrorFrameIsTheErrorTheRowNames()
    {
        List<JsonElement> rows = Rows()
            .Where(row => row.GetProperty("group").GetString() == "decode"
                && row.GetProperty("expect").GetProperty("result").GetString() == "error")
            .ToList();

        Assert.Equal(9, rows.Count);
        foreach (JsonElement row in rows)
        {
            string name = row.GetProperty("name").GetString()!;
            Frame frame = Frame.Decode(Hex.ToBytes(row.GetProperty("frame_hex").GetString()!));
            ErrorFrame error = ErrorFrame.Decode(frame.Payload);
            JsonElement expect = row.GetProperty("expect");

            Assert.Equal(expect.GetProperty("code").GetInt32(), error.WireCode ?? 0);
            Assert.Equal(expect.GetProperty("name").GetString(), error.CodeName);
            Assert.Equal(expect.GetProperty("request_id_zero").GetBoolean(), frame.RequestId.ToArray().All(value => value == 0));
            if (expect.TryGetProperty("message_contains", out JsonElement contains))
            {
                foreach (JsonElement text in contains.EnumerateArray())
                {
                    Assert.Contains(text.GetString()!, error.Message);
                }
            }
        }
    }
}

// The `trust` rows of v1.json: the file text parses to the entries the row names, or is refused
// with the text the row names. The two rows that fingerprint a certificate PEM are held, because
// no phase-1a code parses a certificate's subject public key.
public sealed class TrustRowsTests
{
    private static readonly JsonDocument Vectors = Testdata.Load("driver-vectors/v1.json");

    [Fact]
    public void EveryKnownServersRowIsParsedAsTheCorpusSays()
    {
        List<JsonElement> rows = Vectors.RootElement.GetProperty("vectors").EnumerateArray()
            .Where(row => row.GetProperty("group").GetString() == "trust" && row.TryGetProperty("known_servers", out _))
            .ToList();

        Assert.Equal(7, rows.Count);
        foreach (JsonElement row in rows)
        {
            string name = row.GetProperty("name").GetString()!;
            JsonElement knownServers = row.GetProperty("known_servers");
            string text = knownServers.GetProperty("file_text").GetString()!;

            if (knownServers.TryGetProperty("error_contains", out JsonElement contains))
            {
                InvalidDataException refusal = Assert.Throws<InvalidDataException>(
                    () => KnownServers.ParseText(text, name));
                Assert.Contains(contains.GetString()!, refusal.Message);
                continue;
            }

            IReadOnlyDictionary<string, string> parsed = KnownServers.ParseText(text, name);
            IReadOnlyDictionary<string, string> expected = knownServers.GetProperty("entries").EnumerateObject()
                .ToDictionary(entry => entry.Name, entry => entry.Value.GetString()!, StringComparer.Ordinal);
            Assert.Equal(expected, parsed);
        }
    }
}

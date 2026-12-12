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
using System.Text.Json;
using HoardDb.Bson;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Conformance;

// The `ring` exchange rows of driver-vectors/v1.json (step D10): every reply decodes and re-encodes
// to its payload_hex and reads as its payload_json, and every code of ring-constants.json maps to
// exactly one error class. The class name carries "Exchange" so the step's check,
// `dotnet test --filter Exchange`, selects it.
public sealed class ExchangeTests
{
    private const int RingExchangeRows = 191;
    private const int RingReplyOpcode = 223;
    private const int ErrorOpcode = 162;
    private const int ClusterProbeReplyOpcode = 155;

    // The class of every code the wire registers. It is written here, not read from the driver, so
    // that changing a mapping has to change this table too.
    private static readonly Dictionary<string, ErrorClass> ClassesByCodeName = new(StringComparer.Ordinal)
    {
        ["NOT_FOUND"] = ErrorClass.NotFound,
        ["PERMISSION_DENIED"] = ErrorClass.Permission,
        ["INVALID_ARGUMENT"] = ErrorClass.Invalid,
        ["UNAVAILABLE"] = ErrorClass.Unavailable,
        ["RESULT_TOO_LARGE"] = ErrorClass.TooLarge,
        ["FIELD_TYPE"] = ErrorClass.Invalid,
        ["DOCUMENT_EXISTS"] = ErrorClass.Exists,
        ["NOT_OWNER"] = ErrorClass.Moved,
        ["STALE_EPOCH"] = ErrorClass.Moved,
        ["OWNER_DOWN"] = ErrorClass.Unavailable,
        ["NO_QUORUM"] = ErrorClass.Unavailable,
        ["RF_UNSUPPORTED"] = ErrorClass.Invalid,
        ["LEASE_LAPSED"] = ErrorClass.Unavailable,
        ["EPOCH_FENCED"] = ErrorClass.Cluster,
        ["SEQ_GAP"] = ErrorClass.Cluster,
        ["LOG_BELOW_HORIZON"] = ErrorClass.Cluster,
        ["STATE_MOVED"] = ErrorClass.Conflict,
        ["CONFLICT"] = ErrorClass.Conflict,
        ["CLUSTER_MISMATCH"] = ErrorClass.Cluster,
        ["NOT_A_DATA_NODE"] = ErrorClass.Cluster,
        ["SCHEMA_NOT_CURRENT"] = ErrorClass.Schema,
        ["BUCKET_DROPPING"] = ErrorClass.Unavailable,
        ["DECL_UNAVAILABLE"] = ErrorClass.Unavailable,
        ["BUCKET_EXISTS"] = ErrorClass.Exists,
        ["RESERVED_NAME"] = ErrorClass.Invalid,
        ["BUCKET_ID_COLLISION"] = ErrorClass.Conflict,
        ["SEED_NOT_HELD"] = ErrorClass.Conflict,
        ["REPLACE_TARGET_HAS_DATA"] = ErrorClass.Conflict,
        ["MINT_FAILED"] = ErrorClass.Unavailable,
        ["CORRUPT_KEY"] = ErrorClass.Corrupt,
        ["SEED_HELD"] = ErrorClass.Conflict,
        ["USER_EXISTS"] = ErrorClass.Exists,
        ["STOPPING"] = ErrorClass.Unavailable,
    };

    private static List<JsonElement> RingExchanges()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/v1.json");
        return file.RootElement.GetProperty("vectors").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "exchange" && row.GetProperty("group").GetString() == "ring")
            .Select(row => row.Clone())
            .ToList();
    }

    // The row counts are the ones this test was written for: a row that disappears from the corpus
    // must turn the suite red instead of passing quietly.
    [Fact]
    public void TheRingExchangeRowsAreTheOnesThisTestWasWrittenFor()
    {
        List<JsonElement> rows = RingExchanges();

        Assert.Equal(RingExchangeRows, rows.Count);
        Assert.Equal(114, rows.Count(row => Opcode(row, "response") == RingReplyOpcode));
        Assert.Equal(76, rows.Count(row => Opcode(row, "response") == ErrorOpcode));
        Assert.Equal(1, rows.Count(row => Opcode(row, "response") == ClusterProbeReplyOpcode));

        // None of the ring rows varies from run to run, and none carries an additive or an absent
        // field. A row that starts to needs its own handling, so it must fail here rather than pass.
        Assert.All(rows, row =>
        {
            JsonElement response = row.GetProperty("response");
            Assert.Empty(response.GetProperty("vary").EnumerateArray());
            Assert.Empty(response.GetProperty("additive_fields").EnumerateArray());
            Assert.Empty(response.GetProperty("absent_fields").EnumerateArray());
        });
    }

    // Every RING_REPLY: the decode keeps the wire order, re-encodes to the same bytes, and every
    // member reads back as the payload_json the row records.
    [Fact]
    public void EveryRingReplyDecodesAndWritesBackItsBytes()
    {
        List<JsonElement> rows = RingExchanges()
            .Where(row => Opcode(row, "response") == RingReplyOpcode)
            .ToList();
        Assert.Equal(114, rows.Count);

        foreach (JsonElement row in rows)
        {
            string name = Name(row);
            JsonElement response = row.GetProperty("response");
            byte[] payload = Hex.ToBytes(response.GetProperty("payload_hex").GetString()!);

            Reply reply = Reply.Decode(payload);
            Assert.Equal(response.GetProperty("payload_hex").GetString(), Hex.FromBytes(reply.Encode()));

            if (!response.TryGetProperty("payload_json", out JsonElement json))
            {
                // The batch of 255 answers and the three topology replies are too large for the row's
                // JSON; their bytes above are the whole check.
                continue;
            }

            Assert.Equal(
                json.EnumerateObject().Select(member => member.Name).ToList(),
                reply.Payload.Select(member => member.Key).ToList());
            CompareMembers(json, reply, name);
        }
    }

    // Every ERROR reply: the code, its name, its class, the message, the detail and the write_outcome
    // decode, and the frame writes back to the same bytes in the canonical member order.
    [Fact]
    public void EveryErrorFrameDecodesAndWritesBackItsBytes()
    {
        List<JsonElement> rows = RingExchanges()
            .Where(row => Opcode(row, "response") == ErrorOpcode)
            .ToList();
        Assert.Equal(76, rows.Count);

        foreach (JsonElement row in rows)
        {
            string name = Name(row);
            JsonElement response = row.GetProperty("response");
            byte[] payload = Hex.ToBytes(response.GetProperty("payload_hex").GetString()!);
            JsonElement json = response.GetProperty("payload_json");

            ErrorFrame frame = ErrorFrame.Decode(payload);

            Assert.Equal(response.GetProperty("payload_hex").GetString(), Hex.FromBytes(frame.Encode()));
            Assert.Equal(NumberInt(json.GetProperty("code")), frame.WireCode);
            Assert.Equal(NumberInt(json.GetProperty("code")), frame.Code);
            Assert.Equal(json.GetProperty("message").GetString(), frame.Message);
            Assert.Equal(ClassesByCodeName[frame.CodeName], frame.Class);

            if (json.TryGetProperty("detail", out JsonElement detail))
            {
                Assert.NotNull(frame.Detail);
                SameJsonDocument(detail, frame.Detail, $"{name}: the detail");
            }
            else
            {
                Assert.Null(frame.Detail);
            }

            Assert.Equal(
                json.TryGetProperty("write_outcome", out JsonElement outcome) ? outcome.GetString() : null,
                frame.WriteOutcome);
        }
    }

    // The one cluster probe reply: the 30-byte envelope, then the echoed nonce, the member state byte
    // and the applied state sequence. A driver that reads the body at the wrong offset still writes
    // it back, so the fields are held to the row's notes.
    [Fact]
    public void TheClusterProbeReplyIsTheEnvelopeAndItsBody()
    {
        JsonElement row = Assert.Single(RingExchanges(), candidate => Opcode(candidate, "response") == ClusterProbeReplyOpcode);
        byte[] payload = Hex.ToBytes(row.GetProperty("response").GetProperty("payload_hex").GetString()!);

        ClusterProbeReply reply = ClusterProbeReply.Decode(payload);

        Assert.Equal(ClusterProbeReply.EnvelopeSize + ClusterProbeReply.BodyLength, payload.Length);
        Assert.Equal(ClusterProbeReply.EnvelopeVersion, reply.Version);
        Assert.Equal(ClusterProbeReply.ProbeReplyKind, reply.Kind);
        Assert.Equal(4UL, reply.Epoch);
        Assert.Equal(9UL, reply.StateSeq);
        Assert.Equal((ushort)0, reply.Flags);
        Assert.Equal((ushort)0, reply.Slot);
        Assert.Equal(0UL, reply.DatabaseId);
        Assert.Equal(0x0102030405060708UL, reply.Nonce);
        Assert.Equal((byte)2, reply.State);
        Assert.Equal(9UL, reply.AppliedStateSeq);
        Assert.Equal(Hex.FromBytes(payload), Hex.FromBytes(reply.Encode()));
    }

    // Every code of ring-constants.json maps to exactly one class, a code added to the wire without a
    // line in the table fails here, and every class still has codes to name.
    [Fact]
    public void EveryRegisteredCodeMapsToOneClass()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/ring-constants.json");
        List<JsonElement> codes = file.RootElement.GetProperty("codes").EnumerateArray().ToList();

        Assert.Equal(33, codes.Count);
        Assert.Equal(33, Constants.Codes.Count);
        Assert.Equal(codes.Count, ClassesByCodeName.Count);

        foreach (JsonElement code in codes)
        {
            int number = (int)Testdata.Long(code.GetProperty("value"));
            string name = code.GetProperty("name").GetString()!;
            CodeSpec spec = Constants.Codes.Single(candidate => candidate.Value == number);
            Assert.Equal(name, spec.Name);
            Assert.True(ClassesByCodeName.ContainsKey(name), $"{name} has no class in the table this test holds.");
            Assert.Equal(name, Codes.NameOf(number));
            Assert.Equal(name, Codes.Describe(number));
            Assert.Equal(ClassesByCodeName[name], Codes.ClassOf(number));
            Assert.NotEqual(ErrorClass.Unknown, Codes.ClassOf(number));
            Assert.True(Codes.IsRegistered(number));
        }

        // Every class is used by at least one code of the wire, so a class cannot quietly lose its
        // codes, and no registered code falls into the unknown fallback.
        var everyCode = Enumerable.Range(0, 17)
            .Concat(codes.Select(code => (int)Testdata.Long(code.GetProperty("value"))))
            .ToList();
        foreach (ErrorClass errorClass in Enum.GetValues<ErrorClass>().Where(candidate => candidate != ErrorClass.Unknown))
        {
            Assert.Contains(everyCode, number => Codes.ClassOf(number) == errorClass);
        }

        Assert.DoesNotContain(codes, code => Codes.ClassOf((int)Testdata.Long(code.GetProperty("value"))) == ErrorClass.Unknown);
    }

    // The codes outside the registry keep the name driver-spec section 1.4 gives them, and a number
    // this driver does not list at all is the documented fallback: no throw, a name that says the
    // number, and the Unknown class.
    [Theory]
    [InlineData(0, "OK", ErrorClass.Internal)]
    [InlineData(2, "ALREADY_EXISTS", ErrorClass.Exists)]
    [InlineData(5, "INTERNAL", ErrorClass.Internal)]
    [InlineData(7, "TIMEOUT", ErrorClass.Timeout)]
    [InlineData(10, "UNSUPPORTED_VERSION", ErrorClass.UnsupportedVersion)]
    [InlineData(13, "OVERLOADED", ErrorClass.Overloaded)]
    [InlineData(15, "DUPLICATE_KEY", ErrorClass.Exists)]
    [InlineData(17, "UNKNOWN(17)", ErrorClass.Unknown)]
    [InlineData(45, "UNKNOWN(45)", ErrorClass.Unknown)]
    [InlineData(1000, "UNKNOWN(1000)", ErrorClass.Unknown)]
    public void ACodeOutsideTheRegistryHasADefinedNameAndClass(int code, string name, ErrorClass errorClass)
    {
        Assert.Equal(name, Codes.Describe(code));
        Assert.Equal(errorClass, Codes.ClassOf(code));
        Assert.False(Codes.IsRegistered(code));

        if (name.StartsWith("UNKNOWN(", StringComparison.Ordinal))
        {
            Assert.Null(Codes.NameOf(code));
        }
        else
        {
            Assert.Equal(name, Codes.NameOf(code));
        }
    }

    // A code 0 or an absent code is INTERNAL, never success (driver-spec section 1.4).
    [Fact]
    public void AnErrorWithNoCodeIsInternal()
    {
        byte[] payload = BsonWriter.Write(new BsonDocument { ["message"] = "the request could not be decoded" });

        ErrorFrame frame = ErrorFrame.Decode(payload);

        Assert.Null(frame.WireCode);
        Assert.Equal(Codes.Internal, frame.Code);
        Assert.Equal("INTERNAL", frame.CodeName);
        Assert.Equal(ErrorClass.Internal, frame.Class);

        byte[] zero = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(0),
            ["message"] = "the request could not be decoded",
        });
        Assert.Equal(0, ErrorFrame.Decode(zero).WireCode);
        Assert.Equal(Codes.Internal, ErrorFrame.Decode(zero).Code);
    }

    // A code this driver does not list decodes and keeps the server's text and number: the fallback
    // is a value, never a throw.
    [Fact]
    public void AnUnknownCodeKeepsItsNumberAndMessage()
    {
        byte[] payload = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(45),
            ["message"] = "the node is doing something this driver has not learned about",
        });

        ErrorFrame frame = ErrorFrame.Decode(payload);

        Assert.Equal(45, frame.WireCode);
        Assert.Equal(45, frame.Code);
        Assert.Equal("UNKNOWN(45)", frame.CodeName);
        Assert.Equal(ErrorClass.Unknown, frame.Class);
        Assert.Equal("the node is doing something this driver has not learned about", frame.Message);
        Assert.Equal(Hex.FromBytes(payload), Hex.FromBytes(frame.Encode()));
    }

    // A member written twice is refused rather than silently collapsed to the second value: the
    // reader keeps one of them, and the byte-exact check is what catches the difference.
    [Fact]
    public void ARepeatedMemberIsRefused()
    {
        byte[] payload = Document(
            Element(0x10, "code", [1, 0, 0, 0]),
            Element(0x02, "message", Text("a")),
            Element(0x02, "message", Text("b")));

        Assert.Throws<ErrorFrameException>(() => ErrorFrame.Decode(payload));

        static byte[] Text(string text)
        {
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(text);
            return [.. new byte[] { (byte)(utf8.Length + 1), 0, 0, 0 }, .. utf8, 0];
        }

        static byte[] Element(byte type, string name, byte[] value) =>
            [.. new byte[] { type }, .. System.Text.Encoding.UTF8.GetBytes(name), 0, .. value];

        static byte[] Document(params byte[][] elements)
        {
            var body = new List<byte>();
            foreach (byte[] element in elements)
            {
                body.AddRange(element);
            }

            int length = 4 + body.Count + 1;
            var document = new byte[length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(document, length);
            body.CopyTo(document, 4);
            return document;
        }
    }

    // The envelope is read leniently on purpose (an unknown top-level member is skipped, cut-over gap
    // A10), but the answer inside it is not: a batch answer is ringAnswer's table and a member outside
    // it is refused rather than dropped. Without this row the leniency above hides a typo in an answer.
    [Fact]
    public void AnAnswerWithAMemberOutsideItsTableIsRefused()
    {
        byte[] error = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(1),
            ["message"] = "no such document",
        });
        var answer = new BsonDocument
        {
            ["error"] = BsonValue.FromBinary(0, error),
            ["colour"] = BsonValue.FromString("red"),
        };
        byte[] payload = BsonWriter.Write(new BsonDocument
        {
            ["outcome"] = BsonValue.FromString("partial"),
            ["answers"] = BsonValue.FromArray([BsonValue.FromDocument(answer)]),
        });

        ReplyException refusal = Assert.Throws<ReplyException>(() => Reply.Decode(payload));
        Assert.Contains("colour", refusal.Message, StringComparison.Ordinal);
    }

    // The canonical layout is a rule, not a coincidence of the corpus: a reply whose members are out
    // of order, an error whose write_outcome is not last, a detail on a code that defines none, and a
    // write_outcome outside the three words are refused with the fix in the message.
    [Fact]
    public void AReplyOrAnErrorOutsideItsCanonicalLayoutIsRefused()
    {
        JsonElement replyRow = RingExchanges().First(row =>
            Opcode(row, "response") == RingReplyOpcode
            && row.GetProperty("response").TryGetProperty("payload_json", out JsonElement json)
            && json.TryGetProperty("epoch", out _)
            && json.TryGetProperty("state_seq", out _));
        BsonDocument document = BsonReader.Read(Hex.ToBytes(
            replyRow.GetProperty("response").GetProperty("payload_hex").GetString()!));
        var reordered = new BsonDocument();
        foreach (KeyValuePair<string, BsonValue> member in document)
        {
            if (member.Key != "epoch")
            {
                reordered[member.Key] = member.Value;
            }
        }

        reordered["epoch"] = document["epoch"];
        ReplyException outOfOrder = Assert.Throws<ReplyException>(() => Reply.Decode(BsonWriter.Write(reordered)));
        Assert.Contains("canonical", outOfOrder.Message, StringComparison.Ordinal);

        byte[] misplacedOutcome = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(6),
            ["message"] = "the owner is down",
            ["write_outcome"] = "not_applied",
            ["detail"] = BsonValue.FromDocument(new BsonDocument { ["owner"] = "node-b", ["missing_slots"] = 3 }),
        });
        ErrorFrameException misplaced = Assert.Throws<ErrorFrameException>(() => ErrorFrame.Decode(misplacedOutcome));
        Assert.Contains("out of order", misplaced.Message, StringComparison.Ordinal);
        Assert.Contains("detail", misplaced.Message, StringComparison.Ordinal);

        byte[] noShape = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(44),
            ["message"] = "the node is stopping",
            ["detail"] = BsonValue.FromDocument(new BsonDocument { ["why"] = "shutdown" }),
        });
        Assert.Throws<ErrorFrameException>(() => ErrorFrame.Decode(noShape));

        byte[] unknownWord = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromInt32(6),
            ["message"] = "the owner is down",
            ["write_outcome"] = "possibly",
        });
        Assert.Throws<ErrorFrameException>(() => ErrorFrame.Decode(unknownWord));

        byte[] fractionalCode = BsonWriter.Write(new BsonDocument
        {
            ["code"] = BsonValue.FromDouble(1.5),
            ["message"] = "the document was not found",
        });
        Assert.Throws<ErrorFrameException>(() => ErrorFrame.Decode(fractionalCode));
    }

    // The typed members are the accessors later steps call; each is held to the member the row wrote,
    // and a member the row lacks must read as absent.
    private static void CompareMembers(JsonElement json, Reply reply, string name)
    {
        foreach (JsonProperty member in json.EnumerateObject())
        {
            string path = $"{name}: the reply's \"{member.Name}\"";
            switch (member.Name)
            {
                case "write_outcome":
                    Same(member.Value.GetString(), reply.WriteOutcome, path);
                    break;
                case "copies_confirmed":
                    Same(Extended(member.Value), reply.CopiesConfirmed, path);
                    break;
                case "served_by":
                    Same(member.Value.GetString(), reply.ServedBy, path);
                    break;
                case "position":
                    Same(member.Value.GetString(), reply.Position?.ToString(), path);
                    break;
                case "id":
                    Assert.NotNull(reply.Id);
                    if (member.Value.ValueKind == JsonValueKind.String)
                    {
                        Assert.Equal(BsonType.String, reply.Id.Type);
                        Same(member.Value.GetString(), reply.Id.AsString(), path);
                    }
                    else
                    {
                        // A binary id's bytes are held by the payload's byte-exact re-encode above.
                        Assert.Equal(BsonType.Binary, reply.Id.Type);
                    }

                    break;
                case "found":
                    Same(member.Value.GetBoolean(), reply.Found, path);
                    break;
                case "elements":
                    Same(ExtendedArray(member.Value), reply.Elements, path);
                    break;
                case "keys":
                    Same(ExtendedArray(member.Value), reply.Keys, path);
                    break;
                case "priorities":
                    Same(ExtendedArray(member.Value), reply.Priorities, path);
                    break;
                case "scores":
                    Same(ExtendedArray(member.Value), reply.Scores, path);
                    break;
                case "scanned":
                    Same(Extended(member.Value), reply.Scanned, path);
                    break;
                case "skipped":
                    Same(Extended(member.Value), reply.Skipped, path);
                    break;
                case "entries":
                    Same(Extended(member.Value), reply.Entries, path);
                    break;
                case "lease":
                    Same(Extended(member.Value), reply.Lease, path);
                    break;
                case "count":
                    Same(Extended(member.Value), reply.Count, path);
                    break;
                case "more":
                    Assert.Equal(member.Value.GetBoolean(), reply.More);
                    break;
                case "cursor":
                    Same(Extended(member.Value), reply.Cursor, path);
                    break;
                case "deduped":
                    Assert.Equal(member.Value.GetBoolean(), reply.Deduped);
                    break;
                case "reason":
                    Same(member.Value.GetString(), reply.Reason, path);
                    break;
                case "guard_field":
                    Same(member.Value.GetString(), reply.GuardField, path);
                    break;
                case "document":
                    Same(Extended(member.Value), reply.Document, path);
                    break;
                case "document_truncated":
                    Assert.Equal(member.Value.GetBoolean(), reply.DocumentTruncated);
                    break;
                case "epoch":
                    Same(Extended(member.Value), reply.Epoch, path);
                    break;
                case "state_seq":
                    Same(Extended(member.Value), reply.StateSeq, path);
                    break;
                case "outcome":
                    Same(member.Value.GetString(), reply.Outcome, path);
                    break;
                case "answers":
                    SameAnswers(member.Value, reply.Answers, path);
                    break;
                case "expanded":
                    Same(ExtendedArray(member.Value), reply.Expanded, path);
                    break;
                case "expand_filtered":
                    Same(Extended(member.Value), reply.ExpandFiltered, path);
                    break;
                case "served_from":
                    Same(member.Value.GetString(), reply.ServedFrom, path);
                    break;
                case "aggregate":
                    Same(Extended(member.Value), reply.Aggregate, path);
                    break;
                default:
                    // An admin reply member: this step decodes it and writes it back unchanged; the
                    // typed accessors for the admin replies arrive with the admin verbs in phase 2.
                    BsonValue? value = reply.Member(member.Name);
                    Assert.NotNull(value);
                    SameJson(member.Value, value, path);
                    break;
            }
        }

        Assert.Equal(json.TryGetProperty("served_by", out _), reply.ServedBy is not null);
        Assert.Equal(json.TryGetProperty("count", out _), reply.Count is not null);
        Assert.Equal(json.TryGetProperty("epoch", out _), reply.Epoch is not null);
        Assert.Equal(json.TryGetProperty("more", out JsonElement more) && more.GetBoolean(), reply.More);
    }

    private static void SameAnswers(JsonElement expected, IReadOnlyList<ReplyAnswer> answers, string path)
    {
        Assert.Equal(expected.GetArrayLength(), answers.Count);
        int index = 0;
        foreach (JsonElement answer in expected.EnumerateArray())
        {
            string at = $"{path}[{index}]";
            if (answer.TryGetProperty("reply", out JsonElement reply))
            {
                Assert.NotNull(answers[index].Reply);
                Assert.Null(answers[index].Error);
                Assert.True(
                    Convert.ToHexStringLower(Convert.FromBase64String(reply.GetProperty("$binary").GetProperty("base64").GetString()!)) ==
                    Hex.FromBytes(answers[index].Reply!.Encode()),
                    at);
            }
            else
            {
                Assert.NotNull(answers[index].Error);
                Assert.Null(answers[index].Reply);
                JsonElement error = answer.GetProperty("error");
                Assert.True(
                    Convert.ToHexStringLower(Convert.FromBase64String(error.GetProperty("$binary").GetProperty("base64").GetString()!)) ==
                    Hex.FromBytes(answers[index].Error!.Encode()),
                    at);
            }

            index++;
        }
    }

    // The extended JSON of the corpus: a $-tagged object is one BSON value, any other object is a
    // document, an array keeps its order.
    private static object? Extended(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.Array => ExtendedArray(element),
        JsonValueKind.Object => ExtendedObject(element),
        _ => throw new InvalidOperationException($"A vector value of kind {element.ValueKind} has no form this test reads."),
    };

    private static object ExtendedObject(JsonElement element)
    {
        JsonProperty first = element.EnumerateObject().First();
        if (!first.Name.StartsWith('$') || element.EnumerateObject().Count() != 1)
        {
            throw new InvalidOperationException(
                "A document member is compared with SameJson and its row's member order, not here. " +
                "Fix: compare documents through SameJson(JsonElement, BsonValue).");
        }

        return first.Name switch
        {
            "$numberInt" => int.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture),
            "$numberLong" => long.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture),
            "$numberDouble" => double.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture),
            "$binary" => Convert.FromBase64String(first.Value.GetProperty("base64").GetString()!),
            _ => throw UnreadTag(first.Name),
        };

        static InvalidOperationException UnreadTag(string tag) =>
            new($"The vector tag \"{tag}\" has no form this test reads. Fix: add it here, with the BSON type it stands for.");
    }

    private static List<object?> ExtendedArray(JsonElement element) =>
        element.EnumerateArray().Select(Extended).ToList();

    // A JSON extended value against the BSON value the reply decoded: the type and the value, and for
    // a binary value its type only (the bytes are held by the byte-exact re-encode and the accessors).
    private static void SameJson(JsonElement expected, BsonValue actual, string path)
    {
        Assert.False(string.IsNullOrEmpty(path));
        switch (expected.ValueKind)
        {
            case JsonValueKind.String:
                Assert.Equal(BsonType.String, actual.Type);
                Assert.Equal(expected.GetString(), actual.AsString());
                return;
            case JsonValueKind.True:
            case JsonValueKind.False:
                Assert.Equal(BsonType.Boolean, actual.Type);
                Assert.Equal(expected.GetBoolean(), actual.AsBoolean());
                return;
            case JsonValueKind.Array:
                Assert.Equal(BsonType.Array, actual.Type);
                IReadOnlyList<BsonValue> items = actual.AsArray();
                Assert.Equal(expected.GetArrayLength(), items.Count);
                int index = 0;
                foreach (JsonElement item in expected.EnumerateArray())
                {
                    SameJson(item, items[index], $"{path}[{index}]");
                    index++;
                }

                return;
            case JsonValueKind.Object:
                JsonProperty first = expected.EnumerateObject().First();
                if (first.Name.StartsWith('$') && expected.EnumerateObject().Count() == 1)
                {
                    switch (first.Name)
                    {
                        case "$numberInt":
                            Assert.Equal(BsonType.Int32, actual.Type);
                            Assert.Equal(int.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture), actual.AsInt32());
                            return;
                        case "$numberLong":
                            Assert.Equal(BsonType.Int64, actual.Type);
                            Assert.Equal(long.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture), actual.AsInt64());
                            return;
                        case "$numberDouble":
                            Assert.Equal(BsonType.Double, actual.Type);
                            Assert.Equal(double.Parse(first.Value.GetString()!, CultureInfo.InvariantCulture), actual.AsDouble());
                            return;
                        case "$binary":
                            Assert.Equal(BsonType.Binary, actual.Type);
                            return;
                        default:
                            throw new InvalidOperationException($"The vector tag \"{first.Name}\" has no BSON form this test reads.");
                    }
                }

                Assert.Equal(BsonType.Document, actual.Type);
                SameJsonDocument(expected, actual.AsDocument(), path);
                return;
            default:
                throw new InvalidOperationException($"A vector value of kind {expected.ValueKind} has no BSON form this test reads.");
        }
    }

    // Documents are compared field by field, never by their bytes (normalisation 3), and an array
    // keeps its order. A member repeated or reordered in the bytes is caught by the byte-exact
    // re-encode, which is the check that can see it.
    private static void SameJsonDocument(JsonElement expected, BsonDocument actual, string path)
    {
        Assert.Equal(expected.EnumerateObject().Count(), actual.Count);
        foreach (JsonProperty member in expected.EnumerateObject())
        {
            Assert.True(actual.ContainsKey(member.Name), $"{path} has no \"{member.Name}\".");
            SameJson(member.Value, actual[member.Name], $"{path}.{member.Name}");
        }
    }

    // A typed accessor's value against the row's: bytes by hex, an array element by element, a scalar
    // by value, and an absent member as null.
    private static void Same(object? expected, object? actual, string path)
    {
        switch (expected)
        {
            case null:
                Assert.Null(actual);
                return;
            case byte[] bytes:
                Assert.True(
                    Hex.FromBytes(bytes) == Hex.FromBytes(Assert.IsType<byte[]>(actual)),
                    path);
                return;
            case List<object?> items:
                Assert.NotNull(actual);
                var actualItems = new List<object?>();
                foreach (object? item in (System.Collections.IEnumerable)actual)
                {
                    actualItems.Add(item);
                }

                Assert.True(items.Count == actualItems.Count, path);
                for (int index = 0; index < items.Count; index++)
                {
                    Same(items[index], actualItems[index], $"{path}[{index}]");
                }

                return;
            default:
                Assert.Equal(expected, actual);
                return;
        }
    }

    private static int NumberInt(JsonElement tagged) =>
        int.Parse(tagged.GetProperty("$numberInt").GetString()!, CultureInfo.InvariantCulture);

    private static int Opcode(JsonElement row, string side) => row.GetProperty(side).GetProperty("opcode").GetInt32();

    private static string Name(JsonElement row) => row.GetProperty("name").GetString()!;
}

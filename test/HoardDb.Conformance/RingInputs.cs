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
using HoardDb.Bson;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Conformance.RingInputs;

// The RING_LIST (218), RING_COUNT (219) and RING_ADMIN (221) rows of ring-inputs.json. The row's
// payload is the comparable half; the test beside it reads the same payload back and holds it to
// the member order and the present-zero/absent rules of ring-constants.json's document table, so a
// row that happens to encode by accident does not pass. RING_KEYED (220) and the other opcodes are
// later steps; the class name carries "RingInputs" so `dotnet test --filter RingInputs` selects it.
public sealed class RingInputsTests
{
    private const int RingList = Constants.Opcode.OpRingList;
    private const int RingCount = Constants.Opcode.OpRingCount;
    private const int RingAdmin = Constants.Opcode.OpRingAdmin;

    private static readonly JsonDocument Inputs = Testdata.Load("driver-vectors/ring-inputs.json");

    internal static List<JsonElement> RowsOf(int opcode) =>
        Inputs.RootElement.GetProperty("rows").EnumerateArray()
            .Where(row => row.GetProperty("opcode").GetInt32() == opcode)
            .ToList();

    // The whole of the step: every row of the three opcodes writes exactly its frozen bytes.
    [Fact]
    public void EveryRingListCountAndAdminRowEncodesToItsPayload()
    {
        List<JsonElement> rows = RowsOf(RingList).Concat(RowsOf(RingCount)).Concat(RowsOf(RingAdmin)).ToList();

        Assert.Equal(7, rows.Count(row => row.GetProperty("opcode").GetInt32() == RingList));
        Assert.Equal(2, rows.Count(row => row.GetProperty("opcode").GetInt32() == RingCount));
        Assert.Equal(84, rows.Count(row => row.GetProperty("opcode").GetInt32() == RingAdmin));

        foreach (JsonElement row in rows)
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            byte[] encoded = row.GetProperty("opcode").GetInt32() switch
            {
                RingList => Canonical.EncodeList(ListRequestOf(input.GetProperty("list"))),
                RingCount => Canonical.EncodeCount(CountRequestOf(input.GetProperty("count"))),
                RingAdmin => Canonical.EncodeAdmin(AdminRequestOf(input.GetProperty("admin"))),
                _ => throw new InvalidOperationException(
                    $"The row \"{name}\" has an opcode this step does not encode. Fix: add the opcode to this test with its step, not to the encoder."),
            };

            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(encoded);
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // Member order is the document table's order, not the order a caller happens to build. Every
    // accepted row is read back and compared with the table, nested element documents included, so
    // a reordered or duplicated member is named by the row that carries it.
    [Fact]
    public void EveryRowWritesItsMembersInTheDocumentTableOrder()
    {
        foreach (JsonElement row in RowsOf(RingList).Concat(RowsOf(RingCount)).Concat(RowsOf(RingAdmin)))
        {
            string name = row.GetProperty("row").GetString()!;
            BsonDocument document = BsonReader.Read(Hex.ToBytes(row.GetProperty("payload_hex").GetString()!));
            int opcode = row.GetProperty("opcode").GetInt32();

            if (opcode == RingAdmin)
            {
                string command = row.GetProperty("input").GetProperty("admin").GetProperty("cmd").GetString()!;
                if (Canonical.IsUserCommand(command))
                {
                    string[] actual = document.Select(field => field.Key).ToArray();
                    string[] expected = UserMemberOrder(command).Where(document.ContainsKey).ToArray();
                    Assert.True(
                        actual.SequenceEqual(expected),
                        $"{name}: members are [{string.Join(", ", actual)}]; the wire writes [{string.Join(", ", expected)}].");
                    continue;
                }

                AssertTableOrder(document, Canonical.AdminDocumentName(command), name);
                continue;
            }

            AssertTableOrder(
                document,
                opcode == RingList ? Canonical.ListDocumentName : Canonical.CountDocumentName,
                name);
        }
    }

    // "A missing member is the Go zero value": no accepted row writes an optional member at its
    // zero unless the table marks that member present_zero_written.
    [Fact]
    public void AnOptionalMemberIsAbsentRatherThanWrittenAtItsZero()
    {
        foreach (JsonElement row in RowsOf(RingList).Concat(RowsOf(RingCount)).Concat(RowsOf(RingAdmin)))
        {
            string name = row.GetProperty("row").GetString()!;
            BsonDocument document = BsonReader.Read(Hex.ToBytes(row.GetProperty("payload_hex").GetString()!));
            int opcode = row.GetProperty("opcode").GetInt32();

            if (opcode == RingAdmin)
            {
                string command = row.GetProperty("input").GetProperty("admin").GetProperty("cmd").GetString()!;
                if (Canonical.IsUserCommand(command))
                {
                    AssertNoOptionalZero(document, name);
                    continue;
                }

                AssertNoOptionalZero(document, Canonical.AdminDocumentName(command), name);
                continue;
            }

            AssertNoOptionalZero(
                document,
                opcode == RingList ? Canonical.ListDocumentName : Canonical.CountDocumentName,
                name);
        }
    }

    // The writer refuses a caller's explicit zero on an optional member, naming the member and the
    // fix, because the wire's bytes for it are absence and not a written default. Without this a
    // caller that passes 0 for an epoch or an empty fields list would send bytes the node refuses.
    [Fact]
    public void AnOptionalMemberAtItsZeroIsRefused()
    {
        AssertRefused(
            Canonical.ListDocumentName,
            "database", "app",
            "bucket", "User",
            "epoch", 0L);
        AssertRefused(
            Canonical.ListDocumentName,
            "database", "app",
            "bucket", "User",
            "local", false);
        AssertRefused(
            Canonical.ListDocumentName,
            "database", "app",
            "bucket", "User",
            "fields", Array.Empty<object?>());
        AssertRefused(
            Canonical.ListDocumentName,
            "database", "app",
            "bucket", "User",
            "cursor", Array.Empty<byte>());
        AssertRefused("ringExpandDoc", "field", string.Empty);
    }

    // A member the table marks present_zero_written is the exception: its zero is the value the
    // caller meant, and the server distinguishes it from the absent member.
    [Fact]
    public void APresentZeroIsWrittenWhereTheTableSaysSo()
    {
        BsonDocument list = BsonReader.Read(Canonical.Write(
            Canonical.ListDocumentName,
            Values("database", "app", "bucket", "User", "limit", 0)));
        Assert.True(list.ContainsKey("limit"), "The list's present limit 0 is absent from the body.");
        Assert.Equal(0, list["limit"].AsInt32());

        BsonDocument reply = BsonReader.Read(Canonical.Write("RingReplyDoc", Values("found", false)));
        Assert.True(reply.ContainsKey("found"), "The reply's present found false is absent from the body.");
        Assert.False(reply["found"].AsBoolean());

        BsonDocument seeding = BsonReader.Read(Canonical.EncodeAdmin(new RingAdminRequest
        {
            Cmd = Constants.Word.AdminCommand.AdminSeedingStatus,
            Database = "app",
            Slot = 0,
            Limit = 0,
        }));
        Assert.True(seeding.ContainsKey("slot"), "The seeding status's present slot 0 is absent from the body.");
        Assert.Equal(0, seeding["slot"].AsInt32());
        Assert.True(seeding.ContainsKey("limit"), "The seeding status's present limit 0 is absent from the body.");
        Assert.Equal(0, seeding["limit"].AsInt32());
    }

    // A required array is written even when it is empty: an alter with no added and no dropped
    // fields still has both members, and so does a bucket created with no field of its own.
    [Fact]
    public void ARequiredArrayIsWrittenEvenWhenEmpty()
    {
        // An alter with both lists empty is one of the wire's refusals (ring-inputs.json's intents,
        // replayed in IntentsTests), so the required empty array is checked on a created bucket: its
        // fields is written even when the bucket declares none.
        BsonDocument created = BsonReader.Read(Canonical.EncodeAdmin(new RingAdminRequest
        {
            Cmd = Constants.Word.AdminCommand.AdminCreateBucket,
            Database = "app",
            Name = "User",
            Fields = [],
        }));
        Assert.True(created.ContainsKey("fields"), "The created bucket's empty fields array is absent from the body.");
        Assert.Empty(created["fields"].AsArray());
    }

    // The seven user commands have no document table in ring-constants.json; their member order is
    // the wire's own, and it is stated here so a later reordering fails a test rather than a node.
    [Fact]
    public void UserCommandsWriteTheirMembersInTheWireOrder()
    {
        var credential = new RingUserCredential
        {
            Algo = Constants.Word.CredentialAlgorithm.CredentialAlgo,
            Salt = new byte[16],
            StoredKey = new byte[32],
            ServerKey = new byte[32],
            Memory = 65536,
            Iterations = 3,
            Parallelism = 4,
        };
        var grant = new RingUserGrant { Role = "reader", Db = "app" };

        var cases = new (RingAdminRequest Request, string[] Members)[]
        {
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminCreateUser,
                UserName = "ada",
                ExpectDropSeq = 3,
                Roles = [grant],
                Credential = credential,
            }, ["cmd", "name", "expect_drop_seq", "roles", "credential"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminAlterUser,
                UserName = "ada",
                ExpectSeq = 7,
                Credential = credential,
                Enabled = false,
                Roles = [],
            }, ["cmd", "name", "expect_seq", "credential", "enabled", "roles"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminDropUser,
                UserName = "ada",
                ExpectSeq = 7,
            }, ["cmd", "name", "expect_seq"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminGrantRole,
                UserName = "ada",
                Grant = grant,
            }, ["cmd", "name", "role", "db"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminRevokeRole,
                UserName = "ada",
                Grant = grant,
            }, ["cmd", "name", "role", "db"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminShowUsers,
            }, ["cmd"]),
            (new RingAdminRequest
            {
                Cmd = Constants.Word.AdminCommand.AdminDescribeUser,
                UserName = "ada",
            }, ["cmd", "name"]),
        };

        foreach ((RingAdminRequest request, string[] members) in cases)
        {
            BsonDocument document = BsonReader.Read(Canonical.EncodeAdmin(request));
            string[] actual = document.Select(field => field.Key).ToArray();
            Assert.True(
                actual.SequenceEqual(members),
                $"{request.Cmd}: members are [{string.Join(", ", actual)}]; the wire writes [{string.Join(", ", members)}].");

            if (document.ContainsKey("credential"))
            {
                var inner = (BsonDocument)document["credential"].Payload!;
                string[] credentialMembers = inner.Select(field => field.Key).ToArray();
                Assert.True(
                    credentialMembers.SequenceEqual(new[]
                    {
                        "algo", "salt", "stored_key", "server_key", "memory", "iterations", "parallelism",
                    }),
                    $"{request.Cmd}: the credential members are [{string.Join(", ", credentialMembers)}].");
            }
        }
    }

    // Every admin command the corpus carries has one document table (or is a user command, whose
    // layout has no table), and no command falls through to an empty name.
    [Fact]
    public void EveryAdminCommandNamesItsDocumentTable()
    {
        foreach (JsonElement row in RowsOf(RingAdmin))
        {
            string name = row.GetProperty("row").GetString()!;
            string command = row.GetProperty("input").GetProperty("admin").GetProperty("cmd").GetString()!;
            if (Canonical.IsUserCommand(command))
            {
                continue;
            }

            string document = Canonical.AdminDocumentName(command);
            Assert.True(
                !string.IsNullOrEmpty(document),
                $"{name}: the admin command \"{command}\" names no document table.");
            SpecOf(document, name);
        }
    }

    private static void AssertRefused(string documentName, params object?[] pairs)
    {
        CanonicalException raised = Assert.Throws<CanonicalException>(() => Canonical.Write(documentName, Values(pairs)));
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{documentName}: the refusal message is empty.");
    }

    private static void AssertTableOrder(BsonDocument document, string documentName, string context)
    {
        DocumentSpec spec = SpecOf(documentName, context);
        string[] actual = document.Select(field => field.Key).ToArray();
        string[] expected = spec.Members
            .Where(member => document.ContainsKey(member.Name))
            .Select(member => member.Name)
            .ToArray();
        Assert.True(
            actual.SequenceEqual(expected),
            $"{context}: members are [{string.Join(", ", actual)}]; the {documentName} table writes [{string.Join(", ", expected)}].");

        foreach (MemberSpec member in spec.Members)
        {
            if (!document.TryGetValue(member.Name, out BsonValue? value))
            {
                Assert.True(
                    member.Optional || member.WrittenWhenEmpty,
                    $"{context}: the required member \"{member.Name}\" of {documentName} is absent.");
                continue;
            }

            AssertNestedOrder(value!, member, context);
        }
    }

    private static void AssertNestedOrder(BsonValue value, MemberSpec member, string context)
    {
        if (member.Type == "document" && member.ElementDocument is not null)
        {
            AssertTableOrder((BsonDocument)value.Payload!, member.ElementDocument, $"{context}.{member.Name}");
            return;
        }

        if (member.Type == "array" && member.Element == "document" && member.ElementDocument is not null)
        {
            int index = 0;
            foreach (BsonValue item in value!.AsArray())
            {
                Assert.Equal(BsonType.Document, item.Type);
                AssertTableOrder((BsonDocument)item.Payload!, member.ElementDocument, $"{context}.{member.Name}[{index}]");
                index++;
            }
        }
    }

    private static void AssertNoOptionalZero(BsonDocument document, string documentName, string context)
    {
        DocumentSpec spec = SpecOf(documentName, context);
        foreach (MemberSpec member in spec.Members)
        {
            if (!document.TryGetValue(member.Name, out BsonValue? value))
            {
                continue;
            }

            if (member.Optional && !member.PresentZeroWritten)
            {
                Assert.True(
                    !IsZero(value!),
                    $"{context}: the optional member \"{member.Name}\" of {documentName} is written at its zero; the wire leaves it out.");
            }

            if (member.Type == "document" && member.ElementDocument is not null)
            {
                AssertNoOptionalZero((BsonDocument)value!.Payload!, member.ElementDocument, $"{context}.{member.Name}");
                continue;
            }

            if (member.Type == "array" && member.Element == "document" && member.ElementDocument is not null)
            {
                int index = 0;
                foreach (BsonValue item in value!.AsArray())
                {
                    AssertNoOptionalZero(
                        (BsonDocument)item.Payload!,
                        member.ElementDocument,
                        $"{context}.{member.Name}[{index}]");
                    index++;
                }
            }
        }
    }

    private static void AssertNoOptionalZero(BsonDocument document, string context)
    {
        // A user document has no table. Of its optional members, expect_seq is a pointer the Go
        // codec writes only when it is set, so a present zero would be the written default the
        // wire refuses. Roles is a required array and is written empty; enabled is an explicit
        // change whose false is meaningful.
        Assert.True(
            !document.TryGetValue("expect_seq", out BsonValue? seq) || seq!.AsInt64() != 0,
            $"{context}: expect_seq is written at 0; the wire leaves it out.");
    }

    private static bool IsZero(BsonValue value) => value.Type switch
    {
        BsonType.String => value.AsString().Length == 0,
        BsonType.Int32 => value.AsInt32() == 0,
        BsonType.Int64 => value.AsInt64() == 0,
        BsonType.Double => value.AsDouble() == 0,
        BsonType.Boolean => !value.AsBoolean(),
        BsonType.Binary => ((BinaryPayload)value.Payload!).Bytes.Length == 0,
        BsonType.Array => value.AsArray().Count == 0,
        _ => false,
    };

    private static DocumentSpec SpecOf(string documentName, string context)
    {
        DocumentSpec? spec = Constants.Documents.FirstOrDefault(candidate => candidate.Name == documentName);
        Assert.True(
            spec is not null,
            $"{context}: the ring constants have no document table named \"{documentName}\".");
        return spec!;
    }

    private static string[] UserMemberOrder(string command) => command switch
    {
        Constants.Word.AdminCommand.AdminCreateUser => ["cmd", "name", "expect_drop_seq", "roles", "credential"],
        Constants.Word.AdminCommand.AdminAlterUser => ["cmd", "name", "expect_seq", "credential", "enabled", "roles"],
        Constants.Word.AdminCommand.AdminDropUser => ["cmd", "name", "expect_seq"],
        Constants.Word.AdminCommand.AdminGrantRole => ["cmd", "name", "expect_seq", "role", "db"],
        Constants.Word.AdminCommand.AdminRevokeRole => ["cmd", "name", "expect_seq", "role", "db"],
        Constants.Word.AdminCommand.AdminShowUsers => ["cmd"],
        Constants.Word.AdminCommand.AdminDescribeUser => ["cmd", "name"],
        _ => throw new InvalidOperationException(
            $"\"{command}\" is not a user command. Fix: call Canonical.IsUserCommand before asking for its order."),
    };

    private static RingListRequest ListRequestOf(JsonElement form)
    {
        var request = new RingListRequest
        {
            Database = Text(form, "database"),
            Bucket = Text(form, "bucket"),
        };

        if (form.TryGetProperty("filter", out JsonElement filter))
        {
            request.Filter = BsonWriter.Write(BsonOf(filter));
        }

        if (form.TryGetProperty("fields", out JsonElement fields))
        {
            request.Fields = fields.EnumerateArray().Select(field => field.GetString()!).ToList();
        }

        if (form.TryGetProperty("limit", out JsonElement limit))
        {
            request.Limit = (int)Testdata.Long(limit);
        }

        if (form.TryGetProperty("cursor_hex", out JsonElement cursor))
        {
            request.Cursor = Hex.ToBytes(cursor.GetString()!);
        }

        if (form.TryGetProperty("epoch", out JsonElement epoch))
        {
            request.Epoch = Testdata.Long(epoch);
        }

        if (form.TryGetProperty("local", out JsonElement local))
        {
            request.Local = local.GetBoolean();
        }

        if (form.TryGetProperty("expand", out JsonElement expand))
        {
            request.Expand = expand.EnumerateArray().Select(ExpandOf).ToList();
        }

        return request;
    }

    private static RingExpandSpec ExpandOf(JsonElement form)
    {
        var spec = new RingExpandSpec
        {
            Field = OptionalText(form, "field"),
            Database = OptionalText(form, "database"),
            Bucket = OptionalText(form, "bucket"),
        };

        if (form.TryGetProperty("fields", out JsonElement fields))
        {
            spec.Fields = fields.EnumerateArray().Select(field => field.GetString()!).ToList();
        }

        if (form.TryGetProperty("where", out JsonElement where))
        {
            spec.Where = BsonWriter.Write(BsonOf(where));
        }

        return spec;
    }

    private static RingCountRequest CountRequestOf(JsonElement form)
    {
        var request = new RingCountRequest
        {
            Database = Text(form, "database"),
            Bucket = Text(form, "bucket"),
        };

        if (form.TryGetProperty("filter", out JsonElement filter))
        {
            request.Filter = BsonWriter.Write(BsonOf(filter));
        }

        return request;
    }

    private static RingAdminRequest AdminRequestOf(JsonElement admin)
    {
        var request = new RingAdminRequest { Cmd = Text(admin, "cmd") };

        if (admin.TryGetProperty("database", out _))
        {
            request.Database = Text(admin, "database");
        }

        if (admin.TryGetProperty("name", out _))
        {
            request.Name = Text(admin, "name");
        }

        if (admin.TryGetProperty("bucket", out _))
        {
            request.Bucket = Text(admin, "bucket");
        }

        if (admin.TryGetProperty("confirm", out _))
        {
            request.Confirm = Text(admin, "confirm");
        }

        if (admin.TryGetProperty("rf", out JsonElement rf))
        {
            request.Rf = (int)Testdata.Long(rf);
        }

        if (admin.TryGetProperty("storage", out _))
        {
            request.Storage = Text(admin, "storage");
        }

        if (admin.TryGetProperty("durability", out _))
        {
            request.Durability = Text(admin, "durability");
        }

        if (admin.TryGetProperty("fields", out JsonElement fields))
        {
            request.Fields = FieldsOf(fields);
        }

        if (admin.TryGetProperty("aggregates", out JsonElement aggregates))
        {
            request.Aggregates = AggregatesOf(aggregates);
        }

        if (admin.TryGetProperty("add", out JsonElement add))
        {
            request.Add = FieldsOf(add);
        }

        if (admin.TryGetProperty("drop", out JsonElement drop))
        {
            request.Drop = drop.EnumerateArray().Select(name => name.GetString()!).ToList();
        }

        if (admin.TryGetProperty("expire_field", out _))
        {
            request.ExpireField = OptionalText(admin, "expire_field");
        }

        if (admin.TryGetProperty("drop_expire", out JsonElement dropExpire))
        {
            request.DropExpire = dropExpire.GetBoolean();
        }

        if (admin.TryGetProperty("slot", out JsonElement slot))
        {
            request.Slot = (int)Testdata.Long(slot);
        }

        if (admin.TryGetProperty("anyway", out JsonElement anyway))
        {
            request.Anyway = anyway.GetBoolean();
        }

        if (admin.TryGetProperty("expect_bucket_id", out JsonElement expect))
        {
            request.ExpectBucketID = expect.ValueKind == JsonValueKind.String
                ? Convert.ToUInt64(expect.GetString()!, 16)
                : Testdata.Ulong(expect);
        }

        if (admin.TryGetProperty("node_id", out _))
        {
            request.NodeID = Text(admin, "node_id");
        }

        if (admin.TryGetProperty("data_addr", out _))
        {
            request.DataAddr = Text(admin, "data_addr");
        }

        if (admin.TryGetProperty("witness", out JsonElement witness))
        {
            request.Witness = witness.GetBoolean();
        }

        if (admin.TryGetProperty("accept_loss", out JsonElement acceptLoss))
        {
            request.AcceptLoss = acceptLoss.GetBoolean();
        }

        if (admin.TryGetProperty("key_id", out _))
        {
            request.KeyID = OptionalText(admin, "key_id");
        }

        if (admin.TryGetProperty("to", out JsonElement to))
        {
            request.To = (int)Testdata.Long(to);
        }

        if (admin.TryGetProperty("limit", out JsonElement limit))
        {
            request.Limit = (int)Testdata.Long(limit);
        }

        if (admin.TryGetProperty("user", out JsonElement user))
        {
            UserOf(user, request);
        }

        return request;
    }

    private static void UserOf(JsonElement user, RingAdminRequest request)
    {
        request.UserName = Text(user, "name");

        if (user.TryGetProperty("expect_seq", out JsonElement expectSeq))
        {
            request.ExpectSeq = Testdata.Long(expectSeq);
        }

        if (user.TryGetProperty("expect_drop_seq", out JsonElement expectDropSeq))
        {
            request.ExpectDropSeq = Testdata.Long(expectDropSeq);
        }

        if (user.TryGetProperty("enabled", out JsonElement enabled))
        {
            request.Enabled = enabled.GetBoolean();
        }

        if (user.TryGetProperty("roles", out JsonElement roles))
        {
            request.Roles = GrantsOf(roles);
        }

        if (user.TryGetProperty("credential", out JsonElement credential))
        {
            request.Credential = CredentialOf(credential);
        }

        if (user.TryGetProperty("role", out _) || user.TryGetProperty("db", out _))
        {
            request.Grant = new RingUserGrant
            {
                Role = Text(user, "role"),
                Db = Text(user, "db"),
            };
        }
    }

    private static RingUserCredential CredentialOf(JsonElement credential) => new()
    {
        Algo = Text(credential, "algo"),
        Salt = Hex.ToBytes(Text(credential, "salt_hex")),
        StoredKey = Hex.ToBytes(Text(credential, "stored_key_hex")),
        ServerKey = Hex.ToBytes(Text(credential, "server_key_hex")),
        Memory = Testdata.Long(credential.GetProperty("memory")),
        Iterations = Testdata.Long(credential.GetProperty("iterations")),
        Parallelism = (int)Testdata.Long(credential.GetProperty("parallelism")),
    };

    private static List<RingFieldDecl> FieldsOf(JsonElement fields) =>
        fields.EnumerateArray().Select(field => new RingFieldDecl
        {
            Name = Text(field, "name"),
            Type = Text(field, "type"),
            Of = OptionalText(field, "of"),
        }).ToList();

    private static List<RingAggregateDecl> AggregatesOf(JsonElement aggregates) =>
        aggregates.EnumerateArray().Select(aggregate => new RingAggregateDecl
        {
            Store = Text(aggregate, "store"),
            Kind = Text(aggregate, "kind"),
            Field = OptionalText(aggregate, "field"),
            By = OptionalText(aggregate, "by"),
        }).ToList();

    private static List<RingUserGrant> GrantsOf(JsonElement grants) =>
        grants.EnumerateArray().Select(grant => new RingUserGrant
        {
            Role = Text(grant, "role"),
            Db = Text(grant, "db"),
        }).ToList();

    // The request inputs write a BSON document (a filter or an expand's where) as plain JSON of
    // equality matches, so this reads the object, array, string, boolean, null and number subset
    // the corpus uses and no Extended JSON wrapper.
    private static BsonDocument BsonOf(JsonElement element)
    {
        var document = new BsonDocument();
        foreach (JsonProperty property in element.EnumerateObject())
        {
            document.Add(property.Name, ValueOf(property.Value));
        }

        return document;
    }

    private static BsonValue ValueOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => BsonValue.FromDocument(BsonOf(element)),
        JsonValueKind.Array => BsonValue.FromArray(element.EnumerateArray().Select(ValueOf)),
        JsonValueKind.String => BsonValue.FromString(element.GetString()!),
        JsonValueKind.True => BsonValue.FromBoolean(true),
        JsonValueKind.False => BsonValue.FromBoolean(false),
        JsonValueKind.Null => BsonValue.Null,
        JsonValueKind.Number => NumberOf(element),
        _ => throw new InvalidOperationException(
            $"A document input holds {element.ValueKind}; the corpus writes objects, arrays, strings, booleans, null and numbers. Fix: add the kind to ValueOf."),
    };

    private static BsonValue NumberOf(JsonElement element)
    {
        string text = element.GetRawText();
        bool integral = text.IndexOfAny(['.', 'e', 'E']) < 0;
        if (integral && int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int small))
        {
            return BsonValue.FromInt32(small);
        }

        if (integral && long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long wide))
        {
            return BsonValue.FromInt64(wide);
        }

        return BsonValue.FromDouble(element.GetDouble());
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : string.Empty;

    private static string? OptionalText(JsonElement element, string name)
    {
        string text = Text(element, name);
        return text.Length == 0 ? null : text;
    }

    private static Dictionary<string, object?> Values(params object?[] pairs)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int index = 0; index < pairs.Length; index += 2)
        {
            values[(string)pairs[index]!] = pairs[index + 1];
        }

        return values;
    }
}

// The keyed write rows of ring-inputs.json: write classes 1 to 5 (insert, update, upsert, delete
// and the seven store verbs), their guard and return trailer, and the boundaries the corpus rows
// carry (an id at the 1024-byte cap, a guard of sixteen terms, every update operator). The row's
// payload is compared byte for byte, so a member written in the wrong order, a length word of the
// wrong width or a trailer byte in the wrong place fails rather than passes. Keyed reads (0x81 to
// 0x8B) and the lease classes 6 to 9 are later steps; the namespace carries "RingInputs" and the
// class carries "Write" so `dotnet test --filter RingInputs.Write` selects exactly this file's
// write rows.
public sealed class WriteTests
{
    private static readonly int[] WrittenClasses =
    [
        Constants.WriteClass.OpInsert,
        Constants.WriteClass.OpUpdate,
        Constants.WriteClass.OpUpsert,
        Constants.WriteClass.OpDelete,
        Constants.WriteClass.OpStoreVerb,
    ];

    private static List<JsonElement> Rows() => RingInputsTests.RowsOf(Constants.Opcode.OpRingKeyed)
        .Where(row => row.GetProperty("input").TryGetProperty("write", out JsonElement write)
            && WrittenClasses.Contains(write.GetProperty("class").GetInt32()))
        .ToList();

    // The whole of the step: every row of the five write classes writes exactly its frozen bytes.
    // The counts are pinned per class so a row that silently stops being selected fails here.
    [Fact]
    public void EveryKeyedWriteRowEncodesToItsPayload()
    {
        Assert.Equal(35, Rows().Count);
        Assert.Equal(17, CountOf(Constants.WriteClass.OpInsert));
        Assert.Equal(4, CountOf(Constants.WriteClass.OpUpdate));
        Assert.Equal(1, CountOf(Constants.WriteClass.OpUpsert));
        Assert.Equal(1, CountOf(Constants.WriteClass.OpDelete));
        Assert.Equal(12, CountOf(Constants.WriteClass.OpStoreVerb));

        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(Keyed.Encode(RequestOf(row.GetProperty("input"))));
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // An update and a delete always end their form with one trailer byte: bit 0 says a guard
    // follows, bits 1 and 2 hold the return mode, and no other bit is written. The trailer sits
    // exactly after the last field entry, and a guard section, when the bit is set, ends the
    // payload. Asserted here rather than left to the byte comparison above, because this names
    // the rule a reordering of the guard section would otherwise break silently.
    [Fact]
    public void AnUpdateAndADeleteWriteTheirTrailerAfterTheLastFieldEntry()
    {
        foreach (JsonElement row in Rows().Where(row => ClassOf(row) is Constants.WriteClass.OpUpdate or Constants.WriteClass.OpDelete))
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement write = row.GetProperty("input").GetProperty("write");
            byte[] payload = Keyed.Encode(RequestOf(row.GetProperty("input")));
            int trailerAt = TrailerOffsetOf(write);
            List<JsonElement> guard = GuardOf(write);
            int expected = write.TryGetProperty("return", out JsonElement mode) ? mode.GetInt32() << 1 : 0;
            if (guard.Count > 0)
            {
                expected |= Constants.Trailer.GuardBit;
            }

            Assert.True(
                trailerAt < payload.Length,
                $"{name}: the form ends at byte {trailerAt} and the payload is {payload.Length} bytes, so there is no trailer.");
            Assert.True(
                payload[trailerAt] == expected,
                $"{name}: the trailer at byte {trailerAt} is 0x{payload[trailerAt]:x2}; the form writes 0x{expected:x2} (return mode {expected >> Constants.Trailer.ReturnShift}, guard {(guard.Count > 0 ? "present" : "absent")}).");

            int end = trailerAt + 1;
            if (guard.Count > 0)
            {
                end += 1 + guard.Sum(term => 2 + 4 + Hex.ToBytes(term.GetProperty("value_hex").GetString()!).Length);
            }

            Assert.True(
                end == payload.Length,
                $"{name}: the guard section ends at byte {end} and the payload is {payload.Length} bytes.");
        }
    }

    // The forms the node refuses are refused here first, with the fix named, so a caller learns
    // at the call and not from a reply that already cost a round trip.
    [Fact]
    public void AWriteTheOwnerWouldRefuseIsRefusedHere()
    {
        AssertRefused(Insert(), write => write.Class = Constants.WriteClass.OpDelete, "a delete that carries an id value");
        AssertRefused(Insert(), write => write.Class = 10, "a class byte the wire does not define");
        AssertRefused(Insert(), write => write.EncID = [], "an empty document id encoding");
        AssertRefused(Insert(), write => write.DeclVersion = -1, "a negative declaration version");
        AssertRefused(Insert(), write => write.IDValue = null, "an insert with no id value");
        AssertRefused(Insert(), write => write.Guard = [Guard(3)], "a guard on an insert");
        AssertRefused(Insert(), write => write.Fields = [Field(2, operatorCode: 1, value: Bytes("020400000041646100"))], "an update operator on an insert");
        AssertRefused(Insert(), write => write.Fields = [Field(2, verb: Constants.Verb.VerbPush, value: Bytes("020400000041646100"))], "a store verb on an insert");
        AssertRefused(Insert(), write => write.Fields = [Field(2, value: null)], "an insert field with no value");
        AssertRefused(Insert(), write => write.Fields = [Field(2, value: Bytes("0204000000416461"))], "an insert field value that is not one typed value");
        AssertRefused(Insert(), write => write.Fields = [Field(0, value: Bytes("020400000041646100"))], "field id 0");
        AssertRefused(Insert(), write => write.Fields =
            [Field(2, value: Bytes("020400000041646100")), Field(2, value: Bytes("020400000041646100"))], "one field id twice");

        RingWrite update = Update();
        AssertRefused(update, write => write.Return = 3, "a return mode of three");
        AssertRefused(update, write => write.Guard = [Guard(1)], "a guard on reserved field id 1");
        AssertRefused(update, write => write.Guard = [Guard(9), Guard(3)], "guard terms out of order");
        AssertRefused(update, write => write.Guard = Enumerable.Range(2, Constants.Limit.MaxGuardTerms + 1).Select(id => Guard(id)).ToList(), "a guard of seventeen terms");
        AssertRefused(update, write => write.Guard = [new RingGuardTerm { FieldID = 2 }], "a guard term with no value");
        AssertRefused(update, write => write.Fields = [Field(2, operatorCode: 0, value: Bytes("020400000041646100"))], "update code 0");
        AssertRefused(update, write => write.Fields = [Field(2, operatorCode: Constants.UpdateOperator.UpdateSet)], "a set with no value");
        AssertRefused(update, write => write.Fields =
            [Field(2, operatorCode: Constants.UpdateOperator.UpdateSet, value: Bytes("0204000000416461"))], "a set whose value is not one typed value");
        AssertRefused(update, write => write.Fields =
            [Field(2, operatorCode: Constants.UpdateOperator.UpdateRenameTo, value: Bytes("1002000000"))], "a rename to a four-byte field id");

        RingWrite delete = Delete();
        AssertRefused(delete, write => write.Return = Constants.Trailer.ReturnMode.ReturnAfter, "a delete that returns the document after it is gone");
        AssertRefused(delete, write => write.Fields = [Field(2, value: Bytes("020400000041646100"))], "a delete with fields");
        AssertRefused(delete, write => write.IDValue = TypedValue.FromBytes(Bytes("020400000061646100")), "an id value on a delete");

        RingWrite verb = StoreVerb();
        AssertRefused(verb, write => write.Fields = [], "a store verb with no field");
        AssertRefused(verb, write => write.Fields =
            [Field(5, verb: 1, argument: Hex.ToBytes("2a0000000576001d000000001d000000024974656d0005000000626f6f6b001051747900010000000000")),
             Field(6, verb: 1, argument: Hex.ToBytes("2a0000000576001d000000001d000000024974656d0005000000626f6f6b001051747900010000000000"))], "a store verb on two fields");
        AssertRefused(verb, write => write.Fields = [Field(5, verb: 8)], "store verb 8");
        AssertRefused(verb, write => write.Fields = [Field(5, verb: Constants.Verb.VerbPop, argument: Hex.ToBytes("0204000000616461"))], "a store verb argument that is not one BSON document");
    }

    // A value is one type byte and its own bytes: a truncated string or a bare terminator is not
    // a value the owner would read, so it is refused before it is framed.
    [Fact]
    public void AFieldValueIsOneTypeByteAndItsValue()
    {
        TypedValue value = TypedValue.FromBytes(Hex.ToBytes("020400000061646100"));
        Assert.Equal((byte)BsonType.String, value.Type);
        Assert.Equal("020400000061646100", Hex.FromBytes(value.Bytes));
        Assert.Equal((byte)BsonType.Int32, TypedValue.FromBytes(Hex.ToBytes("1002000000")).Type);

        Assert.Throws<KeyedException>(() => TypedValue.FromBytes([]));
        Assert.Throws<KeyedException>(() => TypedValue.FromBytes(Hex.ToBytes("02")));
        Assert.Throws<KeyedException>(() => TypedValue.FromBytes(Hex.ToBytes("0204000000616461")));
        Assert.Throws<KeyedException>(() => TypedValue.FromBytes(Hex.ToBytes("02040000006164610000")));
    }

    private static int CountOf(int writeClass) => Rows().Count(row => ClassOf(row) == writeClass);

    private static int ClassOf(JsonElement row) => row.GetProperty("input").GetProperty("write").GetProperty("class").GetInt32();

    // The trailer byte follows the class form: the 40-byte header and the id encoding, then an
    // update's field entries (an operator, an id, a 4-byte length and the value, each) and nothing
    // for a delete.
    private static int TrailerOffsetOf(JsonElement write)
    {
        int offset = Constants.Limit.RingPrologueLen + 1 + Constants.Limit.HeaderLen
            + Hex.ToBytes(write.GetProperty("id_hex").GetString()!).Length;
        if (write.GetProperty("class").GetInt32() != Constants.WriteClass.OpUpdate)
        {
            return offset;
        }

        offset += 2;
        foreach (JsonElement field in write.GetProperty("fields").EnumerateArray())
        {
            offset += 1 + 2 + 4 + (field.TryGetProperty("value_hex", out JsonElement hex) ? Hex.ToBytes(hex.GetString()!).Length : 0);
        }

        return offset;
    }

    private static List<JsonElement> GuardOf(JsonElement write) =>
        write.TryGetProperty("guard", out JsonElement guard) ? guard.EnumerateArray().ToList() : [];

    private static RingKeyedRequest RequestOf(JsonElement input) => new()
    {
        Prologue = KeyedInputs.PrologueOf(input.GetProperty("prologue")),
        Write = KeyedInputs.WriteOf(input.GetProperty("write")),
    };

    private static byte[] Bytes(string hex) => Hex.ToBytes(hex);

    private static void AssertRefused(RingWrite write, Action<RingWrite> breakIt, string what)
    {
        breakIt(write);
        KeyedException raised = Assert.Throws<KeyedException>(() => Keyed.Encode(new RingKeyedRequest { Write = write }));
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{what}: the refusal message is empty.");
    }

    private static RingWrite Insert() => new()
    {
        Class = Constants.WriteClass.OpInsert,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        IDValue = TypedValue.FromBytes(Bytes("020400000061646100")),
        Fields = [Field(2, value: Bytes("020400000041646100"))],
    };

    private static RingWrite Update() => new()
    {
        Class = Constants.WriteClass.OpUpdate,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        Fields = [Field(2, operatorCode: Constants.UpdateOperator.UpdateSet, value: Bytes("02080000007368697070656400"))],
    };

    private static RingWrite Delete() => new()
    {
        Class = Constants.WriteClass.OpDelete,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
    };

    private static RingWrite StoreVerb() => new()
    {
        Class = Constants.WriteClass.OpStoreVerb,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        Fields = [Field(5, verb: Constants.Verb.VerbPush, argument: Hex.ToBytes("2a0000000576001d000000001d000000024974656d0005000000626f6f6b001051747900010000000000"))],
    };

    private static RingFieldWrite Field(int fieldID, int operatorCode = 0, int verb = 0, byte[]? value = null, byte[]? argument = null) => new()
    {
        FieldID = fieldID,
        Operator = operatorCode,
        Verb = verb,
        Value = value,
        Argument = argument,
    };

    private static RingGuardTerm Guard(int fieldID) => new()
    {
        FieldID = fieldID,
        Value = TypedValue.FromBytes(Bytes("020b00000070726f63657373696e6700")),
    };
}

// The keyed read rows of ring-inputs.json: the nine read classes 0x81 to 0x8B with their forms
// after the 40-byte header, and the options trailer that only a get, a store list and a
// get_fields write. The row counts are pinned per class so a row cannot silently drop out of the
// selection, and every payload is compared byte for byte.
public sealed class ReadTests
{
    private static readonly (int ReadClass, int Count)[] Expected =
    [
        (Constants.ReadClass.RingClassGet, 12),
        (Constants.ReadClass.RingClassPeek, 1),
        (Constants.ReadClass.RingClassStoreList, 2),
        (Constants.ReadClass.RingClassStoreCount, 1),
        (Constants.ReadClass.RingClassLeaseGet, 1),
        (Constants.ReadClass.RingClassStoreGet, 1),
        (Constants.ReadClass.RingClassGetFields, 3),
        (Constants.ReadClass.RingClassNearest, 3),
        (Constants.ReadClass.RingClassAggregate, 5),
    ];

    private static List<JsonElement> Rows() => RingInputsTests.RowsOf(Constants.Opcode.OpRingKeyed)
        .Where(row => row.GetProperty("input").TryGetProperty("read", out _))
        .ToList();

    // The whole of the step: every keyed read row writes exactly its frozen bytes, and every read
    // class the corpus carries is selected by its own count.
    [Fact]
    public void EveryKeyedReadRowEncodesToItsPayload()
    {
        Assert.Equal(29, Rows().Count);
        foreach ((int readClass, int count) in Expected)
        {
            Assert.Equal(count, Rows().Count(row => ClassOf(row) == readClass));
        }

        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(KeyedRead.Encode(
                KeyedInputs.PrologueOf(input.GetProperty("prologue")),
                KeyedInputs.ReadOf(input.GetProperty("read"))));
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // A read ends where its class form ends. The three classes that carry options write a 2-byte
    // length and one BSON document of local and expand; a class that carries none must not write
    // a trailer, so a stray empty one fails here by name rather than at the owner.
    [Fact]
    public void AReadEndsWithItsClassFormAndOnlyItsOptionsTrailer()
    {
        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            JsonElement read = input.GetProperty("read");
            byte[] payload = KeyedRead.Encode(KeyedInputs.PrologueOf(input.GetProperty("prologue")), KeyedInputs.ReadOf(read));
            int formEnd = FormOffsetOf(read) + FormLengthOf(read);
            bool carriesOptions = ClassOf(row) is
                Constants.ReadClass.RingClassGet
                or Constants.ReadClass.RingClassStoreList
                or Constants.ReadClass.RingClassGetFields;

            if (!carriesOptions || !read.TryGetProperty("options", out JsonElement options))
            {
                Assert.True(
                    formEnd == payload.Length,
                    $"{name}: the class form ends at byte {formEnd} and the payload is {payload.Length} bytes.");
                continue;
            }

            Assert.True(
                formEnd + 2 <= payload.Length,
                $"{name}: the class form ends at byte {formEnd} and the payload is {payload.Length} bytes, so there is no trailer.");
            int length = (payload[formEnd] << 8) | payload[formEnd + 1];
            Assert.True(
                formEnd + 2 + length == payload.Length,
                $"{name}: the options trailer says {length} bytes at byte {formEnd} and {payload.Length - formEnd - 2} follow its length.");

            BsonDocument document = BsonReader.Read(payload[(formEnd + 2)..]);
            bool local = options.TryGetProperty("local", out JsonElement flag) && flag.GetBoolean();
            int expand = options.TryGetProperty("expand", out JsonElement specs) ? specs.GetArrayLength() : 0;
            Assert.True(
                local == document.ContainsKey("local"),
                $"{name}: local is {(local ? "set" : "unset")} and the trailer's local member is {(document.ContainsKey("local") ? "written" : "absent")}.");
            Assert.True(
                (expand > 0) == document.ContainsKey("expand"),
                $"{name}: {expand} expansions are named and the trailer's expand member is {(document.ContainsKey("expand") ? "written" : "absent")}.");
            if (expand > 0)
            {
                Assert.Equal(expand, document["expand"].AsArray().Count);
            }
        }
    }

    // The forms the node refuses are refused here first, with the fix named, so a caller learns
    // at the call and not from a reply that already cost a round trip.
    [Fact]
    public void AReadTheOwnerWouldRefuseIsRefusedHere()
    {
        AssertRefused(Get(), read => read.Class = 133, "a read class that is never on the wire");
        AssertRefused(Get(), read => read.Class = Constants.WriteClass.OpInsert, "a write class where a read belongs");
        AssertRefused(Get(), read => read.EncID = [], "an empty document id encoding");
        AssertRefused(Get(), read => read.DeclVersion = -1, "a negative declaration version");
        AssertRefused(Get(), read => read.FieldID = 4, "a store field on a document get");
        AssertRefused(Get(), read => read.Limit = 1, "a limit on a document get");
        AssertRefused(Get(), read => read.After = [0], "a cursor on a document get");
        AssertRefused(Get(), read => read.Key = "ada", "a key on a document get");
        AssertRefused(Get(), read => read.Lease = new byte[16], "a lease on a document get");
        AssertRefused(Get(), read => read.Fields = ["Name"], "scalar fields on a document get");
        AssertRefused(Get(), read => read.Nearest = Nearest(), "a nearest query on a document get");
        AssertRefused(Get(), read => read.Aggregate = new RingAggregateRead { Kind = Constants.AggregateKind.AggregateReadSum, Field = "Amount" }, "an aggregate on a document get");
        AssertRefused(Get(), read => read.Options.Expand = NineExpansions(), "nine expansions");

        AssertRefused(Peek(), read => read.Limit = 0, "a peek of 0");
        AssertRefused(Peek(), read => read.Limit = Constants.Limit.MaxPeek + 1, "a peek of 101");
        AssertRefused(Peek(), read => read.After = [0], "a cursor on a peek");
        AssertRefused(Peek(), read => read.Options.Local = true, "local on a peek");

        AssertRefused(StoreList(), read => read.Limit = StorePageLimit + 1, "a store list of 1001");
        AssertRefused(StoreList(), read => read.After = new byte[Constants.Limit.MaxAfter + 1], "a cursor past the cap");

        AssertRefused(StoreCount(), read => read.Limit = 1, "a limit on a store count");

        AssertRefused(StoreGet(), read => read.Key = string.Empty, "a store_get with no key");
        AssertRefused(StoreGet(), read => read.Key = new string('k', Constants.Limit.MaxVerbKeyBytes + 1), "a store_get key past the cap");

        AssertRefused(LeaseGet(), read => read.Lease = new byte[16], "a lease_get naming the all-zero lease");
        AssertRefused(LeaseGet(), read => read.Lease = null, "a lease_get with no lease");

        AssertRefused(GetFields(), read => read.Fields = [], "a get_fields naming no field");
        AssertRefused(GetFields(), read => read.FieldID = 2, "a store field on a get_fields");
        AssertRefused(GetFields(), read => read.Fields = Enumerable.Range(0, Constants.Limit.MaxFields + 1).Select(index => $"f{index}").ToList(), "one field name past the cap");

        AssertRefused(NearestRead(), read => read.Nearest!.Metric = 0, "a nearest metric of 0");
        AssertRefused(NearestRead(), read => read.Nearest!.K = 0, "a nearest asking for k 0");
        AssertRefused(NearestRead(), read => read.Nearest!.Field = string.Empty, "a nearest with no vector field");
        AssertRefused(NearestRead(), read => read.Nearest!.Vector = new byte[3], "a nearest vector that is not whole floats");
        AssertRefused(NearestRead(), read => read.Nearest = null, "a nearest class with no query");

        AssertRefused(AggregateRead(), read => read.Aggregate!.Kind = 4, "an aggregate kind of 4");
        AssertRefused(AggregateRead(), read =>
        {
            read.Aggregate!.Kind = Constants.AggregateKind.AggregateReadDescribe;
            read.Aggregate.Field = "Amount";
        }, "a describe naming a field");
        AssertRefused(AggregateRead(), read => read.Aggregate!.Field = string.Empty, "a sum naming no field");
        AssertRefused(AggregateRead(), read => read.Limit = Constants.Limit.AggregateMaxLimit + 1, "an aggregate limit past the cap");

        AssertRefused(Get(), read => read.Options.Expand = [new RingExpandSpec { Database = "app" }], "an expansion naming a database and no bucket");
        AssertRefused(Get(), read => read.Options.Expand = [new RingExpandSpec { Field = "Author", Fields = [] }], "an expansion naming an empty fields list");
    }

    private const int StorePageLimit = 1000;

    private static List<RingExpandSpec> NineExpansions() =>
        Enumerable.Range(0, Constants.Limit.MaxExpandFields + 1)
            .Select(index => new RingExpandSpec { Field = $"f{index}" })
            .ToList();

    private static int ClassOf(JsonElement row) => row.GetProperty("input").GetProperty("read").GetProperty("class").GetInt32();

    // Where the class form starts: the prologue, the class byte and the 40-byte header, then the
    // document id's own encoding.
    private static int FormOffsetOf(JsonElement read) =>
        Constants.Limit.RingPrologueLen + 1 + Constants.Limit.HeaderLen
        + Hex.ToBytes(read.GetProperty("id_hex").GetString()!).Length;

    // How many bytes the class form itself takes, read off the input's own members. It is the
    // table in the comment on KeyedRead written a second way, so a form that grew a member the
    // table does not name fails here.
    private static int FormLengthOf(JsonElement read)
    {
        int cursor = read.TryGetProperty("cursor_hex", out JsonElement afterHex)
            ? Hex.ToBytes(afterHex.GetString()!).Length
            : 0;

        return read.GetProperty("class").GetInt32() switch
        {
            Constants.ReadClass.RingClassGet => 0,
            Constants.ReadClass.RingClassPeek => 2 + 2,
            Constants.ReadClass.RingClassStoreList => 2 + 2 + 2 + cursor,
            Constants.ReadClass.RingClassStoreCount => 2,
            Constants.ReadClass.RingClassLeaseGet => 2 + 16,
            Constants.ReadClass.RingClassStoreGet => 2 + 2 + TextLength(read, "key"),
            Constants.ReadClass.RingClassGetFields => 1 + NamesLength(read),
            Constants.ReadClass.RingClassNearest => 2 + 1 + 1 + 1 + TextLength(read.GetProperty("nearest"), "field") + 2
                + Hex.ToBytes(read.GetProperty("nearest").GetProperty("vector_hex").GetString()!).Length,
            Constants.ReadClass.RingClassAggregate => 2 + 1 + 1 + TextLength(read.GetProperty("aggregate"), "field") + 1
                + TextLength(read.GetProperty("aggregate"), "by") + 2 + 2 + cursor,
            _ => throw new InvalidOperationException(
                $"The row names read class {read.GetProperty("class").GetInt32()}, which this step's rows do not carry. " +
                "Fix: add the class form here with its step, not to the encoder."),
        };
    }

    private static int NamesLength(JsonElement read) =>
        read.TryGetProperty("fields", out JsonElement names)
            ? names.EnumerateArray().Sum(name => 1 + System.Text.Encoding.UTF8.GetByteCount(name.GetString()!))
            : 0;

    private static int TextLength(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? System.Text.Encoding.UTF8.GetByteCount(value.GetString()!)
            : 0;

    private static RingRead Get() => new()
    {
        Class = Constants.ReadClass.RingClassGet,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
    };

    private static RingRead Peek() => WithField(Constants.ReadClass.RingClassPeek, 4, limit: 2);

    private static RingRead StoreList() => WithField(Constants.ReadClass.RingClassStoreList, 4, limit: 2);

    private static RingRead StoreCount() => WithField(Constants.ReadClass.RingClassStoreCount, 5);

    private static RingRead StoreGet() => WithField(Constants.ReadClass.RingClassStoreGet, 4, key: "grace");

    private static RingRead LeaseGet() => WithField(Constants.ReadClass.RingClassLeaseGet, 5, lease: new byte[16]);

    private static RingRead GetFields() => WithField(Constants.ReadClass.RingClassGetFields, 0, fields: ["Name"]);

    private static RingRead NearestRead() => WithField(Constants.ReadClass.RingClassNearest, 4, nearest: Nearest());

    private static RingRead AggregateRead() => WithField(Constants.ReadClass.RingClassAggregate, 3, aggregate: new RingAggregateRead
    {
        Kind = Constants.AggregateKind.AggregateReadSum,
        Field = "Amount",
        By = string.Empty,
    });

    private static RingRead WithField(
        int readClass,
        int fieldID,
        int limit = 0,
        string? key = null,
        byte[]? lease = null,
        IReadOnlyList<string>? fields = null,
        RingNearest? nearest = null,
        RingAggregateRead? aggregate = null) => new()
    {
        Class = readClass,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        FieldID = fieldID,
        Limit = limit,
        Key = key,
        Lease = lease,
        Fields = fields,
        Nearest = nearest,
        Aggregate = aggregate,
    };

    private static RingNearest Nearest() => new()
    {
        Metric = Constants.Metric.RingMetricCosine,
        K = 2,
        Field = "Vector",
        Vector = Hex.ToBytes("0000803f0000000000000000"),
    };

    private static void AssertRefused(RingRead read, Action<RingRead> breakIt, string what)
    {
        breakIt(read);
        KeyedException raised = Assert.Throws<KeyedException>(() => KeyedRead.Encode(new RingPrologue(), read));
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{what}: the refusal message is empty.");
    }
}

// The four lease classes of ring-inputs.json: claim (6), ack (7), release (8) and extend (9).
// Each names one store field and the lease on it; the clock and the claim's nonce are the owner's
// to stamp, so a client writes zeros there and the test says so byte by byte.
public sealed class LeaseTests
{
    private static List<JsonElement> Rows() => RingInputsTests.RowsOf(Constants.Opcode.OpRingKeyed)
        .Where(row => row.GetProperty("input").TryGetProperty("write", out JsonElement write)
            && write.GetProperty("class").GetInt32() >= Constants.WriteClass.OpClaim)
        .ToList();

    [Fact]
    public void EveryLeaseRowEncodesToItsPayload()
    {
        Assert.Equal(6, Rows().Count);
        Assert.Equal(3, CountOf(Constants.WriteClass.OpClaim));
        Assert.Equal(1, CountOf(Constants.WriteClass.OpAck));
        Assert.Equal(1, CountOf(Constants.WriteClass.OpRelease));
        Assert.Equal(1, CountOf(Constants.WriteClass.OpExtend));

        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(Keyed.Encode(RequestOf(row.GetProperty("input"))));
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // The lease form is the field id then, per class, the claim's count or the 16-byte lease, then
    // the owner's clock (and an extend's deadline). The clock and the claim's nonce are written as
    // zeros by a client: the owner stamps them, and a client that filled them in would be lying.
    [Fact]
    public void ALeaseFormEndsWithTheLeaseAndTheOwnerStampedClock()
    {
        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            JsonElement write = input.GetProperty("write");
            int writeClass = write.GetProperty("class").GetInt32();
            byte[] payload = Keyed.Encode(RequestOf(input));
            int fieldAt = Constants.Limit.RingPrologueLen + 1 + Constants.Limit.HeaderLen
                + Hex.ToBytes(write.GetProperty("id_hex").GetString()!).Length;

            int formLength = writeClass switch
            {
                Constants.WriteClass.OpClaim => 2 + 2 + 8 + 16,
                Constants.WriteClass.OpAck or Constants.WriteClass.OpRelease => 2 + 16 + 8,
                Constants.WriteClass.OpExtend => 2 + 16 + 8 + 8,
                _ => throw new InvalidOperationException(
                    $"The row names write class {writeClass}, which is not a lease class. " +
                    "Fix: keep the lease rows to classes 6 to 9."),
            };
            Assert.True(
                fieldAt + formLength == payload.Length,
                $"{name}: the lease form ends at byte {fieldAt + formLength} and the payload is {payload.Length} bytes.");

            int clockAt = writeClass == Constants.WriteClass.OpClaim ? fieldAt + 4 : fieldAt + 18;
            int clockLength = writeClass == Constants.WriteClass.OpExtend ? 8 : 8;
            for (int index = 0; index < clockLength; index++)
            {
                Assert.True(
                    payload[clockAt + index] == 0,
                    $"{name}: byte {clockAt + index} of the owner's clock is 0x{payload[clockAt + index]:x2}; a client writes eight zero bytes.");
            }

            if (writeClass == Constants.WriteClass.OpClaim)
            {
                for (int index = 0; index < 16; index++)
                {
                    Assert.True(
                        payload[clockAt + 8 + index] == 0,
                        $"{name}: byte {clockAt + 8 + index} of the claim's nonce is 0x{payload[clockAt + 8 + index]:x2}; the owner stamps it and a client writes sixteen zero bytes.");
                }
            }

            if (writeClass == Constants.WriteClass.OpExtend)
            {
                long until = Testdata.Long(write.GetProperty("until"));
                long written = 0;
                for (int index = 0; index < 8; index++)
                {
                    written = (written << 8) | payload[clockAt + 8 + index];
                }

                Assert.True(until == written, $"{name}: the deadline written is {written} and the row names {until}.");
            }
        }
    }

    private static int CountOf(int writeClass) =>
        Rows().Count(row => row.GetProperty("input").GetProperty("write").GetProperty("class").GetInt32() == writeClass);

    private static RingKeyedRequest RequestOf(JsonElement input) => new()
    {
        Prologue = KeyedInputs.PrologueOf(input.GetProperty("prologue")),
        Write = KeyedInputs.WriteOf(input.GetProperty("write")),
    };
}

// The seven RING_BATCH rows of ring-inputs.json: one prologue, one count byte, then each write
// operation's own class byte, header and form. The 255-operation row is the count byte's whole
// range, so it is counted explicitly rather than left to a generic sum.
public sealed class BatchTests
{
    private static List<JsonElement> Rows() => RingInputsTests.RowsOf(Constants.Opcode.OpRingBatch);

    [Fact]
    public void EveryBatchRowEncodesToItsPayload()
    {
        Assert.Equal(7, Rows().Count);
        Assert.Equal(3, Rows().Count(row => row.GetProperty("input").GetProperty("ops").GetArrayLength() == 3));
        Assert.Equal(3, Rows().Count(row => row.GetProperty("input").GetProperty("ops").GetArrayLength() == 1));
        Assert.Equal(1, Rows().Count(row => row.GetProperty("input").GetProperty("ops").GetArrayLength() == 255));

        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(Batch.Encode(RequestOf(row.GetProperty("input"))));
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // One prologue for the frame, one count byte, then each operation starts with its class byte
    // and is exactly as long as its form says. The walk must land on the last byte of the payload:
    // a count that disagrees with the operations, or a body with a stray byte, fails here by name.
    [Fact]
    public void ABatchOpensWithOnePrologueOneCountAndItsOperations()
    {
        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            byte[] payload = Batch.Encode(RequestOf(input));
            JsonElement ops = input.GetProperty("ops");

            Assert.True(
                payload.Length > Constants.Limit.RingPrologueLen,
                $"{name}: the payload is {payload.Length} bytes, too short for a prologue and a count.");
            Assert.True(
                payload[Constants.Limit.RingPrologueLen] == ops.GetArrayLength(),
                $"{name}: the count byte is {payload[Constants.Limit.RingPrologueLen]} and the row carries {ops.GetArrayLength()} operations.");

            int offset = Constants.Limit.RingPrologueLen + 1;
            int index = 0;
            foreach (JsonElement op in ops.EnumerateArray())
            {
                Assert.True(
                    offset < payload.Length,
                    $"{name}: operation {index} starts at byte {offset} and the payload is {payload.Length} bytes.");
                Assert.True(
                    payload[offset] == op.GetProperty("class").GetInt32(),
                    $"{name}: operation {index} starts with class 0x{payload[offset]:x2} and the row says {op.GetProperty("class").GetInt32()}.");
                offset += BodyLengthOf(op);
                index++;
            }

            Assert.True(
                offset == payload.Length,
                $"{name}: the operations end at byte {offset} and the payload is {payload.Length} bytes.");
        }
    }

    [Fact]
    public void ABatchTheOwnerWouldRefuseIsRefusedHere()
    {
        AssertRefused(new RingBatchRequest(), "a batch of no operations");
        AssertRefused(
            new RingBatchRequest { Ops = Enumerable.Range(0, Constants.Limit.MaxBatchOps + 1).Select(_ => Insert()).ToList() },
            "a batch of 256 operations");
        AssertRefused(
            new RingBatchRequest { Ops = [new RingWrite { Class = Constants.ReadClass.RingClassGet, EncID = Hex.ToBytes("506164610000") }] },
            "a read class in a batch");
        AssertRefused(
            new RingBatchRequest { Ops = [new RingWrite { Class = 10, EncID = Hex.ToBytes("506164610000") }] },
            "class 10 in a batch");
    }

    private static void AssertRefused(RingBatchRequest request, string what)
    {
        KeyedException raised = Assert.Throws<KeyedException>(() => Batch.Encode(request));
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{what}: the refusal message is empty.");
    }

    // The body of one operation: its class byte, the 40-byte header, the document id and the
    // class's form. The forms are the write classes' own, in the sizes the wire table gives.
    private static int BodyLengthOf(JsonElement op)
    {
        int length = 1 + Constants.Limit.HeaderLen + Hex.ToBytes(op.GetProperty("id_hex").GetString()!).Length;
        int writeClass = op.GetProperty("class").GetInt32();
        return writeClass switch
        {
            Constants.WriteClass.OpInsert or Constants.WriteClass.OpUpsert => length
                + 4 + Hex.ToBytes(op.GetProperty("id_value_hex").GetString()!).Length
                + 2 + op.GetProperty("fields").EnumerateArray()
                    .Sum(field => 2 + 4 + Hex.ToBytes(field.GetProperty("value_hex").GetString()!).Length),
            Constants.WriteClass.OpDelete => length + 1,
            Constants.WriteClass.OpClaim => length + 2 + 2 + 8 + 16,
            Constants.WriteClass.OpAck or Constants.WriteClass.OpRelease => length + 2 + 16 + 8,
            Constants.WriteClass.OpExtend => length + 2 + 16 + 8 + 8,
            _ => throw new InvalidOperationException(
                $"The row names write class {writeClass}, which this step's batch rows do not carry. " +
                "Fix: add the class body here with its step."),
        };
    }

    private static RingBatchRequest RequestOf(JsonElement input) => new()
    {
        Prologue = KeyedInputs.PrologueOf(input.GetProperty("prologue")),
        Ops = input.GetProperty("ops").EnumerateArray().Select(KeyedInputs.WriteOf).ToList(),
    };

    private static RingWrite Insert() => new()
    {
        Class = Constants.WriteClass.OpInsert,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        IDValue = TypedValue.FromBytes(Hex.ToBytes("020400000061646100")),
        Fields = [new RingFieldWrite { FieldID = 2, Value = Hex.ToBytes("020400000041646100") }],
    };
}

// The six RING_GET_MANY rows of ring-inputs.json: one prologue, one count byte, then each key as
// a 2-byte length and the body of a keyed get or get_fields. A key's body is why the frame's
// length cannot be computed from the count alone, so the walk asserts every length.
public sealed class GetManyTests
{
    private static List<JsonElement> Rows() => RingInputsTests.RowsOf(Constants.Opcode.OpRingGetMany);

    [Fact]
    public void EveryGetManyRowEncodesToItsPayload()
    {
        Assert.Equal(6, Rows().Count);
        Assert.Equal(17, Rows().Sum(row => row.GetProperty("input").GetProperty("reads").GetArrayLength()));
        Assert.Equal(1, Rows().Count(row => row.GetProperty("input").GetProperty("reads").GetArrayLength() == 1));
        Assert.Equal(1, Rows().Count(row => row.GetProperty("input").GetProperty("reads").GetArrayLength() == 2));
        Assert.Equal(3, Rows().Count(row => row.GetProperty("input").GetProperty("reads").GetArrayLength() == 3));
        Assert.Equal(1, Rows().Count(row => row.GetProperty("input").GetProperty("reads").GetArrayLength() == 5));

        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            string expected = row.GetProperty("payload_hex").GetString()!;
            string actual = Hex.FromBytes(GetMany.Encode(RequestOf(row.GetProperty("input"))));
            Assert.True(
                expected == actual,
                $"{name}: wrote {actual}; the corpus froze {expected}.");
        }
    }

    // One prologue, one count byte, then per key a 2-byte length and exactly that many bytes, each
    // body opening with the class byte of a get or a get_fields. The walk must land on the last
    // byte of the payload, so a length that disagrees with its body fails here by name.
    [Fact]
    public void EveryKeyIsALengthAndItsBodyEndingTheFrame()
    {
        foreach (JsonElement row in Rows())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            byte[] payload = GetMany.Encode(RequestOf(input));
            JsonElement reads = input.GetProperty("reads");

            Assert.True(
                payload[Constants.Limit.RingPrologueLen] == reads.GetArrayLength(),
                $"{name}: the count byte is {payload[Constants.Limit.RingPrologueLen]} and the row carries {reads.GetArrayLength()} keys.");

            int offset = Constants.Limit.RingPrologueLen + 1;
            int index = 0;
            foreach (JsonElement read in reads.EnumerateArray())
            {
                Assert.True(
                    offset + 2 <= payload.Length,
                    $"{name}: key {index} starts at byte {offset} and the payload is {payload.Length} bytes, so its length is missing.");
                int length = (payload[offset] << 8) | payload[offset + 1];
                Assert.True(length > 0, $"{name}: key {index} has a length of 0.");
                Assert.True(
                    offset + 2 + length <= payload.Length,
                    $"{name}: key {index} claims {length} bytes at byte {offset} and {payload.Length - offset - 2} follow.");
                Assert.True(
                    payload[offset + 2] is Constants.ReadClass.RingClassGet or Constants.ReadClass.RingClassGetFields,
                    $"{name}: key {index} is class 0x{payload[offset + 2]:x2}; a get-many carries get and get_fields only.");
                Assert.True(
                    payload[offset + 2] == read.GetProperty("class").GetInt32(),
                    $"{name}: key {index} is class 0x{payload[offset + 2]:x2} and the row says {read.GetProperty("class").GetInt32()}.");
                offset += 2 + length;
                index++;
            }

            Assert.True(
                offset == payload.Length,
                $"{name}: the keys end at byte {offset} and the payload is {payload.Length} bytes.");
        }
    }

    [Fact]
    public void AGetManyTheOwnerWouldRefuseIsRefusedHere()
    {
        AssertRefused(new RingGetManyRequest(), "a get-many of no keys");
        AssertRefused(
            new RingGetManyRequest
            {
                Reads = Enumerable.Range(0, Constants.Limit.MaxGetManyKeys + 1).Select(_ => Get()).ToList(),
            },
            "a get-many of 256 keys");
        AssertRefused(new RingGetManyRequest { Reads = [Peek()] }, "a peek key in a get-many");

        RingRead expanded = Get();
        expanded.Options.Expand = [new RingExpandSpec { Field = "Author" }];
        AssertRefused(new RingGetManyRequest { Reads = [expanded] }, "a key asking for expand");
    }

    private static void AssertRefused(RingGetManyRequest request, string what)
    {
        KeyedException raised = Assert.Throws<KeyedException>(() => GetMany.Encode(request));
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{what}: the refusal message is empty.");
    }

    private static RingGetManyRequest RequestOf(JsonElement input) => new()
    {
        Prologue = KeyedInputs.PrologueOf(input.GetProperty("prologue")),
        Reads = input.GetProperty("reads").EnumerateArray().Select(KeyedInputs.ReadOf).ToList(),
    };

    private static RingRead Get() => new()
    {
        Class = Constants.ReadClass.RingClassGet,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
    };

    private static RingRead Peek() => new()
    {
        Class = Constants.ReadClass.RingClassPeek,
        BucketID = 2254663609795936277UL,
        DeclVersion = 1,
        SchemaSeen = 1,
        EncID = Hex.ToBytes("506164610000"),
        FieldID = 4,
        Limit = 2,
    };
}

// One reader for the input forms of ring-inputs.json, so the write rows of this file, the lease
// rows, the batch's operation list and the get-many's key list all build the codec's own types
// from one place. A member the row leaves out stays at its Go zero, exactly as the codec defaults
// it, and no row carries a member its class does not use.
internal static class KeyedInputs
{
    internal static RingPrologue PrologueOf(JsonElement prologue) => new()
    {
        Epoch = Testdata.Ulong(prologue.GetProperty("epoch")),
        StateSeq = Testdata.Ulong(prologue.GetProperty("state_seq")),
        DeadlineMs = (uint)Testdata.Long(prologue.GetProperty("deadline_ms")),
    };

    internal static RingWrite WriteOf(JsonElement write)
    {
        int writeClass = write.GetProperty("class").GetInt32();
        var parsed = new RingWrite
        {
            Class = writeClass,
            BucketID = Testdata.Ulong(write.GetProperty("bucket_id")),
            DeclVersion = Testdata.Long(write.GetProperty("decl_version")),
            SchemaSeen = Testdata.Long(write.GetProperty("schema_seen")),
            EncID = Hex.ToBytes(write.GetProperty("id_hex").GetString()!),
            IDValue = write.TryGetProperty("id_value_hex", out JsonElement idValue)
                ? TypedValue.FromBytes(Hex.ToBytes(idValue.GetString()!))
                : null,
            Fields = write.TryGetProperty("fields", out JsonElement fields)
                ? fields.EnumerateArray().Select(field => FieldOf(field, writeClass)).ToList()
                : null,
            Guard = write.TryGetProperty("guard", out JsonElement guard)
                ? guard.EnumerateArray().Select(term => new RingGuardTerm
                {
                    FieldID = term.GetProperty("id").GetInt32(),
                    Value = TypedValue.FromBytes(Hex.ToBytes(term.GetProperty("value_hex").GetString()!)),
                }).ToList()
                : null,
            Return = write.TryGetProperty("return", out JsonElement mode)
                ? mode.GetInt32()
                : Constants.Trailer.ReturnMode.ReturnNone,
        };

        if (write.TryGetProperty("count", out JsonElement count))
        {
            parsed.Count = (int)Testdata.Long(count);
        }

        if (write.TryGetProperty("lease_hex", out JsonElement lease))
        {
            parsed.Lease = Hex.ToBytes(lease.GetString()!);
        }

        if (write.TryGetProperty("until", out JsonElement until))
        {
            parsed.Until = Testdata.Long(until);
        }

        return parsed;
    }

    internal static RingRead ReadOf(JsonElement read)
    {
        var parsed = new RingRead
        {
            Class = read.GetProperty("class").GetInt32(),
            BucketID = Testdata.Ulong(read.GetProperty("bucket_id")),
            DeclVersion = Testdata.Long(read.GetProperty("decl_version")),
            SchemaSeen = Testdata.Long(read.GetProperty("schema_seen")),
            EncID = Hex.ToBytes(read.GetProperty("id_hex").GetString()!),
        };

        if (read.TryGetProperty("field_id", out JsonElement fieldID))
        {
            parsed.FieldID = (int)Testdata.Long(fieldID);
        }

        if (read.TryGetProperty("limit", out JsonElement limit))
        {
            parsed.Limit = (int)Testdata.Long(limit);
        }

        if (read.TryGetProperty("cursor_hex", out JsonElement cursor))
        {
            parsed.After = Hex.ToBytes(cursor.GetString()!);
        }

        if (read.TryGetProperty("lease_hex", out JsonElement lease))
        {
            parsed.Lease = Hex.ToBytes(lease.GetString()!);
        }

        if (read.TryGetProperty("key", out JsonElement key))
        {
            parsed.Key = key.GetString();
        }

        if (read.TryGetProperty("fields", out JsonElement names))
        {
            parsed.Fields = names.EnumerateArray().Select(name => name.GetString()!).ToList();
        }

        if (read.TryGetProperty("nearest", out JsonElement nearest))
        {
            parsed.Nearest = new RingNearest
            {
                Metric = nearest.GetProperty("metric").GetInt32(),
                K = nearest.GetProperty("k").GetInt32(),
                Field = nearest.GetProperty("field").GetString()!,
                Vector = Hex.ToBytes(nearest.GetProperty("vector_hex").GetString()!),
            };
        }

        if (read.TryGetProperty("aggregate", out JsonElement aggregate))
        {
            parsed.Aggregate = new RingAggregateRead
            {
                Kind = aggregate.GetProperty("kind").GetInt32(),
                Field = aggregate.GetProperty("field").GetString(),
                By = aggregate.GetProperty("by").GetString(),
            };
        }

        if (read.TryGetProperty("options", out JsonElement options))
        {
            parsed.Options = OptionsOf(options);
        }

        return parsed;
    }

    private static RingReadOptions OptionsOf(JsonElement options)
    {
        var parsed = new RingReadOptions();
        if (options.TryGetProperty("local", out JsonElement local))
        {
            parsed.Local = local.GetBoolean();
        }

        if (options.TryGetProperty("expand", out JsonElement expand))
        {
            parsed.Expand = expand.EnumerateArray().Select(spec => new RingExpandSpec
            {
                Field = Text(spec, "field"),
                Database = Text(spec, "database"),
                Bucket = Text(spec, "bucket"),
                Fields = spec.TryGetProperty("fields", out JsonElement names)
                    ? names.EnumerateArray().Select(name => name.GetString()!).ToList()
                    : null,
            }).ToList();
        }

        return parsed;
    }

    // A document write's field value is a typed value, except a rename's, which is a 2-byte field
    // id and nothing else; a store verb's field carries its argument document instead. A lease
    // class's field entry is the field id alone.
    private static RingFieldWrite FieldOf(JsonElement field, int writeClass) => new()
    {
        FieldID = field.GetProperty("id").GetInt32(),
        Operator = field.TryGetProperty("op", out JsonElement op) ? op.GetInt32() : 0,
        Verb = field.TryGetProperty("verb", out JsonElement verb) ? verb.GetInt32() : 0,
        Value = writeClass == Constants.WriteClass.OpStoreVerb ? null : BytesOf(field),
        Argument = writeClass == Constants.WriteClass.OpStoreVerb ? BytesOf(field) : null,
    };

    private static byte[]? BytesOf(JsonElement form) =>
        form.TryGetProperty("value_hex", out JsonElement hex) ? Hex.ToBytes(hex.GetString()!) : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

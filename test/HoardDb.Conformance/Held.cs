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
using HoardDb.Wire;

namespace HoardDb.Conformance;

/// <summary>
/// One named reason a corpus row is not run by a test, and where it is lifted. A hold is never
/// anonymous: the reason is what a reviewer reads to decide whether the row still deserves to wait.
/// </summary>
public sealed class HeldRule
{
    /// <summary>Creates the rule <paramref name="name"/> with the reason <paramref name="reason"/>.</summary>
    /// <exception cref="ArgumentException">The name or the reason is blank.</exception>
    public HeldRule(string name, string reason)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A held rule needs a name, such as \"uri-phase-2\".", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException($"Held rule \"{name}\" needs a reason: what is held, and what lifts the hold.", nameof(reason));
        }

        Name = name;
        Reason = reason;
    }

    /// <summary>The name a row's hold cites.</summary>
    public string Name { get; }

    /// <summary>Why the row is held, and where it is lifted.</summary>
    public string Reason { get; }

    /// <inheritdoc />
    public override string ToString() => $"{Name}: {Reason}";
}

/// <summary>
/// The run-or-held registry of the conformance corpus. Every row is either run by a named test
/// (<see cref="Run"/>) or held by a registered <see cref="HeldRule"/> (<see cref="Hold"/>); a row
/// with neither is reported by <see cref="Uncovered"/>, which is what keeps a newly added vector
/// from passing unnoticed.
/// </summary>
public sealed class Held
{
    private readonly Dictionary<string, HeldRule> rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> dispositions = new(StringComparer.Ordinal);

    /// <summary>Registers the rule <paramref name="name"/> with <paramref name="reason"/> and returns it.</summary>
    /// <exception cref="InvalidOperationException">The name is already registered; reuse the rule that was returned.</exception>
    public HeldRule Rule(string name, string reason)
    {
        var rule = new HeldRule(name, reason);
        if (rules.ContainsKey(rule.Name))
        {
            throw new InvalidOperationException(
                $"Held rule \"{rule.Name}\" is already registered. Fix: reuse the HeldRule the first Rule call returned.");
        }

        rules.Add(rule.Name, rule);
        return rule;
    }

    /// <summary>Records that <paramref name="test"/> runs the row <paramref name="row"/>.</summary>
    /// <exception cref="InvalidOperationException">The row already has a disposition.</exception>
    public void Run(string row, string test)
    {
        if (string.IsNullOrWhiteSpace(test))
        {
            throw new ArgumentException($"Row \"{row}\" needs the name of the test that runs it.", nameof(test));
        }

        Register(row, $"run by {test}");
    }

    /// <summary>Records that <paramref name="row"/> is held by the registered <paramref name="rule"/>.</summary>
    /// <exception cref="InvalidOperationException">The rule is not registered, or the row already has a disposition.</exception>
    public void Hold(string row, HeldRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rules.TryGetValue(rule.Name, out HeldRule? registered) || !ReferenceEquals(registered, rule))
        {
            throw new InvalidOperationException(
                $"Held rule \"{rule.Name}\" is not registered. Fix: call held.Rule(\"{rule.Name}\", \"why\") first and hold with the rule it returns.");
        }

        Register(row, $"held by \"{rule.Name}\": {rule.Reason}");
    }

    /// <summary>The rows of <paramref name="rows"/> that are neither run nor held, in the order given, once each.</summary>
    public IReadOnlyList<string> Uncovered(IEnumerable<string> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in rows)
        {
            if (!dispositions.ContainsKey(row) && seen.Add(row))
            {
                missing.Add(row);
            }
        }

        return missing;
    }

    private void Register(string row, string disposition)
    {
        if (string.IsNullOrWhiteSpace(row))
        {
            throw new ArgumentException("A corpus row needs a key, such as \"driver-vectors/v1.json:ring list one bucket\".", nameof(row));
        }

        if (dispositions.TryGetValue(row, out string? existing))
        {
            throw new InvalidOperationException(
                $"Row \"{row}\" is already {existing}. Fix: give each row exactly one disposition.");
        }

        dispositions.Add(row, disposition);
    }
}

/// <summary>
/// One row of the testdata corpus: the key it is registered under, the file it comes from, and the
/// test that runs it or the rule that holds it. Exactly one of the two is set.
/// </summary>
public sealed class CorpusRow
{
    /// <summary>Creates the row; <paramref name="runBy"/> and <paramref name="heldRule"/> are exclusive.</summary>
    /// <exception cref="ArgumentException">The key is blank, or the row has neither or both dispositions.</exception>
    public CorpusRow(string key, string file, string? runBy, string? heldRule)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("A corpus row needs a key, such as \"driver-vectors/v1.json:ring list one bucket\".", nameof(key));
        }

        if ((runBy is null) == (heldRule is null))
        {
            throw new ArgumentException(
                $"Row \"{key}\" needs exactly one disposition: the test that runs it, or the rule that holds it.", nameof(runBy));
        }

        Key = key;
        File = file;
        RunBy = runBy;
        HeldRule = heldRule;
    }

    /// <summary>The key the row is registered under: the file and the row's own name.</summary>
    public string Key { get; }

    /// <summary>The vector file the row comes from, such as <c>driver-vectors/v1.json</c>.</summary>
    public string File { get; }

    /// <summary>The test that replays the row, or null when a rule holds it.</summary>
    public string? RunBy { get; }

    /// <summary>The held rule's name, or null when a test runs the row.</summary>
    public string? HeldRule { get; }
}


/// <summary>
/// The run-or-held catalogue of the whole corpus: every row of every file under <c>testdata/</c>,
/// with the one test that replays it or the one rule that holds it. The catalogue is declared here,
/// beside <see cref="Held"/>, so a row added to the corpus is a row this file does not know yet and
/// <c>EveryRowIsRunOrHeld</c> fails until someone decides about it.
/// </summary>
public static class Corpus
{
    private static readonly JsonElement Bson = Load("bson-vectors/v1.json");
    private static readonly JsonElement RingConstants = Load("driver-vectors/ring-constants.json");
    private static readonly JsonElement RingInputs = Load("driver-vectors/ring-inputs.json");
    private static readonly JsonElement Vectors = Load("driver-vectors/v1.json");
    private static readonly JsonElement Routing = Load("driver-vectors/ring-routing.json");
    private static readonly JsonElement Scram = Load("driver-vectors/scram-argon2id.json");
    private static readonly JsonElement TrustVectors = Load("trust-vectors/v1.json");
    private static readonly JsonElement Uri = Load("uri-vectors/v1.json");

    private static readonly Dictionary<string, string> HeldReasons = new(StringComparer.Ordinal)
    {
        ["uri-phase-2"] =
            "The URI vectors are phase 2 (spec section 1, owner ruling 5): nothing here reads a connection URI.",
        ["server-canonical"] =
            "The bytes are a request no typed caller can write: a reordered member, a widened integer, a written " +
            "default, an extra member, a truncated body or a trailing byte. The request reader that refuses them is " +
            "phase 2, so phase 1a records the row instead of replaying it.",
        ["no-request-codec"] =
            "RING_TOPOLOGY is node to node: no driver forms a topology request, so its refused requests wait for the " +
            "topology reader of phase 2.",
        ["not-a-ring-request"] =
            "CLUSTER_PROBE is node to node and no driver sends it, so its refused requests have no caller to replay them.",
        ["auth-fail-phase-1b"] =
            "The AUTH_FAIL frame's decoder lands with the login of phase 1b (step D15).",
        ["login-phase-1b"] =
            "The AUTH and session exchanges are replayed by the login and connection of phase 1b (step D15).",
        ["certificate-fingerprint"] =
            "The row fingerprints the subject public key inside a certificate PEM; no phase-1a code parses a " +
            "certificate, and the trust work that does lifts this hold.",
        ["topology-reply"] =
            "The reply carries a topology body (the member blobs and the slot table). The phase-1a reply decoder reads " +
            "one RING_REPLY envelope; the topology reader is phase 2.",
        ["reply-semantics"] =
            "The reply is refused on what its members mean together: an extra member a lenient reader keeps, a member " +
            "written at its zero, a seeding state, a user change's drop sequence or a version ordering. Those checks " +
            "land with phase 2's admin and change replies.",
    };

    /// <summary>Registers each row of <see cref="Rows"/> as run or held in <paramref name="held"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is null.</exception>
    public static void Register(Held held)
    {
        ArgumentNullException.ThrowIfNull(held);
        var rules = new Dictionary<string, HeldRule>(StringComparer.Ordinal);
        foreach (CorpusRow row in Rows)
        {
            if (row.HeldRule is null)
            {
                held.Run(row.Key, row.RunBy!);
                continue;
            }

            if (!rules.TryGetValue(row.HeldRule, out HeldRule? rule))
            {
                rule = held.Rule(row.HeldRule, ReasonOf(row.HeldRule));
                rules.Add(row.HeldRule, rule);
            }

            held.Hold(row.Key, rule);
        }
    }

    /// <summary>The reason the rule <paramref name="heldRule"/> records; it is what the registry prints.</summary>
    /// <exception cref="InvalidOperationException">The catalogue has no such rule.</exception>
    public static string ReasonOf(string heldRule) =>
        HeldReasons.TryGetValue(heldRule, out string? reason)
            ? reason
            : throw new InvalidOperationException(
                $"The corpus catalogue has no held rule \"{heldRule}\". Fix: add the rule to Corpus with what it holds and what lifts it.");

    private static List<CorpusRow> Catalogue()
    {
        var rows = new List<CorpusRow>();
        BsonRows(rows);
        RingConstantRows(rows);
        ScalarConstantRows(rows, "driver-vectors/server-limits.json", "ConstantsTests.ServerLimitsMatchServerLimitsFile");
        ScalarConstantRows(rows, "driver-vectors/consume-constants.json", "ConstantsTests.ConsumeConstantsMatchConsumeConstantsFile");
        RingInputRows(rows);
        DriverVectorRows(rows);
        RoutingRows(rows);
        ScramRows(rows);
        TrustVectorRows(rows);
        UriRows(rows);
        return rows;
    }

    private static void Add(List<CorpusRow> rows, string file, string name, string? runBy, string? heldRule) =>
        rows.Add(new CorpusRow($"{file}:{name}", file, runBy, heldRule));

    private static JsonElement Load(string file)
    {
        using JsonDocument document = Testdata.Load(file);
        return document.RootElement.Clone();
    }

    private static void BsonRows(List<CorpusRow> rows)
    {
        const string File = "bson-vectors/v1.json";
        foreach (JsonElement vector in Bson.GetProperty("vectors").EnumerateArray())
        {
            string runBy = vector.GetProperty("kind").GetString() switch
            {
                "encode" => "BsonEncodeTests.EveryEncodeRowWritesExactlyItsBytes",
                "size" => "BsonEncodeTests.EverySizeRowWritesADocumentOfItsLength",
                "decode" => "BsonDecodeTests.EveryDecodeRowReadsItsDocument",
                "reject" => "BsonDecodeTests.EveryRejectRowIsRefusedAsAProtocolError",
                "encode_refuse" => "BsonDecodeTests.TheEncoderRefusesTheDocumentBeforeItWritesAByte",
                "datetime_floor" => "BsonDecodeTests.EveryDatetimeFloorRowFloorsToItsMillisAndWritesItsBytes",
                string kind => throw Unknown(File, vector, $"kind \"{kind}\""),
                null => throw Unknown(File, vector, "a row with no kind"),
            };
            Add(rows, File, vector.GetProperty("name").GetString()!, runBy, null);
        }
    }

    private static void RingConstantRows(List<CorpusRow> rows)
    {
        const string File = "driver-vectors/ring-constants.json";
        const string Run = "ConstantsTests.ConstantsMatchRingConstants";

        foreach (string section in new[]
        {
            "opcodes", "write_classes", "read_classes", "verbs", "update_operators", "key_tags",
            "aggregate_kinds", "metrics", "codes", "limits", "documents",
        })
        {
            foreach (JsonElement entry in RingConstants.GetProperty(section).EnumerateArray())
            {
                Add(rows, File, $"{section}/{entry.GetProperty("name").GetString()}", Run, null);
            }
        }

        foreach (JsonProperty entry in RingConstants.GetProperty("trailer").EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Array)
            {
                Add(rows, File, $"trailer/{entry.Name}", Run, null);
                continue;
            }

            foreach (JsonElement mode in entry.Value.EnumerateArray())
            {
                Add(rows, File, $"trailer/{entry.Name}/{mode.GetProperty("name").GetString()}", Run, null);
            }
        }

        foreach (JsonProperty group in RingConstants.GetProperty("words").EnumerateObject())
        {
            Add(rows, File, $"words/{group.Name}", Run, null);
        }

        foreach (JsonProperty rule in RingConstants.GetProperty("value_rules").EnumerateObject())
        {
            Add(rows, File, $"value_rules/{rule.Name}", Run, null);
        }

        foreach (JsonProperty words in RingConstants.GetProperty("type_words").EnumerateObject())
        {
            Add(rows, File, $"type_words/{words.Name}", Run, null);
        }
    }

    private static void ScalarConstantRows(List<CorpusRow> rows, string file, string runBy)
    {
        foreach (JsonProperty constant in Load(file).EnumerateObject())
        {
            if (constant.Name is "format" or "license")
            {
                continue;
            }

            Add(rows, file, constant.Name, runBy, null);
        }
    }

    private static void RingInputRows(List<CorpusRow> rows)
    {
        const string File = "driver-vectors/ring-inputs.json";
        foreach (JsonElement row in RingInputs.GetProperty("rows").EnumerateArray())
        {
            string name = row.GetProperty("row").GetString()!;
            JsonElement input = row.GetProperty("input");
            int opcode = row.GetProperty("opcode").GetInt32();
            string runBy = opcode switch
            {
                Constants.Opcode.OpRingList or Constants.Opcode.OpRingCount or Constants.Opcode.OpRingAdmin =>
                    "RingInputsTests.EveryRingListCountAndAdminRowEncodesToItsPayload",
                Constants.Opcode.OpRingKeyed => KeyedRowTest(File, name, input),
                Constants.Opcode.OpRingBatch => "BatchTests.EveryBatchRowEncodesToItsPayload",
                Constants.Opcode.OpRingGetMany => "GetManyTests.EveryGetManyRowEncodesToItsPayload",
                _ => throw new InvalidOperationException(
                    $"Row \"{name}\" of {File} names opcode {opcode}, which the catalogue has no test for. " +
                    "Fix: add the opcode here with its step, or hold the row by a rule."),
            };
            Add(rows, File, name, runBy, null);
        }

        foreach (JsonElement intent in RingInputs.GetProperty("intents").EnumerateArray())
        {
            Add(rows, File, intent.GetProperty("row").GetString()!, "IntentsTests.EveryIntentIsRefusedWithItsMessage", null);
        }
    }

    private static string KeyedRowTest(string file, string name, JsonElement input)
    {
        JsonElement form = input.TryGetProperty("write", out JsonElement write) ? write : input.GetProperty("read");
        int wireClass = form.GetProperty("class").GetInt32();
        return wireClass switch
        {
            Constants.WriteClass.OpInsert or Constants.WriteClass.OpUpdate or Constants.WriteClass.OpUpsert
                or Constants.WriteClass.OpDelete or Constants.WriteClass.OpStoreVerb =>
                "WriteTests.EveryKeyedWriteRowEncodesToItsPayload",
            Constants.WriteClass.OpClaim or Constants.WriteClass.OpAck or Constants.WriteClass.OpRelease
                or Constants.WriteClass.OpExtend => "LeaseTests.EveryLeaseRowEncodesToItsPayload",
            >= Constants.ReadClass.RingClassGet and <= Constants.ReadClass.RingClassAggregate =>
                "ReadTests.EveryKeyedReadRowEncodesToItsPayload",
            _ => throw new InvalidOperationException(
                $"Row \"{name}\" of {file} names class {wireClass}, which the catalogue has no test for. " +
                "Fix: add the class here with its step, or hold the row by a rule."),
        };
    }

    private static void DriverVectorRows(List<CorpusRow> rows)
    {
        const string File = "driver-vectors/v1.json";
        HashSet<string> intents = RingInputs.GetProperty("intents").EnumerateArray()
            .Select(intent => intent.GetProperty("row").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (JsonElement row in Vectors.GetProperty("vectors").EnumerateArray())
        {
            string name = row.GetProperty("name").GetString()!;
            string group = row.GetProperty("group").GetString()!;
            string kind = row.GetProperty("kind").GetString()!;

            switch (group)
            {
                case "frame":
                    Add(rows, File, name, "FrameTests.FrameRowsMatchTheCorpus", null);
                    break;

                case "decode":
                    switch (row.GetProperty("expect").GetProperty("result").GetString())
                    {
                        case "error":
                            Add(rows, File, name, "RefusedRowsTests.EveryDecodedErrorFrameIsTheErrorTheRowNames", null);
                            break;
                        case "auth_fail":
                            Add(rows, File, name, null, "auth-fail-phase-1b");
                            break;
                        default:
                            throw Unknown(File, row, "a decode row with no result this catalogue knows");
                    }

                    break;

                case "trust":
                    if (row.TryGetProperty("known_servers", out _))
                    {
                        Add(rows, File, name, "TrustRowsTests.EveryKnownServersRowIsParsedAsTheCorpusSays", null);
                    }
                    else if (row.TryGetProperty("certificate_pem", out _))
                    {
                        Add(rows, File, name, null, "certificate-fingerprint");
                    }
                    else
                    {
                        throw Unknown(File, row, "a trust row that is neither known_servers nor a certificate");
                    }

                    break;

                case "auth":
                case "session":
                    Add(rows, File, name, null, "login-phase-1b");
                    break;

                case "ring" when kind == "exchange":
                    Add(rows, File, name, ExchangeTest(File, row), null);
                    break;

                case "ring" when kind == "refuse":
                    AddRefusedRingRow(rows, File, name, row, intents);
                    break;

                default:
                    throw Unknown(File, row, $"group \"{group}\" with kind \"{kind}\"");
            }
        }
    }

    private static string ExchangeTest(string file, JsonElement row)
    {
        int answer = row.GetProperty("response").GetProperty("opcode").GetInt32();
        return answer switch
        {
            Constants.Opcode.OpRingReply => "ExchangeTests.EveryRingReplyDecodesAndWritesBackItsBytes",
            162 => "ExchangeTests.EveryErrorFrameDecodesAndWritesBackItsBytes",
            155 => "ExchangeTests.TheClusterProbeReplyIsTheEnvelopeAndItsBody",
            _ => throw Unknown(file, row, $"an exchange answered by opcode {answer}"),
        };
    }

    // The reply-direction refusals the phase-1a decoders leave through are named here for the same
    // reason the holds exist: the row is recorded, and the step that lifts each hold is written down.
    internal static readonly HashSet<string> TopologyReplyRows = new(StringComparer.Ordinal)
    {
        "ring topology reply refused: members out of order",
        "ring topology reply refused: an extra member",
        "ring topology reply refused: a reserved flag bit",
        "ring topology reply refused: a witness that is also ranked",
        "ring topology reply refused: an empty witnesses blob",
        "ring topology reply refused: a widened integer",
        "ring topology reply refused: a non-canonical varint",
        "ring topology reply refused: a truncated table",
        "ring topology reply refused: a padded table",
        "ring topology reply refused: unchanged with blobs",
    };

    internal static readonly HashSet<string> ReplySemanticsRows = new(StringComparer.Ordinal)
    {
        "ring reply refused: an extra member",
        "ring reply refused: a written default",
        "ring admin reply refused: an unknown seeding state",
        "ring admin reply refused: show_users without user_drop_seq",
        "ring admin reply refused: a user change reply with a list",
        "ring admin reply refused: a next version that is not above the cluster version",
    };

    /// <summary>Every row of the corpus, in file order.</summary>
    public static IReadOnlyList<CorpusRow> Rows { get; } = Catalogue();

    private static void AddRefusedRingRow(List<CorpusRow> rows, string file, string name, JsonElement row, HashSet<string> intents)
    {
        if (intents.Contains(name))
        {
            Add(rows, file, name, "IntentsTests.EveryIntentIsRefusedWithItsMessage", null);
            return;
        }

        if (row.GetProperty("refuse").GetProperty("direction").GetString() == "request")
        {
            int opcode = row.GetProperty("request").GetProperty("opcode").GetInt32();
            Add(rows, file, name, null, opcode switch
            {
                Constants.Opcode.OpRingTopology => "no-request-codec",
                154 => "not-a-ring-request",
                _ => "server-canonical",
            });
            return;
        }

        if (TopologyReplyRows.Contains(name))
        {
            Add(rows, file, name, null, "topology-reply");
            return;
        }

        if (ReplySemanticsRows.Contains(name))
        {
            Add(rows, file, name, null, "reply-semantics");
            return;
        }

        Add(rows, file, name, "RefusedRowsTests.EveryRefusedReplyOrErrorIsRefused", null);
    }

    private static void RoutingRows(List<CorpusRow> rows)
    {
        const string File = "driver-vectors/ring-routing.json";
        foreach (JsonElement placement in Routing.GetProperty("placements").EnumerateArray())
        {
            string name = $"placement/{placement.GetProperty("database").GetString()}/" +
                $"{placement.GetProperty("bucket").GetString()}/{placement.GetProperty("id").GetString()}";
            Add(rows, File, name, "RoutingVectors.EveryPlacementLandsInTheServersSlot", null);
        }

        foreach (JsonElement plan in Routing.GetProperty("plans").EnumerateArray())
        {
            Add(rows, File, $"plan/{plan.GetProperty("name").GetString()}", "RoutingVectors.EveryPlanRowMakesTheServersFrames", null);
        }
    }

    private static void ScramRows(List<CorpusRow> rows)
    {
        const string File = "driver-vectors/scram-argon2id.json";
        Add(rows, File, "rfc7677", "ScramVectors.Rfc7677Arithmetic", null);
        foreach (JsonElement exchange in Scram.GetProperty("exchanges").EnumerateArray())
        {
            Add(rows, File, $"exchange/{exchange.GetProperty("name").GetString()}", "ScramVectors.ExchangeRowsMatch", null);
        }

        foreach (JsonElement window in Scram.GetProperty("window").EnumerateArray())
        {
            Add(rows, File, $"window/{window.GetProperty("name").GetString()}", "ScramVectors.WindowRowsAreAcceptedOrRefused", null);
        }
    }

    private static void TrustVectorRows(List<CorpusRow> rows)
    {
        const string File = "trust-vectors/v1.json";
        foreach (JsonElement row in TrustVectors.GetProperty("vectors").EnumerateArray())
        {
            string runBy = row.GetProperty("group").GetString() switch
            {
                "canonical" => "TrustVectors.CanonicalAddresses",
                "parse" => "TrustVectors.FileTextLoads",
                "lookup" => "TrustVectors.LookupsMatchTheRecordedKey",
                "safety" => "TrustVectors.PathSafetyRefusals",
                "save" => "TrustVectors.SavesRewriteTheFile",
                string group => throw Unknown(File, row, $"group \"{group}\""),
                null => throw Unknown(File, row, "a row with no group"),
            };
            Add(rows, File, row.GetProperty("name").GetString()!, runBy, null);
        }
    }

    private static void UriRows(List<CorpusRow> rows)
    {
        const string File = "uri-vectors/v1.json";
        foreach (JsonElement accepted in Uri.GetProperty("cases").EnumerateArray())
        {
            Add(rows, File, $"case/{accepted.GetProperty("name").GetString()}", null, "uri-phase-2");
        }

        foreach (JsonElement refused in Uri.GetProperty("invalid").EnumerateArray())
        {
            Add(rows, File, $"invalid/{refused.GetProperty("name").GetString()}", null, "uri-phase-2");
        }
    }

    private static InvalidOperationException Unknown(string file, JsonElement row, string what) =>
        new($"Row \"{row.GetProperty("name").GetString()}\" of {file} is {what}, which the catalogue has no rule for. " +
            "Fix: decide about the row here: the test that runs it, or the held rule and why.");
}

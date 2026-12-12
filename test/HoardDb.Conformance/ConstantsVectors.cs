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

using System.Reflection;
using System.Text.Json;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Conformance;

/// <summary>
/// Holds the constants compiled into <see cref="Constants"/> to the shared corpus. The package
/// ships without the vector files, so every number and word of the wire lives in the driver as
/// code; these tests are what fails when the wire changes and the driver has not been updated.
/// </summary>
public sealed class ConstantsTests
{
    // Sorted, so the assertion does not depend on the order the file happens to write its keys in.
    private static readonly string[] RingConstantKeys =
    {
        "aggregate_kinds", "codes", "documents", "format", "key_tags", "license", "limits", "metrics",
        "opcodes", "read_classes", "source", "trailer", "type_words", "update_operators", "value_rules",
        "verbs", "words", "write_classes",
    };

    // The file names each word family in snake case; the driver names each one as a nested class.
    private static readonly (string Family, Type Words)[] WordFamilies =
    {
        ("admin_command", typeof(Constants.Word.AdminCommand)),
        ("batch_outcome", typeof(Constants.Word.BatchOutcome)),
        ("credential_algo", typeof(Constants.Word.CredentialAlgorithm)),
        ("durability", typeof(Constants.Word.Durability)),
        ("error_write_outcome", typeof(Constants.Word.ErrorWriteOutcome)),
        ("not_applied_reason", typeof(Constants.Word.NotAppliedReason)),
        ("password_key", typeof(Constants.Word.PasswordKey)),
        ("seed_state", typeof(Constants.Word.SeedState)),
        ("serving", typeof(Constants.Word.Serving)),
        ("storage", typeof(Constants.Word.Storage)),
        ("write_outcome", typeof(Constants.Word.WriteOutcome)),
    };

    [Fact]
    public void ConstantsMatchRingConstants()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/ring-constants.json");
        JsonElement root = file.RootElement;

        Assert.Equal(
            RingConstantKeys,
            root.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(Constants.Format, root.GetProperty("format").GetString());
        Assert.Equal(Constants.License, root.GetProperty("license").GetString());
        Assert.Equal(Constants.Source, root.GetProperty("source").GetString());

        AssertIntFamily(typeof(Constants.Opcode), root.GetProperty("opcodes"), "opcodes");
        AssertIntFamily(typeof(Constants.WriteClass), root.GetProperty("write_classes"), "write_classes");
        AssertIntFamily(typeof(Constants.ReadClass), root.GetProperty("read_classes"), "read_classes");
        AssertIntFamily(typeof(Constants.Verb), root.GetProperty("verbs"), "verbs");
        AssertIntFamily(typeof(Constants.UpdateOperator), root.GetProperty("update_operators"), "update_operators");
        AssertIntFamily(typeof(Constants.KeyTag), root.GetProperty("key_tags"), "key_tags");
        AssertIntFamily(typeof(Constants.AggregateKind), root.GetProperty("aggregate_kinds"), "aggregate_kinds");
        AssertIntFamily(typeof(Constants.Metric), root.GetProperty("metrics"), "metrics");
        AssertIntFamily(typeof(Constants.Limit), root.GetProperty("limits"), "limits");

        JsonElement trailer = root.GetProperty("trailer");
        Assert.Equal(Constants.Trailer.GuardBit, trailer.GetProperty("guard_bit").GetInt32());
        Assert.Equal(Constants.Trailer.ReturnMask, trailer.GetProperty("return_mask").GetInt32());
        Assert.Equal(Constants.Trailer.ReturnShift, trailer.GetProperty("return_shift").GetInt32());
        AssertIntFamily(typeof(Constants.Trailer.ReturnMode), trailer.GetProperty("return_modes"), "trailer.return_modes");
        Assert.Equal(
            new[] { "guard_bit", "return_mask", "return_modes", "return_shift" },
            trailer.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        JsonElement words = root.GetProperty("words");
        Assert.Equal(
            WordFamilies.Select(family => family.Family).OrderBy(name => name, StringComparer.Ordinal),
            words.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        foreach ((string family, Type wordClass) in WordFamilies)
        {
            AssertTextFamily(wordClass, words.GetProperty(family), $"words.{family}");
        }

        AssertTypeWords(root.GetProperty("type_words"));
        AssertValueRules(root.GetProperty("value_rules"));
        AssertCodes(root.GetProperty("codes"));
        AssertDocuments(root.GetProperty("documents"));
    }

    [Fact]
    public void ServerLimitsMatchServerLimitsFile()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/server-limits.json");
        JsonElement root = file.RootElement;

        Assert.Equal(Constants.ServerLimits.Format, root.GetProperty("format").GetString());
        Assert.Equal(Constants.ServerLimits.License, root.GetProperty("license").GetString());

        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["argon2_hash_len"] = Constants.ServerLimits.Argon2HashLen,
            ["max_argon2_iterations"] = Constants.ServerLimits.MaxArgon2Iterations,
            ["max_argon2_memory_kib"] = Constants.ServerLimits.MaxArgon2MemoryKiB,
            ["max_argon2_threads"] = Constants.ServerLimits.MaxArgon2Threads,
            ["max_many_elements"] = Constants.ServerLimits.MaxManyElements,
            ["max_salt_len"] = Constants.ServerLimits.MaxSaltLen,
            ["max_user_grants"] = Constants.ServerLimits.MaxUserGrants,
            ["max_user_result_bytes"] = Constants.ServerLimits.MaxUserResultBytes,
            ["max_users"] = Constants.ServerLimits.MaxUsers,
            ["min_argon2_iterations"] = Constants.ServerLimits.MinArgon2Iterations,
            ["min_argon2_memory_kib"] = Constants.ServerLimits.MinArgon2MemoryKiB,
            ["min_argon2_threads"] = Constants.ServerLimits.MinArgon2Threads,
            ["min_salt_len"] = Constants.ServerLimits.MinSaltLen,
        };

        Assert.Equal(expected, NumberRows(root, "server-limits.json"));
    }

    [Fact]
    public void ConsumeConstantsMatchConsumeConstantsFile()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/consume-constants.json");
        JsonElement root = file.RootElement;

        Assert.Equal(Constants.ConsumeLimits.Format, root.GetProperty("format").GetString());
        Assert.Equal(Constants.ConsumeLimits.License, root.GetProperty("license").GetString());

        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["claim_max"] = Constants.ConsumeLimits.ClaimMax,
            ["consume_backoff_ceiling_ms"] = Constants.ConsumeLimits.BackoffCeilingMs,
            ["consume_backoff_floor_ms"] = Constants.ConsumeLimits.BackoffFloorMs,
            ["consume_margin_min_ms"] = Constants.ConsumeLimits.MarginMinMs,
            ["item_ids_max"] = Constants.ConsumeLimits.ItemIdsMax,
            ["lease_ms_default"] = Constants.ConsumeLimits.LeaseMsDefault,
            ["lease_ms_max"] = Constants.ConsumeLimits.LeaseMsMax,
            ["lease_ms_min"] = Constants.ConsumeLimits.LeaseMsMin,
            ["max_deliveries"] = Constants.ConsumeLimits.MaxDeliveries,
        };

        Assert.Equal(expected, NumberRows(root, "consume-constants.json", "consume_backoff", "consume_margin_fraction"));
        Assert.Equal(Constants.ConsumeLimits.Backoff, root.GetProperty("consume_backoff").GetString());
        Assert.Equal(Constants.ConsumeLimits.MarginFraction, root.GetProperty("consume_margin_fraction").GetDouble());
    }

    private static void AssertIntFamily(Type family, JsonElement rows, string path)
    {
        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (FieldInfo field in family.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral)
            {
                Assert.Equal(typeof(int), field.FieldType);
                actual.Add(field.Name, (int)field.GetRawConstantValue()!);
            }
        }

        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonElement row in rows.EnumerateArray())
        {
            expected.Add(
                row.GetProperty("name").GetString() ?? throw new InvalidOperationException($"{path} has a row with no name."),
                row.GetProperty("value").GetInt32());
        }

        Assert.Equal(expected, actual);
    }

    private static void AssertTextFamily(Type family, JsonElement rows, string path)
    {
        var actual = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (FieldInfo field in family.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral)
            {
                Assert.Equal(typeof(string), field.FieldType);
                actual.Add(field.Name, (string)field.GetRawConstantValue()!);
            }
        }

        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement row in rows.EnumerateArray())
        {
            expected.Add(
                row.GetProperty("name").GetString() ?? throw new InvalidOperationException($"{path} has a row with no name."),
                row.GetProperty("value").GetString() ?? throw new InvalidOperationException($"{path} has a row with no value."));
        }

        Assert.Equal(expected, actual);
    }

    private static void AssertTypeWords(JsonElement typeWords)
    {
        Assert.Equal(
            new[] { "scalar", "store", "synonyms" },
            typeWords.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(
            Constants.ScalarTypeWords,
            typeWords.GetProperty("scalar").EnumerateArray().Select(word => word.GetString()!));
        Assert.Equal(
            Constants.StoreTypeWords,
            typeWords.GetProperty("store").EnumerateArray().Select(word => word.GetString()!));

        var synonyms = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty synonym in typeWords.GetProperty("synonyms").EnumerateObject())
        {
            synonyms.Add(synonym.Name, synonym.Value.GetString()!);
        }

        var actual = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> synonym in Constants.TypeWordSynonyms)
        {
            actual.Add(synonym.Key, synonym.Value);
        }

        Assert.Equal(synonyms, actual);
    }

    private static void AssertValueRules(JsonElement rules)
    {
        Assert.Equal(
            new[] { "bucket_id", "field_name_max_bytes", "port_max", "port_min", "slot_max", "slot_min", "witness_only_on_join" },
            rules.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(Constants.ValueRules.SlotMin, rules.GetProperty("slot_min").GetInt32());
        Assert.Equal(Constants.ValueRules.SlotMax, rules.GetProperty("slot_max").GetInt32());
        Assert.Equal(Constants.ValueRules.PortMin, rules.GetProperty("port_min").GetInt32());
        Assert.Equal(Constants.ValueRules.PortMax, rules.GetProperty("port_max").GetInt32());
        Assert.Equal(Constants.ValueRules.BucketId, rules.GetProperty("bucket_id").GetString());
        Assert.Equal(Constants.ValueRules.FieldNameMaxBytes, rules.GetProperty("field_name_max_bytes").GetInt32());
        Assert.Equal(Constants.ValueRules.WitnessOnlyOnJoin, rules.GetProperty("witness_only_on_join").GetBoolean());
    }

    private static void AssertCodes(JsonElement codes)
    {
        Assert.Equal(codes.GetArrayLength(), Constants.Codes.Count);
        int index = 0;
        foreach (JsonElement row in codes.EnumerateArray())
        {
            CodeSpec code = Constants.Codes[index];
            string name = row.GetProperty("name").GetString()!;
            Assert.Equal(name, code.Name);
            Assert.Equal(row.GetProperty("value").GetInt32(), code.Value);
            Assert.Equal(row.GetProperty("exit").GetInt32(), code.Exit);
            Assert.Equal(row.GetProperty("ring").GetBoolean(), code.Ring);
            Assert.Equal(
                new[] { "exit", "name", "ring", "value" },
                row.EnumerateObject().Select(property => property.Name).OrderBy(property => property, StringComparer.Ordinal));
            index++;
        }
    }

    private static void AssertDocuments(JsonElement documents)
    {
        Assert.Equal(documents.GetArrayLength(), Constants.Documents.Count);
        int index = 0;
        foreach (JsonElement row in documents.EnumerateArray())
        {
            DocumentSpec document = Constants.Documents[index];
            string name = row.GetProperty("name").GetString()!;
            Assert.Equal(name, document.Name);
            Assert.Equal(
                new[] { "members", "name" },
                row.EnumerateObject().Select(property => property.Name).OrderBy(property => property, StringComparer.Ordinal));

            JsonElement members = row.GetProperty("members");
            Assert.Equal(members.GetArrayLength(), document.Members.Count);
            int memberIndex = 0;
            foreach (JsonElement member in members.EnumerateArray())
            {
                AssertMember(member, document.Members[memberIndex], $"{name}.{member.GetProperty("name").GetString()}");
                memberIndex++;
            }

            index++;
        }
    }

    private static void AssertMember(JsonElement row, MemberSpec member, string path)
    {
        Assert.Equal(row.GetProperty("name").GetString(), member.Name);
        Assert.Equal(row.GetProperty("type").GetString(), member.Type);

        var keys = new List<string> { "name", "type" };
        foreach ((string key, bool carried) in new[]
        {
            ("optional", member.Optional),
            ("present_zero_written", member.PresentZeroWritten),
            ("written_when_empty", member.WrittenWhenEmpty),
        })
        {
            if (!row.TryGetProperty(key, out JsonElement flag))
            {
                Assert.False(carried, $"{path}: the file does not mark {key}, but the driver does.");
                continue;
            }

            Assert.True(carried, $"{path}: the file marks {key}, but the driver does not.");
            Assert.True(flag.GetBoolean(), $"{path}: the file writes {key} as false, which no member does.");
            keys.Add(key);
        }

        AssertOptionalText(row, "element", member.Element, path, keys);
        AssertOptionalText(row, "element_document", member.ElementDocument, path, keys);

        Assert.Equal(
            keys.OrderBy(key => key, StringComparer.Ordinal),
            row.EnumerateObject().Select(property => property.Name).OrderBy(key => key, StringComparer.Ordinal));
    }

    private static void AssertOptionalText(JsonElement row, string key, string? actual, string path, List<string> keys)
    {
        if (!row.TryGetProperty(key, out JsonElement text))
        {
            Assert.Null(actual);
            return;
        }

        Assert.Equal(text.GetString(), actual);
        keys.Add(key);
    }

    // Every key of the file except format, license and the ones the caller reads as text or a
    // fraction is a number; anything else is a new constant this test has not learned about.
    private static SortedDictionary<string, int> NumberRows(JsonElement root, string path, params string[] notNumbers)
    {
        var rows = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (property.Name is "format" or "license" || notNumbers.Contains(property.Name))
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Number)
            {
                throw new InvalidOperationException($"{path}: \"{property.Name}\" is not a number, so it is not a limit. Fix: read it in its own test.");
            }

            rows.Add(property.Name, property.Value.GetInt32());
        }

        return rows;
    }
}

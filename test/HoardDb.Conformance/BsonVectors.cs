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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HoardDb.Bson;
using Xunit;

namespace HoardDb.Conformance;

/// <summary>
/// The <c>encode</c> and <c>size</c> rows of <c>bson-vectors/v1.json</c>: a typed document in, the
/// exact bytes the server writes out.
/// </summary>
/// <remarks>
/// The corpus writes a typed value as JSON with a <c>$</c> tag per BSON type (§<c>value_forms</c> of the
/// file), so <see cref="TypedJson"/> turns a row into the <see cref="BsonDocument"/> a caller would
/// build. Nothing here decodes: the <c>decode</c>, <c>reject</c>, <c>encode_refuse</c> and
/// <c>datetime_floor</c> rows belong to the reader's step.
/// </remarks>
public sealed class BsonEncodeTests
{
    [Fact]
    public void TheCorpusIsTheOneThisTestWasWrittenFor()
    {
        Assert.Equal("hoarddb-bson-vectors/1", BsonCorpus.Data.Format);
        Assert.Equal(112, BsonCorpus.Data.EncodeRows.Count);
        Assert.Equal(6, BsonCorpus.Data.SizeRows.Count);
        Assert.Equal(25165824, BsonCorpus.Data.DefaultDocumentLimitBytes);
    }

    /// <summary>The <c>encode</c> row names, one theory case each.</summary>
    public static TheoryData<string> EncodeRows() => new(BsonCorpus.Data.EncodeRows.Keys);

    /// <summary>The <c>size</c> row names, one theory case each.</summary>
    public static TheoryData<string> SizeRows() => new(BsonCorpus.Data.SizeRows.Keys);

    [Theory]
    [MemberData(nameof(EncodeRows))]
    public void EveryEncodeRowWritesExactlyItsBytes(string name)
    {
        BsonCorpus.EncodeRow row = BsonCorpus.Data.EncodeRows[name];

        string written = Hex.FromBytes(BsonWriter.Write(row.Document));

        Assert.Equal(row.Hex, written);
    }

    // A C# caller writes decimal128 by handing over a decimal, not a string; that conversion is not a
    // corpus row of its own, so the rows whose digits a decimal holds exactly are checked again here.
    [Fact]
    public void ADecimalWritesTheRowWithTheSameDigits()
    {
        var rows = new (string Name, decimal Number)[]
        {
            ("decimal128/zero", 0m),
            ("decimal128/one", 1m),
            ("decimal128/minus-one", -1m),
            ("decimal128/one-point-five", 1.5m),
            ("decimal128/one-point-five-zero", 1.50m),
            ("decimal128/point-one", 0.1m),
        };

        foreach ((string name, decimal number) in rows)
        {
            var document = new BsonDocument { ["a"] = number };

            Assert.Equal(BsonCorpus.Data.EncodeRows[name].Hex, Hex.FromBytes(BsonWriter.Write(document)));
        }
    }

    [Theory]
    [MemberData(nameof(SizeRows))]
    public void EverySizeRowWritesADocumentOfItsLength(string name)
    {
        BsonCorpus.SizeRow row = BsonCorpus.Data.SizeRows[name];
        var document = new BsonDocument { [row.Key] = Repeat(row.Fill, row.FillBytes) };

        byte[] written = BsonWriter.Write(document);

        Assert.Equal(row.DocumentBytes, written.Length);
        Assert.Equal(row.Sha256, Convert.ToHexStringLower(SHA256.HashData(written)));
        Assert.Equal(row.WithinDefaultDocumentLimit, written.Length <= BsonCorpus.Data.DefaultDocumentLimitBytes);
    }

    private static string Repeat(string fill, int times)
    {
        if (fill.Length == 1)
        {
            return new string(fill[0], times);
        }

        var builder = new StringBuilder(fill.Length * times);
        for (int index = 0; index < times; index++)
        {
            builder.Append(fill);
        }

        return builder.ToString();
    }
}

/// <summary>The rows of <c>bson-vectors/v1.json</c> this step reads, parsed once for the whole run.</summary>
internal static class BsonCorpus
{
    private static readonly Lazy<Corpus> Parsed = new(Load);

    /// <summary>Every parsed row, loaded on first use.</summary>
    internal static Corpus Data => Parsed.Value;

    /// <summary>One <c>encode</c> row: the document and the hex text of the bytes it must become.</summary>
    internal sealed record EncodeRow(BsonDocument Document, string Hex);

    /// <summary>One <c>size</c> row: a recipe for a document too large to list as hex, and its checks.</summary>
    internal sealed record SizeRow(
        string Key,
        string Fill,
        int FillBytes,
        int DocumentBytes,
        string Sha256,
        bool WithinDefaultDocumentLimit);

    /// <summary>One <c>decode</c> row: bytes the server accepts, and the document they read as.</summary>
    /// <param name="Document">The document a mapping decoder must return, which is the row's
    /// <c>last_wins_document</c> when it has one.</param>
    /// <param name="ReencodesIdentically">The corpus's claim that writing the decoded values gives
    /// the row's bytes back.</param>
    /// <param name="RepeatsAKey">The row's own document repeats a key, so only a decoder that keeps
    /// both can reproduce its bytes; a mapping keeps the last and drops the rest.</param>
    internal sealed record DecodeRow(string Hex, BsonDocument Document, bool ReencodesIdentically, bool RepeatsAKey);

    /// <summary>One <c>reject</c> row: bytes a decoder must refuse, with the refusal class named.</summary>
    internal sealed record RejectRow(string Hex, string Refusal);

    /// <summary>One <c>encode_refuse</c> row: a document a writer must refuse before writing a byte.</summary>
    internal sealed record EncodeRefuseRow(BsonDocument Document, string Refusal);

    /// <summary>One <c>datetime_floor</c> row: an instant, the milliseconds it floors to, and the bytes.</summary>
    internal sealed record DatetimeFloorRow(string Instant, string ExpectedMillis, string Hex);

    /// <summary>The parsed rows and the limits they are judged against.</summary>
    internal sealed record Corpus(
        string Format,
        IReadOnlyDictionary<string, EncodeRow> EncodeRows,
        IReadOnlyDictionary<string, SizeRow> SizeRows,
        IReadOnlyDictionary<string, DecodeRow> DecodeRows,
        IReadOnlyDictionary<string, RejectRow> RejectRows,
        IReadOnlyDictionary<string, EncodeRefuseRow> EncodeRefuseRows,
        IReadOnlyDictionary<string, DatetimeFloorRow> DatetimeFloorRows,
        int DefaultDocumentLimitBytes,
        int MaxDepth);

    private static Corpus Load()
    {
        using JsonDocument file = Testdata.Load("bson-vectors/v1.json");
        JsonElement root = file.RootElement;

        string format = root.GetProperty("format").GetString()
            ?? throw new InvalidOperationException("The corpus has no \"format\" string. Fix: use a bson-vectors file as the exporter writes it.");

        var encodeRows = new Dictionary<string, EncodeRow>(StringComparer.Ordinal);
        var sizeRows = new Dictionary<string, SizeRow>(StringComparer.Ordinal);
        var decodeRows = new Dictionary<string, DecodeRow>(StringComparer.Ordinal);
        var rejectRows = new Dictionary<string, RejectRow>(StringComparer.Ordinal);
        var encodeRefuseRows = new Dictionary<string, EncodeRefuseRow>(StringComparer.Ordinal);
        var datetimeFloorRows = new Dictionary<string, DatetimeFloorRow>(StringComparer.Ordinal);
        foreach (JsonElement row in root.GetProperty("vectors").EnumerateArray())
        {
            string name = row.GetProperty("name").GetString()
                ?? throw new InvalidOperationException("A corpus row has no \"name\" string. Fix: use a bson-vectors file as the exporter writes it.");
            switch (row.GetProperty("kind").GetString())
            {
                case "encode":
                    encodeRows.Add(name, new EncodeRow(
                        TypedJson.Document(row.GetProperty("document")),
                        row.GetProperty("hex").GetString()
                            ?? throw new InvalidOperationException($"Encode row \"{name}\" has no \"hex\" string. Fix: use a bson-vectors file as the exporter writes it.")));
                    break;

                case "size":
                    JsonElement recipe = row.GetProperty("recipe");
                    sizeRows.Add(name, new SizeRow(
                        recipe.GetProperty("key").GetString()
                            ?? throw new InvalidOperationException($"Size row \"{name}\" has no \"key\" string. Fix: use a bson-vectors file as the exporter writes it."),
                        recipe.GetProperty("fill").GetString()
                            ?? throw new InvalidOperationException($"Size row \"{name}\" has no \"fill\" string. Fix: use a bson-vectors file as the exporter writes it."),
                        (int)Testdata.Long(recipe.GetProperty("fill_bytes")),
                        (int)Testdata.Long(row.GetProperty("document_bytes")),
                        row.GetProperty("sha256").GetString()
                            ?? throw new InvalidOperationException($"Size row \"{name}\" has no \"sha256\" string. Fix: use a bson-vectors file as the exporter writes it."),
                        row.GetProperty("within_default_document_limit").GetBoolean()));
                    break;

                case "decode":
                {
                    // A repeated key makes the row carry the mapping form it must read as; without a
                    // repeated key the document is the same either way.
                    bool repeatsAKey = row.TryGetProperty("last_wins_document", out JsonElement lastWins);
                    decodeRows.Add(name, new DecodeRow(
                        Required(row, "hex"),
                        TypedJson.Document(repeatsAKey ? lastWins : row.GetProperty("document")),
                        row.GetProperty("reencodes_identically").GetBoolean(),
                        repeatsAKey));
                    break;
                }

                case "reject":
                    rejectRows.Add(name, new RejectRow(Required(row, "hex"), Required(row, "refusal")));
                    break;

                case "encode_refuse":
                    encodeRefuseRows.Add(name, new EncodeRefuseRow(
                        TypedJson.Document(row.GetProperty("document")),
                        Required(row, "refusal")));
                    break;

                case "datetime_floor":
                    datetimeFloorRows.Add(name, new DatetimeFloorRow(
                        Required(row, "instant"),
                        Required(row, "expected_millis"),
                        Required(row, "hex")));
                    break;
            }
        }

        return new Corpus(
            format,
            encodeRows,
            sizeRows,
            decodeRows,
            rejectRows,
            encodeRefuseRows,
            datetimeFloorRows,
            (int)Testdata.Long(root.GetProperty("limits").GetProperty("default_document_limit_bytes")),
            (int)Testdata.Long(root.GetProperty("limits").GetProperty("max_depth")));
    }

    private static string Required(JsonElement row, string property) =>
        row.GetProperty(property).GetString()
            ?? throw new InvalidOperationException($"A corpus row has no \"{property}\" string. Fix: use a bson-vectors file as the exporter writes it.");
}

/// <summary>
/// The corpus's typed JSON to the values a caller would build: <c>{"$doc": [[key, value], ...]}</c> is a
/// document in wire order, and a <c>$</c>-tagged object is one BSON value of the type the tag names.
/// </summary>
internal static class TypedJson
{
    /// <summary>The document the typed JSON <paramref name="element"/> describes.</summary>
    /// <exception cref="InvalidOperationException">The element is not a <c>{"$doc": ...}</c> document.</exception>
    internal static BsonDocument Document(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("$doc", out JsonElement pairs))
        {
            throw new InvalidOperationException(
                $"Expected a document written as {{\"$doc\": [[key, value], ...]}}, found {element.ValueKind}. " +
                "Fix: a corpus document is always the $doc form; a plain JSON object is a value, not a document.");
        }

        var document = new BsonDocument();
        foreach (JsonElement pair in pairs.EnumerateArray())
        {
            string key = pair[0].GetString()
                ?? throw new InvalidOperationException("A document pair has no string key. Fix: write each pair as [key, value] with a string key.");
            document[key] = Value(pair[1]);
        }

        return document;
    }

    private static BsonValue Value(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => BsonValue.Null,
        JsonValueKind.True => BsonValue.FromBoolean(true),
        JsonValueKind.False => BsonValue.FromBoolean(false),
        JsonValueKind.String => BsonValue.FromString(element.GetString()!),
        JsonValueKind.Array => BsonValue.FromArray([.. element.EnumerateArray().Select(Value)]),
        JsonValueKind.Object => Tagged(element),
        _ => throw new InvalidOperationException(
            $"The typed JSON value \"{element.GetRawText()}\" has no BSON form. Fix: use null, true, false, a string, an array, or an object with a $ tag."),
    };

    private static BsonValue Tagged(JsonElement element)
    {
        JsonProperty tag = element.EnumerateObject().Single();
        JsonElement body = tag.Value;
        switch (tag.Name)
        {
            case "$numberInt":
                return BsonValue.FromInt32(int.Parse(Text(body, tag.Name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
            case "$numberLong":
                return BsonValue.FromInt64(long.Parse(Text(body, tag.Name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
            case "$numberDouble":
                return BsonValue.FromDouble(ParseDouble(Text(body, tag.Name)));
            case "$numberDecimal":
                return BsonValue.FromDecimal128(Text(body, tag.Name));
            case "$date":
                return BsonValue.FromDateTime(long.Parse(
                    Text(body.GetProperty("$numberLong"), "$date/$numberLong"),
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture));
            case "$binary":
                return BsonValue.FromBinary(
                    byte.Parse(Text(body.GetProperty("subType"), "$binary/subType"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    Hex.ToBytes(Text(body.GetProperty("hex"), "$binary/hex")));
            case "$oid":
                return BsonValue.FromObjectId(Hex.ToBytes(Text(body, "$oid")));
            case "$timestamp":
                return BsonValue.FromTimestamp(
                    (uint)Testdata.Ulong(body.GetProperty("t")),
                    (uint)Testdata.Ulong(body.GetProperty("i")));
            case "$regularExpression":
                return BsonValue.FromRegularExpression(
                    Text(body.GetProperty("pattern"), "$regularExpression/pattern"),
                    Text(body.GetProperty("options"), "$regularExpression/options"));
            case "$code":
                return BsonValue.FromJavaScript(Text(body, "$code"));
            case "$codeWithScope":
                return BsonValue.FromJavaScriptWithScope(
                    Text(body.GetProperty("code"), "$codeWithScope/code"),
                    Document(body.GetProperty("scope")));
            case "$symbol":
                return BsonValue.FromSymbol(Text(body, "$symbol"));
            case "$undefined":
                return BsonValue.Undefined;
            case "$minKey":
                return BsonValue.MinKey;
            case "$maxKey":
                return BsonValue.MaxKey;
            case "$dbPointer":
                return BsonValue.FromDbPointer(
                    Text(body.GetProperty("namespace"), "$dbPointer/namespace"),
                    Hex.ToBytes(Text(body.GetProperty("oid"), "$dbPointer/oid")));
            case "$doc":
                return BsonValue.FromDocument(Document(element));
            default:
                throw new InvalidOperationException(
                    $"\"{tag.Name}\" is not a typed value this corpus knows. Fix: use one of the $ tags listed under value_forms in bson-vectors/v1.json.");
        }
    }

    private static string Text(JsonElement element, string what)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"\"{what}\" holds {element.ValueKind}, not a string. Fix: write this field as a JSON string.");
        }

        return element.GetString()!;
    }

    // The corpus spells out the three values a parser must not guess, and "-0" is one of them: IEEE
    // negative zero is a different BSON value from zero, so it is built from the bit pattern. Its "NaN"
    // is the quiet NaN 0x7ff8000000000000, which is not what double.NaN happens to be on this runtime
    // (0xfff8000000000000), so that one is built from its bits too.
    private static double ParseDouble(string text) => text switch
    {
        "NaN" => BitConverter.Int64BitsToDouble(0x7FF8000000000000),
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        "-0" => -0.0,
        _ => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// The <c>decode</c>, <c>reject</c>, <c>encode_refuse</c> and <c>datetime_floor</c> rows of
/// <c>bson-vectors/v1.json</c>, and the depth limit the reader holds.
/// </summary>
/// <remarks>
/// A decoded document is compared field by field, not byte for byte, because a <see cref="BsonDocument"/>
/// is a map: a repeated key keeps its last value in the position of the first, which is the row's
/// <c>last_wins_document</c>. The bytes are compared only where the corpus says they come back
/// unchanged and the row has no repeated key to lose.
/// </remarks>
public sealed class BsonDecodeTests
{
    [Fact]
    public void TheReaderRowsAreTheOnesThisTestWasWrittenFor()
    {
        Assert.Equal(13, BsonCorpus.Data.DecodeRows.Count);
        Assert.Equal(53, BsonCorpus.Data.RejectRows.Count);
        Assert.Single(BsonCorpus.Data.EncodeRefuseRows);
        Assert.Equal(11, BsonCorpus.Data.DatetimeFloorRows.Count);
        Assert.Equal(BsonReader.MaxDepth, BsonCorpus.Data.MaxDepth);
        Assert.Equal(BsonWriter.MaxDepth, BsonCorpus.Data.MaxDepth);
    }

    /// <summary>The <c>decode</c> row names, one theory case each.</summary>
    public static TheoryData<string> DecodeRows() => new(BsonCorpus.Data.DecodeRows.Keys);

    /// <summary>The <c>reject</c> row names, one theory case each.</summary>
    public static TheoryData<string> RejectRows() => new(BsonCorpus.Data.RejectRows.Keys);

    /// <summary>The <c>encode_refuse</c> row names, one theory case each.</summary>
    public static TheoryData<string> EncodeRefuseRows() => new(BsonCorpus.Data.EncodeRefuseRows.Keys);

    /// <summary>The <c>datetime_floor</c> row names, one theory case each.</summary>
    public static TheoryData<string> DatetimeFloorRows() => new(BsonCorpus.Data.DatetimeFloorRows.Keys);

    [Theory]
    [MemberData(nameof(DecodeRows))]
    public void EveryDecodeRowReadsItsDocument(string name)
    {
        BsonCorpus.DecodeRow row = BsonCorpus.Data.DecodeRows[name];

        BsonDocument read = BsonReader.Read(Hex.ToBytes(row.Hex));

        AssertSame(row.Document, read, name);

        if (row.ReencodesIdentically && !row.RepeatsAKey)
        {
            Assert.Equal(row.Hex, Hex.FromBytes(BsonWriter.Write(read)));
        }
    }

    [Theory]
    [MemberData(nameof(RejectRows))]
    public void EveryRejectRowIsRefusedAsAProtocolError(string name)
    {
        BsonCorpus.RejectRow row = BsonCorpus.Data.RejectRows[name];

        Assert.Equal("ProtocolError", row.Refusal);
        BsonProtocolException refusal = Assert.Throws<BsonProtocolException>(() => BsonReader.Read(Hex.ToBytes(row.Hex)));

        Assert.False(string.IsNullOrWhiteSpace(refusal.Message), $"{name}: the refusal names nothing a caller can act on");
    }

    [Theory]
    [MemberData(nameof(EncodeRefuseRows))]
    public void TheEncoderRefusesTheDocumentBeforeItWritesAByte(string name)
    {
        BsonCorpus.EncodeRefuseRow row = BsonCorpus.Data.EncodeRefuseRows[name];

        Assert.Equal("InvalidArgumentError", row.Refusal);
        Assert.Throws<ArgumentException>(() => BsonWriter.Write(row.Document));
    }

    [Theory]
    [MemberData(nameof(DatetimeFloorRows))]
    public void EveryDatetimeFloorRowFloorsToItsMillisAndWritesItsBytes(string name)
    {
        BsonCorpus.DatetimeFloorRow row = BsonCorpus.Data.DatetimeFloorRows[name];
        DateTimeOffset instant = DateTimeOffset.Parse(row.Instant, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

        // Two documents that must be the same one: the instant floored by the driver, and the
        // milliseconds the corpus expects. Both are written, so a floor toward zero instead of
        // toward negative infinity shows up as different bytes.
        var fromInstant = new BsonDocument { ["t"] = BsonValue.FromDateTimeOffset(instant) };
        var fromMillis = new BsonDocument
        {
            ["t"] = BsonValue.FromDateTime(long.Parse(row.ExpectedMillis, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)),
        };

        Assert.Equal(row.Hex, Hex.FromBytes(BsonWriter.Write(fromInstant)));
        Assert.Equal(row.Hex, Hex.FromBytes(BsonWriter.Write(fromMillis)));
        AssertSame(fromMillis, BsonReader.Read(Hex.ToBytes(row.Hex)), name);
    }

    // The limit is a boundary, so it is walked from both sides: depth 100 and 101 as documents and
    // as arrays. The corpus carries the 101 rows (reject/depth-101-*).
    [Fact]
    public void ADocumentAtTheDepthLimitReadsBack()
    {
        BsonDocument documents = NestedDocuments(BsonReader.MaxDepth);
        byte[] documentBytes = BsonWriter.Write(documents);
        AssertSame(documents, BsonReader.Read(documentBytes), "documents");

        BsonDocument arrays = NestedArrays(BsonReader.MaxDepth);
        byte[] arrayBytes = BsonWriter.Write(arrays);
        AssertSame(arrays, BsonReader.Read(arrayBytes), "arrays");
    }

    private static BsonDocument NestedDocuments(int depth)
    {
        var document = new BsonDocument { ["leaf"] = BsonValue.FromInt32(1) };
        for (int level = 2; level <= depth; level++)
        {
            document = new BsonDocument { ["document"] = document };
        }

        return document;
    }

    // The root document is depth 1, its one field is an array at depth 2, and every array inside
    // that one adds a level.
    private static BsonDocument NestedArrays(int depth)
    {
        BsonValue items = BsonValue.FromInt32(1);
        for (int level = 2; level < depth; level++)
        {
            items = BsonValue.FromArray([items]);
        }

        return new BsonDocument { ["array"] = BsonValue.FromArray([items]) };
    }

    private static void AssertSame(BsonDocument expected, BsonDocument actual, string path)
    {
        using IEnumerator<KeyValuePair<string, BsonValue>> wanted = expected.GetEnumerator();
        using IEnumerator<KeyValuePair<string, BsonValue>> found = actual.GetEnumerator();
        while (true)
        {
            bool wantedMore = wanted.MoveNext();
            bool foundMore = found.MoveNext();
            Assert.True(
                wantedMore == foundMore,
                $"{path}: the row holds {expected.Count} fields and the document read here {actual.Count}");
            if (!wantedMore)
            {
                return;
            }

            Assert.Equal(wanted.Current.Key, found.Current.Key);
            AssertSameValue(wanted.Current.Value, found.Current.Value, $"{path}.{wanted.Current.Key}");
        }
    }

    private static void AssertSameValue(BsonValue expected, BsonValue actual, string path)
    {
        Assert.True(
            expected.Type == actual.Type,
            $"{path}: the row holds a {expected.Type} and the document read here a {actual.Type}");

        switch (expected.Type)
        {
            case BsonType.Double:
            {
                // Every NaN payload reads as NaN, so NaN is compared as NaN and every other double
                // by its bits, which keeps -0 apart from 0.
                double wanted = expected.AsDouble();
                double found = actual.AsDouble();
                bool same = double.IsNaN(wanted)
                    ? double.IsNaN(found)
                    : BitConverter.DoubleToInt64Bits(wanted) == BitConverter.DoubleToInt64Bits(found);
                Assert.True(same, $"{path}: the row holds {wanted:R} and the document read here {found:R}");
                return;
            }

            case BsonType.Document:
                AssertSame(expected.AsDocument(), actual.AsDocument(), path);
                return;

            case BsonType.Array:
            {
                IReadOnlyList<BsonValue> wanted = expected.AsArray();
                IReadOnlyList<BsonValue> found = actual.AsArray();
                Assert.True(
                    wanted.Count == found.Count,
                    $"{path}: the row holds {wanted.Count} items and the document read here {found.Count}");
                for (int index = 0; index < wanted.Count; index++)
                {
                    AssertSameValue(wanted[index], found[index], $"{path}[{index}]");
                }

                return;
            }

            default:
                // Every other payload has no accessor a test could compare, so it is compared through
                // the bytes the writer gives it: one field is enough to carry it.
                Assert.Equal(WrappedByteText(expected), WrappedByteText(actual));
                return;
        }
    }

    private static string WrappedByteText(BsonValue value) =>
        Hex.FromBytes(BsonWriter.Write(new BsonDocument { ["value"] = value }));
}

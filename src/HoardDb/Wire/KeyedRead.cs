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

using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace HoardDb.Wire;

/// <summary>The query of a nearest read: the metric, how many elements, and the vector to compare.</summary>
public sealed class RingNearest
{
    /// <summary>The distance metric, one of <see cref="Constants.Metric"/>.</summary>
    public int Metric { get; set; }

    /// <summary>How many elements to return, 1 to <see cref="Constants.Limit.MaxPeek"/>.</summary>
    public int K { get; set; }

    /// <summary>The element field the vector lives in, 1 to <see cref="Constants.Limit.MaxNearestName"/> bytes.</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>The query vector: little-endian float32 values, 4 to
    /// <see cref="Constants.Limit.MaxNearestVector"/> bytes and a multiple of 4.</summary>
    public byte[] Vector { get; set; } = [];
}

/// <summary>One aggregate read: which maintained aggregate to run, or describe them all.</summary>
public sealed class RingAggregateRead
{
    /// <summary>The kind, one of <see cref="Constants.AggregateKind"/>.</summary>
    public int Kind { get; set; }

    /// <summary>The element path to sum, or null or empty for a kind that takes none.</summary>
    public string? Field { get; set; }

    /// <summary>The element path to group by, or null or empty for a kind that takes none.</summary>
    public string? By { get; set; }
}

/// <summary>What a read carries after its class form: a local answer and the expansions to read.</summary>
public sealed class RingReadOptions
{
    /// <summary>Whether a ready copy on the node may answer instead of the owner.</summary>
    public bool Local { get; set; }

    /// <summary>The expansions, at most <see cref="Constants.Limit.MaxExpandFields"/>, or null for none.</summary>
    public IReadOnlyList<RingExpandSpec>? Expand { get; set; }

    /// <summary>Whether the options name nothing, which is the request with no trailer at all.</summary>
    public bool IsEmpty => !Local && (Expand is null || Expand.Count == 0);
}

/// <summary>
/// One keyed read: the class byte, the 40-byte header and the class's own form. Which members a
/// class uses is the table in the comment on <see cref="KeyedRead"/>; a member a class does not
/// use must be left at its zero, so one read has one encoding.
/// </summary>
public sealed class RingRead
{
    /// <summary>The class byte, one of <see cref="Constants.ReadClass"/>.</summary>
    public int Class { get; set; }

    /// <summary>The bucket id the client resolved the statement against.</summary>
    public ulong BucketID { get; set; }

    /// <summary>The declaration version the client holds; 0 before it has read one.</summary>
    public long DeclVersion { get; set; }

    /// <summary>The schema version the client has seen; 0 before it has seen one.</summary>
    public long SchemaSeen { get; set; }

    /// <summary>The document id's EncodeComponent bytes.</summary>
    public byte[] EncID { get; set; } = [];

    /// <summary>The store field a peek, a store list, a store count, a lease_get, a store_get, a nearest or an aggregate reads.</summary>
    public int FieldID { get; set; }

    /// <summary>The peek count or store list page size; a nearest's k rides in <see cref="Nearest"/>.</summary>
    public int Limit { get; set; }

    /// <summary>The store list or aggregate cursor, exclusive; null or empty starts at the first element.</summary>
    public byte[]? After { get; set; }

    /// <summary>The 16-byte lease id a lease_get names, exactly as a claim's reply returned it.</summary>
    public byte[]? Lease { get; set; }

    /// <summary>The element key (hash, btree) or entry id (heap) a store_get names.</summary>
    public string? Key { get; set; }

    /// <summary>The scalar field names a get_fields returns besides the id, 1 to <see cref="Constants.Limit.MaxFields"/>.</summary>
    public IReadOnlyList<string>? Fields { get; set; }

    /// <summary>The query of a nearest, set exactly on a nearest class.</summary>
    public RingNearest? Nearest { get; set; }

    /// <summary>The aggregate of an aggregate read, set exactly on an aggregate class.</summary>
    public RingAggregateRead? Aggregate { get; set; }

    /// <summary>What a get, a store list and a get_fields carry after their form; empty on every other class.</summary>
    public RingReadOptions Options { get; set; } = new();
}

/// <summary>
/// Writes the RING_KEYED payload of a keyed read: the 20-byte client prologue, the class byte,
/// the 40-byte header and the class's form, every length and number big-endian. The classes are:
///
/// <code>
/// get         0x81  EncID, options
/// peek        0x82  EncID, FieldID, Limit
/// store list  0x83  EncID, FieldID, Limit, After
/// store count 0x84  EncID, FieldID
/// lease_get   0x87  EncID, FieldID, Lease
/// store_get   0x88  EncID, FieldID, Key
/// get_fields  0x89  EncID, Fields, options
/// nearest     0x8A  EncID, FieldID, Nearest
/// aggregate   0x8B  EncID, FieldID, Aggregate, Limit, After
/// </code>
///
/// What the owner would refuse is refused here first, with the fix named, so a malformed read
/// never costs a round trip.
/// </summary>
public static class KeyedRead
{
    // The most elements one store list page returns. ring-constants.json does not publish it (the
    // wire keeps ringMaxPage private), so the driver states it where the limit is enforced.
    private const int MaxStorePage = 1000;

    // The longest field name a get_fields carries, in bytes: the name's length is one byte.
    private const int MaxFieldName = 255;

    // A name or a key on the wire is a byte length and then its bytes, so a string that does not
    // encode as UTF-8 is a request the owner would refuse with a decoding error. Checking it here
    // costs one pass and names the member the caller got wrong.
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The payload of <paramref name="read"/> under <paramref name="prologue"/>.</summary>
    /// <param name="prologue">The client prologue at the head of the payload.</param>
    /// <param name="read">The read to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="prologue"/> or <paramref name="read"/> is null.</exception>
    /// <exception cref="KeyedException">The read sets a member its class does not use, omits one it
    /// needs, or names a limit, cursor, key, lease, vector or aggregate the owner refuses.</exception>
    public static byte[] Encode(RingPrologue prologue, RingRead read)
    {
        ArgumentNullException.ThrowIfNull(prologue);
        ArgumentNullException.ThrowIfNull(read);

        var output = new ArrayBufferWriter<byte>(
            Constants.Limit.RingPrologueLen + Constants.Limit.HeaderLen + read.EncID.Length + 64);
        Keyed.Append(output, prologue.Encode());
        AppendBody(output, read);
        if (output.WrittenCount > Constants.Limit.MaxSubScanBody)
        {
            throw new KeyedException(
                $"The read would be {output.WrittenCount} bytes and a frame carries at most {Constants.Limit.MaxSubScanBody}. " +
                "Fix: ask for fewer field names or expansions.");
        }

        return output.WrittenSpan.ToArray();
    }

    // The body of a read: the class byte, the header, the id and the class form. A get-many frame
    // carries many of these behind one prologue and one count, so the body is written once and
    // reused. Every refusal happens before the first byte is written.
    internal static void AppendBody(ArrayBufferWriter<byte> output, RingRead read)
    {
        ArgumentNullException.ThrowIfNull(read);

        Intents.CheckRead(read);
        CheckClass(read);
        CheckForm(read);
        byte[]? options = OptionsOf(read);

        Keyed.AppendByte(output, (byte)read.Class);
        Keyed.AppendHeader(
            output,
            read.BucketID,
            read.DeclVersion,
            read.SchemaSeen,
            read.EncID,
            $"Read class 0x{read.Class:x2}");

        switch (read.Class)
        {
            case Constants.ReadClass.RingClassGet:
                break;
            case Constants.ReadClass.RingClassPeek:
                AppendFieldAndLimit(output, read);
                break;
            case Constants.ReadClass.RingClassStoreList:
                AppendFieldAndLimit(output, read);
                AppendCursor(output, read.After);
                break;
            case Constants.ReadClass.RingClassStoreCount:
                Keyed.AppendUInt16(output, (ushort)read.FieldID);
                break;
            case Constants.ReadClass.RingClassLeaseGet:
                Keyed.AppendUInt16(output, (ushort)read.FieldID);
                Keyed.Append(output, read.Lease);
                break;
            case Constants.ReadClass.RingClassStoreGet:
                // The key's length counts UTF-8 bytes, which CheckForm has already bounded.
                Keyed.AppendUInt16(output, (ushort)read.FieldID);
                AppendKey(output, read.Key!);
                break;
            case Constants.ReadClass.RingClassGetFields:
                Keyed.AppendByte(output, (byte)read.Fields!.Count);
                foreach (string name in read.Fields)
                {
                    AppendName(output, name);
                }

                break;
            case Constants.ReadClass.RingClassNearest:
                AppendNearest(output, read.FieldID, read.Nearest!);
                break;
            default:
                AppendAggregate(output, read);
                break;
        }

        if (options is not null)
        {
            Keyed.AppendUInt16(output, (ushort)options.Length);
            Keyed.Append(output, options);
        }
    }

    private static void AppendFieldAndLimit(ArrayBufferWriter<byte> output, RingRead read)
    {
        Keyed.AppendUInt16(output, (ushort)read.FieldID);
        Keyed.AppendUInt16(output, (ushort)read.Limit);
    }

    private static void AppendCursor(ArrayBufferWriter<byte> output, byte[]? after)
    {
        Keyed.AppendUInt16(output, (ushort)(after?.Length ?? 0));
        if (after is not null)
        {
            Keyed.Append(output, after);
        }
    }

    // A store_get's key is a 2-byte length and its bytes; a get_fields name is a 1-byte length and
    // its bytes, because a field name is at most 255 bytes.
    private static void AppendKey(ArrayBufferWriter<byte> output, string key)
    {
        byte[] octets = StrictUtf8.GetBytes(key);
        Keyed.AppendUInt16(output, (ushort)octets.Length);
        Keyed.Append(output, octets);
    }

    private static void AppendName(ArrayBufferWriter<byte> output, string name)
    {
        byte[] octets = StrictUtf8.GetBytes(name);
        Keyed.AppendByte(output, (byte)octets.Length);
        Keyed.Append(output, octets);
    }

    // [metric:1][k:1][name len:1][name][vector len:2][vector bytes]; the vector stays little-endian
    // float32 bytes and is never decoded or re-encoded, so the owner compares the caller's numbers.
    private static void AppendNearest(ArrayBufferWriter<byte> output, int fieldID, RingNearest nearest)
    {
        byte[] octets = StrictUtf8.GetBytes(nearest.Field);
        Keyed.AppendUInt16(output, (ushort)fieldID);
        Keyed.AppendByte(output, (byte)nearest.Metric);
        Keyed.AppendByte(output, (byte)nearest.K);
        Keyed.AppendByte(output, (byte)octets.Length);
        Keyed.Append(output, octets);
        Keyed.AppendUInt16(output, (ushort)nearest.Vector.Length);
        Keyed.Append(output, nearest.Vector);
    }

    // [kind:1][field len:1][field][by len:1][by][limit:2][after len:2][after]. A path a kind does
    // not take is written as a zero length, which is the absent path the owner reads.
    private static void AppendAggregate(ArrayBufferWriter<byte> output, RingRead read)
    {
        RingAggregateRead aggregate = read.Aggregate!;
        byte[] field = StrictUtf8.GetBytes(aggregate.Field ?? string.Empty);
        byte[] by = StrictUtf8.GetBytes(aggregate.By ?? string.Empty);
        Keyed.AppendUInt16(output, (ushort)read.FieldID);
        Keyed.AppendByte(output, (byte)aggregate.Kind);
        Keyed.AppendByte(output, (byte)field.Length);
        Keyed.Append(output, field);
        Keyed.AppendByte(output, (byte)by.Length);
        Keyed.Append(output, by);
        Keyed.AppendUInt16(output, (ushort)read.Limit);
        AppendCursor(output, read.After);
    }

    private static void CheckClass(RingRead read)
    {
        switch (read.Class)
        {
            case Constants.ReadClass.RingClassGet:
            case Constants.ReadClass.RingClassPeek:
            case Constants.ReadClass.RingClassStoreList:
            case Constants.ReadClass.RingClassStoreCount:
            case Constants.ReadClass.RingClassLeaseGet:
            case Constants.ReadClass.RingClassStoreGet:
            case Constants.ReadClass.RingClassGetFields:
            case Constants.ReadClass.RingClassNearest:
            case Constants.ReadClass.RingClassAggregate:
                return;
            default:
                throw new KeyedException(
                    $"Read class {read.Class} is not a read class the wire carries: 129 get, 130 peek, 131 store list, " +
                    "132 store count, 135 lease_get, 136 store_get, 137 get_fields, 138 nearest and 139 aggregate. " +
                    "Fix: set Read.Class to one of those, or write a change as a keyed write with Keyed.Encode.");
        }
    }

    // Which members a class uses, and what it refuses. A member a class does not use has no bytes,
    // so it is refused rather than dropped from the body without a word; a member the class needs
    // but the caller left out is refused here instead of reaching the owner as a zero.
    private static void CheckForm(RingRead read)
    {
        bool usesFields = read.Class == Constants.ReadClass.RingClassGetFields;
        bool usesField = read.Class is not (Constants.ReadClass.RingClassGet or Constants.ReadClass.RingClassGetFields);
        bool usesLease = read.Class == Constants.ReadClass.RingClassLeaseGet;
        bool usesKey = read.Class == Constants.ReadClass.RingClassStoreGet;
        bool usesLimit = read.Class is
            Constants.ReadClass.RingClassPeek
            or Constants.ReadClass.RingClassStoreList
            or Constants.ReadClass.RingClassAggregate;
        bool usesAfter = read.Class is Constants.ReadClass.RingClassStoreList or Constants.ReadClass.RingClassAggregate;

        if (usesFields)
        {
            CheckFieldNames(read.Fields);
            if (read.FieldID != 0)
            {
                throw new KeyedException(
                    $"A get_fields names scalar fields in Read.Fields and no store field, and this one names field id {read.FieldID}. " +
                    "Fix: drop FieldID, or read the store field with a store list.");
            }
        }
        else if (read.Fields is not null)
        {
            throw new KeyedException(
                $"Read class {read.Class} returns no scalar field names and this one names {read.Fields.Count}. " +
                "Fix: drop Read.Fields; only a get_fields (137) carries them.");
        }

        if (usesLease)
        {
            CheckLease(read.Lease);
        }
        else if (read.Lease is not null)
        {
            throw new KeyedException(
                $"Read class {read.Class} names no lease and this one carries one. " +
                "Fix: drop Read.Lease; only a lease_get (135) carries it.");
        }

        if (usesField && read.FieldID < 1)
        {
            throw new KeyedException(
                $"Read class {read.Class} names a store field and field id 0 is never allocated. " +
                "Fix: send the field's id from 1, as the bucket's declaration lists it.");
        }

        if (!usesField && read.FieldID != 0)
        {
            throw new KeyedException(
                $"Read class {read.Class} names no store field and this one names field id {read.FieldID}. " +
                "Fix: drop Read.FieldID.");
        }

        if (usesKey)
        {
            CheckText(read.Key, "The store_get key", Constants.Limit.MaxVerbKeyBytes, "set Read.Key to the element key or entry id");
        }
        else if (!string.IsNullOrEmpty(read.Key))
        {
            throw new KeyedException(
                $"Read class {read.Class} names no element key and this one is \"{read.Key}\". " +
                "Fix: drop Read.Key; only a store_get (136) carries one.");
        }

        CheckLimit(read, usesLimit, usesAfter);
        CheckNearest(read);
        CheckAggregate(read);

        bool carriesOptions = read.Class is
            Constants.ReadClass.RingClassGet
            or Constants.ReadClass.RingClassStoreList
            or Constants.ReadClass.RingClassGetFields;
        if (!carriesOptions && !read.Options.IsEmpty)
        {
            throw new KeyedException(
                $"Read class {read.Class} takes no options and this one names local or an expansion. " +
                "Fix: drop Read.Options; only a get (129), a store list (131) and a get_fields (137) carry them.");
        }

        CheckOptions(read.Options);
    }

    private static void CheckLimit(RingRead read, bool usesLimit, bool usesAfter)
    {
        // A peek count's range is the wire's own refusal; Intents.CheckRead states it in the node's
        // text before this method runs, so only the two paging classes are bounded here.
        if (usesLimit && read.Class != Constants.ReadClass.RingClassPeek)
        {
            int cap = read.Class == Constants.ReadClass.RingClassStoreList
                ? MaxStorePage
                : Constants.Limit.AggregateMaxLimit;
            int floor = read.Class == Constants.ReadClass.RingClassAggregate ? 0 : 1;
            if (read.Limit < floor || read.Limit > cap)
            {
                throw new KeyedException(
                    $"Read class {read.Class} asks for {read.Limit} and the wire takes {floor} to {cap}. " +
                    (read.Class == Constants.ReadClass.RingClassAggregate
                        ? "Fix: leave Limit at 0 for the node's default of 100, or ask for a page up to " + cap + "."
                        : "Fix: set Read.Limit inside that range."));
            }
        }
        else if (!usesLimit && read.Limit != 0)
        {
            throw new KeyedException(
                $"Read class {read.Class} asks for no page and this one asks for {read.Limit}. " +
                "Fix: drop Read.Limit; only a peek (130), a store list (131) and an aggregate (139) page.");
        }

        if (usesAfter)
        {
            int length = read.After?.Length ?? 0;
            if (length > Constants.Limit.MaxAfter)
            {
                throw new KeyedException(
                    $"The cursor is {length} bytes and the wire takes at most {Constants.Limit.MaxAfter}. " +
                    "Fix: pass the cursor a previous page's reply returned, unchanged.");
            }

            return;
        }

        if (read.After is { Length: > 0 })
        {
            throw new KeyedException(
                $"Read class {read.Class} pages nothing and this one carries a cursor of {read.After.Length} bytes. " +
                "Fix: drop Read.After; only a store list (131) and an aggregate (139) page.");
        }
    }

    private static void CheckLease(byte[]? lease)
    {
        if (lease is null)
        {
            throw new KeyedException(
                "A lease_get names the lease to read and this one names none. " +
                "Fix: set Read.Lease to the 16 bytes the 'lease' member of a claim's reply returned, then claim first if the field had nothing to lease.");
        }

        if (lease.Length != 16)
        {
            throw new KeyedException(
                $"The lease id is {lease.Length} bytes and a lease id is 16. " +
                "Fix: set Read.Lease to the 16 bytes the 'lease' member of a claim's reply returned.");
        }

        if (Array.TrueForAll(lease, value => value == 0))
        {
            throw new KeyedException(
                "The lease id is sixteen zero bytes, which is what a claim returns when the field had nothing to lease. " +
                "Fix: claim first and send the 'lease' member of its reply; with nothing to lease there is nothing to read.");
        }
    }

    private static void CheckFieldNames(IReadOnlyList<string>? names)
    {
        if (names is null || names.Count == 0)
        {
            throw new KeyedException(
                "fields is empty. Send at least one field name such as [\"Name\"], or leave fields out to get every field");
        }

        if (names.Count > Constants.Limit.MaxFields)
        {
            throw new KeyedException(
                $"A get_fields names {names.Count} fields and the wire takes at most {Constants.Limit.MaxFields}. " +
                "Fix: name the fields the caller reads, or read the whole document with a get.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            CheckText(name, "A get_fields name", MaxFieldName, "send each field name once");
            if (!seen.Add(name))
            {
                throw new KeyedException(
                    $"A get_fields names \"{name}\" twice. Fix: send each field name once.");
            }
        }
    }

    // A nearest's query is present exactly on a nearest class, and each of its members sits inside
    // its bound: a metric 1 to 3, k 1 to 100, a field name of 1 to 255 bytes, and 4 to 16384 bytes
    // of whole little-endian float32 values that are finite.
    private static void CheckNearest(RingRead read)
    {
        RingNearest? nearest = read.Nearest;
        if (read.Class != Constants.ReadClass.RingClassNearest)
        {
            if (nearest is not null)
            {
                throw new KeyedException(
                    $"Read class {read.Class} names no nearest query and this one carries one. " +
                    "Fix: drop Read.Nearest; only a nearest (138) carries it.");
            }

            return;
        }

        if (nearest is null)
        {
            throw new KeyedException(
                "A nearest names a query and this one carries none. " +
                "Fix: set Read.Nearest to the metric, k, vector field name and vector.");
        }

        if (nearest.Metric is < Constants.Metric.RingMetricCosine or > Constants.Metric.RingMetricL2)
        {
            throw new KeyedException(
                $"The nearest metric is {nearest.Metric} and the wire takes 1 cosine, 2 dot and 3 l2. " +
                "Fix: set Nearest.Metric to one of the three.");
        }

        if (nearest.K is < 1 or > Constants.Limit.MaxPeek)
        {
            throw new KeyedException(
                $"The nearest asks for k {nearest.K} and the wire takes 1 to {Constants.Limit.MaxPeek}. " +
                "Fix: set Nearest.K inside that range.");
        }

        CheckText(nearest.Field, "The nearest's vector field", Constants.Limit.MaxNearestName, "set Nearest.Field to the element field that holds the vector");
        if (nearest.Vector.Length is < 4 or > Constants.Limit.MaxNearestVector || nearest.Vector.Length % 4 != 0)
        {
            throw new KeyedException(
                $"The nearest vector is {nearest.Vector.Length} bytes and the wire takes 4 to {Constants.Limit.MaxNearestVector}, " +
                "a multiple of 4 (little-endian float32 values). Fix: send one float32 per element of the stored vector.");
        }

        for (int offset = 0; offset < nearest.Vector.Length; offset += 4)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(nearest.Vector.AsSpan(offset, 4));
            if (!float.IsFinite(value))
            {
                throw new KeyedException(
                    $"The nearest vector holds {(float.IsNaN(value) ? "NaN" : "an infinite value")} at element {offset / 4}. " +
                    "Fix: send finite float32 values, or drop the element from the query.");
            }
        }
    }

    // An aggregate read names its kind and only the paths that kind takes: a describe takes none, a
    // sum a field, a sum by a field and a by, and a count by a by.
    private static void CheckAggregate(RingRead read)
    {
        RingAggregateRead? aggregate = read.Aggregate;
        if (read.Class != Constants.ReadClass.RingClassAggregate)
        {
            if (aggregate is not null)
            {
                throw new KeyedException(
                    $"Read class {read.Class} names no aggregate and this one carries one. " +
                    "Fix: drop Read.Aggregate; only an aggregate read (139) carries it.");
            }

            return;
        }

        if (aggregate is null)
        {
            throw new KeyedException(
                "An aggregate read names a kind and this one carries none. " +
                "Fix: set Read.Aggregate.Kind to 0 describe, 1 sum, 2 sum by or 3 count by.");
        }

        if (aggregate.Kind is < Constants.AggregateKind.AggregateReadDescribe or > Constants.AggregateKind.AggregateReadCountBy)
        {
            throw new KeyedException(
                $"The aggregate kind is {aggregate.Kind} and the wire takes 0 describe, 1 sum, 2 sum by and 3 count by. " +
                "Fix: set Aggregate.Kind to one of the four.");
        }

        string field = aggregate.Field ?? string.Empty;
        string by = aggregate.By ?? string.Empty;
        int fieldBytes = StrictUtf8.GetByteCount(field);
        int byBytes = StrictUtf8.GetByteCount(by);
        if (fieldBytes > MaxFieldName || byBytes > MaxFieldName)
        {
            throw new KeyedException(
                $"An aggregate path is {Math.Max(fieldBytes, byBytes)} bytes and the wire takes at most {MaxFieldName}. " +
                "Fix: name the element field, not a path through nested documents.");
        }

        bool kindTakesField = aggregate.Kind is Constants.AggregateKind.AggregateReadSum or Constants.AggregateKind.AggregateReadSumBy;
        bool kindTakesBy = aggregate.Kind is Constants.AggregateKind.AggregateReadSumBy or Constants.AggregateKind.AggregateReadCountBy;
        if (kindTakesField && field.Length == 0)
        {
            throw new KeyedException(
                $"Kind {aggregate.Kind} sums an element field and this one names none. " +
                "Fix: set Aggregate.Field to the numeric field to sum.");
        }

        if (kindTakesBy && by.Length == 0)
        {
            throw new KeyedException(
                $"Kind {aggregate.Kind} groups by an element field and this one names none. " +
                "Fix: set Aggregate.By to the field to group by.");
        }

        if (!kindTakesField && field.Length != 0)
        {
            throw new KeyedException(
                $"Kind {aggregate.Kind} takes no field to sum and this one names \"{field}\". " +
                "Fix: drop Aggregate.Field, or ask for a sum or a sum by.");
        }

        if (!kindTakesBy && by.Length != 0)
        {
            throw new KeyedException(
                $"Kind {aggregate.Kind} takes no by and this one names \"{by}\". " +
                "Fix: drop Aggregate.By, or ask for a sum by or a count by.");
        }
    }

    // The options of a get, a store list and a get_fields: at most eight expansions, a database
    // only with its bucket, and one BSON document of equalities as a where. Canonical builds the
    // trailer's document in ringOptionsDoc's member order, so the byte layout is the table's.
    private static void CheckOptions(RingReadOptions options)
    {
        if (options.Expand is { Count: > Constants.Limit.MaxExpandFields })
        {
            throw new KeyedException(
                $"The read asks for {options.Expand.Count} expansions and one read takes at most {Constants.Limit.MaxExpandFields}. " +
                "Fix: name the expansions this call reads, or read the far bucket in a second call.");
        }

        foreach (RingExpandSpec spec in options.Expand ?? [])
        {
            if (!string.IsNullOrEmpty(spec.Database) && string.IsNullOrEmpty(spec.Bucket))
            {
                throw new KeyedException(
                    $"An expansion names database \"{spec.Database}\" and no bucket. " +
                    "Fix: name the bucket with it, or leave both empty and expand the field the declaration names as a reference.");
            }

            if ((spec.Database?.Length ?? 0) > Constants.Limit.MaxName || (spec.Bucket?.Length ?? 0) > Constants.Limit.MaxName)
            {
                throw new KeyedException(
                    $"An expansion names a database or bucket longer than {Constants.Limit.MaxName} bytes. " +
                    "Fix: name the database and bucket as the node lists them.");
            }
        }
    }

    // The trailer of a get, a store list and a get_fields: nothing when the options name nothing,
    // and otherwise a 2-byte length and the ringOptionsDoc document.
    private static byte[]? OptionsOf(RingRead read)
    {
        if (read.Options.IsEmpty)
        {
            return null;
        }

        byte[] document;
        try
        {
            document = Canonical.EncodeReadOptions(read.Options);
        }
        catch (CanonicalException error)
        {
            throw new KeyedException($"The read's options are not the trailer the wire writes: {error.Message}", error);
        }

        if (2 + document.Length > Constants.Limit.MaxOptionsTrailer)
        {
            throw new KeyedException(
                $"The options trailer is {2 + document.Length} bytes and at most {Constants.Limit.MaxOptionsTrailer} are taken. " +
                "Fix: drop local and expand, or ask for fewer fields of each expansion.");
        }

        return document;
    }

    // A name or a key on the wire is UTF-8 text of 1 to maxBytes bytes. A length prefix counts
    // bytes, so the check is on the encoding, not on the string's characters.
    private static void CheckText(string? text, string what, int maxBytes, string fix)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new KeyedException($"{what} is empty and the wire writes 1 to {maxBytes} bytes there. Fix: {fix}.");
        }

        int length;
        try
        {
            length = StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException error)
        {
            throw new KeyedException(
                $"{what} is not valid UTF-8 text. Fix: {fix}; encode a binary value as hex or base64 first.",
                error);
        }

        if (length > maxBytes)
        {
            throw new KeyedException($"{what} is {length} bytes and the wire takes at most {maxBytes}. Fix: {fix}.");
        }
    }
}

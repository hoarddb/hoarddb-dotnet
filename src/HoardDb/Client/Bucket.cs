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

using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// A handle on one bucket: the document verbs and, with a document id and a field, the store verbs. It
/// holds no connection and does no I/O until a method is called; the bucket's header is read on first use
/// and cached by the client.
/// </summary>
public sealed partial class Bucket
{
    private readonly RingRouter router;
    private readonly BucketCatalog catalog;

    internal Bucket(RingRouter router, BucketCatalog catalog, string database, string name)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(name);
        this.router = router;
        this.catalog = catalog;
        Database = database;
        Name = name;
    }

    /// <summary>The database the bucket is in.</summary>
    public string Database { get; }

    /// <summary>The bucket's name.</summary>
    public string Name { get; }

    private string Where => $"{Database}.{Name}";

    /// <summary>Creates document <paramref name="id"/> with the scalar fields of <paramref name="document"/>. An id that exists is refused.</summary>
    /// <param name="id">The document id, UTF-8 text of at most 1024 encoded bytes.</param>
    /// <param name="document">Field name to value; a field it leaves out is absent from the document.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> InsertAsync(string id, BsonDocument document, WriteOptions? options = null, CancellationToken cancellation = default) =>
        WriteDocumentAsync(Constants.WriteClass.OpInsert, id, document, options, cancellation);

    /// <summary>Creates document <paramref name="id"/> or replaces its scalar fields; the document's stores are kept.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="document">Field name to value.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> UpsertAsync(string id, BsonDocument document, WriteOptions? options = null, CancellationToken cancellation = default) =>
        WriteDocumentAsync(Constants.WriteClass.OpUpsert, id, document, options, cancellation);

    /// <summary>Changes scalar fields of document <paramref name="id"/>, which must exist.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="change">What to set, unset, add, multiply, bound, push or rename.</param>
    /// <param name="options">Request id, deadline, guard and return mode; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> UpdateAsync(string id, Update change, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        (byte[] encoded, _) = DocumentId.Encode(id);
        Reply reply = await catalog.SendKeyedAsync(Database, Name, Values.RequestIdOf(options), header =>
        {
            var write = Header(header, Constants.WriteClass.OpUpdate, encoded);
            write.Fields = UpdateFields(header, change);
            ApplyGuard(header, write, options);
            return new RingKeyedRequest { Prologue = Values.PrologueOf(options), Write = write };
        }, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Removes document <paramref name="id"/> and the stores it carries.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="options">Request id, deadline, guard and return mode (before only); null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> DeleteAsync(string id, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        (byte[] encoded, _) = DocumentId.Encode(id);
        Reply reply = await catalog.SendKeyedAsync(Database, Name, Values.RequestIdOf(options), header =>
        {
            var write = Header(header, Constants.WriteClass.OpDelete, encoded);
            ApplyGuard(header, write, options);
            return new RingKeyedRequest { Prologue = Values.PrologueOf(options), Write = write };
        }, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Reads document <paramref name="id"/> as stored: its scalar fields, not its stores. Null when there is none.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<BsonDocument?> GetAsync(string id, CancellationToken cancellation = default) =>
        ReadDocumentAsync(id, Constants.ReadClass.RingClassGet, null, cancellation);

    /// <summary>Reads only the id and the named scalar fields of document <paramref name="id"/>. Null when there is none.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="fields">The scalar fields to return.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<BsonDocument?> GetFieldsAsync(string id, IReadOnlyList<string> fields, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return ReadDocumentAsync(id, Constants.ReadClass.RingClassGetFields, fields, cancellation);
    }

    /// <summary>Reads one page of the bucket's documents, optionally those whose scalar fields equal the members of <paramref name="filter"/>. It is the one read that is O(documents): page with the returned cursor.</summary>
    /// <param name="filter">Field name to the value it must equal; null lists every document.</param>
    /// <param name="page">Limit, cursor and fields; null reads the first page.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<EntryPage> ListAsync(BsonDocument? filter = null, PageRequest? page = null, CancellationToken cancellation = default)
    {
        var request = new RingListRequest
        {
            Database = Database,
            Bucket = Name,
            Filter = filter is null ? null : BsonWriter.Write(filter),
            Fields = page?.Fields,
            Limit = page is { Limit: not 0 } ? page.Limit : null,
            Cursor = page?.Cursor,
        };
        Reply reply = await AskAnyNodeAsync(Constants.Opcode.OpRingList, Canonical.EncodeList(request), cancellation).ConfigureAwait(false);
        return new EntryPage { Entries = EntriesOf(reply.Entries), More = reply.More, Cursor = reply.Cursor };
    }

    /// <summary>Counts the documents of the bucket, or those that equal the members of <paramref name="filter"/>.</summary>
    /// <param name="filter">Field name to the value it must equal; null counts every document.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<long> CountAsync(BsonDocument? filter = null, CancellationToken cancellation = default)
    {
        var request = new RingCountRequest { Database = Database, Bucket = Name, Filter = filter is null ? null : BsonWriter.Write(filter) };
        Reply reply = await AskAnyNodeAsync(Constants.Opcode.OpRingCount, Canonical.EncodeCount(request), cancellation).ConfigureAwait(false);
        return reply.Count ?? throw new HoardDbException(
            $"The server answered a count of {Where} without a count. Fix: check that the node and the driver speak the same protocol version.");
    }

    // The header every keyed request of the bucket starts from.
    private static RingWrite Header(BucketHeader header, int writeClass, byte[] encoded) => new()
    {
        Class = writeClass,
        BucketID = header.BucketId,
        DeclVersion = header.DeclVersion,
        SchemaSeen = header.SchemaSeen,
        EncID = encoded,
    };

    private static RingRead ReadHeader(BucketHeader header, int readClass, byte[] encoded) => new()
    {
        Class = readClass,
        BucketID = header.BucketId,
        DeclVersion = header.DeclVersion,
        SchemaSeen = header.SchemaSeen,
        EncID = encoded,
    };

    private static BucketField? FieldOf(BucketHeader header, string name) =>
        header.Fields.FirstOrDefault(field => field.Name == name);

    private async Task<WriteResult> WriteDocumentAsync(int writeClass, string id, BsonDocument document, WriteOptions? options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (options is { Guard: not null } or { Return: not ReturnMode.None })
        {
            string verb = writeClass == Constants.WriteClass.OpInsert ? "an insert" : "an upsert";
            throw new RefusedException(
                "INVALID_ARGUMENT",
                $"{verb[0].ToString().ToUpperInvariant()}{verb[1..]} takes no Guard or Return. Fix: use InsertAsync, which refuses a duplicate id, " +
                "or UpdateAsync with a Guard to change a document only while it holds the values you expect.");
        }

        (byte[] encoded, byte[] typedId) = DocumentId.Encode(id);
        Reply reply = await catalog.SendKeyedAsync(Database, Name, Values.RequestIdOf(options), header =>
        {
            RingWrite write = Header(header, writeClass, encoded);
            write.IDValue = TypedValue.FromBytes(typedId);
            write.Fields = ScalarFields(header, document);
            return new RingKeyedRequest { Prologue = Values.PrologueOf(options), Write = write };
        }, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    private async Task<BsonDocument?> ReadDocumentAsync(string id, int readClass, IReadOnlyList<string>? fields, CancellationToken cancellation)
    {
        (byte[] encoded, _) = DocumentId.Encode(id);
        Reply reply = await catalog.SendReadAsync(Database, Name, Values.RequestIdOf(null), header =>
        {
            RingRead read = ReadHeader(header, readClass, encoded);
            read.Fields = fields;
            return (new RingPrologue(), read);
        }, cancellation).ConfigureAwait(false);
        return Values.OneDocumentOf(reply);
    }

    // The fields of a whole-document write: scalars only, in field-id order.
    private List<RingFieldWrite> ScalarFields(BucketHeader header, BsonDocument document)
    {
        var fields = new List<RingFieldWrite>();
        foreach (KeyValuePair<string, BsonValue> member in document)
        {
            BucketField field = ScalarOf(header, member.Key, "a member of a document");
            fields.Add(new RingFieldWrite { FieldID = field.Id, Value = Values.Typed(member.Value) });
        }

        return fields.OrderBy(field => field.FieldID).ToList();
    }

    // The declared scalar field of a name: an undeclared name is the catalog's cue to read the header again; a store is refused.
    private BucketField ScalarOf(BucketHeader header, string name, string use)
    {
        BucketField? field = FieldOf(header, name);
        if (field is null || name == "_id_")
        {
            throw new UndeclaredFieldException(
                $"Bucket {Where} declares no field \"{name}\". Its scalar fields are: {Values.Declared(header, stores: false)}. " +
                $"Check the spelling, or add it with 'alter bucket {Name} in {Database} {{ add {name} <type> }}'; the document id is the id argument, not a field.");
        }

        if (Values.IsStore(field.Type))
        {
            throw new RefusedException(
                "FIELD_TYPE",
                $"Field \"{name}\" of bucket {Where} is a {field.Type}, so it cannot be {use}. " +
                "Fix: write a store with PushAsync, PutAsync or PushHeapAsync after the document exists.");
        }

        return field;
    }

    // An update's operations in the order Go sends them, then by field id, so one call has one byte form.
    private List<RingFieldWrite> UpdateFields(BucketHeader header, Update change)
    {
        var fields = new List<RingFieldWrite>();

        void Add(int code, string name, byte[]? operand, string use)
        {
            BucketField field = ScalarOf(header, name, use);
            if (fields.Any(existing => existing.FieldID == field.Id))
            {
                throw new RefusedException(
                    "INVALID_ARGUMENT",
                    $"Field \"{name}\" of bucket {Where} is named by two operations. Fix: send one operation for each field.");
            }

            fields.Add(new RingFieldWrite { FieldID = field.Id, Operator = code, Value = operand });
        }

        (BsonDocument? Part, int Code)[] operands =
        [
            (change.Set, Constants.UpdateOperator.UpdateSet),
            (change.Inc, Constants.UpdateOperator.UpdateInc),
            (change.Mul, Constants.UpdateOperator.UpdateMul),
            (change.Min, Constants.UpdateOperator.UpdateMin),
            (change.Max, Constants.UpdateOperator.UpdateMax),
            (change.Push, Constants.UpdateOperator.UpdatePush),
            (change.AddToSet, Constants.UpdateOperator.UpdateAddToSet),
        ];
        foreach ((BsonDocument? part, int code) in operands)
        {
            foreach (KeyValuePair<string, BsonValue> operand in part ?? [])
            {
                RefuseModifier(code, operand);
                Add(code, operand.Key, Values.Typed(operand.Value), "changed by an update");
            }
        }

        foreach (string name in change.Unset ?? [])
        {
            Add(Constants.UpdateOperator.UpdateUnset, name, null, "changed by an update");
        }

        foreach (KeyValuePair<string, BsonValue> rename in change.Rename ?? [])
        {
            if (rename.Value.Type != BsonType.String)
            {
                throw new RefusedException(
                    "INVALID_ARGUMENT",
                    $"Rename of \"{rename.Key}\" in {Where} needs the target field's name as a string, got {rename.Value.Type}. " +
                    $"Fix: send {{ {rename.Key}: \"<declared field>\" }}.");
            }

            BucketField target = FieldOf(header, rename.Value.AsString())
                ?? throw new RefusedException(
                    "INVALID_ARGUMENT",
                    $"Rename of \"{rename.Key}\" in {Where}: \"{rename.Value.AsString()}\" is not a declared field, and a field cannot get a name the bucket does not declare. " +
                    $"Fix: declare it first with 'alter bucket {Name} in {Database} {{ add {rename.Value.AsString()} <type> }}' (scalar fields: {Values.Declared(header, stores: false)}).");
            Add(Constants.UpdateOperator.UpdateRenameTo, rename.Key, [(byte)(target.Id >> 8), (byte)target.Id], "renamed by an update");
        }

        return fields.OrderBy(field => field.FieldID).ToList();
    }

    // A push or an add-to-set appends one plain value; an operand with $ members would be modifiers, which are not built.
    private void RefuseModifier(int code, KeyValuePair<string, BsonValue> operand)
    {
        if (code is not (Constants.UpdateOperator.UpdatePush or Constants.UpdateOperator.UpdateAddToSet) || operand.Value.Type != BsonType.Document)
        {
            return;
        }

        foreach (KeyValuePair<string, BsonValue> member in operand.Value.AsDocument())
        {
            if (member.Key.StartsWith('$'))
            {
                string verb = code == Constants.UpdateOperator.UpdatePush ? "Push" : "AddToSet";
                throw new RefusedException(
                    "INVALID_ARGUMENT",
                    $"{verb} of \"{operand.Key}\" in {Where} does not take {member.Key}: only one plain value is appended. Fix: send the value itself, or one update for each value.");
            }
        }
    }

    // The guard and the return mode of an update or a delete, the guard sorted by field id.
    private void ApplyGuard(BucketHeader header, RingWrite write, WriteOptions? options)
    {
        if (options is null)
        {
            return;
        }

        switch (options.Return)
        {
            case ReturnMode.None:
                break;
            case ReturnMode.After when write.Class == Constants.WriteClass.OpDelete:
                throw new RefusedException(
                    "INVALID_ARGUMENT",
                    $"A delete of {Where} has no after. Fix: use ReturnMode.Before to get the document back.");
            case ReturnMode.After:
                write.Return = Constants.Trailer.ReturnMode.ReturnAfter;
                break;
            case ReturnMode.Before:
                write.Return = Constants.Trailer.ReturnMode.ReturnBefore;
                break;
            default:
                throw new RefusedException("INVALID_ARGUMENT", $"Return mode {options.Return} is not None, After or Before. Fix: use one of those.");
        }

        if (options.Guard is null)
        {
            return;
        }

        if (options.Guard.Count > Constants.Limit.MaxGuardTerms)
        {
            throw new RefusedException(
                "INVALID_ARGUMENT",
                $"A guard on {Where} names {options.Guard.Count} fields and the most it may name is {Constants.Limit.MaxGuardTerms}. Fix: split the check into two writes.");
        }

        var terms = new List<RingGuardTerm>();
        foreach (KeyValuePair<string, BsonValue> term in options.Guard)
        {
            BucketField field = ScalarOf(header, term.Key, "guarded: a guard compares scalar fields");
            terms.Add(new RingGuardTerm { FieldID = field.Id, Value = TypedValue.FromBytes(Values.Typed(term.Value)) });
        }

        write.Guard = terms.OrderBy(term => term.FieldID).ToList();
    }

    // A list or a count: any node can answer it, so it goes to the seed with a request id of its own.
    private async Task<Reply> AskAnyNodeAsync(int opcode, byte[] payload, CancellationToken cancellation)
    {
        Frame answer = await router.RoundTripSeedAsync(opcode, Values.RequestIdOf(null), payload, cancellation).ConfigureAwait(false);
        if (answer.Opcode == AuthOpcode.Error)
        {
            throw Refusals.Of(Database, Name, ErrorFrame.Decode(answer.Payload));
        }

        return Reply.Decode(answer.Payload);
    }

    private List<Entry> EntriesOf(byte[]? answer)
    {
        var entries = new List<Entry>();
        ReadOnlySpan<byte> blob = answer;
        while (!blob.IsEmpty)
        {
            entries.Add(TakeEntry(ref blob, entries.Count));
        }

        return entries;
    }

    // One record of an entries blob: the slot, the encoded id and the stored document, each length a shortest uvarint.
    private Entry TakeEntry(ref ReadOnlySpan<byte> blob, int index)
    {
        try
        {
            if (blob.Length < 2)
            {
                throw new UvarintException(UvarintRefusal.CutOff, "the record is cut off before its slot ends");
            }

            blob = blob[2..];
            ReadOnlySpan<byte> encodedId = Sized(ref blob);
            ReadOnlySpan<byte> body = Sized(ref blob);
            return new Entry { Id = DocumentId.Decode(encodedId), Body = BsonReader.Read(body) };
        }
        catch (Exception error) when (error is UvarintException or BsonProtocolException)
        {
            throw new HoardDbException(
                $"The list answer of {Where} is damaged at record {index}: {error.Message} Fix: check that the node and the driver speak the same protocol version.", error);
        }
    }

    private static ReadOnlySpan<byte> Sized(ref ReadOnlySpan<byte> blob)
    {
        ulong length = Uvarint.Read(blob, out int width);
        blob = blob[width..];
        if (length > (ulong)blob.Length)
        {
            throw new UvarintException(UvarintRefusal.CutOff, $"a field of {length} bytes has only {blob.Length} left");
        }

        ReadOnlySpan<byte> taken = blob[..(int)length];
        blob = blob[(int)length..];
        return taken;
    }
}

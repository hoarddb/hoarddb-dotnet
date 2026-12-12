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

using System.Text;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb;

public sealed partial class Bucket
{
    /// <summary>A handle on the store field <paramref name="field"/> of document <paramref name="id"/>; it sends the same frames as the verbs of this bucket that take both.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    public Store Field(string id, string field) => new(this, id, field);

    /// <summary>Appends <paramref name="element"/> to the fifoStore or lifoStore field. A heapStore field is refused before anything is sent, naming <see cref="PushHeapAsync"/>.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="element">The element to append, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PushAsync(string id, string field, BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        Reply reply = await StoreVerbAsync(id, field, PushQueue, () => ElementArg(element), options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Appends <paramref name="elements"/> in list order to the fifoStore or lifoStore field, all of them or none. A refusal names the first failing element by its index and has written nothing. A heapStore field is refused before anything is sent, naming <see cref="PushHeapManyAsync"/>.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="elements">1 to 1000 documents, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PushManyAsync(string id, string field, IReadOnlyList<BsonDocument> elements, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        byte[] argument = ElementsArg(elements);
        Reply reply = await StoreVerbAsync(id, field, PushManyQueue, () => argument, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Adds <paramref name="element"/> to the heapStore field under <paramref name="entryId"/> at <paramref name="priority"/>. The same pair overwrites; the same entry id at another priority is a second element. A field that is not a heapStore is refused before anything is sent.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="entryId">The entry id, 1 to 1024 bytes.</param>
    /// <param name="priority">Any value except the smallest long; the heap hands out the highest first.</param>
    /// <param name="element">The element, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PushHeapAsync(string id, string field, string entryId, long priority, BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        byte[] argument = Argument("HeapPushArgDoc", HeapEntryMembers(entryId, priority, element));
        Reply reply = await StoreVerbAsync(id, field, PushHeap, () => argument, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Adds <paramref name="entries"/> to the heapStore field, all of them or none, under the limits of <see cref="PushManyAsync"/>.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="entries">1 to 1000 entries, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PushHeapManyAsync(string id, string field, IReadOnlyList<HeapEntry> entries, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        CheckBatch(entries.Count, "PushHeapManyAsync");
        byte[] argument = Argument(
            "HeapElementsArgDoc", new Dictionary<string, object?> { ["es"] = entries.Select(entry => (object?)HeapEntryMembers(entry.EntryId, entry.Priority, entry.Element)).ToList() });
        Reply reply = await StoreVerbAsync(id, field, PushManyHeap, () => argument, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Removes and returns the next element of a fifoStore (the oldest) or lifoStore (the newest) field, or null when the store is empty.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<BsonDocument?> PopAsync(string id, string field, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        Reply reply = await StoreVerbAsync(id, field, AnyStore(Constants.Verb.VerbPop), () => null, options, cancellation).ConfigureAwait(false);
        return Values.OneDocumentOf(reply);
    }

    /// <summary>Removes and returns up to <paramref name="count"/> elements of a fifoStore, lifoStore or heapStore field in one write, in the order that many pops would take them. An empty store gives an empty list.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="count">How many elements to remove, 1 to 100.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<IReadOnlyList<BsonDocument>> PopNAsync(string id, string field, int count, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        if (count is < 1 or > MaxPeek)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, $"PopNAsync asks for {count} elements. Fix: ask for 1 to {MaxPeek}; pop again for more.");
        }

        byte[] argument = Argument("PopArgDoc", new Dictionary<string, object?> { ["n"] = count });
        Reply reply = await StoreVerbAsync(id, field, AnyStore(Constants.Verb.VerbPop), () => argument, options, cancellation).ConfigureAwait(false);
        return reply.Elements.Select(element => BsonReader.Read(element)).ToList();
    }

    /// <summary>Returns up to <paramref name="count"/> elements a pop would take, next first, without removing them. A heapStore's page also carries the entry ids and priorities.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="count">How many elements to read, 1 to 100.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<ElementPage> PeekAsync(string id, string field, int count, CancellationToken cancellation = default)
    {
        if (count is < 1 or > MaxPeek)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, $"PeekAsync asks for {count} elements. Fix: ask for 1 to {MaxPeek}; to read more, page with StoreListAsync.");
        }

        Reply reply = await StoreReadAsync(id, field, Constants.ReadClass.RingClassPeek, read => read.Limit = count, cancellation).ConfigureAwait(false);
        return PageOf(reply);
    }

    /// <summary>Stores <paramref name="element"/> under <paramref name="key"/> in the hashStore or btreeStore field, replacing an element that has the key.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="key">The key, 1 to 1024 bytes.</param>
    /// <param name="element">The element, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PutAsync(string id, string field, string key, BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        byte[] argument = Argument("PutArgDoc", KeyedMembers(key, element));
        Reply reply = await StoreVerbAsync(id, field, AnyStore(Constants.Verb.VerbPut), () => argument, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Stores each entry under its key in the hashStore or btreeStore field, all of them or none. A key named twice is refused by the owner, naming both indexes.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="entries">1 to 1000 entries, each key once, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> PutManyAsync(string id, string field, IReadOnlyList<KeyedEntry> entries, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        CheckBatch(entries.Count, "PutManyAsync");
        byte[] argument = Argument(
            "KeyedElementsArgDoc", new Dictionary<string, object?> { ["kvs"] = entries.Select(entry => (object?)KeyedMembers(entry.Key, entry.Element)).ToList() });
        Reply reply = await StoreVerbAsync(id, field, PutMany, () => argument, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Reads the element a hashStore or btreeStore field holds under <paramref name="key"/> (or a heapStore under that entry id) without removing it, or null when there is none.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="key">The key, or the entry id of a heapStore.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<BsonDocument?> StoreGetAsync(string id, string field, string key, CancellationToken cancellation = default)
    {
        CheckKey(key, "key");
        Reply reply = await StoreReadAsync(id, field, Constants.ReadClass.RingClassStoreGet, read => read.Key = key, cancellation).ConfigureAwait(false);
        return Values.OneDocumentOf(reply);
    }

    /// <summary>Removes and returns the element stored under <paramref name="key"/> in a hashStore or btreeStore field, or null when there is none.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="key">The key, 1 to 1024 bytes.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<BsonDocument?> TakeAsync(string id, string field, string key, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        CheckKey(key, "key");
        byte[] argument = Argument("TakeKeyArgDoc", new Dictionary<string, object?> { ["k"] = key });
        Reply reply = await StoreVerbAsync(id, field, AnyStore(Constants.Verb.VerbTake), () => argument, options, cancellation).ConfigureAwait(false);
        return Values.OneDocumentOf(reply);
    }

    /// <summary>Adds to the numbers of the element stored under <paramref name="key"/> in a hashStore or btreeStore field. It is one write at the owner, so two callers never lose an add.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="key">The key of the element to add to; it is created when absent.</param>
    /// <param name="increments">Dotted key path of at most three levels to the number to add (int, long or double); a counter may go negative.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<WriteResult> IncAsync(string id, string field, string key, BsonDocument increments, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        Reply reply = await IncVerbAsync(id, field, key, increments, returnAfter: false, options, cancellation).ConfigureAwait(false);
        return Values.ResultOf(reply);
    }

    /// <summary>Is <see cref="IncAsync"/> that also returns the element as it stands after the add.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="key">The key of the element to add to; it is created when absent.</param>
    /// <param name="increments">Dotted key path of at most three levels to the number to add (int, long or double).</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<IncResult> IncAfterAsync(string id, string field, string key, BsonDocument increments, WriteOptions? options = null, CancellationToken cancellation = default)
    {
        Reply reply = await IncVerbAsync(id, field, key, increments, returnAfter: true, options, cancellation).ConfigureAwait(false);
        return new IncResult
        {
            Element = reply.Elements.Count == 1 ? BsonReader.Read(reply.Elements[0]) : null,
            Write = Values.ResultOf(reply),
        };
    }

    /// <summary>Reads one page of the store field.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="limit">How many elements at most; 0 means 100, the ceiling is 1000.</param>
    /// <param name="after">The previous page's cursor; null starts at the first element.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<ElementPage> StoreListAsync(string id, string field, int limit = 0, byte[]? after = null, CancellationToken cancellation = default)
    {
        int page = limit == 0 ? DefaultPage : limit;
        if (page is < 1 or > MaxPage)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, $"StoreListAsync asks for {limit} elements. Fix: ask for 1 to {MaxPage}, or 0 for {DefaultPage}.");
        }

        Reply reply = await StoreReadAsync(
            id, field, Constants.ReadClass.RingClassStoreList, read =>
            {
                read.Limit = page;
                read.After = after;
            }, cancellation).ConfigureAwait(false);
        return PageOf(reply);
    }

    /// <summary>Returns how many elements the store field holds.</summary>
    /// <param name="id">The document id.</param>
    /// <param name="field">The store field's name.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public async Task<long> StoreCountAsync(string id, string field, CancellationToken cancellation = default)
    {
        Reply reply = await StoreReadAsync(id, field, Constants.ReadClass.RingClassStoreCount, _ => { }, cancellation).ConfigureAwait(false);
        return reply.Count ?? throw new HoardDbException(
            $"The server answered a store count of {field} without a count. Fix: check that the node and the driver speak the same protocol version.");
    }

    private const int MaxPeek = 100;
    private const int DefaultPage = 100;
    private const int MaxPage = 1000;
    private const int MaxBatch = 1000;
    private const int MaxKeyBytes = 1024;

    private static readonly VerbOn PushQueue = new(
        Constants.Verb.VerbPush, ["fifoStore", "lifoStore"], "PushAsync appends to a fifoStore or lifoStore field; use PushHeapAsync for a heapStore field.");

    private static readonly VerbOn PushHeap = new(
        Constants.Verb.VerbPush, ["heapStore"], "PushHeapAsync adds to a heapStore field; use PushAsync for a fifoStore or lifoStore field.");

    private static readonly VerbOn PushManyQueue = new(
        Constants.Verb.VerbPushMany,
        ["fifoStore", "lifoStore"],
        "PushManyAsync appends to a fifoStore or lifoStore field; use PushHeapManyAsync for a heapStore field and PutManyAsync for a hashStore or btreeStore field.");

    private static readonly VerbOn PushManyHeap = new(
        Constants.Verb.VerbPushMany,
        ["heapStore"],
        "PushHeapManyAsync adds to a heapStore field; use PushManyAsync for a fifoStore or lifoStore field and PutManyAsync for a hashStore or btreeStore field.");

    private static readonly VerbOn PutMany = new(
        Constants.Verb.VerbPutMany,
        ["hashStore", "btreeStore"],
        "PutManyAsync stores into a hashStore or btreeStore field; use PushManyAsync for a fifoStore or lifoStore field and PushHeapManyAsync for a heapStore field.");

    // A store verb and the declared store types the client knows it works on. The server stays the authority and
    // refuses a mismatch with its own text; this saves the round trip and names the field.
    private sealed record VerbOn(int Verb, string[] Types, string Fix);

    private static VerbOn AnyStore(int verb) => new(verb, [], string.Empty);

    private static byte[] Argument(string document, Dictionary<string, object?> members) => Canonical.Write(document, members);

    private static byte[] ElementArg(BsonDocument element) =>
        Argument("ElementArgDoc", new Dictionary<string, object?> { ["v"] = BsonWriter.Write(element) });

    private static byte[] ElementsArg(IReadOnlyList<BsonDocument> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        CheckBatch(elements.Count, "PushManyAsync");
        return Argument("ElementsArgDoc", new Dictionary<string, object?> { ["vs"] = elements.Select(element => (object?)BsonWriter.Write(element)).ToList() });
    }

    private static Dictionary<string, object?> HeapEntryMembers(string entryId, long priority, BsonDocument element)
    {
        CheckKey(entryId, "entryId");
        if (priority == long.MinValue)
        {
            throw new ArgumentOutOfRangeException(nameof(priority), priority, "A heap priority is any long except the smallest. Fix: use a priority above long.MinValue.");
        }

        return new Dictionary<string, object?> { ["p"] = priority, ["e"] = entryId, ["v"] = BsonWriter.Write(element) };
    }

    private static Dictionary<string, object?> KeyedMembers(string key, BsonDocument element)
    {
        CheckKey(key, "key");
        return new Dictionary<string, object?> { ["k"] = key, ["v"] = BsonWriter.Write(element) };
    }

    private static void CheckKey(string key, string parameter)
    {
        ArgumentNullException.ThrowIfNull(key, parameter);
        int bytes = Encoding.UTF8.GetByteCount(key);
        if (bytes is < 1 or > MaxKeyBytes)
        {
            throw new ArgumentException($"The {parameter} is {bytes} bytes and a key takes 1 to {MaxKeyBytes}. Fix: use a shorter key, or a non-empty one.", parameter);
        }
    }

    private static void CheckBatch(int count, string verb)
    {
        if (count is < 1 or > MaxBatch)
        {
            throw new ArgumentException($"{verb} takes 1 to {MaxBatch} elements and this call has {count}. Fix: send a longer list as several calls.");
        }
    }

    // The increments document of an inc: the dotted paths in sorted order, so one call has one byte form, each with a number the owner can add.
    private static byte[] IncrementsOf(BsonDocument increments)
    {
        ArgumentNullException.ThrowIfNull(increments);
        var sorted = new BsonDocument();
        foreach (KeyValuePair<string, BsonValue> amount in increments.OrderBy(member => member.Key, StringComparer.Ordinal))
        {
            if (amount.Value.Type is not (BsonType.Int32 or BsonType.Int64 or BsonType.Double))
            {
                throw new ArgumentException(
                    $"An inc takes numbers and the amount for \"{amount.Key}\" is {amount.Value.Type}. " +
                    "Fix: send an int, long or double; a decimal is refused, so keep money in integer minor units.",
                    nameof(increments));
            }

            sorted.Add(amount.Key, amount.Value);
        }

        return BsonWriter.Write(sorted);
    }

    private static ElementPage PageOf(Reply reply) => new()
    {
        Elements = reply.Elements.Select(element => BsonReader.Read(element)).ToList(),
        Keys = reply.Keys,
        Priorities = reply.Priorities,
        More = reply.More,
        Cursor = reply.Cursor,
    };

    private Task<Reply> IncVerbAsync(
        string id, string field, string key, BsonDocument increments, bool returnAfter, WriteOptions? options, CancellationToken cancellation)
    {
        CheckKey(key, "key");
        byte[] argument = Argument(
            "IncArgDoc",
            new Dictionary<string, object?> { ["k"] = key, ["v"] = IncrementsOf(increments), ["r"] = returnAfter ? true : null });
        return StoreVerbAsync(id, field, AnyStore(Constants.Verb.VerbInc), () => argument, options, cancellation);
    }

    // The declared store field of a name: an undeclared name is the catalog's cue to read the header again; a scalar is refused.
    private BucketField StoreField(BucketHeader header, string name)
    {
        BucketField? field = header.Fields.FirstOrDefault(declared => declared.Name == name);
        if (field is null)
        {
            throw new UndeclaredFieldException(
                $"Bucket {Where} declares no field \"{name}\". Its store fields are: {Values.Declared(header, stores: true)}. " +
                $"Add one with 'alter bucket {Name} in {Database} {{ add {name} <type> }}', or check the spelling.");
        }

        if (!Values.IsStore(field.Type))
        {
            throw new RefusedException(
                "FIELD_TYPE",
                $"Field \"{name}\" of bucket {Where} is a {field.Type}, not a store. Its store fields are: {Values.Declared(header, stores: true)}. " +
                "Fix: write a scalar with InsertAsync, UpsertAsync or UpdateAsync.");
        }

        return field;
    }

    // One push, pop, put, inc or take on a store field of document id.
    private async Task<Reply> StoreVerbAsync(
        string id, string field, VerbOn call, Func<byte[]?> argument, WriteOptions? options, CancellationToken cancellation)
    {
        (byte[] encoded, _) = DocumentId.Encode(id);
        ArgumentNullException.ThrowIfNull(field);
        byte[]? built = argument();
        return await catalog.SendKeyedAsync(Database, Name, Values.RequestIdOf(options), header =>
        {
            BucketField declared = StoreField(header, field);
            if (call.Types.Length > 0 && !call.Types.Contains(declared.Type))
            {
                throw new RefusedException(
                    "FIELD_TYPE",
                    $"{field} is a {declared.Type}, not a {string.Join(" or a ", call.Types)} (bucket {Where}). {call.Fix}");
            }

            RingWrite write = Header(header, Constants.WriteClass.OpStoreVerb, encoded);
            write.Fields = [new RingFieldWrite { FieldID = declared.Id, Verb = call.Verb, Argument = built }];
            return new RingKeyedRequest { Prologue = Values.PrologueOf(options), Write = write };
        }, cancellation).ConfigureAwait(false);
    }

    // A read class that names a store field of document id.
    private async Task<Reply> StoreReadAsync(string id, string field, int readClass, Action<RingRead> fill, CancellationToken cancellation)
    {
        (byte[] encoded, _) = DocumentId.Encode(id);
        ArgumentNullException.ThrowIfNull(field);
        return await catalog.SendReadAsync(Database, Name, Values.RequestIdOf(null), header =>
        {
            RingRead read = ReadHeader(header, readClass, encoded);
            read.FieldID = StoreField(header, field).Id;
            fill(read);
            return (new RingPrologue(), read);
        }, cancellation).ConfigureAwait(false);
    }
}

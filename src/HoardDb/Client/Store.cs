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

using HoardDb.Bson;

namespace HoardDb;

/// <summary>
/// One store field of one document: the verbs of <see cref="Bucket"/> that take an id and a field, with the
/// two bound. A call sends the same frame as the flat call, so a handle is a convenience and never a second path.
/// </summary>
public sealed class Store
{
    private readonly Bucket bucket;

    internal Store(Bucket bucket, string id, string field)
    {
        ArgumentNullException.ThrowIfNull(bucket);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(field);
        this.bucket = bucket;
        Id = id;
        FieldName = field;
    }

    /// <summary>The document id.</summary>
    public string Id { get; }

    /// <summary>The store field's name.</summary>
    public string FieldName { get; }

    /// <summary>Appends <paramref name="element"/> to the fifoStore or lifoStore field. A heapStore field is refused before anything is sent, naming <see cref="PushHeapAsync"/>.</summary>
    /// <param name="element">The element to append, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PushAsync(BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PushAsync(Id, FieldName, element, options, cancellation);

    /// <summary>Appends <paramref name="elements"/> in list order to the fifoStore or lifoStore field, all of them or none. A refusal names the first failing element by its index and has written nothing. A heapStore field is refused before anything is sent, naming <see cref="PushHeapManyAsync"/>.</summary>
    /// <param name="elements">1 to 1000 documents, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PushManyAsync(IReadOnlyList<BsonDocument> elements, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PushManyAsync(Id, FieldName, elements, options, cancellation);

    /// <summary>Adds <paramref name="element"/> to the heapStore field under <paramref name="entryId"/> at <paramref name="priority"/>. The same pair overwrites; the same entry id at another priority is a second element. A field that is not a heapStore is refused before anything is sent.</summary>
    /// <param name="entryId">The entry id, 1 to 1024 bytes.</param>
    /// <param name="priority">Any value except the smallest long; the heap hands out the highest first.</param>
    /// <param name="element">The element, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PushHeapAsync(string entryId, long priority, BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PushHeapAsync(Id, FieldName, entryId, priority, element, options, cancellation);

    /// <summary>Adds <paramref name="entries"/> to the heapStore field, all of them or none, under the limits of <see cref="PushManyAsync"/>.</summary>
    /// <param name="entries">1 to 1000 entries, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PushHeapManyAsync(IReadOnlyList<HeapEntry> entries, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PushHeapManyAsync(Id, FieldName, entries, options, cancellation);

    /// <summary>Removes and returns the next element of a fifoStore (the oldest) or lifoStore (the newest) field, or null when the store is empty.</summary>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<BsonDocument?> PopAsync(WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PopAsync(Id, FieldName, options, cancellation);

    /// <summary>Removes and returns up to <paramref name="count"/> elements of a fifoStore, lifoStore or heapStore field in one write, in the order that many pops would take them. An empty store gives an empty list.</summary>
    /// <param name="count">How many elements to remove, 1 to 100.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<IReadOnlyList<BsonDocument>> PopNAsync(int count, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PopNAsync(Id, FieldName, count, options, cancellation);

    /// <summary>Returns up to <paramref name="count"/> elements a pop would take, next first, without removing them. A heapStore's page also carries the entry ids and priorities.</summary>
    /// <param name="count">How many elements to read, 1 to 100.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<ElementPage> PeekAsync(int count, CancellationToken cancellation = default) =>
        bucket.PeekAsync(Id, FieldName, count, cancellation);

    /// <summary>Stores <paramref name="element"/> under <paramref name="key"/> in the hashStore or btreeStore field, replacing an element that has the key.</summary>
    /// <param name="key">The key, 1 to 1024 bytes.</param>
    /// <param name="element">The element, a document of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PutAsync(string key, BsonDocument element, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PutAsync(Id, FieldName, key, element, options, cancellation);

    /// <summary>Stores each entry under its key in the hashStore or btreeStore field, all of them or none. A key named twice is refused by the owner, naming both indexes.</summary>
    /// <param name="entries">1 to 1000 entries, each key once, in an argument of at most 1 MiB.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> PutManyAsync(IReadOnlyList<KeyedEntry> entries, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.PutManyAsync(Id, FieldName, entries, options, cancellation);

    /// <summary>Reads the element a hashStore or btreeStore field holds under <paramref name="key"/> (or a heapStore under that entry id) without removing it, or null when there is none.</summary>
    /// <param name="key">The key, or the entry id of a heapStore.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<BsonDocument?> StoreGetAsync(string key, CancellationToken cancellation = default) =>
        bucket.StoreGetAsync(Id, FieldName, key, cancellation);

    /// <summary>Removes and returns the element stored under <paramref name="key"/> in a hashStore or btreeStore field, or null when there is none.</summary>
    /// <param name="key">The key, 1 to 1024 bytes.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<BsonDocument?> TakeAsync(string key, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.TakeAsync(Id, FieldName, key, options, cancellation);

    /// <summary>Adds to the numbers of the element stored under <paramref name="key"/> in a hashStore or btreeStore field. It is one write at the owner, so two callers never lose an add.</summary>
    /// <param name="key">The key of the element to add to; it is created when absent.</param>
    /// <param name="increments">Dotted key path of at most three levels to the number to add (int, long or double); a counter may go negative.</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<WriteResult> IncAsync(string key, BsonDocument increments, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.IncAsync(Id, FieldName, key, increments, options, cancellation);

    /// <summary>Is <see cref="IncAsync"/> that also returns the element as it stands after the add.</summary>
    /// <param name="key">The key of the element to add to; it is created when absent.</param>
    /// <param name="increments">Dotted key path of at most three levels to the number to add (int, long or double).</param>
    /// <param name="options">Request id and deadline; null for the defaults.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<IncResult> IncAfterAsync(string key, BsonDocument increments, WriteOptions? options = null, CancellationToken cancellation = default) =>
        bucket.IncAfterAsync(Id, FieldName, key, increments, options, cancellation);

    /// <summary>Reads one page of the store field.</summary>
    /// <param name="limit">How many elements at most; 0 means 100, the ceiling is 1000.</param>
    /// <param name="after">The previous page's cursor; null starts at the first element.</param>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<ElementPage> StoreListAsync(int limit = 0, byte[]? after = null, CancellationToken cancellation = default) =>
        bucket.StoreListAsync(Id, FieldName, limit, after, cancellation);

    /// <summary>Returns how many elements the store field holds.</summary>
    /// <param name="cancellation">Ends this call only.</param>
    public Task<long> StoreCountAsync(CancellationToken cancellation = default) =>
        bucket.StoreCountAsync(Id, FieldName, cancellation);
}

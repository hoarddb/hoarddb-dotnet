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

/// <summary>Which document an update or a delete sends back with its answer.</summary>
public enum ReturnMode
{
    /// <summary>No document comes back.</summary>
    None = 0,

    /// <summary>The document as the update left it. A delete has no after.</summary>
    After = 1,

    /// <summary>The document as it was before the write.</summary>
    Before = 2,
}

/// <summary>
/// What a write call may add: the request id to send it under, a deadline, and for an update or a delete
/// a guard and a return mode. Every member is optional; a call with none of them is the common case.
/// </summary>
public sealed class WriteOptions
{
    /// <summary>
    /// The 16 request id bytes. Leave it null and the driver makes one. Set it to the id an
    /// <see cref="UnknownOutcomeException"/> named to send the same write again without applying it twice.
    /// </summary>
    public byte[]? RequestId { get; set; }

    /// <summary>How long the owner may wait for write concern, in milliseconds; 0 for no deadline.</summary>
    public uint DeadlineMs { get; set; }

    /// <summary>
    /// For an update or a delete: field name to the value the stored field must equal before the write applies,
    /// in the order written. A null value matches a field that is null or was never set. Only declared scalar
    /// fields can be guarded, at most 16 of them.
    /// </summary>
    public BsonDocument? Guard { get; set; }

    /// <summary>For an update or a delete: which document the answer carries.</summary>
    public ReturnMode Return { get; set; }
}

/// <summary>
/// The changes of one update. Each member is a document of field name to operand in the order the caller wrote
/// it, except <see cref="Unset"/> (field names) and <see cref="Rename"/> (field name to the declared field its
/// value moves to). A field is named by at most one operation, and all of it applies in one write or none of it does.
/// </summary>
public sealed class Update
{
    /// <summary>Replaces the value of each field.</summary>
    public BsonDocument? Set { get; set; }

    /// <summary>Removes each field.</summary>
    public IReadOnlyList<string>? Unset { get; set; }

    /// <summary>Adds a number to each field; a missing field takes the amount.</summary>
    public BsonDocument? Inc { get; set; }

    /// <summary>Multiplies each field.</summary>
    public BsonDocument? Mul { get; set; }

    /// <summary>Keeps the smaller of the stored value and the operand.</summary>
    public BsonDocument? Min { get; set; }

    /// <summary>Keeps the larger of the stored value and the operand.</summary>
    public BsonDocument? Max { get; set; }

    /// <summary>Appends one value to each array field.</summary>
    public BsonDocument? Push { get; set; }

    /// <summary>Appends one value to each array field unless an equal one is there.</summary>
    public BsonDocument? AddToSet { get; set; }

    /// <summary>Moves the value of each field into the declared field its string names.</summary>
    public BsonDocument? Rename { get; set; }
}

/// <summary>What the owner answered to a write.</summary>
public sealed class WriteResult
{
    /// <summary>applied, applied_degraded, not_applied or unknown.</summary>
    public string Outcome { get; init; } = string.Empty;

    /// <summary>How many copies confirmed the write.</summary>
    public int Copies { get; init; }

    /// <summary>The applied record's epoch:seq, empty when the owner sent none.</summary>
    public string Position { get; init; } = string.Empty;

    /// <summary>True when the answer came from the owner's record of an earlier attempt under the same request id.</summary>
    public bool Deduped { get; init; }

    /// <summary>True when the owner refused the write because its guard did not hold. Nothing was written.</summary>
    public bool NotApplied { get; init; }

    /// <summary>Why the write was not applied: guard.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The first guarded field that differed.</summary>
    public string GuardField { get; init; } = string.Empty;

    /// <summary>The document the owner sent back: after or before an applied write when a return mode asked for it, or the current document when a guard refused.</summary>
    public BsonDocument? Document { get; init; }

    /// <summary>True when a repeated request's document was too large to repeat; read it with a get.</summary>
    public bool DocumentTruncated { get; init; }
}

/// <summary>One document of a bucket listing.</summary>
public sealed class Entry
{
    /// <summary>The document id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The stored document: its id and scalar fields.</summary>
    public BsonDocument Body { get; init; } = new();
}

/// <summary>One page of a bucket listing.</summary>
public sealed class EntryPage
{
    /// <summary>The documents of the page.</summary>
    public IReadOnlyList<Entry> Entries { get; init; } = [];

    /// <summary>True when more documents follow; pass <see cref="Cursor"/> back to read them.</summary>
    public bool More { get; init; }

    /// <summary>Where the next page starts, or null on the last page.</summary>
    public byte[]? Cursor { get; init; }
}

/// <summary>Which page of a listing to read.</summary>
public sealed class PageRequest
{
    /// <summary>The most documents to return; 0 asks for the server's default.</summary>
    public int Limit { get; set; }

    /// <summary>The previous page's <see cref="EntryPage.Cursor"/>; null starts at the first document.</summary>
    public byte[]? Cursor { get; set; }

    /// <summary>The scalar fields to return besides the id; null returns every field.</summary>
    public IReadOnlyList<string>? Fields { get; set; }
}

/// <summary>One page of the elements of a store field.</summary>
public sealed class ElementPage
{
    /// <summary>The elements, each a document.</summary>
    public IReadOnlyList<BsonDocument> Elements { get; init; } = [];

    /// <summary>The element keys of a hashStore or btreeStore, or the entry ids of a heapStore, one per element in the same order; none for a fifoStore or lifoStore.</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];

    /// <summary>The priorities of a heapStore's elements, in the order of <see cref="Keys"/>.</summary>
    public IReadOnlyList<long> Priorities { get; init; } = [];

    /// <summary>True when more elements follow; pass <see cref="Cursor"/> back to read them.</summary>
    public bool More { get; init; }

    /// <summary>Where the next page starts, or null on the last page.</summary>
    public byte[]? Cursor { get; init; }
}

/// <summary>One element of <see cref="Bucket.PutManyAsync"/>: the element under its key.</summary>
/// <param name="Key">The key, 1 to 1024 bytes.</param>
/// <param name="Element">The element, a document.</param>
public sealed record KeyedEntry(string Key, BsonDocument Element);

/// <summary>One entry of <see cref="Bucket.PushHeapManyAsync"/>, in the order of <see cref="Bucket.PushHeapAsync"/>'s arguments.</summary>
/// <param name="EntryId">The entry id, 1 to 1024 bytes.</param>
/// <param name="Priority">The priority, any value except the smallest long.</param>
/// <param name="Element">The element, a document.</param>
public sealed record HeapEntry(string EntryId, long Priority, BsonDocument Element);

/// <summary>What an inc answered when it was asked for the element back.</summary>
public sealed class IncResult
{
    /// <summary>The element as it stands after the add; null when the owner sent none.</summary>
    public BsonDocument? Element { get; init; }

    /// <summary>The owner's answer to the write.</summary>
    public WriteResult Write { get; init; } = new();
}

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
using HoardDb.Bson;

namespace HoardDb.Wire;

/// <summary>A keyed request the codec will not write, and why, with the fix in the message.</summary>
public sealed class KeyedException : Exception
{
    /// <summary>Creates the refusal with the explanation <paramref name="message"/>.</summary>
    public KeyedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal with the explanation <paramref name="message"/> and what it was raised for.</summary>
    public KeyedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>One field entry of a write: the field's id and, per class, its operator, verb or value.</summary>
public sealed class RingFieldWrite
{
    /// <summary>The field's id, from 1; id 0 is never allocated.</summary>
    public int FieldID { get; set; }

    /// <summary>The update operator of an update, such as 1 set or 2 unset.</summary>
    public int Operator { get; set; }

    /// <summary>The store verb of a store-verb write, such as 1 push or 4 put.</summary>
    public int Verb { get; set; }

    /// <summary>The bytes the class form carries for this field: a typed value, a rename's 2-byte field id, or null for an unset.</summary>
    public byte[]? Value { get; set; }

    /// <summary>The verb's argument on a store-verb write: one BSON document, or null for a pop with no count.</summary>
    public byte[]? Argument { get; set; }
}

/// <summary>One equality a guard requires of the stored document before the write applies.</summary>
public sealed class RingGuardTerm
{
    /// <summary>The guarded field's id, from 2; ids 0 and 1 are reserved.</summary>
    public int FieldID { get; set; }

    /// <summary>The value the stored field must equal, as a type byte and its bytes.</summary>
    public TypedValue? Value { get; set; }
}

/// <summary>One keyed write: the class byte, the 40-byte header and the class's own form.</summary>
public sealed class RingWrite
{
    /// <summary>The class byte, one of <see cref="Constants.WriteClass"/>.</summary>
    public int Class { get; set; }

    /// <summary>The bucket id the client resolved the statement against.</summary>
    public ulong BucketID { get; set; }

    /// <summary>The declaration version the client holds; 0 before it has read one.</summary>
    public long DeclVersion { get; set; }

    /// <summary>The schema version the client has seen; 0 before it has seen one.</summary>
    public long SchemaSeen { get; set; }

    /// <summary>The document id's EncodeComponent bytes.</summary>
    public byte[] EncID { get; set; } = [];

    /// <summary>The id as a typed value, on an insert and an upsert only.</summary>
    public TypedValue? IDValue { get; set; }

    /// <summary>The field entries of an insert, an upsert, an update or a store verb.</summary>
    public IReadOnlyList<RingFieldWrite>? Fields { get; set; }

    /// <summary>The equalities the stored document must satisfy, on an update and a delete only.</summary>
    public IReadOnlyList<RingGuardTerm>? Guard { get; set; }

    /// <summary>Which part of the written document the reply returns, one of <see cref="Constants.Trailer.ReturnMode"/>.</summary>
    public int Return { get; set; }

    /// <summary>How many messages a claim leases, 0 to <see cref="ushort.MaxValue"/>; a claim only.</summary>
    public int Count { get; set; }

    /// <summary>The 16-byte lease id an ack, a release or an extend names, exactly as a claim's reply returned it.</summary>
    public byte[]? Lease { get; set; }

    /// <summary>The deadline an extend moves the lease to, in milliseconds from the epoch; an extend only.</summary>
    public long Until { get; set; }
}

/// <summary>One RING_KEYED payload: the client prologue, then the write it carries.</summary>
public sealed class RingKeyedRequest
{
    /// <summary>The client prologue at the head of the payload.</summary>
    public RingPrologue Prologue { get; set; } = new();

    /// <summary>The write the payload carries, or null for a request that carries none.</summary>
    public RingWrite? Write { get; set; }
}

/// <summary>
/// Writes the RING_KEYED payload of a keyed write: the 20-byte client prologue, the class byte,
/// the 40-byte header and the class's form, every length and number big-endian. What the owner
/// would refuse is refused here first, with the fix named, so a malformed write never costs a
/// round trip.
/// </summary>
public static class Keyed
{
    /// <summary>The payload of <paramref name="request"/>: the prologue, then the class byte, the header and the class form.</summary>
    /// <param name="request">The request to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="KeyedException">The write sets a member its class does not use, omits one it needs,
    /// or names a value, operator, verb or guard the owner refuses.</exception>
    public static byte[] Encode(RingKeyedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RingWrite write = request.Write ?? throw new KeyedException(
            "A keyed request carries one write and this one carries none. " +
            "Fix: set Request.Write to the class and its form.");

        var output = new ArrayBufferWriter<byte>(
            Constants.Limit.RingPrologueLen + Constants.Limit.HeaderLen + write.EncID.Length + 64);
        Append(output, request.Prologue.Encode());
        AppendBody(output, write);

        if (output.WrittenCount > Constants.Limit.MaxSubScanBody)
        {
            throw new KeyedException(
                $"The write would be {output.WrittenCount} bytes and a frame carries at most {Constants.Limit.MaxSubScanBody}. " +
                "Fix: write fewer fields, or store the large value as a blob and keep its id here.");
        }

        return output.WrittenSpan.ToArray();
    }

    // The body of a write: the class byte, the header, the id and the class form. A batch frames
    // many of these behind one prologue and one count, so the body is written once and reused.
    internal static void AppendBody(ArrayBufferWriter<byte> output, RingWrite write)
    {
        ArgumentNullException.ThrowIfNull(write);

        CheckClass(write);
        CheckIDValueBelongs(write);
        CheckTrailerBelongs(write);
        CheckLeaseBelongs(write);

        AppendByte(output, (byte)write.Class);
        AppendHeader(output, write.BucketID, write.DeclVersion, write.SchemaSeen, write.EncID, $"Write class {write.Class}");

        switch (write.Class)
        {
            case Constants.WriteClass.OpInsert:
            case Constants.WriteClass.OpUpsert:
                AppendDocument(output, write);
                break;
            case Constants.WriteClass.OpUpdate:
                AppendUpdate(output, write);
                break;
            case Constants.WriteClass.OpDelete:
                AppendTrailer(output, write);
                break;
            case Constants.WriteClass.OpStoreVerb:
                AppendStoreVerb(output, write);
                break;
            default:
                AppendLease(output, write);
                break;
        }
    }

    // The classes this encoder writes. The read classes (0x81 to 0x8B) have forms of their own and
    // are written by KeyedRead, so a request that carries one is refused with the classes this body
    // can carry rather than framed with a class that form never had.
    private static void CheckClass(RingWrite write)
    {
        switch (write.Class)
        {
            case Constants.WriteClass.OpInsert:
            case Constants.WriteClass.OpUpdate:
            case Constants.WriteClass.OpUpsert:
            case Constants.WriteClass.OpDelete:
            case Constants.WriteClass.OpStoreVerb:
            case Constants.WriteClass.OpClaim:
            case Constants.WriteClass.OpAck:
            case Constants.WriteClass.OpRelease:
            case Constants.WriteClass.OpExtend:
                return;
            default:
                throw new KeyedException(
                    $"Write class {write.Class} is not a write class this encoder writes: 1 insert, 2 update, " +
                    "3 upsert, 4 delete, 5 store verb, 6 claim, 7 ack, 8 release and 9 extend. " +
                    "Fix: set Write.Class to one of those.");
        }
    }

    // The header every class carries: the versions the client holds and the id encoding it
    // resolved, then the class form. The read classes, the batch and the get-many frames write the
    // same header, so one method decides what a header is; the subject names the request a refusal
    // is about. Both members are checked before a header byte is written.
    internal static void AppendHeader(
        ArrayBufferWriter<byte> output,
        ulong bucketID,
        long declVersion,
        long schemaSeen,
        byte[] encID,
        string subject)
    {
        if (declVersion < 0 || schemaSeen < 0)
        {
            throw new KeyedException(
                $"{subject} carries a negative version (declaration {declVersion}, schema seen {schemaSeen}), " +
                "and versions count from 0. Fix: send the versions the declaration reply gave, or 0 before one has been read.");
        }

        if (encID.Length is 0 || encID.Length > Constants.Limit.MaxEncodedID)
        {
            throw new KeyedException(
                $"{subject} carries a document id encoding of {encID.Length} bytes and the wire takes 1 to " +
                $"{Constants.Limit.MaxEncodedID}. Fix: pass the id's EncodeComponent bytes, which are never empty.");
        }

        AppendUInt64(output, bucketID);
        AppendUInt64(output, (ulong)declVersion);
        AppendUInt64(output, (ulong)schemaSeen);

        // prevEnd is the last position of the previous epoch, and only the ordering node sets
        // it: a client body always carries 0:0, sixteen zero bytes.
        Append(output, stackalloc byte[16]);
        Append(output, encID);
    }

    // The id value is the document's own id as a typed value, and only a write that creates a
    // document carries one: an update, a delete and a store verb name the document by its encoding.
    private static void CheckIDValueBelongs(RingWrite write)
    {
        if (write.IDValue is null || write.Class is Constants.WriteClass.OpInsert or Constants.WriteClass.OpUpsert)
        {
            return;
        }

        throw new KeyedException(
            $"Write class {write.Class} carries no id value; only an insert (1) and an upsert (3) do, because the others " +
            "name the document by its encoded id. Fix: drop Write.IDValue.");
    }

    // A guard and a return mode belong to an update and a delete: they describe what the write
    // does to a document that may or may not be there.
    private static void CheckTrailerBelongs(RingWrite write)
    {
        bool guarded = write.Guard is { Count: > 0 };
        if (!guarded && write.Return == Constants.Trailer.ReturnMode.ReturnNone)
        {
            return;
        }

        if (write.Class is Constants.WriteClass.OpUpdate or Constants.WriteClass.OpDelete)
        {
            return;
        }

        throw new KeyedException(
            $"Write class {write.Class} takes no guard and no return mode; both belong to an update (2) and a delete (4). " +
            "Fix: drop Guard and Return, or write the change as an update.");
    }

    // Count, Lease and Until belong to one lease class each: a claim counts the messages it asks
    // for, an ack, a release and an extend name the lease a claim returned, and an extend alone
    // moves its deadline. A member on a class that does not use it has no bytes, so it is refused
    // rather than dropped from the body without a word.
    private static void CheckLeaseBelongs(RingWrite write)
    {
        switch (write.Class)
        {
            case Constants.WriteClass.OpClaim:
                if (write.Lease is not null || write.Until != 0)
                {
                    throw new KeyedException(
                        $"Write class {write.Class} is a claim and a claim carries a count, not a lease id or a deadline. " +
                        "Fix: drop Lease and Until; the claim's reply returns the lease id to name in a later ack, release or extend.");
                }

                return;
            case Constants.WriteClass.OpAck:
            case Constants.WriteClass.OpRelease:
                if (write.Count != 0 || write.Until != 0)
                {
                    throw new KeyedException(
                        $"Write class {write.Class} acts on a lease it names and carries no count or deadline. " +
                        "Fix: drop Count and Until; only a claim counts messages and only an extend moves a deadline.");
                }

                return;
            case Constants.WriteClass.OpExtend:
                if (write.Count != 0)
                {
                    throw new KeyedException(
                        $"Write class {write.Class} extends a lease it names and carries no count. " +
                        "Fix: drop Count; only a claim counts messages.");
                }

                return;
            default:
                if (write.Count != 0 || write.Lease is not null || write.Until != 0)
                {
                    throw new KeyedException(
                        $"Write class {write.Class} takes no count, lease id or deadline; those belong to the lease classes 6 to 9. " +
                        "Fix: drop Count, Lease and Until, or write the request as a claim, an ack, a release or an extend.");
                }

                return;
        }
    }

    // An insert and an upsert: the id as a typed value, then the fields by id, each a typed value.
    private static void AppendDocument(ArrayBufferWriter<byte> output, RingWrite write)
    {
        if (write.IDValue is null)
        {
            throw new KeyedException(
                $"Write class {write.Class} needs the id of the document and this one carries none. " +
                "Fix: set Write.IDValue to the id's type byte and its bytes.");
        }

        IReadOnlyList<RingFieldWrite> fields = write.Fields ?? [];
        CheckFieldCount(write, fields.Count);
        AppendUInt32(output, (uint)write.IDValue.Bytes.Length);
        Append(output, write.IDValue.Bytes);
        AppendUInt16(output, (ushort)fields.Count);

        var seen = new HashSet<int>();
        foreach (RingFieldWrite field in fields)
        {
            CheckFieldID(field);
            if (field.Operator != 0)
            {
                throw new KeyedException(
                    $"Field {field.FieldID} carries update operator {field.Operator} and write class {write.Class} applies whole values, " +
                    "not operators. Fix: drop Operator, or write the change as an update (2).");
            }

            CheckNoVerb(write, field);
            CheckNoArgument(write, field);
            if (field.Value is null)
            {
                throw new KeyedException(
                    $"Field {field.FieldID} of write class {write.Class} has no value. " +
                    "Fix: set Field.Value to the field's type byte and its bytes; an insert writes every field it names.");
            }

            TypedValue value = TypedValue.FromBytes(field.Value);
            CheckOneEntryPerField(seen, field);
            AppendUInt16(output, (ushort)field.FieldID);
            AppendUInt32(output, (uint)value.Bytes.Length);
            Append(output, value.Bytes);
        }
    }

    // An update: the fields by id, each an operator and the value the operator takes (none for an
    // unset), then the trailer byte and the guard when it carries one.
    private static void AppendUpdate(ArrayBufferWriter<byte> output, RingWrite write)
    {
        IReadOnlyList<RingFieldWrite> fields = write.Fields ?? [];
        CheckFieldCount(write, fields.Count);
        AppendUInt16(output, (ushort)fields.Count);

        var seen = new HashSet<int>();
        foreach (RingFieldWrite field in fields)
        {
            CheckFieldID(field);
            CheckNoVerb(write, field);
            CheckNoArgument(write, field);
            if (field.Operator is < Constants.UpdateOperator.UpdateSet or > Constants.UpdateOperator.UpdateRenameTo)
            {
                throw new KeyedException(
                    $"Field {field.FieldID} carries update operator {field.Operator} and an update takes 1 to 9: " +
                    "1 set, 2 unset, 3 inc, 4 mul, 5 push, 6 add to set, 7 min, 8 max, 9 rename to. " +
                    "Fix: set Field.Operator to one of those.");
            }

            ReadOnlySpan<byte> value = field.Value ?? default;
            if (field.Operator == Constants.UpdateOperator.UpdateRenameTo)
            {
                if (value.Length != 2)
                {
                    throw new KeyedException(
                        $"Field {field.FieldID} renames to a field id and the wire carries it in 2 bytes; {value.Length} were given. " +
                        "Fix: set Field.Value to a 2-byte big-endian field id, such as 0x00 0x02 for field 2.");
                }
            }
            else if (!value.IsEmpty)
            {
                value = TypedValue.FromBytes(value).Bytes;
            }
            else if (field.Operator != Constants.UpdateOperator.UpdateUnset)
            {
                throw new KeyedException(
                    $"Field {field.FieldID} carries update operator {field.Operator} and no value. " +
                    "Fix: set Field.Value to the value the operator takes, as a type byte and its bytes; only an unset (2) carries none.");
            }

            CheckOneEntryPerField(seen, field);
            AppendByte(output, (byte)field.Operator);
            AppendUInt16(output, (ushort)field.FieldID);
            AppendUInt32(output, (uint)value.Length);
            Append(output, value);
        }

        AppendTrailer(output, write);
    }

    // A lease class names one store field and the lease on it: a claim asks for elements, and an
    // ack, a release and an extend name the lease a claim returned. The clock the four carry and a
    // claim's nonce are the ordering owner's to stamp; a client writes zeros there, so a client
    // request carries no clock at all.
    private static void AppendLease(ArrayBufferWriter<byte> output, RingWrite write)
    {
        IReadOnlyList<RingFieldWrite> fields = write.Fields ?? [];
        if (fields.Count != 1)
        {
            throw new KeyedException(
                $"Write class {write.Class} names exactly one store field and this one names {fields.Count}. " +
                "Fix: send one field entry: the store's id and, per class, the count or the lease id.");
        }

        RingFieldWrite field = fields[0];
        CheckFieldID(field);
        if (field.Operator != 0 || field.Verb != 0 || field.Value is not null || field.Argument is not null)
        {
            throw new KeyedException(
                $"Field {field.FieldID} of write class {write.Class} carries an operator, a verb or a value, and a lease class " +
                "names the field id alone. Fix: send the field's id and put the count or the lease on Write.");
        }

        AppendUInt16(output, (ushort)field.FieldID);
        if (write.Class == Constants.WriteClass.OpClaim)
        {
            if (write.Count is < 0 or > ushort.MaxValue)
            {
                throw new KeyedException(
                    $"The claim asks for {write.Count} messages and the wire counts them in 2 bytes, so 0 to {ushort.MaxValue}. " +
                    "Fix: set Write.Count to the number of messages to lease, 1 or more.");
            }

            AppendUInt16(output, (ushort)write.Count);
            // The owner's clock and the nonce of the lease id a claim returns: 8 and 16 zero bytes.
            Append(output, stackalloc byte[8 + 16]);
            return;
        }

        byte[] lease = write.Lease ?? throw new KeyedException(
            $"Write class {write.Class} names the lease to act on and this one carries none. " +
            "Fix: set Write.Lease to the 16 bytes the 'lease' member of a claim's reply returned.");
        if (lease.Length != 16)
        {
            throw new KeyedException(
                $"Write class {write.Class} names a lease of {lease.Length} bytes and a lease id is 16. " +
                "Fix: set Write.Lease to the 16 bytes the 'lease' member of a claim's reply returned.");
        }

        if (write.Until < 0)
        {
            throw new KeyedException(
                $"The extend moves the lease to {write.Until} ms and a deadline counts forward from the epoch. " +
                "Fix: set Write.Until to a positive number of milliseconds.");
        }

        Append(output, lease);
        // The owner's clock: eight zero bytes from a client, because the ordering owner stamps it.
        Append(output, stackalloc byte[8]);
        if (write.Class == Constants.WriteClass.OpExtend)
        {
            AppendUInt64(output, (ulong)write.Until);
        }
    }

    // A store verb: one field id, the verb byte and the verb's BSON argument document, which a
    // pop may leave out. The owner checks the argument against the field's declaration; here it
    // is checked to be one document, so a caller's typo fails at the call and not at the owner.
    private static void AppendStoreVerb(ArrayBufferWriter<byte> output, RingWrite write)
    {
        IReadOnlyList<RingFieldWrite> fields = write.Fields ?? [];
        if (fields.Count != 1)
        {
            throw new KeyedException(
                $"Write class {write.Class} names exactly one store field and this one names {fields.Count}. " +
                "Fix: send one field entry: the store's id, its verb and the verb's argument.");
        }

        RingFieldWrite field = fields[0];
        CheckFieldID(field);
        if (field.Operator != 0)
        {
            throw new KeyedException(
                $"Field {field.FieldID} carries update operator {field.Operator} and a store verb takes a verb instead. " +
                "Fix: drop Operator and set Field.Verb.");
        }

        if (field.Verb is < Constants.Verb.VerbPush or > Constants.Verb.VerbPutMany)
        {
            throw new KeyedException(
                $"Field {field.FieldID} carries store verb {field.Verb}; the wire takes 1 to 7: 1 push, 2 pop, 3 take, " +
                "4 put, 5 inc, 6 push many and 7 put many. Fix: set Field.Verb to one of those.");
        }

        if (field.Value is not null)
        {
            throw new KeyedException(
                $"Field {field.FieldID} carries a typed value and a store verb carries its argument document instead, " +
                "which opens with its length word and not with a type byte. Fix: set Field.Argument in place of Field.Value.");
        }

        ReadOnlySpan<byte> argument = field.Argument ?? [];
        if (argument.Length > Constants.Limit.MaxVerbArgBytes)
        {
            throw new KeyedException(
                $"The argument of field {field.FieldID} is {argument.Length} bytes and the wire takes at most " +
                $"{Constants.Limit.MaxVerbArgBytes}. Fix: push fewer elements in one call.");
        }

        if (!argument.IsEmpty)
        {
            CheckArgument(field, argument);
        }

        AppendUInt16(output, (ushort)field.FieldID);
        AppendByte(output, (byte)field.Verb);
        AppendUInt32(output, (uint)argument.Length);
        Append(output, argument);
    }

    // The trailer every update and delete ends with: bit 0 says a guard follows, bits 1 and 2 hold
    // the return mode, and no other bit is written. The guard is the equalities the stored document
    // must still satisfy, by field id ascending, so the write applies to the document the caller
    // read and not to one another writer replaced.
    private static void AppendTrailer(ArrayBufferWriter<byte> output, RingWrite write)
    {
        if (write.Return is < Constants.Trailer.ReturnMode.ReturnNone or > Constants.Trailer.ReturnMode.ReturnBefore)
        {
            throw new KeyedException(
                $"Return mode {write.Return} is not one the wire carries: 0 none, 1 the document after the write, " +
                "2 the document before it. Fix: set Write.Return to one of those.");
        }

        if (write.Class == Constants.WriteClass.OpDelete && write.Return == Constants.Trailer.ReturnMode.ReturnAfter)
        {
            throw new KeyedException(
                "A delete cannot return the document after it is gone. " +
                "Fix: set Write.Return to 2 for the document as it was, or 0 for the acknowledgement alone.");
        }

        IReadOnlyList<RingGuardTerm> guard = write.Guard ?? [];
        if (guard.Count > Constants.Limit.MaxGuardTerms)
        {
            throw new KeyedException(
                $"The guard names {guard.Count} terms and the wire takes at most {Constants.Limit.MaxGuardTerms}. " +
                "Fix: guard on the fields that decide the write, not on every field of the document.");
        }

        byte trailer = (byte)(write.Return << Constants.Trailer.ReturnShift);
        if (guard.Count > 0)
        {
            trailer |= Constants.Trailer.GuardBit;
            AppendByte(output, trailer);
            AppendByte(output, (byte)guard.Count);
            int previous = 0;
            foreach (RingGuardTerm term in guard)
            {
                TypedValue value = CheckGuardTerm(term, previous);
                AppendUInt16(output, (ushort)term.FieldID);
                AppendUInt32(output, (uint)value.Bytes.Length);
                Append(output, value.Bytes);
                previous = term.FieldID;
            }

            return;
        }

        AppendByte(output, trailer);
    }

    // A guard term is one equality on one declared field, and the terms ascend by field id with no
    // repeats, so the owner reads them once through and two byte strings cannot name one guard.
    private static TypedValue CheckGuardTerm(RingGuardTerm term, int previous)
    {
        if (term.FieldID < 2)
        {
            throw new KeyedException(
                $"The guard names field id {term.FieldID} and ids 0 and 1 are reserved. " +
                "Fix: guard on a declared field, whose id starts at 2.");
        }

        if (term.FieldID <= previous)
        {
            throw new KeyedException(
                $"The guard names field id {term.FieldID} after field id {previous}. " +
                "Fix: order the guard terms by ascending field id with no repeats.");
        }

        return term.Value ?? throw new KeyedException(
            $"The guard term for field {term.FieldID} has no value. " +
            "Fix: set RingGuardTerm.Value to the value the stored field must equal, as a type byte and its bytes.");
    }

    private static void CheckArgument(RingFieldWrite field, ReadOnlySpan<byte> argument)
    {
        try
        {
            BsonReader.Read(argument);
        }
        catch (BsonProtocolException error)
        {
            throw new KeyedException(
                $"The argument of store verb {field.Verb} on field {field.FieldID} is not one BSON document: {error.Message} " +
                "Fix: build it with BsonWriter.Write, or leave Field.Argument null for a pop with no count.",
                error);
        }
    }

    private static void CheckNoVerb(RingWrite write, RingFieldWrite field)
    {
        if (field.Verb != 0)
        {
            throw new KeyedException(
                $"Field {field.FieldID} carries store verb {field.Verb} and write class {write.Class} carries none. " +
                "Fix: drop Verb, or write the verb as a store-verb write (5).");
        }
    }

    private static void CheckNoArgument(RingWrite write, RingFieldWrite field)
    {
        if (field.Argument is not null)
        {
            throw new KeyedException(
                $"Field {field.FieldID} carries a store verb's argument and write class {write.Class} carries none. " +
                "Fix: set Field.Value to the field's typed value, or write the verb as a store-verb write (5).");
        }
    }

    private static void CheckFieldCount(RingWrite write, int count)
    {
        if (count > ushort.MaxValue)
        {
            throw new KeyedException(
                $"Write class {write.Class} carries {count} fields and the wire counts them in 2 bytes, so at most {ushort.MaxValue}. " +
                "Fix: write the document in fewer fields.");
        }
    }

    private static void CheckFieldID(RingFieldWrite field)
    {
        if (field.FieldID is < 1 or > ushort.MaxValue)
        {
            throw new KeyedException(
                $"Field id {field.FieldID} is outside 1 to {ushort.MaxValue}; id 0 is never allocated. " +
                "Fix: send the field's id from the bucket's declaration.");
        }
    }

    private static void CheckOneEntryPerField(HashSet<int> seen, RingFieldWrite field)
    {
        if (!seen.Add(field.FieldID))
        {
            throw new KeyedException(
                $"Field id {field.FieldID} appears twice. " +
                "Fix: an operation carries one entry per field id, so combine the two into one.");
        }
    }

    internal static void AppendByte(ArrayBufferWriter<byte> output, byte value)
    {
        output.GetSpan(1)[0] = value;
        output.Advance(1);
    }

    internal static void AppendUInt16(ArrayBufferWriter<byte> output, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(output.GetSpan(2), value);
        output.Advance(2);
    }

    internal static void AppendUInt32(ArrayBufferWriter<byte> output, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(output.GetSpan(4), value);
        output.Advance(4);
    }

    internal static void AppendUInt64(ArrayBufferWriter<byte> output, ulong value)
    {
        BinaryPrimitives.WriteUInt64BigEndian(output.GetSpan(8), value);
        output.Advance(8);
    }

    internal static void Append(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(output.GetSpan(bytes.Length));
        output.Advance(bytes.Length);
    }
}

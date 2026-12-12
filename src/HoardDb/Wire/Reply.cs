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

using System.Buffers.Binary;
using System.Globalization;
using HoardDb.Bson;

namespace HoardDb.Wire;

/// <summary>A reply the codec will not read, with the fix in the message.</summary>
public sealed class ReplyException : Exception
{
    /// <summary>Creates the refusal with the explanation <paramref name="message"/>.</summary>
    public ReplyException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal with the explanation <paramref name="message"/> and its cause.</summary>
    public ReplyException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>The record position a reply names: the epoch, then the sequence inside it.</summary>
public readonly record struct ReplyPosition(ulong Epoch, ulong Seq)
{
    /// <summary>The wire's plain decimal form, <c>epoch:seq</c>, with no leading zero.</summary>
    public override string ToString() => $"{Epoch.ToString(CultureInfo.InvariantCulture)}:{Seq.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>One operation's answer inside a batch reply: a reply or an error, exactly one.</summary>
public sealed class ReplyAnswer
{
    /// <summary>Creates the answer that carries <paramref name="reply"/>.</summary>
    public ReplyAnswer(Reply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        Reply = reply;
    }

    /// <summary>Creates the answer that carries <paramref name="error"/>.</summary>
    public ReplyAnswer(ErrorFrame error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    /// <summary>The operation's reply, or null when the operation was refused.</summary>
    public Reply? Reply { get; }

    /// <summary>The operation's refusal, or null when it was answered.</summary>
    public ErrorFrame? Error { get; }
}

/// <summary>
/// The RING_REPLY document: the success answer to every ring request, and the answers of
/// RING_TOPOLOGY and RING_ADMIN in the same shape.
/// </summary>
/// <remarks>
/// The decode is strict about the layout and lenient about members it does not know: the members
/// ring-constants.json's <c>RingReplyDoc</c> table declares must be in the table's order and of its
/// types, a batch's answers must be answers, and the document is accepted only if it writes back to
/// the bytes it came from. A member outside the table (an admin reply's own fields) is decoded and
/// written back unchanged; its typed accessors arrive with the admin verbs in phase 2.
/// </remarks>
public sealed class Reply
{
    private const string ReplyDocumentName = "RingReplyDoc";
    private const string AnswerDocumentName = "ringAnswer";
    private const int LeaseLength = 16;

    private static readonly DocumentSpec ReplySpec = WirePayload.SpecOf(ReplyDocumentName);
    private static readonly DocumentSpec AnswerSpec = WirePayload.SpecOf(AnswerDocumentName);

    private readonly BsonDocument payload;
    private IReadOnlyList<ReplyAnswer>? answers;

    private Reply(BsonDocument payload)
    {
        this.payload = payload;
    }

    /// <summary>The whole decoded document, in the wire's member order.</summary>
    public BsonDocument Payload => payload;

    /// <summary>The write outcome word, absent on a read.</summary>
    public string? WriteOutcome => Text("write_outcome");

    /// <summary>How many copies confirmed the write, absent when the server did not say.</summary>
    public int? CopiesConfirmed => Int32("copies_confirmed");

    /// <summary>The node id that ordered the write.</summary>
    public string? ServedBy => Text("served_by");

    /// <summary>The position the write took, as epoch:seq.</summary>
    public ReplyPosition? Position => payload.TryGetValue("position", out BsonValue? value)
        ? WirePayload.PositionOf(value.AsString())
        : null;

    /// <summary>The <c>_id_</c> value the insert used.</summary>
    public BsonValue? Id => Member("id");

    /// <summary>Whether a pop, take, get or peek found an element or document.</summary>
    public bool? Found => payload.TryGetValue("found", out BsonValue? value) ? value.AsBoolean() : null;

    /// <summary>The popped, taken, peeked or claimed elements.</summary>
    public IReadOnlyList<byte[]> Elements => Binaries("elements");

    /// <summary>The element keys or entry ids, parallel to <see cref="Elements"/>.</summary>
    public IReadOnlyList<string> Keys => payload.TryGetValue("keys", out BsonValue? value)
        ? [.. value.AsArray().Select(item => item.AsString())]
        : [];

    /// <summary>The heap priorities, parallel to <see cref="Keys"/>.</summary>
    public IReadOnlyList<long> Priorities => payload.TryGetValue("priorities", out BsonValue? value)
        ? [.. value.AsArray().Select(item => item.AsInt64())]
        : [];

    /// <summary>The nearest scores, parallel to <see cref="Elements"/>.</summary>
    public IReadOnlyList<double> Scores => payload.TryGetValue("scores", out BsonValue? value)
        ? [.. value.AsArray().Select(item => item.AsDouble())]
        : [];

    /// <summary>The nearest's count of elements scored.</summary>
    public int? Scanned => Int32("scanned");

    /// <summary>The nearest's count of elements without the vector field.</summary>
    public int? Skipped => Int32("skipped");

    /// <summary>The list page's records, concatenated: each [slot:2 BE][uvarint idlen][encID][uvarint bodylen][body].</summary>
    public byte[]? Entries => Binary("entries");

    /// <summary>The 16-byte lease id of a claim.</summary>
    public byte[]? Lease => Binary("lease");

    /// <summary>A store count's number of elements.</summary>
    public long? Count => payload.TryGetValue("count", out BsonValue? value) ? value.AsInt64() : null;

    /// <summary>Whether another page of a store list exists.</summary>
    public bool More => payload.TryGetValue("more", out BsonValue? value) && value.AsBoolean();

    /// <summary>The store list resume point.</summary>
    public byte[]? Cursor => Binary("cursor");

    /// <summary>Whether the answer came from the dedupe window.</summary>
    public bool Deduped => payload.TryGetValue("deduped", out BsonValue? value) && value.AsBoolean();

    /// <summary>Why a write was not applied; the guard reason today.</summary>
    public string? Reason => Text("reason");

    /// <summary>The declared name of the first guarded field that differed.</summary>
    public string? GuardField => Text("guard_field");

    /// <summary>The document as applied, returned or refused, as BSON bytes.</summary>
    public byte[]? Document => Binary("document");

    /// <summary>A deduped retry whose recorded document was too large to repeat; the caller runs a get.</summary>
    public bool DocumentTruncated => payload.TryGetValue("document_truncated", out BsonValue? value) && value.AsBoolean();

    /// <summary>The node's epoch, so a driver can see its view is stale.</summary>
    public long? Epoch => payload.TryGetValue("epoch", out BsonValue? value) ? value.AsInt64() : null;

    /// <summary>The node's state sequence, so a driver can see its view is stale.</summary>
    public long? StateSeq => payload.TryGetValue("state_seq", out BsonValue? value) ? value.AsInt64() : null;

    /// <summary>The whole batch's outcome: ok or partial.</summary>
    public string? Outcome => Text("outcome");

    /// <summary>The batch answers, exactly one per operation, in request order.</summary>
    public IReadOnlyList<ReplyAnswer> Answers => answers ??= DecodeAnswers();

    /// <summary>The far documents an expanded read returned, each a whole BSON document.</summary>
    public IReadOnlyList<byte[]> Expanded => Binaries("expanded");

    /// <summary>How many expanded far documents a where excluded.</summary>
    public int? ExpandFiltered => Int32("expand_filtered");

    /// <summary>Which copy answered an expanded read: local or owner.</summary>
    public string? ServedFrom => Text("served_from");

    /// <summary>The BSON document an aggregate read answers with.</summary>
    public byte[]? Aggregate => Binary("aggregate");

    /// <summary>The opaque value of <paramref name="name"/>, or null when the member is absent.</summary>
    public BsonValue? Member(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return payload.TryGetValue(name, out BsonValue? value) ? value : null;
    }

    /// <summary>Reads a RING_REPLY payload.</summary>
    /// <exception cref="ReplyException">The payload is not a canonical reply; the message says which rule it broke and the fix.</exception>
    public static Reply Decode(ReadOnlySpan<byte> payload) => Decode(payload, nested: false);

    /// <summary>The payload's bytes, in the wire's member order.</summary>
    public byte[] Encode() => BsonWriter.Write(payload);

    private static Reply Decode(ReadOnlySpan<byte> bytes, bool nested)
    {
        BsonDocument document;
        try
        {
            document = BsonReader.Read(bytes);
        }
        catch (BsonProtocolException error)
        {
            throw new ReplyException($"A ring reply is not a BSON document: {error.Message}", error);
        }

        string? problem = WirePayload.Problem(document, ReplySpec, allowExtra: true);
        if (problem is not null)
        {
            throw new ReplyException(problem);
        }

        var reply = new Reply(document);
        reply.Validate(nested);

        byte[] again = BsonWriter.Write(document);
        if (!again.AsSpan().SequenceEqual(bytes))
        {
            throw new ReplyException(
                "A ring reply does not have the canonical layout: its members are out of order, one is repeated, or one is written " +
                "where the wire leaves it out. Fix: write the members in ring-constants.json's RingReplyDoc order, each once, and " +
                "leave an absent member out rather than sending its zero.");
        }

        return reply;
    }

    // Every member the row can carry is read once here, so a wrong shape is refused at the decode
    // rather than at the caller that first touches the member.
    private void Validate(bool nested)
    {
        if (WriteOutcome is not null && WriteOutcome is not (
                Constants.Word.WriteOutcome.OutcomeApplied
                or Constants.Word.WriteOutcome.OutcomeAppliedDegraded
                or Constants.Word.WriteOutcome.OutcomeNotApplied
                or Constants.Word.WriteOutcome.OutcomeUnknown))
        {
            throw new ReplyException(
                $"write_outcome \"{WriteOutcome}\" is not applied, applied_degraded, not_applied or unknown. " +
                "Fix: send one of those four words, or leave the member out on a read.");
        }

        if (WriteOutcome == Constants.Word.WriteOutcome.OutcomeNotApplied)
        {
            if (Reason is null)
            {
                throw new ReplyException(
                    "write_outcome not_applied carries no reason. Fix: send reason \"guard\" with it, because a guard that did not " +
                    "hold is a successful reply with no position.");
            }

            if (Position is not null || CopiesConfirmed is not null)
            {
                throw new ReplyException(
                    "write_outcome not_applied carries a position or copies_confirmed. Fix: send neither, because the owner refused " +
                    "the write and took no position.");
            }
        }
        else if (Reason is not null)
        {
            throw new ReplyException(
                $"reason \"{Reason}\" is set on a reply with write_outcome {WriteOutcome ?? "(absent)"}. Fix: send reason only with " +
                "write_outcome not_applied, where the reply returns the refused write's document instead of a position.");
        }

        if (GuardField is not null && Reason is null)
        {
            throw new ReplyException(
                $"guard_field \"{GuardField}\" is set with no reason. Fix: send guard_field only with reason, naming the first " +
                "guarded field that differed.");
        }

        if (Document is not null)
        {
            if (WriteOutcome is null)
            {
                throw new ReplyException(
                    "the document member is set on a reply with no write_outcome. Fix: send a document only on an applied, " +
                    "applied_degraded, not_applied or unknown reply.");
            }

            ReadWholeDocument(Document, "document");
        }

        if (DocumentTruncated && (!Deduped || Document is not null))
        {
            throw new ReplyException(
                "document_truncated is set with a document or without deduped. Fix: send document_truncated only on a deduped " +
                "retry whose recorded document was too large to repeat, and then no document.");
        }

        NonNegative(CopiesConfirmed, "copies_confirmed");
        NonNegative(Count, "count");
        NonNegative(Epoch, "epoch");
        NonNegative(StateSeq, "state_seq");
        NonNegative(Scanned, "scanned");
        NonNegative(Skipped, "skipped");
        NonNegative(ExpandFiltered, "expand_filtered");

        if (Lease is { } lease && lease.Length != LeaseLength)
        {
            throw new ReplyException(
                $"lease is {lease.Length} bytes and a lease id is {LeaseLength}: [deadline:8][nonce:8]. Fix: send the 16 bytes of " +
                "the lease the claim returned.");
        }

        if (Cursor is { } cursor && cursor.Length > Constants.Limit.MaxAfter)
        {
            throw new ReplyException(
                $"cursor is {cursor.Length} bytes and a store list resume point is at most {Constants.Limit.MaxAfter}. " +
                "Fix: page smaller, so the resume point fits.");
        }

        CheckParallel(Keys.Count, Elements.Count, "keys", "elements");
        CheckParallel(Priorities.Count, Keys.Count, "priorities", "keys");
        CheckParallel(Scores.Count, Elements.Count, "scores", "elements");
        foreach (string key in Keys)
        {
            if (key.Length < 1 || key.Length > Constants.Limit.MaxVerbKeyBytes)
            {
                throw new ReplyException(
                    $"An element key is {key.Length} bytes and a key is 1 to {Constants.Limit.MaxVerbKeyBytes}. Fix: read the answer " +
                    "as the server wrote it, and report the request id if it repeats.");
            }
        }

        if ((Scanned is null) != (Skipped is null))
        {
            throw new ReplyException(
                "scanned and skipped do not go together. Fix: a nearest reply sends both counts or neither.");
        }

        if (Scores.Count > 0 && Scanned is null)
        {
            throw new ReplyException(
                "scores are set without scanned and skipped. Fix: a nearest reply sends the two counts with its scores.");
        }

        foreach (byte[] document in Expanded)
        {
            ReadWholeDocument(document, "expanded");
        }

        if (Aggregate is { } aggregate)
        {
            ReadWholeDocument(aggregate, "aggregate");
        }

        if (ServedFrom is not null && ServedFrom is not ("local" or "owner"))
        {
            throw new ReplyException(
                $"served_from is \"{ServedFrom}\" and an expanded read is served by the local copy or the owner. Fix: send \"local\", " +
                "\"owner\" or leave it out.");
        }

        CheckBatch(nested);
    }

    // A batch reply carries answers, its outcome and its epoch/state_seq, and nothing else: a lone
    // reply inside it would be a second spelling of the same answer, and a batch inside a batch does
    // not nest.
    private void CheckBatch(bool nested)
    {
        // Refused before the answers are decoded: a batch nested in a batch must not be followed
        // down, or a payload of a thousand nested answers would recurse a thousand deep.
        if (nested && (payload.ContainsKey("answers") || Outcome is not null))
        {
            throw new ReplyException(
                "an answer of a batch reply is itself a batch reply. Fix: a batch does not nest; send the operations as one batch.");
        }

        IReadOnlyList<ReplyAnswer> batch = Answers;
        if (batch.Count == 0)
        {
            if (Outcome is not null)
            {
                throw new ReplyException(
                    $"outcome \"{Outcome}\" is set on a reply with no answers. Fix: send outcome only on a RING_BATCH reply, with " +
                    $"its 1 to {Constants.Limit.MaxBatchOps} answers.");
            }

            return;
        }

        if (nested)
        {
            throw new ReplyException(
                "an answer of a batch reply is itself a batch reply. Fix: a batch does not nest; send the operations as one batch.");
        }

        if (nested)
        {
            throw new ReplyException(
                "an answer of a batch reply is itself a batch reply. Fix: a batch does not nest; send the operations as one batch.");
        }

        if (batch.Count > Constants.Limit.MaxBatchOps)
        {
            throw new ReplyException(
                $"a batch reply carries {batch.Count} answers and at most {Constants.Limit.MaxBatchOps} fit. Fix: send fewer " +
                "operations in the batch.");
        }

        int refused = batch.Count(answer => answer.Error is not null);
        string expected = refused == 0 ? "ok" : "partial";
        if (Outcome != expected)
        {
            throw new ReplyException(
                $"a batch reply with {batch.Count} answers, {refused} of them errors, has outcome \"{Outcome ?? "(absent)"}\" and " +
                $"the wire writes \"{expected}\". Fix: send outcome \"{expected}\", or check that each answer is the one the " +
                "operation would have had alone.");
        }

        foreach (string name in payload.Select(member => member.Key))
        {
            if (name is not ("outcome" or "answers" or "epoch" or "state_seq"))
            {
                throw new ReplyException(
                    $"a batch reply carries the member \"{name}\" beside answers, epoch and state_seq. Fix: a batch reply carries " +
                    "only those four members; the operations' replies ride inside the answers.");
            }
        }
    }

    private IReadOnlyList<ReplyAnswer> DecodeAnswers()
    {
        if (!payload.TryGetValue("answers", out BsonValue? value))
        {
            return [];
        }

        var decoded = new List<ReplyAnswer>(value.AsArray().Count);
        foreach (BsonValue item in value.AsArray())
        {
            BsonDocument answer = item.AsDocument();
            string? problem = WirePayload.Problem(answer, AnswerSpec, allowExtra: false);
            if (problem is not null)
            {
                throw new ReplyException(problem);
            }

            bool hasReply = answer.ContainsKey("reply");
            bool hasError = answer.ContainsKey("error");
            if (hasReply == hasError)
            {
                throw new ReplyException(
                    "An answer of a batch reply carries a reply or an error, exactly one. Fix: write \"reply\" with the answer's " +
                    "RING_REPLY payload, or \"error\" with its ERROR payload, and never both.");
            }

            if (hasReply)
            {
                decoded.Add(new ReplyAnswer(Decode(WirePayload.BinaryOf(answer["reply"]), nested: true)));
            }
            else
            {
                decoded.Add(new ReplyAnswer(ErrorFrame.Decode(WirePayload.BinaryOf(answer["error"]))));
            }
        }

        return decoded;
    }

    private string? Text(string name) => payload.TryGetValue(name, out BsonValue? value) ? value.AsString() : null;

    private int? Int32(string name) => payload.TryGetValue(name, out BsonValue? value) ? value.AsInt32() : null;

    private byte[]? Binary(string name) => payload.TryGetValue(name, out BsonValue? value) ? WirePayload.BinaryOf(value) : null;

    private IReadOnlyList<byte[]> Binaries(string name) => payload.TryGetValue(name, out BsonValue? value)
        ? [.. value.AsArray().Select(WirePayload.BinaryOf)]
        : [];

    private static void NonNegative(long? number, string name)
    {
        if (number < 0)
        {
            throw new ReplyException($"{name} is {number} and a count is 0 or more. Fix: send the count the node holds, not a negative.");
        }
    }

    private static void CheckParallel(int count, int other, string name, string otherName)
    {
        if (other > 0 && count > 0 && count != other)
        {
            throw new ReplyException(
                $"{name} has {count} entries and {otherName} has {other}. Fix: send one {name.TrimEnd('s')} per element of " +
                $"{otherName}, or leave {name} out.");
        }
    }

    private static void ReadWholeDocument(byte[] bytes, string name)
    {
        try
        {
            _ = BsonReader.Read(bytes);
        }
        catch (BsonProtocolException error)
        {
            throw new ReplyException($"the {name} member is not a BSON document: {error.Message}", error);
        }
    }
}

/// <summary>The CLUSTER_PROBE_REPLY payload: the node-to-node envelope, then the probe answer.</summary>
/// <remarks>
/// A control message is not scoped to a slot or a database, so the envelope's slot and database id are
/// zero and only the two defined flag bits may be set (transport/control.go). The reply echoes the
/// probe's nonce, adds the member state byte and the state sequence the node has applied.
/// </remarks>
public sealed class ClusterProbeReply
{
    /// <summary>The length of the envelope that opens every node-to-node payload.</summary>
    public const int EnvelopeSize = 30;

    /// <summary>The envelope version byte every node-to-node payload carries.</summary>
    public const byte EnvelopeVersion = 0x02;

    /// <summary>The control kind of a probe reply.</summary>
    public const byte ProbeReplyKind = 0x0A;

    /// <summary>The length of the body: the nonce, the member state byte, the applied state sequence.</summary>
    public const int BodyLength = 17;

    private const ushort FlagMask = 0b11;

    /// <summary>The envelope's version byte.</summary>
    public byte Version { get; private init; }

    /// <summary>The envelope's kind byte.</summary>
    public byte Kind { get; private init; }

    /// <summary>The sender's epoch.</summary>
    public ulong Epoch { get; private init; }

    /// <summary>The sender's state sequence.</summary>
    public ulong StateSeq { get; private init; }

    /// <summary>The envelope's flag bits; only ack-requested and last-of-chunk are defined.</summary>
    public ushort Flags { get; private init; }

    /// <summary>The envelope's slot; a control message is not slot scoped, so it is 0.</summary>
    public ushort Slot { get; private init; }

    /// <summary>The envelope's database id; a control message is not database scoped, so it is 0.</summary>
    public ulong DatabaseId { get; private init; }

    /// <summary>The nonce the probe sent, echoed back.</summary>
    public ulong Nonce { get; private init; }

    /// <summary>The member state byte of conventions section 14.</summary>
    public byte State { get; private init; }

    /// <summary>The state sequence the node has applied.</summary>
    public ulong AppliedStateSeq { get; private init; }

    /// <summary>Reads a CLUSTER_PROBE_REPLY payload.</summary>
    /// <exception cref="ReplyException">The payload is not the envelope and its 17-byte body; the message says which rule it broke.</exception>
    public static ClusterProbeReply Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != EnvelopeSize + BodyLength)
        {
            throw new ReplyException(
                $"A cluster probe reply is {EnvelopeSize + BodyLength} bytes: the {EnvelopeSize}-byte envelope and the {BodyLength}-byte " +
                $"body. This one is {payload.Length}. Fix: decode it as a control message, not as a frame body alone.");
        }

        var reply = new ClusterProbeReply
        {
            Version = payload[0],
            Kind = payload[1],
            Epoch = BinaryPrimitives.ReadUInt64BigEndian(payload[2..10]),
            StateSeq = BinaryPrimitives.ReadUInt64BigEndian(payload[10..18]),
            Flags = BinaryPrimitives.ReadUInt16BigEndian(payload[18..20]),
            Slot = BinaryPrimitives.ReadUInt16BigEndian(payload[20..22]),
            DatabaseId = BinaryPrimitives.ReadUInt64BigEndian(payload[22..30]),
            Nonce = BinaryPrimitives.ReadUInt64BigEndian(payload[30..38]),
            State = payload[38],
            AppliedStateSeq = BinaryPrimitives.ReadUInt64BigEndian(payload[39..47]),
        };

        if (reply.Version != EnvelopeVersion)
        {
            throw new ReplyException(
                $"A cluster probe reply is envelope version {EnvelopeVersion} and this one is {reply.Version}. Fix: run the same " +
                "build on every node; nodes of different builds are never mixed.");
        }

        if (reply.Kind != ProbeReplyKind)
        {
            throw new ReplyException(
                $"A cluster probe reply is control kind 0x{ProbeReplyKind:x2} and this one is 0x{reply.Kind:x2}. Fix: check the " +
                "opcode before decoding the payload as a probe reply.");
        }

        if ((reply.Flags & ~FlagMask) != 0)
        {
            throw new ReplyException(
                $"A cluster probe reply sets flag bits 0x{(reply.Flags & ~FlagMask):x4}, and only the ack-requested and last-of-chunk " +
                "bits are defined. Fix: send zero, or the two defined bits.");
        }

        if (reply.Slot != 0 || reply.DatabaseId != 0)
        {
            throw new ReplyException(
                $"A control message is not slot or database scoped, yet slot {reply.Slot} and database {reply.DatabaseId} are set. " +
                "Fix: send 0 for both on a cluster probe reply.");
        }

        return reply;
    }

    /// <summary>The payload's bytes, big-endian.</summary>
    public byte[] Encode()
    {
        var payload = new byte[EnvelopeSize + BodyLength];
        payload[0] = Version;
        payload[1] = Kind;
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(2, 8), Epoch);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(10, 8), StateSeq);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(18, 2), Flags);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(20, 2), Slot);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(22, 8), DatabaseId);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(30, 8), Nonce);
        payload[38] = State;
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(39, 8), AppliedStateSeq);
        return payload;
    }
}

/// <summary>The shapes the wire's canonical documents are held to, shared by the reply and error decoders.</summary>
internal static class WirePayload
{
    /// <summary>The document table <paramref name="documentName"/> of ring-constants.json.</summary>
    /// <exception cref="InvalidOperationException">The constants have no table of that name.</exception>
    internal static DocumentSpec SpecOf(string documentName) =>
        Constants.Documents.FirstOrDefault(candidate => candidate.Name == documentName)
        ?? throw new InvalidOperationException(
            $"The ring constants have no document named \"{documentName}\". Fix: use a table ring-constants.json declares, or add " +
            "it to ring-constants.json and the D5 constants.");

    /// <summary>
    /// What is wrong with <paramref name="document"/> against <paramref name="spec"/>, or null when it
    /// fits: each declared member is of its type, the declared members are in the table's order, and,
    /// unless <paramref name="allowExtra"/> is set, no member is outside the table.
    /// </summary>
    internal static string? Problem(BsonDocument document, DocumentSpec spec, bool allowExtra)
    {
        int previous = -1;
        foreach (KeyValuePair<string, BsonValue> member in document)
        {
            int position = spec.Members.Select((candidate, index) => (candidate, index))
                .Where(entry => entry.candidate.Name == member.Key)
                .Select(entry => entry.index)
                .DefaultIfEmpty(-1)
                .First();
            if (position < 0)
            {
                if (allowExtra)
                {
                    continue;
                }

                return $"a {spec.Name} document carries the member \"{member.Key}\", which is not one of its fields. " +
                    "Fix: write only the members the table declares.";
            }

            if (position < previous)
            {
                return $"a {spec.Name} document does not have the canonical layout: \"{member.Key}\" is out of order. " +
                    $"Fix: write its members in the order {spec.Name} declares.";
            }

            previous = position;

            MemberSpec declared = spec.Members[position];
            string? problem = ValueProblem(member.Value, declared, $"the {spec.Name} member \"{member.Key}\"");
            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    /// <summary>The bytes of a binary value.</summary>
    /// <remarks>
    /// A <see cref="BsonValue"/> keeps its payload private, so the value is written back as a
    /// one-member document and the binary's bytes are taken from that form. The round trip is exact
    /// (the writer is the reader's own), so this is a read, not a re-encoding.
    /// </remarks>
    internal static byte[] BinaryOf(BsonValue value)
    {
        if (value.Type != BsonType.Binary)
        {
            throw new ReplyException($"A binary member is {value.Type}, not Binary. Fix: write the member's bytes with type 0x05.");
        }

        byte[] encoded = BsonWriter.Write(new BsonDocument { ["v"] = value });

        // [length:4][0x05]['v'][0x00][length:4][subtype:1][bytes][0x00]
        const int at = 4 + 1 + 1 + 1;
        int length = BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(at, 4));
        return encoded.AsSpan(at + 5, length).ToArray();
    }

    /// <summary>Reads the <c>epoch:seq</c> text of a position, in plain decimal with no leading zero.</summary>
    /// <exception cref="ReplyException">The text is not one the wire writes.</exception>
    internal static ReplyPosition PositionOf(string text)
    {
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon != text.LastIndexOf(':')
            || !IsDecimal(text.AsSpan(0, colon)) || !IsDecimal(text.AsSpan(colon + 1)))
        {
            throw new ReplyException(
                $"position \"{text}\" is not epoch:seq in plain decimal, for example 41:98213. Fix: send the position the owner " +
                "answered the write with, as two whole numbers.");
        }

        ulong epoch = ulong.Parse(text.AsSpan(0, colon), CultureInfo.InvariantCulture);
        ulong seq = ulong.Parse(text.AsSpan(colon + 1), CultureInfo.InvariantCulture);
        if (epoch > long.MaxValue)
        {
            throw new ReplyException(
                $"position \"{text}\" has an epoch above the BSON int64 range. Fix: report the value; a node cannot reach it.");
        }

        var position = new ReplyPosition(epoch, seq);
        if (position.ToString() != text)
        {
            throw new ReplyException(
                $"position \"{text}\" is not in the plain decimal form the wire writes. Fix: write it as epoch:seq with no leading " +
                "zero, such as 41:98213.");
        }

        return position;
    }

    // An array's element may be a scalar or a document of its own table; the document is held to that
    // table strictly, because a nested member the table does not declare is not something a reply may
    // add.
    private static string? ValueProblem(BsonValue value, MemberSpec declared, string what)
    {
        if (declared.Type == "any")
        {
            return null;
        }

        BsonType expected = BsonTypeOf(declared.Type);
        if (value.Type != expected)
        {
            return $"{what} is {value.Type} and the wire writes {declared.Type}. Fix: read it as the type ring-constants.json " +
                "declares, and write it back the same way.";
        }

        if (value.Type != BsonType.Array)
        {
            return null;
        }

        if (declared.Element is null)
        {
            return $"{what} is an array and the table declares no element type. Fix: declare the element type in ring-constants.json.";
        }

        int index = 0;
        foreach (BsonValue item in value.AsArray())
        {
            string element = $"{what}[{index}]";
            if (declared.Element == "document")
            {
                if (item.Type != BsonType.Document)
                {
                    return $"{element} is {item.Type} and the wire writes a document. Fix: write each element as a document.";
                }

                if (declared.ElementDocument is null)
                {
                    return $"{what} is an array of documents and the table names no document for them. Fix: name it in ring-constants.json.";
                }

                string? problem = Problem(item.AsDocument(), SpecOf(declared.ElementDocument), allowExtra: false);
                if (problem is not null)
                {
                    return problem;
                }
            }
            else
            {
                BsonType elementType = BsonTypeOf(declared.Element);
                if (item.Type != elementType)
                {
                    return $"{element} is {item.Type} and the wire writes {declared.Element}. Fix: write one {declared.Element} per element.";
                }
            }

            index++;
        }

        return null;
    }

    private static BsonType BsonTypeOf(string word) => word switch
    {
        "any" => BsonType.Null,
        "string" => BsonType.String,
        "bool" => BsonType.Boolean,
        "int32" => BsonType.Int32,
        "int64" => BsonType.Int64,
        "double" => BsonType.Double,
        "binary" => BsonType.Binary,
        "array" => BsonType.Array,
        "document" => BsonType.Document,
        _ => throw new InvalidOperationException(
            $"ring-constants.json names the type \"{word}\", which this reader does not know. Fix: add it to BsonTypeOf, with the " +
            "BSON type it stands for."),
    };

    private static bool IsDecimal(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}

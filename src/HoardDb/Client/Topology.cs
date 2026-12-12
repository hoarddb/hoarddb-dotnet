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
using HoardDb.Ring;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// The cluster view a ring node answers a topology request with: the ranked members and where each is
/// dialled, the ranking of every slot, and the replication factor of each database the session may see.
/// The view is immutable; the router asks again when it needs a newer one.
/// </summary>
internal sealed class Topology
{
    private const byte StateActive = 2;
    private const byte StateDown = 3;
    private const byte StateLeaving = 4;
    private const int MinMemberBytes = 6;

    private readonly SlotTable table;
    private readonly Dictionary<string, int> replicationFactors;

    private Topology(
        long epoch, long stateSeq, IReadOnlyList<RingMember> members, IReadOnlyDictionary<string, string> addresses,
        SlotTable table, Dictionary<string, int> replicationFactors)
    {
        Epoch = epoch;
        StateSeq = stateSeq;
        Members = members;
        Addresses = addresses;
        this.table = table;
        this.replicationFactors = replicationFactors;
    }

    /// <summary>The epoch of the view.</summary>
    internal long Epoch { get; }

    /// <summary>The state sequence of the view.</summary>
    internal long StateSeq { get; }

    /// <summary>The ranked data members, sorted by id.</summary>
    internal IReadOnlyList<RingMember> Members { get; }

    /// <summary>The address each member published for drivers, by member id; empty when it published none.</summary>
    internal IReadOnlyDictionary<string, string> Addresses { get; }

    /// <summary>The request that asks for the whole view: epoch and state sequence both zero.</summary>
    internal static byte[] WholeViewRequest() =>
        BsonWriter.Write(new BsonDocument { ["epoch"] = 0L, ["state_seq"] = 0L });

    /// <summary>The copy set of <paramref name="slot"/> in <paramref name="database"/>, best first with down members included; empty when the database is not in the view.</summary>
    internal IReadOnlyList<RingMember> Copies(string database, int slot) =>
        replicationFactors.TryGetValue(database, out int factor) ? table.Copies(slot, factor) : [];

    /// <summary>Reads the payload of a topology reply that carries a view.</summary>
    /// <exception cref="HoardDbException">The payload is not a topology reply this driver can use; the message names the part and the fix.</exception>
    internal static Topology Decode(ReadOnlySpan<byte> payload)
    {
        try
        {
            BsonDocument reply = BsonReader.Read(payload);
            if (reply.TryGetValue("unchanged", out BsonValue? unchanged) && unchanged.AsBoolean())
            {
                throw new HoardDbException(
                    "The node answered a request for the whole topology with 'unchanged'. Fix: report this reply, with the version of the node, to the node's operator.");
            }

            long epoch = Number(reply["epoch"]);
            long stateSeq = Number(reply["state_seq"]);
            (List<RingMember> members, Dictionary<string, string> addresses) = ReadMembers(reply["members"].AsBinaryBytes());
            int[] ranks = ReadTable(reply["table"].AsBinaryBytes(), members.Count);
            var factors = new Dictionary<string, int>(StringComparer.Ordinal);
            if (reply.TryGetValue("databases", out BsonValue? databases))
            {
                foreach (BsonValue row in databases.AsArray())
                {
                    BsonDocument database = row.AsDocument();
                    factors[database["name"].AsString()] = checked((int)Number(database["rf"]));
                }
            }

            return new Topology(epoch, stateSeq, members, addresses, new SlotTable(members, ranks), factors);
        }
        catch (Exception error) when (error is BsonProtocolException or UvarintException or KeyNotFoundException
            or InvalidOperationException or ArgumentException or OverflowException or FormatException)
        {
            throw new HoardDbException(
                $"The node's topology reply cannot be read ({error.Message}). Fix: check that the node and the driver speak the same protocol version.", error);
        }
    }

    private static long Number(BsonValue value) => value.Type switch
    {
        BsonType.Int32 => value.AsInt32(),
        BsonType.Int64 => value.AsInt64(),
        _ => throw new FormatException($"a number was expected, and the value is {value.Type}"),
    };

    private static (List<RingMember> Members, Dictionary<string, string> Addresses) ReadMembers(byte[] blob)
    {
        int position = 0;
        ulong count = Uvarint.Read(blob.AsSpan(position), out int used);
        position += used;
        if (count > ushort.MaxValue || count > (ulong)(blob.Length - position) / MinMemberBytes)
        {
            throw new FormatException($"{count} members are claimed and {blob.Length - position} bytes follow");
        }

        var members = new List<RingMember>((int)count);
        var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
        for (ulong index = 0; index < count; index++)
        {
            if (blob.Length - position < 2)
            {
                throw new FormatException($"member {index} is cut short");
            }

            RingMemberState state = blob[position] switch
            {
                StateActive => RingMemberState.Active,
                StateDown => RingMemberState.Down,
                StateLeaving => RingMemberState.Leaving,
                _ => throw new FormatException($"member {index} has state byte {blob[position]}; a members list holds only 2, 3 and 4"),
            };
            position += 2; // the state byte and the flags byte
            string id = ReadText(blob, ref position);
            _ = ReadText(blob, ref position); // the data address is the internode listener, which no driver dials
            string clientAddress = ReadText(blob, ref position);
            if (id.Length == 0 || (members.Count > 0 && string.CompareOrdinal(members[^1].Id, id) >= 0))
            {
                throw new FormatException($"member {index} has id \"{id}\"; members are listed once each, sorted by id");
            }

            members.Add(new RingMember(id, state));
            addresses[id] = clientAddress;
        }

        if (position != blob.Length)
        {
            throw new FormatException($"{blob.Length - position} bytes follow the last member");
        }

        return (members, addresses);
    }

    private static string ReadText(byte[] blob, ref int position)
    {
        ulong length = Uvarint.Read(blob.AsSpan(position), out int used);
        position += used;
        if (length > (ulong)(blob.Length - position))
        {
            throw new FormatException("a text is longer than the bytes that follow");
        }

        string text = System.Text.Encoding.UTF8.GetString(blob, position, (int)length);
        position += (int)length;
        return text;
    }

    private static int[] ReadTable(byte[] blob, int memberCount)
    {
        var ranks = new int[Slot.Count * memberCount];
        var listed = new bool[memberCount];
        int position = 0;
        for (int slot = 0; slot < Slot.Count; slot++)
        {
            ulong listing = Uvarint.Read(blob.AsSpan(position), out int used);
            position += used;
            if (listing != (ulong)memberCount)
            {
                throw new FormatException($"slot {slot} lists {listing} names and the reply ranks {memberCount} members");
            }

            Array.Clear(listed);
            for (int place = 0; place < memberCount; place++)
            {
                ulong index = Uvarint.Read(blob.AsSpan(position), out used);
                position += used;
                if (index >= (ulong)memberCount || listed[index])
                {
                    throw new FormatException($"slot {slot} names rank index {index}, which is not below {memberCount} or is named twice");
                }

                listed[index] = true;
                ranks[(slot * memberCount) + place] = (int)index;
            }
        }

        if (position != blob.Length)
        {
            throw new FormatException($"{blob.Length - position} bytes follow the last slot of the table");
        }

        return ranks;
    }
}

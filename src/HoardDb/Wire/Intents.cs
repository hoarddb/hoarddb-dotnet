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
using System.Text;

namespace HoardDb.Wire;

/// <summary>
/// The refusals the wire makes of a request a typed caller can build. Each check states one rule of
/// ring-inputs.json's <c>intents</c>, in the text the node's own refusal uses, so the caller learns
/// the rule before the request is framed and never spends a round trip on it. Every encoder runs its
/// check first: a request holding one of these forms writes no byte.
/// </summary>
public static class Intents
{
    /// <summary>The wire code every intent of the corpus is refused with: INVALID_ARGUMENT.</summary>
    public const int InvalidArgument = 4;

    private const string EmptyFields =
        "fields is empty. Send at least one field name such as [\"Name\"], or leave fields out to get every field";

    // The order the node's unknown-command refusal lists the commands in. ring-constants.json
    // carries the same words in another order (sync_database is eleventh there); the refusal is a
    // sentence a caller reads, so the sentence's order is what this table holds.
    private static readonly string[] AdminCommandsInRefusalOrder =
    [
        Constants.Word.AdminCommand.AdminCreateDatabase,
        Constants.Word.AdminCommand.AdminCreateBucket,
        Constants.Word.AdminCommand.AdminAlterBucket,
        Constants.Word.AdminCommand.AdminDropBucket,
        Constants.Word.AdminCommand.AdminDescribeBucket,
        Constants.Word.AdminCommand.AdminShowBuckets,
        Constants.Word.AdminCommand.AdminShowDatabases,
        Constants.Word.AdminCommand.AdminDescribeDatabase,
        Constants.Word.AdminCommand.AdminDescribeNode,
        Constants.Word.AdminCommand.AdminAlterDatabase,
        Constants.Word.AdminCommand.AdminSeedingStatus,
        Constants.Word.AdminCommand.AdminSeedingRetry,
        Constants.Word.AdminCommand.AdminSeedingForget,
        Constants.Word.AdminCommand.AdminUpgradeStatus,
        Constants.Word.AdminCommand.AdminFinalize,
        Constants.Word.AdminCommand.AdminJoin,
        Constants.Word.AdminCommand.AdminPromote,
        Constants.Word.AdminCommand.AdminLeave,
        Constants.Word.AdminCommand.AdminRemoveNode,
        Constants.Word.AdminCommand.AdminReplaceNode,
        Constants.Word.AdminCommand.AdminCreateUser,
        Constants.Word.AdminCommand.AdminAlterUser,
        Constants.Word.AdminCommand.AdminDropUser,
        Constants.Word.AdminCommand.AdminGrantRole,
        Constants.Word.AdminCommand.AdminRevokeRole,
        Constants.Word.AdminCommand.AdminShowUsers,
        Constants.Word.AdminCommand.AdminDescribeUser,
        Constants.Word.AdminCommand.AdminSyncDatabase,
    ];

    /// <summary>Refuses a list this wire would refuse; returns when it is one the node takes.</summary>
    /// <exception cref="CanonicalException">The field list is present and empty, or names a field twice.</exception>
    public static void CheckList(RingListRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Fields is null)
        {
            return;
        }

        if (request.Fields.Count == 0)
        {
            throw new CanonicalException(EmptyFields);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in request.Fields)
        {
            if (!seen.Add(name))
            {
                throw new CanonicalException($"fields names \"{name}\" twice. Send each field name once");
            }
        }
    }

    /// <summary>Refuses an admin command this wire would refuse; returns when it is one the node takes.</summary>
    /// <exception cref="CanonicalException">The command is not an admin command, sets a member it does
    /// not take, or names none of the values it requires.</exception>
    public static void CheckAdmin(RingAdminRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string command = request.Cmd;

        if (!IsAdminCommand(command))
        {
            string list = string.Join(", ", AdminCommandsInRefusalOrder[..^1]);
            throw new CanonicalException(
                $"cmd \"{command}\" is not an admin command. Send one of {list} or {AdminCommandsInRefusalOrder[^1]}");
        }

        switch (command)
        {
            case Constants.Word.AdminCommand.AdminAlterBucket:
                if (request.Add is null || request.Drop is null)
                {
                    throw new CanonicalException(
                        "alter_bucket: add and drop are both required. Send add as an array of {name, type} and drop as an array " +
                        "of field names, either empty");
                }

                if (request.Add.Count == 0 && request.Drop.Count == 0 && !request.DropExpire && request.ExpireField is null)
                {
                    throw new CanonicalException(
                        "alter_bucket: add and drop are both empty, so there is nothing to change. Send a field to add as " +
                        "{name, type}, or the name of a field to drop, or expire_field or drop_expire to change the expiry");
                }

                break;

            case Constants.Word.AdminCommand.AdminSeedingStatus:
                if (request.Slot is not null && request.Database.Length == 0)
                {
                    throw new CanonicalException(
                        "seeding_status: a slot needs the database it belongs to, and this request names none. " +
                        "Send database with slot, or leave both out");
                }

                break;

            case Constants.Word.AdminCommand.AdminSeedingRetry:
            case Constants.Word.AdminCommand.AdminSeedingForget:
                if (request.Slot is not int slot)
                {
                    throw new CanonicalException(
                        $"{command} needs a slot, {Constants.ValueRules.SlotMin} to {Constants.ValueRules.SlotMax}, and this " +
                        "request has none. Run 'status seeding' to list the slots of this node, then send one of them");
                }

                if (slot < Constants.ValueRules.SlotMin || slot > Constants.ValueRules.SlotMax)
                {
                    throw new CanonicalException(
                        $"{command}: slot is {slot} and a slot is {Constants.ValueRules.SlotMin} to " +
                        $"{Constants.ValueRules.SlotMax}. Send a slot 'status seeding' lists");
                }

                break;

            case Constants.Word.AdminCommand.AdminJoin:
                CheckDataAddress(request.DataAddr);
                break;

            case Constants.Word.AdminCommand.AdminReplaceNode:
                if (request.Witness)
                {
                    throw new CanonicalException(
                        "replace_node takes no witness, which only join takes. Remove witness; a node is made a witness " +
                        "when it joins");
                }

                break;
        }

        if (request.Witness && command != Constants.Word.AdminCommand.AdminJoin)
        {
            throw new CanonicalException(
                $"{command} takes no witness, which only join takes. Remove witness; a node is made a witness when it joins");
        }

        CheckMembers(command, request);
    }

    /// <summary>Refuses a keyed read this wire would refuse; returns when it is one the node takes.</summary>
    /// <exception cref="KeyedException">The class byte is neither a write nor a read class, or a peek
    /// count is outside 1 to 100.</exception>
    public static void CheckRead(RingRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        int wireClass = read.Class;
        if (!IsWriteClass(wireClass) && !IsReadClass(wireClass))
        {
            throw new KeyedException(
                $"request class 0x{wireClass:x2} is neither a write (0x01 to 0x09) nor a read (0x81 to 0x84, 0x87 to 0x8B). " +
                "Nothing was done; send a class from one of those ranges");
        }

        if (wireClass == Constants.ReadClass.RingClassPeek && read.Limit is < 1 or > Constants.Limit.MaxPeek)
        {
            throw new KeyedException(
                $"read class 0x{wireClass:x2} asks for count {read.Limit} and it must be 1 to {Constants.Limit.MaxPeek}");
        }
    }

    /// <summary>Refuses a batch this wire would refuse; returns when it is one the node takes.</summary>
    /// <exception cref="KeyedException">The batch carries no operation, or one that is not a write class.</exception>
    public static void CheckBatch(RingBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<RingWrite> ops = request.Ops;
        if (ops.Count == 0)
        {
            throw new KeyedException(
                "a batch carries at least one operation and this one has none. Nothing was sent; send one to " +
                $"{Constants.Limit.MaxBatchOps} write operations, or use a RING_KEYED for a single read");
        }

        for (int index = 0; index < ops.Count; index++)
        {
            int wireClass = ops[index].Class;
            if (!IsWriteClass(wireClass))
            {
                throw new KeyedException(
                    $"operation {index} of the batch: operation class 0x{wireClass:x2} is not one of the nine write classes, " +
                    "0x01 (insert) to 0x09 (extend). Nothing was written; send one of those classes");
            }
        }
    }

    /// <summary>Refuses a get-many this wire would refuse; returns when it is one the node takes.</summary>
    /// <exception cref="KeyedException">A key asks for an expansion, which a get-many cannot carry.</exception>
    public static void CheckGetMany(RingGetManyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<RingRead> reads = request.Reads;
        for (int index = 0; index < reads.Count; index++)
        {
            if (reads[index].Options.Expand is { Count: > 0 })
            {
                throw new KeyedException(
                    $"key {index} of {reads.Count} asks for expand. A get-many does not expand; use GetExpanded for one " +
                    "document, or StoreListExpanded to read a page with the documents its keys name");
            }
        }
    }

    /// <summary>Whether <paramref name="wireClass"/> is one of the nine write classes.</summary>
    public static bool IsWriteClass(int wireClass) =>
        wireClass is >= Constants.WriteClass.OpInsert and <= Constants.WriteClass.OpExtend;

    /// <summary>Whether <paramref name="wireClass"/> is one of the eight read classes.</summary>
    public static bool IsReadClass(int wireClass) =>
        wireClass is Constants.ReadClass.RingClassGet
            or Constants.ReadClass.RingClassPeek
            or Constants.ReadClass.RingClassStoreList
            or Constants.ReadClass.RingClassStoreCount
            or Constants.ReadClass.RingClassLeaseGet
            or Constants.ReadClass.RingClassStoreGet
            or Constants.ReadClass.RingClassGetFields
            or Constants.ReadClass.RingClassNearest
            or Constants.ReadClass.RingClassAggregate;

    /// <summary>Whether <paramref name="command"/> is one of the admin commands of ring-constants.json.</summary>
    public static bool IsAdminCommand(string command) =>
        AdminCommandsInRefusalOrder.Contains(command, StringComparer.Ordinal);

    // A data address is host:port, and both are bounded by the wire. The refusal names the port as
    // the caller wrote it, because that is the byte the caller can see and correct.
    private static void CheckDataAddress(string address)
    {
        int length = Encoding.UTF8.GetByteCount(address);
        if (length == 0)
        {
            throw new CanonicalException(
                $"join: data_addr is 0 bytes and it is 1 to {Constants.Limit.MaxNodeText}. Send host:port, the address the " +
                "node serves the cluster on, for example node-b.example:4433");
        }

        if (length > Constants.Limit.MaxNodeText)
        {
            throw new CanonicalException(
                $"join: data_addr is {length} bytes and it is 1 to {Constants.Limit.MaxNodeText}. Send host:port, the address " +
                "the node serves the cluster on, for example node-b.example:4433");
        }

        int colon = address.LastIndexOf(':');
        string portText = colon < 0 ? string.Empty : address[(colon + 1)..];
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port < Constants.ValueRules.PortMin
            || port > Constants.ValueRules.PortMax)
        {
            throw new CanonicalException(
                $"join: data_addr \"{address}\" has port \"{portText}\" and a port is {Constants.ValueRules.PortMin} to " +
                $"{Constants.ValueRules.PortMax}. Send host:port, for example node-b.example:4433");
        }
    }

    // Each command takes the members of its document table and nothing else. A member the caller set
    // that the table does not carry would be dropped without a word, so it is refused by name here.
    private static void CheckMembers(string command, RingAdminRequest request)
    {
        if (Canonical.IsUserCommand(command))
        {
            return;
        }

        DocumentSpec table = Constants.Documents.First(spec => spec.Name == Canonical.AdminDocumentName(command));
        var declared = table.Members.Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
        foreach ((string member, bool isSet) in SetMembers(request))
        {
            if (isSet && !declared.Contains(member))
            {
                string takes = string.Join(" ", table.Members.Select(declaredMember => declaredMember.Name).Where(name => name != "cmd"));
                throw new CanonicalException(
                    $"{command} takes only {takes} and cmd, and this request also sets {member}. Remove {member}");
            }
        }
    }

    // Which members the request holds a value for, in the order a refusal names them. A member at
    // its type's zero is what the caller left out, exactly as the encoders read it.
    private static IEnumerable<(string Member, bool IsSet)> SetMembers(RingAdminRequest request)
    {
        yield return ("database", request.Database.Length > 0);
        yield return ("name", request.Name.Length > 0);
        yield return ("bucket", request.Bucket.Length > 0);
        yield return ("confirm", request.Confirm.Length > 0);
        yield return ("rf", request.Rf.HasValue);
        yield return ("storage", request.Storage.Length > 0);
        yield return ("durability", request.Durability.Length > 0);
        yield return ("fields", request.Fields is not null);
        yield return ("aggregates", request.Aggregates is not null);
        yield return ("add", request.Add is not null);
        yield return ("drop", request.Drop is not null);
        yield return ("expire_field", request.ExpireField is not null);
        yield return ("expire_paths", request.ExpirePaths is not null);
        yield return ("drop_expire", request.DropExpire);
        yield return ("slot", request.Slot.HasValue);
        yield return ("anyway", request.Anyway);
        yield return ("expect_bucket_id", request.ExpectBucketID != 0);
        yield return ("node_id", request.NodeID.Length > 0);
        yield return ("data_addr", request.DataAddr.Length > 0);
        yield return ("witness", request.Witness);
        yield return ("accept_loss", request.AcceptLoss);
        yield return ("key_id", request.KeyID is not null);
        yield return ("limit", request.Limit.HasValue);
        yield return ("cursor", request.Cursor is not null);
        yield return ("to", request.To.HasValue);
        yield return ("user", request.UserName.Length > 0);
        yield return ("expect_seq", request.ExpectSeq.HasValue);
        yield return ("expect_drop_seq", request.ExpectDropSeq.HasValue);
        yield return ("credential", request.Credential is not null);
        yield return ("enabled", request.Enabled.HasValue);
        yield return ("roles", request.Roles is not null);
        yield return ("grant", request.Grant is not null);
    }
}

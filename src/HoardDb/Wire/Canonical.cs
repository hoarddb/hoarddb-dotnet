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

namespace HoardDb.Wire;

/// <summary>One expansion of a list or a store read: a field whose values are ids of another bucket.</summary>
public sealed class RingExpandSpec
{
    /// <summary>The local scalar field, or null for a store field.</summary>
    public string? Field { get; set; }

    /// <summary>The database of the expanded bucket, or null for the request's own.</summary>
    public string? Database { get; set; }

    /// <summary>The expanded bucket, or null for the request's own.</summary>
    public string? Bucket { get; set; }

    /// <summary>The scalar fields of the expanded documents, or null for every field.</summary>
    public IReadOnlyList<string>? Fields { get; set; }

    /// <summary>The equality filter of the expanded read as one BSON document, or null for none.</summary>
    public byte[]? Where { get; set; }
}

/// <summary>The RING_LIST request: a database and bucket, a filter and a page.</summary>
public sealed class RingListRequest
{
    /// <summary>The database name.</summary>
    public string Database { get; set; } = string.Empty;

    /// <summary>The bucket name.</summary>
    public string Bucket { get; set; } = string.Empty;

    /// <summary>One BSON document of equality matches, or null for none.</summary>
    public byte[]? Filter { get; set; }

    /// <summary>The scalar fields to return besides the id, or null for every field.</summary>
    public IReadOnlyList<string>? Fields { get; set; }

    /// <summary>The page size, or null for the node's default.</summary>
    public int? Limit { get; set; }

    /// <summary>The opaque resume point of the previous page, or null for the first page.</summary>
    public byte[]? Cursor { get; set; }

    /// <summary>The epoch of the client's table; 0 asks the node to route.</summary>
    public long? Epoch { get; set; }

    /// <summary>Whether a ready copy on the node may answer.</summary>
    public bool? Local { get; set; }

    /// <summary>The expansions of the listed documents, or null for none.</summary>
    public IReadOnlyList<RingExpandSpec>? Expand { get; set; }
}

/// <summary>The RING_COUNT request: a database, a bucket and a filter.</summary>
public sealed class RingCountRequest
{
    /// <summary>The database name.</summary>
    public string Database { get; set; } = string.Empty;

    /// <summary>The bucket name.</summary>
    public string Bucket { get; set; } = string.Empty;

    /// <summary>One BSON document of equality matches, or null for none.</summary>
    public byte[]? Filter { get; set; }
}

/// <summary>One field a bucket declares: a name, a canonical type word and an optional source bucket.</summary>
public sealed class RingFieldDecl
{
    /// <summary>The field name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The canonical type word, such as <c>string</c> or <c>fifoStore</c>.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The bucket or database.bucket the field holds ids of, or null for none.</summary>
    public string? Of { get; set; }
}

/// <summary>One maintained aggregate of a store field.</summary>
public sealed class RingAggregateDecl
{
    /// <summary>The store field the aggregate is maintained on.</summary>
    public string Store { get; set; } = string.Empty;

    /// <summary>The aggregate kind, such as <c>sum</c> or <c>count by</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The document field the aggregate reads, or null for none.</summary>
    public string? Field { get; set; }

    /// <summary>The document field the aggregate groups by, or null for none.</summary>
    public string? By { get; set; }
}

/// <summary>One role granted on one database.</summary>
public sealed class RingUserGrant
{
    /// <summary>The role name.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>The database the role is granted on.</summary>
    public string Db { get; set; } = string.Empty;
}

/// <summary>The credential a client derives from a password: only its keys leave the process.</summary>
public sealed class RingUserCredential
{
    /// <summary>The credential algorithm, <c>scram-argon2id</c>.</summary>
    public string Algo { get; set; } = string.Empty;

    /// <summary>The random salt the client drew.</summary>
    public byte[] Salt { get; set; } = [];

    /// <summary>SHA-256 of the client key.</summary>
    public byte[] StoredKey { get; set; } = [];

    /// <summary>HMAC-SHA256 of the salted password and "Server Key".</summary>
    public byte[] ServerKey { get; set; } = [];

    /// <summary>The Argon2id memory in KiB.</summary>
    public long Memory { get; set; }

    /// <summary>The Argon2id passes.</summary>
    public long Iterations { get; set; }

    /// <summary>The Argon2id lanes.</summary>
    public int Parallelism { get; set; }
}

/// <summary>One RING_ADMIN command. Which members it takes is decided by <see cref="Cmd"/>.</summary>
public sealed class RingAdminRequest
{
    /// <summary>The command, such as <c>create_database</c> or <c>join</c>.</summary>
    public string Cmd { get; set; } = string.Empty;

    /// <summary>The database of the command.</summary>
    public string Database { get; set; } = string.Empty;

    /// <summary>The database to create or the bucket to create.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The bucket of the command.</summary>
    public string Bucket { get; set; } = string.Empty;

    /// <summary>The name a drop repeats, byte for byte.</summary>
    public string Confirm { get; set; } = string.Empty;

    /// <summary>The replication factor of a new or altered database.</summary>
    public int? Rf { get; set; }

    /// <summary>The storage word of a new database.</summary>
    public string Storage { get; set; } = string.Empty;

    /// <summary>The durability word of a new or altered database.</summary>
    public string Durability { get; set; } = string.Empty;

    /// <summary>The fields of a created bucket.</summary>
    public IReadOnlyList<RingFieldDecl>? Fields { get; set; }

    /// <summary>The maintained aggregates of a created bucket.</summary>
    public IReadOnlyList<RingAggregateDecl>? Aggregates { get; set; }

    /// <summary>The fields an alter adds.</summary>
    public IReadOnlyList<RingFieldDecl>? Add { get; set; }

    /// <summary>The field names an alter drops.</summary>
    public IReadOnlyList<string>? Drop { get; set; }

    /// <summary>The datetime field a create expires at.</summary>
    public string? ExpireField { get; set; }

    /// <summary>The per-store element path of an expiry, or null for none.</summary>
    public IReadOnlyDictionary<string, string>? ExpirePaths { get; set; }

    /// <summary>Whether an alter drops the expiry in force.</summary>
    public bool DropExpire { get; set; }

    /// <summary>The slot of a seeding command.</summary>
    public int? Slot { get; set; }

    /// <summary>Whether a seeding forget overrides the other-copy check.</summary>
    public bool Anyway { get; set; }

    /// <summary>The id a drop means, or 0 for any bucket under the name.</summary>
    public ulong ExpectBucketID { get; set; }

    /// <summary>The node of a membership command.</summary>
    public string NodeID { get; set; } = string.Empty;

    /// <summary>The address a join or replace registers.</summary>
    public string DataAddr { get; set; } = string.Empty;

    /// <summary>Whether a join is a witness.</summary>
    public bool Witness { get; set; }

    /// <summary>Whether a remove or replace accepts the loss of the node's data.</summary>
    public bool AcceptLoss { get; set; }

    /// <summary>The key id a join or replace pins.</summary>
    public string? KeyID { get; set; }

    /// <summary>The page size of a listing or seeding command.</summary>
    public int? Limit { get; set; }

    /// <summary>The opaque resume point of a page, or null for the first page.</summary>
    public byte[]? Cursor { get; set; }

    /// <summary>The cluster version a finalize moves to.</summary>
    public int? To { get; set; }

    /// <summary>The account a user command names.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>The revision a change expects.</summary>
    public long? ExpectSeq { get; set; }

    /// <summary>The drop fence a create expects.</summary>
    public long? ExpectDropSeq { get; set; }

    /// <summary>The credential of a created or altered account.</summary>
    public RingUserCredential? Credential { get; set; }

    /// <summary>Whether an alter enables or disables the account.</summary>
    public bool? Enabled { get; set; }

    /// <summary>The whole role list of a create or alter.</summary>
    public IReadOnlyList<RingUserGrant>? Roles { get; set; }

    /// <summary>The one grant a grant_role or revoke_role sends.</summary>
    public RingUserGrant? Grant { get; set; }
}

/// <summary>A canonical document the encoder will not write.</summary>
public sealed class CanonicalException : Exception
{
    /// <summary>Creates the refusal with the explanation <paramref name="message"/>.</summary>
    public CanonicalException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal with the explanation <paramref name="message"/> and its cause.</summary>
    public CanonicalException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The canonical BSON bodies of RING_LIST, RING_COUNT and RING_ADMIN: members in the order of
/// <see cref="Constants.Documents"/>, each its own type, an optional member absent rather than
/// written as its zero, and a required array written even when empty. The tables are compiled in
/// from ring-constants.json, so the writer never has to guess a member's place.
/// </summary>
public static class Canonical
{
    /// <summary>The document table of a RING_LIST body.</summary>
    public const string ListDocumentName = "ringListDoc";

    /// <summary>The document table of a RING_COUNT body.</summary>
    public const string CountDocumentName = "ringCountDoc";

    /// <summary>The document table of the trailer a read's local and expand members ride in.</summary>
    public const string OptionsDocumentName = "ringOptionsDoc";

    /// <summary>Whether <paramref name="command"/> is one of the seven user commands.</summary>
    public static bool IsUserCommand(string command) =>
        command is Constants.Word.AdminCommand.AdminCreateUser
            or Constants.Word.AdminCommand.AdminAlterUser
            or Constants.Word.AdminCommand.AdminDropUser
            or Constants.Word.AdminCommand.AdminGrantRole
            or Constants.Word.AdminCommand.AdminRevokeRole
            or Constants.Word.AdminCommand.AdminShowUsers
            or Constants.Word.AdminCommand.AdminDescribeUser;

    /// <summary>The document table of the admin <paramref name="command"/>; a user command has none.</summary>
    /// <exception cref="CanonicalException">The command is not one this encoder writes.</exception>
    public static string AdminDocumentName(string command) => command switch
    {
        Constants.Word.AdminCommand.AdminCreateDatabase => "adminCreateDatabaseDoc",
        Constants.Word.AdminCommand.AdminCreateBucket => "adminCreateBucketDoc",
        Constants.Word.AdminCommand.AdminAlterBucket => "adminAlterDoc",
        Constants.Word.AdminCommand.AdminDescribeBucket => "adminDescribeDoc",
        Constants.Word.AdminCommand.AdminDropBucket => "adminDropDoc",
        Constants.Word.AdminCommand.AdminShowBuckets => "adminShowDoc",
        Constants.Word.AdminCommand.AdminShowDatabases => "adminShowDatabasesDoc",
        Constants.Word.AdminCommand.AdminDescribeDatabase => "adminShowDoc",
        Constants.Word.AdminCommand.AdminDescribeNode => "adminNodeRequestDoc",
        Constants.Word.AdminCommand.AdminUpgradeStatus => "adminNodeRequestDoc",
        Constants.Word.AdminCommand.AdminAlterDatabase => "adminAlterDatabaseDoc",
        Constants.Word.AdminCommand.AdminSyncDatabase => "adminSyncDatabaseDoc",
        Constants.Word.AdminCommand.AdminSeedingStatus => "adminSeedingStatusDoc",
        Constants.Word.AdminCommand.AdminSeedingRetry => "adminSeedingActionDoc",
        Constants.Word.AdminCommand.AdminSeedingForget => "adminSeedingActionDoc",
        Constants.Word.AdminCommand.AdminJoin => "adminMemberJoinDoc",
        Constants.Word.AdminCommand.AdminPromote => "adminMemberNodeDoc",
        Constants.Word.AdminCommand.AdminLeave => "adminMemberNodeDoc",
        Constants.Word.AdminCommand.AdminRemoveNode => "adminMemberRemoveDoc",
        Constants.Word.AdminCommand.AdminReplaceNode => "adminMemberReplaceDoc",
        Constants.Word.AdminCommand.AdminFinalize => "adminFinalizeDoc",
        _ => throw new CanonicalException(
            $"\"{command}\" has no admin document table: it is a user command or not a RING_ADMIN command. Fix: call IsUserCommand first, or send one of the create, describe, show, alter, drop, seeding, membership, upgrade or finalize commands of ring-constants.json."),
    };

    /// <summary>The canonical bytes of one document from <paramref name="members"/>.</summary>
    /// <exception cref="CanonicalException">A member is unknown, missing, the wrong type, or an optional member written at its zero.</exception>
    public static byte[] Write(string documentName, IReadOnlyDictionary<string, object?> members)
    {
        ArgumentNullException.ThrowIfNull(documentName);
        ArgumentNullException.ThrowIfNull(members);
        DocumentSpec spec = SpecOf(documentName);
        return BsonWriter.Write(Build(spec, members, depth: 1));
    }

    /// <summary>The canonical RING_LIST body.</summary>
    /// <exception cref="CanonicalException">A name is empty or too long, or a member is not what the wire writes.</exception>
    public static byte[] EncodeList(RingListRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Intents.CheckList(request);
        var members = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["database"] = Name(request.Database, "database"),
            ["bucket"] = Name(request.Bucket, "bucket"),
        };

        if (request.Filter is not null)
        {
            members["filter"] = DocumentOf(request.Filter, "filter");
        }

        if (request.Fields is not null)
        {
            members["fields"] = request.Fields.Cast<object?>().ToList();
        }

        if (request.Limit is int limit)
        {
            members["limit"] = limit;
        }

        if (request.Cursor is not null)
        {
            members["cursor"] = request.Cursor;
        }

        if (request.Epoch is long epoch)
        {
            members["epoch"] = epoch;
        }

        if (request.Local is bool local)
        {
            members["local"] = local;
        }

        if (request.Expand is { Count: > 0 } expand)
        {
            members["expand"] = expand.Select(ExpandValues).ToList();
        }

        return Write(ListDocumentName, members);
    }

    /// <summary>The canonical RING_COUNT body.</summary>
    /// <exception cref="CanonicalException">A name is empty or too long, or the filter is not one BSON document.</exception>
    public static byte[] EncodeCount(RingCountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var members = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["database"] = Name(request.Database, "database"),
            ["bucket"] = Name(request.Bucket, "bucket"),
        };

        if (request.Filter is not null)
        {
            members["filter"] = DocumentOf(request.Filter, "filter");
        }

        return Write(CountDocumentName, members);
    }

    /// <summary>The BSON document of a read's options trailer, in ringOptionsDoc's member order.</summary>
    /// <exception cref="CanonicalException">An expansion names a database and no bucket, names an empty
    /// fields list, or its where is not one BSON document.</exception>
    internal static byte[] EncodeReadOptions(RingReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var members = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (options.Local)
        {
            members["local"] = true;
        }

        if (options.Expand is { Count: > 0 } expand)
        {
            members["expand"] = expand.Select(ExpandValues).ToList();
        }

        return Write(OptionsDocumentName, members);
    }

    /// <summary>The canonical RING_ADMIN body of <see cref="RingAdminRequest.Cmd"/>.</summary>
    /// <exception cref="CanonicalException">A member the command requires is missing, or a member it does not take is set to something the wire cannot write.</exception>
    public static byte[] EncodeAdmin(RingAdminRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.Cmd))
        {
            throw new CanonicalException(
                "The admin command is empty. Fix: set Cmd to the command to send, such as \"create_database\" or \"join\".");
        }

        Intents.CheckAdmin(request);

        if (IsUserCommand(request.Cmd))
        {
            return EncodeUserCommand(request);
        }

        return Write(AdminDocumentName(request.Cmd), AdminValues(request));
    }

    private static Dictionary<string, object?> AdminValues(RingAdminRequest request)
    {
        var members = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cmd"] = request.Cmd,
        };

        switch (request.Cmd)
        {
            case Constants.Word.AdminCommand.AdminCreateDatabase:
                members["name"] = Name(request.Name, "database name");
                if (request.Rf is int createRf)
                {
                    if (createRf < 0)
                    {
                        throw new CanonicalException(
                            $"The replication factor is {createRf}. Fix: use 1 or more, or leave Rf null for the node's default.");
                    }

                    if (createRf != 0)
                    {
                        members["rf"] = createRf;
                    }
                }

                AddIfSet(members, "storage", request.Storage);
                AddIfSet(members, "durability", request.Durability);
                break;

            case Constants.Word.AdminCommand.AdminCreateBucket:
                members["database"] = Name(request.Database, "database");
                members["name"] = Name(request.Name, "bucket name");
                members["fields"] = FieldValues(request.Fields ?? []);
                if (request.Aggregates is { Count: > 0 } aggregates)
                {
                    members["aggregates"] = aggregates.Select(AggregateValues).ToList();
                }

                AddIfSet(members, "expire_field", request.ExpireField);
                if (request.ExpirePaths is { Count: > 0 } paths)
                {
                    members["expire_paths"] = paths
                        .Select(path => new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["field"] = path.Key,
                            ["path"] = path.Value,
                        })
                        .ToList();
                }

                break;

            case Constants.Word.AdminCommand.AdminAlterBucket:
                members["database"] = Name(request.Database, "database");
                members["bucket"] = Name(request.Bucket, "bucket");
                members["add"] = FieldValues(request.Add ?? []);
                members["drop"] = (request.Drop ?? []).Cast<object?>().ToList();
                AddIfSet(members, "expire_field", request.ExpireField);
                if (request.DropExpire)
                {
                    members["drop_expire"] = true;
                }

                break;

            case Constants.Word.AdminCommand.AdminDescribeBucket:
                members["database"] = Name(request.Database, "database");
                members["bucket"] = Name(request.Bucket, "bucket");
                break;

            case Constants.Word.AdminCommand.AdminDropBucket:
                members["database"] = Name(request.Database, "database");
                members["bucket"] = Name(request.Bucket, "bucket");
                if (string.IsNullOrEmpty(request.Confirm))
                {
                    throw new CanonicalException(
                        $"The confirm name is empty. Fix: pass the bucket name again, so a drop reads its target from one place: Confirm=\"{request.Bucket}\".");
                }

                if (!string.Equals(request.Confirm, request.Bucket, StringComparison.Ordinal))
                {
                    throw new CanonicalException(
                        $"The confirm name is \"{request.Confirm}\" and the bucket is \"{request.Bucket}\". Fix: pass the same name twice.");
                }

                members["confirm"] = request.Confirm;
                if (request.ExpectBucketID != 0)
                {
                    members["expect_bucket_id"] = request.ExpectBucketID.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
                }

                break;

            case Constants.Word.AdminCommand.AdminShowBuckets:
                members["database"] = Name(request.Database, "database");
                AddPage(members, request);
                break;

            case Constants.Word.AdminCommand.AdminShowDatabases:
                AddPage(members, request);
                break;

            case Constants.Word.AdminCommand.AdminDescribeDatabase:
                members["database"] = Name(request.Database, "database");
                AddPage(members, request);
                break;

            case Constants.Word.AdminCommand.AdminDescribeNode:
            case Constants.Word.AdminCommand.AdminUpgradeStatus:
                break;

            case Constants.Word.AdminCommand.AdminAlterDatabase:
                members["database"] = Name(request.Database, "database");
                if (request.Rf is int alterRf)
                {
                    if (alterRf < 1)
                    {
                        throw new CanonicalException(
                            $"The replication factor is {alterRf}. Fix: send the factor to raise the database to, 1 or more.");
                    }

                    members["rf"] = alterRf;
                }
                else if (request.Durability.Length > 0)
                {
                    members["durability"] = request.Durability;
                }
                else
                {
                    throw new CanonicalException(
                        "The alter sets neither a replication factor nor a durability. Fix: set Rf to the factor to raise the database to, or Durability to \"durable\" or \"buffered\".");
                }

                break;

            case Constants.Word.AdminCommand.AdminSyncDatabase:
                members["database"] = Name(request.Database, "database");
                break;

            case Constants.Word.AdminCommand.AdminSeedingStatus:
                if (request.Database.Length > 0)
                {
                    members["database"] = Name(request.Database, "database");
                }

                if (request.Slot is int slot)
                {
                    members["slot"] = slot;
                }

                if (request.Limit is int seedingLimit)
                {
                    members["limit"] = seedingLimit;
                }

                if (request.Cursor is not null)
                {
                    members["cursor"] = request.Cursor;
                }

                break;

            case Constants.Word.AdminCommand.AdminSeedingRetry:
            case Constants.Word.AdminCommand.AdminSeedingForget:
                members["database"] = Name(request.Database, "database");
                members["slot"] = request.Slot!.Value;
                if (request.Anyway)
                {
                    if (request.Cmd != Constants.Word.AdminCommand.AdminSeedingForget)
                    {
                        throw new CanonicalException(
                            $"\"{request.Cmd}\" takes no anyway, which only seeding_forget takes. Fix: clear Anyway.");
                    }

                    members["anyway"] = true;
                }

                break;

            case Constants.Word.AdminCommand.AdminJoin:
                members["node_id"] = Name(request.NodeID, "node id");
                members["data_addr"] = Name(request.DataAddr, "data address");
                if (request.Witness)
                {
                    members["witness"] = true;
                }

                AddIfSet(members, "key_id", request.KeyID);
                break;

            case Constants.Word.AdminCommand.AdminPromote:
            case Constants.Word.AdminCommand.AdminLeave:
                members["node_id"] = Name(request.NodeID, "node id");
                break;

            case Constants.Word.AdminCommand.AdminRemoveNode:
                members["node_id"] = Name(request.NodeID, "node id");
                if (request.AcceptLoss)
                {
                    members["accept_loss"] = true;
                }

                break;

            case Constants.Word.AdminCommand.AdminReplaceNode:
                members["node_id"] = Name(request.NodeID, "node id");
                members["data_addr"] = Name(request.DataAddr, "data address");
                if (request.AcceptLoss)
                {
                    members["accept_loss"] = true;
                }

                AddIfSet(members, "key_id", request.KeyID);
                break;

            case Constants.Word.AdminCommand.AdminFinalize:
                if (request.To is not int to)
                {
                    throw new CanonicalException(
                        "Finalize names no cluster version. Fix: set To to the version \"upgrade_status\" says every member can run.");
                }

                members["to"] = to;
                break;

            default:
                throw new CanonicalException(
                    $"\"{request.Cmd}\" is not a RING_ADMIN command this encoder writes. Fix: send a command of ring-constants.json's admin_command words.");
        }

        return members;
    }

    private static byte[] EncodeUserCommand(RingAdminRequest request)
    {
        var document = new BsonDocument();
        document.Add("cmd", request.Cmd);

        switch (request.Cmd)
        {
            case Constants.Word.AdminCommand.AdminCreateUser:
                document.Add("name", Name(request.UserName, "user name"));
                document.Add("expect_drop_seq", BsonValue.FromInt64(request.ExpectDropSeq ?? 0));
                if (request.Roles is null)
                {
                    throw new CanonicalException(
                        "create_user carries no roles. Fix: set Roles to the account's grants, empty for none.");
                }

                document.Add("roles", GrantsValue(request.Roles));
                if (request.Credential is null)
                {
                    throw new CanonicalException(
                        "create_user carries no credential. Fix: set Credential to the stored keys derived from the password; never send the password.");
                }

                document.Add("credential", BsonValue.FromDocument(CredentialDocument(request.Credential)));
                break;

            case Constants.Word.AdminCommand.AdminAlterUser:
                document.Add("name", Name(request.UserName, "user name"));
                if (request.ExpectSeq is long alterSeq)
                {
                    document.Add("expect_seq", BsonValue.FromInt64(alterSeq));
                }

                if (request.Credential is null && request.Enabled is null && request.Roles is null)
                {
                    throw new CanonicalException(
                        "alter_user changes nothing. Fix: set Credential, Enabled or Roles, or drop the call.");
                }

                if (request.Credential is not null)
                {
                    document.Add("credential", BsonValue.FromDocument(CredentialDocument(request.Credential)));
                }

                if (request.Enabled is bool enabled)
                {
                    document.Add("enabled", BsonValue.FromBoolean(enabled));
                }

                if (request.Roles is not null)
                {
                    document.Add("roles", GrantsValue(request.Roles));
                }

                break;

            case Constants.Word.AdminCommand.AdminDropUser:
                document.Add("name", Name(request.UserName, "user name"));
                if (request.ExpectSeq is long dropSeq)
                {
                    document.Add("expect_seq", BsonValue.FromInt64(dropSeq));
                }

                break;

            case Constants.Word.AdminCommand.AdminGrantRole:
            case Constants.Word.AdminCommand.AdminRevokeRole:
                document.Add("name", Name(request.UserName, "user name"));
                if (request.ExpectSeq is long grantSeq)
                {
                    document.Add("expect_seq", BsonValue.FromInt64(grantSeq));
                }

                if (request.Grant is null)
                {
                    throw new CanonicalException(
                        $"{request.Cmd} carries no grant. Fix: set Grant to the role and the database it is granted on.");
                }

                document.Add("role", Name(request.Grant.Role, "role"));
                document.Add("db", Name(request.Grant.Db, "database"));
                break;

            case Constants.Word.AdminCommand.AdminShowUsers:
                break;

            case Constants.Word.AdminCommand.AdminDescribeUser:
                document.Add("name", Name(request.UserName, "user name"));
                break;

            default:
                throw new CanonicalException(
                    $"\"{request.Cmd}\" is not a user command. Fix: send one of the seven user commands of ring-constants.json.");
        }

        return BsonWriter.Write(document);
    }

    private static BsonValue GrantsValue(IReadOnlyList<RingUserGrant> grants)
    {
        var values = new List<BsonValue>();
        foreach (RingUserGrant grant in grants)
        {
            ArgumentNullException.ThrowIfNull(grant);
            var document = new BsonDocument();
            document.Add("role", Name(grant.Role, "role"));
            document.Add("db", Name(grant.Db, "database"));
            values.Add(BsonValue.FromDocument(document));
        }

        return BsonValue.FromArray(values);
    }

    private static BsonDocument CredentialDocument(RingUserCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var document = new BsonDocument();
        document.Add("algo", Name(credential.Algo, "credential algorithm"));
        document.Add("salt", BsonValue.FromBinary(0, credential.Salt));
        document.Add("stored_key", BsonValue.FromBinary(0, credential.StoredKey));
        document.Add("server_key", BsonValue.FromBinary(0, credential.ServerKey));
        document.Add("memory", BsonValue.FromInt64(credential.Memory));
        document.Add("iterations", BsonValue.FromInt64(credential.Iterations));
        document.Add("parallelism", BsonValue.FromInt32(credential.Parallelism));
        return document;
    }

    private static List<object?> FieldValues(IReadOnlyList<RingFieldDecl> fields)
    {
        var values = new List<object?>();
        foreach (RingFieldDecl field in fields)
        {
            ArgumentNullException.ThrowIfNull(field);
            var document = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = Name(field.Name, "field name"),
                ["type"] = Name(field.Type, "field type"),
            };
            AddIfSet(document, "of", field.Of);
            values.Add(document);
        }

        return values;
    }

    private static Dictionary<string, object?> AggregateValues(RingAggregateDecl aggregate)
    {
        ArgumentNullException.ThrowIfNull(aggregate);
        var document = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["store"] = Name(aggregate.Store, "aggregate store"),
            ["kind"] = Name(aggregate.Kind, "aggregate kind"),
        };
        AddIfSet(document, "field", aggregate.Field);
        AddIfSet(document, "by", aggregate.By);
        return document;
    }

    private static Dictionary<string, object?> ExpandValues(RingExpandSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var document = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddIfSet(document, "field", spec.Field);
        AddIfSet(document, "database", spec.Database);
        AddIfSet(document, "bucket", spec.Bucket);
        if (spec.Fields is not null)
        {
            document["fields"] = spec.Fields.Cast<object?>().ToList();
        }

        if (spec.Where is not null)
        {
            document["where"] = DocumentOf(spec.Where, "where");
        }

        return document;
    }

    private static void AddPage(Dictionary<string, object?> members, RingAdminRequest request)
    {
        if (request.Limit is int limit && limit != 0)
        {
            members["limit"] = limit;
        }

        if (request.Cursor is not null)
        {
            members["cursor"] = request.Cursor;
        }
    }

    private static void AddIfSet(Dictionary<string, object?> members, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            members[name] = value;
        }
    }

    private static BsonDocument Build(DocumentSpec spec, IReadOnlyDictionary<string, object?> members, int depth)
    {
        if (depth > BsonWriter.MaxDepth)
        {
            throw new CanonicalException(
                $"A {spec.Name} body nests deeper than {BsonWriter.MaxDepth} documents. Fix: flatten the request; the wire reads at most {BsonWriter.MaxDepth} levels.");
        }

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (MemberSpec member in spec.Members)
        {
            known.Add(member.Name);
        }

        foreach (string key in members.Keys)
        {
            if (!known.Contains(key))
            {
                throw new CanonicalException(
                    $"\"{key}\" is not a member of {spec.Name}, which holds [{string.Join(", ", known)}]. Fix: remove \"{key}\".");
            }
        }

        var document = new BsonDocument();
        foreach (MemberSpec member in spec.Members)
        {
            if (!members.TryGetValue(member.Name, out object? value) || value is null)
            {
                if (member.Optional)
                {
                    continue;
                }

                if (member.Type == "array" && member.WrittenWhenEmpty)
                {
                    document.Add(member.Name, BsonValue.FromArray([]));
                    continue;
                }

                throw new CanonicalException(
                    $"The member \"{member.Name}\" of {spec.Name} is required and was not given. Fix: set it; the wire does not default it away.");
            }

            if (member.Optional && !member.PresentZeroWritten && IsZero(member.Type, value))
            {
                throw new CanonicalException(
                    $"The member \"{member.Name}\" of {spec.Name} is optional and is absent on the wire, not written as its zero. Fix: leave it null to omit it, or give it a value the node can act on.");
            }

            document.Add(member.Name, ValueOf(member, value, depth));
        }

        return document;
    }

    private static BsonValue ValueOf(MemberSpec member, object value, int depth) => member.Type switch
    {
        "string" => BsonValue.FromString((value as string) ?? throw WrongType(member, value, "a string")),
        "int32" => value is int number32
            ? BsonValue.FromInt32(number32)
            : throw WrongType(member, value, "an int32"),
        "int64" => value is long number64
            ? BsonValue.FromInt64(number64)
            : throw WrongType(member, value, "an int64"),
        "double" => value is double real
            ? BsonValue.FromDouble(real)
            : throw WrongType(member, value, "a double"),
        "bool" => value is bool flag
            ? BsonValue.FromBoolean(flag)
            : throw WrongType(member, value, "a boolean"),
        "binary" => value is byte[] bytes
            ? BsonValue.FromBinary(0, bytes)
            : throw WrongType(member, value, "binary bytes"),
        "document" => value is BsonDocument document
            ? BsonValue.FromDocument(document)
            : throw WrongType(member, value, "a BSON document"),
        "array" => BsonValue.FromArray(ArrayValues(member, value, depth)),
        _ => throw new CanonicalException(
            $"The member \"{member.Name}\" is of type {member.Type}, which this encoder does not write as a request. Fix: use a member of a type the wire writes, such as string, int32, int64, bool, binary, document or array."),
    };

    private static IEnumerable<BsonValue> ArrayValues(MemberSpec member, object value, int depth)
    {
        if (value is not IEnumerable<object?> items)
        {
            throw WrongType(member, value, "an array");
        }

        string elementType = member.Element
            ?? throw new CanonicalException(
                $"The array member \"{member.Name}\" has no element type in its table. Fix: correct ring-constants.json and regenerate Constants.cs.");
        var values = new List<BsonValue>();
        foreach (object? item in items)
        {
            if (item is null)
            {
                throw new CanonicalException(
                    $"An element of \"{member.Name}\" is null. Fix: send the element's value; the wire has no absent array element.");
            }

            if (elementType == "document" && member.ElementDocument is not null)
            {
                if (item is not IReadOnlyDictionary<string, object?> fields)
                {
                    throw new CanonicalException(
                        $"An element of \"{member.Name}\" is not a mapping of {member.ElementDocument}'s members. Fix: build each element from {member.ElementDocument}'s member names.");
                }

                values.Add(BsonValue.FromDocument(Build(SpecOf(member.ElementDocument), fields, depth + 1)));
                continue;
            }

            values.Add(ValueOf(new MemberSpec("element", elementType), item, depth + 1));
        }

        return values;
    }

    private static bool IsZero(string type, object value) => type switch
    {
        "string" => value is string text && text.Length == 0,
        "int32" => value is int number32 && number32 == 0,
        "int64" => value is long number64 && number64 == 0,
        "double" => value is double real && real == 0,
        "bool" => value is bool flag && !flag,
        "binary" => value is byte[] bytes && bytes.Length == 0,
        "array" => value is IEnumerable<object?> items && !items.Any(),
        _ => false,
    };

    private static CanonicalException WrongType(MemberSpec member, object value, string expected) =>
        new($"The member \"{member.Name}\" is {expected} and was given {value.GetType().Name}. Fix: pass {expected}.");

    private static BsonDocument DocumentOf(byte[] bytes, string member)
    {
        try
        {
            return BsonReader.Read(bytes);
        }
        catch (BsonProtocolException error)
        {
            throw new CanonicalException(
                $"The \"{member}\" member is not one BSON document: {error.Message} Fix: build it with BsonWriter.Write, or leave the member null for no filter.",
                error);
        }
    }

    private static DocumentSpec SpecOf(string documentName) =>
        Constants.Documents.FirstOrDefault(candidate => candidate.Name == documentName)
        ?? throw new CanonicalException(
            $"The ring constants have no document named \"{documentName}\". Fix: use a table of ring-constants.json's documents, such as {ListDocumentName}.");

    private static string Name(string value, string what)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new CanonicalException(
                $"The {what} is empty. Fix: name it, as \"show databases\" lists it.");
        }

        int bytes = Encoding.UTF8.GetByteCount(value);
        if (bytes > Constants.Limit.MaxName)
        {
            throw new CanonicalException(
                $"The {what} is {bytes} bytes and the wire takes 1 to {Constants.Limit.MaxName}. Fix: shorten it.");
        }

        return value;
    }
}

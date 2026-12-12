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

namespace HoardDb.Wire;

/// <summary>
/// The numbers and words of the ring wire, compiled into the driver so that a connection needs no
/// vector file at run time. <c>ConstantsTests</c> holds every list here to
/// <c>clients/testdata/driver-vectors/ring-constants.json</c>.
/// </summary>
public static class Constants
{
    /// <summary>The <c>format</c> line of the constants file this copy was taken from.</summary>
    public const string Format = "hoarddb-ring-constants/1";

    /// <summary>The licence of the constants file.</summary>
    public const string License = "Apache-2.0";

    /// <summary>The package the constants file is generated from.</summary>
    public const string Source = "github.com/hoarddb/hoarddb-wire";

    /// <summary>The opcode byte of each ring frame.</summary>
    public static class Opcode
    {
        /// <summary>A list request: one BSON document, a read.</summary>
        public const int OpRingList = 218;

        /// <summary>A count request: one BSON document, a read.</summary>
        public const int OpRingCount = 219;

        /// <summary>A keyed request: the client prologue, the 40-byte header and one class form.</summary>
        public const int OpRingKeyed = 220;

        /// <summary>One BSON admin command; it changes the catalog, so it is not a read.</summary>
        public const int OpRingAdmin = 221;

        /// <summary>A topology request: one BSON document, a read.</summary>
        public const int OpRingTopology = 222;

        /// <summary>The success reply to every ring request, matched by request id.</summary>
        public const int OpRingReply = 223;

        /// <summary>A batch of writes: the prologue, a count byte, then that many keyed write bodies.</summary>
        public const int OpRingBatch = 224;

        /// <summary>Many documents in one frame: the prologue, a count byte, then that many keyed read bodies.</summary>
        public const int OpRingGetMany = 225;
    }

    /// <summary>The write classes of a keyed frame.</summary>
    public static class WriteClass
    {
        /// <summary>Insert one document.</summary>
        public const int OpInsert = 1;

        /// <summary>Update one document in place.</summary>
        public const int OpUpdate = 2;

        /// <summary>Insert a document, or replace the one that is there.</summary>
        public const int OpUpsert = 3;

        /// <summary>Delete one document.</summary>
        public const int OpDelete = 4;

        /// <summary>One store verb on one field, such as push or pop.</summary>
        public const int OpStoreVerb = 5;

        /// <summary>Claim elements from a store for a lease.</summary>
        public const int OpClaim = 6;

        /// <summary>Acknowledge claimed elements, ending their lease.</summary>
        public const int OpAck = 7;

        /// <summary>Release claimed elements before their lease lapses.</summary>
        public const int OpRelease = 8;

        /// <summary>Extend the lease of claimed elements.</summary>
        public const int OpExtend = 9;
    }

    /// <summary>The read classes of a keyed frame; they carry the high bit of the class byte.</summary>
    public static class ReadClass
    {
        /// <summary>Read one document.</summary>
        public const int RingClassGet = 129;

        /// <summary>Read the elements a pop would take from one store field.</summary>
        public const int RingClassPeek = 130;

        /// <summary>Read one page of one store field.</summary>
        public const int RingClassStoreList = 131;

        /// <summary>Read one store field's element count.</summary>
        public const int RingClassStoreCount = 132;

        /// <summary>Read the messages currently leased under one lease id of a fifo or lifo field.</summary>
        public const int RingClassLeaseGet = 135;

        /// <summary>Read one element of a hash, btree or heap field by its key.</summary>
        public const int RingClassStoreGet = 136;

        /// <summary>Read one document, returning only the named scalar fields and the id.</summary>
        public const int RingClassGetFields = 137;

        /// <summary>Read the elements of one field closest to a query vector.</summary>
        public const int RingClassNearest = 138;

        /// <summary>Read one maintained aggregate of one field, or describe them all.</summary>
        public const int RingClassAggregate = 139;
    }

    /// <summary>The store verb of a keyed write.</summary>
    public static class Verb
    {
        /// <summary>Push one element onto a fifo or lifo store.</summary>
        public const int VerbPush = 1;

        /// <summary>Pop one element from a fifo or lifo store.</summary>
        public const int VerbPop = 2;

        /// <summary>Take one element from a heap store.</summary>
        public const int VerbTake = 3;

        /// <summary>Put one value into a hash store.</summary>
        public const int VerbPut = 4;

        /// <summary>Increment one value in a hash store.</summary>
        public const int VerbInc = 5;

        /// <summary>Push several elements in one call.</summary>
        public const int VerbPushMany = 6;

        /// <summary>Put several values in one call.</summary>
        public const int VerbPutMany = 7;
    }

    /// <summary>The update operator of an update.</summary>
    public static class UpdateOperator
    {
        /// <summary>Set a field to a value.</summary>
        public const int UpdateSet = 1;

        /// <summary>Remove a field.</summary>
        public const int UpdateUnset = 2;

        /// <summary>Add a number to a field.</summary>
        public const int UpdateInc = 3;

        /// <summary>Multiply a field by a number.</summary>
        public const int UpdateMul = 4;

        /// <summary>Append a value to an array field.</summary>
        public const int UpdatePush = 5;

        /// <summary>Append a value to an array field unless it is already there.</summary>
        public const int UpdateAddToSet = 6;

        /// <summary>Keep the smaller of the field and the value.</summary>
        public const int UpdateMin = 7;

        /// <summary>Keep the larger of the field and the value.</summary>
        public const int UpdateMax = 8;

        /// <summary>Rename a field.</summary>
        public const int UpdateRenameTo = 9;
    }

    /// <summary>The tag that opens a key component.</summary>
    public static class KeyTag
    {
        /// <summary>A null key component.</summary>
        public const int TagNull = 16;

        /// <summary>A boolean key component.</summary>
        public const int TagBool = 32;

        /// <summary>A number key component.</summary>
        public const int TagNumber = 48;

        /// <summary>A date and time key component.</summary>
        public const int TagDateTime = 64;

        /// <summary>A string key component, with each NUL escaped as two bytes.</summary>
        public const int TagString = 80;

        /// <summary>A binary key component.</summary>
        public const int TagBinary = 96;

        /// <summary>A 12-byte object id key component.</summary>
        public const int TagObjectID = 112;
    }

    /// <summary>The kind of an aggregate read.</summary>
    public static class AggregateKind
    {
        /// <summary>Describe the aggregate a read would produce, without running it.</summary>
        public const int AggregateReadDescribe = 0;

        /// <summary>Sum one numeric field.</summary>
        public const int AggregateReadSum = 1;

        /// <summary>Sum one field per group of another.</summary>
        public const int AggregateReadSumBy = 2;

        /// <summary>Count the documents per group of a field.</summary>
        public const int AggregateReadCountBy = 3;
    }

    /// <summary>The distance metric of a nearest read.</summary>
    public static class Metric
    {
        /// <summary>Cosine similarity.</summary>
        public const int RingMetricCosine = 1;

        /// <summary>Dot product.</summary>
        public const int RingMetricDot = 2;

        /// <summary>Euclidean distance.</summary>
        public const int RingMetricL2 = 3;
    }

    /// <summary>The size limits of the wire.</summary>
    public static class Limit
    {
        /// <summary>The most rows an aggregate read returns.</summary>
        public const int AggregateMaxLimit = 10000;

        /// <summary>The length of an Argon2id hash, in bytes.</summary>
        public const int Argon2HashLen = 32;

        /// <summary>The Argon2id passes the credential key derivation runs.</summary>
        public const int CredentialIterations = 3;

        /// <summary>The Argon2id memory the credential key derivation uses, in KiB.</summary>
        public const int CredentialMemoryKiB = 65536;

        /// <summary>The Argon2id lanes the credential key derivation runs.</summary>
        public const int CredentialParallelism = 4;

        /// <summary>The salt length the credential key derivation uses, in bytes.</summary>
        public const int CredentialSaltLen = 16;

        /// <summary>The page size a list takes when the caller asks for none.</summary>
        public const int DefaultPageLimit = 100;

        /// <summary>The fixed operation header: bucket id, declaration version, schema version seen and prevEnd.</summary>
        public const int HeaderLen = 40;

        /// <summary>The most refused-peer lines one describe_node reply carries.</summary>
        public const int MaxAdminRefusedPeers = 64;

        /// <summary>The longest store list cursor: a tagged, NUL-escaped key and its terminator, plus a heap priority.</summary>
        public const int MaxAfter = 2059;

        /// <summary>The most operations one batch carries, because each operation is numbered in one byte.</summary>
        public const int MaxBatchOps = 255;

        /// <summary>The largest encoded document id, in bytes.</summary>
        public const int MaxEncodedID = 1024;

        /// <summary>The most far buckets one call asks to read.</summary>
        public const int MaxExpandFields = 8;

        /// <summary>The most names one projection holds.</summary>
        public const int MaxFields = 64;

        /// <summary>The most keys one get-many frame carries, because the count is one byte.</summary>
        public const int MaxGetManyKeys = 255;

        /// <summary>The most guard terms one write carries.</summary>
        public const int MaxGuardTerms = 16;

        /// <summary>The most elements one push-many or put-many call carries.</summary>
        public const int MaxManyElements = 1000;

        /// <summary>The largest result line of a membership reply, in bytes.</summary>
        public const int MaxMemberResult = 512;

        /// <summary>The longest database or bucket name, in bytes.</summary>
        public const int MaxName = 1021;

        /// <summary>The longest element field name a nearest read carries, in bytes.</summary>
        public const int MaxNearestName = 255;

        /// <summary>The largest query vector, 4 * 4096 bytes.</summary>
        public const int MaxNearestVector = 16384;

        /// <summary>The longest node or address string a reply carries, in bytes.</summary>
        public const int MaxNodeText = 256;

        /// <summary>The largest options trailer, in bytes.</summary>
        public const int MaxOptionsTrailer = 4096;

        /// <summary>The largest page a list may ask for.</summary>
        public const int MaxPageLimit = 10000;

        /// <summary>The most elements one peek returns.</summary>
        public const int MaxPeek = 100;

        /// <summary>The most elements one peek returns; MaxPeek is the same cap under its other name.</summary>
        public const int MaxPeekCount = 100;

        /// <summary>The longest credential salt, in bytes.</summary>
        public const int MaxSaltLen = 64;

        /// <summary>The SCRAM key length, in bytes.</summary>
        public const int ScramKeyLen = 32;

        /// <summary>The largest ring error payload: a 64 KiB message and room for the code and the detail.</summary>
        public const int MaxRingErrorPayload = 69632;

        /// <summary>The frame ceiling, 32 MiB; no body past it is read, so a lying length cannot force an allocation.</summary>
        public const int MaxSubScanBody = 33554432;

        /// <summary>The field table's entry cap less the implicit id field.</summary>
        public const int MaxUserFields = 999;

        /// <summary>The most grants one user account holds.</summary>
        public const int MaxUserGrants = 64;

        /// <summary>The largest result line of a user change reply, in bytes.</summary>
        public const int MaxUserResult = 512;

        /// <summary>The most users a node holds.</summary>
        public const int MaxUsers = 10000;

        /// <summary>The largest store verb argument, 1 MiB.</summary>
        public const int MaxVerbArgBytes = 1048576;

        /// <summary>The longest key or element of a store verb argument, in bytes.</summary>
        public const int MaxVerbKeyBytes = 1024;

        /// <summary>The shortest credential salt, in bytes.</summary>
        public const int MinSaltLen = 16;

        /// <summary>The request id length, in bytes.</summary>
        public const int RequestIDLen = 16;

        /// <summary>The client prologue of a ring request: epoch, state sequence and deadline.</summary>
        public const int RingPrologueLen = 20;

        /// <summary>The longest seeding cursor: two bytes of slot and a database name.</summary>
        public const int SeedingCursorMax = 1023;

        /// <summary>The largest seeding_status page.</summary>
        public const int SeedingMaxPage = 1000;

        /// <summary>The longest refusal text of one seeding row, in bytes.</summary>
        public const int SeedingMaxRefusal = 512;

        /// <summary>The number of slots on the ring.</summary>
        public const int Slots = 8192;

        /// <summary>The deepest nesting a store verb argument may have.</summary>
        public const int VerbArgDepth = 8;
    }

    /// <summary>The bits and modes of the options trailer.</summary>
    public static class Trailer
    {
        /// <summary>The guard bit: set when the write carries a guard, which refuses it when the field changed.</summary>
        public const int GuardBit = 1;

        /// <summary>The mask of the return mode.</summary>
        public const int ReturnMask = 6;

        /// <summary>The shift of the return mode.</summary>
        public const int ReturnShift = 1;

        /// <summary>How much of a written document the reply returns.</summary>
        public static class ReturnMode
        {
        /// <summary>Return no part of the written document.</summary>
        public const int ReturnNone = 0;

        /// <summary>Return the document as it is after the write.</summary>
        public const int ReturnAfter = 1;

        /// <summary>Return the document as it was before the write.</summary>
        public const int ReturnBefore = 2;
        }
    }

    /// <summary>The words the wire writes for a state, a command or an outcome.</summary>
    public static class Word
    {
        /// <summary>The admin command names.</summary>
        public static class AdminCommand
        {
            /// <summary>The <c>create_database</c> admin command.</summary>
            public const string AdminCreateDatabase = "create_database";

            /// <summary>The <c>create_bucket</c> admin command.</summary>
            public const string AdminCreateBucket = "create_bucket";

            /// <summary>The <c>alter_bucket</c> admin command.</summary>
            public const string AdminAlterBucket = "alter_bucket";

            /// <summary>The <c>drop_bucket</c> admin command.</summary>
            public const string AdminDropBucket = "drop_bucket";

            /// <summary>The <c>describe_bucket</c> admin command.</summary>
            public const string AdminDescribeBucket = "describe_bucket";

            /// <summary>The <c>show_buckets</c> admin command.</summary>
            public const string AdminShowBuckets = "show_buckets";

            /// <summary>The <c>show_databases</c> admin command.</summary>
            public const string AdminShowDatabases = "show_databases";

            /// <summary>The <c>describe_database</c> admin command.</summary>
            public const string AdminDescribeDatabase = "describe_database";

            /// <summary>The <c>describe_node</c> admin command.</summary>
            public const string AdminDescribeNode = "describe_node";

            /// <summary>The <c>alter_database</c> admin command.</summary>
            public const string AdminAlterDatabase = "alter_database";

            /// <summary>The <c>sync_database</c> admin command.</summary>
            public const string AdminSyncDatabase = "sync_database";

            /// <summary>The <c>join</c> admin command.</summary>
            public const string AdminJoin = "join";

            /// <summary>The <c>promote</c> admin command.</summary>
            public const string AdminPromote = "promote";

            /// <summary>The <c>leave</c> admin command.</summary>
            public const string AdminLeave = "leave";

            /// <summary>The <c>remove_node</c> admin command.</summary>
            public const string AdminRemoveNode = "remove_node";

            /// <summary>The <c>replace_node</c> admin command.</summary>
            public const string AdminReplaceNode = "replace_node";

            /// <summary>The <c>seeding_status</c> admin command.</summary>
            public const string AdminSeedingStatus = "seeding_status";

            /// <summary>The <c>seeding_retry</c> admin command.</summary>
            public const string AdminSeedingRetry = "seeding_retry";

            /// <summary>The <c>seeding_forget</c> admin command.</summary>
            public const string AdminSeedingForget = "seeding_forget";

            /// <summary>The <c>upgrade_status</c> admin command.</summary>
            public const string AdminUpgradeStatus = "upgrade_status";

            /// <summary>The <c>finalize</c> admin command.</summary>
            public const string AdminFinalize = "finalize";

            /// <summary>The <c>create_user</c> admin command.</summary>
            public const string AdminCreateUser = "create_user";

            /// <summary>The <c>alter_user</c> admin command.</summary>
            public const string AdminAlterUser = "alter_user";

            /// <summary>The <c>drop_user</c> admin command.</summary>
            public const string AdminDropUser = "drop_user";

            /// <summary>The <c>grant_role</c> admin command.</summary>
            public const string AdminGrantRole = "grant_role";

            /// <summary>The <c>revoke_role</c> admin command.</summary>
            public const string AdminRevokeRole = "revoke_role";

            /// <summary>The <c>show_users</c> admin command.</summary>
            public const string AdminShowUsers = "show_users";

            /// <summary>The <c>describe_user</c> admin command.</summary>
            public const string AdminDescribeUser = "describe_user";
        }

        /// <summary>The batch outcome words.</summary>
        public static class BatchOutcome
        {
            /// <summary>Every operation of the batch applied.</summary>
            public const string BatchOK = "ok";

            /// <summary>At least one operation of the batch was answered with an error.</summary>
            public const string BatchPartial = "partial";
        }

        /// <summary>The one credential algorithm word.</summary>
        public static class CredentialAlgorithm
        {
            /// <summary>The one credential algorithm the wire writes.</summary>
            public const string CredentialAlgo = "scram-argon2id";
        }

        /// <summary>The durability words of an admin command.</summary>
        public static class Durability
        {
            /// <summary>A write is on disk before it is acknowledged.</summary>
            public const string AdminDurabilityDurable = "durable";

            /// <summary>A write may still be in memory, and a crash can lose it.</summary>
            public const string AdminDurabilityBuffered = "buffered";
        }

        /// <summary>The write outcome words an error frame carries.</summary>
        public static class ErrorWriteOutcome
        {
            /// <summary>Nothing was written, so any resend is safe.</summary>
            public const string WriteNotApplied = "not_applied";

            /// <summary>The write took its position; a resend under the same request id is answered from the dedupe entry.</summary>
            public const string WriteApplied = "applied";

            /// <summary>The server cannot tell whether the write took effect, so a resend under a new id may apply it twice.</summary>
            public const string WriteUnknown = "unknown";
        }

        /// <summary>The reasons a write was not applied.</summary>
        public static class NotAppliedReason
        {
            /// <summary>A declared guard on a field refused the write.</summary>
            public const string ReasonGuard = "guard";
        }

        /// <summary>The password key states of a cluster member.</summary>
        public static class PasswordKey
        {
            /// <summary>The node holds the cluster password key.</summary>
            public const string PasswordKeyHeld = "held";

            /// <summary>The node is fetching the password key from a peer.</summary>
            public const string PasswordKeyFetching = "fetching";

            /// <summary>The cluster has no password key yet.</summary>
            public const string PasswordKeyNoneYet = "none_yet";

            /// <summary>The node is a witness and never holds the password key.</summary>
            public const string PasswordKeyWitness = "witness";
        }

        /// <summary>The seed states of a slot on this node.</summary>
        public static class SeedState
        {
            /// <summary>The slot is in this node's copy set and its pull is queued.</summary>
            public const string SeedPlacing = "placing";

            /// <summary>A pull is applying chunks.</summary>
            public const string SeedSeeding = "seeding";

            /// <summary>No chunk was applied for replication.seed_idle_seconds.</summary>
            public const string SeedStalled = "stalled";

            /// <summary>This node holds a full, attested copy and serves the slot.</summary>
            public const string SeedReady = "ready";

            /// <summary>The slot left this node's copy set and its range is kept until the deletion gate passes.</summary>
            public const string SeedRetired = "retired";

            /// <summary>The deletion gate passed and the range delete has started, which cannot be cancelled.</summary>
            public const string SeedRetiring = "retiring";
        }

        /// <summary>The serving states of a node.</summary>
        public static class Serving
        {
            /// <summary>A keyed request would be served.</summary>
            public const string ServingOK = "ok";

            /// <summary>The lease is valid and no leader is known.</summary>
            public const string ServingNoQuorum = "no_quorum";

            /// <summary>The lease is not valid.</summary>
            public const string ServingLeaseLapsed = "lease_lapsed";

            /// <summary>The node learned the cluster moved to a later epoch and refuses requests until its state reaches it.</summary>
            public const string ServingEpochBehind = "epoch_behind";

            /// <summary>The node is still applying its log and answers no client frame.</summary>
            public const string ServingReplaying = "replaying";

            /// <summary>The node refused a committed entry its leader cannot have appended, and is about to exit.</summary>
            public const string ServingDiverged = "diverged";

            /// <summary>The node is in a clean stop and orders no new writes while its copies catch up.</summary>
            public const string ServingStopping = "stopping";
        }

        /// <summary>The storage words of a node's configuration.</summary>
        public static class Storage
        {
            /// <summary>Documents are written to disk.</summary>
            public const string AdminStorageDisk = "disk";

            /// <summary>Documents live in memory only.</summary>
            public const string AdminStorageMemory = "memory";
        }

        /// <summary>The write outcome words a reply carries.</summary>
        public static class WriteOutcome
        {
            /// <summary>The write applied on every copy.</summary>
            public const string OutcomeApplied = "applied";

            /// <summary>The write applied, but not on every copy.</summary>
            public const string OutcomeAppliedDegraded = "applied_degraded";

            /// <summary>The write did not happen.</summary>
            public const string OutcomeNotApplied = "not_applied";

            /// <summary>The reply cannot tell whether the write happened.</summary>
            public const string OutcomeUnknown = "unknown";
        }
    }

    /// <summary>The scalar type names a bucket declaration may use.</summary>
    public static IReadOnlyList<string> ScalarTypeWords { get; } = new string[]
    {
        "string",
        "int32",
        "int",
        "double",
        "decimal",
        "number",
        "bool",
        "datetime",
        "bsontimestamp",
        "binary",
        "uuid",
        "objectid",
        "object",
        "array",
        "regex",
        "null",
        "any"
    };

    /// <summary>The store type names a bucket declaration may use.</summary>
    public static IReadOnlyList<string> StoreTypeWords { get; } = new string[]
    {
        "fifoStore",
        "lifoStore",
        "hashStore",
        "btreeStore",
        "heapStore",
        "blobStore"
    };

    /// <summary>The type words that mean another type word.</summary>
    public static IReadOnlyDictionary<string, string> TypeWordSynonyms { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["boolean"] = "bool",
        ["date"] = "datetime",
        ["float"] = "double",
        ["int64"] = "int",
        ["integer"] = "int",
        ["timestamp"] = "datetime"
    };

    /// <summary>The ranges and formats a value may take.</summary>
    public static class ValueRules
    {
        /// <summary>The lowest slot.</summary>
        public const int SlotMin = 0;

        /// <summary>The highest slot.</summary>
        public const int SlotMax = 8191;

        /// <summary>The lowest port.</summary>
        public const int PortMin = 1;

        /// <summary>The highest port.</summary>
        public const int PortMax = 65535;

        /// <summary>What a bucket id is written as.</summary>
        public const string BucketId = "16 lowercase hex digits";

        /// <summary>The longest field name, in bytes.</summary>
        public const int FieldNameMaxBytes = 255;

        /// <summary>Whether a witness may be sent anywhere but a join.</summary>
        public const bool WitnessOnlyOnJoin = true;
    }

    /// <summary>Every error code of the wire, with the exit status and ring flag the file records.</summary>
    public static IReadOnlyList<CodeSpec> Codes { get; } = new CodeSpec[]
    {
        new("NOT_FOUND", 1, 2, false),
        new("PERMISSION_DENIED", 3, 2, false),
        new("INVALID_ARGUMENT", 4, 2, false),
        new("UNAVAILABLE", 6, 8, false),
        new("RESULT_TOO_LARGE", 14, 2, false),
        new("FIELD_TYPE", 16, 2, false),
        new("DOCUMENT_EXISTS", 18, 2, true),
        new("NOT_OWNER", 19, 8, true),
        new("STALE_EPOCH", 20, 8, true),
        new("OWNER_DOWN", 21, 8, true),
        new("NO_QUORUM", 22, 8, true),
        new("RF_UNSUPPORTED", 23, 2, true),
        new("LEASE_LAPSED", 24, 8, true),
        new("EPOCH_FENCED", 25, 0, true),
        new("SEQ_GAP", 26, 0, true),
        new("LOG_BELOW_HORIZON", 27, 8, true),
        new("STATE_MOVED", 28, 8, true),
        new("CONFLICT", 29, 8, true),
        new("CLUSTER_MISMATCH", 30, 2, true),
        new("NOT_A_DATA_NODE", 31, 2, true),
        new("SCHEMA_NOT_CURRENT", 32, 8, true),
        new("BUCKET_DROPPING", 33, 8, true),
        new("DECL_UNAVAILABLE", 34, 8, true),
        new("BUCKET_EXISTS", 35, 2, true),
        new("RESERVED_NAME", 36, 2, true),
        new("BUCKET_ID_COLLISION", 37, 8, true),
        new("SEED_NOT_HELD", 38, 2, true),
        new("REPLACE_TARGET_HAS_DATA", 39, 8, true),
        new("MINT_FAILED", 40, 8, true),
        new("CORRUPT_KEY", 41, 2, true),
        new("SEED_HELD", 42, 8, true),
        new("USER_EXISTS", 43, 2, true),
        new("STOPPING", 44, 8, true)
    };

    /// <summary>Every canonical document table, in the file's order.</summary>
    public static IReadOnlyList<DocumentSpec> Documents { get; } = new DocumentSpec[]
    {
        new("ElementArgDoc", new MemberSpec[]
        {
            new("v", "binary")
        }),
        new("ElementsArgDoc", new MemberSpec[]
        {
            new("vs", "array") { WrittenWhenEmpty = true, Element = "binary" }
        }),
        new("HeapElementsArgDoc", new MemberSpec[]
        {
            new("es", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "HeapPushArgDoc" }
        }),
        new("HeapPushArgDoc", new MemberSpec[]
        {
            new("p", "int64"),
            new("e", "string"),
            new("v", "binary")
        }),
        new("IncArgDoc", new MemberSpec[]
        {
            new("k", "string"),
            new("v", "binary"),
            new("r", "bool") { Optional = true }
        }),
        new("KeyedElementsArgDoc", new MemberSpec[]
        {
            new("kvs", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "PutArgDoc" }
        }),
        new("PopArgDoc", new MemberSpec[]
        {
            new("n", "int32")
        }),
        new("PutArgDoc", new MemberSpec[]
        {
            new("k", "string"),
            new("v", "binary")
        }),
        new("RingReplyDoc", new MemberSpec[]
        {
            new("write_outcome", "string") { Optional = true },
            new("copies_confirmed", "int32") { Optional = true, PresentZeroWritten = true },
            new("served_by", "string") { Optional = true },
            new("position", "string") { Optional = true },
            new("id", "any") { Optional = true },
            new("found", "bool") { Optional = true, PresentZeroWritten = true },
            new("elements", "array") { Optional = true, Element = "binary" },
            new("keys", "array") { Optional = true, Element = "string" },
            new("priorities", "array") { Optional = true, Element = "int64" },
            new("scores", "array") { Optional = true, Element = "double" },
            new("scanned", "int32") { Optional = true, PresentZeroWritten = true },
            new("skipped", "int32") { Optional = true, PresentZeroWritten = true },
            new("entries", "binary") { Optional = true },
            new("lease", "binary") { Optional = true },
            new("count", "int64") { Optional = true, PresentZeroWritten = true },
            new("more", "bool") { Optional = true },
            new("cursor", "binary") { Optional = true },
            new("deduped", "bool") { Optional = true },
            new("reason", "string") { Optional = true },
            new("guard_field", "string") { Optional = true },
            new("document", "binary") { Optional = true },
            new("document_truncated", "bool") { Optional = true },
            new("epoch", "int64") { Optional = true, PresentZeroWritten = true },
            new("state_seq", "int64") { Optional = true, PresentZeroWritten = true },
            new("outcome", "string") { Optional = true },
            new("answers", "array") { Optional = true, Element = "document", ElementDocument = "ringAnswer" },
            new("expanded", "array") { Optional = true, Element = "binary" },
            new("expand_filtered", "int32") { Optional = true, PresentZeroWritten = true },
            new("served_from", "string") { Optional = true },
            new("aggregate", "binary") { Optional = true }
        }),
        new("TakeKeyArgDoc", new MemberSpec[]
        {
            new("k", "string")
        }),
        new("adminAggregateDoc", new MemberSpec[]
        {
            new("store", "string"),
            new("kind", "string"),
            new("field", "string") { Optional = true },
            new("by", "string") { Optional = true }
        }),
        new("adminAlterDatabaseDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("rf", "int32") { Optional = true, PresentZeroWritten = true },
            new("durability", "string") { Optional = true }
        }),
        new("adminAlterDatabaseReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database_id", "int64"),
            new("rf", "int32"),
            new("was_rf", "int32"),
            new("copies_ready", "int32"),
            new("copies_total", "int32"),
            new("durability", "string") { Optional = true },
            new("synced_nodes", "int32") { Optional = true }
        }),
        new("adminAlterDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("bucket", "string"),
            new("add", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminFieldDoc" },
            new("drop", "array") { WrittenWhenEmpty = true, Element = "string" },
            new("expire_field", "string") { Optional = true },
            new("drop_expire", "bool") { Optional = true }
        }),
        new("adminBucketReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("bucket_id", "string"),
            new("state", "string"),
            new("decl_version", "int64"),
            new("schema_version_seen", "int64"),
            new("fields", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminReplyFieldDoc" },
            new("aggregates", "array") { Optional = true, Element = "document", ElementDocument = "adminReplyAggregateDoc" },
            new("expire_field", "string") { Optional = true },
            new("expire_stores", "array") { Optional = true, Element = "document", ElementDocument = "adminExpirePathDoc" },
            new("expire_pending", "int64") { Optional = true },
            new("expire_pending_more", "bool") { Optional = true }
        }),
        new("adminCatchUpDoc", new MemberSpec[]
        {
            new("pairs_behind", "int64"),
            new("held", "int64"),
            new("seeding", "int64"),
            new("checked", "bool")
        }),
        new("adminCreateBucketDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("name", "string"),
            new("fields", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminFieldDoc" },
            new("aggregates", "array") { Optional = true, Element = "document", ElementDocument = "adminAggregateDoc" },
            new("expire_field", "string") { Optional = true },
            new("expire_paths", "array") { Optional = true, Element = "document", ElementDocument = "adminExpirePathDoc" }
        }),
        new("adminCreateDatabaseDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("name", "string"),
            new("rf", "int32") { Optional = true, PresentZeroWritten = true },
            new("storage", "string") { Optional = true },
            new("durability", "string") { Optional = true }
        }),
        new("adminDatabaseReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database_id", "int64"),
            new("rf", "int32"),
            new("storage", "string"),
            new("durability", "string") { Optional = true }
        }),
        new("adminDatabasesReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("databases", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminListedDatabaseDoc" },
            new("more", "bool") { Optional = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminDescribeDatabaseReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("name", "string"),
            new("database_id", "int64"),
            new("rf", "int32"),
            new("storage", "string"),
            new("durability", "string") { Optional = true },
            new("buckets", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminListedDoc" },
            new("more", "bool") { Optional = true },
            new("cursor", "binary") { Optional = true },
            new("memory_bytes", "int64") { Optional = true },
            new("memory_cap_bytes", "int64") { Optional = true },
            new("copies_ready", "int32") { Optional = true },
            new("copies_total", "int32") { Optional = true }
        }),
        new("adminDescribeDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("bucket", "string")
        }),
        new("adminDropDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("bucket", "string"),
            new("confirm", "string"),
            new("expect_bucket_id", "string") { Optional = true }
        }),
        new("adminDropReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("bucket_id", "string"),
            new("state", "string")
        }),
        new("adminExpirePathDoc", new MemberSpec[]
        {
            new("field", "string"),
            new("path", "string")
        }),
        new("adminFieldDoc", new MemberSpec[]
        {
            new("name", "string"),
            new("type", "string"),
            new("of", "string") { Optional = true }
        }),
        new("adminFinalizeDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("to", "int32")
        }),
        new("adminHostDoc", new MemberSpec[]
        {
            new("cpus", "int32"),
            new("host_cpus", "int32") { Optional = true },
            new("load_1", "double") { Optional = true, PresentZeroWritten = true },
            new("load_5", "double") { Optional = true, PresentZeroWritten = true },
            new("load_15", "double") { Optional = true, PresentZeroWritten = true },
            new("mem_used", "int64") { Optional = true },
            new("mem_total", "int64") { Optional = true },
            new("mem_source", "string") { Optional = true },
            new("process_used", "int64") { Optional = true, PresentZeroWritten = true },
            new("process_limit", "int64") { Optional = true, PresentZeroWritten = true }
        }),
        new("adminListReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("buckets", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminListedDoc" },
            new("more", "bool") { Optional = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminListedDatabaseDoc", new MemberSpec[]
        {
            new("name", "string"),
            new("database_id", "int64"),
            new("rf", "int32")
        }),
        new("adminListedDoc", new MemberSpec[]
        {
            new("name", "string"),
            new("bucket_id", "string"),
            new("state", "string")
        }),
        new("adminMemberJoinDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("node_id", "string"),
            new("data_addr", "string"),
            new("witness", "bool") { Optional = true },
            new("key_id", "string") { Optional = true }
        }),
        new("adminMemberNodeDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("node_id", "string")
        }),
        new("adminMemberRemoveDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("node_id", "string"),
            new("accept_loss", "bool") { Optional = true }
        }),
        new("adminMemberReplaceDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("node_id", "string"),
            new("data_addr", "string"),
            new("accept_loss", "bool") { Optional = true },
            new("key_id", "string") { Optional = true }
        }),
        new("adminMemberReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("epoch", "int64"),
            new("state_seq", "int64"),
            new("result", "string")
        }),
        new("adminNodeReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("node_id", "string"),
            new("version", "string"),
            new("uptime_ms", "int64"),
            new("member_state", "string"),
            new("members", "int32"),
            new("voters", "int32"),
            new("epoch", "int64"),
            new("leader", "string"),
            new("default_rf", "int32"),
            new("serving", "string"),
            new("state_range", "string") { Optional = true },
            new("refused_peers", "array") { Optional = true, Element = "string" },
            new("key_id", "string") { Optional = true },
            new("cluster_identity", "string") { Optional = true },
            new("cluster_version", "int32") { Optional = true },
            new("password_key", "string") { Optional = true },
            new("catch_up", "document") { Optional = true, ElementDocument = "adminCatchUpDoc" },
            new("host", "document") { Optional = true, ElementDocument = "adminHostDoc" }
        }),
        new("adminNodeRequestDoc", new MemberSpec[]
        {
            new("cmd", "string")
        }),
        new("adminReplyAggregateDoc", new MemberSpec[]
        {
            new("store", "string"),
            new("id", "int32"),
            new("kind", "string"),
            new("field", "string") { Optional = true },
            new("by", "string") { Optional = true },
            new("state", "string")
        }),
        new("adminReplyFieldDoc", new MemberSpec[]
        {
            new("id", "int32"),
            new("name", "string"),
            new("type", "string"),
            new("of", "string") { Optional = true }
        }),
        new("adminSeedRowDoc", new MemberSpec[]
        {
            new("database", "string"),
            new("slot", "int32"),
            new("state", "string"),
            new("source", "string"),
            new("bytes_done", "int64"),
            new("bytes_known", "int64"),
            new("entries", "int64"),
            new("idle_ms", "int64"),
            new("refusal", "string")
        }),
        new("adminSeedingActionDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("slot", "int32"),
            new("anyway", "bool") { Optional = true }
        }),
        new("adminSeedingActionReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("slot", "int32")
        }),
        new("adminSeedingStatusDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string") { Optional = true },
            new("slot", "int32") { Optional = true, PresentZeroWritten = true },
            new("limit", "int32") { Optional = true, PresentZeroWritten = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminSeedingStatusReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("rows", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminSeedRowDoc" },
            new("more", "bool") { Optional = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminShowDatabasesDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("limit", "int32") { Optional = true, PresentZeroWritten = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminShowDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string"),
            new("limit", "int32") { Optional = true, PresentZeroWritten = true },
            new("cursor", "binary") { Optional = true }
        }),
        new("adminSyncDatabaseDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database", "string")
        }),
        new("adminSyncDatabaseReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("database_id", "int64"),
            new("synced_nodes", "int32")
        }),
        new("adminUpgradeMemberDoc", new MemberSpec[]
        {
            new("node_id", "string"),
            new("build", "string"),
            new("min", "int32"),
            new("max", "int32"),
            new("ready", "bool"),
            new("reason", "string")
        }),
        new("adminUpgradeReplyDoc", new MemberSpec[]
        {
            new("cmd", "string"),
            new("cluster_version", "int32"),
            new("next_version", "int32") { Optional = true },
            new("common_version", "int32") { Optional = true },
            new("omitted", "int32"),
            new("ready", "int32"),
            new("total", "int32"),
            new("members", "array") { WrittenWhenEmpty = true, Element = "document", ElementDocument = "adminUpgradeMemberDoc" }
        }),
        new("leaseLapsedDetailDoc", new MemberSpec[]
        {
            new("node", "string"),
            new("lapsed_ms", "int64")
        }),
        new("noQuorumDetailDoc", new MemberSpec[]
        {
            new("voters", "int32"),
            new("answered", "int32")
        }),
        new("notFoundDetailDoc", new MemberSpec[]
        {
            new("expired", "bool")
        }),
        new("notOwnerDetailDoc", new MemberSpec[]
        {
            new("owner", "string"),
            new("owner_addr", "string"),
            new("epoch", "int64"),
            new("slot", "int32")
        }),
        new("ownerDownDetailDoc", new MemberSpec[]
        {
            new("owner", "string"),
            new("missing_slots", "int32")
        }),
        new("rfUnsupportedDetailDoc", new MemberSpec[]
        {
            new("rf", "int32"),
            new("voters", "int32"),
            new("data_members", "int32")
        }),
        new("ringAnswer", new MemberSpec[]
        {
            new("reply", "binary") { Optional = true },
            new("error", "binary") { Optional = true }
        }),
        new("ringCountDoc", new MemberSpec[]
        {
            new("database", "string"),
            new("bucket", "string"),
            new("filter", "document") { Optional = true }
        }),
        new("ringErrorDoc", new MemberSpec[]
        {
            new("code", "int32"),
            new("message", "string"),
            new("detail", "document") { Optional = true },
            new("write_outcome", "string") { Optional = true }
        }),
        new("ringExpandDoc", new MemberSpec[]
        {
            new("field", "string") { Optional = true },
            new("database", "string") { Optional = true },
            new("bucket", "string") { Optional = true },
            new("fields", "array") { Optional = true, Element = "string" },
            new("where", "document") { Optional = true }
        }),
        new("ringListDoc", new MemberSpec[]
        {
            new("database", "string"),
            new("bucket", "string"),
            new("filter", "document") { Optional = true },
            new("fields", "array") { Optional = true, Element = "string" },
            new("limit", "int32") { Optional = true, PresentZeroWritten = true },
            new("cursor", "binary") { Optional = true },
            new("epoch", "int64") { Optional = true },
            new("local", "bool") { Optional = true },
            new("expand", "array") { Optional = true, Element = "document", ElementDocument = "ringExpandDoc" }
        }),
        new("ringOptionsDoc", new MemberSpec[]
        {
            new("local", "bool") { Optional = true },
            new("expand", "array") { Optional = true, Element = "document", ElementDocument = "ringExpandDoc" }
        }),
        new("staleEpochDetailDoc", new MemberSpec[]
        {
            new("epoch", "int64"),
            new("owner", "string"),
            new("owner_addr", "string")
        }),
    };

    /// <summary>The limits the server enforces on users, salts and Argon2id parameters.</summary>
    public static class ServerLimits
    {
        /// <summary>The <c>format</c> line of the server-limits file.</summary>
        public const string Format = "hoarddb-server-limits/1";

        /// <summary>The licence of the server-limits file.</summary>
        public const string License = "Apache-2.0";

        /// <summary>The most users on a node.</summary>
        public const int MaxUsers = 10000;
        /// <summary>The most grants one user holds.</summary>
        public const int MaxUserGrants = 64;
        /// <summary>The largest user result, in bytes.</summary>
        public const int MaxUserResultBytes = 512;
        /// <summary>The most elements one many call carries.</summary>
        public const int MaxManyElements = 1000;
        /// <summary>The shortest salt.</summary>
        public const int MinSaltLen = 16;
        /// <summary>The longest salt.</summary>
        public const int MaxSaltLen = 64;
        /// <summary>The Argon2id hash length, in bytes.</summary>
        public const int Argon2HashLen = 32;
        /// <summary>The least Argon2id memory a caller may ask for, in KiB.</summary>
        public const int MinArgon2MemoryKiB = 65536;
        /// <summary>The most Argon2id memory a caller may ask for, in KiB.</summary>
        public const int MaxArgon2MemoryKiB = 131072;
        /// <summary>The fewest Argon2id passes a caller may ask for.</summary>
        public const int MinArgon2Iterations = 3;
        /// <summary>The most Argon2id passes a caller may ask for.</summary>
        public const int MaxArgon2Iterations = 6;
        /// <summary>The fewest Argon2id lanes a caller may ask for.</summary>
        public const int MinArgon2Threads = 1;
        /// <summary>The most Argon2id lanes a caller may ask for.</summary>
        public const int MaxArgon2Threads = 16;
    }

    /// <summary>The constants a lease consumer takes as its defaults.</summary>
    public static class ConsumeLimits
    {
        /// <summary>The <c>format</c> line of the consume-constants file.</summary>
        public const string Format = "hoarddb-consume-constants/1";

        /// <summary>The licence of the consume-constants file.</summary>
        public const string License = "Apache-2.0";

        /// <summary>The most items one claim takes.</summary>
        public const int ClaimMax = 100;

        /// <summary>The shortest lease, in milliseconds.</summary>
        public const int LeaseMsMin = 1000;

        /// <summary>The lease a caller gets without asking, in milliseconds.</summary>
        public const int LeaseMsDefault = 30000;

        /// <summary>The longest lease, in milliseconds.</summary>
        public const int LeaseMsMax = 3600000;

        /// <summary>The most deliveries one item may have before it is not handed out again.</summary>
        public const int MaxDeliveries = 5;

        /// <summary>The most item ids one call carries.</summary>
        public const int ItemIdsMax = 100;

        /// <summary>The shortest wait after an empty claim, in milliseconds.</summary>
        public const int BackoffFloorMs = 100;

        /// <summary>The longest wait after an empty claim, in milliseconds.</summary>
        public const int BackoffCeilingMs = 5000;

        /// <summary>The backoff scheme a consumer uses: full jitter over a doubling interval.</summary>
        public const string Backoff = "full_jitter_doubling";

        /// <summary>The least margin a consumer keeps before the lease lapses, in milliseconds.</summary>
        public const int MarginMinMs = 250;

        /// <summary>The share of a lease a consumer keeps as margin.</summary>
        public const double MarginFraction = 0.1;
    }
}

/// <summary>One row of the wire's error-code table.</summary>
public sealed class CodeSpec
{
    /// <summary>Creates the row <paramref name="name"/> with its number, exit status and ring flag.</summary>
    /// <param name="name">The code name, such as <c>NOT_OWNER</c>.</param>
    /// <param name="code">The number the wire writes.</param>
    /// <param name="exit">The process exit status the CLI maps the code to.</param>
    /// <param name="ring">Whether the code exists in ring mode.</param>
    public CodeSpec(string name, int code, int exit, bool ring)
    {
        Name = name;
        Value = code;
        Exit = exit;
        Ring = ring;
    }

    /// <summary>The code name, such as <c>NOT_OWNER</c>.</summary>
    public string Name { get; }

    /// <summary>The number the wire writes.</summary>
    public int Value { get; }

    /// <summary>The process exit status the CLI maps the code to.</summary>
    public int Exit { get; }

    /// <summary>Whether the code exists in ring mode.</summary>
    public bool Ring { get; }
}

/// <summary>One canonical document table: the members it writes, in order.</summary>
public sealed class DocumentSpec
{
    /// <summary>Creates the table <paramref name="name"/> with its members in wire order.</summary>
    /// <param name="name">The table name, such as <c>ringListDoc</c>.</param>
    /// <param name="members">The members, in the order the wire writes them.</param>
    public DocumentSpec(string name, IReadOnlyList<MemberSpec> members)
    {
        Name = name;
        Members = members;
    }

    /// <summary>The table name, such as <c>ringListDoc</c>.</summary>
    public string Name { get; }

    /// <summary>The members, in the order the wire writes them.</summary>
    public IReadOnlyList<MemberSpec> Members { get; }
}

/// <summary>One member of a canonical document table: its name, its type and when it is written.</summary>
public sealed class MemberSpec
{
    /// <summary>Creates the member <paramref name="name"/> of type <paramref name="type"/>.</summary>
    /// <param name="name">The BSON field name.</param>
    /// <param name="type">The wire type, such as <c>string</c> or <c>array</c>.</param>
    public MemberSpec(string name, string type)
    {
        Name = name;
        Type = type;
    }

    /// <summary>The BSON field name.</summary>
    public string Name { get; }

    /// <summary>The wire type, such as <c>string</c> or <c>array</c>.</summary>
    public string Type { get; }

    /// <summary>Whether the member may be absent.</summary>
    public bool Optional { get; init; }

    /// <summary>Whether the member is written when it is empty.</summary>
    public bool WrittenWhenEmpty { get; init; }

    /// <summary>Whether a present zero is written rather than dropped.</summary>
    public bool PresentZeroWritten { get; init; }

    /// <summary>The type of each element, for an array member.</summary>
    public string? Element { get; init; }

    /// <summary>The document table of each element, for an array of documents.</summary>
    public string? ElementDocument { get; init; }
}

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
using Xunit;

namespace HoardDb.Tests;

/// <summary>Describe, the per-bucket header cache and the SCHEMA_NOT_CURRENT resend, against a scripted node.</summary>
public sealed class BucketCatalogTests
{
    private const int SchemaNotCurrent = 32;
    private const int SeenOffset = 37; // prologue 20, class 1, bucket id 8, declaration version 8

    internal static byte[] RequestId(byte last)
    {
        byte[] id = new byte[16];
        id[0] = 0xD1;
        id[15] = last;
        return id;
    }

    internal static HoardDbOptions Options(FakeNode node, ScramPeer peer) => new()
    {
        Address = node.Address,
        Fingerprint = node.Fingerprint,
        Login = new Login(peer.User, peer.Password, () => DateTimeOffset.UtcNow, ScramPeer.CheapKeys),
        RequestTimeout = TimeSpan.FromSeconds(10),
        DialTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>
    /// A router to the node and the script of its first exchange: the login, then a topology request that is
    /// refused, so every request goes to the seed. The task ends when the script has run.
    /// </summary>
    internal static (RingRouter Router, Task Handshake) Connect(FakeNode node, ScramPeer peer)
    {
        Task handshake = Task.Run(async () =>
        {
            Frame auth = await node.ReadFrameAsync();
            await node.SendAsync(peer.Challenge(auth));
            Frame proof = await node.ReadFrameAsync();
            await node.SendAsync(peer.Accept(proof));
            Frame topology = await node.ReadFrameAsync();
            Assert.Equal(Constants.Opcode.OpRingTopology, topology.Opcode);
            await node.SendAsync(new Frame(AuthOpcode.Error, topology.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 6, ["message"] = "no view" })));
        });
        return (new RingRouter(Options(node, peer)), handshake);
    }

    internal static Frame Described(Frame request, long declVersion, long schemaSeen, ulong bucketId = 0xAB)
    {
        var fields = new List<BsonValue>
        {
            new BsonDocument { ["id"] = 1, ["name"] = "_id_", ["type"] = "string" },
            new BsonDocument { ["id"] = 2, ["name"] = "Name", ["type"] = "string" },
        };
        var body = new BsonDocument
        {
            ["cmd"] = "describe_bucket",
            ["bucket_id"] = bucketId.ToString("x16", System.Globalization.CultureInfo.InvariantCulture),
            ["state"] = "active",
            ["decl_version"] = declVersion,
            ["schema_version_seen"] = schemaSeen,
            ["fields"] = BsonValue.FromArray(fields),
        };
        return new Frame(Constants.Opcode.OpRingReply, request.RequestId, BsonWriter.Write(body));
    }

    private static Frame Refused(Frame request) => new(
        AuthOpcode.Error,
        request.RequestId,
        BsonWriter.Write(new BsonDocument { ["code"] = SchemaNotCurrent, ["message"] = "bucket schema is not current" }));

    internal static Frame Accepted(Frame request) => new(
        Constants.Opcode.OpRingReply,
        request.RequestId,
        BsonWriter.Write(new BsonDocument { ["write_outcome"] = "applied" }));

    internal static RingKeyedRequest Delete(BucketHeader header) => new()
    {
        Write = new RingWrite
        {
            Class = Constants.WriteClass.OpDelete,
            BucketID = header.BucketId,
            DeclVersion = header.DeclVersion,
            SchemaSeen = header.SchemaSeen,
            EncID = [0x01, 0x6B, 0x00],
        },
    };

    private static long SeenIn(Frame keyed) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(keyed.Payload.Slice(SeenOffset, 8));

    [Fact]
    public async Task ARefusalReadsTheHeaderAgainAndResendsUnderTheSameRequestId()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        (RingRouter router, Task handshake) = Connect(node, peer);
        await using RingRouter owned = router;
        var catalog = new BucketCatalog(router);
        byte[] id = RequestId(1);

        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", id, Delete, CancellationToken.None);
        await handshake;
        Frame describe = await node.ReadFrameAsync();
        Assert.Equal(Constants.Opcode.OpRingAdmin, describe.Opcode);
        Assert.Equal("describe_bucket", BsonReader.Read(describe.Payload)["cmd"].AsString());
        await node.SendAsync(Described(describe, declVersion: 1, schemaSeen: 1));

        Frame first = await node.ReadFrameAsync();
        Assert.Equal(Constants.Opcode.OpRingKeyed, first.Opcode);
        Assert.Equal(id, first.RequestId.ToArray());
        Assert.Equal(1, SeenIn(first));
        await node.SendAsync(Refused(first));

        Frame again = await node.ReadFrameAsync();
        Assert.Equal(Constants.Opcode.OpRingAdmin, again.Opcode);
        await node.SendAsync(Described(again, declVersion: 1, schemaSeen: 2));

        Frame resent = await node.ReadFrameAsync();
        Assert.Equal(Constants.Opcode.OpRingKeyed, resent.Opcode);
        Assert.Equal(id, resent.RequestId.ToArray());
        Assert.Equal(2, SeenIn(resent));
        await node.SendAsync(Accepted(resent));

        Assert.Equal("applied", (await sending).WriteOutcome);
        BucketHeader cached = await catalog.HeaderAsync("app", "users", CancellationToken.None);
        Assert.Equal(2, cached.SchemaSeen);
    }

    [Fact]
    public async Task ASecondRefusalInARowIsSurfacedNamingTheFixAndNothingIsSentAfterIt()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        (RingRouter router, Task handshake) = Connect(node, peer);
        await using RingRouter owned = router;
        var catalog = new BucketCatalog(router);

        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", RequestId(2), Delete, CancellationToken.None);
        await handshake;
        await node.SendAsync(Described(await node.ReadFrameAsync(), 1, 1));
        await node.SendAsync(Refused(await node.ReadFrameAsync()));
        await node.SendAsync(Described(await node.ReadFrameAsync(), 1, 2));
        await node.SendAsync(Refused(await node.ReadFrameAsync()));

        SchemaNotCurrentException refusal = await Assert.ThrowsAsync<SchemaNotCurrentException>(() => sending);
        Assert.Contains("app.users", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("describe bucket users in app", refusal.Message, StringComparison.Ordinal);
        Assert.False(await node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(400)), "the driver sent a third time");
    }

    [Fact]
    public async Task TheCacheHoldsExactlyOneEntryPerBucketUsed()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        (RingRouter router, Task handshake) = Connect(node, peer);
        await using RingRouter owned = router;
        var catalog = new BucketCatalog(router);
        Assert.Equal(0, catalog.Count);

        Task<BucketHeader> users = catalog.HeaderAsync("app", "users", CancellationToken.None);
        await handshake;
        await node.SendAsync(Described(await node.ReadFrameAsync(), 1, 1, bucketId: 1));
        Assert.Equal(1UL, (await users).BucketId);

        // A second use of the same bucket is answered from the cache: no frame goes out.
        Assert.Equal(1UL, (await catalog.HeaderAsync("app", "users", CancellationToken.None)).BucketId);
        Assert.False(await node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(400)), "a cached header was described again");
        Assert.Equal(1, catalog.Count);

        Task<BucketHeader> orders = catalog.HeaderAsync("app", "orders", CancellationToken.None);
        await node.SendAsync(Described(await node.ReadFrameAsync(), 1, 1, bucketId: 2));
        Assert.Equal(2UL, (await orders).BucketId);
        Assert.Equal(2, catalog.Count);

        // Describing again replaces the entry rather than adding one.
        Task<BucketHeader> refreshed = catalog.DescribeAsync("app", "users", CancellationToken.None);
        await node.SendAsync(Described(await node.ReadFrameAsync(), 1, 3, bucketId: 1));
        Assert.Equal(3, (await refreshed).SchemaSeen);
        Assert.Equal(2, catalog.Count);
    }
}

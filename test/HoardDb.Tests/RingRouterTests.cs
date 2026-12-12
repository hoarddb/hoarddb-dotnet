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

using System.Security.Cryptography;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Ring;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Tests;

/// <summary>
/// Topology, owner routing, fallback to the next copy and the redial after an idle close, against three
/// scripted nodes. The behaviour is the Go ring client's: a request that never left is tried on the next
/// node, a write that left and was not answered is sent once more to the same node under the same id and
/// never to another copy, and a read that left is tried on the next copy.
/// </summary>
public sealed class RingRouterTests
{
    private static readonly byte[] EncodedId = [0x01, 0x6B, 0x00];

    private static byte[] RequestId(byte last)
    {
        byte[] id = new byte[16];
        id[0] = 0xD2;
        id[15] = last;
        return id;
    }

    private static byte[] Payload() => Keyed.Encode(new RingKeyedRequest
    {
        Write = new RingWrite
        {
            Class = Constants.WriteClass.OpDelete,
            BucketID = 0xAB,
            DeclVersion = 1,
            SchemaSeen = 1,
            EncID = EncodedId,
        },
    });

    private static Frame Accepted(Frame request) => new(
        Constants.Opcode.OpRingReply,
        request.RequestId,
        BsonWriter.Write(new BsonDocument { ["write_outcome"] = "applied" }));

    private static byte[] Blob(Action<MemoryStream> fill)
    {
        using var stream = new MemoryStream();
        fill(stream);
        return stream.ToArray();
    }

    private static void Text(MemoryStream stream, string text)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        stream.Write(Uvarint.Encode((ulong)bytes.Length));
        stream.Write(bytes);
    }

    // The topology reply of a ring whose members are n1, n2, ... in the order of the nodes, every slot ranked by ranking(slot).
    private static byte[] TopologyBody(IReadOnlyList<FakeNode> nodes, Func<int, int[]> ranking, ISet<int> down)
    {
        byte[] members = Blob(stream =>
        {
            stream.Write(Uvarint.Encode((ulong)nodes.Count));
            for (int index = 0; index < nodes.Count; index++)
            {
                stream.WriteByte(down.Contains(index) ? (byte)3 : (byte)2);
                stream.WriteByte(0);
                Text(stream, $"n{index + 1}");
                Text(stream, nodes[index].Address);
                Text(stream, nodes[index].Address);
            }
        });
        byte[] table = Blob(stream =>
        {
            for (int slot = 0; slot < Slot.Count; slot++)
            {
                stream.Write(Uvarint.Encode((ulong)nodes.Count));
                foreach (int rank in ranking(slot))
                {
                    stream.Write(Uvarint.Encode((ulong)rank));
                }
            }
        });
        return BsonWriter.Write(new BsonDocument
        {
            ["epoch"] = 5L,
            ["state_seq"] = 7L,
            ["members"] = BsonValue.FromBinary(0, members),
            ["voters"] = (long)nodes.Count,
            ["table"] = BsonValue.FromBinary(0, table),
            ["databases"] = BsonValue.FromArray([new BsonDocument { ["name"] = "app", ["id"] = 1L, ["rf"] = 2L }]),
        });
    }

    // A node that logs every connection in, answers a topology request and records every keyed frame it is sent.
    private sealed class ScriptedNode : IAsyncDisposable
    {
        private readonly ScramPeer peer;
        private readonly byte[] topology;
        private readonly CancellationTokenSource stop = new();
        private readonly object gate = new();
        private readonly List<string> keyedIds = [];
        private readonly Task pump;
        private int logins;
        private int disposed;

        public ScriptedNode(FakeNode node, ScramPeer peer, byte[] topology)
        {
            Node = node;
            this.peer = peer;
            this.topology = topology;
            pump = Task.Run(PumpAsync);
        }

        public FakeNode Node { get; }

        /// <summary>Decides the answer to a keyed frame; null drops the connection without answering.</summary>
        public Func<Frame, Frame?> OnKeyed { get; set; } = Accepted;

        public int Logins => Volatile.Read(ref logins);

        public int KeyedCount(byte[] id)
        {
            lock (gate)
            {
                return keyedIds.Count(seen => seen == Convert.ToHexString(id));
            }
        }

        public int KeyedTotal
        {
            get
            {
                lock (gate)
                {
                    return keyedIds.Count;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1)
            {
                return;
            }

            await stop.CancelAsync();
            await Node.DisposeAsync();
            await pump;
            stop.Dispose();
        }

        private async Task PumpAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    Frame frame;
                    try
                    {
                        frame = await Node.ReadFrameAsync(stop.Token);
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        continue; // the fake node's own idle guard, not the end of the test
                    }

                    if (frame.Opcode == AuthOpcode.Auth)
                    {
                        await Node.SendAsync(peer.Challenge(frame));
                        Frame proof = await Node.ReadFrameAsync(stop.Token);
                        await Node.SendAsync(peer.Accept(proof));
                        Interlocked.Increment(ref logins);
                    }
                    else if (frame.Opcode == Constants.Opcode.OpRingTopology)
                    {
                        await Node.SendAsync(new Frame(Constants.Opcode.OpRingReply, frame.RequestId, topology));
                    }
                    else if (frame.Opcode == Constants.Opcode.OpRingKeyed)
                    {
                        lock (gate)
                        {
                            keyedIds.Add(Convert.ToHexString(frame.RequestId));
                        }

                        Frame? answer = OnKeyed(frame);
                        if (answer is null)
                        {
                            Node.DropConnections();
                        }
                        else
                        {
                            await Node.SendAsync(answer);
                        }
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The node was disposed under the pump: the test is over.
            }
        }
    }

    private sealed class Cluster : IAsyncDisposable
    {
        private readonly List<ScriptedNode> nodes;

        private Cluster(List<ScriptedNode> nodes, HoardDbOptions options)
        {
            this.nodes = nodes;
            Options = options;
        }

        public HoardDbOptions Options { get; }

        public ScriptedNode this[int index] => nodes[index];

        public static async Task<Cluster> StartAsync(int count, Func<int, int[]> ranking, ISet<int>? down = null)
        {
            var peer = new ScramPeer();
            var fakes = new List<FakeNode>();
            for (int index = 0; index < count; index++)
            {
                fakes.Add(await FakeNode.StartAsync(droppable: true));
            }

            byte[] topology = TopologyBody(fakes, ranking, down ?? new HashSet<int>());
            // One peer for each node: a peer keeps the nonce of the login it is in, and logins to different nodes run at once.
            var scripted = fakes.Select(fake => new ScriptedNode(fake, new ScramPeer(), topology)).ToList();
            var options = new HoardDbOptions
            {
                Address = fakes[0].Address,
                Fingerprints = fakes.Select(fake => fake.Fingerprint).ToList(),
                Login = new Login(peer.User, peer.Password, () => DateTimeOffset.UtcNow, ScramPeer.CheapKeys),
                RequestTimeout = TimeSpan.FromSeconds(10),
                DialTimeout = TimeSpan.FromSeconds(10),
            };
            return new Cluster(scripted, options);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (ScriptedNode node in nodes)
            {
                await node.DisposeAsync();
            }
        }
    }

    // Every slot ranks n2 first, then n1, then n3.
    private static int[] SecondFirst(int slot) => [1, 0, 2];

    [Fact]
    public async Task AWriteLandsOnTheOwnerNode()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(1);

        Frame answer = await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None);

        Assert.Equal(Constants.Opcode.OpRingReply, answer.Opcode);
        Assert.Equal(1, cluster[1].KeyedCount(id));
        Assert.Equal(0, cluster[0].KeyedTotal);
        Assert.Equal(0, cluster[2].KeyedTotal);
        Assert.Equal(0, cluster[2].Node.ConnectionsAccepted);
    }

    [Fact]
    public async Task WhenTheOwnerCannotBeDialledTheNextCopyGetsTheWrite()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await cluster[1].DisposeAsync(); // the owner is gone, and the topology still lists it as active
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(2);

        Frame answer = await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None);

        Assert.Equal(Constants.Opcode.OpRingReply, answer.Opcode);
        Assert.Equal(1, cluster[0].KeyedCount(id));
        Assert.Equal(0, cluster[2].KeyedTotal);
    }

    [Fact]
    public async Task AnOwnerTheTopologyMarksDownIsNotDialledAndTheNextCopyGetsTheWrite()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst, down: new HashSet<int> { 1 });
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(3);

        await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None);

        Assert.Equal(1, cluster[0].KeyedCount(id));
        Assert.Equal(0, cluster[1].Node.ConnectionsAccepted);
    }

    [Fact]
    public async Task ARequestThatNeverLeftOnAConnectionClosedWhileIdleIsRedialledNotResent()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, RequestId(4), Payload(), CancellationToken.None);
        Assert.Equal(2, router.OpenConnections); // the seed and the owner

        cluster[1].Node.DropConnections(); // the server closes the owner's connection after its idle limit
        await WaitForAsync(() => router.OpenConnections == 1);
        byte[] id = RequestId(5);

        Frame answer = await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None);

        Assert.Equal(Constants.Opcode.OpRingReply, answer.Opcode);
        Assert.Equal(2, cluster[1].Logins); // dialled and logged in again
        Assert.Equal(1, cluster[1].KeyedCount(id)); // sent once: it never left before the redial
        Assert.Equal(0, cluster[0].KeyedTotal);
    }

    [Fact]
    public async Task AWriteSentAndNotAnsweredIsSentOnceMoreToTheSameNodeUnderTheSameId()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(6);
        int sent = 0;
        cluster[1].OnKeyed = frame => Interlocked.Increment(ref sent) == 1 ? null : Accepted(frame);

        Frame answer = await router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None);

        Assert.Equal(Constants.Opcode.OpRingReply, answer.Opcode);
        Assert.Equal(2, cluster[1].KeyedCount(id)); // the same id twice: the owner deduplicates it
        Assert.Equal(0, cluster[0].KeyedTotal); // never to another copy
        Assert.Equal(0, cluster[2].KeyedTotal);
    }

    [Fact]
    public async Task AWriteLostTwiceFailsWithItsRequestIdAndIsNeverSentToAnotherCopy()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(7);
        cluster[1].OnKeyed = _ => null;

        UnknownOutcomeException error = await Assert.ThrowsAsync<UnknownOutcomeException>(() =>
            router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), CancellationToken.None));

        Assert.Equal(Convert.ToHexString(id), error.RequestId);
        Assert.Contains(Convert.ToHexString(id), error.Message, StringComparison.Ordinal);
        Assert.Equal(2, cluster[1].KeyedCount(id));
        Assert.Equal(0, cluster[0].KeyedTotal);
    }

    [Fact]
    public async Task AWriteLostTwiceEndsInSecondsAndIsNotResentWithoutBound()
    {
        // Fails fast and named when the resend has no limit: the router would otherwise loop for ever.
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(9);
        cluster[1].OnKeyed = _ => null;
        using var giveUp = new CancellationTokenSource();

        Task<Frame> write = router.RoundTripKeyedAsync("app", "users", EncodedId, write: true, id, Payload(), giveUp.Token);
        try
        {
            await write.WaitAsync(TimeSpan.FromSeconds(8));
        }
        catch (System.TimeoutException) when (!write.IsCompleted)
        {
            giveUp.Cancel();
            Assert.Fail($"a write lost twice was still being sent after 8 s ({cluster[1].KeyedCount(id)} times): the resend is not limited to one");
        }
        catch (Exception) when (write.IsCompleted)
        {
            // the call ended; the next line checks how
        }

        await Assert.ThrowsAsync<UnknownOutcomeException>(() => write);

        Assert.Equal(2, cluster[1].KeyedCount(id));
    }

    [Fact]
    public async Task AReadSentAndNotAnsweredGoesToTheNextCopy()
    {
        await using Cluster cluster = await Cluster.StartAsync(3, SecondFirst);
        await using var router = new RingRouter(cluster.Options);
        byte[] id = RequestId(8);
        cluster[1].OnKeyed = _ => null;

        Frame answer = await router.RoundTripKeyedAsync("app", "users", EncodedId, write: false, id, Payload(), CancellationToken.None);

        Assert.Equal(Constants.Opcode.OpRingReply, answer.Opcode);
        Assert.Equal(1, cluster[1].KeyedCount(id));
        Assert.Equal(1, cluster[0].KeyedCount(id));
    }

    [Fact]
    public async Task OpenConnectionsNeverExceedTheNodesUsed()
    {
        // Slot s ranks node s mod 3 first, so keys spread over all three nodes.
        await using Cluster cluster = await Cluster.StartAsync(3, slot => [slot % 3, (slot + 1) % 3, (slot + 2) % 3]);
        await using var router = new RingRouter(cluster.Options);
        var owners = new HashSet<int> { 0 }; // the seed is always used: the topology comes from it
        var calls = new List<Task>();
        for (byte index = 0; index < 30; index++)
        {
            byte[] encodedId = [0x01, index, 0x00];
            owners.Add(Slot.Of("app", "users", encodedId) % 3);
            calls.Add(router.RoundTripKeyedAsync("app", "users", encodedId, write: true, RequestId((byte)(0x40 + index)), Payload(), CancellationToken.None));
        }

        await Task.WhenAll(calls);

        Assert.True(owners.Count >= 2, "the keys must reach more than one node for this test to mean anything");
        Assert.True(router.OpenConnections <= owners.Count, $"{router.OpenConnections} connections for {owners.Count} nodes");
        Assert.Equal(owners.Count, Enumerable.Range(0, 3).Sum(index => cluster[index].Node.ConnectionsAccepted));
        Assert.All(Enumerable.Range(0, 3), index => Assert.True(cluster[index].Node.ConnectionsAccepted <= 1));
    }

    [Fact]
    public async Task EveryKeyedWriteLandsOnTheNodeThatOwnsItsOwnSlot()
    {
        // Slot s ranks node s mod 3 first, so a key sent to the owner of a neighbouring slot lands on the wrong node.
        await using Cluster cluster = await Cluster.StartAsync(3, slot => [slot % 3, (slot + 1) % 3, (slot + 2) % 3]);
        await using var router = new RingRouter(cluster.Options);
        for (byte index = 0; index < 30; index++)
        {
            byte[] encodedId = [0x01, index, 0x00];
            byte[] id = RequestId((byte)(0x80 + index));
            await router.RoundTripKeyedAsync("app", "users", encodedId, write: true, id, Payload(), CancellationToken.None);

            int owner = Slot.Of("app", "users", encodedId) % 3;
            Assert.Equal(1, cluster[owner].KeyedCount(id));
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition(), "the condition did not hold within 5 s");
    }
}

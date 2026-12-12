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

/// <summary>
/// The resend of the refusals that pass by themselves (NO_QUORUM, LEASE_LAPSED, DECL_UNAVAILABLE,
/// UNAVAILABLE) under the same request id until RequestTimeout, with the time source faked so no test waits.
/// </summary>
public sealed class RetryTests
{
    private static readonly HashSet<int> Retried = [6, 22, 24, 34];

    /// <summary>A clock that moves by the wait it is asked for, and remembers every wait.</summary>
    private sealed class FakeClock : RetryClock
    {
        private TimeSpan now;

        public List<TimeSpan> Waits { get; } = [];

        internal override TimeSpan Now => now;

        internal override Task DelayAsync(TimeSpan wait, CancellationToken cancellation)
        {
            Waits.Add(wait);
            now += wait;
            return Task.CompletedTask;
        }

        internal override TimeSpan Jitter(TimeSpan limit) => limit;
    }

    public static IEnumerable<object[]> RetriedCodes() => Retried.Select(code => new object[] { code });

    private static Frame Refusal(Frame request, int code) => new(
        AuthOpcode.Error,
        request.RequestId,
        BsonWriter.Write(new BsonDocument { ["code"] = code, ["message"] = $"refused with {code}" }));

    private static HoardDbOptions Short(FakeNode node, ScramPeer peer, TimeSpan timeout)
    {
        HoardDbOptions options = BucketCatalogTests.Options(node, peer);
        options.RequestTimeout = timeout;
        return options;
    }

    // Serves a bucket's describe, then answers each keyed frame with the next code; null answers it with success.
    private static async Task<List<Frame>> ServeAsync(FakeNode node, Task handshake, IReadOnlyList<int?> answers)
    {
        await handshake;
        await node.SendAsync(BucketCatalogTests.Described(await node.ReadFrameAsync(), 1, 1));
        var seen = new List<Frame>();
        foreach (int? code in answers)
        {
            Frame keyed = await node.ReadFrameAsync();
            seen.Add(keyed);
            await node.SendAsync(code is { } refused ? Refusal(keyed, refused) : BucketCatalogTests.Accepted(keyed));
        }

        return seen;
    }

    [Fact]
    public void ExactlyTheFourPassingRefusalsAreRetriedAndNoOtherCodeInTheCodeTable()
    {
        var table = new HashSet<int>(Enumerable.Range(0, 64));
        foreach (CodeSpec spec in Codes.Registered)
        {
            table.Add(spec.Value);
        }

        table.Add(100000);
        foreach (int code in table.Order())
        {
            Assert.Equal(Retried.Contains(code), RetryPolicy.Retries(code));
        }

        Assert.Equal(Retried.Order(), table.Where(RetryPolicy.Retries).Order());
    }

    [Theory]
    [MemberData(nameof(RetriedCodes))]
    public async Task APassingRefusalIsResentUnderTheSameRequestIdAfterTheBackoff(int code)
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        var clock = new FakeClock();
        await using var router = new RingRouter(Short(node, peer, TimeSpan.FromSeconds(30)));
        var catalog = new BucketCatalog(router, clock);
        byte[] id = BucketCatalogTests.RequestId(7);

        Task handshakeScript = HandshakeAsync(node, peer);
        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", id, BucketCatalogTests.Delete, CancellationToken.None);
        Task<List<Frame>> served = ServeAsync(node, handshakeScript, [code, code, null]);

        Assert.Equal("applied", (await sending).WriteOutcome);
        List<Frame> seen = await served;
        Assert.Equal(3, seen.Count);
        Assert.All(seen, frame => Assert.Equal(id, frame.RequestId.ToArray()));
        Assert.Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)], clock.Waits);
    }

    [Fact]
    public async Task TheWaitDoublesFromOneHundredMillisecondsAndStopsGrowingAtFiveSeconds()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        var clock = new FakeClock();
        await using var router = new RingRouter(Short(node, peer, TimeSpan.FromMinutes(5)));
        var catalog = new BucketCatalog(router, clock);
        Task handshake = HandshakeAsync(node, peer);
        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", BucketCatalogTests.RequestId(8), BucketCatalogTests.Delete, CancellationToken.None);
        Task<List<Frame>> served = ServeAsync(node, handshake, [22, 24, 34, 6, 22, 24, 34, 6, null]);

        await sending;
        await served;
        long[] ms = clock.Waits.Select(wait => (long)wait.TotalMilliseconds).ToArray();
        Assert.Equal([100L, 200, 400, 800, 1600, 3200, 5000, 5000], ms);
    }

    [Fact]
    public async Task WhenRequestTimeoutPassesTheErrorNamesTheLastRefusalAndTheFix()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        var clock = new FakeClock();
        await using var router = new RingRouter(Short(node, peer, TimeSpan.FromSeconds(1)));
        var catalog = new BucketCatalog(router, clock);
        Task handshake = HandshakeAsync(node, peer);
        byte[] id = BucketCatalogTests.RequestId(9);
        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", id, BucketCatalogTests.Delete, CancellationToken.None);
        Task<List<Frame>> served = ServeAsync(node, handshake, [22, 22, 22, 22]);

        HoardDb.TimeoutException error = await Assert.ThrowsAsync<HoardDb.TimeoutException>(() => sending);
        Assert.Equal(4, (await served).Count);
        Assert.Contains("NO_QUORUM", error.Message, StringComparison.Ordinal);
        Assert.Contains("refused with 22", error.Message, StringComparison.Ordinal);
        Assert.Contains("RequestTimeout", error.Message, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexString(id), error.Message, StringComparison.Ordinal);
        Assert.True(clock.Waits.Sum(wait => wait.TotalMilliseconds) <= 1000, "the driver waited past RequestTimeout");
        Assert.False(await node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)), "the driver sent after RequestTimeout");
    }

    [Fact]
    public async Task AnyOtherRefusalIsSurfacedAtOnceAndNeverResent()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        var clock = new FakeClock();
        await using var router = new RingRouter(Short(node, peer, TimeSpan.FromSeconds(30)));
        var catalog = new BucketCatalog(router, clock);
        Task handshake = HandshakeAsync(node, peer);
        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", BucketCatalogTests.RequestId(10), BucketCatalogTests.Delete, CancellationToken.None);
        Task<List<Frame>> served = ServeAsync(node, handshake, [4]);

        HoardDbException error = await Assert.ThrowsAnyAsync<HoardDbException>(() => sending);
        await served;
        Assert.Contains("INVALID_ARGUMENT", error.Message, StringComparison.Ordinal);
        Assert.Empty(clock.Waits);
        Assert.False(await node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)), "the driver resent a refusal that is not retried");
    }

    [Fact]
    public async Task ASchemaResendAndAPassingRefusalComposeUnderOneRequestId()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        var clock = new FakeClock();
        await using var router = new RingRouter(Short(node, peer, TimeSpan.FromSeconds(30)));
        var catalog = new BucketCatalog(router, clock);
        Task handshake = HandshakeAsync(node, peer);
        byte[] id = BucketCatalogTests.RequestId(11);
        Task<Reply> sending = catalog.SendKeyedAsync("app", "users", id, BucketCatalogTests.Delete, CancellationToken.None);

        await handshake;
        await node.SendAsync(BucketCatalogTests.Described(await node.ReadFrameAsync(), 1, 1));
        await node.SendAsync(Refusal(await node.ReadFrameAsync(), 32));
        await node.SendAsync(BucketCatalogTests.Described(await node.ReadFrameAsync(), 1, 2));
        await node.SendAsync(Refusal(await node.ReadFrameAsync(), 22));
        Frame last = await node.ReadFrameAsync();
        Assert.Equal(id, last.RequestId.ToArray());
        await node.SendAsync(BucketCatalogTests.Accepted(last));

        Assert.Equal("applied", (await sending).WriteOutcome);
        Assert.Single(clock.Waits);
    }

    private static async Task HandshakeAsync(FakeNode node, ScramPeer peer)
    {
        Frame auth = await node.ReadFrameAsync();
        await node.SendAsync(peer.Challenge(auth));
        Frame proof = await node.ReadFrameAsync();
        await node.SendAsync(peer.Accept(proof));
        Frame topology = await node.ReadFrameAsync();
        await node.SendAsync(new Frame(AuthOpcode.Error, topology.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 6, ["message"] = "no view" })));
    }
}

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

using System.Diagnostics;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Trust;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Tests;

/// <summary>
/// A connection against a TLS server that has a real ed25519 certificate: the trust decision in the handshake, the
/// login on the wire, replies matched by request id, and a cancelled call that leaves the connection alone.
/// </summary>
public sealed class LinkTests
{
    private const int Request = 0x30;
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(400);

    private static HoardDbOptions Options(FakeNode node, ScramPeer peer, Action? onDerive = null) => new()
    {
        Address = node.Address,
        Login = new Login(peer.User, peer.Password, () => DateTimeOffset.UtcNow, (password, salt, parameters) =>
        {
            onDerive?.Invoke();
            return ScramPeer.CheapKeys(password, salt, parameters);
        }),
        RequestTimeout = TimeSpan.FromSeconds(10),
        DialTimeout = TimeSpan.FromSeconds(10),
    };

    // The node's side of a good login.
    private static async Task ServeLoginAsync(FakeNode node, ScramPeer peer)
    {
        Frame auth = await node.ReadFrameAsync();
        Assert.Equal(AuthOpcode.Auth, auth.Opcode);
        await node.SendAsync(peer.Challenge(auth));
        Frame proof = await node.ReadFrameAsync();
        Assert.True(peer.ProofChecks(proof));
        await node.SendAsync(peer.Accept(proof));
    }

    private static byte[] Id(int number)
    {
        byte[] id = new byte[16];
        id[15] = (byte)number;
        return id;
    }

    private static byte[] Body(string text) => BsonWriter.Write(new BsonDocument { ["text"] = text });

    private static string TextOf(Frame frame) => BsonReader.Read(frame.Payload)["text"].AsString();

    private static async Task<(Link Link, Task Login)> ConnectedAsync(FakeNode node, ScramPeer peer, HoardDbOptions options)
    {
        Task login = ServeLoginAsync(node, peer);
        Link link = await Link.ConnectAsync(options, CancellationToken.None);
        await login;
        return (link, login);
    }

    [Fact]
    public async Task APinThatMatchesConnectsAndLogsIn()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;

        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            Assert.True(link.IsUp);
            Assert.Equal("test-1.2", link.Info.ServerVersion);

            Task<Frame> call = link.RoundTripAsync(Request, Id(1), Body("ping"), CancellationToken.None);
            Frame seen = await node.ReadFrameAsync();
            Assert.Equal(Request, seen.Opcode);
            await node.SendAsync(ScramPeer.Reply(seen, Request, BsonReader.Read(seen.Payload)));
            Assert.Equal("ping", TextOf(await call));
        }
    }

    [Fact]
    public async Task APinThatMissesIsRefusedBeforeAnyPasswordWork()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        int derivations = 0;
        HoardDbOptions options = Options(node, peer, () => derivations++);
        options.Fingerprint = "SHA256:" + new string('0', 64);

        TrustException refusal = await Assert.ThrowsAsync<TrustException>(() => Link.ConnectAsync(options, CancellationToken.None));
        Assert.Equal(TrustFailure.PinMismatch, refusal.Failure);
        Assert.Equal(node.Fingerprint, refusal.PresentedFingerprint);
        Assert.Contains(node.Fingerprint, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("SHA256:" + new string('0', 64) + " is pinned", refusal.Message, StringComparison.Ordinal);
        Assert.False(await node.ReceivedAnythingAsync(Quiet), "the driver sent bytes after the handshake it refused");
        Assert.Equal(0, derivations);
    }

    [Fact]
    public async Task KnownServersOverridesInsecureOnTheWire()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        string file = Path.Combine(Directory.CreateTempSubdirectory("hoarddb-known-").FullName, "known_servers");
        KnownServers recorded = KnownServers.Open(file);
        recorded.Trust(node.Address, new byte[32]);
        HoardDbOptions options = Options(node, peer);
        options.Insecure = true;
        options.KnownServers = file;

        TrustException refusal = await Assert.ThrowsAsync<TrustException>(() => Link.ConnectAsync(options, CancellationToken.None));
        Assert.Equal(TrustFailure.KeyChanged, refusal.Failure);
        Assert.False(await node.ReceivedAnythingAsync(Quiet));

        recorded.Replace(node.Address, node.PublicKey);
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            Assert.True(link.IsUp);
        }
    }

    [Fact]
    public async Task InsecureAloneConnects()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Insecure = true;

        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            Assert.True(link.IsUp);
        }
    }

    [Fact]
    public async Task NoTrustOptionIsRefusedBeforeAnythingIsDialled()
    {
        var options = new HoardDbOptions { Address = "127.0.0.1:1", User = "admin", Password = "secret" };

        TrustException refusal = await Assert.ThrowsAsync<TrustException>(() => Link.ConnectAsync(options, CancellationToken.None));
        Assert.Equal(TrustFailure.NoPolicy, refusal.Failure);
        Assert.Contains("Set Fingerprint", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedLoginIsReportedAndLeavesNoConnection()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;

        Task<Link> connecting = Link.ConnectAsync(options, CancellationToken.None);
        Frame auth = await node.ReadFrameAsync();
        await node.SendAsync(ScramPeer.Fail(auth, 1));

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(() => connecting);
        Assert.Equal(AuthenticationFailure.Rejected, refusal.Kind);
        Assert.Contains("\"admin\"", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepliesAreMatchedByRequestIdWhateverTheirOrder()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            Task<Frame>[] calls = [.. Enumerable.Range(1, 3).Select(number =>
                link.RoundTripAsync(Request, Id(number), Body($"call {number}"), CancellationToken.None))];
            var arrived = new List<Frame>();
            for (int count = 0; count < 3; count++)
            {
                arrived.Add(await node.ReadFrameAsync());
            }

            foreach (Frame frame in Enumerable.Reverse(arrived))
            {
                await node.SendAsync(ScramPeer.Reply(frame, Request, new BsonDocument { ["text"] = "answer to " + TextOf(frame) }));
            }

            string[] answers = [.. (await Task.WhenAll(calls)).Select(TextOf)];
            Assert.Equal(["answer to call 1", "answer to call 2", "answer to call 3"], answers);
        }
    }

    [Fact]
    public async Task ACancelledCallEndsTheCallAndNotTheConnection()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            using var cancel = new CancellationTokenSource();
            Task<Frame> abandoned = link.RoundTripAsync(Request, Id(1), Body("abandoned"), cancel.Token);
            Frame lost = await node.ReadFrameAsync();
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
            Assert.True(link.IsUp);

            // The server answers the abandoned call late, then a live one: the late reply is dropped, not delivered to the next call.
            Task<Frame> live = link.RoundTripAsync(Request, Id(2), Body("live"), CancellationToken.None);
            Frame next = await node.ReadFrameAsync();
            await node.SendAsync(ScramPeer.Reply(lost, Request, new BsonDocument { ["text"] = "late" }));
            await node.SendAsync(ScramPeer.Reply(next, Request, new BsonDocument { ["text"] = "on time" }));
            Assert.Equal("on time", TextOf(await live));
            Assert.True(link.IsUp);

            // The same id may be used again once its call has ended.
            Task<Frame> reused = link.RoundTripAsync(Request, Id(1), Body("again"), CancellationToken.None);
            Frame again = await node.ReadFrameAsync();
            await node.SendAsync(ScramPeer.Reply(again, Request, new BsonDocument { ["text"] = "reused" }));
            Assert.Equal("reused", TextOf(await reused));
        }
    }

    [Fact]
    public async Task ACallWithNoAnswerTimesOutNamingTheRequestIdAndLeavesTheConnectionOpen()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;
        options.RequestTimeout = TimeSpan.FromSeconds(1); // far from any scheduling jitter; no assertion reads the elapsed time
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            Task<Frame> silent = link.RoundTripAsync(Request, Id(7), Body("silent"), CancellationToken.None);
            await node.ReadFrameAsync();

            TimeoutException timeout = await Assert.ThrowsAsync<TimeoutException>(() => silent);
            Assert.Contains(Convert.ToHexString(Id(7)), timeout.Message, StringComparison.Ordinal);
            Assert.Contains("same request id", timeout.Message, StringComparison.Ordinal);
            Assert.True(link.IsUp);
        }
    }

    [Fact]
    public async Task ARequestTimeoutOfHalfASecondEndsASilentCallInSecondsAndNotNever()
    {
        // Fails fast and named when RequestTimeout is not applied: the call would otherwise wait for ever.
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;
        options.RequestTimeout = TimeSpan.FromMilliseconds(500);
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            using var giveUp = new CancellationTokenSource();
            Task<Frame> silent = link.RoundTripAsync(Request, Id(8), Body("silent"), giveUp.Token);
            await node.ReadFrameAsync();

            try
            {
                await silent.WaitAsync(TimeSpan.FromSeconds(8));
            }
            catch (System.TimeoutException) when (!silent.IsCompleted)
            {
                giveUp.Cancel();
                Assert.Fail("a call with RequestTimeout 0.5 s was still waiting after 8 s: RequestTimeout is not applied");
            }
            catch (Exception) when (silent.IsCompleted)
            {
                // the call ended; the next line checks how
            }

            await Assert.ThrowsAsync<TimeoutException>(() => silent);
        }
    }

    [Fact]
    public async Task ARequestIdAlreadyInFlightIsRefusedNamingTheFix()
    {
        await using FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        HoardDbOptions options = Options(node, peer);
        options.Fingerprint = node.Fingerprint;
        (Link link, _) = await ConnectedAsync(node, peer, options);
        await using (link)
        {
            using var cancel = new CancellationTokenSource();
            Task<Frame> first = link.RoundTripAsync(Request, Id(1), Body("one"), cancel.Token);
            await node.ReadFrameAsync();

            InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => link.RoundTripAsync(Request, Id(1), Body("two"), CancellationToken.None));
            Assert.Contains("own request id", refusal.Message, StringComparison.Ordinal);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        }
    }

    [Fact]
    public async Task AConnectionThatEndsWakesTheCallsWaitingOnIt()
    {
        var peer = new ScramPeer();
        Link link;
        Task<Frame> waiting;
        await using (FakeNode node = await FakeNode.StartAsync())
        {
            HoardDbOptions options = Options(node, peer);
            options.Fingerprint = node.Fingerprint;
            (link, _) = await ConnectedAsync(node, peer, options);
            waiting = link.RoundTripAsync(Request, Id(1), Body("in flight"), CancellationToken.None);
            await node.ReadFrameAsync();
        }

        ConnectionEndedException ended = await Assert.ThrowsAsync<ConnectionEndedException>(() => waiting);
        Assert.Contains("same request id", ended.Message, StringComparison.Ordinal);
        Assert.False(link.IsUp);
        await link.DisposeAsync();
    }
}

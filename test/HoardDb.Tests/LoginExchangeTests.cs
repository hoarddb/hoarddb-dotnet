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

/// <summary>The rows of the login exchange (handbook auth.md sections 1 to 4), run against a scripted server.</summary>
public sealed class LoginExchangeTests
{
    private const string NodeOne = "node-one:7433";
    private const string NodeTwo = "node-two:7433";

    private static Frame AuthFrame(byte[]? payload = null) => new(AuthOpcode.Auth, new byte[16], payload ?? []);

    [Fact]
    public async Task SuccessReturnsWhatTheServerToldAndDerivesOnce()
    {
        var peer = new ScramPeer();
        var clock = new Clock();
        var login = clock.Login(peer);
        var first = new Script(peer);

        LoginInfo info = await login.ExchangeAsync(first, NodeOne, CancellationToken.None);
        Assert.Equal("test-1.2", info.ServerVersion);
        Assert.Equal(1, info.ProtocolVersion);
        Assert.Equal(["alpha", "beta"], info.Capabilities);
        Assert.Equal(12, info.PasswordMinLength);
        Assert.True(first.ProofVerified);
        Assert.Equal(1, clock.Derivations);

        // A second connection, to another node, proves itself from the kept keys.
        var second = new Script(peer);
        await login.ExchangeAsync(second, NodeTwo, CancellationToken.None);
        Assert.True(second.ProofVerified);
        Assert.Equal(1, clock.Derivations);
    }

    [Fact]
    public async Task TheOpeningFrameCarriesNoPasswordAndNamesTheMechanism()
    {
        var peer = new ScramPeer();
        var script = new Script(peer);
        await new Clock().Login(peer).ExchangeAsync(script, NodeOne, CancellationToken.None);

        (int opcode, BsonDocument body) = script.Sent[0];
        Assert.Equal(AuthOpcode.Auth, opcode);
        Assert.Equal("scram-argon2id", body["mechanism"].AsString());
        Assert.StartsWith("n,,n=admin,r=", body["message"].AsString(), StringComparison.Ordinal);
        Assert.Equal(1L, body["protocol_version"].AsInt64());
        Assert.Empty(body["capabilities"].AsArray());
        Assert.Equal("hoarddb-dotnet", body["client"].AsString());
        Assert.False(body.ContainsKey("password"));
        Assert.False(body.ContainsKey("username"));
        Assert.All(script.Sent, sent => Assert.DoesNotContain(peer.Password, BsonDump.Text(sent.Body), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, AuthenticationFailure.Rejected, true)]
    [InlineData(5, AuthenticationFailure.ProtocolMismatch, true)]
    [InlineData(9, AuthenticationFailure.ExchangeBroken, true)]
    public async Task ARefusalThatEndsTheLoginIsNeverSentAgain(int reason, AuthenticationFailure kind, bool ends)
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);
        var refusing = new Script(peer) { FailAtFirst = reason };

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(refusing, NodeOne, CancellationToken.None));
        Assert.Equal(kind, refusal.Kind);
        Assert.Equal(reason, refusal.Reason);
        Assert.Contains("invalid username or password", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(ends, refusal.IsFinal);

        var untouched = new Script(peer);
        AuthenticationException again = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(untouched, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.Ended, again.Kind);
        Assert.Empty(untouched.Sent);
    }

    [Fact]
    public async Task ARefusedProofEndsTheLoginToo()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);
        var refusing = new Script(peer) { FailAtProof = 1 };

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(refusing, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.Rejected, refusal.Kind);
        Assert.Contains(peer.User, refusal.Message, StringComparison.Ordinal);

        var untouched = new Script(peer);
        await Assert.ThrowsAsync<AuthenticationException>(() => login.ExchangeAsync(untouched, NodeOne, CancellationToken.None));
        Assert.Empty(untouched.Sent);
    }

    [Fact]
    public async Task AnEmptyAuthFailIsCredentials()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);
        var refusing = new Script(peer) { EmptyFailAtFirst = true };

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(refusing, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.Rejected, refusal.Kind);
        Assert.Equal(1, refusal.Reason);
    }

    [Fact]
    public async Task RateLimitedHoldsTheLoginOffForFiveSecondsAndSendsNothingMeanwhile()
    {
        var peer = new ScramPeer();
        var clock = new Clock();
        var login = clock.Login(peer);
        var limited = new Script(peer) { FailAtFirst = 6 };

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(limited, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.RateLimited, refusal.Kind);
        Assert.False(refusal.IsFinal);

        var held = new Script(peer);
        AuthenticationException holding = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(held, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.HoldingOff, holding.Kind);
        Assert.Empty(held.Sent);

        clock.Advance(TimeSpan.FromSeconds(5));
        var released = new Script(peer);
        await login.ExchangeAsync(released, NodeOne, CancellationToken.None);
        Assert.True(released.ProofVerified);
    }

    [Theory]
    [InlineData(7, AuthenticationFailure.AlreadyAuthenticated)]
    [InlineData(8, AuthenticationFailure.ServerUnavailable)]
    [InlineData(42, AuthenticationFailure.Refused)]
    public async Task OtherRefusalsFailOnlyThisDial(int reason, AuthenticationFailure kind)
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(peer) { FailAtFirst = reason }, NodeOne, CancellationToken.None));
        Assert.Equal(kind, refusal.Kind);
        Assert.Equal(reason, refusal.Reason);
        if (reason == 42)
        {
            Assert.Contains("UNKNOWN(42)", refusal.Message, StringComparison.Ordinal);
        }

        var next = new Script(peer);
        await login.ExchangeAsync(next, NodeOne, CancellationToken.None);
        Assert.True(next.ProofVerified);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnAuthOkThatDoesNotProveTheServerEndsTheSession(bool omit, bool wrong)
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);
        var forged = new Script(peer) { OmitServerFinal = omit, WrongServerFinal = wrong };

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(forged, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.ServerProofFailed, refusal.Kind);
        Assert.Contains(NodeOne, refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing was sent after the login", refusal.Message, StringComparison.Ordinal);

        var untouched = new Script(peer);
        AuthenticationException again = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(untouched, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.ServerProofFailed, again.Kind);
        Assert.Empty(untouched.Sent);
    }

    [Fact]
    public async Task AnUnsuccessfulAuthOkWithAGoodSignatureIsRejectedWithoutEndingTheLogin()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(peer) { Unsuccessful = true }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.Rejected, refusal.Kind);
        Assert.Contains("the account is locked", refusal.Message, StringComparison.Ordinal);

        var next = new Script(peer);
        await login.ExchangeAsync(next, NodeOne, CancellationToken.None);
        Assert.True(next.ProofVerified);
    }

    [Fact]
    public async Task AnErrorFrameInPlaceOfTheChallengeIsReportedWithTheServersText()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(peer) { ErrorAtFirst = "connection limit reached" }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.UnexpectedReply, refusal.Kind);
        Assert.Contains("connection limit reached", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChallengeOutsideTheWindowIsRefusedBeforeAnythingIsDerived()
    {
        var peer = new ScramPeer { Parameters = new ScramParameters(3, 1024, 4) };
        var clock = new Clock();
        var login = clock.Login(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(peer), NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.ChallengeRefused, refusal.Kind);
        Assert.Contains("1024 KiB", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, clock.Derivations);
    }

    [Fact]
    public async Task ALoginWithoutAPasswordSendsNothing()
    {
        var peer = new ScramPeer();
        var login = new Login("admin", string.Empty);
        var untouched = new Script(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(untouched, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.NoCredentials, refusal.Kind);
        Assert.Contains("HoardDbOptions.Password", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(untouched.Sent);
    }

    [Fact]
    public async Task AChangedSaltFailsOneDialThenEndsTheLoginAfterTheGraceOrFromASecondNode()
    {
        var peer = new ScramPeer();
        var clock = new Clock();
        var login = clock.Login(peer);
        await login.ExchangeAsync(new Script(peer), NodeOne, CancellationToken.None);

        var changed = new ScramPeer(seed: 9);
        AuthenticationException lagging = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.LaggingNode, lagging.Kind);
        Assert.Contains("no proof was sent", lagging.Message, StringComparison.Ordinal);

        // The node catches up: the next login on the derived salt works and forgets the sighting.
        await login.ExchangeAsync(new Script(peer), NodeOne, CancellationToken.None);
        await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeOne, CancellationToken.None));
        clock.Advance(TimeSpan.FromSeconds(4));
        AuthenticationException stillLagging = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.LaggingNode, stillLagging.Kind);

        clock.Advance(TimeSpan.FromSeconds(5));
        AuthenticationException changedPassword = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.PasswordChanged, changedPassword.Kind);
        Assert.Contains("the password for user \"admin\" changed", changedPassword.Message, StringComparison.OrdinalIgnoreCase);

        var untouched = new Script(peer);
        AuthenticationException ended = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(untouched, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.PasswordChanged, ended.Kind);
        Assert.Empty(untouched.Sent);
        Assert.Equal(1, clock.Derivations);
    }

    [Fact]
    public async Task TheSameChangedSaltFromASecondNodeEndsTheLoginAtOnce()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);
        await login.ExchangeAsync(new Script(peer), NodeOne, CancellationToken.None);

        var changed = new ScramPeer(seed: 9);
        await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeOne, CancellationToken.None));
        AuthenticationException second = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(changed) { NoProof = true }, NodeTwo, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.PasswordChanged, second.Kind);
    }

    [Fact]
    public async Task AFrameThatIsNotAChallengeNorAFailureIsNamedByItsOpcode()
    {
        var peer = new ScramPeer();
        var login = new Clock().Login(peer);

        AuthenticationException refusal = await Assert.ThrowsAsync<AuthenticationException>(
            () => login.ExchangeAsync(new Script(peer) { OpcodeAtFirst = 0x30 }, NodeOne, CancellationToken.None));
        Assert.Equal(AuthenticationFailure.UnexpectedReply, refusal.Kind);
        Assert.Contains("opcode 48", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>A clock a test moves, and a cheap derivation that counts its calls.</summary>
    private sealed class Clock
    {
        private DateTimeOffset instant = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

        public int Derivations { get; private set; }

        public void Advance(TimeSpan by) => instant += by;

        public Login Login(ScramPeer peer) => new(
            peer.User,
            peer.Password,
            () => instant,
            (password, salt, parameters) =>
            {
                Derivations++;
                return ScramPeer.CheapKeys(password, salt, parameters);
            });
    }

    /// <summary>The server's side, as one scripted connection.</summary>
    private sealed class Script(ScramPeer peer) : IFrameExchange
    {
        public List<(int Opcode, BsonDocument Body)> Sent { get; } = [];

        public int FailAtFirst { get; init; }

        public bool EmptyFailAtFirst { get; init; }

        public int FailAtProof { get; init; }

        public string? ErrorAtFirst { get; init; }

        public int OpcodeAtFirst { get; init; }

        public bool OmitServerFinal { get; init; }

        public bool WrongServerFinal { get; init; }

        public bool Unsuccessful { get; init; }

        public bool NoProof { get; init; }

        public bool ProofVerified { get; private set; }

        public Task<Frame> DoAsync(int opcode, BsonDocument request, CancellationToken cancellation)
        {
            Sent.Add((opcode, request));
            Frame sent = new(opcode, new byte[16], BsonWriter.Write(request));
            if (opcode == AuthOpcode.Auth)
            {
                if (EmptyFailAtFirst)
                {
                    return Task.FromResult(ScramPeer.EmptyFail(sent));
                }

                if (FailAtFirst != 0)
                {
                    return Task.FromResult(ScramPeer.Fail(sent, FailAtFirst));
                }

                if (ErrorAtFirst is not null)
                {
                    return Task.FromResult(ScramPeer.Reply(sent, AuthOpcode.Error, new BsonDocument { ["code"] = 13, ["message"] = ErrorAtFirst }));
                }

                if (OpcodeAtFirst != 0)
                {
                    return Task.FromResult(ScramPeer.Reply(sent, OpcodeAtFirst, new BsonDocument()));
                }

                return Task.FromResult(peer.Challenge(sent));
            }

            if (NoProof)
            {
                throw new InvalidOperationException("The driver sent a proof although the challenge did not fit its keys.");
            }

            if (FailAtProof != 0)
            {
                return Task.FromResult(ScramPeer.Fail(sent, FailAtProof));
            }

            ProofVerified = peer.ProofChecks(sent);
            return Task.FromResult(peer.Accept(sent, OmitServerFinal, WrongServerFinal, !Unsuccessful));
        }
    }
}

/// <summary>Renders a document's strings for a search for secrets.</summary>
internal static class BsonDump
{
    public static string Text(BsonDocument document) =>
        string.Join('\n', document.Select(pair => pair.Key + "=" + (pair.Value.Type == BsonType.String ? pair.Value.AsString() : pair.Value.Type.ToString())));
}

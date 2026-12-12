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
using System.Security.Cryptography;
using System.Text;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// One account's credential for the challenge-response login (scram-argon2id). It derives the account's
/// keys with Argon2id once, at the first challenge any node sends, and wipes its copy of the password
/// at once; every later connection, to any member and from any client that shares it, proves itself with
/// the kept keys. A connection is used only after the node has proved that it holds the account's
/// credential. Make one per account per process and pass it as <see cref="HoardDbOptions.Login"/>: the
/// derivation costs about 100 ms and 64 MiB, which a shared Login pays once.
/// </summary>
/// <remarks>
/// A Login ends, and every later dial with it fails at once without a round trip, when a server refuses
/// its credentials, when a server cannot prove it holds the credential, or when the password changed.
/// Make a new Login with the new password to log in again. It is safe for concurrent use.
/// </remarks>
public sealed class Login
{
    /// <summary>How long a node may challenge with a salt other than the derived one before the password is judged changed.</summary>
    internal static readonly TimeSpan LagGrace = TimeSpan.FromSeconds(5);

    /// <summary>How long no AUTH is sent after RATE_LIMITED: the refusal checked no credential, and a login per pool slot is the loop the handbook forbids.</summary>
    internal static readonly TimeSpan RateLimitedHold = TimeSpan.FromSeconds(5);

    private const string Mechanism = "scram-argon2id";
    private const string ClientName = "hoarddb-dotnet";
    private const int ClientNonceBytes = 24;
    private const int MaxUserBytes = 1021;

    private readonly object gate = new();
    private readonly SemaphoreSlim deriveSlot = new(1, 1);
    private readonly Func<DateTimeOffset> now;
    private readonly Func<byte[], byte[], ScramParameters, ScramKeys> derive;
    private readonly string? unusable;
    private byte[]? password;
    private DerivedKeys? keys;
    private ForeignSighting? sighting;
    private AuthenticationException? ended;
    private AuthenticationException? held;
    private DateTimeOffset holdUntil;

    /// <summary>Creates the login of <paramref name="user"/> with <paramref name="password"/>. It copies the password and wipes its copy after the one derivation.</summary>
    /// <param name="user">The account name.</param>
    /// <param name="password">The account's password; the caller's own string cannot be wiped.</param>
    public Login(string user, string password)
        : this(user, password, () => DateTimeOffset.UtcNow, Scram.Derive)
    {
    }

    /// <summary>The seam the tests use: a clock they control and a cheap derivation.</summary>
    internal Login(
        string user,
        string password,
        Func<DateTimeOffset> now,
        Func<byte[], byte[], ScramParameters, ScramKeys> derive)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(password);
        User = user;
        this.now = now;
        this.derive = derive;
        unusable = UnusableReason(user, password);
        this.password = Encoding.UTF8.GetBytes(password);
    }

    /// <summary>The account the login logs in as.</summary>
    public string User { get; }

    /// <summary>Names the account and never the password, so a Login is safe to log.</summary>
    public override string ToString() => $"Login{{user=\"{User}\"}}";

    /// <summary>
    /// What a login attempt would meet before anything is dialled: null when it would run an exchange now,
    /// otherwise why not (it ended, it holds off, or it can never log in). A caller that dials asks first, so an ended login costs no connection.
    /// </summary>
    internal AuthenticationException? Ready()
    {
        if (unusable is not null)
        {
            return new AuthenticationException(AuthenticationFailure.NoCredentials, unusable);
        }

        lock (gate)
        {
            if (ended is not null)
            {
                return ended.Kind is AuthenticationFailure.PasswordChanged or AuthenticationFailure.ServerProofFailed
                    ? new AuthenticationException(ended.Kind, ended.Message, ended.Reason)
                    : new AuthenticationException(
                        AuthenticationFailure.Ended,
                        $"The {Mechanism} login for \"{User}\" was refused earlier and is not sent again: {ended.Message} " +
                        "Fix: correct the password and make a new Login or client; a refused password is never retried.",
                        ended.Reason);
            }

            if (held is not null && now() < holdUntil)
            {
                return new AuthenticationException(
                    AuthenticationFailure.HoldingOff,
                    $"The login for \"{User}\" holds off until {holdUntil:O} after: {held.Message} Fix: wait, then connect again; do not retry in a loop.",
                    held.Reason);
            }
        }

        return null;
    }

    /// <summary>Runs the two round trips of the login on <paramref name="connection"/> and returns what the server told it, once the server has proved itself.</summary>
    /// <exception cref="AuthenticationException">The login did not complete; <see cref="AuthenticationException.Kind"/> says why.</exception>
    internal async Task<LoginInfo> ExchangeAsync(
        IFrameExchange connection, string address, CancellationToken cancellation)
    {
        AuthenticationException? notReady = Ready();
        if (notReady is not null)
        {
            throw notReady;
        }

        string clientNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(ClientNonceBytes));
        string bare = Scram.ClientFirstBare(User, clientNonce);
        var first = new BsonDocument
        {
            ["mechanism"] = Mechanism,
            ["message"] = Scram.ClientFirst(User, clientNonce),
            ["protocol_version"] = (long)Frame.ProtocolVersion,
            ["capabilities"] = BsonValue.FromArray([]),
            ["client"] = ClientName,
        };
        Frame reply = await connection.DoAsync(AuthOpcode.Auth, first, cancellation).ConfigureAwait(false);
        if (reply.Opcode != AuthOpcode.AuthChallenge)
        {
            throw Refused(reply, address);
        }

        string serverFirst = ReadMessage(reply, address);
        ServerFirst offered = ParseChallenge(serverFirst, clientNonce, address);
        DerivedKeys derived = await KeysForAsync(address, offered, cancellation).ConfigureAwait(false);
        string authMessage = Scram.AuthMessage(bare, serverFirst, offered.CombinedNonce);
        byte[] proof = Scram.ClientProof(derived.Keys.ClientKey, derived.Keys.StoredKey, authMessage);
        var final = new BsonDocument { ["message"] = Scram.ClientFinal(offered.CombinedNonce, proof) };
        reply = await connection.DoAsync(AuthOpcode.AuthProof, final, cancellation).ConfigureAwait(false);
        if (reply.Opcode != AuthOpcode.AuthOk)
        {
            throw Refused(reply, address);
        }

        LoginInfo info = Accepted(address, derived.Keys.ServerKey, authMessage, reply.Payload);
        lock (gate)
        {
            // A proven login on the derived salt says the password did not change since the sighting, so the
            // sighting was a lagging node's, and a later lagging node serving the old salt starts its own grace.
            sighting = null;
        }

        return info;
    }

    private static string? UnusableReason(string user, string password)
    {
        if (password.Length == 0)
        {
            return $"There is no password to log in \"{user}\" with. Fix: set HoardDbOptions.Password, or pass a Login made with one.";
        }

        if (user.Length == 0 || Encoding.UTF8.GetByteCount(user) > MaxUserBytes || user.Any(char.IsControl))
        {
            return $"The user name \"{user}\" cannot log in: it must be 1 to {MaxUserBytes} bytes of UTF-8 with no control character. Fix: pass the name the account was created with.";
        }

        return null;
    }

    // The server's text is passed on verbatim; a full stop is added only so the driver's own sentence that follows reads as one.
    private static string EndSentence(string text) =>
        text.Length == 0 || text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".";

    private static string ReadMessage(Frame reply, string address)
    {
        try
        {
            BsonDocument document = BsonReader.Read(reply.Payload);
            if (document.TryGetValue("message", out BsonValue? message) && message.Type == BsonType.String)
            {
                return message.AsString();
            }
        }
        catch (BsonProtocolException error)
        {
            throw ChallengeRefused(address, $"its payload does not decode ({error.Message})");
        }

        throw ChallengeRefused(address, "its payload has no message");
    }

    private static ServerFirst ParseChallenge(string serverFirst, string clientNonce, string address)
    {
        try
        {
            return Scram.ParseServerFirst(serverFirst, clientNonce);
        }
        catch (InvalidDataException error)
        {
            throw ChallengeRefused(address, error.Message);
        }
    }

    private static AuthenticationException ChallengeRefused(string address, string detail) => new(
        AuthenticationFailure.ChallengeRefused,
        $"The server at {address} sent a login challenge this driver refuses, so nothing was derived or sent: {detail}. " +
        "Fix: connect to a hoardDB node of this version; check the address.");

    private async Task<DerivedKeys> KeysForAsync(string address, ServerFirst offered, CancellationToken cancellation)
    {
        DerivedKeys? derived;
        lock (gate)
        {
            derived = keys;
        }

        derived ??= await DeriveOnceAsync(offered, cancellation).ConfigureAwait(false);
        if (derived.Fits(offered))
        {
            return derived;
        }

        throw ForeignSalt(address, offered);
    }

    // The one derivation, under the slot: a dial that waited while another derived uses its keys. The
    // password is taken out of the field first, so a second path never derives from a half-wiped copy.
    private async Task<DerivedKeys> DeriveOnceAsync(ServerFirst offered, CancellationToken cancellation)
    {
        await deriveSlot.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            byte[] secret;
            lock (gate)
            {
                if (ended is not null)
                {
                    throw Ready() ?? ended;
                }

                if (keys is not null)
                {
                    return keys;
                }

                secret = password ?? throw new InvalidOperationException(
                    $"The login for \"{User}\" has no password left and no keys. Fix: make a new Login with the password.");
                password = null;
            }

            // The derivation is not cancelled once started: the password is already out of the field, and the
            // keys it yields are what every later dial of this login needs.
            ScramKeys derivedKeys = await Task.Run(() => derive(secret, offered.Salt, offered.Parameters), CancellationToken.None)
                .ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(secret);
            var result = new DerivedKeys(offered.Salt.ToArray(), offered.Parameters, derivedKeys);
            lock (gate)
            {
                keys = result;
            }

            return result;
        }
        finally
        {
            deriveSlot.Release();
        }
    }

    // A challenge that does not fit the derived keys. The first sighting fails this dial only; the same
    // foreign salt again after LagGrace, or from a second node, means the password changed and ends the login.
    // Nothing is derived on either path: the password is gone.
    private AuthenticationException ForeignSalt(string address, ServerFirst offered)
    {
        lock (gate)
        {
            DateTimeOffset instant = now();
            ForeignSighting? seen = sighting;
            if (seen is not null && seen.Matches(offered) && (instant - seen.At >= LagGrace || seen.Address != address))
            {
                ended = new AuthenticationException(
                    AuthenticationFailure.PasswordChanged,
                    $"The password for user \"{User}\" changed; reconnect with the new password (create a new Login or client with it).");
                return new AuthenticationException(ended.Kind, ended.Message);
            }

            if (seen is null || !seen.Matches(offered))
            {
                sighting = new ForeignSighting(offered.Salt.ToArray(), offered.Parameters, address, instant);
            }
        }

        return new AuthenticationException(
            AuthenticationFailure.LaggingNode,
            $"The server at {address} challenged the login of user \"{User}\" with a salt other than the one this client derived its keys at; " +
            "the node may not have applied the account's latest change yet, so no proof was sent. Fix: retry in a moment or use another node.");
    }

    private LoginInfo Accepted(string address, byte[] serverKey, string authMessage, ReadOnlySpan<byte> payload)
    {
        BsonDocument document;
        try
        {
            document = BsonReader.Read(payload);
        }
        catch (BsonProtocolException error)
        {
            throw EndWithProofFailure(address, $"its AUTH_OK does not decode: {error.Message}");
        }

        // server_final is read, and checked, before any other field is adopted.
        if (!document.TryGetValue("server_final", out BsonValue? field) || field.Type != BsonType.String || field.AsString().Length == 0)
        {
            throw EndWithProofFailure(address, "its AUTH_OK carries no server_final");
        }

        if (!Scram.CheckServerFinal(field.AsString(), serverKey, authMessage))
        {
            throw EndWithProofFailure(address, "its server_final does not check against this login's keys");
        }

        if (document.TryGetValue("success", out BsonValue? success) && success.Type == BsonType.Boolean && !success.AsBoolean())
        {
            string text = document.TryGetValue("message", out BsonValue? note) && note.Type == BsonType.String ? note.AsString() : string.Empty;
            throw new AuthenticationException(
                AuthenticationFailure.Rejected,
                $"The server refused the {Mechanism} login for \"{User}\" (not successful): {EndSentence(text)} Fix: check the user name and the password in HoardDbOptions.");
        }

        return new LoginInfo(
            Text(document, "server_version"),
            Number(document, "protocol_version"),
            Strings(document, "capabilities"),
            (int)Number(document, "password_min_length"));
    }

    private AuthenticationException EndWithProofFailure(string address, string detail)
    {
        var failure = new AuthenticationException(
            AuthenticationFailure.ServerProofFailed,
            $"The server at {address} could not prove it holds the credential of user \"{User}\" ({detail}); it is not the hoardDB node it claims to be, " +
            "or its user store is damaged. Nothing was sent after the login. Fix: check the address and pin the server's key with HoardDbOptions.Fingerprint.");
        lock (gate)
        {
            ended ??= failure;
            Wipe();
        }

        return failure;
    }

    // A reply that is not the next step of the exchange. CREDENTIALS, EXCHANGE and PROTOCOL_MISMATCH end the
    // login: the same keys would be refused again, and every refusal counts toward locking the address out.
    // RATE_LIMITED holds logins off; anything else fails this dial.
    private AuthenticationException Refused(Frame reply, string address)
    {
        switch (reply.Opcode)
        {
            case AuthOpcode.AuthFail:
                return RefusedByAuthFail(reply.Payload);
            case AuthOpcode.Error:
                return new AuthenticationException(
                    AuthenticationFailure.UnexpectedReply,
                    $"The server at {address} answered the login of \"{User}\" with an error: {ErrorText(reply.Payload)} " +
                    "Fix: if it names a connection limit, share one client across your workers or raise the server's per-address limit.");
            default:
                return new AuthenticationException(
                    AuthenticationFailure.UnexpectedReply,
                    $"The server at {address} answered the login with an unexpected frame (opcode {reply.Opcode}). Fix: check that the address is a hoardDB node.");
        }
    }

    private AuthenticationException RefusedByAuthFail(ReadOnlySpan<byte> payload)
    {
        (int reason, string message) = DecodeAuthFail(payload);
        (AuthenticationFailure kind, string name, string fix) = reason switch
        {
            1 => (AuthenticationFailure.Rejected, "CREDENTIALS", $"Check the user name and the password in HoardDbOptions (user \"{User}\"). The driver does not retry a refused password."),
            5 => (AuthenticationFailure.ProtocolMismatch, "PROTOCOL_MISMATCH", "Upgrade the driver or the server so both speak protocol version 1."),
            6 => (AuthenticationFailure.RateLimited, "RATE_LIMITED", "No credential was checked. Wait at least 5 seconds, then connect again; do not retry in a loop."),
            7 => (AuthenticationFailure.AlreadyAuthenticated, "ALREADY_AUTHED", "A second login on one connection is a driver bug; report it, with the steps that led here."),
            8 => (AuthenticationFailure.ServerUnavailable, "INTERNAL", "The node cannot answer a login yet. Retry in a moment or use another node."),
            9 => (AuthenticationFailure.ExchangeBroken, "EXCHANGE", "The login exchange broke its rules; report it with the server version."),
            _ => (AuthenticationFailure.Refused, $"UNKNOWN({reason.ToString(CultureInfo.InvariantCulture)})", "Report the number with the server version."),
        };
        var refusal = new AuthenticationException(
            kind,
            $"The server refused the {Mechanism} login for \"{User}\" ({name}): {EndSentence(message)} Fix: {fix}",
            reason);
        lock (gate)
        {
            switch (kind)
            {
                case AuthenticationFailure.Rejected:
                case AuthenticationFailure.ProtocolMismatch:
                case AuthenticationFailure.ExchangeBroken:
                    ended ??= refusal;
                    Wipe();
                    break;
                case AuthenticationFailure.RateLimited:
                    held = refusal;
                    holdUntil = now() + RateLimitedHold;
                    break;
            }
        }

        return refusal;
    }

    // An ended login never derives, so a password not yet derived from is wiped too. Called under gate.
    private void Wipe()
    {
        if (password is not null)
        {
            CryptographicOperations.ZeroMemory(password);
            password = null;
        }
    }

    private static (int Reason, string Message) DecodeAuthFail(ReadOnlySpan<byte> payload)
    {
        const int credentials = 1;
        const int serverInternal = 8;
        if (payload.IsEmpty)
        {
            // An empty AUTH_FAIL is what older servers send for a refused password.
            return (credentials, string.Empty);
        }

        BsonDocument document;
        try
        {
            document = BsonReader.Read(payload);
        }
        catch (BsonProtocolException error)
        {
            return (serverInternal, $"The server sent an AUTH_FAIL this driver could not decode ({error.Message}).");
        }

        long raw = document.TryGetValue("reason", out BsonValue? reason) ? NumberOf(reason) : 0;
        return (raw is <= 0 or > 0xFF ? credentials : (int)raw, Text(document, "message"));
    }

    private static string ErrorText(ReadOnlySpan<byte> payload)
    {
        try
        {
            BsonDocument document = BsonReader.Read(payload);
            return Text(document, "message");
        }
        catch (BsonProtocolException error)
        {
            return $"(an error frame this driver could not decode: {error.Message})";
        }
    }

    private static long NumberOf(BsonValue value) => value.Type switch
    {
        BsonType.Int32 => value.AsInt32(),
        BsonType.Int64 => value.AsInt64(),
        BsonType.Double => (long)value.AsDouble(),
        _ => 0,
    };

    private static long Number(BsonDocument document, string name) =>
        document.TryGetValue(name, out BsonValue? value) ? NumberOf(value) : 0;

    private static string Text(BsonDocument document, string name) =>
        document.TryGetValue(name, out BsonValue? value) && value.Type == BsonType.String ? value.AsString() : string.Empty;

    private static List<string> Strings(BsonDocument document, string name)
    {
        var found = new List<string>();
        if (document.TryGetValue(name, out BsonValue? value) && value.Type == BsonType.Array)
        {
            found.AddRange(value.AsArray().Where(item => item.Type == BsonType.String).Select(item => item.AsString()));
        }

        return found;
    }

    private sealed record DerivedKeys(byte[] Salt, ScramParameters Parameters, ScramKeys Keys)
    {
        internal bool Fits(ServerFirst offered) => Salt.AsSpan().SequenceEqual(offered.Salt) && Parameters == offered.Parameters;
    }

    private sealed record ForeignSighting(byte[] Salt, ScramParameters Parameters, string Address, DateTimeOffset At)
    {
        internal bool Matches(ServerFirst offered) => Salt.AsSpan().SequenceEqual(offered.Salt) && Parameters == offered.Parameters;
    }
}

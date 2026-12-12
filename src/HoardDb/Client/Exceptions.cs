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

namespace HoardDb;

/// <summary>The base of every error this driver raises on purpose. The message names the thing and the fix.</summary>
public class HoardDbException : Exception
{
    /// <summary>Creates the exception with the message <paramref name="message"/>.</summary>
    public HoardDbException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with the message <paramref name="message"/> and its cause.</summary>
    public HoardDbException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>The ring code name (such as FIELD_TYPE) when the server refused the request, otherwise null.</summary>
    public string? Code { get; private protected set; }

    /// <summary>The server's structured detail of a refusal, when it sent one, otherwise null.</summary>
    public Bson.BsonDocument? Detail { get; private protected set; }

    /// <summary>The request id, as hex, when the call had one; a write is repeated safely under it.</summary>
    public string? RequestId { get; private protected set; }

    /// <summary>The database the call named, when it named one.</summary>
    public string? Database { get; private protected set; }

    /// <summary>The bucket the call named, when it named one.</summary>
    public string? Bucket { get; private protected set; }

    /// <summary>Records what the call was about, so a caller can act on the error without reading its text.</summary>
    /// <returns>This exception, for <c>throw</c>.</returns>
    internal HoardDbException About(string? database = null, string? bucket = null, string? requestId = null)
    {
        Database ??= database;
        Bucket ??= bucket;
        RequestId ??= requestId;
        return this;
    }
}

/// <summary>Why a server certificate was refused.</summary>
public enum TrustFailure
{
    /// <summary>No trust option is set.</summary>
    NoPolicy,

    /// <summary>The key is not one of the pinned fingerprints.</summary>
    PinMismatch,

    /// <summary>The known-servers file does not record this server.</summary>
    UnknownServer,

    /// <summary>The known-servers file records another key for this server.</summary>
    KeyChanged,

    /// <summary>The certificate is not ed25519 or cannot be read.</summary>
    UnsupportedKey,
}

/// <summary>
/// A server certificate was refused, or no trust option was set. Nothing was sent to the server: the
/// refusal happens in the TLS handshake, before the login.
/// </summary>
public sealed class TrustException : HoardDbException
{
    /// <summary>Creates the refusal.</summary>
    /// <param name="failure">Why the certificate was refused.</param>
    /// <param name="message">The text, naming the key and the option that fixes it.</param>
    /// <param name="presentedFingerprint">The fingerprint the server presented, or null when no certificate was read.</param>
    public TrustException(TrustFailure failure, string message, string? presentedFingerprint = null)
        : base(message)
    {
        Failure = failure;
        PresentedFingerprint = presentedFingerprint;
    }

    /// <summary>Why the certificate was refused.</summary>
    public TrustFailure Failure { get; }

    /// <summary>The fingerprint the server presented, or null when no certificate was read.</summary>
    public string? PresentedFingerprint { get; }
}

/// <summary>Why a login did not complete.</summary>
public enum AuthenticationFailure
{
    /// <summary>The server refused the credentials (CREDENTIALS). Never retried with the same password.</summary>
    Rejected,

    /// <summary>The server cannot do the protocol version this driver speaks (PROTOCOL_MISMATCH).</summary>
    ProtocolMismatch,

    /// <summary>The address is rate limited (RATE_LIMITED): no credential was checked; wait, then reconnect.</summary>
    RateLimited,

    /// <summary>A second login on one connection (ALREADY_AUTHED).</summary>
    AlreadyAuthenticated,

    /// <summary>The node could not answer a login now (INTERNAL); another node or a short wait may.</summary>
    ServerUnavailable,

    /// <summary>The exchange broke its grammar or order (EXCHANGE).</summary>
    ExchangeBroken,

    /// <summary>A refusal code this driver does not list.</summary>
    Refused,

    /// <summary>The account's password changed since this login derived its keys.</summary>
    PasswordChanged,

    /// <summary>The server did not prove it holds the account's credential.</summary>
    ServerProofFailed,

    /// <summary>The server's challenge broke a rule the client checks before it derives.</summary>
    ChallengeRefused,

    /// <summary>A node challenged with a salt other than the one the keys were derived at; it may not have applied the account's latest change.</summary>
    LaggingNode,

    /// <summary>The server answered with a frame that is not the next step of the exchange.</summary>
    UnexpectedReply,

    /// <summary>The login has no password or no usable user name, so it can never log in.</summary>
    NoCredentials,

    /// <summary>An earlier refusal ended this login; no exchange was sent.</summary>
    Ended,

    /// <summary>The login holds off after RATE_LIMITED; no exchange was sent.</summary>
    HoldingOff,
}

/// <summary>A login did not complete. <see cref="Kind"/> says what to do next.</summary>
public sealed class AuthenticationException : HoardDbException
{
    /// <summary>Creates the failure.</summary>
    /// <param name="kind">Why the login did not complete.</param>
    /// <param name="message">The text, naming the user and the fix.</param>
    /// <param name="reason">The AUTH_FAIL reason number, or 0 when the failure is not a server refusal.</param>
    public AuthenticationException(AuthenticationFailure kind, string message, int reason = 0)
        : base(message)
    {
        Kind = kind;
        Reason = reason;
    }

    /// <summary>Why the login did not complete.</summary>
    public AuthenticationFailure Kind { get; }

    /// <summary>The AUTH_FAIL reason number, or 0 when the failure is not a server refusal.</summary>
    public int Reason { get; }

    /// <summary>Whether the same login can never succeed: the caller makes a new <see cref="Login"/> or fixes the password.</summary>
    public bool IsFinal => Kind is AuthenticationFailure.Rejected or AuthenticationFailure.ProtocolMismatch
        or AuthenticationFailure.ExchangeBroken or AuthenticationFailure.PasswordChanged
        or AuthenticationFailure.ServerProofFailed or AuthenticationFailure.Ended or AuthenticationFailure.NoCredentials;
}

/// <summary>The node could not be reached: the connect, the TLS handshake or the login transport failed.</summary>
public sealed class ConnectionFailedException : HoardDbException
{
    /// <summary>Creates the failure.</summary>
    public ConnectionFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the failure with its cause.</summary>
    public ConnectionFailedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The connection ended while calls were waiting on it. A write that was sent may or may not have been
/// applied; retry it under the same request id and the owner answers from its dedupe window.
/// </summary>
public sealed class ConnectionEndedException : HoardDbException
{
    /// <summary>Creates the failure.</summary>
    public ConnectionEndedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the failure with its cause.</summary>
    public ConnectionEndedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// No answer came before <see cref="HoardDbOptions.RequestTimeout"/>. The server may or may not have applied
/// the request; the connection is still open.
/// </summary>
public sealed class TimeoutException : HoardDbException
{
    /// <summary>Creates the failure.</summary>
    public TimeoutException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The owner refused a write twice in a row with SCHEMA_NOT_CURRENT: the header was read again after the
/// first refusal and the bucket's schema still does not match the node's. The same request id was used for
/// both sends, so nothing was written and the call may be repeated under that id.
/// </summary>
public sealed class SchemaNotCurrentException : HoardDbException
{
    /// <summary>Creates the exception with the message <paramref name="message"/>.</summary>
    public SchemaNotCurrentException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A write was sent and no answer came, and the resend that follows a lost connection was lost too, so the
/// server may or may not have applied it. Send it again only under <see cref="HoardDbException.RequestId"/>.
/// </summary>
public sealed class UnknownOutcomeException : HoardDbException
{
    /// <summary>Creates the error for the request <paramref name="requestId"/>.</summary>
    public UnknownOutcomeException(string message, string requestId, Exception inner)
        : base(message, inner)
    {
        RequestId = requestId;
    }
}

/// <summary>
/// The server refused the request whole and wrote nothing: a field of the wrong type, an id that exists, a
/// verb the field's store does not take. <see cref="HoardDbException.Code"/> is the ring code name; the message is the
/// server's own text, which names the fix.
/// </summary>
public class RefusedException : HoardDbException
{
    /// <summary>Creates the refusal with the ring code name <paramref name="code"/> and the message <paramref name="message"/>.</summary>
    public RefusedException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Creates the refusal from the server's frame, keeping its code and detail.</summary>
    internal RefusedException(Wire.ErrorFrame frame, string message)
        : base(message)
    {
        Code = frame.CodeName;
        Detail = frame.Detail;
    }
}

/// <summary>The thing the request named does not exist: a document to update or delete, a database or a bucket.</summary>
public sealed class NotFoundException : RefusedException
{
    /// <summary>Creates the refusal with the message <paramref name="message"/>.</summary>
    public NotFoundException(string message)
        : base("NOT_FOUND", message)
    {
    }

    internal NotFoundException(Wire.ErrorFrame frame, string message)
        : base(frame, message)
    {
    }
}

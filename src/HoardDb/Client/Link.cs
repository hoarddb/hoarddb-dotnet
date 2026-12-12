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

using System.Buffers.Binary;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Trust;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// One authenticated connection to one node: TLS to the node's self-signed ed25519 certificate (trusted by
/// pin, known-servers file or Insecure, decided in the handshake before the password is used), the
/// challenge-response login, and then any number of requests in flight, each matched to its reply by
/// request id however the replies are ordered. A caller that gives up ends its call, never the connection.
/// </summary>
internal sealed class Link : IFrameExchange, IAsyncDisposable
{
    /// <summary>The ALPN name of protocol major 1.</summary>
    internal const string Alpn = "hoarddb/1";

    // A TLS stream cannot be used after a write on it timed out, so a socket write is never armed with a
    // caller's deadline (a caller that gives up would end the connection for every other request on it);
    // the link's own stall limit is the later of this floor and the request timeout.
    private static readonly TimeSpan WriteStallFloor = TimeSpan.FromSeconds(1);
    private static readonly int FramePrefixSize = 5;

    private readonly TcpClient tcp;
    private readonly SslStream stream;
    private readonly string address;
    private readonly TimeSpan requestTimeout;
    private readonly TimeSpan writeStall;
    private readonly object gate = new();
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, TaskCompletionSource<Frame>> pending = new(StringComparer.Ordinal);
    private Task readLoop = Task.CompletedTask;
    private ConnectionEndedException? failure;

    private Link(TcpClient tcp, SslStream stream, string address, TimeSpan requestTimeout)
    {
        this.tcp = tcp;
        this.stream = stream;
        this.address = address;
        this.requestTimeout = requestTimeout;
        writeStall = requestTimeout > WriteStallFloor ? requestTimeout : WriteStallFloor;
    }

    /// <summary>What the server told this connection at login.</summary>
    internal LoginInfo Info { get; private set; } = new(string.Empty, 0, [], 0);

    /// <summary>Whether the connection is open: it has neither failed nor been closed.</summary>
    internal bool IsUp
    {
        get
        {
            lock (gate)
            {
                return failure is null;
            }
        }
    }

    /// <summary>Why the connection ended, or null while it is up.</summary>
    internal ConnectionEndedException? EndedBecause
    {
        get
        {
            lock (gate)
            {
                return failure;
            }
        }
    }

    /// <summary>Dials the node of <paramref name="options"/> with the login and the trust rules its options name.</summary>
    internal static Task<Link> ConnectAsync(HoardDbOptions options, CancellationToken cancellation) =>
        ConnectAsync(options, options.ResolveLogin(), TrustPolicy.From(options), cancellation);

    /// <summary>
    /// Dials the node, checks its key, logs in and starts the reader. A redial passes the same
    /// <paramref name="login"/> and <paramref name="policy"/>, so it applies the same pins and derives nothing again.
    /// </summary>
    /// <exception cref="TrustException">The server's key is refused; nothing was sent after the handshake began.</exception>
    /// <exception cref="AuthenticationException">The login did not complete.</exception>
    /// <exception cref="ConnectionFailedException">The node could not be reached within <see cref="HoardDbOptions.DialTimeout"/>.</exception>
    internal static async Task<Link> ConnectAsync(
        HoardDbOptions options, Login login, TrustPolicy policy, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(policy);
        AuthenticationException? notReady = login.Ready();
        if (notReady is not null)
        {
            throw notReady;
        }

        (string host, int port) = SplitAddress(options.Address);
        string target = options.Address;
        using var dialing = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        dialing.CancelAfter(options.DialTimeout);
        var tcp = new TcpClient { NoDelay = true };
        SslStream? ssl = null;
        Exception? refusal = null;
        Link? link = null;
        try
        {
            await tcp.ConnectAsync(host, port, dialing.Token).ConfigureAwait(false);
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls13,
                    ApplicationProtocols = [new SslApplicationProtocol(Alpn)],
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        try
                        {
                            Judge(policy, target, certificate);
                            return true;
                        }
                        catch (Exception error) when (error is TrustException or ArgumentException or InvalidDataException
                            or UnauthorizedAccessException or PlatformNotSupportedException or FormatException or IOException)
                        {
                            // Raised after the handshake call returns: an exception thrown inside the callback
                            // surfaces as a generic TLS failure and loses the text that names the fix.
                            refusal = error;
                            return false;
                        }
                    },
                },
                dialing.Token).ConfigureAwait(false);
            link = new Link(tcp, ssl, target, options.RequestTimeout);
            LoginInfo info = await login.ExchangeAsync(link, target, dialing.Token).ConfigureAwait(false);
            link.Start(info);
            return link;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (link is not null)
            {
                await link.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                ssl?.Dispose();
                tcp.Dispose();
            }

            throw Explain(error, refusal, options, cancellation, dialing.IsCancellationRequested);
        }
    }

    /// <summary>Sends one request and returns the reply that carries the same request id.</summary>
    /// <param name="opcode">The request opcode.</param>
    /// <param name="requestId">The 16 bytes the server echoes back; no other call in flight on this connection may use them.</param>
    /// <param name="payload">The request payload.</param>
    /// <param name="cancellation">Ends this call only: the request stays on the wire if it was already sent, its late reply is dropped, and the connection stays open.</param>
    /// <exception cref="TimeoutException">No answer came before <see cref="HoardDbOptions.RequestTimeout"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> ended the call.</exception>
    /// <exception cref="ConnectionEndedException">The connection ended before the answer came.</exception>
    internal async Task<Frame> RoundTripAsync(
        int opcode, ReadOnlyMemory<byte> requestId, ReadOnlyMemory<byte> payload, CancellationToken cancellation)
    {
        byte[] encoded = new Frame(opcode, requestId.Span, payload.Span).Encode();
        string key = Convert.ToHexString(requestId.Span);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(requestTimeout);
        var waiter = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        Register(key, waiter);
        try
        {
            await WriteAsync(encoded, key, deadline.Token).ConfigureAwait(false);
            return await waiter.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && lifetime.IsCancellationRequested == false)
        {
            if (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    "The call was cancelled. The connection is still open; if the request was already sent, the server may have applied it. " +
                    "Fix: to repeat a write safely send it again under the request id it was first sent with (RequestId in the write options).",
                    cancellation);
            }

            throw new TimeoutException(
                $"No answer to opcode {opcode} (request id {key}) from {address} within {requestTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s, " +
                $"so the server may or may not have applied it. Fix: to retry a write safely send it again under the same request id {key}, or raise HoardDbOptions.RequestTimeout.").About(requestId: key);
        }
        finally
        {
            Forget(key);
        }
    }

    /// <summary>Closes the connection and wakes every call still waiting on it.</summary>
    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        Fail(new ConnectionEndedException($"The connection to {address} was closed by this client. Fix: make a new HoardDbClient to talk to the node again."));
        await readLoop.ConfigureAwait(false);
        lifetime.Dispose();
        writeLock.Dispose();
    }

    /// <summary>One login frame: writes it under a fresh id and reads the next frame itself, before the reader starts.</summary>
    Task<Frame> IFrameExchange.DoAsync(int opcode, BsonDocument request, CancellationToken cancellation) =>
        DoLoginFrameAsync(opcode, request, cancellation);

    private static void Judge(TrustPolicy policy, string target, X509Certificate? certificate)
    {
        if (certificate is null)
        {
            throw new TrustException(
                TrustFailure.UnsupportedKey,
                $"The server at {target} presented no certificate. Fix: check the address, and that hoarddb-server is what listens there.");
        }

        using var leaf = new X509Certificate2(certificate);
        policy.Verify(target, leaf);
    }

    // The exception a caller sees: a trust refusal keeps its own text, and so does every error of the
    // driver; a transport failure gets the address and what to check.
    private static Exception Explain(
        Exception error, Exception? refusal, HoardDbOptions options, CancellationToken cancellation, bool dialExpired)
    {
        if (refusal is not null)
        {
            return refusal;
        }

        if (error is HoardDbException or ArgumentException)
        {
            return error;
        }

        if (error is OperationCanceledException)
        {
            return cancellation.IsCancellationRequested || !dialExpired
                ? error
                : new ConnectionFailedException(
                    $"Connecting to {options.Address} took longer than DialTimeout ({options.DialTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s). " +
                    "Fix: check that hoarddb-server is running there and the address and port are right, or raise HoardDbOptions.DialTimeout.",
                    error);
        }

        string hint = error is IOException io && io.InnerException is null || error is EndOfStreamException
            ? " If the server closed the connection without a word it may be refusing connections from this host past its limit " +
              "(HOARDDB_TCP_MAX_CONNS_PER_IP, 64 by default): share one client across your workers instead of connecting once per worker, or raise that limit on the server."
            : string.Empty;
        return new ConnectionFailedException(
            $"Connecting to {options.Address} failed: {error.Message}. " +
            "Fix: check that hoarddb-server is running there and, with Fingerprint, that it matches the one the server printed." + hint,
            error);
    }

    private static (string Host, int Port) SplitAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new ArgumentException(
                "HoardDbOptions.Address is empty. Fix: set it to the node's host and port, for example \"localhost:7433\".",
                nameof(address));
        }

        string text = address.Trim();
        string host;
        string portText;
        if (text.StartsWith('['))
        {
            int close = text.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                throw BadAddress(address);
            }

            host = text[1..close];
            portText = text[(close + 1)..].TrimStart(':');
        }
        else
        {
            int colon = text.LastIndexOf(':');
            host = colon < 0 ? text : text[..colon];
            portText = colon < 0 ? string.Empty : text[(colon + 1)..];
        }

        if (host.Length == 0)
        {
            throw BadAddress(address);
        }

        if (portText.Length == 0)
        {
            return (host, KnownServers.DefaultPort);
        }

        return int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535
            ? (host, port)
            : throw BadAddress(address);
    }

    private static ArgumentException BadAddress(string address) => new(
        $"HoardDbOptions.Address \"{address}\" is not host:port. Fix: write it as \"host:7433\", or \"[::1]:7433\" for an IPv6 address.",
        nameof(address));

    /// <summary>Reads one frame, judging its version and length on the 5-byte prefix before anything is allocated.</summary>
    internal static async Task<Frame> ReadFrameAsync(Stream source, CancellationToken cancellation)
    {
        byte[] prefix = new byte[FramePrefixSize];
        await source.ReadExactlyAsync(prefix, cancellation).ConfigureAwait(false);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(1, 4));
        if (prefix[0] != Frame.ProtocolVersion || length is < Frame.MinLength or > Frame.MaxLength)
        {
            // The version and the length are judged on the 5 prefix bytes alone, so a lying length never allocates;
            // Decode names the rule that was broken, with its fix.
            Frame.Decode(prefix);
        }

        byte[] whole = new byte[FramePrefixSize + (int)length];
        prefix.CopyTo(whole, 0);
        await source.ReadExactlyAsync(whole.AsMemory(FramePrefixSize), cancellation).ConfigureAwait(false);
        return Frame.Decode(whole);
    }

    private async Task<Frame> DoLoginFrameAsync(int opcode, BsonDocument request, CancellationToken cancellation)
    {
        byte[] id = RandomNumberGenerator.GetBytes(Constants.Limit.RequestIDLen);
        byte[] encoded = new Frame(opcode, id, BsonWriter.Write(request)).Encode();
        try
        {
            await stream.WriteAsync(encoded, cancellation).ConfigureAwait(false);
            await stream.FlushAsync(cancellation).ConfigureAwait(false);
            return await ReadFrameAsync(stream, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or FrameException)
        {
            throw new ConnectionFailedException(
                $"Sending the login to {address} failed: {error.Message}. " +
                "Fix: check that hoarddb-server is running there; if the server closed the connection without a word it may be refusing connections from this host past its limit " +
                "(HOARDDB_TCP_MAX_CONNS_PER_IP, 64 by default): share one client across your workers or raise that limit.",
                error);
        }
    }

    private void Start(LoginInfo info)
    {
        Info = info;
        readLoop = Task.Run(ReadLoopAsync);
    }

    // Hands every reply frame to the call that waits for it, by request id. A reply whose call gave up is dropped.
    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                Frame frame = await ReadFrameAsync(stream, lifetime.Token).ConfigureAwait(false);
                TaskCompletionSource<Frame>? waiter;
                lock (gate)
                {
                    pending.Remove(Convert.ToHexString(frame.RequestId), out waiter);
                }

                waiter?.TrySetResult(frame);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Fail(new ConnectionEndedException(
                $"The connection to {address} ended: {error.Message}. Fix: if a write was in flight its outcome is unknown; send it again under the same request id.",
                error));
        }
    }

    private void Register(string key, TaskCompletionSource<Frame> waiter)
    {
        lock (gate)
        {
            if (failure is not null)
            {
                throw new ConnectionEndedException(failure.Message, failure);
            }

            if (!pending.TryAdd(key, waiter))
            {
                throw new InvalidOperationException(
                    $"Request id {key} is already in flight on the connection to {address}. Fix: give every call its own request id, such as the next one from the client.");
            }
        }
    }

    private void Forget(string key)
    {
        lock (gate)
        {
            pending.Remove(key);
        }
    }

    // A write that fails or stalls may have sent half a frame, so the connection is ended: the stream cannot
    // be trusted afterwards. A caller whose deadline passes while it waits for its turn has sent nothing, and
    // the connection stays open.
    private async Task WriteAsync(byte[] encoded, string key, CancellationToken caller)
    {
        await writeLock.WaitAsync(caller).ConfigureAwait(false);
        try
        {
            caller.ThrowIfCancellationRequested();
            using var stall = new CancellationTokenSource(writeStall);
            try
            {
                await stream.WriteAsync(encoded, stall.Token).ConfigureAwait(false);
                await stream.FlushAsync(stall.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                Forget(key);
                var ended = new ConnectionEndedException(
                    $"Writing to {address} failed or stalled for {writeStall.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s, so the connection was ended " +
                    "(a TLS stream cannot continue after a write that timed out). Fix: the server is overloaded or the network is stalled; send fewer requests at once.",
                    error);
                Fail(ended);
                throw ended;
            }
        }
        finally
        {
            writeLock.Release();
        }
    }

    private void Fail(ConnectionEndedException reason)
    {
        List<TaskCompletionSource<Frame>> waiters;
        lock (gate)
        {
            if (failure is not null)
            {
                return;
            }

            failure = reason;
            waiters = [.. pending.Values];
            pending.Clear();
        }

        foreach (TaskCompletionSource<Frame> waiter in waiters)
        {
            waiter.TrySetException(reason);
        }

        stream.Dispose();
        tcp.Dispose();
    }
}

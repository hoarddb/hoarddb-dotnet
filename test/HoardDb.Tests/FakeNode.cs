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
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using HoardDb.Trust;
using HoardDb.Wire;

namespace HoardDb.Tests;

/// <summary>
/// A TLS server with a real ed25519 certificate, generated for the test. The .NET class library can neither
/// sign with ed25519 nor serve a certificate that has an ed25519 key, so the server is <c>openssl s_server</c>:
/// the application bytes the client sends arrive on its stdout, and the bytes the test writes to its stdin
/// are sent to the client. The test reads and writes whole frames, so a test scripts the node's side of an
/// exchange one frame at a time.
/// </summary>
internal sealed class FakeNode : IAsyncDisposable
{
    private readonly DirectoryInfo directory;
    private readonly Process server;
    private readonly int serverPort;
    private DroppableFront? front;

    private FakeNode(DirectoryInfo directory, Process server, int port, byte[] publicKey)
    {
        this.directory = directory;
        this.server = server;
        serverPort = port;
        PublicKey = publicKey;
        Fingerprint = Trust.Fingerprint.Of(publicKey);
    }

    /// <summary>The loopback address the node listens on.</summary>
    public string Address => $"127.0.0.1:{Port}";

    /// <summary>The port the node listens on.</summary>
    public int Port => front?.Port ?? serverPort;

    /// <summary>How many connections a client opened to the node's public port; counted only on a node started with <see cref="StartAsync"/> droppable.</summary>
    public int ConnectionsAccepted => front?.Accepted ?? 0;

    /// <summary>
    /// Ends every connection a client holds to the node without a word, as a server does when it closes one
    /// that sat idle past its limit. The node keeps listening, so the next dial is served. Only on a droppable node.
    /// </summary>
    public void DropConnections() =>
        (front ?? throw new InvalidOperationException("This fake node was not started droppable. Fix: call FakeNode.StartAsync(droppable: true).")).DropAll();

    /// <summary>The raw 32-byte ed25519 key of the node's certificate.</summary>
    public byte[] PublicKey { get; }

    /// <summary>The fingerprint a node prints at start-up for that key.</summary>
    public string Fingerprint { get; }

    /// <summary>Generates a certificate and starts the server.</summary>
    /// <param name="droppable">Put a forwarding port in front of the server, so a test can end the connections with <see cref="DropConnections"/> and count the dials.</param>
    public static async Task<FakeNode> StartAsync(bool droppable = false)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("hoarddb-fakenode-");
        string key = Path.Combine(directory.FullName, "key.pem");
        string certificate = Path.Combine(directory.FullName, "cert.pem");
        await RunToEndAsync("genpkey", "-algorithm", "ed25519", "-out", key);
        await RunToEndAsync("req", "-new", "-x509", "-key", key, "-subj", "/CN=localhost", "-days", "2", "-out", certificate);
        using X509Certificate2 parsed = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(certificate));
        byte[] publicKey = parsed.PublicKey.EncodedKeyValue.RawData;

        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var info = new ProcessStartInfo("openssl")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[]
        {
            "s_server", "-accept", $"127.0.0.1:{port}", "-cert", certificate, "-key", key, "-tls1_3", "-alpn", "hoarddb/1", "-quiet",
        })
        {
            info.ArgumentList.Add(argument);
        }

        Process server = Process.Start(info)
            ?? throw new InvalidOperationException("openssl did not start. Fix: install the openssl command line tool; the fake node needs it for an ed25519 certificate.");
        _ = server.StandardError.ReadToEndAsync();
        var node = new FakeNode(directory, server, port, publicKey);
        await node.WaitUntilListeningAsync();
        if (droppable)
        {
            node.front = new DroppableFront(port);
        }

        return node;
    }

    /// <summary>Reads the next frame the client sent, through the TLS the server terminates.</summary>
    public Task<Frame> ReadFrameAsync(CancellationToken cancellation = default) =>
        Link.ReadFrameAsync(server.StandardOutput.BaseStream, Within(cancellation));

    /// <summary>Sends one frame to the client.</summary>
    public async Task SendAsync(Frame frame)
    {
        Stream input = server.StandardInput.BaseStream;
        await input.WriteAsync(frame.Encode());
        await input.FlushAsync();
    }

    /// <summary>Whether the client sent any byte of application data within <paramref name="wait"/>.</summary>
    public async Task<bool> ReceivedAnythingAsync(TimeSpan wait)
    {
        using var cancel = new CancellationTokenSource(wait);
        try
        {
            byte[] one = new byte[1];
            return await server.StandardOutput.BaseStream.ReadAsync(one, cancel.Token) > 0;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Stops the server, which ends the client's connection.</summary>
    public async ValueTask DisposeAsync()
    {
        if (front is not null)
        {
            await front.DisposeAsync();
        }

        if (!server.HasExited)
        {
            server.Kill(entireProcessTree: true);
        }

        await server.WaitForExitAsync();
        server.Dispose();
        directory.Delete(recursive: true);
    }

    private static CancellationToken Within(CancellationToken cancellation)
    {
        // A test that waits for a frame the driver never sends fails in 20 s instead of hanging the run.
        var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        guard.CancelAfter(TimeSpan.FromSeconds(20));
        return guard.Token;
    }

    private static async Task RunToEndAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("openssl") { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)
            ?? throw new InvalidOperationException("openssl did not start. Fix: install the openssl command line tool; the fake node needs it for an ed25519 certificate.");
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"openssl {string.Join(' ', arguments)} failed: {await errors}");
        }
    }

    private async Task WaitUntilListeningAsync()
    {
        // The server serves one connection at a time and goes on to the next after a failed one, so a plain
        // connect that closes at once is a safe readiness probe.
        for (int attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, serverPort);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(50);
            }
        }

        throw new InvalidOperationException($"The fake node did not listen on {serverPort} within 5 s.");
    }

    /// <summary>A loopback port that forwards each connection to the server and can end them all at once.</summary>
    private sealed class DroppableFront : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly int target;
        private readonly object gate = new();
        private readonly List<TcpClient> open = [];
        private readonly CancellationTokenSource stop = new();
        private readonly Task accepting;
        private int accepted;

        public DroppableFront(int target)
        {
            this.target = target;
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            accepting = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        public int Accepted => Volatile.Read(ref accepted);

        public void DropAll()
        {
            TcpClient[] doomed;
            lock (gate)
            {
                doomed = [.. open];
                open.Clear();
            }

            foreach (TcpClient socket in doomed)
            {
                socket.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
            DropAll();
            await accepting;
            stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync(stop.Token);
                    _ = Task.Run(() => ForwardAsync(client));
                }
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The listener was stopped by DisposeAsync.
            }
        }

        private async Task ForwardAsync(TcpClient client)
        {
            var onward = new TcpClient();
            try
            {
                await onward.ConnectAsync(IPAddress.Loopback, target, stop.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException)
            {
                client.Dispose();
                onward.Dispose();
                return;
            }

            Interlocked.Increment(ref accepted);
            lock (gate)
            {
                open.Add(client);
                open.Add(onward);
            }

            Task up = CopyAsync(client, onward);
            Task down = CopyAsync(onward, client);
            await Task.WhenAny(up, down);
            client.Dispose();
            onward.Dispose();
        }

        private async Task CopyAsync(TcpClient from, TcpClient to)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream(), stop.Token);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // The other side was dropped or closed; the pair is ended by ForwardAsync.
            }
        }
    }
}

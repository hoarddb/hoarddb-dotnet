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

using System.Collections.Concurrent;
using System.Security.Cryptography;
using HoardDb.Auth;
using HoardDb.Ring;
using HoardDb.Trust;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// Routes keyed requests to the ring node that owns the key. The first call learns the topology from the
/// node of <see cref="HoardDbOptions.Address"/> (the seed); every node gets one connection, opened on its
/// first use and dialled again when the server has closed it. The rules for a failed send are the Go ring
/// client's: a request that never left goes to the next node; a write that left and was not answered is
/// sent once more to the same node under the same request id, and never to another copy; a read that left
/// goes to the next copy.
/// </summary>
internal sealed class RingRouter : IAsyncDisposable
{
    // A member that cannot be dialled is left alone for this long, so a dead node costs one failed dial
    // a second and not one per call; a member whose key is refused is left alone longer.
    private static readonly TimeSpan DialHold = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TrustHold = TimeSpan.FromSeconds(30);

    // A member that does not answer is found dead in seconds and its keys go to the next copy.
    private static readonly TimeSpan MemberDialTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ViewRetryEvery = TimeSpan.FromSeconds(1);

    private readonly HoardDbOptions options;
    private readonly Login login;
    private readonly TrustPolicy policy;
    private readonly ConcurrentDictionary<string, Node> nodes = new(StringComparer.Ordinal);
    private readonly Node seed;
    private readonly SemaphoreSlim viewLock = new(1, 1);
    private Topology? view;
    private long viewRetryAtTicks;

    /// <summary>Creates a router for the cluster the seed node of <paramref name="options"/> belongs to; nothing is dialled yet.</summary>
    /// <exception cref="ArgumentException">The login options are mixed or the address is not host:port.</exception>
    /// <exception cref="TrustException">The options trust no server key.</exception>
    internal RingRouter(HoardDbOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        login = options.ResolveLogin();
        policy = TrustPolicy.From(options);
        this.options = options;
        seed = NodeAt(options.Address);
    }

    /// <summary>How long a call may be refused with a passing refusal before it gives up.</summary>
    internal TimeSpan RequestTimeout => options.RequestTimeout;

    /// <summary>Sends one admin request to the seed node and returns the reply frame.</summary>
    internal Task<Frame> RoundTripAdminAsync(ReadOnlyMemory<byte> requestId, ReadOnlyMemory<byte> payload, CancellationToken cancellation) =>
        RoundTripSeedAsync(Constants.Opcode.OpRingAdmin, requestId, payload, cancellation);

    /// <summary>Learns the topology and opens the connection to the seed, so a bad address, key or password fails at connect and not at the first call.</summary>
    internal async Task ConnectAsync(CancellationToken cancellation)
    {
        await ViewAsync(cancellation).ConfigureAwait(false);
        await LinkAsync(seed, cancellation).ConfigureAwait(false);
    }

    /// <summary>Sends one request that any node can answer (a list, a count or an admin command) to the seed node and returns the reply frame.</summary>
    internal async Task<Frame> RoundTripSeedAsync(int opcode, ReadOnlyMemory<byte> requestId, ReadOnlyMemory<byte> payload, CancellationToken cancellation)
    {
        await ViewAsync(cancellation).ConfigureAwait(false);
        Link link = await LinkAsync(seed, cancellation).ConfigureAwait(false);
        return await link.RoundTripAsync(opcode, requestId, payload, cancellation).ConfigureAwait(false);
    }

    /// <summary>How many connections are open right now.</summary>
    internal int OpenConnections => nodes.Values.Count(node => node.IsOpen);

    /// <summary>
    /// Sends one keyed request to the node that owns the key and returns the reply frame. A refusal the
    /// server answers is a reply frame like any other and is returned for the caller to read.
    /// </summary>
    /// <param name="database">The database of the bucket.</param>
    /// <param name="bucket">The bucket.</param>
    /// <param name="encodedId">The encoded document id, which the slot is made from.</param>
    /// <param name="write">Whether the request changes data: a write is never sent to a second copy.</param>
    /// <param name="requestId">The 16 request id bytes; a resend uses the same ones.</param>
    /// <param name="payload">The encoded keyed request.</param>
    /// <param name="cancellation">Ends this call only.</param>
    /// <exception cref="ConnectionFailedException">No node of the cluster could be reached.</exception>
    /// <exception cref="UnknownOutcomeException">A write was sent, its connection was lost, and the one resend was lost too.</exception>
    internal async Task<Frame> RoundTripKeyedAsync(
        string database, string bucket, ReadOnlyMemory<byte> encodedId, bool write, ReadOnlyMemory<byte> requestId,
        ReadOnlyMemory<byte> payload, CancellationToken cancellation)
    {
        Topology? topology = await ViewAsync(cancellation).ConfigureAwait(false);
        int slot = Slot.Of(database, bucket, encodedId.Span);
        var avoid = new HashSet<Node>();
        Node? lostWrite = null;
        Exception? lostBecause = null;
        while (true)
        {
            Node? node = Choose(topology, database, slot, avoid);
            if (lostWrite is not null && node != lostWrite)
            {
                throw Unknown(requestId.Span, lostBecause!);
            }

            if (node is null)
            {
                throw new ConnectionFailedException(
                    $"No node of the cluster could be reached for {database}.{bucket}. " +
                    "Fix: check that the servers are running and that this host can reach the addresses they publish.");
            }

            try
            {
                Link link = await LinkAsync(node, cancellation).ConfigureAwait(false);
                return await link.RoundTripAsync(Constants.Opcode.OpRingKeyed, requestId, payload, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is ConnectionFailedException or TrustException && !cancellation.IsCancellationRequested)
            {
                // Nothing was sent on a connection that could not be made, so a read and a write alike go to the next node.
                if (lostWrite is not null)
                {
                    throw Unknown(requestId.Span, error);
                }

                avoid.Add(node);
            }
            catch (ConnectionEndedException error) when (!cancellation.IsCancellationRequested)
            {
                if (!write)
                {
                    avoid.Add(node);
                }
                else if (lostWrite is null)
                {
                    lostWrite = node;
                    lostBecause = error;
                }
                else
                {
                    throw Unknown(requestId.Span, error);
                }
            }
        }
    }

    /// <summary>Closes every connection.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (Node node in nodes.Values)
        {
            await node.CloseAsync().ConfigureAwait(false);
        }

        viewLock.Dispose();
    }

    private static UnknownOutcomeException Unknown(ReadOnlySpan<byte> requestId, Exception cause)
    {
        string id = Convert.ToHexString(requestId);
        return new UnknownOutcomeException(
            $"{cause.Message} The write was sent, so the server may or may not have applied it (request id {id}). " +
            $"Fix: to retry it safely send it again under the same request id {id}.",
            id,
            cause);
    }

    private static string Canonical(string address)
    {
        try
        {
            return KnownServers.CanonicalServerAddress(address);
        }
        catch (FormatException)
        {
            return address;
        }
    }

    private Node NodeAt(string address) => nodes.GetOrAdd(Canonical(address), _ => new Node(address));

    // The topology, fetched once from the seed. A failed fetch leaves the router without a view for a
    // second and sends every request to the seed meanwhile, as the Go client does.
    private async Task<Topology?> ViewAsync(CancellationToken cancellation)
    {
        Topology? held = Volatile.Read(ref view);
        if (held is not null)
        {
            return held;
        }

        await viewLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (view is not null)
            {
                return view;
            }

            if (Environment.TickCount64 < Interlocked.Read(ref viewRetryAtTicks))
            {
                return null;
            }

            try
            {
                Link link = await LinkAsync(seed, cancellation).ConfigureAwait(false);
                Frame answer = await link.RoundTripAsync(
                    Constants.Opcode.OpRingTopology, RandomNumberGenerator.GetBytes(Constants.Limit.RequestIDLen), Topology.WholeViewRequest(), cancellation).ConfigureAwait(false);
                if (answer.Opcode == Constants.Opcode.OpRingReply)
                {
                    Volatile.Write(ref view, Topology.Decode(answer.Payload));
                    return view;
                }
            }
            catch (Exception error) when (error is ConnectionFailedException or ConnectionEndedException or HoardDbException && !cancellation.IsCancellationRequested
                && error is not AuthenticationException and not TrustException)
            {
                // No view: this call goes to the seed, and the next fetch waits for ViewRetryEvery.
            }

            Interlocked.Exchange(ref viewRetryAtTicks, Environment.TickCount64 + (long)ViewRetryEvery.TotalMilliseconds);
            return null;
        }
        finally
        {
            viewLock.Release();
        }
    }

    // The first usable copy of the key's slot; else the seed; else the usable member with the smallest id.
    private Node? Choose(Topology? topology, string database, int slot, HashSet<Node> avoid)
    {
        bool Usable(Node node) => node.IsAvailable && !avoid.Contains(node);
        if (topology is null)
        {
            return Usable(seed) ? seed : null;
        }

        Node? MemberNode(string id) =>
            topology.Addresses.TryGetValue(id, out string? address) && address.Length > 0 ? NodeAt(address) : null;
        List<string> copies = topology.Copies(database, slot)
            .Where(member => member.State != RingMemberState.Down)
            .Select(member => member.Id)
            .ToList();
        foreach (string id in copies)
        {
            Node? node = MemberNode(id);
            if (node is not null && Usable(node))
            {
                return node;
            }
        }

        FramePlan plan = Plan.Frames(
            [new PlanKey(0, copies, Local: false)],
            splitMin: 1,
            member => member.Length == 0 ? Usable(seed) : MemberNode(member) is { } node && Usable(node),
            topology.Members.Select(member => member.Id).ToList());
        if (plan.Frames.Count == 0)
        {
            return null;
        }

        string chosen = plan.Frames[0].Member;
        return chosen.Length == 0 ? seed : MemberNode(chosen);
    }

    // The node's one connection: the open one, or a new one when there is none or the server closed it.
    private async Task<Link> LinkAsync(Node node, CancellationToken cancellation)
    {
        await node.DialLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (node.Link is { IsUp: true } open)
            {
                return open;
            }

            if (node.Link is not null)
            {
                await node.CloseAsync().ConfigureAwait(false);
            }

            try
            {
                node.Link = await Link.ConnectAsync(OptionsFor(node), login, policy, cancellation).ConfigureAwait(false);
                node.HeldUntilTicks = 0;
                return node.Link;
            }
            catch (TrustException)
            {
                node.HeldUntilTicks = Environment.TickCount64 + (long)TrustHold.TotalMilliseconds;
                throw;
            }
            catch (ConnectionFailedException)
            {
                node.HeldUntilTicks = Environment.TickCount64 + (long)DialHold.TotalMilliseconds;
                throw;
            }
        }
        finally
        {
            node.DialLock.Release();
        }
    }

    private HoardDbOptions OptionsFor(Node node) => new()
    {
        Address = node.Address,
        Login = login,
        Fingerprint = options.Fingerprint,
        Fingerprints = options.Fingerprints,
        KnownServers = options.KnownServers,
        Insecure = options.Insecure,
        DialTimeout = node == seed || options.DialTimeout < MemberDialTimeout ? options.DialTimeout : MemberDialTimeout,
        RequestTimeout = options.RequestTimeout,
    };

    private sealed class Node
    {
        internal Node(string address)
        {
            Address = address;
        }

        internal string Address { get; }

        internal SemaphoreSlim DialLock { get; } = new(1, 1);

        internal Link? Link { get; set; }

        internal long HeldUntilTicks { get; set; }

        internal bool IsOpen => Link is { IsUp: true };

        // A node is left alone while a failed dial is held, and tried again afterwards.
        internal bool IsAvailable => Environment.TickCount64 >= HeldUntilTicks;

        internal async Task CloseAsync()
        {
            Link? old = Link;
            Link = null;
            if (old is not null)
            {
                await old.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

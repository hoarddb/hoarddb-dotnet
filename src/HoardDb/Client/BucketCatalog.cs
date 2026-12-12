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
using System.Globalization;
using System.Security.Cryptography;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// The header of each bucket a client has used, learned with describe_bucket. A keyed request is built
/// from the cached header; a SCHEMA_NOT_CURRENT refusal reads the header again and sends the same
/// request once more under the same request id. Nothing is held for a bucket the client has not named.
/// </summary>
internal sealed class BucketCatalog
{
    private readonly RingRouter router;
    private readonly RetryClock clock;
    private readonly ConcurrentDictionary<(string Database, string Bucket), BucketHeader> headers = new();

    /// <summary>Creates the catalog over the ring router <paramref name="router"/>; <paramref name="clock"/> is the retry time source, the system's when null.</summary>
    internal BucketCatalog(RingRouter router, RetryClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(router);
        this.router = router;
        this.clock = clock ?? RetryClock.Real;
    }

    /// <summary>How many buckets have a cached header.</summary>
    internal int Count => headers.Count;

    /// <summary>Asks the node to describe the bucket and caches the answer, replacing any older entry.</summary>
    internal async Task<BucketHeader> DescribeAsync(string database, string bucket, CancellationToken cancellation)
    {
        byte[] body = Canonical.EncodeAdmin(new RingAdminRequest
        {
            Cmd = Constants.Word.AdminCommand.AdminDescribeBucket,
            Database = database,
            Bucket = bucket,
        });
        Frame answer = await router.RoundTripAdminAsync(
            RandomNumberGenerator.GetBytes(Constants.Limit.RequestIDLen), body, cancellation).ConfigureAwait(false);
        if (answer.Opcode == AuthOpcode.Error)
        {
            ErrorFrame refusal = ErrorFrame.Decode(answer.Payload);
            throw Refusals.Of(database, bucket, refusal);
        }

        BucketHeader header = Read(database, bucket, BsonReader.Read(answer.Payload));
        headers[(database, bucket)] = header;
        return header;
    }

    /// <summary>The cached header of the bucket, described first when there is none.</summary>
    internal Task<BucketHeader> HeaderAsync(string database, string bucket, CancellationToken cancellation) =>
        headers.TryGetValue((database, bucket), out BucketHeader? cached)
            ? Task.FromResult(cached)
            : DescribeAsync(database, bucket, cancellation);

    /// <summary>
    /// Sends the request <paramref name="build"/> makes from the header, under <paramref name="requestId"/>, to
    /// the node that owns the key. On SCHEMA_NOT_CURRENT the header is described again and the request is sent
    /// once more; a second refusal in a row throws <see cref="SchemaNotCurrentException"/>. NO_QUORUM,
    /// LEASE_LAPSED, DECL_UNAVAILABLE and UNAVAILABLE are sent again under the same id, after a growing wait,
    /// until <see cref="RingRouter.RequestTimeout"/>; then <see cref="TimeoutException"/> names the last one.
    /// </summary>
    internal Task<Reply> SendKeyedAsync(
        string database, string bucket, ReadOnlyMemory<byte> requestId, Func<BucketHeader, RingKeyedRequest> build, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(build);
        return SendAsync(database, bucket, requestId, header =>
        {
            RingKeyedRequest request = build(header);
            RingWrite write = request.Write ?? throw new KeyedException(
                "A keyed request to the ring carries a write. Fix: build the request with RingKeyedRequest.Write set.");
            return new Built(write.EncID, Write: true, Keyed.Encode(request));
        }, cancellation);
    }

    /// <summary>
    /// Sends the keyed read <paramref name="build"/> makes from the header, under <paramref name="requestId"/>, with the
    /// same header refresh and the same resend of passing refusals as <see cref="SendKeyedAsync"/>. A read that left
    /// and was not answered goes to the next copy of the key.
    /// </summary>
    internal Task<Reply> SendReadAsync(
        string database, string bucket, ReadOnlyMemory<byte> requestId, Func<BucketHeader, (RingPrologue Prologue, RingRead Read)> build, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(build);
        return SendAsync(database, bucket, requestId, header =>
        {
            (RingPrologue prologue, RingRead read) = build(header);
            return new Built(read.EncID, Write: false, KeyedRead.Encode(prologue, read));
        }, cancellation);
    }

    private async Task<Reply> SendAsync(
        string database, string bucket, ReadOnlyMemory<byte> requestId, Func<BucketHeader, Built> build, CancellationToken cancellation)
    {
        BucketHeader header = await HeaderAsync(database, bucket, cancellation).ConfigureAwait(false);
        TimeSpan began = clock.Now;
        int schemaRefusals = 0;
        int passing = 0;
        bool relearned = false;
        while (true)
        {
            Built request;
            try
            {
                request = build(header);
            }
            catch (UndeclaredFieldException undeclared)
            {
                // An alter by another client may have added the field since the header was read: look once more before believing the name is wrong.
                if (relearned)
                {
                    throw new RefusedException("FIELD_TYPE", undeclared.Message);
                }

                relearned = true;
                header = await DescribeAsync(database, bucket, cancellation).ConfigureAwait(false);
                continue;
            }

            Frame answer = await router.RoundTripKeyedAsync(
                database, bucket, request.EncodedId, request.Write, requestId, request.Payload, cancellation).ConfigureAwait(false);
            if (answer.Opcode != AuthOpcode.Error)
            {
                return Reply.Decode(answer.Payload);
            }

            ErrorFrame refusal = ErrorFrame.Decode(answer.Payload);
            if (RetryPolicy.Retries(refusal.Code))
            {
                schemaRefusals = 0;
                passing++;
                await WaitOrGiveUpAsync(database, bucket, requestId, refusal, passing, began, cancellation).ConfigureAwait(false);
                continue;
            }

            if (refusal.CodeName != "SCHEMA_NOT_CURRENT")
            {
                throw Refusals.Of(database, bucket, refusal).About(requestId: Convert.ToHexString(requestId.Span));
            }

            if (++schemaRefusals == 2)
            {
                throw new SchemaNotCurrentException(
                    $"{database}.{bucket} was refused twice with SCHEMA_NOT_CURRENT, the second time after its header was read again: " +
                    $"{refusal.Message}. Nothing was written. Run 'describe bucket {bucket} in {database}' to see the declaration in " +
                    "force, finish an interrupted alter of the bucket by running it again, then repeat the call with the same request id.").About(database, bucket);
            }

            header = await DescribeAsync(database, bucket, cancellation).ConfigureAwait(false);
        }
    }

    // One request as it goes to the router: the id the slot is made from, whether it changes data, and its payload.
    private readonly record struct Built(byte[] EncodedId, bool Write, byte[] Payload);

    // Waits before the next send, or throws when the wait would end after RequestTimeout: the node is not asked once more.
    private async Task WaitOrGiveUpAsync(
        string database, string bucket, ReadOnlyMemory<byte> requestId, ErrorFrame refusal, int failures, TimeSpan began, CancellationToken cancellation)
    {
        TimeSpan timeout = router.RequestTimeout;
        TimeSpan remaining = timeout - (clock.Now - began);
        TimeSpan wait = RetryPolicy.Delay(failures, clock);
        if (wait < remaining)
        {
            await clock.DelayAsync(wait, cancellation).ConfigureAwait(false);
            return;
        }

        if (remaining > TimeSpan.Zero)
        {
            await clock.DelayAsync(remaining, cancellation).ConfigureAwait(false);
        }

        string id = Convert.ToHexString(requestId.Span);
        throw new TimeoutException(
            $"{database}.{bucket} was still refused with {refusal.CodeName} after {timeout.TotalSeconds:0.###} s and {failures} sends under request id {id}: " +
            $"{refusal.Message}. The cluster has not settled. Fix: check that a majority of the nodes are running, then repeat the call under the same " +
            $"request id {id}, or raise HoardDbOptions.RequestTimeout.").About(database, bucket, id);
    }

    private static BucketHeader Read(string database, string bucket, BsonDocument reply)
    {
        try
        {
            ulong id = ulong.Parse(reply["bucket_id"].AsString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            var fields = new List<BucketField>();
            foreach (BsonValue entry in reply["fields"].AsArray())
            {
                BsonDocument field = entry.AsDocument();
                fields.Add(new BucketField(field["id"].AsInt32(), field["name"].AsString(), field["type"].AsString()));
            }

            return new BucketHeader(
                database, bucket, id, reply["state"].AsString(), reply["decl_version"].AsInt64(), reply["schema_version_seen"].AsInt64(), fields);
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new HoardDbException(
                $"The node's description of {database}.{bucket} is not a describe_bucket reply ({error.Message}). " +
                "Fix: check that the node and the driver speak the same protocol version.", error);
        }
    }
}

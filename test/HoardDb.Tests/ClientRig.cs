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
using System.Text.Json;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Tests;

/// <summary>The shared ring-inputs corpus, read for the request bytes a call must send. Nothing is copied into this tree.</summary>
internal static class RingInputRows
{
    internal const string BucketIdText = "2254663609795936277";

    private static readonly Lazy<JsonDocument> Corpus = new(() =>
    {
        string? found = Environment.GetEnvironmentVariable("HOARDDB_TESTDATA");
        for (string? directory = AppContext.BaseDirectory; found is null && directory is not null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "testdata");
            if (File.Exists(Path.Combine(candidate, "driver-vectors", "ring-inputs.json")))
            {
                found = candidate;
            }
        }

        if (found is null)
        {
            throw new FileNotFoundException(
                "driver-vectors/ring-inputs.json was not found above the test directory. Fix: set HOARDDB_TESTDATA to the corpus directory (clients/testdata in the monorepo).");
        }

        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(found, "driver-vectors", "ring-inputs.json")));
    });

    internal static ulong LedgerBucketId => BucketId + 1;

    internal static ulong BucketId => ulong.Parse(BucketIdText, CultureInfo.InvariantCulture);

    /// <summary>The argument document of the first field entry of the store-verb row named <paramref name="name"/>.</summary>
    internal static BsonDocument ArgumentOf(string name)
    {
        foreach (JsonElement row in Corpus.Value.RootElement.GetProperty("rows").EnumerateArray())
        {
            if (row.GetProperty("row").GetString() == name)
            {
                string hex = row.GetProperty("input").GetProperty("write").GetProperty("fields")[0].GetProperty("value_hex").GetString()!;
                return BsonReader.Read(Convert.FromHexString(hex));
            }
        }

        throw new InvalidOperationException($"ring-inputs.json has no row named \"{name}\". Fix: use a row name from the corpus.");
    }

    /// <summary>The payload of the row named <paramref name="name"/>. A keyed row's 20-byte prologue is replaced by zeros, which is what a client with no routing table sends.</summary>
    internal static byte[] Payload(string name, bool keyed)
    {
        foreach (JsonElement row in Corpus.Value.RootElement.GetProperty("rows").EnumerateArray())
        {
            if (row.GetProperty("row").GetString() == name)
            {
                byte[] payload = Convert.FromHexString(row.GetProperty("payload_hex").GetString()!);
                if (keyed)
                {
                    Array.Clear(payload, 0, Constants.Limit.RingPrologueLen);
                }

                return payload;
            }
        }

        throw new InvalidOperationException($"ring-inputs.json has no row named \"{name}\". Fix: use a row name from the corpus.");
    }
}

/// <summary>
/// A client connected to a scripted node, and the exchange of one call with it: the header of a bucket is
/// described once, then the one request frame is read, answered and returned for the test to compare.
/// </summary>
internal sealed class ClientRig : IAsyncDisposable
{
    private readonly HashSet<ulong> described = [];
    private readonly FakeNode node;

    private ClientRig(FakeNode node, HoardDbClient client)
    {
        this.node = node;
        Client = client;
    }

    /// <summary>The client under test.</summary>
    internal HoardDbClient Client { get; }

    /// <summary>The scripted node.</summary>
    internal FakeNode Node => node;

    /// <summary>Starts a node, connects a client and answers the login and the topology request.</summary>
    internal static async Task<ClientRig> StartAsync()
    {
        FakeNode node = await FakeNode.StartAsync();
        var peer = new ScramPeer();
        Task handshake = Task.Run(async () =>
        {
            Frame auth = await node.ReadFrameAsync();
            await node.SendAsync(peer.Challenge(auth));
            Frame proof = await node.ReadFrameAsync();
            await node.SendAsync(peer.Accept(proof));
            Frame topology = await node.ReadFrameAsync();
            Assert.Equal(Constants.Opcode.OpRingTopology, topology.Opcode);
            await node.SendAsync(new Frame(AuthOpcode.Error, topology.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 6, ["message"] = "no view" })));
        });
        HoardDbClient client = await HoardDbClient.ConnectAsync(BucketCatalogTests.Options(node, peer));
        await handshake;
        return new ClientRig(node, client);
    }

    /// <summary>The describe_bucket answer for a bucket of one scalar string, one number and the four store kinds.</summary>
    internal static Frame Described(Frame request, ulong bucketId)
    {
        // The inc rows were written against a second bucket whose third field is a hashStore.
        bool ledger = bucketId == RingInputRows.LedgerBucketId;
        BsonDocument Field(int id, string name, string type) => new() { ["id"] = id, ["name"] = name, ["type"] = type };
        var body = new BsonDocument
        {
            ["cmd"] = "describe_bucket",
            ["bucket_id"] = bucketId.ToString("x16", CultureInfo.InvariantCulture),
            ["state"] = "active",
            ["decl_version"] = 1L,
            ["schema_version_seen"] = 1L,
            ["fields"] = BsonValue.FromArray(
            [
                Field(1, "_id_", "string"),
                Field(2, "Name", "string"),
                ledger ? Field(3, "Ledger", "hashStore") : Field(3, "Age", "int"),
                Field(4, "Friends", "hashStore"),
                Field(5, "Purchases", "fifoStore"),
                Field(6, "Jobs", "heapStore"),
            ]),
        };
        return new Frame(Constants.Opcode.OpRingReply, request.RequestId, BsonWriter.Write(body));
    }

    /// <summary>The reply frame of the answer members <paramref name="answer"/>.</summary>
    internal static Frame Reply(Frame request, BsonDocument answer) =>
        new(Constants.Opcode.OpRingReply, request.RequestId, BsonWriter.Write(answer));

    /// <summary>The write answer of an applied write.</summary>
    internal static BsonDocument Applied() => new() { ["write_outcome"] = "applied", ["copies_confirmed"] = 1 };

    /// <summary>
    /// Runs <paramref name="call"/> against the node: describes the bucket when it has not been, reads the one
    /// request, answers it with <paramref name="answer"/> and returns what the call returned with the request seen.
    /// </summary>
    internal async Task<(T Result, Frame Sent)> ExchangeAsync<T>(Func<Task<T>> call, BsonDocument answer, ulong? bucketId = null, bool describe = true)
    {
        ulong id = bucketId ?? RingInputRows.BucketId;
        Task<T> running = call();
        Frame sent = await NextAsync(running);
        if (describe && described.Add(id))
        {
            Assert.Equal(Constants.Opcode.OpRingAdmin, sent.Opcode);
            await node.SendAsync(Described(sent, id));
            sent = await NextAsync(running);
        }

        await node.SendAsync(Reply(sent, answer));
        return (await running, sent);
    }

    /// <summary>Closes the client and stops the node.</summary>
    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await node.DisposeAsync();
    }

    private async Task<Frame> NextAsync(Task running)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task<Frame> read = node.ReadFrameAsync(limit.Token);
        Task first = await Task.WhenAny(read, running);
        if (first == running)
        {
            await running;
            throw new InvalidOperationException("The call ended before it sent the frame the test expects.");
        }

        return await read;
    }
}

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
/// The store verbs of <see cref="Bucket"/>: each sends the frame of its ring-inputs.json row, reads the answer
/// into the type Go's ring client returns, and a <see cref="Store"/> handle sends the same bytes as the flat call.
/// </summary>
public sealed class StoreVerbTests
{
    private static BsonDocument One(string name, BsonValue value) => new() { [name] = value };

    private static BsonValue Binary(BsonDocument document) => BsonValue.FromBinary(0, BsonWriter.Write(document));

    private static BsonDocument Elements(params BsonDocument[] documents) => new()
    {
        ["found"] = true,
        ["elements"] = BsonValue.FromArray(documents.Select(Binary)),
    };

    private static async Task AssertSentAsync<T>(ClientRig rig, string row, Func<Task<T>> call, BsonDocument answer, ulong? bucketId = null)
    {
        (T _, Frame sent) = await rig.ExchangeAsync(call, answer, bucketId);
        Assert.Equal(Constants.Opcode.OpRingKeyed, sent.Opcode);
        Assert.Equal(RingInputRows.Payload(row, keyed: true), sent.Payload.ToArray());
    }

    [Fact]
    public async Task PushSendsThePushRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        var element = new BsonDocument { ["Item"] = "book", ["Qty"] = 1 };

        await AssertSentAsync(rig, "ring store: push", () => users.PushAsync("ada", "Purchases", element), ClientRig.Applied());
    }

    [Fact]
    public async Task PushManySendsThePushManyRowForAFifoStore()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        BsonDocument argument = RingInputRows.ArgumentOf("ring store: push many to a fifoStore");
        List<BsonDocument> elements = argument["vs"].AsArray().Select(value => BsonReader.Read(value.AsBinaryBytes())).ToList();

        await AssertSentAsync(rig, "ring store: push many to a fifoStore", () => users.PushManyAsync("ada", "Purchases", elements), ClientRig.Applied());
    }

    [Fact]
    public async Task PushHeapSendsThePushHeapRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        var element = new BsonDocument { ["Task"] = "send", ["Tries"] = 0 };

        await AssertSentAsync(rig, "ring store: push to a heapStore", () => users.PushHeapAsync("ada", "Jobs", "job-1", 7, element), ClientRig.Applied());
    }

    [Fact]
    public async Task PushHeapManySendsThePushManyRowForAHeapStore()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        BsonDocument argument = RingInputRows.ArgumentOf("ring store: push many to a heapStore");
        List<HeapEntry> entries = argument["es"].AsArray()
            .Select(value => value.AsDocument())
            .Select(entry => new HeapEntry(entry["e"].AsString(), entry["p"].AsInt64(), BsonReader.Read(entry["v"].AsBinaryBytes())))
            .ToList();

        await AssertSentAsync(rig, "ring store: push many to a heapStore", () => users.PushHeapManyAsync("ada", "Jobs", entries), ClientRig.Applied());
    }

    [Fact]
    public async Task PutSendsThePutRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        await AssertSentAsync(rig, "ring store: put", () => users.PutAsync("ada", "Friends", "grace", One("Name", "Grace")), ClientRig.Applied());
    }

    [Fact]
    public async Task PutManySendsThePutManyRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        BsonDocument argument = RingInputRows.ArgumentOf("ring store: put many to a hashStore");
        List<KeyedEntry> entries = argument["kvs"].AsArray()
            .Select(value => value.AsDocument())
            .Select(entry => new KeyedEntry(entry["k"].AsString(), BsonReader.Read(entry["v"].AsBinaryBytes())))
            .ToList();

        await AssertSentAsync(rig, "ring store: put many to a hashStore", () => users.PutManyAsync("ada", "Friends", entries), ClientRig.Applied());
    }

    [Fact]
    public async Task TakeSendsTheTakeRowAndReturnsTheElementOrNull()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? taken, Frame sent) = await rig.ExchangeAsync(() => users.TakeAsync("ada", "Friends", "grace"), Elements(One("Name", "Grace")));
        Assert.Equal(RingInputRows.Payload("ring store: take", keyed: true), sent.Payload.ToArray());
        Assert.Equal("Grace", taken!["Name"].AsString());

        (BsonDocument? none, Frame _) = await rig.ExchangeAsync(() => users.TakeAsync("ada", "Friends", "ghost"), new BsonDocument { ["found"] = false });
        Assert.Null(none);
    }

    [Fact]
    public async Task PopNSendsThePopRowAndReturnsTheElementsInOrder()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (IReadOnlyList<BsonDocument> popped, Frame sent) = await rig.ExchangeAsync(
            () => users.PopNAsync("ada", "Friends", 3), Elements(One("n", 1), One("n", 2)));

        Assert.Equal(RingInputRows.Payload("ring keyed: pop up to three elements", keyed: true), sent.Payload.ToArray());
        Assert.Equal([1, 2], popped.Select(element => element["n"].AsInt32()));
    }

    [Fact]
    public async Task PopWithNoCountSendsAPopWithNoArgumentAndAnEmptyStoreIsNull()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? none, Frame sent) = await rig.ExchangeAsync(() => users.PopAsync("ada", "Purchases"), new BsonDocument { ["found"] = false });

        byte[] expected = Keyed.Encode(new RingKeyedRequest
        {
            Write = new RingWrite
            {
                Class = Constants.WriteClass.OpStoreVerb,
                BucketID = RingInputRows.BucketId,
                DeclVersion = 1,
                SchemaSeen = 1,
                EncID = [0x50, 0x61, 0x64, 0x61, 0x00, 0x00],
                Fields = [new RingFieldWrite { FieldID = 5, Verb = Constants.Verb.VerbPop }],
            },
        });
        Assert.Equal(expected, sent.Payload.ToArray());
        Assert.Null(none);
    }

    [Fact]
    public async Task IncSendsTheIncRowsWithAndWithoutTheElementBack()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket ledger = rig.Client.Bucket("app", "Account");
        var amounts = new BsonDocument { ["Amount"] = 1, ["Tax"] = 30 };

        await AssertSentAsync(
            rig, "ring store: inc creates an element", () => ledger.IncAsync("p1", "Ledger", "2026-11-05T14", amounts), ClientRig.Applied(), RingInputRows.LedgerBucketId);

        BsonDocument after = ClientRig.Applied();
        after["elements"] = BsonValue.FromArray([Binary(new BsonDocument { ["Amount"] = 1, ["Tax"] = 30 })]);
        (IncResult result, Frame sent) = await rig.ExchangeAsync(
            () => ledger.IncAfterAsync("p1", "Ledger", "2026-11-05T14", amounts), after, RingInputRows.LedgerBucketId);
        Assert.Equal(RingInputRows.Payload("ring store: inc with return after", keyed: true), sent.Payload.ToArray());
        Assert.Equal(30, result.Element!["Tax"].AsInt32());
        Assert.Equal("applied", result.Write.Outcome);
    }

    [Fact]
    public async Task AnIncOfADecimalOrAStringIsRefusedBeforeAnythingIsSent()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        await Assert.ThrowsAsync<ArgumentException>(
            () => users.IncAsync("ada", "Friends", "k", new BsonDocument { ["Amount"] = BsonValue.FromDecimal128(1.5m) }));
        await Assert.ThrowsAsync<ArgumentException>(() => users.IncAsync("ada", "Friends", "k", new BsonDocument { ["Amount"] = "12" }));
        Assert.False(await rig.Node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task PeekSendsThePeekRowAndReadsKeysAndPriorities()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        BsonDocument answer = Elements(One("Task", "send"), One("Task", "mail"));
        answer["keys"] = BsonValue.FromArray([BsonValue.FromString("job-1"), BsonValue.FromString("job-2")]);
        answer["priorities"] = BsonValue.FromArray([BsonValue.FromInt64(7), BsonValue.FromInt64(3)]);

        (ElementPage page, Frame sent) = await rig.ExchangeAsync(() => users.PeekAsync("ada", "Friends", 2), answer);

        Assert.Equal(RingInputRows.Payload("ring keyed: a heapStore peek carries entry ids and priorities", keyed: true), sent.Payload.ToArray());
        Assert.Equal(["job-1", "job-2"], page.Keys);
        Assert.Equal([7L, 3L], page.Priorities);
        Assert.Equal("mail", page.Elements[1]["Task"].AsString());
    }

    [Fact]
    public async Task StoreGetSendsTheStoreGetRowAndAMissingKeyIsNull()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? found, Frame sent) = await rig.ExchangeAsync(() => users.StoreGetAsync("ada", "Friends", "grace"), Elements(One("Name", "Grace")));
        Assert.Equal(RingInputRows.Payload("ring keyed: read one element by key (store_get)", keyed: true), sent.Payload.ToArray());
        Assert.Equal("Grace", found!["Name"].AsString());

        (BsonDocument? none, Frame _) = await rig.ExchangeAsync(() => users.StoreGetAsync("ada", "Friends", "ghost"), new BsonDocument { ["found"] = false });
        Assert.Null(none);
    }

    [Fact]
    public async Task StoreListSendsTheStoreListRowAndReadsThePage()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        BsonDocument answer = Elements(One("Name", "Grace"));
        answer["more"] = true;
        answer["cursor"] = BsonValue.FromBinary(0, [4, 2]);

        (ElementPage page, Frame sent) = await rig.ExchangeAsync(() => users.StoreListAsync("ada", "Friends", limit: 2), answer);

        Assert.Equal(RingInputRows.Payload("ring keyed: a hashStore page carries the keys", keyed: true), sent.Payload.ToArray());
        Assert.True(page.More);
        Assert.Equal(new byte[] { 4, 2 }, page.Cursor);
    }

    [Fact]
    public async Task StoreCountSendsTheStoreCountRowAndReturnsTheCount()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (long count, Frame sent) = await rig.ExchangeAsync(() => users.StoreCountAsync("ada", "Purchases"), new BsonDocument { ["count"] = 12L });

        Assert.Equal(RingInputRows.Payload("ring store: store count", keyed: true), sent.Payload.ToArray());
        Assert.Equal(12L, count);
    }

    [Fact]
    public async Task APushToAHashStoreIsRefusedBeforeAnythingIsSentAndNamesTheVerbThatFits()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<WriteResult> running = users.PushAsync("ada", "Friends", One("x", 1));
        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));

        RefusedException refusal = await Assert.ThrowsAsync<RefusedException>(() => running);

        Assert.Equal("FIELD_TYPE", refusal.Code);
        Assert.Contains("Friends is a hashStore", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("PushHeapAsync", refusal.Message, StringComparison.Ordinal);
        Assert.False(await rig.Node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)), "a request was sent for a verb the field's store does not take");
    }

    [Fact]
    public async Task ANameThatIsNotAStoreIsRefusedNamingTheStoreFields()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<WriteResult> running = users.PushAsync("ada", "Name", One("x", 1));
        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));

        RefusedException refusal = await Assert.ThrowsAsync<RefusedException>(() => running);

        Assert.Contains("Name", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Purchases fifoStore", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACountOutsideTheLimitsIsRefusedBeforeAnythingIsSent()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.PopNAsync("ada", "Friends", 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.PeekAsync("ada", "Friends", 101));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => users.StoreListAsync("ada", "Friends", limit: 1001));
        await Assert.ThrowsAsync<ArgumentException>(() => users.PushManyAsync("ada", "Purchases", []));
        Assert.False(await rig.Node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task AStoreHandleSendsByteForByteTheFrameOfTheFlatCall()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Store purchases = users.Field("ada", "Purchases");
        Store friends = users.Field("ada", "Friends");
        Store jobs = users.Field("ada", "Jobs");
        BsonDocument everything = ClientRig.Applied();
        everything["found"] = true;
        everything["elements"] = BsonValue.FromArray([Binary(One("n", 1))]);
        everything["count"] = 3L;
        BsonDocument element = One("n", 1);

        async Task SameAsync<T>(Func<Task<T>> flat, Func<Task<T>> handle)
        {
            (T _, Frame viaFlat) = await rig.ExchangeAsync(flat, everything);
            (T _, Frame viaHandle) = await rig.ExchangeAsync(handle, everything);
            Assert.Equal(viaFlat.Opcode, viaHandle.Opcode);
            Assert.Equal(viaFlat.Payload.ToArray(), viaHandle.Payload.ToArray());
        }

        await SameAsync(() => users.PushAsync("ada", "Purchases", element), () => purchases.PushAsync(element));
        await SameAsync(() => users.PushManyAsync("ada", "Purchases", [element, element]), () => purchases.PushManyAsync([element, element]));
        await SameAsync(() => users.PopAsync("ada", "Purchases"), () => purchases.PopAsync());
        await SameAsync(() => users.PopNAsync("ada", "Purchases", 2), () => purchases.PopNAsync(2));
        await SameAsync(() => users.PeekAsync("ada", "Purchases", 2), () => purchases.PeekAsync(2));
        await SameAsync(() => users.StoreListAsync("ada", "Purchases", 5, [1]), () => purchases.StoreListAsync(5, [1]));
        await SameAsync(() => users.StoreCountAsync("ada", "Purchases"), () => purchases.StoreCountAsync());
        await SameAsync(() => users.PutAsync("ada", "Friends", "k", element), () => friends.PutAsync("k", element));
        await SameAsync(() => users.PutManyAsync("ada", "Friends", [new KeyedEntry("a", element), new KeyedEntry("b", element)]), () => friends.PutManyAsync([new KeyedEntry("a", element), new KeyedEntry("b", element)]));
        await SameAsync(() => users.StoreGetAsync("ada", "Friends", "k"), () => friends.StoreGetAsync("k"));
        await SameAsync(() => users.TakeAsync("ada", "Friends", "k"), () => friends.TakeAsync("k"));
        await SameAsync(() => users.IncAsync("ada", "Friends", "k", One("n", 1)), () => friends.IncAsync("k", One("n", 1)));
        await SameAsync(() => users.IncAfterAsync("ada", "Friends", "k", One("n", 1)), () => friends.IncAfterAsync("k", One("n", 1)));
        await SameAsync(() => users.PushHeapAsync("ada", "Jobs", "e", 3, element), () => jobs.PushHeapAsync("e", 3, element));
        await SameAsync(() => users.PushHeapManyAsync("ada", "Jobs", [new HeapEntry("e", 3, element)]), () => jobs.PushHeapManyAsync([new HeapEntry("e", 3, element)]));
    }
}

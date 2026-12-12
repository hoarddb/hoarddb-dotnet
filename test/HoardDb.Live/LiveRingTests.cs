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

using HoardDb.Bson;
using Xunit;
using Xunit.Abstractions;

namespace HoardDb.Live;

/// <summary>
/// The live plan against a real three-node ring: every public method once, a write through a member that does
/// not own the document, a killed owner, a connection the server closed, and the trust and login refusals.
/// A failure here may be a real driver bug: the message names the expected value and the actual one.
/// </summary>
public sealed class LiveRingTests(ITestOutputHelper output)
{
    private static BsonDocument Doc(string name, int age = 30) => new() { ["Name"] = name, ["Age"] = age };

    private static BsonDocument Item(string text) => new() { ["Text"] = text };

    [LiveFact]
    public async Task EveryDocumentVerbRunsOnce()
    {
        await using HoardDbClient client = await LiveRing.ConnectAsync();
        Bucket users = client.Bucket(LiveRing.Database, LiveRing.BucketName);
        string id = LiveRing.Unique("doc");

        WriteResult inserted = await users.InsertAsync(id, Doc("Ada"));
        Assert.Equal("applied", inserted.Outcome);

        BsonDocument? got = await users.GetAsync(id);
        Assert.NotNull(got);
        Assert.Equal("Ada", got["Name"].AsString());

        BsonDocument? fields = await users.GetFieldsAsync(id, ["Name"]);
        Assert.NotNull(fields);
        Assert.Equal("Ada", fields["Name"].AsString());

        WriteResult updated = await users.UpdateAsync(id, new Update { Set = new BsonDocument { ["Age"] = 31 } });
        Assert.Equal("applied", updated.Outcome);
        Assert.Equal(31, (await users.GetAsync(id))!["Age"].AsInt32());

        string other = LiveRing.Unique("doc");
        await users.UpsertAsync(other, Doc("Grace", 40));
        Assert.Equal("Grace", (await users.GetAsync(other))!["Name"].AsString());

        // A list is node-local: it answers only for documents in slots the dialled member owns (docs/user/limitations.md),
        // while count fans out to every owner. So the document must appear exactly once across one client per member.
        int graceRows = 0;
        for (int node = 0; node < 3; node++)
        {
            await using HoardDbClient viaNode = await LiveRing.ConnectAsync(node);
            EntryPage page = await viaNode.Bucket(LiveRing.Database, LiveRing.BucketName).ListAsync(new BsonDocument { ["Name"] = "Grace" });
            graceRows += page.Entries.Count(entry => entry.Id == other);
        }

        Assert.Equal(1, graceRows);
        Assert.True(await users.CountAsync() >= 2, "count of the bucket after two documents");
        Assert.Equal(1, await users.CountAsync(new BsonDocument { ["Name"] = "Grace" }));

        WriteResult deleted = await users.DeleteAsync(id);
        Assert.Equal("applied", deleted.Outcome);
        Assert.Null(await users.GetAsync(id));
        await users.DeleteAsync(other);
    }

    [LiveFact]
    public async Task EveryStoreVerbRunsOnce()
    {
        await using HoardDbClient client = await LiveRing.ConnectAsync();
        Bucket users = client.Bucket(LiveRing.Database, LiveRing.BucketName);
        string id = LiveRing.Unique("stores");
        await users.InsertAsync(id, Doc("Stores"));

        // fifoStore: pop takes the oldest.
        await users.PushAsync(id, "Purchases", Item("one"));
        await users.PushManyAsync(id, "Purchases", [Item("two"), Item("three")]);
        ElementPage peeked = await users.PeekAsync(id, "Purchases", 3);
        Assert.Equal(["one", "two", "three"], peeked.Elements.Select(element => element["Text"].AsString()));
        Assert.Equal("one", (await users.PopAsync(id, "Purchases"))!["Text"].AsString());
        IReadOnlyList<BsonDocument> popped = await users.PopNAsync(id, "Purchases", 2);
        Assert.Equal(["two", "three"], popped.Select(element => element["Text"].AsString()));
        Assert.Null(await users.PopAsync(id, "Purchases"));

        // lifoStore through the Store handle: pop takes the newest.
        Store photos = users.Field(id, "Photos");
        await photos.PushAsync(Item("old"));
        await photos.PushAsync(Item("new"));
        Assert.Equal("new", (await photos.PopAsync())!["Text"].AsString());

        // hashStore: keyed.
        await users.PutAsync(id, "Friends", "grace", Item("Grace"));
        await users.PutManyAsync(id, "Friends", [new KeyedEntry("alan", Item("Alan")), new KeyedEntry("edsger", Item("Edsger"))]);
        Assert.Equal("Grace", (await users.StoreGetAsync(id, "Friends", "grace"))!["Text"].AsString());
        Assert.Equal(3, await users.StoreCountAsync(id, "Friends"));
        ElementPage friends = await users.StoreListAsync(id, "Friends");
        Assert.Equal(3, friends.Elements.Count);
        Assert.Equal("Alan", (await users.TakeAsync(id, "Friends", "alan"))!["Text"].AsString());
        Assert.Null(await users.StoreGetAsync(id, "Friends", "alan"));

        // btreeStore with counters: inc and incAfter.
        await users.PutAsync(id, "Recipes", "count", new BsonDocument { ["Cooked"] = 1 });
        WriteResult incremented = await users.IncAsync(id, "Recipes", "count", new BsonDocument { ["Cooked"] = 2 });
        Assert.Equal("applied", incremented.Outcome);
        IncResult after = await users.IncAfterAsync(id, "Recipes", "count", new BsonDocument { ["Cooked"] = 3 });
        Assert.Equal(6, Number(after.Element!["Cooked"]));

        // heapStore: pop takes the highest priority first.
        await users.PushHeapAsync(id, "Books", "low", 9, Item("later"));
        await users.PushHeapManyAsync(id, "Books", [new HeapEntry("soon", 1, Item("soon")), new HeapEntry("mid", 5, Item("mid"))]);
        ElementPage heap = await users.PeekAsync(id, "Books", 3);
        Assert.Equal(["low", "mid", "soon"], heap.Keys);
        Assert.Equal([9L, 5L, 1L], heap.Priorities);
        Assert.Equal("later", (await users.PopAsync(id, "Books"))!["Text"].AsString());

        await users.DeleteAsync(id);
    }

    [LiveFact]
    public async Task AWriteThroughEachMemberIsVisibleThroughEveryOther()
    {
        var clients = new List<HoardDbClient>();
        try
        {
            for (int node = 0; node < 3; node++)
            {
                clients.Add(await LiveRing.ConnectAsync(node));
            }

            var ids = new List<string>();
            for (int writer = 0; writer < 3; writer++)
            {
                Bucket bucket = clients[writer].Bucket(LiveRing.Database, LiveRing.BucketName);
                for (int number = 0; number < 8; number++)
                {
                    string id = LiveRing.Unique($"via{writer}");
                    WriteResult result = await bucket.InsertAsync(id, Doc($"writer {writer}"));
                    Assert.Equal("applied", result.Outcome);
                    ids.Add(id);
                }
            }

            foreach (HoardDbClient reader in clients)
            {
                Bucket bucket = reader.Bucket(LiveRing.Database, LiveRing.BucketName);
                foreach (string id in ids)
                {
                    Assert.NotNull(await bucket.GetAsync(id));
                }
            }
        }
        finally
        {
            foreach (HoardDbClient client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [LiveHostFact]
    public async Task AKilledMemberYieldsItsCopyAndARestartedOneIsRedialled()
    {
        await using HoardDbClient client = await LiveRing.ConnectAsync();
        Bucket users = client.Bucket(LiveRing.Database, LiveRing.BucketName);
        var ids = Enumerable.Range(0, 30).Select(number => LiveRing.Unique($"kill{number}")).ToList();
        foreach (string id in ids)
        {
            Assert.Equal("applied", (await users.InsertAsync(id, Doc(id))).Outcome);
        }

        await AssertAllReadAsync(users, ids, "before the kill");

        string killed = await LiveRing.AskHostAsync("kill 3");
        Assert.True(killed == "ok", $"the host could not kill node 3: {killed}");
        await AssertAllReadAsync(users, ids, "with node 3 killed: the owner's connection ended, each read must fall back to a copy");

        string started = await LiveRing.AskHostAsync("start 3");
        Assert.True(started == "ok", $"the host could not start node 3: {started}");
        await AssertAllReadAsync(users, ids, "after node 3 was started again: the closed connection must be redialled");
        foreach (string id in ids)
        {
            Assert.Equal("applied", (await users.UpdateAsync(id, new Update { Set = new BsonDocument { ["Age"] = 41 } })).Outcome);
        }

        // A list is node-local (docs/user/limitations.md, BUG-0849): a member answers only for documents in slots it owns,
        // so a filtered list through three members totals exactly one row, whichever member owns it. Count fans out, so
        // every member must report the whole total. Checked for every document, after the restart.
        var verdicts = new List<string>();
        var listedTotals = ids.ToDictionary(id => id, _ => 0);
        for (int node = 0; node < 3; node++)
        {
            await using HoardDbClient viaNode = await LiveRing.ConnectAsync(node);
            Bucket there = viaNode.Bucket(LiveRing.Database, LiveRing.BucketName);
            foreach (string id in ids)
            {
                EntryPage listed = await there.ListAsync(new BsonDocument { ["Name"] = id });
                listedTotals[id] += listed.Entries.Count;
                long counted = await there.CountAsync(new BsonDocument { ["Name"] = id });
                Assert.True(counted == 1, $"member {node + 1} ({LiveRing.Addresses[node]}): count of Name={id} was {counted}, expected 1 (count fans out)");
            }

            verdicts.Add($"member {node + 1} ({LiveRing.Addresses[node]}): list of Name={ids[0]} {(await there.ListAsync(new BsonDocument { ["Name"] = ids[0] })).Entries.Count}");
        }

        output.WriteLine(string.Join("; ", verdicts));
        output.WriteLine($"documents listed once across the three members: {listedTotals.Count(pair => pair.Value == 1)} of {ids.Count}");
        Assert.True(listedTotals.All(pair => pair.Value == 1),
            $"each document must be listed by exactly one member after node 3 was restarted: {string.Join(", ", listedTotals.Where(pair => pair.Value != 1).Select(pair => $"{pair.Key}={pair.Value}"))}");
    }

    [LiveIdleFact]
    public async Task ACallAfterTheServerClosedAnIdleConnectionIsRedialled()
    {
        string seconds = LiveRing.Raw("HOARDDB_TEST_IDLE_SECONDS");
        await using HoardDbClient client = await LiveRing.ConnectAsync();
        Bucket users = client.Bucket(LiveRing.Database, LiveRing.BucketName);
        string id = LiveRing.Unique("idle");
        await users.InsertAsync(id, Doc("Idle"));
        await Task.Delay(TimeSpan.FromSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("Idle", (await users.GetAsync(id))!["Name"].AsString());
        Assert.Equal("applied", (await users.UpdateAsync(id, new Update { Set = new BsonDocument { ["Age"] = 2 } })).Outcome);
    }

    [LiveFact]
    public async Task AWrongFingerprintIsRefusedBeforeThePasswordIsSent()
    {
        HoardDbOptions options = LiveRing.Options(password: "not-the-password-at-all");
        options.Fingerprints = [];
        options.Fingerprint = "SHA256:" + new string('0', 64);

        // A wrong password too: were the password sent first, the refusal would be a rejected login, not a trust failure.
        TrustException refused = await Assert.ThrowsAsync<TrustException>(() => HoardDbClient.ConnectAsync(options));
        Assert.Equal(TrustFailure.PinMismatch, refused.Failure);
        Assert.StartsWith("SHA256:", refused.PresentedFingerprint);
        Assert.Contains(refused.PresentedFingerprint!, LiveRing.Fingerprints);
    }

    [LiveFact]
    public async Task AWrongPasswordGivesTheRejectedError()
    {
        AuthenticationException refused = await Assert.ThrowsAsync<AuthenticationException>(
            () => HoardDbClient.ConnectAsync(LiveRing.Options(password: "not-the-password-at-all")));
        Assert.Equal(AuthenticationFailure.Rejected, refused.Kind);
        Assert.True(refused.IsFinal);
        Assert.Contains(LiveRing.AdminUser, refused.Message);
    }

    [LivePasswordChangeFact]
    public async Task AChangedPasswordGivesPasswordChanged()
    {
        const string user = "livechange";
        const string before = "live-change-first-8f2a";
        var login = new Login(user, before);
        var options = LiveRing.Options();
        options.User = string.Empty;
        options.Password = string.Empty;
        options.Login = login;

        await using (HoardDbClient first = await HoardDbClient.ConnectAsync(options))
        {
            string answer = await LiveRing.AskHostAsync("alter-password");
            Assert.True(answer == "ok", $"the host could not change the password of {user}: {answer}");
        }

        // The first sighting of a foreign salt may be a node that has not applied the change yet: LaggingNode, and the
        // login lives. The same salt from a second member means the password changed: PasswordChanged, and it ends.
        AuthenticationException lagging = await Assert.ThrowsAsync<AuthenticationException>(() => HoardDbClient.ConnectAsync(options));
        Assert.Equal(AuthenticationFailure.LaggingNode, lagging.Kind);
        Assert.False(lagging.IsFinal);

        var second = LiveRing.Options(1);
        second.User = string.Empty;
        second.Password = string.Empty;
        second.Login = login;
        AuthenticationException refused = await Assert.ThrowsAsync<AuthenticationException>(() => HoardDbClient.ConnectAsync(second));
        Assert.Equal(AuthenticationFailure.PasswordChanged, refused.Kind);
        Assert.True(refused.IsFinal);
        Assert.Contains(user, refused.Message);
    }

    private static long Number(BsonValue value) => value.Type == BsonType.Int32 ? value.AsInt32() : value.AsInt64();

    private static async Task AssertAllReadAsync(Bucket users, IReadOnlyList<string> ids, string when)
    {
        foreach (string id in ids)
        {
            BsonDocument? found = null;
            try
            {
                found = await users.GetAsync(id);
            }
            catch (HoardDbException error)
            {
                Assert.Fail($"{when}: get of {id} threw {error.GetType().Name}: {error.Message}");
            }

            Assert.True(found is not null, $"{when}: get of {id} found nothing, expected the document");
            Assert.Equal(id, found["Name"].AsString());
        }
    }
}

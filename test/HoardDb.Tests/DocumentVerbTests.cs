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
/// The document verbs of <see cref="Bucket"/>: each sends the request frame of its ring-inputs.json row,
/// and each reads the answer into the type Go's ring client returns.
/// </summary>
public sealed class DocumentVerbTests
{
    private const string Keyed = "ring keyed: ";

    private static BsonDocument Ada() => new() { ["Name"] = "Ada" };

    private static BsonDocument Found(BsonDocument document) => new()
    {
        ["found"] = true,
        ["elements"] = BsonValue.FromArray([BsonValue.FromBinary(0, BsonWriter.Write(document))]),
    };

    [Fact]
    public async Task ConnectAsyncLogsInAndDisposeAsyncClosesEveryConnection()
    {
        ClientRig rig = await ClientRig.StartAsync();
        Assert.Equal(1, rig.Client.OpenConnections);
        await rig.Client.DisposeAsync();
        Assert.Equal(0, rig.Client.OpenConnections);
        await rig.Node.DisposeAsync();
    }

    [Fact]
    public async Task InsertSendsTheInsertRowAndReturnsTheWriteResult()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (WriteResult result, Frame sent) = await rig.ExchangeAsync(() => users.InsertAsync("ada", Ada()), ClientRig.Applied());

        Assert.Equal(Constants.Opcode.OpRingKeyed, sent.Opcode);
        Assert.Equal(RingInputRows.Payload(Keyed + "insert one document", keyed: true), sent.Payload.ToArray());
        Assert.Equal("applied", result.Outcome);
        Assert.Equal(1, result.Copies);
        Assert.False(result.NotApplied);
    }

    [Fact]
    public async Task UpsertSendsTheUpsertRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (WriteResult _, Frame sent) = await rig.ExchangeAsync(() => users.UpsertAsync("ada", Ada()), ClientRig.Applied());

        Assert.Equal(RingInputRows.Payload(Keyed + "upsert", keyed: true), sent.Payload.ToArray());
    }

    [Fact]
    public async Task UpdateWithAGuardAndReturnAfterSendsTheGuardRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        var change = new Update { Set = new BsonDocument { ["Name"] = "shipped" } };
        var options = new WriteOptions { Guard = new BsonDocument { ["Name"] = "processing" }, Return = ReturnMode.After };
        BsonDocument answer = ClientRig.Applied();
        answer["document"] = BsonValue.FromBinary(0, BsonWriter.Write(new BsonDocument { ["_id_"] = "ada", ["Name"] = "shipped" }));

        (WriteResult result, Frame sent) = await rig.ExchangeAsync(() => users.UpdateAsync("ada", change, options), answer);

        Assert.Equal(RingInputRows.Payload("ring update guard applied", keyed: true), sent.Payload.ToArray());
        Assert.Equal("shipped", result.Document!["Name"].AsString());
    }

    [Fact]
    public async Task AGuardThatDidNotHoldIsAResultAndNotAnError()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        var change = new Update { Set = new BsonDocument { ["Name"] = "shipped" } };
        var options = new WriteOptions { Guard = new BsonDocument { ["Name"] = "processing" } };
        var answer = new BsonDocument { ["write_outcome"] = "not_applied", ["reason"] = "guard", ["guard_field"] = "Name" };

        (WriteResult result, Frame _) = await rig.ExchangeAsync(() => users.UpdateAsync("ada", change, options), answer);

        Assert.True(result.NotApplied);
        Assert.Equal("guard", result.Reason);
        Assert.Equal("Name", result.GuardField);
    }

    [Fact]
    public async Task UpdateWithManyOperatorsSendsWhatTheEncoderWritesForThem()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        var change = new Update { Inc = new BsonDocument { ["Age"] = 1 }, Unset = ["Name"] };

        (WriteResult _, Frame sent) = await rig.ExchangeAsync(() => users.UpdateAsync("ada", change), ClientRig.Applied());

        byte[] expected = Wire.Keyed.Encode(new RingKeyedRequest
        {
            Write = new RingWrite
            {
                Class = Constants.WriteClass.OpUpdate,
                BucketID = RingInputRows.BucketId,
                DeclVersion = 1,
                SchemaSeen = 1,
                EncID = [0x50, 0x61, 0x64, 0x61, 0x00, 0x00],
                Fields =
                [
                    new RingFieldWrite { FieldID = 2, Operator = Constants.UpdateOperator.UpdateUnset },
                    new RingFieldWrite { FieldID = 3, Operator = Constants.UpdateOperator.UpdateInc, Value = [0x10, 1, 0, 0, 0] },
                ],
            },
        });
        Assert.Equal(expected, sent.Payload.ToArray());
    }

    [Fact]
    public async Task DeleteSendsTheDeleteRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (WriteResult _, Frame sent) = await rig.ExchangeAsync(() => users.DeleteAsync("ada"), ClientRig.Applied());

        Assert.Equal(RingInputRows.Payload(Keyed + "delete", keyed: true), sent.Payload.ToArray());
    }

    [Fact]
    public async Task GetSendsTheGetRowAndReturnsTheDocument()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? document, Frame sent) = await rig.ExchangeAsync(() => users.GetAsync("ada"), Found(Ada()));

        Assert.Equal(RingInputRows.Payload(Keyed + "get one document", keyed: true), sent.Payload.ToArray());
        Assert.Equal("Ada", document!["Name"].AsString());
    }

    [Fact]
    public async Task GetOfAMissingDocumentIsNullAndNotAnError()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? document, Frame _) = await rig.ExchangeAsync(() => users.GetAsync("ghost"), new BsonDocument { ["found"] = false });

        Assert.Null(document);
    }

    [Fact]
    public async Task GetFieldsSendsTheGetFieldsRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (BsonDocument? document, Frame sent) = await rig.ExchangeAsync(() => users.GetFieldsAsync("ada", ["Name"]), Found(Ada()));

        Assert.Equal(RingInputRows.Payload(Keyed + "get only the named fields (get_fields)", keyed: true), sent.Payload.ToArray());
        Assert.Equal("Ada", document!["Name"].AsString());
    }

    [Fact]
    public async Task ListSendsTheListRowAndReadsTheEntries()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        byte[] entry = [0, 7, 6, 0x50, 0x61, 0x64, 0x61, 0x00, 0x00];
        byte[] body = BsonWriter.Write(Ada());
        byte[] blob = [.. entry, .. Uvarint.Encode((ulong)body.Length), .. body];
        var answer = new BsonDocument { ["entries"] = BsonValue.FromBinary(0, blob), ["more"] = true, ["cursor"] = BsonValue.FromBinary(0, [9, 9]) };

        (EntryPage page, Frame sent) = await rig.ExchangeAsync(() => users.ListAsync(), answer, describe: false);

        Assert.Equal(Constants.Opcode.OpRingList, sent.Opcode);
        Assert.Equal(RingInputRows.Payload("ring list: the first page of a bucket", keyed: false), sent.Payload.ToArray());
        Entry only = Assert.Single(page.Entries);
        Assert.Equal("ada", only.Id);
        Assert.Equal("Ada", only.Body["Name"].AsString());
        Assert.True(page.More);
        Assert.Equal(new byte[] { 9, 9 }, page.Cursor);
    }

    [Fact]
    public async Task ListWithNamedFieldsSendsTheFieldsRow()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (EntryPage page, Frame sent) = await rig.ExchangeAsync(
            () => users.ListAsync(page: new PageRequest { Fields = ["Name", "Bio"] }), new BsonDocument(), describe: false);

        Assert.Equal(RingInputRows.Payload("ring list: only the named fields", keyed: false), sent.Payload.ToArray());
        Assert.Empty(page.Entries);
        Assert.False(page.More);
    }

    [Fact]
    public async Task CountSendsTheCountRowAndReturnsTheCount()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");

        (long count, Frame sent) = await rig.ExchangeAsync(() => users.CountAsync(), new BsonDocument { ["count"] = 41L }, describe: false);

        Assert.Equal(Constants.Opcode.OpRingCount, sent.Opcode);
        Assert.Equal(RingInputRows.Payload("ring count: documents in a bucket", keyed: false), sent.Payload.ToArray());
        Assert.Equal(41L, count);
    }

    [Fact]
    public async Task AFieldTheBucketDoesNotDeclareIsRefusedNamingTheFixAfterTheHeaderIsReadAgain()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<WriteResult> running = users.InsertAsync("ada", new BsonDocument { ["Nmae"] = "Ada" });

        Frame first = await rig.Node.ReadFrameAsync();
        await rig.Node.SendAsync(ClientRig.Described(first, RingInputRows.BucketId));
        Frame again = await rig.Node.ReadFrameAsync();
        Assert.Equal(Constants.Opcode.OpRingAdmin, again.Opcode);
        await rig.Node.SendAsync(ClientRig.Described(again, RingInputRows.BucketId));

        HoardDbException refusal = await Assert.ThrowsAsync<RefusedException>(() => running);
        Assert.Contains("Nmae", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("alter bucket User in app", refusal.Message, StringComparison.Ordinal);
        Assert.False(await rig.Node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)), "a request was sent for a field the bucket does not declare");
    }

    [Fact]
    public async Task AStoreFieldInADocumentIsRefusedBeforeAnythingIsSent()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<WriteResult> running = users.InsertAsync("ada", new BsonDocument { ["Purchases"] = 1 });

        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));

        RefusedException refusal = await Assert.ThrowsAsync<RefusedException>(() => running);
        Assert.Equal("FIELD_TYPE", refusal.Code);
        Assert.Contains("Push", refusal.Message, StringComparison.Ordinal);
        Assert.False(await rig.Node.ReceivedAnythingAsync(TimeSpan.FromMilliseconds(300)), "a request was sent for a store written as a scalar");
    }

    [Fact]
    public async Task ANotFoundRefusalIsANotFoundExceptionThatNamesTheCommand()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<WriteResult> running = users.DeleteAsync("ghost");
        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));
        Frame sent = await rig.Node.ReadFrameAsync();
        await rig.Node.SendAsync(new Frame(AuthOpcode.Error, sent.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 1, ["message"] = "no document ghost" })));

        NotFoundException missing = await Assert.ThrowsAsync<NotFoundException>(() => running);
        Assert.Contains("no document ghost", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGetThatTheServerRefusesIsARefusalAndNotAMiss()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<BsonDocument?> running = users.GetAsync("ada");
        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));
        Frame sent = await rig.Node.ReadFrameAsync();
        await rig.Node.SendAsync(new Frame(AuthOpcode.Error, sent.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 4, ["message"] = "bad read" })));

        RefusedException refused = await Assert.ThrowsAsync<RefusedException>(() => running);
        Assert.Contains("bad read", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalNamesTheDatabaseAndTheBucketItWasAbout()
    {
        await using ClientRig rig = await ClientRig.StartAsync();
        Bucket users = rig.Client.Bucket("app", "User");
        Task<BsonDocument?> running = users.GetAsync("ada");
        await rig.Node.SendAsync(ClientRig.Described(await rig.Node.ReadFrameAsync(), RingInputRows.BucketId));
        Frame sent = await rig.Node.ReadFrameAsync();
        await rig.Node.SendAsync(new Frame(AuthOpcode.Error, sent.RequestId, BsonWriter.Write(new BsonDocument { ["code"] = 4, ["message"] = "bad read" })));

        RefusedException refused = await Assert.ThrowsAsync<RefusedException>(() => running);
        Assert.StartsWith("app.User was refused with", refused.Message, StringComparison.Ordinal);
    }
}

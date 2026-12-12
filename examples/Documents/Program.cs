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

// Documents: insert, get, update, list and count one bucket's documents.
//
//   HOARDDB_ADDRESS=127.0.0.1:7433 HOARDDB_USER=admin HOARDDB_PASSWORD=... HOARDDB_FINGERPRINT=SHA256:... dotnet run
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("ada");

    WriteResult inserted = await users.InsertAsync(id, new BsonDocument { ["Name"] = "Ada", ["Age"] = 36 });
    Console.WriteLine($"insert {id}: {inserted.Outcome}");

    BsonDocument? found = await users.GetAsync(id);
    Console.WriteLine($"get {id}: Name={found?["Name"].AsString()} Age={found?["Age"].AsInt32()}");

    await users.UpdateAsync(id, new Update { Set = new BsonDocument { ["Age"] = 37 } });
    Console.WriteLine($"update {id}: Age is now {(await users.GetAsync(id))?["Age"].AsInt32()}");

    // A list reads one page of the bucket's documents; keep the page small and follow Cursor while More is true.
    // A list answers for the member you are connected to only, so it can come back short on a ring; count asks every owner and is exact.
    EntryPage page = await users.ListAsync(page: new PageRequest { Limit = 10 });
    Console.WriteLine($"list: {page.Entries.Count} document(s) on the first page, more={page.More}");

    long total = await users.CountAsync();
    Console.WriteLine($"count: {total} document(s) in {users.Database}.{users.Name}");

    await users.DeleteAsync(id);
    Console.WriteLine($"delete {id}: get now returns {(await users.GetAsync(id) is null ? "null" : "a document")}");
});

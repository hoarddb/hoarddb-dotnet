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

// HeapStore: a priority queue (Books). Push an entry id with a priority; pop and peek hand back the entry with
// the highest priority number first.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("heap");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Heap" });

    await users.PushHeapAsync(id, "Books", "someday", 1, Example.Item("Someday"));
    await users.PushHeapManyAsync(id, "Books", [
        new HeapEntry("urgent", 9, Example.Item("Urgent")),
        new HeapEntry("soon", 5, Example.Item("Soon")),
    ]);

    ElementPage queue = await users.PeekAsync(id, "Books", 3);
    for (int position = 0; position < queue.Keys.Count; position++)
    {
        Console.WriteLine($"peek {position + 1}: {queue.Keys[position]} priority {queue.Priorities[position]}");
    }

    Console.WriteLine($"pop: {(await users.PopAsync(id, "Books"))?["Text"].AsString()} (the highest priority)");
    Console.WriteLine($"count: {await users.StoreCountAsync(id, "Books")}");

    await users.DeleteAsync(id);
});

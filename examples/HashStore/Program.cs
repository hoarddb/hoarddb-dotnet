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

// HashStore: a keyed store (Friends). Put and get by key, take removes the key, list and count read the whole store.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("hash");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Hash" });

    await users.PutAsync(id, "Friends", "grace", Example.Item("Grace"));
    await users.PutManyAsync(id, "Friends", [new KeyedEntry("alan", Example.Item("Alan")), new KeyedEntry("edsger", Example.Item("Edsger"))]);
    Console.WriteLine($"get grace: {(await users.StoreGetAsync(id, "Friends", "grace"))?["Text"].AsString()}");
    Console.WriteLine($"count: {await users.StoreCountAsync(id, "Friends")}");

    ElementPage everyone = await users.StoreListAsync(id, "Friends");
    Console.WriteLine($"list: {string.Join(", ", everyone.Keys.Order(StringComparer.Ordinal))}");

    Console.WriteLine($"take alan: {(await users.TakeAsync(id, "Friends", "alan"))?["Text"].AsString()}");
    Console.WriteLine($"get alan after take: {(await users.StoreGetAsync(id, "Friends", "alan") is null ? "null" : "an element")}");

    await users.DeleteAsync(id);
});

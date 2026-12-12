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

// BtreeStore: a store ordered by key (Recipes). Entries come back in key order, and a counter field can be
// incremented in place: inc applies, incAfter also returns the element as it is after the change.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("btree");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Btree" });

    await users.PutManyAsync(id, "Recipes", [
        new KeyedEntry("soup", Example.Item("onion soup")),
        new KeyedEntry("bread", Example.Item("sourdough")),
        new KeyedEntry("curry", Example.Item("lentil curry")),
    ]);
    ElementPage ordered = await users.StoreListAsync(id, "Recipes");
    Console.WriteLine($"list in key order: {string.Join(", ", ordered.Keys)}");

    await users.PutAsync(id, "Recipes", "cooked", new BsonDocument { ["Times"] = 1 });
    await users.IncAsync(id, "Recipes", "cooked", new BsonDocument { ["Times"] = 2 });
    IncResult after = await users.IncAfterAsync(id, "Recipes", "cooked", new BsonDocument { ["Times"] = 3 });
    BsonValue times = after.Element!["Times"];
    Console.WriteLine($"incAfter: Times is {(times.Type == BsonType.Int32 ? times.AsInt32() : times.AsInt64())} after 1 + 2 + 3");

    await users.DeleteAsync(id);
});

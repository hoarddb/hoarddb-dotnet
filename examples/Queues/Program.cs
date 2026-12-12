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

// Queues: a FIFO (Purchases) hands back the oldest element first, a LIFO (Photos) the newest.
// Each document owns its own stores; push, peek and pop address one document's field.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("queues");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Queues" });

    await users.PushAsync(id, "Purchases", Example.Item("coffee"));
    await users.PushManyAsync(id, "Purchases", [Example.Item("tea"), Example.Item("cake")]);
    ElementPage next = await users.PeekAsync(id, "Purchases", 3);
    Console.WriteLine($"fifo peek 3: {string.Join(", ", next.Elements.Select(element => element["Text"].AsString()))}");
    Console.WriteLine($"fifo pop: {(await users.PopAsync(id, "Purchases"))?["Text"].AsString()} (the oldest)");
    Console.WriteLine($"fifo count: {await users.StoreCountAsync(id, "Purchases")}");

    // A Store handle names the document and the field once.
    Store photos = users.Field(id, "Photos");
    await photos.PushAsync(Example.Item("first.jpg"));
    await photos.PushAsync(Example.Item("second.jpg"));
    Console.WriteLine($"lifo pop: {(await photos.PopAsync())?["Text"].AsString()} (the newest)");
    Console.WriteLine($"lifo pop on the last one: {(await photos.PopAsync())?["Text"].AsString()}");
    Console.WriteLine($"lifo pop when empty: {(await photos.PopAsync() is null ? "null" : "an element")}");

    await users.DeleteAsync(id);
});

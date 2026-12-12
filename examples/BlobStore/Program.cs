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

// BlobStore: a store for bytes the ring owns. In this release it can be declared and counted; it takes no
// put or get yet (the large-file path is a document field holding a reference). The example shows both: the count
// that works and the refusal that names the fix.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

return await Example.RunAsync(async users =>
{
    string id = Example.NewId("blob");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Blob" });

    Console.WriteLine($"count: {await users.StoreCountAsync(id, "Data")} element(s) in Data");

    try
    {
        await users.PutAsync(id, "Data", "logo", Example.Item("bytes"));
        Console.WriteLine("put: applied");
    }
    catch (RefusedException refusal)
    {
        Console.WriteLine($"put is refused ({refusal.Code}): {refusal.Message}");
    }

    await users.DeleteAsync(id);
});

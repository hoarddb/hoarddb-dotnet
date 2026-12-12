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

// Errors: every failure is a typed exception whose message names the fix. This shows a pinned key that does not
// match, a wrong password, a write the store does not take, and an update of a document that does not exist.
using HoardDb;
using HoardDb.Bson;
using HoardDb.Examples;

HoardDbOptions good;
try
{
    good = Example.Options();
}
catch (MissingVariableException missing)
{
    Console.Error.WriteLine(missing.Message);
    return 2;
}

// 1. A pinned key that is not the server's: refused before any password is sent.
HoardDbOptions wrongPin = Copy(good);
wrongPin.Fingerprint = "SHA256:" + new string('0', 64);
try
{
    await using HoardDbClient client = await HoardDbClient.ConnectAsync(wrongPin);
    Console.WriteLine("pin mismatch: unexpectedly connected");
    return 1;
}
catch (TrustException error)
{
    Console.WriteLine($"pin mismatch -> TrustException ({error.Failure}), server key {error.PresentedFingerprint}");
    Console.WriteLine($"  {error.Message}");
}

// 2. A wrong password: the login is rejected and the error says so.
HoardDbOptions wrongPassword = Copy(good);
wrongPassword.Password = "not-the-password";
try
{
    await using HoardDbClient client = await HoardDbClient.ConnectAsync(wrongPassword);
    Console.WriteLine("wrong password: unexpectedly connected");
    return 1;
}
catch (AuthenticationException error)
{
    Console.WriteLine($"wrong password -> AuthenticationException ({error.Kind}), final={error.IsFinal}");
    Console.WriteLine($"  {error.Message}");
}

// 3 and 4 need a good connection.
try
{
    await using HoardDbClient client = await HoardDbClient.ConnectAsync(good);
    Bucket users = client.Bucket(Example.Database, Example.BucketName);
    string id = Example.NewId("errors");
    await users.InsertAsync(id, new BsonDocument { ["Name"] = "Errors" });

    // A hash verb on a FIFO field is a refusal; its message names the verb that field takes.
    try
    {
        await users.PutAsync(id, "Purchases", "key", Example.Item("x"));
        Console.WriteLine("put on a fifoStore: unexpectedly applied");
    }
    catch (RefusedException error)
    {
        Console.WriteLine($"put on a fifoStore -> RefusedException ({error.Code})");
        Console.WriteLine($"  {error.Message}");
    }

    await users.DeleteAsync(id);
    id = Example.NewId("never");
    try
    {
        await users.UpdateAsync(id, new Update { Set = new BsonDocument { ["Age"] = 1 } });
        Console.WriteLine("update of a document that does not exist: unexpectedly applied");
    }
    catch (NotFoundException error)
    {
        Console.WriteLine($"update of a document that does not exist -> NotFoundException ({error.Code})");
        Console.WriteLine($"  {error.Message}");
    }
}
catch (HoardDbException error)
{
    Console.Error.WriteLine($"{error.GetType().Name}: {error.Message}");
    return 1;
}

return 0;

static HoardDbOptions Copy(HoardDbOptions from) => new()
{
    Address = from.Address,
    User = from.User,
    Password = from.Password,
    Fingerprint = from.Fingerprint,
};

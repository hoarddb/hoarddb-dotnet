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

namespace HoardDb.Examples;

/// <summary>
/// What every example shares: reading the connection from the environment, naming the variable that is missing, and
/// turning a driver error into a message and an exit code. Kept out of each example so that each one shows only its verbs.
/// </summary>
internal static class Example
{
    /// <summary>The bucket every example uses; create it as the README shows.</summary>
    internal const string BucketName = "User";

    /// <summary>The database the examples use: <c>HOARDDB_DATABASE</c>, or <c>app</c> as in the README quickstart.</summary>
    internal static string Database => Environment.GetEnvironmentVariable("HOARDDB_DATABASE") is { Length: > 0 } name ? name : "app";

    /// <summary>The options the four environment variables describe.</summary>
    internal static HoardDbOptions Options() => new()
    {
        Address = Required("HOARDDB_ADDRESS", "the server's driver address, for example 127.0.0.1:7433"),
        User = Required("HOARDDB_USER", "the user to log in as, for example admin"),
        Password = Required("HOARDDB_PASSWORD", "that user's password"),
        Fingerprint = Required("HOARDDB_FINGERPRINT", "the server's key, SHA256:<64 hex>, printed in the server log line 'TCP driver listener listening'"),
    };

    /// <summary>A document id no earlier run used, so an example can be run twice.</summary>
    internal static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    /// <summary>A small document with a text field, the element every store example pushes.</summary>
    internal static BsonDocument Item(string text) => new() { ["Text"] = text };

    /// <summary>
    /// Connects, runs <paramref name="body"/> against bucket <c>User</c>, and disposes the client. A driver error prints its
    /// message (which names the fix) and exits 1; a missing variable exits 2.
    /// </summary>
    internal static async Task<int> RunAsync(Func<Bucket, Task> body)
    {
        try
        {
            await using HoardDbClient client = await HoardDbClient.ConnectAsync(Options());
            await body(client.Bucket(Database, BucketName));
            return 0;
        }
        catch (MissingVariableException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (HoardDbException error)
        {
            Console.Error.WriteLine($"{error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    private static string Required(string name, string meaning)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(text)
            ? throw new MissingVariableException($"{name} is not set. Set it to {meaning}. The examples read HOARDDB_ADDRESS, HOARDDB_USER, HOARDDB_PASSWORD and HOARDDB_FINGERPRINT.")
            : text.Trim();
    }
}

/// <summary>An environment variable the example needs is not set.</summary>
internal sealed class MissingVariableException(string message) : Exception(message);

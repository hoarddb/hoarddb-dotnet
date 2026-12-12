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

using Xunit;

namespace HoardDb.Live;

/// <summary>
/// The ring the live tests run against, read from the environment that <c>scripts/live-ring.sh</c> sets:
/// <c>HOARDDB_TEST_RING</c> (the members' driver addresses, comma separated), <c>HOARDDB_TEST_FINGERPRINTS</c>
/// (their keys in the same order), <c>HOARDDB_ROOT_PASSWORD</c>, <c>HOARDDB_TEST_DATABASE</c> (a database this
/// run made, holding bucket <c>User</c>), and for the tests that need the host, <c>HOARDDB_TEST_CONTROL</c>.
/// </summary>
internal static class LiveRing
{
    /// <summary>The user the ring's first administrator has.</summary>
    internal const string AdminUser = "admin";

    /// <summary>The bucket every test uses; the script declares its fields.</summary>
    internal const string BucketName = "User";

    /// <summary>The skip text, naming the script that starts a ring.</summary>
    internal const string NoRing =
        "HOARDDB_TEST_RING is not set, so there is no ring to call. Run 'clients/dotnet/scripts/live-ring.sh', which claims a " +
        "three-node ring on the container host, runs these tests against it and removes it.";

    internal static string Raw(string name) => Environment.GetEnvironmentVariable(name)?.Trim() ?? string.Empty;

    /// <summary>Whether a ring is named.</summary>
    internal static bool Present => Raw("HOARDDB_TEST_RING").Length > 0;

    internal static IReadOnlyList<string> Addresses => Raw("HOARDDB_TEST_RING").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static IReadOnlyList<string> Fingerprints => Raw("HOARDDB_TEST_FINGERPRINTS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string Password => Raw("HOARDDB_ROOT_PASSWORD");

    internal static string Database => Raw("HOARDDB_TEST_DATABASE");

    internal static string Control => Raw("HOARDDB_TEST_CONTROL");

    /// <summary>The options that dial member <paramref name="node"/> (0 based) and trust every member's key.</summary>
    internal static HoardDbOptions Options(int node = 0, string? password = null) => new()
    {
        Address = Addresses[node],
        User = AdminUser,
        Password = password ?? Password,
        Fingerprints = Fingerprints.ToList(),
        DialTimeout = TimeSpan.FromSeconds(20),
        RequestTimeout = TimeSpan.FromSeconds(60),
    };

    internal static Task<HoardDbClient> ConnectAsync(int node = 0) => HoardDbClient.ConnectAsync(Options(node));

    /// <summary>A name no other run and no other test shares.</summary>
    internal static string Unique(string stem) => $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 13)];

    /// <summary>
    /// Asks the script on the host to run <paramref name="command"/> (<c>kill 3</c>, <c>start 3</c> or <c>alter-password</c>)
    /// and waits for its answer. Returns the answer, <c>ok</c> when it worked.
    /// </summary>
    internal static async Task<string> AskHostAsync(string command)
    {
        string id = Guid.NewGuid().ToString("N");
        string request = Path.Combine(Control, $"req-{id}");
        string done = Path.Combine(Control, $"done-{id}");
        await File.WriteAllTextAsync(request + ".tmp", command);
        File.Move(request + ".tmp", request);
        DateTime until = DateTime.UtcNow.AddSeconds(180);
        while (DateTime.UtcNow < until)
        {
            if (File.Exists(done))
            {
                return (await File.ReadAllTextAsync(done)).Trim();
            }

            await Task.Delay(500);
        }

        return "no answer from scripts/live-ring.sh within 180 s";
    }
}

/// <summary>A fact that skips, naming <c>scripts/live-ring.sh</c>, when no ring is named.</summary>
internal sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (!LiveRing.Present)
        {
            Skip = LiveRing.NoRing;
        }
        else if (LiveRing.Addresses.Count < 3)
        {
            Skip = $"HOARDDB_TEST_RING names {LiveRing.Addresses.Count} node(s) and the live plan needs 3. Run clients/dotnet/scripts/live-ring.sh.";
        }
    }
}

/// <summary>A live fact that also needs the host control channel (<c>HOARDDB_TEST_CONTROL</c>).</summary>
internal sealed class LiveHostFactAttribute : FactAttribute
{
    public LiveHostFactAttribute()
    {
        if (!LiveRing.Present)
        {
            Skip = LiveRing.NoRing;
        }
        else if (LiveRing.Control.Length == 0)
        {
            Skip = "HOARDDB_TEST_CONTROL is not set: this test asks the host to kill, start or alter nodes. Run clients/dotnet/scripts/live-ring.sh.";
        }
    }
}

/// <summary>A live fact that waits out the server's idle timeout, so it runs only when the script asks for it.</summary>
internal sealed class LiveIdleFactAttribute : FactAttribute
{
    public LiveIdleFactAttribute()
    {
        if (!LiveRing.Present)
        {
            Skip = LiveRing.NoRing;
        }
        else if (LiveRing.Raw("HOARDDB_TEST_IDLE_SECONDS").Length == 0)
        {
            Skip = "HOARDDB_TEST_IDLE_SECONDS is not set: the nodes close an idle connection after 300 s (HOARDDB_TCP_IDLE_TIMEOUT), " +
                "which ctr-ring.sh cannot shorten, so this test waits that long only when 'scripts/live-ring.sh --idle' asks for it.";
        }
    }
}

/// <summary>A live fact that needs the host to change a user's password, which the script checks the server allows.</summary>
internal sealed class LivePasswordChangeFactAttribute : FactAttribute
{
    public LivePasswordChangeFactAttribute()
    {
        if (!LiveRing.Present)
        {
            Skip = LiveRing.NoRing;
        }
        else if (LiveRing.Control.Length == 0)
        {
            Skip = "HOARDDB_TEST_CONTROL is not set: this test asks the host to change a password. Run clients/dotnet/scripts/live-ring.sh.";
        }
        else if (LiveRing.Raw("HOARDDB_TEST_PASSWORD_CHANGE") is { Length: > 0 } reason && reason != "ok")
        {
            Skip = "this build's server did not accept 'alter user <name> password' when scripts/live-ring.sh probed it: " + reason;
        }
    }
}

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

namespace HoardDb;

/// <summary>
/// Which refusals a keyed request is sent again after, and for how long to wait between sends. The rule is
/// the Go ring client's: the four refusals that pass by themselves (an election, a late lease round, a
/// declaration that is not yet readable, a node that cannot answer here and now) are resent under the same
/// request id with a random wait below a limit that starts at 100 ms and doubles to 5 s. Every other
/// refusal is returned at once.
/// </summary>
internal static class RetryPolicy
{
    internal static readonly TimeSpan BackoffBase = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan BackoffMax = TimeSpan.FromSeconds(5);

    /// <summary>Whether a request refused with <paramref name="code"/> is sent again under the same request id.</summary>
    internal static bool Retries(int code) => code is 6 or 22 or 24 or 34; // UNAVAILABLE, NO_QUORUM, LEASE_LAPSED, DECL_UNAVAILABLE

    /// <summary>The wait before the next send after <paramref name="failures"/> refusals in a row.</summary>
    internal static TimeSpan Delay(int failures, RetryClock clock)
    {
        TimeSpan limit = BackoffBase;
        for (int step = 1; step < failures && limit < BackoffMax; step++)
        {
            limit *= 2;
        }

        return clock.Jitter(limit < BackoffMax ? limit : BackoffMax);
    }
}

/// <summary>The time source of the retry loop, so a test can run it without sleeping real seconds.</summary>
internal class RetryClock
{
    private readonly long origin = global::System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>The system clock.</summary>
    internal static RetryClock Real { get; } = new();

    /// <summary>A monotonic reading.</summary>
    internal virtual TimeSpan Now => global::System.Diagnostics.Stopwatch.GetElapsedTime(origin);

    /// <summary>Waits for <paramref name="wait"/>.</summary>
    internal virtual Task DelayAsync(TimeSpan wait, CancellationToken cancellation) => Task.Delay(wait, cancellation);

    /// <summary>A random duration below <paramref name="limit"/>.</summary>
    internal virtual TimeSpan Jitter(TimeSpan limit) => TimeSpan.FromTicks(Random.Shared.NextInt64(limit.Ticks));
}

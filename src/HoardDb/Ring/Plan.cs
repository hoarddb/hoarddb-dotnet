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

namespace HoardDb.Ring;

/// <summary>One key of a get-many as the plan sees it.</summary>
/// <param name="Index">The key's place in the caller's list.</param>
/// <param name="Copies">The member ids of its copy set, best first, down members removed.</param>
/// <param name="Local">Whether any ready copy may answer it.</param>
public sealed record PlanKey(int Index, IReadOnlyList<string> Copies, bool Local);

/// <summary>The keys one frame carries and the member that should answer it; member "" is the dialled node.</summary>
/// <param name="Member">The member id, or "" for the dialled node.</param>
/// <param name="Keys">The key indexes, ascending.</param>
public sealed record PlanFrame(string Member, IReadOnlyList<int> Keys);

/// <summary>What the plan made of one get-many.</summary>
/// <param name="Frames">The frames, by member id ascending with the dialled node last.</param>
/// <param name="Unreachable">The keys no frame could carry, ascending.</param>
public sealed record FramePlan(IReadOnlyList<PlanFrame> Frames, IReadOnlyList<int> Unreachable);

/// <summary>The pure split of a get-many's keys by owner, shared with every driver through the routing vectors.</summary>
public static class Plan
{
    /// <summary>
    /// Turns the keys of one get-many into the frames that carry them. A call under <paramref name="splitMin"/>
    /// keys is one frame to the dialled node. From there up, a key not sent as local goes to the first member
    /// of its copy set that <paramref name="usable"/> accepts, and to the dialled node when there is none; the
    /// local keys are then covered with as few members as their copy sets allow, a tie going to the smallest id.
    /// The dialled node ("") carries its keys only while it is usable: otherwise they move to the usable member
    /// with the smallest id among <paramref name="members"/>, and with none usable they are unreachable.
    /// </summary>
    public static FramePlan Frames(IReadOnlyList<PlanKey> keys, int splitMin, Func<string, bool> usable, IReadOnlyList<string> members)
    {
        var byMember = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        if (keys.Count > 0 && keys.Count < splitMin)
        {
            byMember[string.Empty] = keys.Select(key => key.Index).ToList();
        }
        else if (keys.Count > 0)
        {
            var localKeys = new List<PlanKey>();
            foreach (PlanKey key in keys)
            {
                if (key.Local)
                {
                    localKeys.Add(key);
                    continue;
                }

                Add(byMember, KeyMember(key, usable), key.Index);
            }

            PlaceLocalKeys(localKeys, usable, byMember);
        }

        var unreachable = new List<int>();
        if (byMember.Remove(string.Empty, out List<int>? dialledKeys) && dialledKeys.Count > 0)
        {
            if (usable(string.Empty))
            {
                byMember[string.Empty] = dialledKeys;
            }
            else
            {
                string? stand = SmallestUsable(members, usable);
                if (stand is null)
                {
                    unreachable.AddRange(dialledKeys);
                }
                else if (byMember.TryGetValue(stand, out List<int>? held))
                {
                    held.AddRange(dialledKeys);
                }
                else
                {
                    byMember[stand] = dialledKeys;
                }
            }
        }

        unreachable.Sort();

        // Local and moved keys were added after the member's own, so each frame is put back in the caller's order.
        var carriers = byMember.Keys.ToList();
        carriers.Sort(MemberOrder);
        var frames = carriers.Select(member =>
        {
            List<int> frameKeys = byMember[member];
            frameKeys.Sort();
            return new PlanFrame(member, frameKeys);
        }).ToList();
        return new FramePlan(frames, unreachable);
    }

    private static void Add(Dictionary<string, List<int>> byMember, string member, int index)
    {
        if (byMember.TryGetValue(member, out List<int>? held))
        {
            held.Add(index);
        }
        else
        {
            byMember[member] = new List<int> { index };
        }
    }

    // Frames order by member id ascending in byte order (ids are ASCII), with the dialled node last.
    private static int MemberOrder(string left, string right)
    {
        if (left == right)
        {
            return 0;
        }

        if (left.Length == 0)
        {
            return 1;
        }

        return right.Length == 0 ? -1 : string.CompareOrdinal(left, right);
    }

    // The first member of the key's copy set the client can use, or "" for the dialled node when there is none.
    private static string KeyMember(PlanKey key, Func<string, bool> usable) =>
        key.Copies.FirstOrDefault(member => usable(member)) ?? string.Empty;

    // The member that is a usable copy of the most keys still unplaced takes them all, and so on;
    // a tie goes to the smallest id so every driver makes the same plan.
    private static void PlaceLocalKeys(List<PlanKey> localKeys, Func<string, bool> usable, Dictionary<string, List<int>> byMember)
    {
        var unplaced = new List<PlanKey>();
        foreach (PlanKey key in localKeys)
        {
            if (KeyMember(key, usable).Length == 0)
            {
                Add(byMember, string.Empty, key.Index);
            }
            else
            {
                unplaced.Add(key);
            }
        }

        while (unplaced.Count > 0)
        {
            var covers = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (PlanKey key in unplaced)
            {
                foreach (string member in key.Copies.Where(member => usable(member)))
                {
                    covers[member] = covers.GetValueOrDefault(member) + 1;
                }
            }

            string chosen = string.Empty;
            int chosenCount = 0;
            foreach ((string member, int count) in covers)
            {
                if (chosen.Length == 0 || count > chosenCount || (count == chosenCount && string.CompareOrdinal(member, chosen) < 0))
                {
                    chosen = member;
                    chosenCount = count;
                }
            }

            var rest = new List<PlanKey>();
            foreach (PlanKey key in unplaced)
            {
                if (key.Copies.Contains(chosen))
                {
                    Add(byMember, chosen, key.Index);
                }
                else
                {
                    rest.Add(key);
                }
            }

            unplaced = rest;
        }
    }

    private static string? SmallestUsable(IReadOnlyList<string> members, Func<string, bool> usable)
    {
        string? smallest = null;
        foreach (string member in members)
        {
            if (usable(member) && (smallest is null || string.CompareOrdinal(member, smallest) < 0))
            {
                smallest = member;
            }
        }

        return smallest;
    }
}

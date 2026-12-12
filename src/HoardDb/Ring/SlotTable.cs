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

/// <summary>The state of a ring member as a topology reply lists it.</summary>
public enum RingMemberState
{
    /// <summary>The member serves.</summary>
    Active,

    /// <summary>The cluster marks the member down.</summary>
    Down,

    /// <summary>The member is leaving the ring.</summary>
    Leaving,
}

/// <summary>One ranked member: its id and its state.</summary>
/// <param name="Id">The member id.</param>
/// <param name="State">The member state.</param>
public sealed record RingMember(string Id, RingMemberState State);

/// <summary>The ranking of every slot of the ring, best member first, down members included.</summary>
public sealed class SlotTable
{
    private readonly RingMember[] members;
    private readonly int[] ranks;

    /// <summary>Creates a table from the members and <see cref="Slot.Count"/> rows of one rank index per member, best first.</summary>
    /// <exception cref="ArgumentException">The ranks are not one row of member-count indexes for each slot.</exception>
    public SlotTable(IReadOnlyList<RingMember> members, int[] ranks)
    {
        if (ranks.Length != Slot.Count * members.Count)
        {
            throw new ArgumentException(
                $"A table of {members.Count} members takes {Slot.Count * members.Count} rank indexes ({Slot.Count} slots), and {ranks.Length} were given. Fix: give every slot one rank index per member.",
                nameof(ranks));
        }

        this.members = members.ToArray();
        this.ranks = ranks;
    }

    /// <summary>
    /// The copy set of a slot: the first <paramref name="replicas"/> members of its ranking, down ones
    /// included, or all of them when the ranking is shorter. Empty for a factor under 1 and for a slot out of range.
    /// </summary>
    public IReadOnlyList<RingMember> Copies(int slot, int replicas)
    {
        if (members.Length == 0 || slot < 0 || slot >= Slot.Count || replicas < 1)
        {
            return Array.Empty<RingMember>();
        }

        int take = Math.Min(replicas, members.Length);
        var copies = new RingMember[take];
        for (int place = 0; place < take; place++)
        {
            copies[place] = members[ranks[(slot * members.Length) + place]];
        }

        return copies;
    }

    /// <summary>
    /// The first member of the copy set that is not down, or null. A ranked member outside the copy set
    /// holds no copy, so it is never the owner even when every copy is down.
    /// </summary>
    public RingMember? Owner(int slot, int replicas) =>
        Copies(slot, replicas).FirstOrDefault(member => member.State != RingMemberState.Down);
}

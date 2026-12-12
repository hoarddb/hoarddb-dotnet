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

using System.Text.Json;
using HoardDb.Ring;
using Xunit;

namespace HoardDb.Conformance;

// Every test of ring routing lives in this class so `dotnet test --filter Routing` selects them.
public sealed class RoutingVectors
{
    private const string File = "driver-vectors/ring-routing.json";

    [Fact]
    public void EveryPlacementLandsInTheServersSlot()
    {
        using JsonDocument document = Testdata.Load(File);
        JsonElement placements = document.RootElement.GetProperty("placements");
        Assert.Equal(64, placements.GetArrayLength());

        int row = 0;
        foreach (JsonElement placement in placements.EnumerateArray())
        {
            int slot = Slot.Of(
                placement.GetProperty("database").GetString()!,
                placement.GetProperty("bucket").GetString()!,
                Hex.ToBytes(placement.GetProperty("encoded_id_hex").GetString()!));
            Assert.True(placement.GetProperty("slot").GetInt32() == slot, $"placement {row}: slot");
            row++;
        }
    }

    [Fact]
    public void CopiesAndOwnerFollowFromATableThatRanksTheRowsCopiesFirst()
    {
        using JsonDocument document = Testdata.Load(File);
        JsonElement root = document.RootElement;
        var members = root.GetProperty("members").EnumerateArray()
            .Select(member => new RingMember(
                member.GetProperty("id").GetString()!,
                member.GetProperty("state").GetString() == "down" ? RingMemberState.Down : RingMemberState.Active))
            .ToList();
        var replicationFactors = root.GetProperty("databases").EnumerateArray()
            .ToDictionary(database => database.GetProperty("name").GetString()!, database => database.GetProperty("rf").GetInt32());

        int row = 0;
        foreach (JsonElement placement in root.GetProperty("placements").EnumerateArray())
        {
            int slot = placement.GetProperty("slot").GetInt32();
            List<string> wantCopies = placement.GetProperty("copies").EnumerateArray().Select(copy => copy.GetString()!).ToList();
            string wantOwner = placement.GetProperty("owner").GetString()!;

            // Every slot ranks the members in listed order except the row's own slot, which ranks its copies first.
            var ranking = wantCopies.Select(copy => members.FindIndex(member => member.Id == copy))
                .Concat(Enumerable.Range(0, members.Count).Where(index => !wantCopies.Contains(members[index].Id)))
                .ToArray();
            var ranks = new int[Slot.Count * members.Count];
            for (int rankedSlot = 0; rankedSlot < Slot.Count; rankedSlot++)
            {
                for (int place = 0; place < members.Count; place++)
                {
                    ranks[(rankedSlot * members.Count) + place] = rankedSlot == slot ? ranking[place] : place;
                }
            }

            var table = new SlotTable(members, ranks);
            int replicas = replicationFactors[placement.GetProperty("database").GetString()!];
            Assert.True(
                wantCopies.SequenceEqual(table.Copies(slot, replicas).Select(member => member.Id)),
                $"placement {row}: copies");
            Assert.True(wantOwner == (table.Owner(slot, replicas)?.Id ?? string.Empty), $"placement {row}: owner");
            row++;
        }
    }

    [Fact]
    public void EveryPlanRowMakesTheServersFrames()
    {
        using JsonDocument document = Testdata.Load(File);
        JsonElement root = document.RootElement;
        List<string> memberIds = root.GetProperty("members").EnumerateArray().Select(member => member.GetProperty("id").GetString()!).ToList();
        var down = root.GetProperty("members").EnumerateArray()
            .Where(member => member.GetProperty("state").GetString() == "down")
            .Select(member => member.GetProperty("id").GetString()!)
            .ToHashSet();
        JsonElement placements = root.GetProperty("placements");
        JsonElement plans = root.GetProperty("plans");
        Assert.Equal(14, plans.GetArrayLength());

        foreach (JsonElement plan in plans.EnumerateArray())
        {
            string name = plan.GetProperty("name").GetString()!;
            var keys = plan.GetProperty("keys").EnumerateArray()
                .Select((key, index) => new PlanKey(
                    index,
                    placements[key.GetProperty("placement").GetInt32()].GetProperty("copies").EnumerateArray()
                        .Select(copy => copy.GetString()!).Where(copy => !down.Contains(copy)).ToList(),
                    key.GetProperty("local").GetBoolean()))
                .ToList();
            var usableMembers = plan.GetProperty("usable").EnumerateArray().Select(member => member.GetString()!).ToHashSet();
            bool dialledUsable = plan.GetProperty("dialled_usable").GetBoolean();

            FramePlan made = Plan.Frames(
                keys,
                plan.GetProperty("split_min").GetInt32(),
                member => member.Length == 0 ? dialledUsable : usableMembers.Contains(member),
                memberIds);

            var wantFrames = plan.GetProperty("frames").EnumerateArray()
                .Select(frame => (frame.GetProperty("member").GetString()!, frame.GetProperty("keys").EnumerateArray().Select(key => key.GetInt32()).ToList()))
                .ToList();
            var gotFrames = made.Frames.Select(frame => (frame.Member, frame.Keys.ToList())).ToList();
            Assert.True(wantFrames.Count == gotFrames.Count, $"{name}: frame count {gotFrames.Count}, want {wantFrames.Count}");
            for (int index = 0; index < wantFrames.Count; index++)
            {
                Assert.True(wantFrames[index].Item1 == gotFrames[index].Item1, $"{name}: frame {index} member");
                Assert.True(wantFrames[index].Item2.SequenceEqual(gotFrames[index].Item2), $"{name}: frame {index} keys");
            }

            Assert.True(
                plan.GetProperty("unreachable").EnumerateArray().Select(key => key.GetInt32()).SequenceEqual(made.Unreachable),
                $"{name}: unreachable");
        }
    }
}

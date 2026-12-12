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

using System.Buffers.Binary;

namespace HoardDb.Wire;

/// <summary>
/// The 20-byte client prologue every keyed payload opens with: the client's epoch and state
/// sequence, then the deadline the owner's write-concern wait runs to.
/// </summary>
public sealed class RingPrologue
{
    /// <summary>The epoch of the client's routing table; 0 asks the node to route the request.</summary>
    public ulong Epoch { get; set; }

    /// <summary>The state sequence of the client's routing table, informational; 0 for an unknown one.</summary>
    public ulong StateSeq { get; set; }

    /// <summary>How long the owner may wait for write concern, in milliseconds; 0 for no deadline.</summary>
    public uint DeadlineMs { get; set; }

    /// <summary>The 20 bytes the wire carries, big-endian.</summary>
    public byte[] Encode()
    {
        var octets = new byte[Constants.Limit.RingPrologueLen];
        BinaryPrimitives.WriteUInt64BigEndian(octets.AsSpan(0, 8), Epoch);
        BinaryPrimitives.WriteUInt64BigEndian(octets.AsSpan(8, 8), StateSeq);
        BinaryPrimitives.WriteUInt32BigEndian(octets.AsSpan(16, 4), DeadlineMs);
        return octets;
    }
}

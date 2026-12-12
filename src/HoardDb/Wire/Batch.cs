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

using System.Buffers;

namespace HoardDb.Wire;

/// <summary>
/// One RING_BATCH payload: one client prologue and 1 to <see cref="Constants.Limit.MaxBatchOps"/>
/// write operations. The prologue is written once because a frame is one routing decision and one
/// deadline budget.
/// </summary>
public sealed class RingBatchRequest
{
    /// <summary>The client prologue of the whole frame.</summary>
    public RingPrologue Prologue { get; set; } = new();

    /// <summary>The write operations in request order; the index of an operation is its dedupe index.</summary>
    public IReadOnlyList<RingWrite> Ops { get; set; } = [];
}

/// <summary>
/// Writes the RING_BATCH payload: the client prologue, a count byte, then each operation as the
/// class byte, the 40-byte header and the class form of a keyed write body.
/// </summary>
public static class Batch
{
    /// <summary>The payload of <paramref name="request"/>.</summary>
    /// <param name="request">The batch to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="KeyedException">The batch is empty or over the count byte's range, or an
    /// operation is not a write the wire takes.</exception>
    public static byte[] Encode(RingBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Intents.CheckBatch(request);
        IReadOnlyList<RingWrite> ops = request.Ops;
        if (ops.Count > Constants.Limit.MaxBatchOps)
        {
            throw new KeyedException(
                $"A batch carries {ops.Count} writes and the count is one byte, so at most {Constants.Limit.MaxBatchOps}. " +
                $"Fix: split it into batches of {Constants.Limit.MaxBatchOps} or fewer.");
        }

        var output = new ArrayBufferWriter<byte>(Constants.Limit.RingPrologueLen + 1 + (ops.Count * 96));
        Keyed.Append(output, request.Prologue.Encode());
        Keyed.AppendByte(output, (byte)ops.Count);

        // A frame's length counts its opcode and request id as well as the payload.
        int room = Constants.Limit.MaxSubScanBody - 1 - Constants.Limit.RequestIDLen;
        for (int index = 0; index < ops.Count; index++)
        {
            try
            {
                Keyed.AppendBody(output, ops[index]);
            }
            catch (KeyedException error)
            {
                throw new KeyedException($"Operation {index} of the batch is not one the wire takes: {error.Message}", error);
            }

            if (output.WrittenCount > room)
            {
                throw new KeyedException(
                    $"The batch is over {room} bytes at operation {index} and a frame holds at most {Constants.Limit.MaxSubScanBody} " +
                    "including its opcode and request id. Fix: split it into smaller batches.");
            }
        }

        return output.WrittenSpan.ToArray();
    }
}

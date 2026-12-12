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
/// One RING_GET_MANY payload: one client prologue and 1 to <see cref="Constants.Limit.MaxGetManyKeys"/>
/// reads of class get or get_fields. The keys may name different buckets because each body carries
/// its own header, and answer i belongs to <see cref="Reads"/>[i].
/// </summary>
public sealed class RingGetManyRequest
{
    /// <summary>The client prologue of the whole frame.</summary>
    public RingPrologue Prologue { get; set; } = new();

    /// <summary>The keys in request order, each a read of class get or get_fields.</summary>
    public IReadOnlyList<RingRead> Reads { get; set; } = [];
}

/// <summary>
/// Writes the RING_GET_MANY payload: the client prologue, a count byte, then each key as a 2-byte
/// big-endian length and the body of a keyed read.
/// </summary>
public static class GetMany
{
    /// <summary>The payload of <paramref name="request"/>.</summary>
    /// <param name="request">The frame to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    /// <exception cref="KeyedException">The frame is empty or over the count byte's range, or a key
    /// is a write, another read class, or asks for expand.</exception>
    public static byte[] Encode(RingGetManyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Intents.CheckGetMany(request);
        IReadOnlyList<RingRead> reads = request.Reads;
        if (reads.Count == 0)
        {
            throw new KeyedException(
                "A get-many carries at least one key and this one carries none. " +
                $"Fix: send 1 to {Constants.Limit.MaxGetManyKeys} keys, or read one document with KeyedRead.Encode.");
        }

        if (reads.Count > Constants.Limit.MaxGetManyKeys)
        {
            throw new KeyedException(
                $"A get-many carries {reads.Count} keys and the count is one byte, so at most {Constants.Limit.MaxGetManyKeys}. " +
                $"Fix: split it into frames of {Constants.Limit.MaxGetManyKeys} or fewer.");
        }

        var output = new ArrayBufferWriter<byte>(Constants.Limit.RingPrologueLen + 1 + (reads.Count * 72));
        Keyed.Append(output, request.Prologue.Encode());
        Keyed.AppendByte(output, (byte)reads.Count);

        // A frame's length counts its opcode and request id as well as the payload.
        int room = Constants.Limit.MaxSubScanBody - 1 - Constants.Limit.RequestIDLen;
        for (int index = 0; index < reads.Count; index++)
        {
            RingRead read = reads[index];
            if (read.Class is not (Constants.ReadClass.RingClassGet or Constants.ReadClass.RingClassGetFields))
            {
                throw new KeyedException(
                    $"Key {index} of {reads.Count} is read class {read.Class} and a get-many reads whole documents: " +
                    $"get ({Constants.ReadClass.RingClassGet}) or get_fields ({Constants.ReadClass.RingClassGetFields}). " +
                    "Fix: read a store with a store list, or send a change as a batch.");
            }

            var body = new ArrayBufferWriter<byte>(Constants.Limit.HeaderLen + read.EncID.Length + 32);
            try
            {
                KeyedRead.AppendBody(body, read);
            }
            catch (KeyedException error)
            {
                throw new KeyedException($"Key {index} of {reads.Count}: {error.Message}", error);
            }

            if (body.WrittenCount > ushort.MaxValue)
            {
                throw new KeyedException(
                    $"Key {index} of {reads.Count} is {body.WrittenCount} bytes and the 2-byte length holds at most {ushort.MaxValue}. " +
                    "Fix: ask for fewer field names.");
            }

            Keyed.AppendUInt16(output, (ushort)body.WrittenCount);
            Keyed.Append(output, body.WrittenSpan);
            if (output.WrittenCount > room)
            {
                throw new KeyedException(
                    $"The get-many frame is over {room} bytes at key {index} of {reads.Count} and a frame holds at most " +
                    $"{Constants.Limit.MaxSubScanBody} including its opcode and request id. Fix: split it into smaller frames.");
            }
        }

        return output.WrittenSpan.ToArray();
    }
}

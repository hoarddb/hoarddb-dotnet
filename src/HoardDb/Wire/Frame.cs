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

/// <summary>Which of the four frame rules a refused frame broke.</summary>
public enum FrameRefusal
{
    /// <summary>The length word cannot hold an opcode and a request ID.</summary>
    LengthTooSmall,

    /// <summary>The length word is over the 32 MiB frame ceiling.</summary>
    LengthTooLarge,

    /// <summary>The version byte is not <see cref="Frame.ProtocolVersion"/>.</summary>
    BadVersion,

    /// <summary>The bytes end inside the frame the length word promised.</summary>
    Truncated,
}

/// <summary>A frame the codec will not read or write, and the one rule it broke.</summary>
public sealed class FrameException : Exception
{
    /// <summary>Creates the refusal <paramref name="refusal"/> with the explanation <paramref name="message"/>.</summary>
    public FrameException(FrameRefusal refusal, string message)
        : base(message)
    {
        Refusal = refusal;
    }

    /// <summary>The rule the frame broke.</summary>
    public FrameRefusal Refusal { get; }
}

/// <summary>
/// One ring frame: the version byte, the 4-byte little-endian length, the opcode, the 16-byte
/// request ID and the payload. The length word counts the opcode, the request ID and the payload,
/// not itself and not the version byte.
/// </summary>
public sealed class Frame
{
    /// <summary>The only protocol version there is.</summary>
    public const byte ProtocolVersion = 1;

    /// <summary>The header size: the version byte, the 4-byte length, the opcode and the 16-byte request ID.</summary>
    public const int HeaderSize = 22;

    /// <summary>The smallest legal length word: an opcode and a request ID, with no payload.</summary>
    public const int MinLength = 17;

    /// <summary>The largest legal length word, 32 MiB; no body past it is read or written.</summary>
    public const int MaxLength = Constants.Limit.MaxSubScanBody;

    // A decoder may read this much of a frame, the version byte and the length word, before it can
    // judge it. The bounds are checked on these 5 bytes alone, so a lying length never allocates.
    private const int PrefixSize = 5;

    private readonly byte[] requestId;
    private readonly byte[] payload;

    /// <summary>Creates a frame from its parts, copying both spans.</summary>
    /// <param name="opcode">The opcode byte, from <see cref="Constants.Opcode"/>.</param>
    /// <param name="requestId">The 16 bytes the server echoes back.</param>
    /// <param name="payload">The payload, which may be empty.</param>
    /// <exception cref="ArgumentException">The request ID is not 16 bytes; the message names the width given.</exception>
    public Frame(int opcode, ReadOnlySpan<byte> requestId, ReadOnlySpan<byte> payload)
    {
        if (requestId.Length != Constants.Limit.RequestIDLen)
        {
            throw new ArgumentException(
                $"A request ID is {Constants.Limit.RequestIDLen} bytes, and {requestId.Length} were given. " +
                "Fix: pass the 16 bytes the server echoes back to correlate the answer.",
                nameof(requestId));
        }

        Opcode = opcode;
        this.requestId = requestId.ToArray();
        this.payload = payload.ToArray();
    }

    /// <summary>The opcode byte.</summary>
    public int Opcode { get; }

    /// <summary>The 16 bytes the server echoes back to correlate the answer.</summary>
    public ReadOnlySpan<byte> RequestId => requestId;

    /// <summary>The payload, empty when the frame carries none.</summary>
    public ReadOnlySpan<byte> Payload => payload;

    /// <summary>The length word: the opcode, the request ID and the payload, but not this count or the version byte.</summary>
    public int Length => MinLength + payload.Length;

    /// <summary>The whole frame on the wire: the header, then the payload.</summary>
    /// <exception cref="FrameException">The frame is over <see cref="MaxLength"/>, so no peer would read it.</exception>
    public byte[] Encode()
    {
        int length = Length;
        if (length > MaxLength)
        {
            throw new FrameException(
                FrameRefusal.LengthTooLarge,
                $"Frame length {length} is over the {MaxLength}-byte (32 MiB) frame limit. " +
                "Fix: split the request into smaller ones, or store a large value as a blob.");
        }

        var bytes = new byte[HeaderSize + payload.Length];
        bytes[0] = ProtocolVersion;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1, 4), (uint)length);
        bytes[5] = (byte)Opcode;
        requestId.CopyTo(bytes, 6);
        payload.CopyTo(bytes, HeaderSize);
        return bytes;
    }

    /// <summary>Reads one frame from its first byte, judging the length word before the body is copied.</summary>
    /// <param name="bytes">The frame, starting at its version byte. Bytes after it are ignored.</param>
    /// <exception cref="FrameException">The bytes are not one frame; <see cref="FrameException.Refusal"/> names the rule broken.</exception>
    public static Frame Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < PrefixSize)
        {
            throw new FrameException(
                FrameRefusal.Truncated,
                $"The frame is cut off: {bytes.Length} of the {PrefixSize} bytes that carry the version and the length arrived. " +
                "Fix: read the whole header before decoding a frame.");
        }

        byte version = bytes[0];
        if (version != ProtocolVersion)
        {
            throw new FrameException(
                FrameRefusal.BadVersion,
                $"Frame version {version} is not {ProtocolVersion}. " +
                $"Fix: send version {ProtocolVersion}, the only version this driver writes.");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(1, 4));
        if (length < MinLength)
        {
            throw new FrameException(
                FrameRefusal.LengthTooSmall,
                $"Frame length {length} is under {MinLength}, the size of an opcode and a request ID. " +
                "Fix: write the length of the opcode, the request ID and the payload, which is at least 17.");
        }

        if (length > MaxLength)
        {
            throw new FrameException(
                FrameRefusal.LengthTooLarge,
                $"Frame length {length} is over the {MaxLength}-byte (32 MiB) frame limit. " +
                "Fix: split the request into smaller ones, or store a large value as a blob.");
        }

        long total = PrefixSize + (long)length;
        if (bytes.Length < total)
        {
            throw new FrameException(
                FrameRefusal.Truncated,
                $"The frame is cut off: {bytes.Length} of {total} bytes arrived. " +
                "Fix: read the whole frame before decoding it.");
        }

        // The body is copied, not viewed: a small frame must not keep a large receive buffer alive.
        return new Frame(
            bytes[PrefixSize],
            bytes.Slice(PrefixSize + 1, Constants.Limit.RequestIDLen),
            bytes.Slice(HeaderSize, (int)length - MinLength));
    }
}

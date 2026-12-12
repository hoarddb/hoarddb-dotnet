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

using System.Text.Json;
using HoardDb.Wire;
using Xunit;

namespace HoardDb.Conformance;

// The frame rows of driver-vectors/v1.json and the uvarint's bounds. The class name carries
// "Frame" so that the step's check, `dotnet test --filter Frame`, selects both.
public sealed class FrameTests
{
    // Every frame row: accepted frames decode to their version, length, opcode, request ID and
    // payload and re-encode to the same bytes; a refused frame names the one rule it broke.
    [Fact]
    public void FrameRowsMatchTheCorpus()
    {
        using JsonDocument file = Testdata.Load("driver-vectors/v1.json");
        var frameRows = file.RootElement.GetProperty("vectors").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "frame")
            .ToList();

        Assert.Equal(7, frameRows.Count);
        int accepted = 0;
        int refused = 0;
        foreach (JsonElement row in frameRows)
        {
            string name = row.GetProperty("name").GetString()!;
            string frameHex = row.GetProperty("frame_hex").GetString()!;
            byte[] bytes = Hex.ToBytes(frameHex);
            JsonElement expect = row.GetProperty("expect");

            if (expect.GetProperty("result").GetString() == "accept")
            {
                Frame frame = Frame.Decode(bytes);

                Assert.Equal((int)Frame.ProtocolVersion, expect.GetProperty("version").GetInt32());
                Assert.Equal(expect.GetProperty("length").GetInt32(), frame.Length);
                Assert.Equal(expect.GetProperty("opcode").GetInt32(), frame.Opcode);
                Assert.Equal(expect.GetProperty("request_id_hex").GetString(), Hex.FromBytes(frame.RequestId));

                string payloadHex = expect.TryGetProperty("payload_hex", out JsonElement payload)
                    ? payload.GetString()!
                    : string.Empty;
                Assert.Equal(payloadHex, Hex.FromBytes(frame.Payload));

                Assert.Equal(frameHex, Hex.FromBytes(frame.Encode()));
                accepted++;
            }
            else
            {
                FrameRefusal expected = FrameRefusalOf(expect.GetProperty("refuse_because").GetString()!);
                FrameException raised = Assert.Throws<FrameException>(() => Frame.Decode(bytes));
                Assert.Equal(expected, raised.Refusal);
                Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"{name}: the refusal message is empty.");
                refused++;
            }
        }

        Assert.Equal(3, accepted);
        Assert.Equal(4, refused);
    }

    // The length word is judged before the body is buffered: an accepted frame of the largest legal
    // length writes and reads back, and one byte past it is refused. A `>=` where `>` belongs passes
    // the second assertion and fails the first.
    [Fact]
    public void TheLengthBoundIsInclusiveAtTheCap()
    {
        byte[] largestPayload = new byte[Frame.MaxLength - Frame.MinLength];
        Frame largest = new(Constants.Opcode.OpRingReply, new byte[Constants.Limit.RequestIDLen], largestPayload);

        byte[] encoded = largest.Encode();
        Assert.Equal(Frame.HeaderSize + largestPayload.Length, encoded.Length);
        Assert.Equal(Frame.MaxLength, largest.Length);

        Frame decoded = Frame.Decode(encoded);
        Assert.Equal(Frame.MaxLength, decoded.Length);
        Assert.Equal(largestPayload.Length, decoded.Payload.Length);

        Frame tooLarge = new(Constants.Opcode.OpRingReply, new byte[Constants.Limit.RequestIDLen], new byte[largestPayload.Length + 1]);
        FrameException raised = Assert.Throws<FrameException>(() => tooLarge.Encode());
        Assert.Equal(FrameRefusal.LengthTooLarge, raised.Refusal);
    }

    // A request ID is 16 bytes on the wire; a caller that builds one of another width has a bug the
    // encoder names instead of writing a frame no peer can match.
    [Fact]
    public void ARequestIdIsSixteenBytes()
    {
        ArgumentException raised = Assert.Throws<ArgumentException>(
            () => new Frame(Constants.Opcode.OpRingReply, new byte[15], Array.Empty<byte>()));
        Assert.Contains("16", raised.Message, StringComparison.Ordinal);
    }

    // Before the first byte of the 5-byte prefix counts: a frame too short to hold the prefix is
    // reported as truncated, not read as a length from bytes that are not there.
    [Fact]
    public void APrefixShorterThanFiveBytesIsTruncated()
    {
        FrameException raised = Assert.Throws<FrameException>(() => Frame.Decode(Hex.ToBytes("01000000")));
        Assert.Equal(FrameRefusal.Truncated, raised.Refusal);
    }

    [Theory]
    [InlineData(0UL, "00")]
    [InlineData(1UL, "01")]
    [InlineData(127UL, "7f")]
    [InlineData(128UL, "8001")]
    [InlineData(300UL, "ac02")]
    [InlineData(16383UL, "ff7f")]
    [InlineData(16384UL, "808001")]
    [InlineData(4294967295UL, "ffffffff0f")]
    [InlineData(72057594037927935UL, "ffffffffffffff7f")]
    [InlineData(9223372036854775808UL, "80808080808080808001")]
    [InlineData(18446744073709551615UL, "ffffffffffffffffff01")]
    public void UvarintsEncodeToTheirShortestForm(ulong value, string hex)
    {
        byte[] encoded = Uvarint.Encode(value);

        Assert.Equal(hex, Hex.FromBytes(encoded));
        Assert.Equal(value, Uvarint.Read(encoded, out int width));
        Assert.Equal(encoded.Length, width);
    }

    // Seven bits a byte, low first: the reader stops at the first byte without the high bit and
    // leaves the rest of the buffer alone.
    [Fact]
    public void AReaderStopsAtTheTerminator()
    {
        byte[] bytes = Hex.ToBytes("ac027f");

        Assert.Equal(300UL, Uvarint.Read(bytes, out int width));
        Assert.Equal(2, width);
        Assert.Equal(127UL, Uvarint.Read(bytes.AsSpan(2), out int tailWidth));
        Assert.Equal(1, tailWidth);
    }

    // Every way a uvarint is not a canonical number: cut off, not the shortest form, past 64 bits,
    // and longer than ten bytes. The bounds are what keep a length word from a length that lies.
    [Theory]
    [InlineData("", UvarintRefusal.CutOff)]
    [InlineData("80", UvarintRefusal.CutOff)]
    [InlineData("ff80", UvarintRefusal.CutOff)]
    [InlineData("8000", UvarintRefusal.NotShortest)]
    [InlineData("8100", UvarintRefusal.NotShortest)]
    [InlineData("ffffffffffffffffff00", UvarintRefusal.NotShortest)]
    [InlineData("ffffffffffffffffff02", UvarintRefusal.Past64Bits)]
    [InlineData("ffffffffffffffffff7f", UvarintRefusal.Past64Bits)]
    [InlineData("80808080808080808080", UvarintRefusal.TooLong)]
    [InlineData("ffffffffffffffffffff01", UvarintRefusal.TooLong)]
    public void UvarintsRefuseBytesThatAreNotACanonicalNumber(string hex, UvarintRefusal expected)
    {
        byte[] bytes = Hex.ToBytes(hex);

        UvarintException raised = Assert.Throws<UvarintException>(() => Uvarint.Read(bytes, out _));
        Assert.Equal(expected, raised.Refusal);
        Assert.False(string.IsNullOrWhiteSpace(raised.Message), $"\"{hex}\": the refusal message is empty.");
    }

    private static FrameRefusal FrameRefusalOf(string name) => name switch
    {
        "length-too-small" => FrameRefusal.LengthTooSmall,
        "length-too-large" => FrameRefusal.LengthTooLarge,
        "bad-version" => FrameRefusal.BadVersion,
        "truncated" => FrameRefusal.Truncated,
        _ => throw new InvalidOperationException(
            $"The corpus refuses a frame because \"{name}\", which this test does not know. Fix: add the rule to FrameRefusal and read it here."),
    };
}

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

namespace HoardDb.Wire;

/// <summary>Which way a uvarint is not a canonical number.</summary>
public enum UvarintRefusal
{
    /// <summary>The bytes end before the last byte that carries the high bit clear.</summary>
    CutOff,

    /// <summary>The bytes hold a longer form of a number that fits in fewer.</summary>
    NotShortest,

    /// <summary>The number is past 2^64-1, the widest a uvarint holds.</summary>
    Past64Bits,

    /// <summary>The number runs past ten bytes, the most a 64-bit uvarint takes.</summary>
    TooLong,
}

/// <summary>Bytes that are not a canonical uvarint, and which of the four rules they broke.</summary>
public sealed class UvarintException : Exception
{
    /// <summary>Creates the refusal <paramref name="refusal"/> with the explanation <paramref name="message"/>.</summary>
    public UvarintException(UvarintRefusal refusal, string message)
        : base(message)
    {
        Refusal = refusal;
    }

    /// <summary>The rule the bytes broke.</summary>
    public UvarintRefusal Refusal { get; }
}

/// <summary>
/// The short variable-length integer the wire writes lengths of: seven bits a byte, low first, the
/// high bit set while more bytes follow, and the number in its shortest form.
/// </summary>
public static class Uvarint
{
    /// <summary>The most bytes one 64-bit uvarint takes.</summary>
    public const int MaxWidth = 10;

    /// <summary>The shortest encoding of <paramref name="value"/>.</summary>
    public static byte[] Encode(ulong value)
    {
        Span<byte> buffer = stackalloc byte[MaxWidth];
        int width = 0;
        while (value >= 0x80)
        {
            buffer[width++] = (byte)((value & 0x7f) | 0x80);
            value >>= 7;
        }

        buffer[width++] = (byte)value;
        return buffer[..width].ToArray();
    }

    /// <summary>Reads one number from the start of <paramref name="bytes"/>, reporting its width in <paramref name="width"/>.</summary>
    /// <exception cref="UvarintException">The bytes are not a canonical number; <see cref="UvarintException.Refusal"/> names the rule broken.</exception>
    public static ulong Read(ReadOnlySpan<byte> bytes, out int width)
    {
        ulong value = 0;
        int index = 0;
        while (true)
        {
            if (index >= bytes.Length)
            {
                throw new UvarintException(
                    UvarintRefusal.CutOff,
                    $"A uvarint is cut off after {bytes.Length} bytes, with the high bit still set. " +
                    "Fix: send every byte of the number; ten bytes is the most a 64-bit uvarint takes.");
            }

            byte current = bytes[index];
            if (index == MaxWidth - 1)
            {
                // The tenth byte carries bits 63 and up only, so 0 (an over-long form) and 1 (the
                // top bit) are the only bytes that can end a 64-bit number; anything else is past
                // 64 bits, and a set high bit means an eleventh byte would be needed.
                if ((current & 0x80) != 0)
                {
                    throw new UvarintException(
                        UvarintRefusal.TooLong,
                        "A uvarint is longer than 10 bytes, the most a 64-bit number takes. " +
                        "Fix: write the number in at most ten bytes.");
                }

                if ((current & 0x7f) > 1)
                {
                    throw new UvarintException(
                        UvarintRefusal.Past64Bits,
                        $"A uvarint is past 64 bits: its tenth byte is 0x{current:x2}. " +
                        "Fix: keep the number at 2^64-1 or below; the tenth byte holds only the top bit.");
                }

                if (current == 0)
                {
                    throw NotShortest();
                }

                width = MaxWidth;
                return value | ((ulong)current << 63);
            }

            value |= (ulong)(current & 0x7f) << (7 * index);
            if ((current & 0x80) == 0)
            {
                if (index > 0 && current == 0)
                {
                    throw NotShortest();
                }

                width = index + 1;
                return value;
            }

            index++;
        }
    }

    private static UvarintException NotShortest() =>
        new(
            UvarintRefusal.NotShortest,
            "A uvarint is not the shortest form of its number, and a length or index must be. " +
            "Fix: drop the trailing zero byte; a number ends at the first byte without the high bit set.");
}

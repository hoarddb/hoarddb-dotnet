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

namespace HoardDb.Conformance;

/// <summary>Hex text to bytes and back, as the vector files write a payload.</summary>
public static class Hex
{
    /// <summary>Decodes <paramref name="hex"/>, which must hold an even number of hex digits.</summary>
    /// <exception cref="FormatException">The length is odd, or a character is not a hex digit; the message names the position and the fix.</exception>
    public static byte[] ToBytes(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (hex.Length % 2 != 0)
        {
            throw new FormatException(
                $"Hex string \"{hex}\" has {hex.Length} digits, an odd number. Fix: pass an even number of hex digits, such as \"0{hex}\".");
        }

        for (int index = 0; index < hex.Length; index++)
        {
            if (!char.IsAsciiHexDigit(hex[index]))
            {
                throw new FormatException(
                    $"Hex string \"{hex}\" has \"{hex[index]}\" at position {index}, which is not a hex digit. Fix: use only 0-9, a-f and A-F.");
            }
        }

        var bytes = new byte[hex.Length / 2];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)((Nibble(hex[index * 2]) << 4) | Nibble(hex[(index * 2) + 1]));
        }

        return bytes;
    }

    /// <summary>The lowercase hex text of <paramref name="bytes"/>, the form every vector file uses.</summary>
    public static string FromBytes(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    private static int Nibble(char digit) => char.IsAsciiDigit(digit) ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10;
}

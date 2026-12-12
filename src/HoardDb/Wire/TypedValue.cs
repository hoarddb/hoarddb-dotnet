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
using HoardDb.Bson;

namespace HoardDb.Wire;

/// <summary>
/// One value of the wire form: a BSON type byte and the value's own bytes, with no field name
/// and no enclosing document. Inserted and updated fields, document ids and guard terms all
/// ride as one of these.
/// </summary>
public sealed class TypedValue
{
    // The name the wrapper element carries while the value is checked. It never reaches the
    // wire: the element exists only so the one parser the driver has can judge the bytes.
    private const byte WrapperName = (byte)'v';

    // A wrapper document is the 4-byte length, the type byte, the one-byte name and its
    // terminator, the value's own bytes, and the final terminator.
    private const int WrapperOverhead = 7;

    private readonly byte[] octets;

    private TypedValue(byte[] octets) => this.octets = octets;

    /// <summary>The BSON type byte of the value, such as 0x02 for a string.</summary>
    public byte Type => octets[0];

    /// <summary>The type byte and the value's bytes, as the wire carries them.</summary>
    public ReadOnlySpan<byte> Bytes => octets;

    /// <summary>Takes <paramref name="octets"/> as a typed value after checking that it is one value and nothing after it.</summary>
    /// <param name="octets">The type byte, then the value's bytes.</param>
    /// <exception cref="KeyedException">The bytes are empty, or they are not exactly one value of the type byte's kind.</exception>
    public static TypedValue FromBytes(ReadOnlySpan<byte> octets)
    {
        if (octets.IsEmpty)
        {
            throw new KeyedException(
                "A value is one BSON type byte and that value's bytes, and this one is empty. " +
                "Fix: pass the type byte first, such as 0x02 for a string or 0x0A for null, then the value's bytes.");
        }

        // The wrapper is the value's element inside a document of its own, so the reader judges
        // it with the same rules it judges a received document by: one parser, never a second one
        // that could accept bytes the reader refuses.
        int length = octets.Length + WrapperOverhead;
        var wrapper = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(wrapper, length);
        wrapper[4] = octets[0];
        wrapper[5] = WrapperName;
        octets[1..].CopyTo(wrapper.AsSpan(WrapperOverhead));
        try
        {
            BsonReader.Read(wrapper);
        }
        catch (BsonProtocolException error)
        {
            throw new KeyedException(
                $"A value is one BSON type byte and that value's bytes, and these {octets.Length} are not: {error.Message} " +
                "Fix: pass the value exactly as its type byte then the element's bytes, with nothing before or after it.",
                error);
        }

        return new TypedValue(octets.ToArray());
    }
}

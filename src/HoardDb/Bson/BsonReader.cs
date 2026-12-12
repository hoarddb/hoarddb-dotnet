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
using System.Text;

namespace HoardDb.Bson;

/// <summary>Refuses bytes that are not one complete BSON document.</summary>
/// <remarks>
/// The bytes came off the wire, so the message names what is wrong with them and where; a caller can
/// only report that back or discard the frame, and either needs the position.
/// </remarks>
public sealed class BsonProtocolException : FormatException
{
    /// <summary>The refusal whose <paramref name="message"/> names what is wrong with the bytes.</summary>
    public BsonProtocolException(string message)
        : base(message)
    {
    }
}

/// <summary>Reads one complete BSON document from the bytes the wire carries.</summary>
/// <remarks>
/// Every length the bytes carry is checked against the bytes that are there before it is used, so a
/// declared length can never make the reader allocate or read past its input; the <c>reject</c> rows
/// of <c>bson-vectors/v1.json</c> are exactly those checks.
/// </remarks>
public static class BsonReader
{
    /// <summary>The deepest nesting the reader accepts; the root document is depth 1.</summary>
    /// <remarks>Every embedded document or array adds a level, and a deeper document is refused
    /// rather than read: <c>bson-vectors/v1.json</c> pairs this limit with <c>BsonWriter.MaxDepth</c>.</remarks>
    public const int MaxDepth = 100;

    // Invalid UTF-8 is refused, not replaced: text the server did not send must not be invented here,
    // and a key that decoded to U+FFFD would silently become another field name.
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The document that <paramref name="bytes"/> holds, and nothing after it.</summary>
    /// <exception cref="BsonProtocolException">The bytes are not one complete document.</exception>
    public static BsonDocument Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            throw new BsonProtocolException(
                "The bytes are empty, and a BSON document is at least 5 bytes: a 4-byte length, the fields and a final 0x00. " +
                "Fix: read the document's length from the front of the payload before reading the document.");
        }

        return new Decoder(bytes).ReadRoot();
    }

    private ref struct Decoder
    {
        private readonly ReadOnlySpan<byte> bytes;
        private int position;

        internal Decoder(ReadOnlySpan<byte> bytes)
        {
            this.bytes = bytes;
            position = 0;
        }

        internal BsonDocument ReadRoot()
        {
            BsonDocument document = ReadDocument(depth: 1, limit: bytes.Length);
            if (position != bytes.Length)
            {
                throw new BsonProtocolException(
                    $"The document ends at byte {position} and {bytes.Length - position} byte(s) follow it. " +
                    "Fix: one document is one payload; take the document's 4-byte length and send nothing after it.");
            }

            return document;
        }

        private BsonDocument ReadDocument(int depth, int limit)
        {
            int end = ReadContainerLength(depth, limit, "document");
            var document = new BsonDocument();
            while (position < end - 1)
            {
                byte marker = bytes[position];
                position++;
                if (marker == 0)
                {
                    throw EndsEarly(position - 1, end - 1, "document");
                }

                string key = ReadCString(end, $"the field name at byte {position}");
                document[key] = ReadValue(marker, depth, end);
            }

            RequireTerminator(end);
            return document;
        }

        private BsonValue[] ReadArray(int depth, int limit)
        {
            int end = ReadContainerLength(depth, limit, "array");
            var items = new List<BsonValue>();
            while (position < end - 1)
            {
                byte marker = bytes[position];
                position++;
                if (marker == 0)
                {
                    throw EndsEarly(position - 1, end - 1, "array");
                }

                // An array's keys are ignored on read: the elements come back in wire order whatever the
                // keys say, which is what the decode/array-keys-* rows pin down.
                ReadCString(end, $"the array index at byte {position}");
                items.Add(ReadValue(marker, depth, end));
            }

            RequireTerminator(end);
            return items.ToArray();
        }

        // The 4-byte length every document and array starts with, checked against the bytes that are
        // there and against the enclosing container before it is returned.
        private int ReadContainerLength(int depth, int limit, string what)
        {
            if (depth > MaxDepth)
            {
                throw new BsonProtocolException(
                    $"The {what} at byte {position} sits {depth} levels deep and a decoder reads {MaxDepth}: the root document is depth 1 and every embedded document or array adds one. " +
                    "Fix: flatten the document to the limit before sending it; a deeper one is refused rather than read.");
            }

            int start = position;
            int length = ReadInt32(limit, $"the {what} length at byte {start}");
            if (length < 0)
            {
                throw new BsonProtocolException(
                    $"The {what} at byte {start} declares {length} bytes, and a length is a signed 32-bit count that cannot be negative. " +
                    "Fix: write the number of bytes the container's own 4 length bytes, its fields and its final 0x00 add up to.");
            }

            if (length < 5)
            {
                throw new BsonProtocolException(
                    $"The {what} at byte {start} declares {length} bytes, and a container is at least 5: its 4-byte length, one 0x00 terminator, and nothing else. " +
                    "Fix: write the number of bytes the container's own 4 length bytes, its fields and its final 0x00 add up to.");
            }

            if (length > limit - start)
            {
                throw new BsonProtocolException(
                    $"The {what} at byte {start} declares {length} bytes and only {limit - start} are inside it. " +
                    "Fix: a length counts the bytes that are actually there; check the frame's payload length against the document's.");
            }

            return start + length;
        }

        private void RequireTerminator(int end)
        {
            if (position != end - 1)
            {
                throw new BsonProtocolException(
                    $"The fields run to byte {position} and the container's length ends it at byte {end - 1}. " +
                    "Fix: a container's length counts its own 4 length bytes, every field and the final 0x00.");
            }

            if (bytes[position] != 0)
            {
                throw new BsonProtocolException(
                    $"The last byte of the container, at byte {position}, is 0x{bytes[position]:x2} and not the 0x00 that ends a document. " +
                    "Fix: end every document and array with a 0x00 terminator and count it in the container's length.");
            }

            position++;
        }

        private static BsonProtocolException EndsEarly(int at, int expected, string what) =>
            new($"A 0x00 type byte at byte {at} ends the {what} early, and its length says it ends at byte {expected}. " +
                "Fix: a container's length counts every field plus the final 0x00; write the length the fields add up to.");

        private BsonValue ReadValue(byte marker, int depth, int limit)
        {
            switch ((BsonType)marker)
            {
                case BsonType.Double:
                    return BsonValue.FromDouble(BitConverter.Int64BitsToDouble(
                        ReadInt64(limit, "a double")));

                case BsonType.String:
                    return BsonValue.FromString(ReadString(limit, $"the string at byte {position}"));

                case BsonType.Document:
                    return BsonValue.FromDocument(ReadDocument(depth + 1, limit));

                case BsonType.Array:
                    return BsonValue.FromArray(ReadArray(depth + 1, limit));

                case BsonType.Binary:
                    return ReadBinary(limit);

                case BsonType.Undefined:
                    return BsonValue.Undefined;

                case BsonType.ObjectId:
                    return BsonValue.FromObjectId(ReadBytes(limit, 12, "an ObjectId"));

                case BsonType.Boolean:
                {
                    int at = position;
                    Need(limit, 1, "a boolean");
                    byte value = bytes[position];
                    position++;
                    if (value > 1)
                    {
                        throw new BsonProtocolException(
                            $"The boolean at byte {at} is 0x{value:x2} and a boolean is 0x00 or 0x01. " +
                            "Fix: write the two values a boolean has, not the integer it looks like.");
                    }

                    return BsonValue.FromBoolean(value == 1);
                }

                case BsonType.DateTime:
                    return BsonValue.FromDateTime(ReadInt64(limit, "a datetime"));

                case BsonType.Null:
                    return BsonValue.Null;

                case BsonType.RegularExpression:
                {
                    string pattern = ReadCString(limit, $"the regular-expression pattern at byte {position}");
                    string options = ReadCString(limit, $"the regular-expression options at byte {position}");
                    return BsonValue.FromRegularExpression(pattern, options);
                }

                case BsonType.DbPointer:
                {
                    string ns = ReadString(limit, $"the DBPointer namespace at byte {position}");
                    return BsonValue.FromDbPointer(ns, ReadBytes(limit, 12, "a DBPointer ObjectId"));
                }

                case BsonType.JavaScript:
                    return BsonValue.FromJavaScript(ReadString(limit, $"the code at byte {position}"));

                case BsonType.Symbol:
                    return BsonValue.FromSymbol(ReadString(limit, $"the symbol at byte {position}"));

                case BsonType.JavaScriptWithScope:
                    return ReadJavaScriptWithScope(depth, limit);

                case BsonType.Int32:
                    return BsonValue.FromInt32(ReadInt32(limit, "an int32"));

                case BsonType.Timestamp:
                {
                    // The wire order is the increment, then the seconds, the reverse of how a timestamp reads.
                    uint increment = ReadUInt32(limit, "a timestamp");
                    uint seconds = ReadUInt32(limit, "a timestamp");
                    return BsonValue.FromTimestamp(seconds, increment);
                }

                case BsonType.Int64:
                    return BsonValue.FromInt64(ReadInt64(limit, "an int64"));

                case BsonType.Decimal128:
                {
                    ulong low = ReadUInt64(limit, "a decimal128");
                    ulong high = ReadUInt64(limit, "a decimal128");
                    return BsonValue.FromDecimal128Bits(low, high);
                }

                case BsonType.MinKey:
                    return BsonValue.MinKey;

                case BsonType.MaxKey:
                    return BsonValue.MaxKey;

                default:
                    throw new BsonProtocolException(
                        $"The type byte 0x{marker:x2} at byte {position - 1} is not a BSON type. " +
                        "Fix: BSON type bytes are 0x01 to 0x13, 0x7F (max key) and 0xFF (min key).");
            }
        }

        private BsonValue ReadBinary(int limit)
        {
            int start = position;
            int length = ReadInt32(limit, $"the binary length at byte {start}");
            // The length is the data's byte count; the subtype byte is written after it and is not part
            // of the count. Subtype 0x02's data starts with its own 4-byte inner length.
            if (length < 0 || length > limit - position - 1)
            {
                throw new BsonProtocolException(
                    $"The binary at byte {start} declares {length} byte(s) of data and " +
                    (length < 0
                        ? "a length is a signed 32-bit count that cannot be negative. Fix: write the byte count of the data, not of the subtype."
                        : $"only {limit - position - 1} remain after its subtype byte. Fix: the length is the data's byte count and the subtype byte follows it."));
            }

            int offset = position;
            byte subType = bytes[offset];
            int dataStart = offset + 1;
            int dataLength = length;
            if (subType == 2)
            {
                // The deprecated old binary subtype carries a second, inner length. A reader drops it and
                // returns the payload, and BsonWriter writes it back, so the bytes re-encode unchanged.
                if (dataLength < 4)
                {
                    throw new BsonProtocolException(
                        $"The binary at byte {start} is subtype 0x02 and holds {dataLength} byte(s) of data, and that subtype puts a 4-byte inner length before the data. " +
                        "Fix: write the inner length, which counts the data alone.");
                }

                int inner = BinaryPrimitives.ReadInt32LittleEndian(bytes[dataStart..]);
                if (inner != dataLength - 4)
                {
                    throw new BsonProtocolException(
                        $"The binary at byte {start} is subtype 0x02 with an inner length of {inner} and {dataLength - 4} byte(s) of data. " +
                        "Fix: the inner length counts the data alone.");
                }

                dataStart += 4;
                dataLength -= 4;
            }

            byte[] payload = bytes.Slice(dataStart, dataLength).ToArray();
            position = dataStart + dataLength;
            return BsonValue.FromBinary(subType, payload);
        }

        private BsonValue ReadJavaScriptWithScope(int depth, int limit)
        {
            int start = position;
            int total = ReadInt32(limit, $"the code-with-scope length at byte {start}");
            if (total < 4 || total > limit - start)
            {
                throw new BsonProtocolException(
                    $"The code with scope at byte {start} declares {total} bytes and " +
                    (total < 4
                        ? "its length covers its own 4-byte length, so it is at least 4. Fix: write the number of bytes the element's length, code and scope add up to."
                        : $"only {limit - start} are inside the document. Fix: write the number of bytes the element's length, code and scope add up to."));
            }

            int end = start + total;
            string code = ReadString(end, $"the code at byte {position}");
            BsonDocument scope = ReadDocument(depth + 1, end);
            if (position != end)
            {
                throw new BsonProtocolException(
                    $"The code with scope at byte {start} declares {total} bytes and its code and scope end at byte {position}. " +
                    "Fix: its length counts its own 4 bytes, the code string and the scope document, and nothing else.");
            }

            return BsonValue.FromJavaScriptWithScope(code, scope);
        }

        // A length-prefixed string: a byte count that takes in the NUL, the bytes, and the NUL.
        private string ReadString(int limit, string what)
        {
            int start = position;
            int length = ReadInt32(limit, "a string length");
            if (length < 1 || length > limit - position)
            {
                throw new BsonProtocolException(
                    $"{what} declares {length} bytes and " +
                    (length < 1
                        ? "a string ends with a 0x00 that its length counts, so it is at least 1. Fix: a string's length is its byte count plus one."
                        : $"only {limit - position} are inside the document. Fix: a string's length is its byte count plus one, and it must fit in the document."));
            }

            int offset = position;
            if (bytes[offset + length - 1] != 0)
            {
                throw new BsonProtocolException(
                    $"{what} at byte {start} declares {length} bytes and the last of them, at byte {offset + length - 1}, is not the 0x00 that ends a string. " +
                    "Fix: a string's length includes the 0x00 that follows its bytes.");
            }

            string text = DecodeUtf8(offset, length - 1, what);
            position = offset + length;
            return text;
        }

        // A cstring: bytes and a NUL, with no length, so the value ends at the first NUL it meets.
        private string ReadCString(int limit, string what)
        {
            int start = position;
            int terminator = bytes[start..limit].IndexOf((byte)0);
            if (terminator < 0)
            {
                throw new BsonProtocolException(
                    $"{what} has no 0x00 before the container ends at byte {limit}. " +
                    "Fix: a field name, a regular-expression part and an array key end with a 0x00 and carry no length of their own.");
            }

            string text = DecodeUtf8(start, terminator, what);
            position = start + terminator + 1;
            return text;
        }

        private string DecodeUtf8(int start, int count, string what)
        {
            try
            {
                return StrictUtf8.GetString(bytes.Slice(start, count));
            }
            catch (DecoderFallbackException)
            {
                throw new BsonProtocolException(
                    $"{what} is not valid UTF-8. " +
                    "Fix: BSON text is UTF-8 with no overlong form, no surrogate and no code point above U+10FFFF.");
            }
        }

        private void Need(int limit, int count, string what)
        {
            if (limit - position < count)
            {
                throw new BsonProtocolException(
                    $"Reading {what} at byte {position} needs {count} byte(s) and the container ends at byte {limit}. " +
                    "Fix: a value's width is fixed by its type byte, so the whole value has to be in the document.");
            }
        }

        private int ReadInt32(int limit, string what)
        {
            Need(limit, sizeof(int), what);
            int number = BinaryPrimitives.ReadInt32LittleEndian(bytes[position..]);
            position += sizeof(int);
            return number;
        }

        private long ReadInt64(int limit, string what)
        {
            Need(limit, sizeof(long), what);
            long number = BinaryPrimitives.ReadInt64LittleEndian(bytes[position..]);
            position += sizeof(long);
            return number;
        }

        private uint ReadUInt32(int limit, string what)
        {
            Need(limit, sizeof(uint), what);
            uint number = BinaryPrimitives.ReadUInt32LittleEndian(bytes[position..]);
            position += sizeof(uint);
            return number;
        }

        private ulong ReadUInt64(int limit, string what)
        {
            Need(limit, sizeof(ulong), what);
            ulong number = BinaryPrimitives.ReadUInt64LittleEndian(bytes[position..]);
            position += sizeof(ulong);
            return number;
        }

        private byte[] ReadBytes(int limit, int count, string what)
        {
            Need(limit, count, what);
            byte[] octets = bytes.Slice(position, count).ToArray();
            position += count;
            return octets;
        }
    }
}

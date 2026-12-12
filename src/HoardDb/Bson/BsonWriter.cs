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
using System.Globalization;
using System.Text;

namespace HoardDb.Bson;

/// <summary>Writes a <see cref="BsonDocument"/> to the BSON bytes the wire carries.</summary>
public static class BsonWriter
{
    /// <summary>The deepest nesting the writer accepts; the root document is depth 1.</summary>
    /// <remarks>Every embedded document or array adds a level, and a decoder refuses depth 101, so a
    /// writer that went deeper would produce bytes the driver could not read back.</remarks>
    public const int MaxDepth = 100;

    // Rejects a lone surrogate instead of silently writing U+FFFD: text that cannot be written must
    // fail at the caller, not arrive at the server as a different string.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The BSON bytes of <paramref name="document"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException">The document is nested deeper than <see cref="MaxDepth"/>, a field
    /// name holds NUL or is not valid UTF-8, or a regular expression holds NUL.</exception>
    public static byte[] Write(BsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var output = new ByteBuffer();
        WriteDocument(output, document, depth: 1);
        return output.ToArray();
    }

    private static void WriteDocument(ByteBuffer output, BsonDocument document, int depth)
    {
        if (depth > MaxDepth)
        {
            throw NestedTooDeep(depth);
        }

        int start = output.Length;
        output.AppendInt32(0);
        foreach (KeyValuePair<string, BsonValue> field in document)
        {
            WriteElement(output, field.Key, field.Value, depth);
        }

        output.AppendByte(0);
        output.PatchInt32(start, output.Length - start);
    }

    private static void WriteArray(ByteBuffer output, IReadOnlyList<BsonValue> items, int depth)
    {
        if (depth > MaxDepth)
        {
            throw NestedTooDeep(depth);
        }

        int start = output.Length;
        output.AppendInt32(0);
        for (int index = 0; index < items.Count; index++)
        {
            WriteElement(output, index.ToString(CultureInfo.InvariantCulture), items[index], depth);
        }

        output.AppendByte(0);
        output.PatchInt32(start, output.Length - start);
    }

    private static void WriteElement(ByteBuffer output, string key, BsonValue element, int depth)
    {
        ArgumentNullException.ThrowIfNull(element);
        byte[] encodedKey = KeyBytes(key);
        switch (element.Type)
        {
            case BsonType.Double:
                WriteTypeAndKey(output, BsonType.Double, encodedKey);
                output.AppendDouble((double)element.Payload!);
                break;

            case BsonType.String:
                WriteTypeAndKey(output, BsonType.String, encodedKey);
                WriteString(output, (string)element.Payload!, $"the text of field \"{key}\"");
                break;

            case BsonType.Document:
                WriteTypeAndKey(output, BsonType.Document, encodedKey);
                WriteDocument(output, (BsonDocument)element.Payload!, depth + 1);
                break;

            case BsonType.Array:
                WriteTypeAndKey(output, BsonType.Array, encodedKey);
                WriteArray(output, (BsonValue[])element.Payload!, depth + 1);
                break;

            case BsonType.Binary:
            {
                var binary = (BinaryPayload)element.Payload!;
                WriteTypeAndKey(output, BsonType.Binary, encodedKey);
                // Subtype 0x02, the deprecated old binary, carries a second, inner length: the payload's
                // own byte count, which a reader drops and this writer puts back.
                bool oldBinary = binary.SubType == 2;
                output.AppendInt32(binary.Bytes.Length + (oldBinary ? sizeof(int) : 0));
                output.AppendByte(binary.SubType);
                if (oldBinary)
                {
                    output.AppendInt32(binary.Bytes.Length);
                }

                output.Append(binary.Bytes);
                break;
            }

            case BsonType.Undefined:
                WriteTypeAndKey(output, BsonType.Undefined, encodedKey);
                break;

            case BsonType.ObjectId:
                WriteTypeAndKey(output, BsonType.ObjectId, encodedKey);
                output.Append((byte[])element.Payload!);
                break;

            case BsonType.Boolean:
                WriteTypeAndKey(output, BsonType.Boolean, encodedKey);
                output.AppendByte((bool)element.Payload! ? (byte)1 : (byte)0);
                break;

            case BsonType.DateTime:
                WriteTypeAndKey(output, BsonType.DateTime, encodedKey);
                output.AppendInt64((long)element.Payload!);
                break;

            case BsonType.Null:
                WriteTypeAndKey(output, BsonType.Null, encodedKey);
                break;

            case BsonType.RegularExpression:
            {
                var regex = (RegexPayload)element.Payload!;
                WriteTypeAndKey(output, BsonType.RegularExpression, encodedKey);
                WriteCString(output, regex.Pattern, $"the pattern of field \"{key}\"");
                WriteCString(output, regex.Options, $"the options of field \"{key}\"");
                break;
            }

            case BsonType.DbPointer:
            {
                var pointer = (DbPointerPayload)element.Payload!;
                WriteTypeAndKey(output, BsonType.DbPointer, encodedKey);
                WriteString(output, pointer.Namespace, $"the namespace of field \"{key}\"");
                output.Append(pointer.ObjectId);
                break;
            }

            case BsonType.JavaScript:
                WriteTypeAndKey(output, BsonType.JavaScript, encodedKey);
                WriteString(output, (string)element.Payload!, $"the code of field \"{key}\"");
                break;

            case BsonType.Symbol:
                WriteTypeAndKey(output, BsonType.Symbol, encodedKey);
                WriteString(output, (string)element.Payload!, $"the symbol of field \"{key}\"");
                break;

            case BsonType.JavaScriptWithScope:
            {
                var scoped = (ScopedCodePayload)element.Payload!;
                WriteTypeAndKey(output, BsonType.JavaScriptWithScope, encodedKey);
                int start = output.Length;
                output.AppendInt32(0);
                WriteString(output, scoped.Code, $"the code of field \"{key}\"");
                WriteDocument(output, scoped.Scope, depth + 1);
                output.PatchInt32(start, output.Length - start);
                break;
            }

            case BsonType.Int32:
                WriteTypeAndKey(output, BsonType.Int32, encodedKey);
                output.AppendInt32((int)element.Payload!);
                break;

            case BsonType.Timestamp:
            {
                var timestamp = (TimestampPayload)element.Payload!;
                WriteTypeAndKey(output, BsonType.Timestamp, encodedKey);
                // The wire order is the increment, then the seconds, the reverse of how a timestamp reads.
                output.AppendUInt32(timestamp.Increment);
                output.AppendUInt32(timestamp.Seconds);
                break;
            }

            case BsonType.Int64:
                WriteTypeAndKey(output, BsonType.Int64, encodedKey);
                output.AppendInt64((long)element.Payload!);
                break;

            case BsonType.Decimal128:
            {
                var decimal128 = (Decimal128Payload)element.Payload!;
                WriteTypeAndKey(output, BsonType.Decimal128, encodedKey);
                output.AppendUInt64(decimal128.Low);
                output.AppendUInt64(decimal128.High);
                break;
            }

            case BsonType.MinKey:
                WriteTypeAndKey(output, BsonType.MinKey, encodedKey);
                break;

            case BsonType.MaxKey:
                WriteTypeAndKey(output, BsonType.MaxKey, encodedKey);
                break;

            default:
                throw new ArgumentException(
                    $"The field \"{key}\" is type byte {(byte)element.Type}, which is not a BSON type. " +
                    "Fix: build the value with one of the BsonValue factories rather than casting an integer to BsonType.");
        }
    }

    private static void WriteTypeAndKey(ByteBuffer output, BsonType type, byte[] encodedKey)
    {
        output.AppendByte((byte)type);
        output.Append(encodedKey);
        output.AppendByte(0);
    }

    // A BSON string is a byte count, the bytes, and a NUL. The count takes the NUL in, hence +1.
    private static void WriteString(ByteBuffer output, string text, string what)
    {
        byte[] encoded = Encode(text, what);
        output.AppendInt32(encoded.Length + 1);
        output.Append(encoded);
        output.AppendByte(0);
    }

    // A cstring is the bytes and a NUL, with no count: the value ends at the first NUL, so a NUL inside
    // it would silently cut the value short.
    private static void WriteCString(ByteBuffer output, string text, string what)
    {
        if (text.Contains('\0'))
        {
            throw new ArgumentException(
                $"{what} holds a NUL character, and a BSON value written without a length ends at its first NUL. " +
                "Fix: remove the NUL, or use a value type that carries its length, such as a string.");
        }

        output.Append(Encode(text, what));
        output.AppendByte(0);
    }

    private static byte[] KeyBytes(string key)
    {
        if (key.Contains('\0'))
        {
            throw new ArgumentException(
                $"The field name \"{key.Replace("\0", "\\0", StringComparison.Ordinal)}\" holds a NUL character, and a BSON field name ends at its first NUL. " +
                "Fix: remove the NUL from the name, or store that text as a value instead.",
                nameof(key));
        }

        return Encode(key, $"the field name \"{key}\"");
    }

    private static byte[] Encode(string text, string what)
    {
        try
        {
            return Utf8.GetBytes(text);
        }
        catch (EncoderFallbackException notUnicode)
        {
            throw new ArgumentException(
                $"{what} holds a surrogate that is not valid Unicode (a string built from a lone half of a pair), so it has no UTF-8 bytes. " +
                "Fix: pass valid Unicode text.",
                notUnicode);
        }
    }

    private static ArgumentException NestedTooDeep(int depth) =>
        new($"The document is {depth} levels deep and BSON holds {MaxDepth}: the root document is depth 1 and every embedded document or array adds one. " +
            "Fix: flatten the document, or store the nested part as a separate document.");
}

/// <summary>The byte buffer a document is written into: it grows, and its earlier lengths are patched.</summary>
/// <remarks>
/// BSON puts a document's length before the fields, so the writer reserves four bytes, writes the
/// fields, and fills the length in afterwards. <see cref="System.Buffers.ArrayBufferWriter{T}"/> only
/// appends, which is why this is here.
/// </remarks>
internal sealed class ByteBuffer
{
    private byte[] octets = new byte[256];

    /// <summary>How many bytes have been written.</summary>
    internal int Length { get; private set; }

    /// <summary>Appends one byte.</summary>
    internal void AppendByte(byte octet)
    {
        Ensure(1);
        octets[Length] = octet;
        Length++;
    }

    /// <summary>Appends the bytes of <paramref name="span"/>.</summary>
    internal void Append(ReadOnlySpan<byte> span)
    {
        Ensure(span.Length);
        span.CopyTo(octets.AsSpan(Length));
        Length += span.Length;
    }

    /// <summary>Appends a little-endian 32-bit integer.</summary>
    internal void AppendInt32(int number)
    {
        Ensure(sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(octets.AsSpan(Length), number);
        Length += sizeof(int);
    }

    /// <summary>Appends a little-endian 64-bit integer.</summary>
    internal void AppendInt64(long number)
    {
        Ensure(sizeof(long));
        BinaryPrimitives.WriteInt64LittleEndian(octets.AsSpan(Length), number);
        Length += sizeof(long);
    }

    /// <summary>Appends a little-endian 32-bit unsigned integer.</summary>
    internal void AppendUInt32(uint number)
    {
        Ensure(sizeof(uint));
        BinaryPrimitives.WriteUInt32LittleEndian(octets.AsSpan(Length), number);
        Length += sizeof(uint);
    }

    /// <summary>Appends a little-endian 64-bit unsigned integer.</summary>
    internal void AppendUInt64(ulong number)
    {
        Ensure(sizeof(ulong));
        BinaryPrimitives.WriteUInt64LittleEndian(octets.AsSpan(Length), number);
        Length += sizeof(ulong);
    }

    /// <summary>Appends a little-endian IEEE 754 double.</summary>
    internal void AppendDouble(double number)
    {
        Ensure(sizeof(double));
        BinaryPrimitives.WriteDoubleLittleEndian(octets.AsSpan(Length), number);
        Length += sizeof(double);
    }

    /// <summary>Overwrites the 32-bit integer at <paramref name="at"/>, which must already be written.</summary>
    internal void PatchInt32(int at, int number) => BinaryPrimitives.WriteInt32LittleEndian(octets.AsSpan(at), number);

    /// <summary>The bytes written so far, as a new array.</summary>
    internal byte[] ToArray() => octets.AsSpan(0, Length).ToArray();

    private void Ensure(int extra)
    {
        long needed = (long)Length + extra;
        if (needed <= octets.Length)
        {
            return;
        }

        long capacity = octets.Length;
        while (capacity < needed)
        {
            capacity = capacity > int.MaxValue / 2 ? needed : capacity * 2;
        }

        Array.Resize(ref octets, (int)capacity);
    }
}

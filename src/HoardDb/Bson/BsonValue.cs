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

using System.Globalization;

namespace HoardDb.Bson;

/// <summary>The BSON types, one member per wire type byte.</summary>
public enum BsonType : byte
{
    /// <summary>A 64-bit IEEE 754 floating point number.</summary>
    Double = 0x01,

    /// <summary>UTF-8 text.</summary>
    String = 0x02,

    /// <summary>An embedded document.</summary>
    Document = 0x03,

    /// <summary>An embedded array.</summary>
    Array = 0x04,

    /// <summary>Binary data with a subtype byte.</summary>
    Binary = 0x05,

    /// <summary>The deprecated undefined value.</summary>
    Undefined = 0x06,

    /// <summary>A 12-byte ObjectId.</summary>
    ObjectId = 0x07,

    /// <summary>A boolean.</summary>
    Boolean = 0x08,

    /// <summary>A UTC instant in milliseconds since the Unix epoch.</summary>
    DateTime = 0x09,

    /// <summary>Null.</summary>
    Null = 0x0A,

    /// <summary>A regular expression and its options.</summary>
    RegularExpression = 0x0B,

    /// <summary>The deprecated DBPointer.</summary>
    DbPointer = 0x0C,

    /// <summary>JavaScript code.</summary>
    JavaScript = 0x0D,

    /// <summary>The deprecated symbol.</summary>
    Symbol = 0x0E,

    /// <summary>JavaScript code with a scope document.</summary>
    JavaScriptWithScope = 0x0F,

    /// <summary>A 32-bit signed integer.</summary>
    Int32 = 0x10,

    /// <summary>An unsigned seconds and increment pair.</summary>
    Timestamp = 0x11,

    /// <summary>A 64-bit signed integer.</summary>
    Int64 = 0x12,

    /// <summary>A decimal128 value in the BID encoding.</summary>
    Decimal128 = 0x13,

    /// <summary>The minimum key, which sorts before every value.</summary>
    MinKey = 0xFF,

    /// <summary>The maximum key, which sorts after every value.</summary>
    MaxKey = 0x7F,
}

/// <summary>The payload of a <see cref="BsonType.Binary"/> value.</summary>
internal readonly record struct BinaryPayload(byte SubType, byte[] Bytes);

/// <summary>The payload of a <see cref="BsonType.Decimal128"/> value, in the BID encoding.</summary>
internal readonly record struct Decimal128Payload(ulong Low, ulong High);

/// <summary>The payload of a <see cref="BsonType.RegularExpression"/> value.</summary>
internal readonly record struct RegexPayload(string Pattern, string Options);

/// <summary>The payload of a <see cref="BsonType.JavaScriptWithScope"/> value.</summary>
internal readonly record struct ScopedCodePayload(string Code, BsonDocument Scope);

/// <summary>The payload of a <see cref="BsonType.Timestamp"/> value.</summary>
internal readonly record struct TimestampPayload(uint Seconds, uint Increment);

/// <summary>The payload of a <see cref="BsonType.DbPointer"/> value.</summary>
internal readonly record struct DbPointerPayload(string Namespace, byte[] ObjectId);

/// <summary>One BSON value: a type and the payload that type carries.</summary>
/// <remarks>
/// Values are immutable and built through the static factories, so a document is a tree and can be
/// written by more than one caller. The implicit conversions let a document be written the way a C#
/// developer expects, <c>{ ["Name"] = "Ada", ["Age"] = 36 }</c>.
/// </remarks>
public sealed class BsonValue
{
    // decimal128 as BSON writes it: the sign, a 14-bit exponent biased by 6176, and a coefficient of at
    // most 34 digits spread over the low 113 bits of the 128. The limits are IEEE 754-2008's, not ours.
    private const int Decimal128Bias = 6176;
    private const int Decimal128MinExponent = -6176;
    private const int Decimal128MaxExponent = 6111;
    private const int Decimal128MaxDigits = 34;

    private readonly object? payload;

    private BsonValue(BsonType type, object? payload)
    {
        Type = type;
        this.payload = payload;
    }

    /// <summary>Which BSON type this value is.</summary>
    public BsonType Type { get; }

    /// <summary>The payload <see cref="Type"/> describes; the writer reads it.</summary>
    internal object? Payload => payload;

    /// <summary>Null.</summary>
    public static BsonValue Null { get; } = new(BsonType.Null, null);

    /// <summary>The deprecated undefined value.</summary>
    public static BsonValue Undefined { get; } = new(BsonType.Undefined, null);

    /// <summary>The minimum key.</summary>
    public static BsonValue MinKey { get; } = new(BsonType.MinKey, null);

    /// <summary>The maximum key.</summary>
    public static BsonValue MaxKey { get; } = new(BsonType.MaxKey, null);

    /// <summary>A 32-bit signed integer.</summary>
    public static BsonValue FromInt32(int number) => new(BsonType.Int32, number);

    /// <summary>A 64-bit signed integer.</summary>
    public static BsonValue FromInt64(long number) => new(BsonType.Int64, number);

    /// <summary>A double.</summary>
    public static BsonValue FromDouble(double number) => new(BsonType.Double, number);

    /// <summary>UTF-8 text, which may hold any Unicode character including NUL.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static BsonValue FromString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new BsonValue(BsonType.String, text);
    }

    /// <summary>A boolean.</summary>
    public static BsonValue FromBoolean(bool flag) => new(BsonType.Boolean, flag);

    /// <summary>A UTC instant in milliseconds since the Unix epoch, signed so dates before 1970 work.</summary>
    public static BsonValue FromDateTime(long millisecondsSinceEpoch) => new(BsonType.DateTime, millisecondsSinceEpoch);

    /// <summary>A UTC instant, floored to the millisecond BSON stores.</summary>
    public static BsonValue FromDateTimeOffset(DateTimeOffset instant) => FromDateTime(MillisecondsOf(instant));

    /// <summary>Binary data and its subtype byte, which tells the reader what the bytes mean.</summary>
    public static BsonValue FromBinary(byte subType, ReadOnlySpan<byte> bytes) =>
        new(BsonType.Binary, new BinaryPayload(subType, bytes.ToArray()));

    /// <summary>A 12-byte ObjectId.</summary>
    /// <exception cref="ArgumentException">The value is not exactly 12 bytes.</exception>
    public static BsonValue FromObjectId(ReadOnlySpan<byte> bytes) => new(BsonType.ObjectId, TwelveBytes(bytes, "an ObjectId"));

    /// <summary>A timestamp: the seconds of an instant and the increment that orders writes inside it.</summary>
    public static BsonValue FromTimestamp(uint seconds, uint increment) =>
        new(BsonType.Timestamp, new TimestampPayload(seconds, increment));

    /// <summary>A regular expression and its options, such as <c>im</c>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> or <paramref name="options"/> is null.</exception>
    public static BsonValue FromRegularExpression(string pattern, string options)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(options);
        return new BsonValue(BsonType.RegularExpression, new RegexPayload(pattern, options));
    }

    /// <summary>JavaScript code.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> is null.</exception>
    public static BsonValue FromJavaScript(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return new BsonValue(BsonType.JavaScript, code);
    }

    /// <summary>JavaScript code and the document its free variables are read from.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> or <paramref name="scope"/> is null.</exception>
    public static BsonValue FromJavaScriptWithScope(string code, BsonDocument scope)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(scope);
        return new BsonValue(BsonType.JavaScriptWithScope, new ScopedCodePayload(code, scope));
    }

    /// <summary>The deprecated symbol.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static BsonValue FromSymbol(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new BsonValue(BsonType.Symbol, text);
    }

    /// <summary>The deprecated DBPointer: a namespace and a 12-byte ObjectId.</summary>
    /// <exception cref="ArgumentException">The ObjectId is not exactly 12 bytes.</exception>
    public static BsonValue FromDbPointer(string ns, ReadOnlySpan<byte> objectId)
    {
        ArgumentNullException.ThrowIfNull(ns);
        return new BsonValue(BsonType.DbPointer, new DbPointerPayload(ns, TwelveBytes(objectId, "a DBPointer ObjectId")));
    }

    /// <summary>A decimal128 from the two 64-bit halves the wire carries, which is how a reader builds one.</summary>
    /// <remarks>The halves are the encoding itself, so nothing is parsed or rounded on the way in: the
    /// coefficient and exponent of <c>1.50</c> and <c>1.5</c> stay as different as they are.</remarks>
    internal static BsonValue FromDecimal128Bits(ulong low, ulong high) =>
        new(BsonType.Decimal128, new Decimal128Payload(low, high));

    /// <summary>A decimal128 value, written with the digits and exponent <paramref name="number"/> has.</summary>
    /// <remarks>A C# <see cref="decimal"/> holds 28 or 29 significant digits in a 96-bit coefficient,
    /// which fits decimal128's 34 digits and its exponent range, so nothing is rounded or refused.</remarks>
    public static BsonValue FromDecimal128(decimal number)
    {
        Span<int> words = stackalloc int[4];
        decimal.GetBits(number, words);
        // words[3] holds the sign in bit 31 and the scale (the count of digits after the point) in
        // bits 16-23; the coefficient is words[2], words[1], words[0] from high to low.
        UInt128 coefficient = ((UInt128)(uint)words[2] << 64) | ((UInt128)(uint)words[1] << 32) | (uint)words[0];
        int exponent = -((words[3] >> 16) & 0xFF);
        bool negative = words[3] < 0;
        return new BsonValue(BsonType.Decimal128, Decimal128PayloadOf(negative, exponent, coefficient));
    }

    /// <summary>
    /// A decimal128 value from its canonical decimal string, such as <c>1.50</c>, <c>1E+6111</c>,
    /// <c>Infinity</c>, <c>-Infinity</c>, <c>NaN</c> or <c>-0</c>.
    /// </summary>
    /// <remarks>The trailing zeros and the exponent are part of the value: <c>1.50</c> and <c>1.5</c>
    /// are different bytes, and this method never rounds one into the other.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">The text is not a decimal with at most 34 significant digits and an
    /// exponent from -6176 to 6111.</exception>
    public static BsonValue FromDecimal128(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new BsonValue(BsonType.Decimal128, ParseDecimal128(text));
    }

    /// <summary>An array of values.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null, or holds null.</exception>
    public static BsonValue FromArray(IEnumerable<BsonValue> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new BsonValue(BsonType.Array, items.ToArray());
    }

    /// <summary>An embedded document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static BsonValue FromDocument(BsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new BsonValue(BsonType.Document, document);
    }

    /// <summary>The embedded document this value holds.</summary>
    /// <exception cref="InvalidOperationException">This value is not a document.</exception>
    public BsonDocument AsDocument() =>
        Type == BsonType.Document ? (BsonDocument)payload! : throw WrongType(BsonType.Document);

    /// <summary>The values this array holds.</summary>
    /// <exception cref="InvalidOperationException">This value is not an array.</exception>
    public IReadOnlyList<BsonValue> AsArray() =>
        Type == BsonType.Array ? (BsonValue[])payload! : throw WrongType(BsonType.Array);

    /// <summary>The text of this string.</summary>
    /// <exception cref="InvalidOperationException">This value is not a string.</exception>
    public string AsString() => Type == BsonType.String ? (string)payload! : throw WrongType(BsonType.String);

    /// <summary>This boolean.</summary>
    /// <exception cref="InvalidOperationException">This value is not a boolean.</exception>
    public bool AsBoolean() => Type == BsonType.Boolean ? (bool)payload! : throw WrongType(BsonType.Boolean);

    /// <summary>The 32-bit integer this value holds.</summary>
    /// <exception cref="InvalidOperationException">This value is not an int32; a value written as int64 stays int64.</exception>
    public int AsInt32() => Type == BsonType.Int32 ? (int)payload! : throw WrongType(BsonType.Int32);

    /// <summary>The bytes of this binary value.</summary>
    /// <exception cref="InvalidOperationException">This value is not binary data.</exception>
    internal byte[] AsBinaryBytes() =>
        Type == BsonType.Binary ? ((BinaryPayload)payload!).Bytes : throw WrongType(BsonType.Binary);

    /// <summary>The 64-bit integer this value holds.</summary>
    /// <exception cref="InvalidOperationException">This value is not an int64; a value written as int32 stays int32.</exception>
    public long AsInt64() => Type == BsonType.Int64 ? (long)payload! : throw WrongType(BsonType.Int64);

    /// <summary>The double this value holds.</summary>
    /// <exception cref="InvalidOperationException">This value is not a double.</exception>
    public double AsDouble() => Type == BsonType.Double ? (double)payload! : throw WrongType(BsonType.Double);

    /// <summary>UTF-8 text, so a document can be written as <c>{ ["Name"] = "Ada" }</c>.</summary>
    public static implicit operator BsonValue(string text) => FromString(text);

    /// <summary>A 32-bit integer.</summary>
    public static implicit operator BsonValue(int number) => FromInt32(number);

    /// <summary>A 64-bit integer.</summary>
    public static implicit operator BsonValue(long number) => FromInt64(number);

    /// <summary>A double.</summary>
    public static implicit operator BsonValue(double number) => FromDouble(number);

    /// <summary>A boolean.</summary>
    public static implicit operator BsonValue(bool flag) => FromBoolean(flag);

    /// <summary>A decimal128 value.</summary>
    public static implicit operator BsonValue(decimal number) => FromDecimal128(number);

    /// <summary>An embedded document.</summary>
    public static implicit operator BsonValue(BsonDocument document) => FromDocument(document);

    /// <summary>A UTC instant, floored to the millisecond BSON stores.</summary>
    public static implicit operator BsonValue(DateTimeOffset instant) => FromDateTimeOffset(instant);

    private InvalidOperationException WrongType(BsonType expected) =>
        new($"This value is {Type}, not {expected}, so it cannot be read as one. " +
            "Fix: check Type first, or read the value with the accessor that matches the type it was written with.");

    private static byte[] TwelveBytes(ReadOnlySpan<byte> bytes, string what)
    {
        if (bytes.Length != 12)
        {
            throw new ArgumentException(
                $"{what} is 12 bytes, and this one is {bytes.Length}. Fix: pass the 12 bytes of the identifier, such as the 24 hex digits of \"507f1f77bcf86cd799439011\" decoded.");
        }

        return bytes.ToArray();
    }

    // BSON keeps milliseconds by flooring toward negative infinity, never by truncating toward zero, so
    // -0.5 ms is -1 ms and not 0: the same instant must not depend on which side of the epoch it is on.
    private static long MillisecondsOf(DateTimeOffset instant)
    {
        long ticks = instant.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        long milliseconds = Math.DivRem(ticks, TimeSpan.TicksPerMillisecond, out long remainder);
        return remainder < 0 ? milliseconds - 1 : milliseconds;
    }

    private static Decimal128Payload Decimal128PayloadOf(bool negative, int exponent, UInt128 coefficient)
    {
        ulong high = (negative ? 1UL << 63 : 0) |
                     ((ulong)(exponent + Decimal128Bias) << 49) |
                     (ulong)(coefficient >> 64);
        return new Decimal128Payload((ulong)coefficient, high);
    }

    private static Decimal128Payload ParseDecimal128(string text)
    {
        ReadOnlySpan<char> rest = text.AsSpan().Trim();
        bool negative = false;
        if (!rest.IsEmpty && (rest[0] == '-' || rest[0] == '+'))
        {
            negative = rest[0] == '-';
            rest = rest[1..];
        }

        ulong sign = negative ? 1UL << 63 : 0;
        if (rest.SequenceEqual("NaN"))
        {
            // The quiet NaN: every NaN BSON writes is this bit pattern, so two NaNs compare equal.
            return new Decimal128Payload(0, sign | (0x7C00UL << 48));
        }

        if (rest.SequenceEqual("Infinity"))
        {
            return new Decimal128Payload(0, sign | (0x7800UL << 48));
        }

        int exponentAt = rest.IndexOfAny('e', 'E');
        ReadOnlySpan<char> mantissa = exponentAt < 0 ? rest : rest[..exponentAt];
        long exponent = 0;
        if (exponentAt >= 0 &&
            !long.TryParse(rest[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
        {
            throw NotDecimal128(text, $"\"{rest[(exponentAt + 1)..]}\" after the exponent marker is not a whole number");
        }

        UInt128 coefficient = 0;
        int significantDigits = 0;
        bool afterPoint = false;
        bool anyDigit = false;
        foreach (char digit in mantissa)
        {
            if (digit == '.')
            {
                if (afterPoint)
                {
                    throw NotDecimal128(text, "it holds a second decimal point");
                }

                afterPoint = true;
                continue;
            }

            if (!char.IsAsciiDigit(digit))
            {
                throw NotDecimal128(text, $"\"{digit}\" is not a digit");
            }

            anyDigit = true;
            if (afterPoint)
            {
                exponent--;
            }

            coefficient = (coefficient * 10) + (uint)(digit - '0');
            if (digit != '0' || significantDigits > 0)
            {
                significantDigits++;
                if (significantDigits > Decimal128MaxDigits)
                {
                    throw NotDecimal128(text, $"it needs more than {Decimal128MaxDigits} significant digits");
                }
            }
        }

        if (!anyDigit)
        {
            throw NotDecimal128(text, "it holds no digits");
        }

        if (exponent < Decimal128MinExponent || exponent > Decimal128MaxExponent)
        {
            throw NotDecimal128(text, $"its exponent {exponent} is outside {Decimal128MinExponent} to {Decimal128MaxExponent}");
        }

        return Decimal128PayloadOf(negative, (int)exponent, coefficient);
    }

    private static ArgumentException NotDecimal128(string text, string problem) =>
        new($"\"{text}\" is not a decimal128 value: {problem}. " +
            $"Fix: write a decimal string such as \"1.50\", \"Infinity\" or \"NaN\", with at most {Decimal128MaxDigits} significant digits and an exponent from {Decimal128MinExponent} to {Decimal128MaxExponent}.");
}

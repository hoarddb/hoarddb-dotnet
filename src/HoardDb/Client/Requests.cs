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
using System.Text;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb;

/// <summary>
/// A request names a field the cached header of the bucket does not declare. The header may be older than an
/// alter by another client, so the catalog reads it once more before it believes the name is wrong.
/// </summary>
internal sealed class UndeclaredFieldException : Exception
{
    internal UndeclaredFieldException(string message)
        : base(message)
    {
    }
}

/// <summary>Turns an ERROR frame into the exception a caller catches.</summary>
internal static class Refusals
{
    /// <summary>The exception for <paramref name="refusal"/>, which a request about <paramref name="database"/>.<paramref name="bucket"/> was answered with.</summary>
    internal static HoardDbException Of(string database, string bucket, ErrorFrame refusal)
    {
        // The server's text is quoted whole: it already names the fix.
        string text = $"{database}.{bucket} was refused with {refusal.CodeName}: {refusal.Message}";
        HoardDbException error = refusal.CodeName == "NOT_FOUND" ? new NotFoundException(refusal, text) : new RefusedException(refusal, text);
        return error.About(database, bucket);
    }
}

/// <summary>A document id on the wire: the key encoding the slot is made from, and the id as a typed string value.</summary>
internal static class DocumentId
{
    private const byte StringTag = 0x50;
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The key encoding (tag 0x50, the bytes with each zero written as 00 FF, then 00 00) and the typed string value of <paramref name="id"/>.</summary>
    /// <exception cref="ArgumentException">The id is not valid UTF-8 text or takes more than 1024 bytes encoded.</exception>
    internal static (byte[] Encoded, byte[] Typed) Encode(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        byte[] text;
        try
        {
            text = Strict.GetBytes(id);
        }
        catch (EncoderFallbackException error)
        {
            throw new ArgumentException(
                "The document id is not valid UTF-8 text (a lone surrogate half). Fix: send the id as well-formed text.", nameof(id), error);
        }

        var encoded = new List<byte>(text.Length + 3) { StringTag };
        foreach (byte octet in text)
        {
            encoded.Add(octet);
            if (octet == 0)
            {
                encoded.Add(0xFF);
            }
        }

        encoded.Add(0);
        encoded.Add(0);
        if (encoded.Count > Constants.Limit.MaxEncodedID)
        {
            throw new ArgumentException(
                $"The document id takes {encoded.Count} bytes encoded and a ring id takes at most {Constants.Limit.MaxEncodedID} (each zero byte takes two). Fix: use a shorter id.", nameof(id));
        }

        return (encoded.ToArray(), Values.Typed(BsonValue.FromString(id)));
    }

    /// <summary>The id an encoding holds, or its bytes in hex when it is not a string id.</summary>
    internal static string Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length >= 3 && encoded[0] == StringTag)
        {
            var text = new List<byte>(encoded.Length);
            for (int index = 1; index < encoded.Length - 2; index++)
            {
                text.Add(encoded[index]);
                if (encoded[index] == 0 && index + 1 < encoded.Length - 2 && encoded[index + 1] == 0xFF)
                {
                    index++;
                }
            }

            return Encoding.UTF8.GetString(text.ToArray());
        }

        return Convert.ToHexString(encoded).ToLowerInvariant();
    }
}

/// <summary>BSON values as the keyed wire carries them.</summary>
internal static class Values
{
    /// <summary>The type byte of <paramref name="value"/>, then the value's own bytes.</summary>
    internal static byte[] Typed(BsonValue value)
    {
        // The value is written as the only member "v" of a document and cut out again: the 4-byte length, the
        // type byte and "v" with its terminator come off the front and the closing zero off the back.
        byte[] wrapped = BsonWriter.Write(new BsonDocument { ["v"] = value });
        var typed = new byte[wrapped.Length - 7];
        typed[0] = wrapped[4];
        wrapped.AsSpan(7, wrapped.Length - 8).CopyTo(typed.AsSpan(1));
        return typed;
    }

    /// <summary>The 16 request id bytes of a call: the ones the caller set, or new random ones.</summary>
    internal static byte[] RequestIdOf(WriteOptions? options)
    {
        byte[]? given = options?.RequestId;
        if (given is null)
        {
            return System.Security.Cryptography.RandomNumberGenerator.GetBytes(Constants.Limit.RequestIDLen);
        }

        if (given.Length != Constants.Limit.RequestIDLen)
        {
            throw new ArgumentException(
                $"WriteOptions.RequestId is {given.Length} bytes and a request id is {Constants.Limit.RequestIDLen}. " +
                "Fix: pass the 16 bytes an UnknownOutcomeException named, or leave RequestId null.", nameof(options));
        }

        return given;
    }

    /// <summary>The client prologue of a call: no routing table, so the node routes it, and the caller's deadline.</summary>
    internal static RingPrologue PrologueOf(WriteOptions? options) => new() { DeadlineMs = options?.DeadlineMs ?? 0 };

    /// <summary>The write result of an answer.</summary>
    internal static WriteResult ResultOf(Reply reply) => new()
    {
        Outcome = reply.WriteOutcome ?? string.Empty,
        Copies = reply.CopiesConfirmed ?? 0,
        Position = reply.Position?.ToString() ?? string.Empty,
        Deduped = reply.Deduped,
        NotApplied = reply.WriteOutcome == "not_applied",
        Reason = reply.Reason ?? string.Empty,
        GuardField = reply.GuardField ?? string.Empty,
        Document = reply.Document is { Length: > 0 } document ? BsonReader.Read(document) : null,
        DocumentTruncated = reply.DocumentTruncated,
    };

    /// <summary>The one document of a read answer, or null when the answer found none.</summary>
    internal static BsonDocument? OneDocumentOf(Reply reply) =>
        reply.Found == true && reply.Elements.Count == 1 ? BsonReader.Read(reply.Elements[0]) : null;

    /// <summary>The declared fields of one kind as "name type" pairs, for a message.</summary>
    internal static string Declared(BucketHeader header, bool stores)
    {
        IEnumerable<string> names = header.Fields
            .Where(field => field.Name != "_id_" && IsStore(field.Type) == stores)
            .Select(field => string.Create(CultureInfo.InvariantCulture, $"{field.Name} {field.Type}"));
        string joined = string.Join(", ", names);
        return joined.Length == 0 ? "none" : joined;
    }

    /// <summary>Whether a declared type is one of the six stores.</summary>
    internal static bool IsStore(string type) => type.EndsWith("Store", StringComparison.Ordinal);
}

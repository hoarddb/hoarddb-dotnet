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

using System.Text;
using HoardDb.Bson;

namespace HoardDb.Wire;

/// <summary>An ERROR payload the codec will not read, with the fix in the message.</summary>
public sealed class ErrorFrameException : Exception
{
    /// <summary>Creates the refusal with the explanation <paramref name="message"/>.</summary>
    public ErrorFrameException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal with the explanation <paramref name="message"/> and its cause.</summary>
    public ErrorFrameException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The payload of an ERROR frame: the code, the server's message, the detail of the codes that define
/// one, and for a keyed write what the server said about whether it was applied.
/// </summary>
/// <remarks>
/// The canonical layout is <c>code</c>, <c>message</c>, <c>detail</c>, then <c>write_outcome</c>, and
/// an accepted payload writes back to the bytes it came from. The decode is lenient in two places a
/// newer server needs: a member it does not know is carried through unchanged, and a code it does not
/// list keeps its number and its message (as <c>UNKNOWN(n)</c>) instead of throwing. The server's text
/// is never replaced: it names the thing and the fix, and driver-spec section 1.4 forbids collapsing it.
/// </remarks>
public sealed class ErrorFrame
{
    private const string ErrorDocumentName = "ringErrorDoc";
    private const int MaxMessageBytes = 1 << 16;

    // The codes that define a detail document, and the table each is held to. A code without a line
    // here carries no detail; the server never writes one, and a second spelling would be refused.
    private static readonly Dictionary<string, string> DetailDocumentByCode = new(StringComparer.Ordinal)
    {
        ["NOT_FOUND"] = "notFoundDetailDoc",
        ["NOT_OWNER"] = "notOwnerDetailDoc",
        ["STALE_EPOCH"] = "staleEpochDetailDoc",
        ["OWNER_DOWN"] = "ownerDownDetailDoc",
        ["NO_QUORUM"] = "noQuorumDetailDoc",
        ["LEASE_LAPSED"] = "leaseLapsedDetailDoc",
        ["RF_UNSUPPORTED"] = "rfUnsupportedDetailDoc",
    };

    private static readonly DocumentSpec ErrorSpec = WirePayload.SpecOf(ErrorDocumentName);

    private static readonly string[] WriteOutcomeWords =
    [
        Constants.Word.ErrorWriteOutcome.WriteNotApplied,
        Constants.Word.ErrorWriteOutcome.WriteApplied,
        Constants.Word.ErrorWriteOutcome.WriteUnknown,
    ];

    private readonly BsonDocument payload;

    private ErrorFrame(BsonDocument payload, int? wireCode, string message, BsonDocument? detail, string? writeOutcome)
    {
        this.payload = payload;
        WireCode = wireCode;
        Message = message;
        Detail = detail;
        WriteOutcome = writeOutcome;
    }

    /// <summary>The code as the server sent it, or null when the payload omitted it.</summary>
    public int? WireCode { get; }

    /// <summary>The effective code: <see cref="Codes.Internal"/> when the payload says 0 or omits it.</summary>
    public int Code => WireCode is null or 0 ? Codes.Internal : WireCode.Value;

    /// <summary>The code's name, or <c>UNKNOWN(n)</c> for a number this driver does not list.</summary>
    public string CodeName => Codes.Describe(Code);

    /// <summary>The class of <see cref="Code"/>, which is what a caller does next.</summary>
    public ErrorClass Class => Codes.ClassOf(Code);

    /// <summary>The server's own text, verbatim: it names the thing that failed and the fix.</summary>
    public string Message { get; }

    /// <summary>The detail document of a code that defines one, or null.</summary>
    public BsonDocument? Detail { get; }

    /// <summary>The write outcome word: not_applied, applied or unknown, or null when the member is absent.</summary>
    public string? WriteOutcome { get; }

    /// <summary>Reads an ERROR payload.</summary>
    /// <exception cref="ErrorFrameException">The payload is not a canonical error; the message says which rule it broke.</exception>
    public static ErrorFrame Decode(ReadOnlySpan<byte> payload)
    {
        BsonDocument document;
        try
        {
            document = BsonReader.Read(payload);
        }
        catch (BsonProtocolException error)
        {
            throw new ErrorFrameException($"An ERROR payload is not a BSON document: {error.Message}", error);
        }

        string? problem = WirePayload.Problem(document, ErrorSpec, allowExtra: true);
        if (problem is not null)
        {
            throw new ErrorFrameException(problem);
        }

        int? wireCode = ReadCode(document);
        int code = wireCode is null or 0 ? Codes.Internal : wireCode.Value;
        BsonDocument? detail = ReadDetail(document, code);
        string? writeOutcome = ReadWriteOutcome(document);
        string message = ReadMessage(document);

        var frame = new ErrorFrame(document, wireCode, message, detail, writeOutcome);

        byte[] again = BsonWriter.Write(document);
        if (!again.AsSpan().SequenceEqual(payload))
        {
            throw new ErrorFrameException(
                "An ERROR payload does not have the canonical layout: its members are out of order (code, message, detail, then " +
                "write_outcome), one is repeated, or one is written where the wire leaves it out. Fix: write each member once, in " +
                "that order.");
        }

        return frame;
    }

    /// <summary>The payload's bytes, in the wire's member order.</summary>
    public byte[] Encode() => BsonWriter.Write(payload);

    // The code is judged as any numeric width (driver-spec section 1.4): a newer server may write an
    // int64 where today's writes an int32, and the driver reads the number, not the width.
    private static int? ReadCode(BsonDocument document)
    {
        if (!document.TryGetValue("code", out BsonValue? value))
        {
            return null;
        }

        long number = value.Type switch
        {
            BsonType.Int32 => value.AsInt32(),
            BsonType.Int64 => value.AsInt64(),
            BsonType.Double => WholeNumber(value.AsDouble()),
            _ => throw new ErrorFrameException(
                $"the code of an ERROR payload is {value.Type}, not a number. Fix: write it as an int32 (an int64 or a double is " +
                "read too), so the message reaches the caller."),
        };

        if (number is < 0 or > 0xffff)
        {
            throw new ErrorFrameException(
                $"error code {number} is outside 0 to 65535. Fix: send a code of the wire's table, such as 6 for UNAVAILABLE.");
        }

        return (int)number;
    }

    private static long WholeNumber(double number)
    {
        if (!double.IsFinite(number) || number != Math.Floor(number))
        {
            throw new ErrorFrameException(
                $"error code {number} is not a whole number. Fix: send the code as an int32.");
        }

        return (long)number;
    }

    private static string ReadMessage(BsonDocument document)
    {
        if (!document.TryGetValue("message", out BsonValue? value) || value.Type != BsonType.String)
        {
            throw new ErrorFrameException(
                "an ERROR payload needs a message string that names the thing and the fix. Fix: write \"message\" with the server's " +
                "own text.");
        }

        string message = value.AsString();
        int bytes = Encoding.UTF8.GetByteCount(message);
        if (bytes == 0)
        {
            throw new ErrorFrameException(
                "the message of an ERROR payload is empty. Fix: name the thing that failed and the fix, as the server does.");
        }

        if (bytes > MaxMessageBytes)
        {
            throw new ErrorFrameException(
                $"the error message is {bytes} bytes and at most {MaxMessageBytes} are taken. Fix: shorten it, keeping the thing " +
                "and the fix.");
        }

        return message;
    }

    private static BsonDocument? ReadDetail(BsonDocument document, int code)
    {
        if (!document.TryGetValue("detail", out BsonValue? value))
        {
            return null;
        }

        if (value.Type != BsonType.Document)
        {
            throw new ErrorFrameException(
                $"the detail of an ERROR payload is {value.Type}, not a document. Fix: write \"detail\" as a document, or leave it out.");
        }

        BsonDocument detail = value.AsDocument();
        string codeName = Codes.Describe(code);
        if (!DetailDocumentByCode.TryGetValue(codeName, out string? documentName))
        {
            if (Codes.NameOf(code) is not null)
            {
                throw new ErrorFrameException(
                    $"{codeName} has no detail shape, yet the payload carries one. Fix: send the message alone for {codeName}.");
            }

            // A code this driver does not list has a detail with no shape it knows: it is kept, not guessed.
            return detail;
        }

        DocumentSpec spec = WirePayload.SpecOf(documentName);
        string? problem = WirePayload.Problem(detail, spec, allowExtra: false);
        if (problem is not null)
        {
            throw new ErrorFrameException(problem);
        }

        return detail;
    }

    private static string? ReadWriteOutcome(BsonDocument document)
    {
        if (!document.TryGetValue("write_outcome", out BsonValue? value))
        {
            return null;
        }

        if (value.Type != BsonType.String)
        {
            throw new ErrorFrameException(
                "write_outcome is not a string. Fix: write one of not_applied, applied or unknown.");
        }

        string word = value.AsString();
        if (!WriteOutcomeWords.Contains(word, StringComparer.Ordinal))
        {
            throw new ErrorFrameException(
                $"write_outcome \"{word}\" is not one of {string.Join(", ", WriteOutcomeWords)}. Fix: send the word the server sent, " +
                "or leave the member out when the server did not say.");
        }

        return word;
    }

}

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

/// <summary>
/// How a caller should treat a refusal. The grouping is the driver's, not the wire's: it tells a
/// caller what to do next, and the exception classes of driver-spec section 5 follow from it.
/// </summary>
public enum ErrorClass
{
    /// <summary>The thing named does not exist: a document, a bucket, a database, a field.</summary>
    NotFound,

    /// <summary>The name is taken. Creating it again fails the same way, so pick another name.</summary>
    Exists,

    /// <summary>The user may not do this; the message names the grant to ask for.</summary>
    Permission,

    /// <summary>The request is wrong: a bad name, value, declaration or operand. Never retry it.</summary>
    Invalid,

    /// <summary>The answer is over a ceiling. Ask for less: a smaller page, or fewer fields.</summary>
    TooLarge,

    /// <summary>The cluster cannot answer here and now, and nothing about the request is wrong.</summary>
    Unavailable,

    /// <summary>The bucket moved to another owner. Refresh the routing and send it there.</summary>
    Moved,

    /// <summary>The client's view of the bucket declaration is stale. Refresh it and send again.</summary>
    Schema,

    /// <summary>The request lost a race: another writer won, or two views of the state disagree.</summary>
    Conflict,

    /// <summary>The cluster's own state is wrong or lagging; the node names what it saw.</summary>
    Cluster,

    /// <summary>A stored key or record is corrupt; the data must be repaired, not the request.</summary>
    Corrupt,

    /// <summary>An internal failure: a bug, or a request the server could not decode. Report it.</summary>
    Internal,

    /// <summary>A deadline passed: the write-concern wait, or the call itself.</summary>
    Timeout,

    /// <summary>A quota was exhausted; the message says which and what frees it.</summary>
    QuotaExceeded,

    /// <summary>The peer speaks a version this driver does not, at the frame or the feature level.</summary>
    UnsupportedVersion,

    /// <summary>Early (0-RTT) data was refused. Dead on this wire, and never retried as sent.</summary>
    EarlyDataRejected,

    /// <summary>The connection is not authenticated. Authenticate, then send the request once more.</summary>
    NotAuthenticated,

    /// <summary>The node is overloaded. Back off and redial; the pool is not broken.</summary>
    Overloaded,

    /// <summary>A number this driver does not list, kept with the server's own message.</summary>
    Unknown,
}

/// <summary>
/// The wire's error codes, by number and name, and the one <see cref="ErrorClass"/> each belongs to.
/// </summary>
/// <remarks>
/// <para>The 33 ring codes come from <c>ring-constants.json</c> (through <see cref="Constants.Codes"/>);
/// the transport codes 0 to 16 are the names driver-spec section 1.4 gives them. A number outside both
/// is not an error: <see cref="NameOf"/> returns null, <see cref="Describe"/> says <c>UNKNOWN(n)</c>, and
/// <see cref="ClassOf"/> is <see cref="ErrorClass.Unknown"/>, so a newer server's code keeps its number
/// and its message instead of throwing.</para>
/// <para>The class of a code is what a caller does next, so it is fixed per code and never guessed from
/// the message: a NOT_OWNER is <see cref="ErrorClass.Moved"/> whether it came from a read or a write, and
/// a UNAVAILABLE is <see cref="ErrorClass.Unavailable"/> whatever the detail says.</para>
/// </remarks>
public static class Codes
{
    /// <summary>The transport's INTERNAL code, which an absent or zero code becomes (driver-spec
    /// section 1.4): an ERROR frame is never success.</summary>
    public const int Internal = 5;

    // The transport codes of driver-spec section 1.4, which ring-constants.json does not list. They are
    // written here because the vector file is the ring registry, not the whole wire.
    private static readonly (int Value, string Name)[] TransportNames =
    [
        (0, "OK"),
        (1, "NOT_FOUND"),
        (2, "ALREADY_EXISTS"),
        (3, "PERMISSION_DENIED"),
        (4, "INVALID_ARGUMENT"),
        (5, "INTERNAL"),
        (6, "UNAVAILABLE"),
        (7, "TIMEOUT"),
        (8, "CONFLICT"),
        (9, "QUOTA_EXCEEDED"),
        (10, "UNSUPPORTED_VERSION"),
        (11, "EARLY_DATA_REJECTED"),
        (12, "NOT_AUTHENTICATED"),
        (13, "OVERLOADED"),
        (14, "RESULT_TOO_LARGE"),
        (15, "DUPLICATE_KEY"),
        (16, "FIELD_TYPE"),
    ];

    private static readonly Dictionary<int, string> NamesByValue = BuildNames();

    private static readonly Dictionary<int, ErrorClass> ClassByValue = new()
    {
        [0] = ErrorClass.Internal,
        [1] = ErrorClass.NotFound,
        [2] = ErrorClass.Exists,
        [3] = ErrorClass.Permission,
        [4] = ErrorClass.Invalid,
        [5] = ErrorClass.Internal,
        [6] = ErrorClass.Unavailable,
        [7] = ErrorClass.Timeout,
        [8] = ErrorClass.Conflict,
        [9] = ErrorClass.QuotaExceeded,
        [10] = ErrorClass.UnsupportedVersion,
        [11] = ErrorClass.EarlyDataRejected,
        [12] = ErrorClass.NotAuthenticated,
        [13] = ErrorClass.Overloaded,
        [14] = ErrorClass.TooLarge,
        [15] = ErrorClass.Exists,
        [16] = ErrorClass.Invalid,
        [18] = ErrorClass.Exists,
        [19] = ErrorClass.Moved,
        [20] = ErrorClass.Moved,
        [21] = ErrorClass.Unavailable,
        [22] = ErrorClass.Unavailable,
        [23] = ErrorClass.Invalid,
        [24] = ErrorClass.Unavailable,
        [25] = ErrorClass.Cluster,
        [26] = ErrorClass.Cluster,
        [27] = ErrorClass.Cluster,
        [28] = ErrorClass.Conflict,
        [29] = ErrorClass.Conflict,
        [30] = ErrorClass.Cluster,
        [31] = ErrorClass.Cluster,
        [32] = ErrorClass.Schema,
        [33] = ErrorClass.Unavailable,
        [34] = ErrorClass.Unavailable,
        [35] = ErrorClass.Exists,
        [36] = ErrorClass.Invalid,
        [37] = ErrorClass.Conflict,
        [38] = ErrorClass.Conflict,
        [39] = ErrorClass.Conflict,
        [40] = ErrorClass.Unavailable,
        [41] = ErrorClass.Corrupt,
        [42] = ErrorClass.Conflict,
        [43] = ErrorClass.Exists,
        [44] = ErrorClass.Unavailable,
    };

    /// <summary>The codes <c>ring-constants.json</c> registers, in the file's order.</summary>
    public static IReadOnlyList<CodeSpec> Registered => Constants.Codes;

    /// <summary>The registered name of <paramref name="code"/>, or null for a number this driver does
    /// not list.</summary>
    public static string? NameOf(int code) => NamesByValue.TryGetValue(code, out string? name) ? name : null;

    /// <summary>The name to print for <paramref name="code"/>: its registered name, or
    /// <c>UNKNOWN(n)</c>.</summary>
    public static string Describe(int code) => NameOf(code) ?? $"UNKNOWN({code})";

    /// <summary>The class of <paramref name="code"/>; <see cref="ErrorClass.Unknown"/> for a number
    /// this driver does not list.</summary>
    public static ErrorClass ClassOf(int code) => ClassByValue.TryGetValue(code, out ErrorClass errorClass) ? errorClass : ErrorClass.Unknown;

    /// <summary>Whether <c>ring-constants.json</c> registers <paramref name="code"/>.</summary>
    public static bool IsRegistered(int code) => Constants.Codes.Any(spec => spec.Value == code);

    private static Dictionary<int, string> BuildNames()
    {
        var names = new Dictionary<int, string>(TransportNames.Length + Constants.Codes.Count);
        foreach (CodeSpec spec in Constants.Codes)
        {
            names[spec.Value] = spec.Name;
        }

        // The registry names a code wherever it lists one; the transport table fills in the rest.
        foreach ((int value, string name) in TransportNames)
        {
            names.TryAdd(value, name);
        }

        return names;
    }
}

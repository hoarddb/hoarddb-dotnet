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

using System.IO.Hashing;
using System.Text;

namespace HoardDb.Ring;

/// <summary>The placement key of a document and the ring slot it lives in.</summary>
/// <remarks>
/// A wrong slot reads and writes the wrong owner with no error, so the hash is the published
/// xxHash64 with seed 0, and the 64 placements of <c>ring-routing.json</c> hold it to the server.
/// </remarks>
public static class Slot
{
    /// <summary>The number of slots in a ring table.</summary>
    public const int Count = 8192;

    // The hash is 64 bits and 8192 slots take 13 of them: the top 13.
    private const int Shift = 51;

    /// <summary>The slot of a document: the top 13 bits of the xxHash64 of its placement key.</summary>
    public static int Of(string database, string bucket, ReadOnlySpan<byte> encodedId)
    {
        byte[] placementKey = PlacementKey(database, bucket, encodedId);
        return (int)(XxHash64.HashToUInt64(placementKey, 0) >> Shift);
    }

    /// <summary>
    /// The placement key: the database name and the bucket name, each behind a uvarint length, then the
    /// encoded id. The lengths keep ("ab", "c") and ("a", "bc") apart, as the server's own key does.
    /// </summary>
    public static byte[] PlacementKey(string database, string bucket, ReadOnlySpan<byte> encodedId)
    {
        byte[] databaseBytes = Encoding.UTF8.GetBytes(database);
        byte[] bucketBytes = Encoding.UTF8.GetBytes(bucket);
        using var key = new MemoryStream();
        WriteUvarint(key, databaseBytes.Length);
        key.Write(databaseBytes);
        WriteUvarint(key, bucketBytes.Length);
        key.Write(bucketBytes);
        key.Write(encodedId);
        return key.ToArray();
    }

    private static void WriteUvarint(Stream destination, int value)
    {
        uint remaining = (uint)value;
        while (remaining >= 0x80)
        {
            destination.WriteByte((byte)(remaining | 0x80));
            remaining >>= 7;
        }

        destination.WriteByte((byte)remaining);
    }
}

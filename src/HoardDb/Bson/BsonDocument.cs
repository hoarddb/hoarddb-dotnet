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

using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace HoardDb.Bson;

/// <summary>A BSON document: an ordered map of field name to <see cref="BsonValue"/>.</summary>
/// <remarks>
/// The first insertion of a field fixes its position; assigning an existing field replaces the value
/// and leaves the position alone, which is what a map means and is also the order the bytes carry.
/// </remarks>
public sealed class BsonDocument : IEnumerable<KeyValuePair<string, BsonValue>>
{
    private readonly List<KeyValuePair<string, BsonValue>> entries = [];
    private readonly Dictionary<string, int> positions = new(StringComparer.Ordinal);

    /// <summary>The value of the field <paramref name="key"/>; assigning adds the field or replaces it.</summary>
    /// <exception cref="ArgumentNullException">The key or the value is null.</exception>
    /// <exception cref="KeyNotFoundException">Reading a field this document does not have.</exception>
    public BsonValue this[string key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            if (positions.TryGetValue(key, out int position))
            {
                return entries[position].Value;
            }

            throw new KeyNotFoundException(
                $"The document has no field \"{key}\". Fix: check ContainsKey first, or read the field with TryGetValue when it may be absent.");
        }

        set
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            if (positions.TryGetValue(key, out int position))
            {
                entries[position] = new KeyValuePair<string, BsonValue>(key, value);
                return;
            }

            positions.Add(key, entries.Count);
            entries.Add(new KeyValuePair<string, BsonValue>(key, value));
        }
    }

    /// <summary>How many fields the document has.</summary>
    public int Count => entries.Count;

    /// <summary>Adds the field <paramref name="key"/> holding <paramref name="value"/>.</summary>
    /// <exception cref="ArgumentException">The document already has that field.</exception>
    public void Add(string key, BsonValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (positions.ContainsKey(key))
        {
            throw new ArgumentException(
                $"The document already has the field \"{key}\". Fix: use the indexer, document[\"{key}\"] = value, which replaces it.",
                nameof(key));
        }

        positions.Add(key, entries.Count);
        entries.Add(new KeyValuePair<string, BsonValue>(key, value));
    }

    /// <summary>Whether the document has the field <paramref name="key"/>.</summary>
    public bool ContainsKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return positions.ContainsKey(key);
    }

    /// <summary>Reads the field <paramref name="key"/> into <paramref name="value"/>; false when it is absent.</summary>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out BsonValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (positions.TryGetValue(key, out int position))
        {
            value = entries[position].Value;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>The fields in insertion order.</summary>
    public IEnumerator<KeyValuePair<string, BsonValue>> GetEnumerator() => entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

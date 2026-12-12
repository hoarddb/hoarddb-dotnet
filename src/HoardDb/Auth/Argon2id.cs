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

using System.Runtime.CompilerServices;
using Konscious.Security.Cryptography;

[assembly: InternalsVisibleTo("HoardDb.Conformance")]

namespace HoardDb.Auth;

/// <summary>
/// The one place the driver calls an Argon2id implementation, so a replacement touches one file
/// (dependency table, spec section 3). Every row of <c>scram-argon2id.json</c> and RFC 9106's
/// vector police it.
/// </summary>
internal static class Argon2id
{
    /// <summary>Derives <paramref name="length"/> bytes of Argon2id (version 0x13) output.</summary>
    /// <remarks>
    /// <paramref name="secret"/> and <paramref name="associatedData"/> are not used by the login;
    /// they exist because RFC 9106's vector sets both, and a derivation that ignored them would
    /// pass the login rows while being a different function.
    /// </remarks>
    internal static byte[] Derive(
        byte[] password, byte[] salt, int iterations, int memoryKib, int parallelism, int length,
        byte[]? secret = null, byte[]? associatedData = null)
    {
        using var argon2 = new Konscious.Security.Cryptography.Argon2id(password)
        {
            Salt = salt,
            Iterations = iterations,
            MemorySize = memoryKib,
            DegreeOfParallelism = parallelism,
            KnownSecret = secret,
            AssociatedData = associatedData,
        };
        return argon2.GetBytes(length);
    }
}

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

using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb.Auth;

/// <summary>The opcodes of the login exchange (handbook auth.md section 1).</summary>
internal static class AuthOpcode
{
    internal const int Auth = 0x01;
    internal const int AuthOk = 0x02;
    internal const int AuthFail = 0x03;
    internal const int AuthChallenge = 0x05;
    internal const int AuthProof = 0x06;
    internal const int Error = 0xA2;
}

/// <summary>One frame out, one frame in, on a connection whose reader has not started.</summary>
internal interface IFrameExchange
{
    /// <summary>Sends <paramref name="request"/> as <paramref name="opcode"/> and returns the frame that answers it.</summary>
    Task<Frame> DoAsync(int opcode, BsonDocument request, CancellationToken cancellation);
}

/// <summary>What the server told a connection at login.</summary>
internal sealed record LoginInfo(string ServerVersion, long ProtocolVersion, IReadOnlyList<string> Capabilities, int PasswordMinLength);

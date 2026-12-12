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

using System.Security.Cryptography;
using System.Text;
using HoardDb.Auth;
using HoardDb.Bson;
using HoardDb.Wire;

namespace HoardDb.Tests;

/// <summary>
/// The server's side of one account's login, written from the handbook's grammar and not from the driver's code,
/// so the driver is checked against a second reading of the exchange. The derivation is a cheap stand-in the
/// test hands to both sides (the real Argon2id is policed by the conformance vectors and by the live test).
/// </summary>
internal sealed class ScramPeer
{
    private const int MaxLengthOfNonce = 24;
    private readonly Random random = new(7);
    private string clientBare = string.Empty;
    private string serverFirst = string.Empty;
    private string combinedNonce = string.Empty;

    /// <summary>Creates the account <paramref name="user"/> with <paramref name="password"/> and a fixed salt.</summary>
    public ScramPeer(string user = "admin", string password = "correct horse battery", byte seed = 1)
    {
        User = user;
        Password = password;
        Salt = Enumerable.Range(0, 16).Select(index => (byte)(index + seed)).ToArray();
        Keys = CheapKeys(Encoding.UTF8.GetBytes(password), Salt, Parameters);
    }

    /// <summary>The account name.</summary>
    public string User { get; }

    /// <summary>The account's password.</summary>
    public string Password { get; }

    /// <summary>The account's salt.</summary>
    public byte[] Salt { get; }

    /// <summary>The Argon2id work factors the server asks for, at the bottom of the accepted window.</summary>
    public ScramParameters Parameters { get; set; } = new(3, 65536, 4);

    /// <summary>The keys of the account.</summary>
    public ScramKeys Keys { get; }

    /// <summary>The derivation both sides use in a test: SHA-256 over the password and the salt.</summary>
    public static ScramKeys CheapKeys(byte[] password, byte[] salt, ScramParameters parameters) =>
        Scram.KeysFromSaltedPassword(SHA256.HashData([.. password, .. salt]));

    /// <summary>The server-first message answering <paramref name="auth"/>; the frame that carries it as AUTH_CHALLENGE.</summary>
    public Frame Challenge(Frame auth, string? replaceSalt = null)
    {
        BsonDocument request = BsonReader.Read(auth.Payload);
        string clientFirst = request["message"].AsString();
        string bare = clientFirst["n,,".Length..];
        string clientNonce = bare[(bare.IndexOf(",r=", StringComparison.Ordinal) + 3)..];
        byte[] serverNonceBytes = new byte[MaxLengthOfNonce];
        random.NextBytes(serverNonceBytes);
        combinedNonce = clientNonce + Convert.ToBase64String(serverNonceBytes);
        clientBare = bare;
        string salt = replaceSalt ?? Convert.ToBase64String(Salt);
        serverFirst = $"r={combinedNonce},s={salt},i={Parameters.Iterations},k={Parameters.MemoryKib},l={Parameters.Parallelism}";
        return Reply(auth, AuthOpcode.AuthChallenge, new BsonDocument { ["message"] = serverFirst });
    }

    /// <summary>Whether the client-final of <paramref name="proof"/> proves knowledge of the password.</summary>
    public bool ProofChecks(Frame proof)
    {
        string clientFinal = BsonReader.Read(proof.Payload)["message"].AsString();
        string[] parts = clientFinal.Split(',');
        if (parts.Length != 3 || parts[0] != "c=biws" || parts[1] != $"r={combinedNonce}" || !parts[2].StartsWith("p=", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] sent = Convert.FromBase64String(parts[2][2..]);
        byte[] clientKey = Scram.Xor(sent, HMACSHA256.HashData(Keys.StoredKey, Encoding.UTF8.GetBytes(AuthMessage())));
        return SHA256.HashData(clientKey).AsSpan().SequenceEqual(Keys.StoredKey);
    }

    /// <summary>The AUTH_OK frame for <paramref name="proof"/>, with the server signature a real node computes unless a test spoils it.</summary>
    public Frame Accept(Frame proof, bool omitServerFinal = false, bool wrongServerFinal = false, bool success = true)
    {
        string signature = Convert.ToBase64String(Scram.ServerSignature(Keys.ServerKey, AuthMessage()));
        if (wrongServerFinal)
        {
            signature = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes("not the signature")));
        }

        var body = new BsonDocument
        {
            ["success"] = success,
            ["message"] = success ? "ok" : "the account is locked",
            ["protocol_version"] = 1L,
            ["server_version"] = "test-1.2",
            ["capabilities"] = BsonValue.FromArray([BsonValue.FromString("alpha"), BsonValue.FromString("beta")]),
            ["password_min_length"] = 12,
        };
        if (!omitServerFinal)
        {
            body["server_final"] = "v=" + signature;
        }

        return Reply(proof, AuthOpcode.AuthOk, body);
    }

    /// <summary>An AUTH_FAIL frame answering <paramref name="request"/> with <paramref name="reason"/> and <paramref name="message"/>.</summary>
    public static Frame Fail(Frame request, int reason, string message = "invalid username or password") =>
        Reply(request, AuthOpcode.AuthFail, new BsonDocument { ["reason"] = reason, ["message"] = message });

    /// <summary>An AUTH_FAIL frame with no payload, as an older server sends it.</summary>
    public static Frame EmptyFail(Frame request) => new(AuthOpcode.AuthFail, request.RequestId, []);

    /// <summary>A frame that answers <paramref name="request"/> under its request id.</summary>
    public static Frame Reply(Frame request, int opcode, BsonDocument body) =>
        new(opcode, request.RequestId, BsonWriter.Write(body));

    private string AuthMessage() => Scram.AuthMessage(clientBare, serverFirst, combinedNonce);
}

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
using System.Text.Json;
using HoardDb.Auth;
using Xunit;

namespace HoardDb.Conformance;

/// <summary>
/// The login arithmetic against known answers: RFC 9106's Argon2id vector, RFC 7677's SCRAM
/// vector, and the exchange and window rows of <c>driver-vectors/scram-argon2id.json</c>.
/// </summary>
public class ScramVectors
{
    private const string VectorFile = "driver-vectors/scram-argon2id.json";

    private static byte[] Repeat(byte value, int count) => Enumerable.Repeat(value, count).ToArray();

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static string Field(JsonElement row, string name) => row.GetProperty(name).GetString()!;

    private static byte[] HexField(JsonElement row, string name) => Hex.ToBytes(Field(row, name));

    private static byte[] Base64Field(JsonElement row, string name) => Convert.FromBase64String(Field(row, name));

    private static ScramParameters ParametersOf(JsonElement row) => new(
        row.GetProperty("iterations").GetInt32(),
        row.GetProperty("memory_kib").GetInt32(),
        row.GetProperty("parallelism").GetInt32());

    // RFC 9106 section 5.3: Argon2id, 32-byte password of 0x01, 16-byte salt of 0x02, 8-byte secret
    // of 0x03, 12-byte associated data of 0x04, 3 passes, 32 KiB, 4 lanes, 32-byte tag.
    [Fact]
    public void Rfc9106Argon2idVector()
    {
        byte[] tag = Argon2id.Derive(
            Repeat(1, 32), Repeat(2, 16), iterations: 3, memoryKib: 32, parallelism: 4, length: 32,
            secret: Repeat(3, 8), associatedData: Repeat(4, 12));

        Assert.Equal("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659", Hex.FromBytes(tag));
    }

    // RFC 7677 section 3: PBKDF2-SHA-256 stands in for Argon2id; this checks the proof arithmetic.
    [Fact]
    public void Rfc7677Arithmetic()
    {
        using JsonDocument file = Testdata.Load(VectorFile);
        JsonElement vector = file.RootElement.GetProperty("rfc7677");
        byte[] saltedPassword = Rfc2898DeriveBytes.Pbkdf2(
            Utf8(Field(vector, "password")), Base64Field(vector, "salt"),
            vector.GetProperty("pbkdf2_iterations").GetInt32(), HashAlgorithmName.SHA256, 32);
        ScramKeys keys = Scram.KeysFromSaltedPassword(saltedPassword);
        string authMessage = Field(vector, "auth_message");
        byte[] proof = Scram.ClientProof(keys.ClientKey, keys.StoredKey, authMessage);
        byte[] signature = Scram.ServerSignature(keys.ServerKey, authMessage);

        Assert.Equal(Field(vector, "salted_password"), Hex.FromBytes(keys.SaltedPassword));
        Assert.Equal(Field(vector, "client_key"), Hex.FromBytes(keys.ClientKey));
        Assert.Equal(Field(vector, "stored_key"), Hex.FromBytes(keys.StoredKey));
        Assert.Equal(Field(vector, "server_key"), Hex.FromBytes(keys.ServerKey));
        Assert.Equal(Field(vector, "client_proof"), Convert.ToBase64String(proof));
        Assert.Equal(Field(vector, "server_signature"), Convert.ToBase64String(signature));
        Assert.Equal(Field(vector, "client_final"), Scram.ClientFinal(
            "rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0", proof));
        Assert.Equal("v=" + Field(vector, "server_signature"), Field(vector, "server_final"));
        Assert.True(Scram.CheckServerFinal(Field(vector, "server_final"), keys.ServerKey, authMessage));
    }

    public static TheoryData<int> ExchangeIndexes() => new() { 0, 1, 2 };

    [Theory]
    [MemberData(nameof(ExchangeIndexes))]
    public void ExchangeRowsMatch(int index)
    {
        using JsonDocument file = Testdata.Load(VectorFile);
        JsonElement exchange = file.RootElement.GetProperty("exchanges")[index];
        JsonElement labels = file.RootElement.GetProperty("labels");
        string user = Field(exchange, "username");
        string clientNonce = Field(exchange, "client_nonce");
        byte[] salt = Base64Field(exchange, "salt");

        Assert.Equal(Field(exchange, "client_first"), Scram.ClientFirst(user, clientNonce));

        ServerFirst serverFirst = Scram.ParseServerFirst(Field(exchange, "server_first"), clientNonce);
        Assert.Equal(clientNonce + Field(exchange, "server_nonce"), serverFirst.CombinedNonce);
        Assert.Equal(salt, serverFirst.Salt);
        Assert.Equal(ParametersOf(exchange), serverFirst.Parameters);

        string bare = Scram.ClientFirstBare(user, clientNonce);
        string authMessage = Scram.AuthMessage(bare, Field(exchange, "server_first"), serverFirst.CombinedNonce);
        Assert.Equal(Field(exchange, "auth_message"), authMessage);

        ScramKeys keys = Scram.Derive(Utf8(Field(exchange, "password")), serverFirst.Salt, serverFirst.Parameters);
        Assert.Equal(Field(exchange, "salted_password"), Hex.FromBytes(keys.SaltedPassword));
        Assert.Equal(Field(exchange, "client_key"), Hex.FromBytes(keys.ClientKey));
        Assert.Equal(Field(exchange, "stored_key"), Hex.FromBytes(keys.StoredKey));
        Assert.Equal(Field(exchange, "server_key"), Hex.FromBytes(keys.ServerKey));

        byte[] proof = Scram.ClientProof(keys.ClientKey, keys.StoredKey, authMessage);
        Assert.Equal(Field(exchange, "client_proof"), Convert.ToBase64String(proof));
        Assert.Equal(Field(exchange, "client_final"), Scram.ClientFinal(serverFirst.CombinedNonce, proof));
        Assert.Equal(Field(exchange, "server_signature"),
            Convert.ToBase64String(Scram.ServerSignature(keys.ServerKey, authMessage)));
        Assert.True(Scram.CheckServerFinal(Field(exchange, "server_final"), keys.ServerKey, authMessage));

        byte[] pepperKey = HexField(exchange, "pepper_key");
        byte[] maskNonce = HexField(exchange, "mask_nonce");
        byte[] maskStored = Scram.Mask(Field(labels, "mask_stored_key"), pepperKey, maskNonce, salt);
        byte[] maskServer = Scram.Mask(Field(labels, "mask_server_key"), pepperKey, maskNonce, salt);
        Assert.Equal(Field(exchange, "mask_stored_key"), Hex.FromBytes(maskStored));
        Assert.Equal(Field(exchange, "mask_server_key"), Hex.FromBytes(maskServer));
        Assert.Equal(Field(exchange, "masked_stored_key"), Hex.FromBytes(Scram.Xor(keys.StoredKey, maskStored)));
        Assert.Equal(Field(exchange, "masked_server_key"), Hex.FromBytes(Scram.Xor(keys.ServerKey, maskServer)));
    }

    public static TheoryData<int> WindowIndexes()
    {
        using JsonDocument file = Testdata.Load(VectorFile);
        TheoryData<int> indexes = new();
        for (int index = 0; index < file.RootElement.GetProperty("window").GetArrayLength(); index++)
        {
            indexes.Add(index);
        }

        return indexes;
    }

    [Theory]
    [MemberData(nameof(WindowIndexes))]
    public void WindowRowsAreAcceptedOrRefused(int index)
    {
        using JsonDocument file = Testdata.Load(VectorFile);
        JsonElement row = file.RootElement.GetProperty("window")[index];
        string? violation = Scram.WindowViolation(ParametersOf(row), row.GetProperty("salt_len").GetInt32());

        Assert.Equal(row.GetProperty("accepted").GetBoolean(), violation is null);
        if (violation is not null)
        {
            Assert.Contains("accepts", violation);
        }
    }

    [Fact]
    public void WindowHasTwelveRows()
    {
        using JsonDocument file = Testdata.Load(VectorFile);
        Assert.Equal(12, file.RootElement.GetProperty("window").GetArrayLength());
        Assert.Equal(3, file.RootElement.GetProperty("exchanges").GetArrayLength());
    }

    private const string ClientNonce = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYX";
    private const string ServerNonce = "ICEiIyQlJicoKSorLC0uLzAxMjM0NTY3";
    private const string Salt = "AQIDBAUGBwgJCgsMDQ4PEA==";

    private static string ServerFirstText(
        string nonce = ClientNonce + ServerNonce, string salt = Salt, string tail = ",i=3,k=65536,l=4") =>
        $"r={nonce},s={salt}{tail}";

    [Fact]
    public void ServerFirstThatIsWellFormedIsAccepted()
    {
        ServerFirst parsed = Scram.ParseServerFirst(ServerFirstText(), ClientNonce);
        Assert.Equal(ClientNonce + ServerNonce, parsed.CombinedNonce);
    }

    public static TheoryData<string, string> RefusedServerFirsts() => new()
    {
        { "a nonce that does not start with ours", ServerFirstText(nonce: "BBECAwQFBgcICQoLDA0ODxAREhMUFRYX" + ServerNonce) },
        { "no server nonce", ServerFirstText(nonce: ClientNonce) },
        { "a server nonce one character short", ServerFirstText(nonce: ClientNonce + ServerNonce[..23]) },
        { "attributes out of order", $"s={Salt},r={ClientNonce + ServerNonce},i=3,k=65536,l=4" },
        { "an extension attribute", ServerFirstText(tail: ",i=3,k=65536,l=4,x=1") },
        { "a missing lanes attribute", ServerFirstText(tail: ",i=3,k=65536") },
        { "a non-canonical salt", ServerFirstText(salt: "AQIDBAUGBwgJCgsMDQ4PEB==") },
        { "a salt of 15 bytes", ServerFirstText(salt: Convert.ToBase64String(new byte[15])) },
        { "memory under the window", ServerFirstText(tail: ",i=3,k=65535,l=4") },
        { "memory of one gibibyte", ServerFirstText(tail: ",i=3,k=1048576,l=4") },
        { "two passes", ServerFirstText(tail: ",i=2,k=65536,l=4") },
        { "no lanes", ServerFirstText(tail: ",i=3,k=65536,l=0") },
        { "a signed pass count", ServerFirstText(tail: ",i=+3,k=65536,l=4") },
        { "a pass count that is not a number", ServerFirstText(tail: ",i=three,k=65536,l=4") },
    };

    [Theory]
    [MemberData(nameof(RefusedServerFirsts))]
    public void ServerFirstThatBreaksARuleIsRefusedBeforeDeriving(string reason, string serverFirst)
    {
        Assert.Throws<InvalidDataException>(() => Scram.ParseServerFirst(serverFirst, ClientNonce));
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void SaslNameEscapesCommaAndEqualsInUpperCaseHex()
    {
        Assert.Equal("ops=2Cteam=3Dblue", Scram.SaslName("ops,team=blue"));
        Assert.Equal("ada", Scram.SaslName("ada"));
    }

    [Fact]
    public void ServerFinalThatDoesNotCheckIsRefused()
    {
        ScramKeys keys = Scram.KeysFromSaltedPassword(Repeat(7, 32));
        string authMessage = "n=ada,r=x,r=xy,s=AA==,i=3,k=65536,l=4,c=biws,r=xy";
        string good = "v=" + Convert.ToBase64String(Scram.ServerSignature(keys.ServerKey, authMessage));

        Assert.True(Scram.CheckServerFinal(good, keys.ServerKey, authMessage));
        Assert.False(Scram.CheckServerFinal("v=" + Convert.ToBase64String(new byte[32]), keys.ServerKey, authMessage));
        Assert.False(Scram.CheckServerFinal(good[2..], keys.ServerKey, authMessage));
        Assert.False(Scram.CheckServerFinal("v=not base64", keys.ServerKey, authMessage));
        Assert.False(Scram.CheckServerFinal("e=invalid-proof", keys.ServerKey, authMessage));
    }
}

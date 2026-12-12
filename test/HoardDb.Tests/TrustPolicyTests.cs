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
using HoardDb.Trust;
using Xunit;

namespace HoardDb.Tests;

/// <summary>The trust rules of <c>HoardDbOptions</c>: a pin decides first, KnownServers overrides Insecure, nothing set is refused.</summary>
public sealed class TrustPolicyTests : IDisposable
{
    private const string Address = "node.example:7433";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("hoarddb-trust-");
    private readonly byte[] serverKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] otherKey = RandomNumberGenerator.GetBytes(32);

    public void Dispose() => directory.Delete(recursive: true);

    private HoardDbOptions Options() => new() { Address = Address, User = "admin", Password = "secret" };

    private string KnownServersFile(byte[]? recorded)
    {
        string path = Path.Combine(directory.FullName, "known_servers");
        if (recorded is not null)
        {
            KnownServers.Open(path).Trust(Address, recorded);
        }

        return path;
    }

    [Fact]
    public void NothingSetIsRefusedNamingTheThreeOptions()
    {
        TrustException refusal = Assert.Throws<TrustException>(() => TrustPolicy.From(Options()));
        Assert.Equal(TrustFailure.NoPolicy, refusal.Failure);
        Assert.Equal(
            $"No trust option set for {Address}. Set Fingerprint to the key the server printed at start, or KnownServers, or Insecure for a local node.",
            refusal.Message);
    }

    [Fact]
    public void APinThatMatchesAcceptsTheKey()
    {
        HoardDbOptions options = Options();
        options.Fingerprint = Fingerprint.Of(serverKey);
        TrustPolicy.From(options).VerifyKey(Address, serverKey);
    }

    [Fact]
    public void APinThatMissesIsRefusedAndNamesThePinAndThePresentedKey()
    {
        HoardDbOptions options = Options();
        options.Fingerprint = Fingerprint.Of(serverKey);

        TrustException refusal = Assert.Throws<TrustException>(() => TrustPolicy.From(options).VerifyKey(Address, otherKey));
        Assert.Equal(TrustFailure.PinMismatch, refusal.Failure);
        Assert.Equal(Fingerprint.Of(otherKey), refusal.PresentedFingerprint);
        Assert.Contains(Fingerprint.Of(otherKey) + " but " + Fingerprint.Of(serverKey) + " is pinned", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("replace the pin", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralPinsAcceptAnyOfThemAndAMissNamesEveryOne()
    {
        byte[] third = RandomNumberGenerator.GetBytes(32);
        HoardDbOptions options = Options();
        options.Fingerprint = Fingerprint.Of(serverKey);
        options.Fingerprints.Add(Fingerprint.Of(third));
        TrustPolicy policy = TrustPolicy.From(options);

        policy.VerifyKey(Address, third);
        TrustException refusal = Assert.Throws<TrustException>(() => policy.VerifyKey(Address, otherKey));
        Assert.Contains("none of the 2 pinned fingerprints is it", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(Fingerprint.Of(serverKey), refusal.Message, StringComparison.Ordinal);
        Assert.Contains(Fingerprint.Of(third), refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APinDecidesBeforeKnownServersAndInsecure()
    {
        HoardDbOptions options = Options();
        options.Fingerprint = Fingerprint.Of(serverKey);
        options.KnownServers = KnownServersFile(otherKey);
        options.Insecure = true;
        TrustPolicy policy = TrustPolicy.From(options);

        policy.VerifyKey(Address, serverKey);
        Assert.Equal(TrustFailure.PinMismatch, Assert.Throws<TrustException>(() => policy.VerifyKey(Address, otherKey)).Failure);
    }

    [Fact]
    public void KnownServersOverridesInsecure()
    {
        HoardDbOptions options = Options();
        options.Insecure = true;
        options.KnownServers = KnownServersFile(serverKey);
        TrustPolicy policy = TrustPolicy.From(options);

        policy.VerifyKey(Address, serverKey);
        TrustException changed = Assert.Throws<TrustException>(() => policy.VerifyKey(Address, otherKey));
        Assert.Equal(TrustFailure.KeyChanged, changed.Failure);
        Assert.Contains(Fingerprint.Of(serverKey) + " is recorded in " + options.KnownServers, changed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AServerTheFileDoesNotRecordIsRefusedAndTheFileIsNeverWritten()
    {
        HoardDbOptions options = Options();
        options.Insecure = true;
        options.KnownServers = KnownServersFile(null);

        TrustException refusal = Assert.Throws<TrustException>(() => TrustPolicy.From(options).VerifyKey(Address, serverKey));
        Assert.Equal(TrustFailure.UnknownServer, refusal.Failure);
        Assert.Contains("set Fingerprint to it", refusal.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(options.KnownServers));
    }

    [Fact]
    public void InsecureAloneAcceptsAnyKey()
    {
        HoardDbOptions options = Options();
        options.Insecure = true;
        TrustPolicy policy = TrustPolicy.From(options);

        policy.VerifyKey(Address, serverKey);
        policy.VerifyKey(Address, otherKey);
    }

    [Fact]
    public void AMalformedPinNamesTheOptionItCameFrom()
    {
        HoardDbOptions options = Options();
        options.Fingerprint = Fingerprint.Of(serverKey);
        options.Fingerprints.Add("SHA256:abc");

        ArgumentException refusal = Assert.Throws<ArgumentException>(() => TrustPolicy.From(options));
        Assert.Contains("Fingerprints[0]", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("SHA256:<64 hex characters>", refusal.Message, StringComparison.Ordinal);
    }
}

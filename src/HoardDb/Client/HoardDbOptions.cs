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

namespace HoardDb;

/// <summary>
/// What a caller sets to connect: where the node is, who to log in as, and which server key to trust.
/// The trust rules: a pin (<see cref="Fingerprint"/> or
/// <see cref="Fingerprints"/>) decides first; with no pin, <see cref="KnownServers"/> decides and
/// overrides <see cref="Insecure"/>; with neither, <see cref="Insecure"/> accepts any key. A connection
/// with none of the three is refused before anything is dialled.
/// </summary>
public sealed class HoardDbOptions
{
    /// <summary>The node to dial, <c>host:port</c>. The port defaults to 7433 when the address has none.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>The account to log in as. Leave it empty when <see cref="Login"/> is set.</summary>
    public string User { get; set; } = string.Empty;

    /// <summary>The account's password. The driver derives from it once and wipes its own copy; leave it empty when <see cref="Login"/> is set.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>A <see cref="HoardDb.Login"/> shared between clients, so a process derives once. Set it alone, without <see cref="User"/> and <see cref="Password"/>.</summary>
    public Login? Login { get; set; }

    /// <summary>The key the server printed at start-up (<c>SHA256:</c> and 64 hex characters). A pin is final: no prompt, no re-trust.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>More keys the server may present; with <see cref="Fingerprint"/>, the server must present one of them all.</summary>
    public IList<string> Fingerprints { get; set; } = new List<string>();

    /// <summary>The path of a known-servers file that records the key of each trusted node. A node the file does not record is refused and the file is never written.</summary>
    public string KnownServers { get; set; } = string.Empty;

    /// <summary>Accept any server key. For a node you started yourself on this machine; it is written to stderr once per client.</summary>
    public bool Insecure { get; set; }

    /// <summary>How long a connect and its login may take. Default 10 seconds.</summary>
    public TimeSpan DialTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a call waits for its answer. Default 30 seconds.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The login every dial of a client uses: <see cref="Login"/>, or one made from <see cref="User"/> and
    /// <see cref="Password"/>. The two forms are not mixed, so a caller never wonders which password won.
    /// </summary>
    /// <exception cref="ArgumentException">Both a Login and a password are set, or the user differs from the Login's.</exception>
    internal Login ResolveLogin()
    {
        if (Login is not null && Password.Length > 0)
        {
            throw new ArgumentException(
                "HoardDbOptions.Login and HoardDbOptions.Password are both set, and a Login carries its own password. " +
                "Fix: set Login alone to share one Login across clients, or User and Password alone for a client that logs in by itself.");
        }

        if (Login is not null && User.Length > 0 && User != Login.User)
        {
            throw new ArgumentException(
                $"HoardDbOptions.User is \"{User}\" and HoardDbOptions.Login logs in as \"{Login.User}\". Fix: leave User empty when you set Login.");
        }

        Login ??= new Login(User, Password);
        Password = string.Empty;
        return Login;
    }
}

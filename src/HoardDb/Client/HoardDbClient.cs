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
/// A connected client: it holds one connection to each node of the cluster it has used and the header of
/// each bucket it has named. Share one client across your workers; it is safe to call from many tasks.
/// </summary>
public sealed class HoardDbClient : IAsyncDisposable
{
    private readonly RingRouter router;
    private readonly BucketCatalog catalog;

    private HoardDbClient(RingRouter router, BucketCatalog catalog)
    {
        this.router = router;
        this.catalog = catalog;
    }

    /// <summary>Connects to the cluster the node of <paramref name="options"/> belongs to and logs in.</summary>
    /// <param name="options">Where the node is, who to log in as and which server key to trust.</param>
    /// <param name="cancellation">Ends the connect.</param>
    /// <exception cref="TrustException">The server's key is refused, or the options trust no key.</exception>
    /// <exception cref="AuthenticationException">The login did not complete.</exception>
    /// <exception cref="ConnectionFailedException">The node could not be reached within the dial timeout.</exception>
    public static async Task<HoardDbClient> ConnectAsync(HoardDbOptions options, CancellationToken cancellation = default)
    {
        var router = new RingRouter(options);
        try
        {
            await router.ConnectAsync(cancellation).ConfigureAwait(false);
        }
        catch
        {
            await router.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new HoardDbClient(router, new BucketCatalog(router));
    }

    /// <summary>The handle for bucket <paramref name="name"/> of <paramref name="database"/>. It does no I/O.</summary>
    /// <param name="database">The database name.</param>
    /// <param name="name">The bucket name.</param>
    public Bucket Bucket(string database, string name) => new(router, catalog, database, name);

    /// <summary>How many connections are open right now.</summary>
    internal int OpenConnections => router.OpenConnections;

    /// <summary>Closes every connection.</summary>
    public ValueTask DisposeAsync() => router.DisposeAsync();
}

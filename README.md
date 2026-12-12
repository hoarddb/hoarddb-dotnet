# hoardDB driver for .NET

A .NET client for the hoardDB ring: connect, log in, and read and write documents and the stores each document owns.

Licence: Apache-2.0. Target: .NET 10.

## Install

The NuGet package is not published yet, so `dotnet add package HoardDb` does not work. Build from source:

```bash
git clone https://github.com/hoarddb/hoarddb-dotnet
cd hoarddb-dotnet
dotnet build -warnaserror
```

To use it in your own project, reference the project file:

```bash
dotnet add <your project> reference src/HoardDb/HoardDb.csproj
```

## Quickstart

Five commands from nothing to an insert and a get. You need `git`, `make` and Go for the server, and the .NET 10 SDK for the driver.

1. Build and start a server (it needs no configuration file, listens on `127.0.0.1:7433` and creates the user `admin`):

   ```bash
   git clone https://github.com/hoarddb/hoarddb-server
   cd hoarddb-server
   make build
   export HOARDDB_ROOT_PASSWORD='<your password, at least 12 characters>'
   ./hoarddb-server >server.log 2>&1 &
   until grep -q 'listener listening' server.log; do sleep 1; done
   ```

2. Create a database and the bucket the examples use. A bucket declares its fields up front, and a field can be a store of any of the six types:

   ```bash
   printf '%s\n' \
     'create database app' \
     'use app' \
     'create bucket User { Name string, Age int, Purchases fifoStore, Photos lifoStore, Friends hashStore, Recipes btreeStore, Books heapStore, Data blobStore }' \
     | ./hoarddb -insecure -user admin
   ```

3. Read the server's key from its log. The driver trusts no key you did not name:

   ```bash
   export HOARDDB_FINGERPRINT=$(grep -o 'SHA256:[0-9a-f]*' server.log | head -1)
   ```

4. In the driver's directory, run the documents example:

   ```bash
   export HOARDDB_ADDRESS=127.0.0.1:7433 HOARDDB_USER=admin HOARDDB_PASSWORD="$HOARDDB_ROOT_PASSWORD"
   dotnet run --project examples/Documents
   ```

It prints:

```text
insert ada-1f3a9c2b: applied
get ada-1f3a9c2b: Name=Ada Age=36
update ada-1f3a9c2b: Age is now 37
...
```

The same in your own code:

```csharp
using HoardDb;
using HoardDb.Bson;

await using HoardDbClient client = await HoardDbClient.ConnectAsync(new HoardDbOptions
{
    Address = "127.0.0.1:7433",
    User = "admin",
    Password = "<your password>",
    Fingerprint = "SHA256:<64 hex>",
});

Bucket users = client.Bucket("app", "User");
await users.InsertAsync("ada", new BsonDocument { ["Name"] = "Ada", ["Age"] = 36 });
BsonDocument? ada = await users.GetAsync("ada");
await users.PushAsync("ada", "Purchases", new BsonDocument { ["Item"] = "coffee" });
```

## Connection options

`HoardDbOptions`:

| Option | Meaning |
|---|---|
| `Address` | `host:port` of any ring member. The port defaults to 7433. The driver learns the other members from it and sends each request to the member that owns the document. |
| `User`, `Password` | The account. The driver derives the login key once and does not keep the password. |
| `Fingerprint`, `Fingerprints` | The key or keys the server may present, `SHA256:` and 64 hex characters. |
| `KnownServers` | The path of a file recording the key of each trusted node. The driver reads it and never writes it. |
| `Insecure` | Accept any key. For a node you started yourself on this machine; it prints a notice on stderr. |
| `DialTimeout`, `RequestTimeout` | How long a connect with its login may take (10 s) and how long a call waits for its answer (30 s). |

Trust is decided during the TLS handshake, before any password is sent, in this order: a pin (`Fingerprint` or `Fingerprints`) first; with no pin, `KnownServers`; with neither, `Insecure`. A connection with none of the three is refused before anything is dialled. A pin mismatch is final: there is no prompt and no re-trust.

## Errors

Every error the driver raises on purpose derives from `HoardDbException`, and its message names the fix. `Code`, `RequestId`, `Database` and `Bucket` carry the same facts for code that acts on them.

| Exception | Meaning |
|---|---|
| `TrustException` | The server key is not trusted. `Failure` says why, and `PresentedFingerprint` holds the key it showed. |
| `AuthenticationException` | The login did not complete. `Kind` says what to do next; `IsFinal` is true when retrying cannot help (wrong password, changed password). |
| `ConnectionFailedException` | The node could not be reached. |
| `ConnectionEndedException` | The connection ended while a call waited on it. |
| `TimeoutException` | No answer came within `RequestTimeout`. The request may or may not have been applied. |
| `UnknownOutcomeException` | A write was sent, and its resend after a lost connection was lost too. Send it again only under `RequestId`. |
| `SchemaNotCurrentException` | The bucket's schema changed under the call twice in a row. Nothing was written; repeat the call. |
| `RefusedException` | The server refused the request whole: a wrong field type, an id that exists, a verb the store does not take. `Code` is the server's code and the message is its text. |
| `NotFoundException` | A `RefusedException` for something that does not exist. |

`examples/Errors` triggers four of them and prints each message.

## Examples

Each project reads `HOARDDB_ADDRESS`, `HOARDDB_USER`, `HOARDDB_PASSWORD` and `HOARDDB_FINGERPRINT` (and `HOARDDB_DATABASE`, default `app`) and stops with a message naming any that is missing. They use the bucket from step 2 and clean up the documents they make. Run one with `dotnet run --project examples/<name>`.

| Example | Shows |
|---|---|
| `examples/Documents` | insert, get, update, list, count and delete of documents |
| `examples/Queues` | `fifoStore` and `lifoStore`: push, peek and pop, and the `Store` handle |
| `examples/HashStore` | `hashStore`: put, get, take, list and count by key |
| `examples/BtreeStore` | `btreeStore`: entries in key order and in-place counters |
| `examples/HeapStore` | `heapStore`: push by priority, pop the highest first |
| `examples/BlobStore` | `blobStore`: what it answers in this release (count) and the refusal for the rest |
| `examples/Errors` | a key that does not match, a wrong password, a refused write, an update of a document that does not exist |

## Status

Phase 1 is the client for a running ring: connect, trust, login, routing to the owner node, retries that never apply a write twice, every document verb, every store verb, and the exceptions above.

Not yet in the driver: connection pools, request pipelining, administration and DDL verbs (create database, bucket, user), leases, aggregates, URI connection strings, and the NuGet package. Create databases and buckets with the `hoarddb` command line for now.

## Clean room

The driver was written from hoardDB's own wire specification and test vectors. No other vendor's driver or BSON library was read or copied, and the BSON codec in `src/HoardDb/Bson` is ours.

## Tests

```bash
dotnet test test/HoardDb.Tests
sh scripts/compliance.sh
scripts/live-ring.sh            # live tests on a three-node ring, see the script header
scripts/live-ring.sh --examples # runs every example against a three-node ring
```

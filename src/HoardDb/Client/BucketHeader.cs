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

/// <summary>One field of a bucket as describe_bucket lists it.</summary>
/// <param name="Id">The field id a keyed request carries.</param>
/// <param name="Name">The field name.</param>
/// <param name="Type">The declared type, such as string or fifoStore.</param>
internal sealed record BucketField(int Id, string Name, string Type);

/// <summary>
/// What a keyed request needs to know about one bucket: its id, the two versions the request header
/// carries and the field table. One small entry per bucket the client has used.
/// </summary>
/// <param name="Database">The database the bucket is in.</param>
/// <param name="Bucket">The bucket name.</param>
/// <param name="BucketId">The bucket id.</param>
/// <param name="State">active or dropping.</param>
/// <param name="DeclVersion">The declaration version a keyed request carries.</param>
/// <param name="SchemaSeen">The schema version a keyed request carries.</param>
/// <param name="Fields">The field table in id order.</param>
internal sealed record BucketHeader(
    string Database, string Bucket, ulong BucketId, string State, long DeclVersion, long SchemaSeen, IReadOnlyList<BucketField> Fields);

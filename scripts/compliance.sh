#!/bin/sh
# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 Boeger IT Sh.p.k
#
# Licensed under the Apache License, Version 2.0 (the "License");
# you may not use this file except in compliance with the License.
# You may obtain a copy of the License at
#
#     http://www.apache.org/licenses/LICENSE-2.0
#
# Unless required by applicable law or agreed to in writing, software
# distributed under the License is distributed on an "AS IS" BASIS,
# WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
# See the License for the specific language governing permissions and
# limitations under the License.

# The gates that are about what this tree is made of, not what it does:
#
#   solution    HoardDb.sln exists and holds the three projects
#   header      every .cs, .csproj, .props and .sh file starts with the Apache-2.0
#               header (SPDX line plus the notice the Go driver carries); never BSL
#   names       no other database product, and no compatibility claim, is named in
#               any file except the two scripts that must hold the pattern
#   examples    README.md exists and examples/ holds one project per store type, the
#               documents and the errors, each in HoardDb.sln
#   packages    every PackageReference is a package from the dependency table in
#               the dependency table below
#
#   scripts/compliance.sh [directory]
#
# Exit 0 when every gate passes, 1 on the first set of failures (each printed with
# the file at fault and the fix), 2 for a usage error. No .NET SDK is needed, so this
# runs on any host that can run the container-less parts of CI.
set -u

here=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd) || exit 2
root=${1:-$here}
[ -d "$root" ] || { echo "compliance.sh: $root is not a directory" >&2; exit 2; }
cd "$root" || exit 2

failed=0
fail() { printf 'FAIL: %s\n' "$1" >&2; failed=1; }

# Every file in the tree that belongs to it, build output aside.
tree_files() {
    find . -type f \
        -not -path './.git/*' \
        -not -path './bin/*' -not -path '*/bin/*' \
        -not -path './obj/*' -not -path '*/obj/*' |
        LC_ALL=C sort
}

source_files() {
    find . -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.props' -o -name '*.sh' \) \
        -not -path './bin/*' -not -path '*/bin/*' \
        -not -path './obj/*' -not -path '*/obj/*' |
        LC_ALL=C sort
}

# --- solution ---------------------------------------------------------------
check_solution() {
    if [ ! -f HoardDb.sln ]; then
        fail "solution: no HoardDb.sln in $root. Fix: run 'dotnet new sln -n HoardDb' there and add src/HoardDb, test/HoardDb.Tests and test/HoardDb.Conformance to it."
        return
    fi
    local project listed=0
    for project in src/HoardDb/HoardDb.csproj test/HoardDb.Tests/HoardDb.Tests.csproj test/HoardDb.Conformance/HoardDb.Conformance.csproj; do
        if [ -f "$project" ]; then
            listed=$((listed + 1))
        else
            fail "solution: $project is missing. Fix: create it, or remove the references to it from HoardDb.sln."
        fi
    done
    echo "solution: HoardDb.sln with $listed of the three project files"
}

# --- licence header ---------------------------------------------------------
# Matched on the first 20 lines: enough for the 14-line notice, short enough that a
# file which pastes it below a namespace is caught.
has_header() {
    head -n 20 -- "$1" 2>/dev/null | grep -q 'SPDX-License-Identifier: Apache-2\.0' &&
        head -n 20 -- "$1" 2>/dev/null | grep -q 'Apache License, Version 2\.0'
}

check_headers() {
    local file count=0
    while IFS= read -r file; do
        count=$((count + 1))
        if ! has_header "$file"; then
            fail "header: $file has no Apache-2.0 header. Fix: start it with the SPDX-License-Identifier: Apache-2.0 line and the full licence notice, as scripts/compliance.sh does."
        fi
        if grep -q 'Business Source License' "$file" && ! is_allowed "$file"; then
            fail "header: $file carries a BSL notice. Fix: clients/ is Apache-2.0; replace the notice with the Apache-2.0 header."
        fi
    done <<EOF
$(source_files)
EOF
    echo "header: $count source files checked"
}

# --- banned names -----------------------------------------------------------
# driver-spec section 12.3: the vendors' product names and short forms, and the
# compatibility claims. The two files below are the only places the pattern may
# appear: this one holds it, and the self-test plants it in a temporary tree.
banned='mongo|mysql|drop-in|wire-compat'
allowed='scripts/compliance.sh scripts/compliance-selftest.sh'

# The two scripts hold the banned pattern and the BSL marker as data, so the gates
# below cannot read them as violations of their own rules.
is_allowed() { # $1 path as find prints it
    local allow
    for allow in $allowed; do
        [ "$1" = "./$allow" ] && return 0
    done
    return 1
}

check_names() {
    local file skip count=0 hit
    while IFS= read -r file; do
        skip=0
        is_allowed "$file" && skip=1
        [ "$skip" -eq 1 ] && continue
        count=$((count + 1))
        hit=$(grep -nIiE -- "$banned" "$file" | head -3 | tr '\n' ' ')
        if [ -n "$hit" ]; then
            fail "names: $file names another database product or a compatibility claim ($hit). Fix: say what the hoardDB feature is instead; only the test inputs in clients/testdata may name one, and they do not live here."
        fi
    done <<EOF
$(tree_files)
EOF
    echo "names: $count files scanned"
}

# --- dependencies -----------------------------------------------------------
# The table of allowed dependencies. The BCL
# needs no PackageReference, so it is absent by design.
allowed_packages='System.IO.Hashing Konscious.Security.Cryptography.Argon2 xunit xunit.runner.visualstudio Microsoft.NET.Test.Sdk'

check_packages() {
    local file name ok package total=0
    while IFS= read -r file; do
        case "$file" in *.csproj | *.props) ;; *) continue ;; esac
        for name in $(sed -n 's/.*<PackageReference[^>]*Include="\([^"]*\)".*/\1/p' "$file"); do
            total=$((total + 1))
            ok=0
            for package in $allowed_packages; do
                [ "$name" = "$package" ] && ok=1
            done
            [ "$ok" -eq 1 ] && continue
            fail "dependency: $file references package \"$name\", which is not in the dependency table in scripts/compliance.sh. Fix: use a package from that table, or add the package with its licence to the table first."
        done
    done <<EOF
$(tree_files)
EOF
    echo "dependency: $total PackageReference entries, all from the table"
}

# --- README and examples ----------------------------------------------------
# A developer's first contact is the README and a program that runs (time to first value, and a runnable example per store
# type): one example project per store type, one for documents, one for errors.
example_projects='Documents Queues HashStore BtreeStore HeapStore BlobStore Errors'

check_examples() {
    local name count=0
    if [ ! -f README.md ]; then
        fail "readme: no README.md in $root. Fix: write it with the install, the quickstart, the connection options and the error list."
    fi
    for name in $example_projects; do
        if [ ! -f "examples/$name/$name.csproj" ]; then
            fail "examples: examples/$name/$name.csproj is missing. Fix: add a console project there that runs against a server and reads HOARDDB_ADDRESS, HOARDDB_USER, HOARDDB_PASSWORD and HOARDDB_FINGERPRINT."
            continue
        fi
        count=$((count + 1))
        if ! grep -qF "examples\\$name\\$name.csproj" HoardDb.sln 2>/dev/null; then
            fail "examples: examples/$name is not in HoardDb.sln. Fix: run 'dotnet sln add examples/$name/$name.csproj'."
        fi
        if [ -f README.md ] && ! grep -q "examples/$name" README.md; then
            fail "readme: README.md does not mention examples/$name. Fix: list it in the examples section with one line on what it shows."
        fi
    done
    echo "examples: $count of $(echo $example_projects | wc -w) example projects"
}

check_solution
check_headers
check_names
check_examples
check_packages
exit "$failed"

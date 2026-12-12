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

# Proves scripts/compliance.sh can fail, and that each failure names the file and
# the fix. A gate that has only ever been run on a clean tree has not been tested:
# the node driver's lint is proven the same way (scripts/lint-selftest.mjs).
#
#   scripts/compliance-selftest.sh
#
# Exit 0 when every case behaves, 1 otherwise. The last case is the real tree, so
# this script fails until the skeleton of step D1 exists.
set -u

here=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd) || exit 2
compliance="$here/scripts/compliance.sh"
[ -f "$compliance" ] || { echo "compliance-selftest: no $compliance" >&2; exit 2; }

work=$(mktemp -d "${TMPDIR:-/tmp}/dotnet-compliance.XXXXXX") || exit 2
trap 'rm -rf "$work"' EXIT INT TERM HUP

failures=0
ok() { echo "ok: $*"; }
bad() {
    echo "FAIL: $*" >&2
    failures=$((failures + 1))
}

# The Apache-2.0 header, in the three comment forms a file here can need.
header() { # $1 file, $2 cs | xml | sh
    case "$2" in
    xml)
        {
            echo '<!-- SPDX-License-Identifier: Apache-2.0 -->'
            echo '<!-- Copyright 2026 Boeger IT Sh.p.k -->'
            echo '<!--'
            echo '     Licensed under the Apache License, Version 2.0 (the "License");'
            echo '     you may not use this file except in compliance with the License.'
            echo '     You may obtain a copy of the License at'
            echo ''
            echo '         http://www.apache.org/licenses/LICENSE-2.0'
            echo '-->'
        } >>"$1"
        ;;
    *)
        leader='//'
        [ "$2" = sh ] && leader='#'
        {
            printf '%s SPDX-License-Identifier: Apache-2.0\n' "$leader"
            printf '%s Copyright 2026 Boeger IT Sh.p.k\n' "$leader"
            printf '%s\n' "$leader"
            printf '%s Licensed under the Apache License, Version 2.0 (the "License");\n' "$leader"
            printf '%s you may not use this file except in compliance with the License.\n' "$leader"
            printf '%s You may obtain a copy of the License at\n' "$leader"
            printf '%s\n' "$leader"
            printf '%s     http://www.apache.org/licenses/LICENSE-2.0\n' "$leader"
            printf '%s\n' "$leader"
            printf '%s Unless required by applicable law or agreed to in writing, software\n' "$leader"
            printf '%s distributed under the License is distributed on an "AS IS" BASIS,\n' "$leader"
            printf '%s WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.\n' "$leader"
            printf '%s See the License for the specific language governing permissions and\n' "$leader"
            printf '%s limitations under the License.\n' "$leader"
        } >>"$1"
        ;;
    esac
}

write_project() { # $1 path, $2 name, $3 extra package (optional)
    header "$1" xml
    {
        echo '<Project Sdk="Microsoft.NET.Sdk">'
        echo '  <PropertyGroup>'
        printf '    <AssemblyName>%s</AssemblyName>\n' "$2"
        echo '    <TargetFramework>net10.0</TargetFramework>'
        echo '  </PropertyGroup>'
        echo '  <ItemGroup>'
        echo '    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />'
        [ -n "${3:-}" ] && printf '    <PackageReference Include="%s" Version="1.0.0" />\n' "$3"
        echo '  </ItemGroup>'
        echo '</Project>'
    } >>"$1"
}

write_source() { # $1 path, $2 extra line after the header (optional)
    header "$1" cs
    printf '\nnamespace HoardDb;\n\ninternal static class Placeholder\n{\n}\n' >>"$1"
    [ -n "${2:-}" ] && printf '%s\n' "$2" >>"$1"
    return 0
}

# A tree that passes every gate, so the cases below fail only for the fault planted.
make_tree() { # $1 directory
    mkdir -p "$1/src/HoardDb" "$1/test/HoardDb.Tests" "$1/test/HoardDb.Conformance" || return 1
    : >"$1/HoardDb.sln"
    write_project "$1/src/HoardDb/HoardDb.csproj" HoardDb
    write_project "$1/test/HoardDb.Tests/HoardDb.Tests.csproj" HoardDb.Tests
    write_project "$1/test/HoardDb.Conformance/HoardDb.Conformance.csproj" HoardDb.Conformance
    write_source "$1/src/HoardDb/Placeholder.cs"
    : >"$1/README.md"
    for example in Documents Queues HashStore BtreeStore HeapStore BlobStore Errors; do
        mkdir -p "$1/examples/$example"
        write_project "$1/examples/$example/$example.csproj" "$example"
        printf 'examples/%s\n' "$example" >>"$1/README.md"
        printf 'Project("{FAE04EC0}") = "%s", "examples\\%s\\%s.csproj", "{1}"\n' "$example" "$example" "$example" >>"$1/HoardDb.sln"
    done
}

run_case() { # $1 name, $2 tree, $3 expected exit, $4 substring naming the file, $5 substring naming the fix
    name=$1 tree=$2 want=$3 names=${4:-} fixes=${5:-}
    out=$(sh "$compliance" "$tree" 2>&1)
    rc=$?
    if [ "$rc" -ne "$want" ]; then
        bad "$name: exit $rc, expected $want"
        printf '%s\n' "$out" | sed 's/^/    /' >&2
        return
    fi
    if [ -n "$names" ] && ! printf '%s' "$out" | grep -qF -- "$names"; then
        bad "$name: the failure does not name \"$names\""
        printf '%s\n' "$out" | sed 's/^/    /' >&2
        return
    fi
    if [ -n "$fixes" ] && ! printf '%s' "$out" | grep -qF -- "$fixes"; then
        bad "$name: the failure does not offer \"$fixes\""
        printf '%s\n' "$out" | sed 's/^/    /' >&2
        return
    fi
    ok "$name"
}

# 1. No tree at all: the solution gate. Every other gate passes on an empty tree too,
#    so this case also proves the solution gate fires first and on its own.
mkdir -p "$work/empty"
run_case "an empty tree fails on the missing solution" "$work/empty" 1 "no HoardDb.sln" "Fix:"

# 2. The complete tree passes, or the cases below would be passing for the wrong reason.
make_tree "$work/clean" || exit 2
run_case "a complete tree passes" "$work/clean" 0

# 2b. A tree with no example for one store type fails and names the project.
make_tree "$work/noexample" || exit 2
rm -r "$work/noexample/examples/HeapStore"
run_case "a missing example project fails" "$work/noexample" 1 "examples/HeapStore/HeapStore.csproj" "Fix:"

# 3. One source file without the header.
make_tree "$work/header" || exit 2
printf 'namespace HoardDb;\n\ninternal static class NoHeader\n{\n}\n' >"$work/header/src/HoardDb/NoHeader.cs"
run_case "a file without the header fails" "$work/header" 1 "src/HoardDb/NoHeader.cs" "Fix:"

# 4. A banned term, in a file that is otherwise correct.
make_tree "$work/names" || exit 2
write_source "$work/names/src/HoardDb/Named.cs" '// Talks to a Mongo server.'
run_case "a planted banned term fails" "$work/names" 1 "src/HoardDb/Named.cs" "Fix:"

# 5. A package the dependency table does not name.
make_tree "$work/packages" || exit 2
write_project "$work/packages/test/HoardDb.Tests/HoardDb.Tests.csproj" HoardDb.Tests Newtonsoft.Json
run_case "a package outside the table fails" "$work/packages" 1 "test/HoardDb.Tests/HoardDb.Tests.csproj" "Fix:"

# 6. The real tree: the gate of step D1, and the last to go green.
run_case "the real tree passes" "$here" 0

if [ "$failures" -ne 0 ]; then
    echo "compliance-selftest: $failures case(s) failed" >&2
    exit 1
fi
echo "compliance-selftest: every case behaved"
exit 0

#!/usr/bin/env bash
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

# live-ring.sh - run the live tests (test/HoardDb.Live) against a real three-node ring.
#
#   clients/dotnet/scripts/live-ring.sh [--idle SECONDS] [-- extra dotnet test arguments]
#   clients/dotnet/scripts/live-ring.sh --examples
#
# What it does, in order:
#   1. claims a ring on the container host with 'CTR_RING=auto ctr-ring.sh up 3' and ALWAYS ends with
#      'ctr-ring.sh down' (a trap on exit, interrupt and failure), so no ring or container leaks;
#   2. reads each node's address ('ctr-ring.sh addr N') and key ('SHA256:...' from the node's start-up log);
#   3. makes a database and bucket User of its own (the names carry the run's time) and a user for the
#      password-change test;
#   4. starts the .NET SDK container with '--network container:ring<R>-n1', which shares node 1's network
#      namespace, reaches every node on the macvlan and needs no address of its own, ships this tree into it and
#      runs 'dotnet test test/HoardDb.Live' with
#         HOARDDB_TEST_RING          the nodes' driver addresses, comma separated
#         HOARDDB_TEST_FINGERPRINTS  their keys, same order
#         HOARDDB_ROOT_PASSWORD      the ring's administrator password
#         HOARDDB_TEST_DATABASE      the database this run made
#         HOARDDB_TEST_CONTROL       a directory the tests ask the host through (kill, start, change a password);
#                                    this script answers from the host, because a container cannot stop a sibling;
#   5. removes the SDK container and the ring; the run's database goes with the ring (this build has no
#      'drop database' statement on the ring wire).
#
# --examples does not run the tests: it runs every project under examples/ against the same ring, with the environment a
# reader would set (HOARDDB_ADDRESS, HOARDDB_USER, HOARDDB_PASSWORD, HOARDDB_FINGERPRINT, HOARDDB_DATABASE), prints each
# example's output, checks that an example with a variable missing exits 2 naming it, and exits non-zero when any example
# exits non-zero.
#
# --idle SECONDS also runs the test that waits out the server's idle timeout (the nodes close a connection after
# 300 s of silence and ctr-ring.sh cannot shorten that, so pass 310).
#
# No address or host name lives in this file: the container host is the ssh name in ~/.config/hoarddb/ctr-host
# (or CTR_RUN_HOST), and every node address comes from ctr-ring.sh at run time.
#
# Where ctr-ring.sh comes from: HOARDDB_REPO_SCRIPTS names the directory that holds ctr-ring.sh. In the monorepo
# it defaults to the repository's own scripts/ directory (three levels above this file). The exported
# hoarddb-dotnet repository does not carry it: copy ctr-ring.sh from the hoardDB monorepo's scripts/ directory
# next to somewhere on this machine and set HOARDDB_REPO_SCRIPTS to that directory. ctr-ring.sh runs ON the
# container host (its network settings are in ~/.config/hoarddb/ctr-net there); this script sends it over ssh.
#
# Environment: HOARDDB_SDK_IMAGE (default mcr.microsoft.com/dotnet/sdk:10.0), CTR_RUN_HOST, HOARDDB_REPO_SCRIPTS.
# Exit status: dotnet test's, or 2 for a setup problem (printed with the fix).
set -uo pipefail

usage() { sed -n '/^# live-ring.sh -/,/^set -uo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; }
die() { echo "live-ring: $*" >&2; exit 2; }

idle=""
examples=0
extra=()
while [ $# -gt 0 ]; do
    case "$1" in
    -h | --help) usage; exit 0 ;;
    --idle) idle="${2:-}"; [[ "$idle" =~ ^[0-9]+$ ]] || die "--idle needs seconds, for example --idle 310"; shift 2 ;;
    --examples) examples=1; shift ;;
    --) shift; extra=("$@"); break ;;
    *) die "unknown argument $1 (see --help)" ;;
    esac
done

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd) || exit 2
dotnet_root=$(dirname "$here")
scripts_dir=${HOARDDB_REPO_SCRIPTS:-$dotnet_root/../../scripts}
ring_script="$scripts_dir/ctr-ring.sh"
[ -f "$ring_script" ] || die "no ctr-ring.sh in $scripts_dir. Fix: set HOARDDB_REPO_SCRIPTS to the directory of the hoardDB monorepo that holds ctr-ring.sh (scripts/), or copy that file somewhere and point the variable there"
image=${HOARDDB_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}

host=${CTR_RUN_HOST:-}
if [ -z "$host" ]; then
    host_file=${CTR_RUN_HOST_FILE:-$HOME/.config/hoarddb/ctr-host}
    [ -f "$host_file" ] || die "no container host. Fix: put its ssh name in $host_file, or set CTR_RUN_HOST"
    host=$(grep -v '^[[:space:]]*#' "$host_file" | awk 'NF { print $1; exit }')
    [ -n "$host" ] || die "$host_file names no host"
fi
SSH=(ssh -o BatchMode=yes -o ConnectTimeout=8 -o ServerAliveInterval=15 -o ServerAliveCountMax=4 -o LogLevel=ERROR)

password='live-ring-admin-pw-7c2e91'
run_id="live$(date +%s)$RANDOM"
database="$run_id"
change_user=livechange
change_before='live-change-first-8f2a'
change_after='live-change-second-3d7b'
ring=""
sdk=""
watcher=""
ring_b64=$(base64 -w0 <"$ring_script")

# on_host CMD: one command line on the container host, stdin closed.
on_host() { "${SSH[@]}" "$host" "$1" </dev/null; }

# ctr_ring ARG...: ctr-ring.sh on the host, for ring $ring (or auto while claiming).
ctr_ring() {
    local quoted
    quoted=$(printf '%q ' "$@")
    on_host "CTR_RING=${ring:-auto} CTR_PASSWORD='$password' bash -c \"\$(echo $ring_b64 | base64 -d)\" ctr-ring $quoted"
}

# in_sdk SCRIPT: a shell script in the SDK container (SCRIPT passed as base64, so quoting cannot break it).
in_sdk() {
    local encoded
    encoded=$(printf '%s' "$1" | base64 -w0)
    on_host "docker exec $sdk sh -c \"\$(echo $encoded | base64 -d)\""
}

cleanup() {
    local status=$?
    trap - EXIT INT TERM HUP
    [ -n "$watcher" ] && kill "$watcher" 2>/dev/null
    if [ -n "$sdk" ]; then on_host "docker rm -f $sdk" >/dev/null 2>&1; fi
    if [ -n "$ring" ]; then
        echo "live-ring: removing ring $ring" >&2
        ctr_ring down >&2 || echo "live-ring: 'ctr-ring.sh down' failed for ring $ring; run 'CTR_RING=$ring ctr-ring.sh down' on $host" >&2
    fi
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT TERM HUP

# --- 1. claim a ring ---------------------------------------------------------
claim_log=$(mktemp)
ctr_ring up 3 2>&1 | tee "$claim_log" >&2
up_status=${PIPESTATUS[0]}
ring=$(sed -n 's/^ctr-ring: claimed ring \([0-9]*\);.*/\1/p' "$claim_log" | head -1)
rm -f "$claim_log"
[ -n "$ring" ] || die "could not claim a ring (ctr-ring.sh up exit $up_status)"
[ "$up_status" -eq 0 ] || die "ring $ring was claimed but did not come up (exit $up_status); it is removed on exit"

# --- 2. addresses and keys ---------------------------------------------------
addresses=""
fingerprints=""
for node in 1 2 3; do
    address=$(ctr_ring addr "$node") || die "ctr-ring.sh addr $node failed"
    key=$(on_host "docker logs ring$ring-n$node 2>&1" | sed -n 's/.*"key_id":"\(SHA256:[0-9a-f]*\)".*/\1/p' | head -1)
    [ -n "$key" ] || die "node $node printed no key id; see 'docker logs ring$ring-n$node' on $host"
    addresses="${addresses:+$addresses,}$address:7433"
    fingerprints="${fingerprints:+$fingerprints,}$key"
done
echo "live-ring: ring $ring: $addresses" >&2

# --- 3. database, bucket, users ---------------------------------------------
ctr_ring cli "create database $database { replication_factor: 2 }
create bucket User in $database { Name string, Age int, Purchases fifoStore, Photos lifoStore, Friends hashStore, Recipes btreeStore, Books heapStore, Data blobStore }" >&2 ||
    die "creating database $database failed"
ctr_ring cli "create user $change_user roles [reader@$database]
$change_before
$change_before" >&2 || die "creating user $change_user failed"

# Probe whether this build's server changes a password, on a user no test uses; the test skips, naming the answer, when not.
password_change=ok
ctr_ring cli "create user liveprobe roles [reader@$database]
probe-password-one-111
probe-password-one-111" >&2 || password_change="could not create the probe user"
if [ "$password_change" = ok ]; then
    probe=$(ctr_ring cli "alter user liveprobe password
probe-password-two-222
probe-password-two-222" 2>&1) || password_change="alter user failed: $(echo "$probe" | tail -1)"
    if echo "$probe" | grep -qiE 'error|refused|unknown|not supported|usage'; then
        password_change="the server answered: $(echo "$probe" | grep -iE 'error|refused|unknown|not supported|usage' | head -1)"
    fi
fi
echo "live-ring: password change probe: $password_change" >&2

# --- 4. SDK container, tree, control watcher, tests -----------------------------
sdk="live-sdk-$run_id"
on_host "docker run -d --name $sdk --network container:ring$ring-n1 --memory 8g --cpus 4 --user 1000:1000 \
    -v hoarddb-nuget:/cache/nuget \
    -e HOME=/tmp/home -e NUGET_PACKAGES=/cache/nuget -e DOTNET_CLI_HOME=/tmp/home -e DOTNET_NOLOGO=1 \
    -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 -e LC_ALL=C.UTF-8 \
    $image sh -c 'mkdir -p /tmp/home /tmp/job /tmp/ctl && sleep 7200'" >/dev/null || die "could not start the SDK container (image $image)"
sleep 2
(cd "$dotnet_root" && tar --exclude=./bin --exclude='*/bin' --exclude='*/obj' --exclude=./.git -cf - .) |
    "${SSH[@]}" "$host" "docker exec -i $sdk tar -x -C /tmp/job" || die "shipping the tree into the SDK container failed"

watch_host() {
    local file request id command number answer
    while :; do
        file=$(in_sdk 'for f in /tmp/ctl/req-*; do [ -f "$f" ] && echo "$f" && break; done' 2>/dev/null | head -1)
        if [ -z "$file" ]; then sleep 1; continue; fi
        id=${file##*/req-}
        command=$(in_sdk "cat $file")
        in_sdk "rm -f $file" >/dev/null
        case "$command" in
        "kill "[1-3])
            number=${command#kill }
            if ctr_ring kill "$number" >&2; then answer=ok; else answer="ctr-ring.sh kill $number failed"; fi ;;
        "start "[1-3])
            number=${command#start }
            if ! ctr_ring start "$number" >&2; then
                answer="ctr-ring.sh start $number failed"
            else
                answer="node $number did not become active within 90 s"
                for _ in $(seq 1 90); do
                    if ctr_ring cli "nodes" 2>/dev/null | grep -E "node-$number\b" | grep -qi 'active'; then answer=ok; break; fi
                    sleep 1
                done
            fi ;;
        alter-password)
            out=$(ctr_ring cli "alter user $change_user password
$change_after
$change_after" 2>&1)
            if echo "$out" | grep -qiE 'error|refused|unknown|not supported|usage'; then
                answer="the server answered: $(echo "$out" | grep -iE 'error|refused|unknown|not supported|usage' | head -1)"
            else answer=ok; fi ;;
        *) answer="unknown request '$command'" ;;
        esac
        answer=$(printf '%s' "$answer" | tr -d "'\"\\\n" | head -c 300)
        in_sdk "printf '%s' '$answer' > /tmp/ctl/done-$id"
    done
}
watch_host &
watcher=$!

if [ "$examples" -eq 1 ]; then
    first_address=${addresses%%,*}
    first_key=${fingerprints%%,*}
    example_script='set -u
cd /tmp/job || exit 2
failed=0
for name in Documents Queues HashStore BtreeStore HeapStore BlobStore Errors; do
    dotnet build examples/$name -warnaserror -nologo -v q >/tmp/build-$name.log 2>&1 || { cat /tmp/build-$name.log; echo "=== $name: build failed"; failed=1; continue; }
    echo "=== $name"
    dotnet run --no-build --project examples/$name
    status=$?
    echo "=== $name exited $status"
    [ "$status" -eq 0 ] || failed=1
done
echo "=== Documents with HOARDDB_PASSWORD unset"
missing=$(env -u HOARDDB_PASSWORD dotnet run --no-build --project examples/Documents 2>&1)
status=$?
echo "$missing"
echo "=== exited $status"
if [ "$status" -ne 2 ] || ! echo "$missing" | grep -q "HOARDDB_PASSWORD is not set"; then
    echo "an example with a variable missing must exit 2 and name it"
    failed=1
fi
exit $failed'
    encoded=$(printf '%s' "$example_script" | base64 -w0)
    echo "live-ring: running the examples against ring $ring (database $database)" >&2
    "${SSH[@]}" "$host" "docker exec -e HOARDDB_ADDRESS='$first_address' -e HOARDDB_USER=admin -e HOARDDB_PASSWORD='$password' \
        -e HOARDDB_FINGERPRINT='$first_key' -e HOARDDB_DATABASE='$database' $sdk sh -c \"\$(echo $encoded | base64 -d)\"" </dev/null
    test_status=$?
    echo "live-ring: the examples exited $test_status" >&2
    exit "$test_status"
fi

echo "live-ring: running the live tests against ring $ring (database $database)" >&2
"${SSH[@]}" "$host" "docker exec     -e HOARDDB_TEST_RING='$addresses' -e HOARDDB_TEST_FINGERPRINTS='$fingerprints'     -e HOARDDB_ROOT_PASSWORD='$password' -e HOARDDB_TEST_DATABASE='$database' -e HOARDDB_TEST_CONTROL=/tmp/ctl     -e HOARDDB_TEST_PASSWORD_CHANGE='$password_change' ${idle:+-e HOARDDB_TEST_IDLE_SECONDS='$idle'}     $sdk sh -c 'cd /tmp/job && dotnet test test/HoardDb.Live --logger \"console;verbosity=normal\" ${extra[*]:-}'" </dev/null
test_status=$?
echo "live-ring: dotnet test exited $test_status" >&2

# --- 5. the run's data goes with the ring ------------------------------------------
# This build has no 'drop database' statement on the ring wire, so the database is not dropped by hand: the cleanup trap's
# 'ctr-ring.sh down' removes every node, and the data with them.
exit "$test_status"

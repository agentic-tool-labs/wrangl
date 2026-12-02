#!/bin/bash
# agent-hierarchy — publishes the two native binaries, ahd (Ah.Cli) and ahd-tui (Ah.Tui), into one directory.
# scripts/install.sh and tests/publish-bin.sh both publish through this script, so the pair is built one way.
#
# Usage: scripts/publish-native.sh --dotnet CMD --native DIR --rid RID --out DIR
#                                  --version V --contract C --name NAME [--warnaserror] [--log-dir DIR] [--artifacts DIR]
#                                  [--no-smoke] [--restore-log FILE]
#        scripts/publish-native.sh --smoke-only AHD       serve-start AHD in a throwaway sandbox, nothing else
#        scripts/publish-native.sh --check-log FILE       fail when FILE holds the AOT "will always throw" line, nothing else
#
#   --dotnet CMD      the dotnet executable
#   --native DIR      the plugin's native/ directory
#   --out DIR         where both executables are written (created if missing)
#   --warnaserror     fail a publish on any warning
#   --log-dir DIR     write each project's output to <DIR>/publish-<project>.log; otherwise it goes to this script's output
#   --artifacts DIR   where the build's bin and obj trees go, instead of <native>/artifacts, so a build run from a
#                     read-only or cached plugin directory writes nothing under it
#   --no-smoke        skip the serve smoke test (for a binary built for another platform, which cannot run here)
#   --restore-log FILE  after a successful restore, copy its output to FILE (install.sh reads it for SDK package advisories)
#
# A publish can succeed and still yield an ahd whose daemon can never start: the native compiler logs, for the serve verb,
# "will always throw because: Failed to load assembly" and the binary is some 4 MB smaller. Neither -warnaserror nor
# `ahd where` notices. So this script restores the solution once, serially, and publishes each project without a restore of
# its own; fails on that line in a project's publish output; and, after both publishes, starts `ahd serve` from the output
# directory in a throwaway home and requires it to come up (and then stops it).
#
# That start is also the proof that SQLite works for this binary: the daemon loads the library through its own resolver,
# checks its version, and creates, writes and reads its state database in the throwaway home. A daemon that refuses to
# start for SQLite, that logs its database as unusable, or that comes up with no database file, fails with exit code 3
# and ONE line of why on stderr: the line itself under --smoke-only; "publish-native: <the line>" for a publish, which
# also writes the bare line to <out>/sqlite-problem.
#
# Beside each binary it writes <binary>.contract ({"version","contract"}), through the function scripts/install.sh writes the
# installed pair's sidecars with, so the tests that run a published ahd find the sidecars the installed one has.
#
# Exit codes: 0 both published and the daemon started; 2 a usage error, a publish failed (the project is named on stderr),
# the guard line was seen, or the smoke test failed; 3 the smoke test failed because SQLite does not work for the binary.

# This script is bash. Started by another shell (`sh publish-native.sh` is dash on Ubuntu), it runs itself again under bash
# before anything bash-only is read. POSIX sh only, and nothing may be sourced above it.
if [ -z "${BASH_VERSION:-}" ]; then
    if command -v bash >/dev/null 2>&1; then exec bash "$0" "$@"; fi
    echo "publish-native.sh needs bash, and no bash is on PATH; install bash, then run: bash $0" >&2
    exit 1
fi

set -u

script_dir="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=lib-contract.sh
. "$script_dir/lib-contract.sh" || { echo "publish-native: cannot load $script_dir/lib-contract.sh" >&2; exit 2; }
# shellcheck source=lib-progress.sh
. "$script_dir/lib-progress.sh" || { echo "publish-native: cannot load $script_dir/lib-progress.sh" >&2; exit 2; }

dotnet_cmd=""
native=""
rid=""
out=""
version=""
contract=""
name=""
warnaserror=false
log_dir=""
artifacts=""
smoke=true
smoke_only=""
check_log=""
restore_log=""

# The line the native compiler writes for a verb it compiled to a throw.
AOT_THROW='will always throw because: Failed to load assembly'

while [ $# -gt 0 ]; do
    case "$1" in
        --dotnet) dotnet_cmd="${2:-}"; shift 2 ;;
        --native) native="${2:-}"; shift 2 ;;
        --rid) rid="${2:-}"; shift 2 ;;
        --out) out="${2:-}"; shift 2 ;;
        --version) version="${2:-}"; shift 2 ;;
        --contract) contract="${2:-}"; shift 2 ;;
        --name) name="${2:-}"; shift 2 ;;
        --warnaserror) warnaserror=true; shift ;;
        --log-dir) log_dir="${2:-}"; shift 2 ;;
        --artifacts) artifacts="${2:-}"; shift 2 ;;
        --no-smoke) smoke=false; shift ;;
        --smoke-only) smoke_only="${2:-}"; shift 2 ;;
        --check-log) check_log="${2:-}"; shift 2 ;;
        --restore-log) restore_log="${2:-}"; shift 2 ;;
        *) echo "publish-native: unrecognized argument: $1" >&2; exit 2 ;;
    esac
done

# check_aot_log FILE: status 1, with the lines on stderr, when FILE holds the guard line.
check_aot_log() {
    local hits
    hits="$(grep -F "$AOT_THROW" "$1" 2>/dev/null | head -3)"
    [ -z "$hits" ] && return 0
    echo "publish-native: the native compiler compiled a verb to a throw, so this ahd cannot serve:" >&2
    printf '  %s\n' "$hits" >&2
    return 1
}

# smoke_serve AHD: starts `AHD serve` in a throwaway test-mode home and waits for it to write its run file, then stops it.
# Its status: 0 it came up with a working database; 3 SQLite does not work for it, with the one line in SMOKE_SQLITE; else 1.
SMOKE_SB=""
SMOKE_PID=""
SMOKE_SQLITE=""
# smoke_cleanup: stops the smoke daemon this script started and removes its sandbox; runs on any exit, and on an interrupt.
smoke_cleanup() {
    if [ -n "$SMOKE_PID" ] && kill -0 "$SMOKE_PID" 2>/dev/null; then
        kill -KILL "$SMOKE_PID" 2>/dev/null
        wait "$SMOKE_PID" 2>/dev/null
    fi
    SMOKE_PID=""
    case "$SMOKE_SB" in /tmp/ahprobe.??????) rm -rf "$SMOKE_SB" ;; esac
    SMOKE_SB=""
}

smoke_serve() {
    local ahd="$1" sb pid i up=false
    trap smoke_cleanup EXIT
    trap 'exit 130' INT TERM HUP
    sb="$(mktemp -d /tmp/ahprobe.XXXXXX)" || { echo "publish-native: cannot create a smoke sandbox" >&2; return 1; }
    SMOKE_SB="$sb"
    # Under umask 077 whatever the caller's: the daemon refuses to bind in a run directory that group or others can write.
    (umask 077 && mkdir -p "$sb/home" "$sb/ah/run") || { echo "publish-native: cannot create a smoke sandbox" >&2; return 1; }
    env -i PATH="$PATH" HOME="$sb/home" AH_HOME="$sb/ah" AH_TEST=1 "$ahd" serve --ah-home "$sb/ah" > "$sb/serve.log" 2>&1 &
    pid=$!
    SMOKE_PID="$pid"
    for i in $(seq 1 300); do
        kill -0 "$pid" 2>/dev/null || break
        if [ -f "$sb/ah/run/ahd.json" ]; then up=true; break; fi
        sleep 0.05
    done
    if kill -0 "$pid" 2>/dev/null; then
        kill "$pid" 2>/dev/null
        for i in $(seq 1 100); do kill -0 "$pid" 2>/dev/null || break; sleep 0.05; done
        kill -0 "$pid" 2>/dev/null && kill -KILL "$pid" 2>/dev/null
    fi
    wait "$pid" 2>/dev/null
    # The daemon's own words for SQLite: its refusal to start ("ahd: SQLite ..."), or its database not being usable
    # ("ahd state database: ..."). A daemon that came up says neither and has made its database file.
    SMOKE_SQLITE="$(sed -n -e 's/^[^ ]* ahd: \(SQLite .*\)$/\1/p' -e 's/^[^ ]* ahd state database: \(.*\)$/\1/p' "$sb/serve.log" | head -n 1)"
    if [ -z "$SMOKE_SQLITE" ] && $up && [ ! -f "$sb/ah/state/ah.db" ]; then
        SMOKE_SQLITE="SQLite check failed: the built ahd started but did not create its state database"
    fi
    if [ -z "$SMOKE_SQLITE" ] && ! $up; then
        echo "publish-native: $ahd serve did not come up; its output:" >&2
        head -c 1500 "$sb/serve.log" >&2
        echo >&2
    fi
    SMOKE_PID=""
    smoke_cleanup
    [ -z "$SMOKE_SQLITE" ] || return 3
    $up
}

if [ -n "$check_log" ]; then
    check_aot_log "$check_log" || exit 2
    exit 0
fi
if [ -n "$smoke_only" ]; then
    smoke_serve "$smoke_only"; smoke_rc=$?
    [ "$smoke_rc" -eq 3 ] && { echo "$SMOKE_SQLITE" >&2; exit 3; }
    [ "$smoke_rc" -eq 0 ] || exit 2
    exit 0
fi

for required in dotnet_cmd native rid out version contract name; do
    if [ -z "${!required}" ]; then
        echo "publish-native: --${required//_cmd/} is required" >&2
        exit 2
    fi
done

# One serial restore of the whole solution for this rid, then each project is published with --no-restore. A publish that
# restores its own project implicitly can leave the other project's assets, and with them the AOT compile of the serve verb,
# unresolved: the build still succeeds and yields an ahd whose daemon cannot start.
# No MSBuild node or compiler server outlives the restore or the publish.
export MSBUILDDISABLENODEREUSE=1

# The dotnet host takes global.json from its working directory upward, never from the project path. So every dotnet call
# below runs in <native>, where native/global.json picks the SDK, whatever directory the caller is in. Paths the caller
# may have given relative to its own directory are made absolute first; the change of directory is a subshell's and ends
# with the call.
absolute() { case "$1" in ""|/*) printf '%s' "$1" ;; *) printf '%s/%s' "$PWD" "$1" ;; esac; }
native="$(absolute "$native")"
out="$(absolute "$out")"
artifacts="$(absolute "$artifacts")"
log_dir="$(absolute "$log_dir")"
restore_log="$(absolute "$restore_log")"
case "$dotnet_cmd" in */*) dotnet_cmd="$(absolute "$dotnet_cmd")" ;; esac
in_native() { (cd "$native" && "$@"); }

# Without --warnaserror (the installer's build, on the user's SDK) a code-analysis (CAxxxx) warning stays a warning, so a
# rule a later SDK adds does not fail the build. Compiler, nullable and trim/AOT warnings are still errors there.
# That build also does not run the CAxxxx analyzers at all (ah2-979): with the first property alone it printed a CA1014
# warning for every project. The trim/AOT and code-style analyzers stay on the compiler's command line.
analysis_args=()
$warnaserror || analysis_args=(-p:CodeAnalysisTreatWarningsAsErrors=false -p:EnableNETAnalyzers=false)

restore_args=(restore "$native/Ah.sln" --disable-parallel -r "$rid" "-p:AhVersion=$version" "-p:AhContract=$contract" "-p:AhPluginName=$name" ${analysis_args[@]+"${analysis_args[@]}"})
[ -n "$artifacts" ] && restore_args+=("-p:ArtifactsPath=$artifacts")
if [ -n "$log_dir" ]; then
    in_native "$dotnet_cmd" "${restore_args[@]}" > "$log_dir/restore.log" 2>&1 \
        || { echo "publish-native: restore failed; see $log_dir/restore.log" >&2; exit 2; }
    [ -z "$restore_log" ] || cp "$log_dir/restore.log" "$restore_log"
else
    capture="$(mktemp "${TMPDIR:-/tmp}/publish-native.XXXXXX")" || { echo "publish-native: cannot create a log file" >&2; exit 2; }
    run_progress "restore Ah.sln ($rid)" "$capture" in_native "$dotnet_cmd" "${restore_args[@]}" \
        || { echo "publish-native: restore failed" >&2; exit 2; }
    [ -z "$restore_log" ] || cp "$capture" "$restore_log"
    rm -f "$capture"
fi

for project in Ah.Cli Ah.Tui; do
    args=(publish "$native/src/$project" -c Release -r "$rid" -o "$out" --no-restore -p:UseSharedCompilation=false)
    $warnaserror && args+=(-warnaserror)
    args+=("-p:AhVersion=$version" "-p:AhContract=$contract" "-p:AhPluginName=$name" ${analysis_args[@]+"${analysis_args[@]}"})
    [ -n "$artifacts" ] && args+=("-p:ArtifactsPath=$artifacts")
    if [ -n "$log_dir" ]; then
        capture="$log_dir/publish-$project.log"
        in_native "$dotnet_cmd" "${args[@]}" > "$capture" 2>&1 \
            || { echo "publish-native: publish of $project failed; see $capture" >&2; exit 2; }
    else
        capture="$(mktemp "${TMPDIR:-/tmp}/publish-native.XXXXXX")" || { echo "publish-native: cannot create a log file" >&2; exit 2; }
        run_progress "publish $project ($rid, native)" "$capture" in_native "$dotnet_cmd" "${args[@]}" \
            || { echo "publish-native: publish of $project failed" >&2; exit 2; }
    fi
    if ! check_aot_log "$capture"; then
        echo "publish-native: publish of $project is unusable (log: $capture)" >&2
        exit 2
    fi
    [ -n "$log_dir" ] || rm -f "$capture"
done

if [ -n "$version" ] && [ -n "$contract" ]; then
    for binary in ahd ahd-tui; do
        ah_write_contract_sidecar "$out/$binary" "$version" "$contract" \
            || { echo "publish-native: cannot write $out/$binary.contract" >&2; exit 2; }
    done
fi

if $smoke; then
    if [ ! -x "$out/ahd" ]; then
        echo "publish-native: no ahd at $out/ahd to smoke-test" >&2
        exit 2
    fi
    smoke_serve "$out/ahd"; smoke_rc=$?
    [ "$smoke_rc" -eq 3 ] && { printf '%s\n' "$SMOKE_SQLITE" > "$out/sqlite-problem"; echo "publish-native: $SMOKE_SQLITE" >&2; exit 3; }
    [ "$smoke_rc" -eq 0 ] || { echo "publish-native: the published ahd cannot start its daemon" >&2; exit 2; }
fi

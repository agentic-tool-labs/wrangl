#!/bin/bash
# agent-hierarchy — bin/ah-memory-engram keeps the export header in AH_MEMORY_CACHE_DIR even when the import after it fails (as one
# cut off by ahd's timeout does), so the next run reads the cache and does not export again (ah2-734). A fake engram on PATH, no daemon.
# Usage: bash tests/test-memory-engram.sh   (exits 0 iff all cases pass)

. "$(dirname "$0")/lib-hermetic.sh"
. "$(cd "$(dirname "$0")" && pwd)/lib-test-env.sh"
PLUGIN="$(cd "$(dirname "$0")/.." && pwd)"
T=$(mktemp -d /private/tmp/ahprobe.XXXXXX)
case "$T" in /private/tmp/ahprobe.??????) ;; *) echo "mktemp returned '$T'; aborting" >&2; exit 1;; esac
hermetic_on_exit 'rm -rf "$T"'
export HOME="$T/home" AH_TEST=1; mkdir -p "$HOME" "$T/bin"
PASS=0; FAIL=0
check() {
  local name=$1; shift
  if eval "$@"; then PASS=$((PASS+1)); echo "PASS: $name"; else FAIL=$((FAIL+1)); echo "FAIL: $name"; fi
}

# The fake counts exports; its import fails while $T/import-fails exists.
cat > "$T/bin/engram" <<EOF
#!/bin/sh
case "\$*" in
  *export*) echo x >> "$T/exports"; echo '{"format":"engram-facts","format_version":1,"schema_version":19}';;
  *import*) [ ! -e "$T/import-fails" ] || exit 1;;
esac
exit 0
EOF
chmod +x "$T/bin/engram"
record() { echo '{"kind":"decision","text":"'"$1"'"}' | PATH="$T/bin:$PATH" AH_MEMORY_CACHE_DIR="$2" sh "$PLUGIN/bin/ah-memory-engram" record 2>/dev/null; RC=$?; }
exports() { [ -f "$T/exports" ] && wc -l < "$T/exports" | tr -d ' ' || echo 0; }

touch "$T/import-fails"
record one "$T/cache"
check "a failed import still exits non-zero" '[ $RC = 1 ]'
rm -f "$T/import-fails"
record two "$T/cache"
check "the second run reads the header from the cache: one export in all" '[ $RC = 0 ] && [ "$(exports)" = 1 ] && [ -f "$T/cache/engram-header" ]'

# negative: a cache directory that cannot be made never fails the run; it exports as before
: > "$T/blocker"
record three "$T/blocker/cache"
check "an unwritable cache directory falls back to exporting and exits 0" '[ $RC = 0 ] && [ "$(exports)" = 2 ]'

echo "Results: $PASS passed, $FAIL failed"
[ "$FAIL" = 0 ]

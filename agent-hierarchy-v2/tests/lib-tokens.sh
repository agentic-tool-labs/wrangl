#!/bin/bash
# agent-hierarchy — the size of the machine-wide test token bucket, in one place for tests/with-slot.sh and every runner that sizes
# itself to its grant.
#
#   ah_bucket_capacity   the default pool's capacity B: 0 when the limiter is off (AH_TEST_SLOTS=0 or AH_TEST_TOKENS=0), else the live
#                        level (the file `level` in the pool directory, when it holds a positive integer), else the base
#   ah_bucket_base       the base: AH_TEST_TOKENS, else the legacy AH_TEST_SLOTS, else max(2, ncpu - 2)
#   ah_live_level        the live level, or nothing when the file is absent or is not a positive integer
#   ah_run_cap           the most tokens one run of the default pool may take in a bucket of B: the file `run-cap` in the pool
#                        directory when it holds a positive integer, B when it holds `none`, else floor(3B / 4) but at least 2;
#                        never above B
#                        (`level` and `run-cap` are a copy of the level row of the state database, written only by `ah`; these
#                        functions only read them)
#   ah_bucket_heavy      the tokens a whole-solution or whole-suite run asks for: min(12, ceil(3B / 4)), at least 1. With
#                        AH_TEST_HEAVY_SPLIT=1, one of two heavy runs meant to overlap: min(8, ceil(B / 2)), since two of the larger
#                        grants do not fit in one bucket and would run one after the other. A runner reads it, then unsets it, so the
#                        suites it starts do not inherit it.

ah_ncpu() { sysctl -n hw.ncpu 2>/dev/null || nproc 2>/dev/null || echo 4; }

# AH_SLOTS_DIR, else ahprobe.slots in /private/tmp on macOS, else in /tmp (even where /private/tmp exists, as on some WSL2 hosts)
ah_pool_dir() {
  if [ -n "${AH_SLOTS_DIR:-}" ]; then echo "$AH_SLOTS_DIR"
  elif [ "$(uname -s)" = Darwin ]; then echo /private/tmp/ahprobe.slots
  else echo /tmp/ahprobe.slots; fi
}

# the one line of a pool file, when it is a positive integer
ah_pool_number() { # <file name>
  local v=""
  { read -r v <"$(ah_pool_dir)/$1"; } 2>/dev/null
  case "$v" in ''|*[!0-9]*|0*) return 0 ;; esac
  echo "$v"
}

ah_live_level() { ah_pool_number level; }

ah_bucket_base() {
  local n
  if [ -n "${AH_TEST_TOKENS:-}" ]; then echo "$AH_TEST_TOKENS"; return; fi
  if [ -n "${AH_TEST_SLOTS:-}" ]; then echo "$AH_TEST_SLOTS"; return; fi
  n=$(( $(ah_ncpu) - 2 )); [ "$n" -lt 2 ] && n=2
  echo "$n"
}

ah_bucket_capacity() {
  local live
  if [ "${AH_TEST_SLOTS:-}" = 0 ] || [ "${AH_TEST_TOKENS:-}" = 0 ]; then echo 0; return; fi
  live=$(ah_live_level)
  if [ -n "$live" ]; then echo "$live"; return; fi
  ah_bucket_base
}

ah_run_cap() { # <B>
  local b=$1 cap v=""
  cap=$(ah_pool_number run-cap)
  if [ -z "$cap" ]; then
    { read -r v <"$(ah_pool_dir)/run-cap"; } 2>/dev/null
    if [ "$v" = none ]; then cap=$b; else cap=$(( 3 * b / 4 )); [ "$cap" -lt 2 ] && cap=2; fi
  fi
  [ "$cap" -gt "$b" ] && cap=$b
  echo "$cap"
}

ah_bucket_heavy() { # [B]: the bucket to size for (default ah_bucket_capacity)
  local b k
  b=${1:-$(ah_bucket_capacity)}
  case "$b" in ''|*[!0-9]*) b=2 ;; esac
  if [ "${AH_TEST_HEAVY_SPLIT:-}" = 1 ]; then
    k=$(( (b + 1) / 2 )); [ "$k" -gt 8 ] && k=8
  else
    k=$(( (3 * b + 3) / 4 )); [ "$k" -gt 12 ] && k=12
  fi
  [ "$k" -lt 1 ] && k=1
  echo "$k"
}

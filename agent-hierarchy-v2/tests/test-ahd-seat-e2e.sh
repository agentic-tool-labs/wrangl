#!/bin/bash
# agent-hierarchy — a non-Claude process holds a team's Orchestrator seat end to end (orch-seat slice 3, ah2-847).
# A seat script, started detached so no Claude process is on its line, checks in with --harness and --session, creates a team
# with one member row, briefs it; the member (a `stub` registration, the seat's child) files and sends a real report; the seat's
# due poll rings with that report's prompt; `ah msg next` drains it; the seat removes the member (`untrack --commit`: a stub has
# no pane, so `dismiss` refuses to close it and names untrack) and disbands the team (plan, then --close with its token).
# Asserts: each step's exit code, the seat registration's harness is the flag's name (review finding 6), the prompt names the
# report, and every path in the daemon's registrations is under the test's temp root (no file audit). The seat script calls
# neither /v1/inbox nor /v1/ack (by construction; not asserted at run time).
# Wall time: about 35-75 s; the doorbell rings a report in 20-60 s by design. Hard limit SEAT_E2E_LIMIT_S (240).
# Usage: bash tests/test-ahd-seat-e2e.sh   (exits 0 iff all cases pass; needs AHD_NATIVE_BIN or AH_BIN)

. "$(dirname "$0")/lib-hermetic.sh"
AH_TEST_DAEMON=1
. "$(cd "$(dirname "$0")" && pwd)/lib-test-env.sh"
PLUGIN="$(cd "$(dirname "$0")/.." && pwd)"
LIMIT_S=${SEAT_E2E_LIMIT_S:-240}
T="$(mktemp -d /tmp/ahprobe.XXXXXX)"
case "$T" in /tmp/ahprobe.??????) ;; *) echo "mktemp returned '$T'; aborting" >&2; exit 1;; esac
T="$(cd "$T" && pwd -P)"
export AH_TEST=1
export AH_HOME="$T/ah"
export HOME="$T/home"
export AH_PLUGIN_ROOT="$PLUGIN"
PROJ="$T/proj"; HIER="$PROJ/.claude/ah2"; SOCK="$AH_HOME/run/ahd.sock"
for v in AH_HOME HOME; do case "${!v}" in "$T"/*) ;; *) echo "$v is not under $T; aborting" >&2; exit 1;; esac; done
[ -x "${AH_BIN:-}" ] || { echo "FAIL: needs AHD_NATIVE_BIN or AH_BIN (the ahd under test)"; exit 1; }
mkdir -p "$AH_HOME/run" "$HOME" "$HIER/teams" "$HIER/msgs" "$T/out"
git -C "$PROJ" init -q
git -C "$PROJ" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m init
AH="$PLUGIN/bin/ah"
# no herdr or tmux: a stub that fails every call sits first on PATH, as test-roster-commit.sh does
mkdir -p "$T/nolaunch"; printf '#!/bin/sh\nexit 1\n' >"$T/nolaunch/herdr"; cp "$T/nolaunch/herdr" "$T/nolaunch/tmux"; chmod +x "$T/nolaunch/herdr" "$T/nolaunch/tmux"
export PATH="$T/nolaunch:$PATH"; export AH_TEST_FAKE_BIN="$T/nolaunch"

# test mode first: `ah where` must name the temp home before any other verb runs
WHERE_HOME=$("$AH" where 2>/dev/null | node -e 'try{process.stdout.write(JSON.parse(require("fs").readFileSync(0,"utf8")).home||"")}catch{}')
[ "$WHERE_HOME" = "$AH_HOME" ] || { echo "FAIL: ah where reports home '$WHERE_HOME', not $AH_HOME; nothing run"; exit 1; }

ahd_pid() { node -e 'try{process.stdout.write(String(JSON.parse(require("fs").readFileSync(process.argv[1],"utf8")).pid))}catch{}' "$AH_HOME/run/ahd.json"; }
cleanup() {
  local p
  [ -s "${AH_TEST_TRIPWIRE:-}" ] && { echo "TRIPWIRE:"; cat "$AH_TEST_TRIPWIRE"; }
  [ -f "$T/out/done" ] || { echo "--- seat did not finish; its outputs:"; tail -n 5 "$T"/out/*.out "$T/out/seat.log" 2>/dev/null; }
  for p in $(pgrep -f "$T" 2>/dev/null); do [ "$p" = "$$" ] || ah_signal_ours TERM "$p" "$T"; done
  p=$(ahd_pid); [ -n "$p" ] && ah_signal_ours TERM "$p" "$T"
  sleep 0.5
  for p in $(pgrep -f "$T" 2>/dev/null); do [ "$p" = "$$" ] || ah_signal_ours KILL "$p" "$T"; done
  p=$(ahd_pid); [ -n "$p" ] && ah_signal_ours KILL "$p" "$T"
  rm -rf "$T"
}
hermetic_on_exit cleanup
PASS=0; FAIL=0
check() { local n=$1; shift; if eval "$@"; then PASS=$((PASS+1)); echo "PASS: $n"; else FAIL=$((FAIL+1)); echo "FAIL: $n"; fi; }
rc() { cat "$T/out/$1.rc" 2>/dev/null; }

( cd "$PROJ" && exec "$AH_BIN" --plugin-root "$PLUGIN" serve --ah-home "$AH_HOME" >"$T/out/ahd.out" 2>&1 ) &
for _ in $(seq 1 40); do [ -S "$SOCK" ] && [ -n "$(ahd_pid)" ] && break; sleep 0.25; done
check "daemon up" '[ -S "$SOCK" ]'

# The member: registers itself (its own pid) as a stub for <address>, files the response to <request id>, sends the report.
cat >"$T/member.sh" <<'EOF'
#!/bin/bash
cd "$PROJ" || exit 1
TF="$HIER/teams/ts.json"
BOX=$(node -e 'const c=require("crypto");const tf=process.argv[1];process.stdout.write(process.env.AH_HOME+"/mailbox/ts~"+c.createHash("sha256").update(tf).digest("hex").slice(0,10)+"/ts-imp")' "$TF")
BODY=$(node -e 'process.stdout.write(JSON.stringify({session_id:"stub-imp",addresses:["ts-imp@ts"],boxes:{"ts-imp@ts":process.argv[1]},team_file:process.argv[2],harness:"stub",pid:Number(process.argv[3]),cwd:process.argv[4]}))' "$BOX" "$TF" "$$" "$PROJ")
curl -s -m 20 -o "$OUT/m-reg.json" -w '%{http_code}' --unix-socket "$SOCK" -X POST http://localhost/v1/register -H 'content-type: application/json' -d "$BODY" >"$OUT/m-reg.code"
printf -- '- STATUS: DONE. seat e2e report\n' >"$OUT/m-body.md"
"$AH" msg fill --id "$1" --from implementor --body-file "$OUT/m-body.md" --cwd "$PROJ" >"$OUT/m-fill.out" 2>&1; echo $? >"$OUT/m-fill.rc"
"$AH" msg send orchestrator@ts --kind report --ref "$1" --cwd "$PROJ" >"$OUT/m-send.out" 2>&1; echo $? >"$OUT/m-send.rc"
# stays alive until the seat has drained, so its registration is live and no member-down alarm rings first
for _ in $(seq 1 200); do [ -f "$OUT/drained" ] && break; sleep 1; done
EOF

# The seat: this script's own process is the seat pid; every ah call below is its descendant.
cat >"$T/seat.sh" <<'EOF'
#!/bin/bash
cd "$PROJ" || exit 1
step() { local n=$1; shift; "$AH" "$@" >"$OUT/$n.out" 2>&1; echo $? >"$OUT/$n.rc"; }
step checkin roster checkin --orchestrator-pid "$$" --harness codex-x --session seat-e2e --cwd "$PROJ"
step create roster create --commit --verified '[{"role":"implementor","name":"ts-imp","route":"peer"}]' --transport terminal --roster-level repo --team ts --cwd "$PROJ"
curl -s -m 10 --unix-socket "$SOCK" http://localhost/v1/inspect/registrations >"$OUT/regs.json"
printf -- '- goal: answer with a report\n' >"$OUT/brief.md"
step brief msg new --type request --to implementor --to-name ts-imp --from orchestrator --slug seatbrief --title "seat brief" --team ts --body-file "$OUT/brief.md" --cwd "$PROJ"
ID=$(grep -oE '[0-9]{8}-[0-9]{6}-[a-z0-9]{4}' "$OUT/brief.out" | head -1)
echo "$ID" >"$OUT/id"
# the due poll, as the mod runs it: every 5 s, state carried, each answer's ids reported handed on the next poll, until an
# answer's prompt names the report's entry. The poll is the seat's heartbeat: a report sent before
# the first poll is routed to fallback and rang only after about 155 s in one run, so the member reports after it to bound wall time.
STATE=""; HANDED="{}"; ENTRY=""
for i in $(seq 1 30); do
  if [ "$i" = 2 ]; then
    bash "$T/member.sh" "$ID" &
    for _ in $(seq 1 60); do [ -f "$OUT/m-send.rc" ] && break; sleep 1; done
    ENTRY=$(grep -oE '[0-9]{8}-[0-9]{6}-[a-z0-9]{4}' "$OUT/m-send.out" | head -1)
  fi
  REQ=$(node -e 'const o={session:"seat-e2e",now:Date.now(),poll_ms:5000,mod_build:1,hierarchy_dir:process.argv[1],handed:JSON.parse(process.argv[3])};if(process.argv[2])o.state=process.argv[2];process.stdout.write(JSON.stringify(o))' "$HIER" "$STATE" "$HANDED")
  printf '%s' "$REQ" | "$AH" msg due --json --cwd "$PROJ" >"$OUT/due.json" 2>"$OUT/due.err"
  { cat "$OUT/due.json"; echo; } >>"$OUT/due.log"
  STATE=$(node -e 'try{process.stdout.write(JSON.parse(require("fs").readFileSync(process.argv[1],"utf8")).state||"")}catch{}' "$OUT/due.json")
  HANDED=$(node -e 'const fs=require("fs");const h=JSON.parse(process.argv[2]);try{const a=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));if(a.prompt)for(const id of a.ids||[])h[id]??=["pending",Date.now()]}catch{}process.stdout.write(JSON.stringify(h))' "$OUT/due.json" "$HANDED")
  node -e 'const a=JSON.parse(require("fs").readFileSync(process.argv[1],"utf8"));process.exit(process.argv[2]&&typeof a.prompt==="string"&&a.prompt.includes(process.argv[2])?0:1)' "$OUT/due.json" "$ENTRY" 2>/dev/null && { cp "$OUT/due.json" "$OUT/rang.json"; break; }
  sleep 5
done
step next msg next --team ts --cwd "$PROJ"
touch "$OUT/drained"
wait
# a stub member has no pane, so `dismiss` refuses to close it and names `untrack --commit`, the owner verb that prunes its record
step dismiss roster untrack ts-imp --commit --team ts --cwd "$PROJ"
step disband-plan roster disband --team ts --cwd "$PROJ"
TOKEN=$(node -e 'try{process.stdout.write(JSON.parse(require("fs").readFileSync(process.argv[1],"utf8")).close_token||"")}catch{}' "$OUT/disband-plan.out")
step disband roster disband --close --confirm --plan-token "$TOKEN" --team ts --cwd "$PROJ"
step teams roster teams --json --cwd "$PROJ"
touch "$OUT/done"
EOF

# detached: the subshell exits at once, so the seat's parent is pid 1 (or the CI's reaper) and no Claude process is on its line
( env -u CLAUDE_PID -u CLAUDE_CODE_SESSION_ID -u WRANGL_TEAM_FILE -u AH_MEMBER_NAME T="$T" OUT="$T/out" PROJ="$PROJ" HIER="$HIER" SOCK="$SOCK" AH="$AH" \
    nohup bash "$T/seat.sh" >"$T/out/seat.log" 2>&1 & )
START=$SECONDS
while [ ! -f "$T/out/done" ] && [ $((SECONDS - START)) -lt "$LIMIT_S" ]; do sleep 1; done
echo "seat run: $((SECONDS - START)) s"

check "the seat checks in with --harness" '[ "$(rc checkin)" = 0 ] && grep -q "\"adopted_by\": \"harness\"" "$T/out/checkin.out"'
check "the seat creates its team" '[ "$(rc create)" = 0 ]'
check "the seat registration names harness codex-x" 'node -e "const r=JSON.parse(require(\"fs\").readFileSync(process.argv[1],\"utf8\")).registrations.find(x=>x.session_id===\"seat-e2e\");process.exit(r&&r.harness===\"codex-x\"&&r.addresses.includes(\"orchestrator@ts\")?0:1)" "$T/out/regs.json"'
check "the seat briefs its member" '[ "$(rc brief)" = 0 ] && [ -n "$(cat "$T/out/id" 2>/dev/null)" ]'
check "the stub member registers and sends a report" '[ "$(cat "$T/out/m-reg.code" 2>/dev/null)" = 200 ] && [ "$(rc m-fill)" = 0 ] && [ "$(rc m-send)" = 0 ]'
check "the due poll rings with the report" '[ -f "$T/out/rang.json" ]'
check "ah msg next drains the report" '[ "$(rc next)" = 0 ] && grep -q "$(cat "$T/out/id")" "$T/out/next.out"'
check "the seat dismisses its member" '[ "$(rc dismiss)" = 0 ]'
check "the seat disbands its team" '[ "$(rc disband)" = 0 ] && grep -q "\"closed\": true" "$T/out/disband.out" && node -e "process.exit(JSON.parse(require(\"fs\").readFileSync(process.argv[1],\"utf8\")).teams.length===0?0:1)" "$T/out/teams.out"'
check "every registration path is under the temp root" 'node -e "const fs=require(\"fs\");const r=JSON.parse(fs.readFileSync(process.argv[1],\"utf8\")).registrations;const t=process.argv[2]+\"/\";process.exit(r.length>0&&r.every(x=>[x.team_file,x.cwd,...Object.values(x.team_files||{})].filter(Boolean).every(p=>p.startsWith(t)))?0:1)" "$T/out/regs.json" "$T"'
if [ "$FAIL" -gt 0 ]; then for f in checkin create brief m-fill m-send next dismiss disband; do echo "--- $f (rc $(rc "$f")):"; head -c 1500 "$T/out/$f.out" 2>/dev/null; echo; done; echo "--- report entry: $(grep -oE '[0-9]{8}-[0-9]{6}-[a-z0-9]{4}' "$T/out/m-send.out" 2>/dev/null | head -1)"; echo "--- due answers:"; head -c 3000 "$T/out/due.log" 2>/dev/null; echo "--- due stderr:"; head -c 800 "$T/out/due.err" 2>/dev/null; echo; fi

echo "seat-e2e: $PASS passed, $FAIL failed"
[ "$FAIL" -eq 0 ]

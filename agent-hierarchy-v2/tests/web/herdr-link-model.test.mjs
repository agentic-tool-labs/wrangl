// The ah2 herdr mod's link to ah (herdr-http-link.md): where ah runs (target-model.js) and how a copy reaches it.
import { test } from "node:test";
import assert from "node:assert/strict";
import { targetOf, runnerOf, paneOf, UNRESOLVED, CHECKING } from "../../herdr-desktop/mods/ah2/target-model.js";
import { readFileSync, mkdtempSync, mkdirSync, writeFileSync, rmSync } from "node:fs";
import { execFileSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";

// The sh command lines target-model.js runs ah through on this computer off Windows (ah2-990), written out here so a change to them is seen.
const OR_PREFIX_AH = 'command -v ah >/dev/null 2>&1 || PATH="$HOME/.local/bin:$PATH"; ';
const VIA_PREFIX = 'command -v "$0" >/dev/null 2>&1 || PATH="$HOME/.local/bin:$PATH"; exec "$0" "$@"';
import { terminalFinder, qaModel, sendAnswer, NO_REPLY, readThread, pollExec } from "../../herdr-desktop/mods/ah2/model.js";
import { readItemLog } from "../../herdr-desktop/mods/ah2/board-model.js";
import { Link, UNREACHABLE, NO_ANSWER, TOO_OLD, pollQuery, eventsArgs, eventsQuery, STREAM_TOO_OLD, STREAM_IDLE_MS, NO_WEBSOCKET } from "../../herdr-desktop/mods/ah2/link-model.js";

const fixture = JSON.parse(readFileSync(new URL("../../herdr-desktop/fixture/events.json", import.meta.url), "utf8"));
// the fixture's single-choice decision card (as herdr-qa-model.test.mjs uses)
const sendCard = () => qaModel(new Map(fixture.slices.map((s) => [s.id, s])), Date.parse(fixture.observed_at)).teams[0].cards[2];

const HERE = { name: null, layout: "ready" };
const M = (name) => ({ name, layout: "ready" });

test("the resolver picks the target: platform x machines x setting, unresolved included", () => {
  const kind = (o) => {
    const t = targetOf(o);
    return t.kind === "machine" ? `machine ${t.name}` : t.kind === "wsl" ? `wsl ${t.distro ?? "default"}` : t.kind;
  };
  const cases = [
    // auto off Windows: this computer, whatever machines herdr lists
    [{ platform: "macos", machines: [HERE] }, "local"],
    [{ platform: "linux", machines: [HERE, M("box")] }, "local"],
    [{ platform: "macos", machines: [HERE, M("a"), M("b")] }, "local"],
    // auto on Windows: the one machine, else WSL; two machines are never guessed between, and no WSL is unresolved
    [{ platform: "windows", machines: [HERE, M("wsl")] }, "machine wsl"],
    [{ platform: "windows", machines: [HERE] }, "wsl default"],
    [{ platform: "windows", machines: [] }, "wsl default"],
    [{ platform: "windows", machines: [HERE, M("a"), M("b")] }, "unresolved"],
    [{ platform: "windows", machines: [HERE], wsl: false }, "unresolved"],
    [{ platform: "windows", machines: [HERE, M("")] }, "wsl default"],
    // the setting wins on every platform
    [{ platform: "windows", machines: [HERE, M("a"), M("b")], setting: "machine:b" }, "machine b"],
    [{ platform: "windows", machines: [HERE, M("a")], setting: "local" }, "local"],
    [{ platform: "windows", machines: [HERE], setting: "wsl:Ubuntu" }, "wsl Ubuntu"],
    [{ platform: "windows", machines: [HERE], setting: "wsl:", wsl: false }, "wsl default"],
    [{ platform: "macos", machines: [HERE], setting: "machine:box" }, "machine box"],
    [{ platform: "windows", machines: [HERE, M("a")], setting: "auto" }, "machine a"],
    [{ platform: "windows", machines: [HERE, M("a")], setting: "machine:" }, "machine a"],
  ];
  for (const [o, want] of cases) assert.equal(kind(o), want, JSON.stringify(o));
});

test("a runner runs ah where the target is, and says why when it cannot", async () => {
  const calls = [];
  const exec = async (cmd, args, opts) => (calls.push([cmd, args, opts]), { code: 0, stdout: "", stderr: "" });
  const read = async (path, opts) => (calls.push(["read", path, opts]), "text");
  const one = async (t, go) => {
    calls.length = 0;
    await go(runnerOf(exec, read, t, { platform: "windows" }));
    return calls[0];
  };
  const ahWhere = (r) => r.exec("ah", ["where"], { timeout: 10000 });
  assert.deepEqual(await one({ kind: "local" }, ahWhere), ["ah", ["where"], { timeout: 10000 }]);
  assert.deepEqual(await one({ kind: "machine", name: "m" }, ahWhere), ["ah", ["where"], { timeout: 10000, on: "m" }]);
  // ah2-1132: on WSL ah and ahd go through sh, as on this computer, since `wsl.exe --exec` starts no login shell
  assert.deepEqual(await one({ kind: "wsl", distro: "Ubuntu" }, ahWhere), ["wsl.exe", ["-d", "Ubuntu", "--exec", "sh", "-c", VIA_PREFIX, "ah", "where"], { timeout: 10000 }]);
  assert.deepEqual(await one({ kind: "wsl", distro: null }, ahWhere), ["wsl.exe", ["--exec", "sh", "-c", VIA_PREFIX, "ah", "where"], { timeout: 10000 }]);
  assert.deepEqual(await one({ kind: "wsl", distro: null }, (r) => r.exec("ahd", ["ui", "start"])), ["wsl.exe", ["--exec", "sh", "-c", VIA_PREFIX, "ahd", "ui", "start"], {}]);
  // the nearest input that must not match: another command on WSL keeps its plain argv
  assert.deepEqual(await one({ kind: "wsl", distro: null }, (r) => r.exec("cat", ["--", "/h/x"])), ["wsl.exe", ["--exec", "cat", "--", "/h/x"], {}]);
  // in neither place, sh in the distro exits 127: a rejection, as on this computer; another command's 127 is its own result
  const wsl127 = (cmd) => runnerOf(async () => ({ code: 127, stdout: "", stderr: "" }), read, { kind: "wsl", distro: null }).exec(cmd, []);
  await assert.rejects(wsl127("ah"), /ah: No such file or directory/);
  assert.equal((await wsl127("cat")).code, 127);
  assert.deepEqual(await one({ kind: "machine", name: "m" }, (r) => r.read("/h/CHANGELOG.md")), ["read", "/h/CHANGELOG.md", { on: "m" }]);
  // a WSL read: cat in the distro, `--` before the path; stdout on code 0, null on any other code
  const catCalls = [];
  const cat = (code) => async (cmd, args, opts) => (catCalls.push([cmd, args, opts]), { code, stdout: code === 0 ? "text" : "", stderr: "" });
  assert.equal(await runnerOf(cat(0), read, { kind: "wsl", distro: "Ubuntu" }).read("/h/x"), "text");
  assert.equal(await runnerOf(cat(1), read, { kind: "wsl", distro: null }).read("/h/x"), null, "a missing file reads as null");
  assert.deepEqual(catCalls, [
    ["wsl.exe", ["-d", "Ubuntu", "--exec", "cat", "--", "/h/x"], { timeout: 10000 }],
    ["wsl.exe", ["--exec", "cat", "--", "/h/x"], { timeout: 10000 }],
  ]);
  // install: Windows to a remote target converts herdr's home with wslpath; this computer runs it unchanged
  const wslInstall = await one({ kind: "wsl", distro: null }, (r) => r.install("C:\\h", { timeout: 60000 }));
  assert.deepEqual(wslInstall, ["wsl.exe", ["--exec", "sh", "-c", `${OR_PREFIX_AH}HERDR_APP_HOME="$(wslpath -u "$1")" exec ah herdr install`, "sh", "C:\\h"], { timeout: 60000 }]);
  // the nearest input that must not match: a herdr machine from Windows keeps its install line without the prefix
  const machineInstall = await one({ kind: "machine", name: "m" }, (r) => r.install("C:\\h", {}));
  assert.deepEqual(machineInstall, ["sh", ["-c", 'HERDR_APP_HOME="$(wslpath -u "$1")" exec ah herdr install', "sh", "C:\\h"], { on: "m" }]);
  calls.length = 0;
  await runnerOf(exec, read, { kind: "machine", name: "m" }, { platform: "macos" }).install("/h", {});
  assert.deepEqual(calls[0], ["sh", ["-c", `${OR_PREFIX_AH}HERDR_APP_HOME="$1" exec ah herdr install`, "sh", "/h"], {}], "off Windows the install runs on this computer, home unconverted");
  calls.length = 0;
  await runnerOf(exec, read, { kind: "local" }, { platform: "macos" }).install("/h", {}, ["--replace-layout"]);
  assert.deepEqual(calls[0], ["sh", ["-c", `${OR_PREFIX_AH}HERDR_APP_HOME="$1" exec ah herdr install --replace-layout`, "sh", "/h"], {}], "the Settings button's flag is appended");

  // the reasons a view shows
  const reason = (p) => p.then(() => "ok", (e) => e.down ?? `no reason: ${e.message}`);
  assert.equal(await reason(runnerOf(exec, read, { kind: "unresolved" }).exec("ah", [])), UNRESOLVED);
  const dead = async () => { throw new Error("can't start wsl.exe"); };
  assert.equal(await reason(runnerOf(dead, read, { kind: "wsl", distro: "Ubuntu", auto: false }).exec("ah", [])), "WSL is not running (Ubuntu)");
  assert.equal(await reason(runnerOf(dead, read, { kind: "machine", name: "m" }).exec("ah", [])), "WSL is not running (m)");
  let missing = 0;
  assert.equal(await reason(runnerOf(dead, read, { kind: "wsl", distro: null, auto: true }, { onMissingWsl: () => missing++ }).exec("ah", [])), UNRESOLVED);
  assert.equal(missing, 1, "auto WSL with no wsl.exe makes the next target unresolved");
  // the nearest inputs that must keep their own error: a timeout, and this computer
  const slow = async () => { throw new Error("ah took longer than 10 s and was stopped"); };
  assert.equal(await reason(runnerOf(slow, read, { kind: "wsl", distro: "Ubuntu" }).exec("ah", [])), "no reason: ah took longer than 10 s and was stopped");
  assert.equal(await reason(runnerOf(dead, read, { kind: "local" }).exec("ah", [])), "no reason: can't start wsl.exe");
});

test("in a herdr check a runner runs no ah and reads no file, whatever the target (b102)", async () => {
  const calls = [];
  const exec = async (...a) => (calls.push(a), { code: 0, stdout: "", stderr: "" });
  const read = async (...a) => (calls.push(a), "text");
  const reason = (p) => p.then(() => "ok", (e) => e.down ?? `no reason: ${e.message}`);
  let missing = 0;
  const targets = [{ kind: "local" }, { kind: "machine", name: "m" }, { kind: "wsl", distro: "Ubuntu", auto: false }, { kind: "wsl", distro: null, auto: true }, { kind: "unresolved" }];
  for (const t of targets) {
    const r = runnerOf(exec, read, t, { platform: "windows", check: true, onMissingWsl: () => missing++ });
    assert.equal(await reason(r.exec("ah", ["where"])), CHECKING, `exec ${t.kind}`);
    assert.equal(await reason(r.install("/h", {})), CHECKING, `install ${t.kind}`);
    assert.equal(await r.read("/h/CHANGELOG.md"), null, `read ${t.kind}`);
  }
  assert.deepEqual(calls, [], "herdr's exec and readTextFile are never called");
  assert.equal(missing, 0, "auto WSL: nothing ran, so onMissingWsl is not told");
  // the nearest input that must not match: check false runs as today
  await runnerOf(exec, read, { kind: "local" }, { platform: "windows", check: false }).exec("ah", ["where"]);
  assert.deepEqual(calls, [["ah", ["where"], {}]]);
});

test("on this computer off Windows, ah and ahd missing from PATH are found in ~/.local/bin (ah2-990)", async () => {
  const calls = [];
  const exec = async (cmd, args, opts) => (calls.push([cmd, args, opts]), { code: 0, stdout: "", stderr: "" });
  const local = (platform) => runnerOf(exec, async () => "text", { kind: "local" }, { platform });
  await local("linux").exec("ah", ["where"], { timeout: 10000 });
  await local("macos").exec("ahd", ["ui", "start"]);
  assert.deepEqual(calls, [["sh", ["-c", VIA_PREFIX, "ah", "where"], { timeout: 10000 }], ["sh", ["-c", VIA_PREFIX, "ahd", "ui", "start"], {}]]);
  // the nearest inputs that must not match: another command here, ah on Windows, ah on a herdr machine
  calls.length = 0;
  await local("linux").exec("cat", ["--", "/h/x"]);
  await local("windows").exec("ah", ["where"]);
  await runnerOf(exec, async () => "text", { kind: "machine", name: "m" }, { platform: "linux" }).exec("ah", ["where"]);
  assert.deepEqual(calls, [["cat", ["--", "/h/x"], {}], ["ah", ["where"], {}], ["ah", ["where"], { on: "m" }]]);
  // a platform herdr has not told yet (null, the default) is not Windows: the sh line
  calls.length = 0;
  await runnerOf(exec, async () => "text", { kind: "local" }).exec("ah", ["where"]);
  assert.deepEqual(calls, [["sh", ["-c", VIA_PREFIX, "ah", "where"], {}]]);
  // in neither place, sh exits 127: a rejection, which the poll reads as ah not being on Herdr's PATH
  const exits = (code) => runnerOf(async () => ({ code, stdout: "", stderr: "" }), async () => "text", { kind: "local" }, { platform: "linux" });
  await assert.rejects(exits(127).exec("ah", ["where"]), { message: "ah: No such file or directory" });
  await assert.rejects(pollExec(() => exits(127).exec("ah", ["where"]), async () => new Promise(() => {}), 35000, { abandoned: 0 }), { message: "ah is not on Herdr's PATH" });
  // the nearest inputs that must not match: another failing exit of ah, and 127 from a command that is not run through sh
  assert.equal((await exits(1).exec("ah", ["where"])).code, 1);
  assert.equal((await exits(127).exec("cat", ["--", "/h/x"])).code, 127);

  // the command line itself, in a real sh: a home whose .local/bin holds ah, and a PATH that does or does not hold another ah
  const home = mkdtempSync(join(tmpdir(), "ahprobe."));
  try {
    const stub = (dir, says) => {
      mkdirSync(dir, { recursive: true });
      writeFileSync(join(dir, "ah"), `#!/bin/sh\necho "${says} $*"\n`, { mode: 0o755 });
    };
    stub(join(home, ".local/bin"), "prefix");
    stub(join(home, "onpath"), "path");
    const sh = (PATH, args) => execFileSync("sh", ["-c", ...args], { env: { HOME: home, PATH }, encoding: "utf8" }).trim();
    assert.equal(sh("/usr/bin:/bin", [VIA_PREFIX, "ah", "where", "a b"]), "prefix where a b", "not on PATH: the one in ~/.local/bin, arguments kept");
    assert.equal(sh(`${join(home, "onpath")}:/usr/bin:/bin`, [VIA_PREFIX, "ah", "where"]), "path where", "on PATH: that one runs (nearest non-match)");
    assert.equal(sh("/usr/bin:/bin", [`${OR_PREFIX_AH}HERDR_APP_HOME="$1" exec ah herdr install`, "sh", "/h"]), "prefix herdr install", "the install line too");
  } finally {
    rmSync(home, { recursive: true, force: true });
  }
});

test("on a herdr machine target, a terminal's M/ prefix is stripped to match ah's pane id", () => {
  const terms = [{ address: "box/t4", state: "live", labels: {} }, { address: "t9", state: "live", labels: {} }];
  assert.equal(paneOf({ kind: "machine", name: "box" }, "box/t4"), "t4");
  assert.equal(paneOf({ kind: "machine", name: "box" }, "boxer/t4"), "boxer/t4", "another machine's prefix is not stripped");
  assert.equal(paneOf({ kind: "local" }, "box/t4"), "box/t4");
  assert.equal(terminalFinder(terms, { kind: "machine", name: "box" })({ pane: "t4", name: "x" }), "box/t4", "focus gets the address terminals() gave");
  assert.equal(terminalFinder(terms, { kind: "local" })({ pane: "t4", name: "x" }), null);
  assert.equal(terminalFinder(terms)({ pane: "t9", name: "x" }), "t9");
});

// ---- the link (link-model.js) against a stub fetch and a stub runner ----

const REPLY = { epoch: "e1", seq: 3, slices: [] };
// A stub world: `bridge(url, init)` answers fetch; `where` is what `ah where` reports; `lease` what `ahd ui start` does.
function world({ bridge, where = { live: true, port: 4100 }, lease = { code: 0 }, kind = "local", fetchOk = true } = {}) {
  const w = { calls: [], fetches: [], slept: [], clock: 0, where, lease };
  const exec = async (cmd, args) => {
    w.calls.push([cmd, ...args].join(" "));
    if (cmd === "ah" && args[0] === "where") return { code: 0, stdout: JSON.stringify({ binary: {}, ui: w.where }), stderr: "" };
    if (cmd === "ahd") return { stdout: "", stderr: "", ...w.lease, ...(w.lease.code === 0 ? (w.where = { live: true, port: w.where.port ?? 4100 }, {}) : {}) };
    return { code: 0, stdout: JSON.stringify(REPLY), stderr: "" };
  };
  const target = kind === "wsl" ? { kind: "wsl", distro: "Ubuntu" } : { kind: "local" };
  w.link = new Link({
    fetch: fetchOk ? async (url, init) => { w.fetches.push([init?.method ?? "GET", url]); return bridge(url, init); } : undefined,
    runner: () => ({ target, exec }),
    // the 2 s wait passes at once; a request's deadline never comes (the stub always answers first)
    sleep: (ms) => (w.slept.push(ms), ms <= 2000 ? Promise.resolve() : new Promise(() => {})),
    backoff: [2000, 4000, 8000, 16000, 30000],
    now: () => w.clock,
  });
  w.poll = () => w.link.poll({ sub: "view:summary", since: 3, epoch: "e1", wait: "25" }, 35000, { abandoned: 0 }).then((r) => r, (e) => ({ down: e.message }));
  w.execPolls = () => w.calls.filter((c) => c.startsWith("ah view events")).length;
  return w;
}
const reply = (status, body) => ({ status, text: async () => (typeof body === "string" ? body : JSON.stringify(body)) });
const refused = () => { throw new Error("fetching http://127.0.0.1:4100/ failed: error sending request: tcp connect error: Connection refused (os error 61)"); };

test("a good reply comes over the bridge with ah's own query, and no exec poll", async () => {
  const w = world({ bridge: () => reply(200, REPLY) });
  assert.deepEqual(await w.poll(), REPLY);
  assert.deepEqual(w.fetches, [["GET", "http://127.0.0.1:4100/ui/v1/view?path=%2Fevents&since=3&epoch=e1&wait=20&sub=view%3Asummary"]],
    "a long-poll waits 20 s over HTTP, inside herdr's fixed 30 s");
  await w.link.poll({ sub: "view:summary", since: 0, epoch: null, wait: "0" }, 10000, { abandoned: 0 });
  assert.equal(w.fetches.at(-1)[1], "http://127.0.0.1:4100/ui/v1/view?path=%2Fevents&since=0&wait=0&sub=view%3Asummary", "wait=0 stays 0");
  assert.deepEqual(w.calls, ["ah where"]);
  assert.deepEqual(await w.poll(), REPLY);
  assert.deepEqual(w.calls, ["ah where"], "the port is kept: no second discovery");
});

test("a changed sub list keeps the cursor and sends only its added tokens as fresh, over the bridge and through ah", async () => {
  const st = { seq: 9, epoch: "e1" };
  const { q, timeout } = pollQuery(["view:summary", "team:d/t", "list:feed:x"], "view:summary,team:d/t", st, "25");
  assert.deepEqual(q, { sub: "view:summary,team:d/t,list:feed:x", fresh: "list:feed:x", since: 9, epoch: "e1", wait: "0" }, "cursor kept, not 0");
  assert.equal(timeout, 10000);
  const w = world({ bridge: () => reply(200, REPLY) });
  await w.link.poll(q, timeout, { abandoned: 0 });
  assert.equal(w.fetches.at(-1)[1], "http://127.0.0.1:4100/ui/v1/view?path=%2Fevents&since=9&epoch=e1&wait=0&sub=view%3Asummary%2Cteam%3Ad%2Ft%2Clist%3Afeed%3Ax&fresh=list%3Afeed%3Ax");
  assert.deepEqual(eventsArgs(q), ["view", "events", "--sub", q.sub, "--fresh", "list:feed:x", "--since", "9", "--wait", "0", "--epoch", "e1"]);
});

test("an ah older than --fresh (exit 2): the poll is asked again at once in the old form, and the link keeps that form", async () => {
  const asked = [];
  const exec = async (cmd, args) => {
    asked.push(args.join(" "));
    return args.includes("--fresh") ? { code: 2, stdout: "", stderr: "ah view: usage: ah view events --sub <id,…>" } : { code: 0, stdout: JSON.stringify(REPLY), stderr: "" };
  };
  const link = new Link({ fetch: undefined, runner: () => ({ target: { kind: "local" }, exec }), sleep: () => new Promise(() => {}), backoff: [2000] });
  const q = { sub: "a,b", fresh: "b", since: 9, epoch: "e1", wait: "0" };
  assert.deepEqual(await link.poll(q, 10000, { abandoned: 0 }), REPLY);
  assert.deepEqual(asked, ["view events --sub a,b --fresh b --since 9 --wait 0 --epoch e1", "view events --sub a,b --since 0 --wait 0 --epoch e1"]);
  await link.poll({ ...q, sub: "a,b,c", fresh: "c" }, 10000, { abandoned: 0 });
  assert.equal(asked.at(-1), "view events --sub a,b,c --since 0 --wait 0 --epoch e1", "remembered: no second try of --fresh");
  // negative: exit 2 from a poll without --fresh is not this case and fails as before
  const plain = new Link({ fetch: undefined, runner: () => ({ target: { kind: "local" }, exec: async () => ({ code: 2, stdout: "", stderr: "ah view: usage" }) }), sleep: () => new Promise(() => {}), backoff: [2000] });
  await assert.rejects(plain.poll({ ...q, fresh: "" }, 10000, { abandoned: 0 }));
  assert.equal(plain.noFresh, false);
});

// ---- the stream (desk-stream P2) against a stub of Herdr's WebSocket ----

// Herdr's socket as websocket.rs has it: a second read() while one is pending is refused (recorded, so the test fails on it).
function stubSocket({ refuse } = {}) {
  const s = { writes: [], doubleRead: false, pending: null, closed: false };
  const sock = {
    read() {
      if (s.pending) s.doubleRead = true;
      return new Promise((resolve, reject) => { s.pending = { resolve, reject }; });
    },
    write: async (text) => { s.writes.push({ msg: JSON.parse(text), readPending: !!s.pending }); await s.held; }, // held: a write not yet resolved
    close: async () => { s.closed = true; s.pending?.reject(new Error("WebSocket closed by this endpoint")); s.pending = null; },
  };
  s.push = (doc) => { const p = s.pending; s.pending = null; p.resolve(JSON.stringify(doc)); };
  s.WS = { connect: async (url) => { s.url = url; if (refuse) throw new Error(refuse); return sock; } };
  return s;
}
const tick = () => new Promise((r) => setTimeout(r, 0));

test("a stream resumes at the cursor only over confirmed tokens, sends each change as one diff while a read is pending, never reads twice", async () => {
  const s = stubSocket();
  const link = new Link({ fetch: async () => {}, runner: () => ({ target: { kind: "local" }, exec: async () => ({ code: 0, stdout: "{}" }) }), sleep: () => new Promise(() => {}), backoff: [2000], ws: () => s.WS });
  link.runnerNow(); // the target, as a poll learns it first
  link.port = 4100;
  let list = ["a", "b", "c"];
  const frames = [];
  const view = { st: { seq: 5, epoch: "e1" }, subs: () => list };
  const run = () => {
    let idle;
    const idleP = new Promise((r) => { idle = r; });
    const ran = link.stream(view, (doc, key) => { frames.push(key); }, (ms) => (ms === STREAM_IDLE_MS ? idleP : new Promise(() => {})));
    return { ran, idle }; // idle(): no frame for 30 s, ahd is taken as hung
  };
  const firsts = () => s.writes.filter((w) => "since" in w.msg).map((w) => w.msg.since);

  link.confirmed = new Set(["a", "b", "c"]); // a poll answered the whole set
  let r = run();
  await tick();
  assert.equal(s.url, "ws://127.0.0.1:4100/ui/v1/stream");
  assert.deepEqual(s.writes[0].msg, { op: "sub", since: 5, epoch: "e1", add: ["a", "b", "c"], remove: [] }, "every token confirmed: the held cursor");
  s.push({ epoch: "e1", seq: 6, slices: [] });
  await tick();
  list = ["a", "c", "d"];
  s.push({ epoch: "e1", seq: 7, slices: [] });
  await tick();
  assert.deepEqual(s.writes.at(-1), { msg: { op: "sub", add: ["d"], remove: ["b"] }, readPending: true }, "one diff, written while a read is pending");
  assert.deepEqual(frames, ["a,b,c", "a,b,c"], "each frame answers the set sent before it");
  r.idle(); // the drop comes before any frame confirms d
  assert.equal(await r.ran, 2);
  await tick(); // the close follows the last write
  assert.ok(s.closed);

  r = run(); // row 1: a token added just before a drop
  await tick();
  assert.deepEqual(firsts(), [5, 0], "d unconfirmed: the whole set from 0");
  s.push({ epoch: "e1", seq: 8, slices: [] });
  await tick();
  r.idle();
  await r.ran;

  list = ["a", "c", "d", "e"]; // row 2: a token added while disconnected
  r = run();
  await tick();
  assert.deepEqual(firsts(), [5, 0, 0]);
  s.push({ epoch: "e1", seq: 9, slices: [] });
  await tick();
  r.idle();
  await r.ran;

  r = run(); // all confirmed again: the cursor once more
  await tick();
  assert.deepEqual(firsts(), [5, 0, 0, 5]);
  r.idle();
  await r.ran;
  assert.equal(s.doubleRead, false, "never a second read while one is pending");
  assert.equal(link.resub, null);
});

test("a token is confirmed by the frame whose `applied` covers its message, not by the first frame after its write", async () => {
  // one copy whose set grows by `added` after its first frame: what a drop after `then`'s frames leaves
  const run = async (added, then, reply = () => {}) => {
    const s = stubSocket();
    const link = new Link({ fetch: async () => {}, runner: () => ({ target: { kind: "local" }, exec: async () => ({ code: 0, stdout: "{}" }) }), sleep: () => new Promise(() => {}), backoff: [2000], ws: () => s.WS });
    link.runnerNow();
    link.port = 4100;
    let list = ["a"];
    const keys = [];
    const view = { st: { seq: 5, epoch: "e1" }, subs: () => list };
    const start = () => {
      let idle;
      const idleP = new Promise((r) => { idle = r; });
      const ran = link.stream(view, (doc, key) => { keys.push(key); return reply(doc); }, () => idleP);
      return async () => { idle(); await ran; await tick(); };
    };
    let written;
    s.held = new Promise((r) => { written = r; });
    let drop = start();
    await tick();
    s.push({ epoch: "e1", seq: 6, slices: [], applied: 1 }); // before the write's continuation has run
    await tick();
    written();
    assert.deepEqual(keys, ["a"], "applied 1: the full key on the first frame");
    list = ["a", ...added];
    link.resub();
    await tick(); // written
    for (const applied of then) {
      s.push({ epoch: "e1", seq: 7, slices: [], applied });
      await tick();
    }
    await drop();
    const n = s.writes.length;
    drop = start();
    await tick();
    const since = s.writes[n].msg.since;
    await drop();
    return { keys, since, sent: n };
  };

  const early = await run(["d"], [1]);
  assert.deepEqual([early.keys.at(-1), early.since], ["a", 0], "built before d was read: d is not confirmed, the set goes from 0");
  const covered = await run(["d"], [1, 2]);
  assert.deepEqual([covered.keys.at(-1), covered.since], ["a,d", 5], "built after: the held cursor");

  const hidden = await run(["d"], [2], (doc) => doc.applied < 2);
  assert.equal(hidden.since, 0, "a frame the copy did not apply (false) confirms nothing");

  const [x, y] = ["x".repeat(1.5 * 1024 * 1024), "y".repeat(1.5 * 1024 * 1024)]; // two messages
  const part = await run([x, y], [2]);
  assert.equal(part.sent, 3);
  assert.ok(part.keys.at(-1) === `a,${x}`, "part 1 of a split set confirms its own tokens only");
  assert.equal(part.since, 0);
});

test("a sub change inside the 100 ms redraw window is sent by one trailing check", () => {
  let t = 0;
  const link = new Link({ fetch: async () => {}, runner: () => ({ target: { kind: "local" }, exec: async () => ({}) }), sleep: () => new Promise(() => {}), backoff: [2000], now: () => t });
  let checks = 0;
  const timers = [];
  link.resub = () => { checks++; };
  const later = (ms, fn) => timers.push({ ms, fn });
  link.resubSoon(later);
  assert.equal(checks, 1);
  t = 40;
  link.resubSoon(later);
  t = 60;
  link.resubSoon(later);
  assert.equal(checks, 1, "inside the window: not at once");
  assert.deepEqual(timers.map((x) => x.ms), [60], "one timer, for the rest of the window");
  t = 100;
  timers[0].fn();
  assert.equal(checks, 2, "never dropped");
});

test("a stream an older ahd refuses (404) leaves the poll for good; a refused connect leaves only this turn to it", async () => {
  const mk = (refuse) => {
    const s = stubSocket({ refuse });
    const link = new Link({ fetch: async () => {}, runner: () => ({ target: { kind: "local" }, exec: async () => ({ code: 0, stdout: "{}" }) }), sleep: () => new Promise(() => {}), backoff: [2000], ws: () => s.WS });
    link.runnerNow();
    link.port = 4100;
    return { s, link, view: { st: { seq: 0, epoch: null }, subKey: "", subs: () => ["view:summary"] } };
  };
  const old = mk("WebSocket handshake failed: HTTP error: 404 Not Found");
  assert.equal(await old.link.stream(old.view, () => {}), 0);
  assert.equal(old.link.streamReason, STREAM_TOO_OLD);
  old.s.url = null;
  assert.equal(await old.link.stream(old.view, () => {}), 0);
  assert.equal(old.s.url, null, "not tried again");
  old.link.port = 4200; // the bridge moved: the reason was the old port's
  assert.equal(old.link.streamReason, null);
  const closing = mk("WebSocket handshake failed: HTTP error: 503 Service Unavailable");
  assert.equal(await closing.link.stream(closing.view, () => {}), 0);
  assert.equal(closing.link.streamReason, null, "a closing ahd is not an old one");
  const refused = mk("WebSocket connection failed: Connection refused (os error 61)");
  assert.equal(await refused.link.stream(refused.view, () => {}), 0);
  assert.equal(refused.link.streamReason, null, "the poll meets the refusal and counts it");
  const none = new Link({ fetch: async () => {}, runner: () => ({ target: { kind: "local" }, exec: async () => ({}) }), sleep: () => new Promise(() => {}), backoff: [2000] });
  none.runnerNow();
  none.port = 4100;
  assert.equal(await none.stream(old.view, () => {}), 0);
  assert.equal(none.streamReason, NO_WEBSOCKET);
});

test("an exec poll over 24,000 argv characters on local or wsl passes the list by file; below it, and on a machine, the argv is as before", async () => {
  const written = [];
  const files = { home: () => "C:/herdr", read: async () => null, write: async (path, text, was) => { written.push({ path, text, was }); } };
  const link = new Link({ fetch: async () => {}, runner: () => null, sleep: async () => {}, backoff: [2000], files });
  const ran = [];
  const runner = (kind) => ({ target: { kind }, exec: async (cmd, args) => { ran.push([cmd, ...args]); return { code: 0, stdout: "{}" }; } });
  const q = { sub: "view:summary", fresh: "", since: 4, epoch: "e1", wait: "25" };
  await link.execEvents(runner("local"), q, {});
  assert.deepEqual(ran.pop(), ["ah", ...eventsArgs(q)], "below the budget: byte-identical argv");
  const long = { ...q, sub: Array.from({ length: 2000 }, (_, i) => `team:d/t${i}`).join(",") };
  await link.execEvents(runner("machine"), long, {});
  assert.deepEqual(ran.pop(), ["ah", ...eventsArgs(long)], "a machine keeps the argv");
  await link.execEvents(runner("local"), long, {});
  const path = written[0].path;
  assert.match(path, /^C:\/herdr\/ah2-sub-\w+\.txt$/);
  assert.deepEqual(ran.pop(), ["ah", "view", "events", "--sub-file", path, "--since", "4", "--wait", "25", "--epoch", "e1"]);
  await link.execEvents(runner("wsl"), long, {});
  assert.equal(written.length, 1, "an unchanged list is not rewritten");
  assert.deepEqual(ran.pop(), ["sh", "-c", `${OR_PREFIX_AH}f="$(wslpath -u "$1")"; shift; exec ah view events --sub-file "$f" "$@"`, "sh", path, "--since", "4", "--wait", "25", "--epoch", "e1"]);
  await link.execEvents(runner("local"), { ...long, sub: `${long.sub},x` }, {});
  assert.equal(written[1].was, long.sub, "a rewrite replaces the text it wrote");
});

test("an unchanged list, a list that only lost tokens, and a first poll send no fresh", () => {
  const st = { seq: 9, epoch: "e1" };
  assert.deepEqual(pollQuery(["a", "b"], "a,b", st, "25").q, { sub: "a,b", fresh: "", since: 9, epoch: "e1", wait: "25" }, "unchanged: the long-poll");
  assert.deepEqual(pollQuery(["a"], "a,b", st, "25").q, { sub: "a", fresh: "", since: 9, epoch: "e1", wait: "0" }, "only removed: cursor kept, nothing asked fresh");
  assert.deepEqual(pollQuery(["a", "b"], "", { seq: 0, epoch: null }, "25").q, { sub: "a,b", fresh: "", since: 0, epoch: null, wait: "0" }, "since 0 sends everything already");
  const q = pollQuery(["a"], "a", st, "25").q;
  assert.ok(!eventsArgs(q).includes("--fresh"), "no --fresh flag when nothing is fresh (an older ah keeps working)");
  assert.ok(!eventsQuery(q).includes("fresh="), "no fresh= when nothing is fresh");
});

test("refused (WSL): down, then rediscover; refused twice on the port ah where says is live: exec mode", async () => {
  const w = world({ bridge: refused, kind: "wsl" });
  assert.deepEqual(await w.poll(), { down: UNREACHABLE });
  assert.equal(w.link.port, null, "a refusal drops the port");
  const second = await w.poll();
  assert.deepEqual(w.calls.filter((c) => c === "ah where").length, 2, "rediscovered");
  assert.deepEqual(second, REPLY, "the second refusal of the same live port goes to exec, which answers");
  assert.equal(w.link.execReason, "127.0.0.1:4100 not reachable from Windows (WSL localhost forwarding?)");
  // the nearest input that must not reach exec mode: a refusal, then a good reply, then a refusal
  let n = 0;
  const flap = world({ bridge: () => (n++ === 1 ? reply(200, REPLY) : refused()), kind: "wsl" });
  await flap.poll();
  await flap.poll();
  await flap.poll();
  assert.equal(flap.link.execReason, null);
});

test("refused (this computer): never exec mode; back to discovery, and the link comes back with the bridge", async () => {
  let up = false;
  const w = world({ bridge: () => (up ? reply(200, REPLY) : refused()) });
  for (let i = 0; i < 3; i++) assert.deepEqual(await w.poll(), { down: UNREACHABLE });
  assert.equal(w.link.execReason, null, "three refusals: still not exec mode");
  w.where = { live: false, port: 4100 }; // ahd stopped: no bridge
  w.lease = { code: 4, stderr: "ahd ui: ahd is not running; --no-start starts nothing" };
  assert.deepEqual(await w.poll(), REPLY, "no live bridge: the exec poll, as today");
  assert.deepEqual(w.calls.filter((c) => c.startsWith("ahd")), ["ahd ui start --no-open --no-start --json"], "only the form that never starts ahd");
  w.where = { live: true, port: 4100 };
  up = true;
  w.clock += 30000;
  const fetched = w.fetches.length;
  assert.deepEqual(await w.poll(), REPLY);
  assert.equal(w.fetches.length, fetched + 1, "back on the bridge");
});

test("421 and 403 are exec mode with the code; 404 is exec mode, ahd too old", async () => {
  for (const code of [421, 403]) {
    const w = world({ bridge: () => reply(code, { error: code === 421 ? "host" : "origin" }) });
    assert.deepEqual(await w.poll(), REPLY);
    assert.equal(w.link.execReason, `bridge refused this client (${code})`);
    assert.equal(w.execPolls(), 1);
    await w.poll();
    assert.equal(w.fetches.length, 1, "exec mode for the rest of the copy's life");
  }
  const old = world({ bridge: () => reply(404, { error: "not_found" }) });
  await old.poll();
  assert.equal(old.link.execReason, TOO_OLD);
  // the nearest input that must not: ahd's own error reply is down on the same port
  const err = world({ bridge: () => reply(400, { error: "bad_request" }) });
  assert.deepEqual(await err.poll(), { down: "ahd answered 400" });
  assert.equal(err.link.execReason, null);
  assert.equal(err.link.port, 4100);
});

test("a non-ahd reply twice on the same port is exec mode; once is a rediscover", async () => {
  const w = world({ bridge: () => reply(200, "<html>another program</html>") });
  assert.deepEqual(await w.poll(), { down: UNREACHABLE });
  assert.equal(w.link.execReason, null, "once: rediscover");
  assert.deepEqual(await w.poll(), REPLY);
  assert.equal(w.link.execReason, "port 4100 is another program");
  // JSON that is not ahd's (no epoch, no seq) counts too
  const j = world({ bridge: () => reply(200, { ok: true }) });
  await j.poll();
  await j.poll();
  assert.equal(j.link.execReason, "port 4100 is another program");
  // the nearest input that must not: the port moved between the two
  const moved = world({ bridge: () => reply(200, { ok: true }) });
  await moved.poll();
  moved.where = { live: true, port: 4200 };
  await moved.poll();
  assert.equal(moved.link.execReason, null);
});

test("503 closing waits 2 s and rediscovers without going down; a timeout keeps the port", async () => {
  let n = 0;
  const w = world({ bridge: () => (n++ === 0 ? reply(503, { error: "closing" }) : reply(200, REPLY)) });
  assert.deepEqual(await w.poll(), REPLY);
  assert.deepEqual(w.slept.filter((ms) => ms === 2000), [2000]);
  assert.equal(w.calls.filter((c) => c === "ah where").length, 2);
  const slow = world({ bridge: () => { throw new Error("fetching x failed: operation timed out"); } });
  assert.deepEqual(await slow.poll(), { down: NO_ANSWER });
  assert.equal(slow.link.port, 4100, "a timeout retries the same port");
  const late = world({ bridge: () => { late.clock += 30000; throw new Error("fetching x failed: error sending request"); } });
  assert.deepEqual(await late.poll(), { down: NO_ANSWER }, "a rejection after herdr's 30 s is its timeout");
});

test("no live bridge (WSL): the service lease, then ah where again; it failing is one exec poll, paced by the backoff", async () => {
  const w = world({ bridge: () => reply(200, REPLY), where: { live: false, port: 4100 }, kind: "wsl" });
  assert.deepEqual(await w.poll(), REPLY);
  assert.deepEqual(w.calls, ["ah where", "ahd ui start --no-open --json", "ah where"]);
  // this computer (P3): the lease form that never starts ahd; ahd down is today's exec poll; a click (pageLive) keeps the plain form
  const mac = world({ bridge: () => reply(200, REPLY), where: { live: false, port: 4100 } });
  assert.deepEqual(await mac.poll(), REPLY);
  assert.deepEqual(mac.calls, ["ah where", "ahd ui start --no-open --no-start --json", "ah where"]);
  const macDown = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: { code: 4, stderr: "ahd ui: ahd is not running; --no-start starts nothing" } });
  await macDown.poll();
  assert.deepEqual(macDown.calls, ["ah where", "ahd ui start --no-open --no-start --json", "ah view events --sub view:summary --since 3 --wait 25 --epoch e1"]);
  macDown.calls.length = 0;
  await macDown.link.pageLive();
  assert.deepEqual(macDown.calls, ["ah where", "ahd ui start --no-open --json"]);
  const down = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: { code: 4, stderr: "ahd ui: the daemon is not reachable" }, kind: "wsl" });
  await down.poll();
  assert.deepEqual(down.calls, ["ah where", "ahd ui start --no-open --json", "ah view events --sub view:summary --since 3 --wait 25 --epoch e1"]);
  await down.poll();
  assert.equal(down.calls.filter((c) => c === "ah where").length, 1, "no second discovery inside the 2 s step");
  down.clock += 2000;
  await down.poll();
  assert.equal(down.calls.filter((c) => c === "ah where").length, 2);
  const off = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: { code: 4, stderr: "ahd ui: browser UI disabled" }, kind: "wsl" });
  await off.poll();
  assert.equal(off.link.execReason, "AH_UI=off");
  const none = world({ bridge: () => reply(200, REPLY), fetchOk: false });
  assert.deepEqual(await none.poll(), REPLY);
  assert.deepEqual(none.calls, ["ah view events --sub view:summary --since 3 --wait 25 --epoch e1"], "no fetch: exec, no discovery");
});

test("a user_only lease refusal stops the lease for this target and says why; ah where still runs (ah2-1133)", async () => {
  const USER_ONLY = { code: 3, stderr: "ahd ui: the UI bridge is opened only by the user, from a terminal" };
  const leases = (w) => w.calls.filter((c) => c.startsWith("ahd")).length;
  const w = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: USER_ONLY, kind: "wsl" });
  await w.poll();
  assert.deepEqual(w.calls, ["ah where", "ahd ui start --no-open --json", "ah view events --sub view:summary --since 3 --wait 25 --epoch e1"]);
  assert.equal(w.link.execReason, 'ahd opens the UI bridge only for a terminal: run "ahd ui start --no-open" in a WSL terminal for the live Desk');
  w.clock += 2000;
  await w.poll();
  assert.equal(w.calls.filter((c) => c === "ah where").length, 2, "the next backoff step still asks ah where");
  assert.equal(leases(w), 1, "and runs no second ahd ui start");
  await w.link.pageLive();
  assert.equal(leases(w), 1, "a click takes no lease either");
  // the user opens the bridge in a terminal: the next ah where finds it, the link uses it and the reason goes
  w.where = { live: true, port: 4100 };
  w.clock += 10000;
  assert.deepEqual(await w.poll(), REPLY);
  assert.equal(w.link.port, 4100);
  assert.equal(w.link.execReason, null);
  // a new target asks again
  const r0 = w.link.runner();
  w.link.runner = () => ({ ...r0, target: { kind: "wsl", distro: "Debian" } });
  w.where = { live: false, port: null };
  await w.poll();
  assert.equal(leases(w), 2, "a changed target key takes the lease again");
  // this computer: the same reason without WSL
  const mac = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: USER_ONLY });
  await mac.poll();
  assert.equal(mac.link.execReason, 'ahd opens the UI bridge only for a terminal: run "ahd ui start --no-open" in a terminal for the live Desk');
  // the nearest inputs that must not match: exit 3 with other text, the user_only text on another exit, exit 4 (--no-start)
  for (const lease of [{ code: 3, stderr: "ahd ui: the service lease is held" }, { code: 2, stderr: USER_ONLY.stderr }, { code: 4, stderr: "ahd ui: ahd is not running; --no-start starts nothing" }]) {
    const o = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease, kind: "wsl" });
    await o.poll();
    o.clock += 2000;
    await o.poll();
    assert.equal(leases(o), 2, `retried on the backoff: ${JSON.stringify(lease)}`);
    assert.equal(o.link.execReason, null);
  }
});

// ah2-848: a user's click makes the page live on this computer too (Link pageLive); the background poll above still takes no lease
test("a click's page start takes the lease on this computer and keeps the port; a disabled page says off and changes no mode", async () => {
  const w = world({ bridge: () => reply(200, REPLY), where: { live: false, port: 4100 } });
  assert.deepEqual(await w.link.pageLive(), { port: 4100, off: false });
  assert.deepEqual(w.calls, ["ah where", "ahd ui start --no-open --json", "ah where"]);
  assert.equal(w.link.port, 4100);
  // negative: a page already live is found with no lease
  const up = world({ bridge: () => reply(200, REPLY) });
  assert.deepEqual(await up.link.pageLive(), { port: 4100, off: false });
  assert.deepEqual(up.calls, ["ah where"]);
  const off = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: { code: 4, stderr: "ahd ui: browser UI disabled" } });
  assert.deepEqual(await off.link.pageLive(), { port: null, off: true });
  assert.equal(off.link.execReason, null);
  const down = world({ bridge: () => reply(200, REPLY), where: { live: false, port: null }, lease: { code: 4, stderr: "ahd ui: the daemon is not reachable" } });
  assert.deepEqual(await down.link.pageLive(), { port: null, off: false });
});

test("the answer posts the web's body once; nothing reached ahd falls back to ah; no reply is never resent", async () => {
  const card = sendCard();
  const w = world({ bridge: (url, init) => (url.endsWith("/ui/v1/answer") ? reply(200, { ok: true, decision: "a" }) : reply(200, REPLY)) });
  await w.poll();
  let ran = 0;
  const exec = async () => (ran++, { code: 0, stdout: '{"ok":true}', stderr: "" });
  const post = (b) => w.link.answer(b);
  assert.equal((await sendAnswer(exec, card, { pick: card.start }, post)).kind, "recorded");
  assert.equal(ran, 0);
  assert.deepEqual(w.fetches.at(-1), ["POST", "http://127.0.0.1:4100/ui/v1/answer"]);
  const gone = world({ bridge: (url) => (url.endsWith("/ui/v1/answer") ? refused() : reply(200, REPLY)) });
  await gone.poll();
  assert.equal((await sendAnswer(exec, card, { pick: card.start }, (b) => gone.link.answer(b))).kind, "recorded");
  assert.equal(ran, 1, "refused: sent through ah instead");
  const mute = world({ bridge: (url) => { if (url.endsWith("/ui/v1/answer")) throw new Error("operation timed out"); return reply(200, REPLY); } });
  await mute.poll();
  assert.deepEqual(await sendAnswer(exec, card, { pick: card.start }, (b) => mute.link.answer(b)), NO_REPLY);
  assert.equal(ran, 1, "no reply: never sent again");
  const reset = world({ bridge: (url) => { if (url.endsWith("/ui/v1/answer")) throw new Error("fetching x failed: connection reset by peer"); return reply(200, REPLY); } });
  await reset.poll();
  assert.deepEqual(await sendAnswer(exec, card, { pick: card.start }, (b) => reset.link.answer(b)), NO_REPLY);
  assert.equal(ran, 1, "a failure that is not a refused connect may have reached ahd: never sent again");
  const big = world({ bridge: (url) => (url.endsWith("/ui/v1/answer") ? reply(413, { error: "too_large" }) : reply(200, REPLY)) });
  await big.poll();
  assert.equal((await sendAnswer(exec, card, { pick: card.start }, (b) => big.link.answer(b))).text, "Could not send: too_large");
  assert.equal(ran, 1, "413 goes through replyState, not retried over exec");
});

test("a History thread and an item's log come over the bridge when it is up, and through ah when it is not (ah2-43)", async () => {
  const thread = { threads: [{ prompt: { id: "p1", text: "why?" }, replies: [] }], dir: "/r/.claude/ah2" };
  const row = { id: "p1", hierDir: "/r/.claude/ah2", dirId: "d1" };
  const sel = { dirId: "d1", team: "t1", key: "s/i", stream: "s", id: "i" };
  let ran = [];
  const exec = async (cmd, args) => (ran.push(args.join(" ")), { code: 0, stdout: JSON.stringify(args[0] === "msg" ? thread : REPLY), stderr: "" });

  const up = world({ bridge: (url) => reply(200, url.includes("/ui/v1/history") ? thread : REPLY) });
  await up.poll();
  const read = (w) => (path, timeout) => w.link.read(path, timeout);
  assert.equal((await readThread(exec, row, null, read(up))).text, "why?");
  assert.deepEqual(up.fetches.at(-1), ["GET", "http://127.0.0.1:4100/ui/v1/history?dir=d1&id=p1"]);
  assert.ok(Array.isArray((await readItemLog(exec, sel, null, read(up))).rows));
  assert.match(up.fetches.at(-1)[1], /\/ui\/v1\/view\?path=%2Fevents&since=0&wait=0&sub=/);
  assert.deepEqual(ran, [], "the bridge is up: no ah process");

  // an older ahd (404 on the new route), a refused connect, and no HTTP client at all: the same reads through ah
  for (const w of [world({ bridge: (url) => (url.includes("/history") ? reply(404, { error: "not_found" }) : reply(200, REPLY)) }),
    world({ bridge: (url) => (url.includes("since=3") ? reply(200, REPLY) : refused()) }), world({ fetchOk: false })]) {
    await w.poll();
    ran = [];
    assert.equal((await readThread(exec, row, null, read(w))).text, "why?");
    assert.deepEqual(ran, ["msg history --json --id p1 --dir /r/.claude/ah2"]);
  }
  ran = [];
  assert.ok(Array.isArray((await readItemLog(exec, sel, null, null)).rows));
  assert.equal(ran.length, 1, "no link yet: the item log is one ah read");

  // ahd took the request and did not answer: the click says so and is not sent again through ah
  const mute = world({ bridge: (url) => { if (url.includes("/history")) throw new Error("operation timed out"); return reply(200, REPLY); } });
  await mute.poll();
  ran = [];
  assert.deepEqual(await readThread(exec, row, null, read(mute)), { error: "Could not read: ah did not answer" });
  assert.deepEqual(ran, []);
});

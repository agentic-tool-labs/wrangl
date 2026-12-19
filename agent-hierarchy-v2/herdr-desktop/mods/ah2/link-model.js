// A copy's link to ahd (herdr-http-link.md §4-§5): the poll and the answer over HTTP to ahd's loopback bridge, with exec through the
// resolver (target-model.js) as the floor. The one HTTP client of the mod. Imports no Herdr code: herdr's fetch, the runner and
// sleep are passed in, so node tests (tests/web/herdr-link-model.test.mjs) drive the state machine against a stub.

import { pollExec, ABANDON_CAP, STUCK } from "./model.js";
import { targetKey, orPrefix } from "./target-model.js";

export const NO_ANSWER = "ahd did not answer";
export const UNREACHABLE = "ahd not reachable";
export const TOO_OLD = "ahd too old for the bridge";
// herdr's fetch has one fixed timeout and no option to set it (gpui-kit fetch.rs TIMEOUT, 30 s). Its error text does not show to be
// a timeout, so a rejection this late is read as one. ponytail: elapsed-time guess; read the error's kind if herdr ever exposes it.
const FETCH_TIMEOUT_MS = 30000;
const late = (ms) => ms >= FETCH_TIMEOUT_MS - 1000;
// So ahd answers a long-poll before that 30 s: an HTTP wait is at most 20 s (the exec poll keeps its own); `wait=0` is unchanged.
const HTTP_WAIT_S = 20;
const httpWait = (wait) => String(Math.min(Number(wait), HTTP_WAIT_S));

// ah's own form encoding (Ah.DaemonClient SliceQuery.FormEncode): letters, digits and *-._ as they are, a space as +, the rest %XX.
export const formEncode = (s) => encodeURIComponent(s).replace(/[!'()~]/g, (c) => `%${c.charCodeAt(0).toString(16).toUpperCase()}`).replace(/%20/g, "+");

// The query `ah view events` sends to GET /v1/view (SliceQuery.Events); the bridge passes it through to the same handler.
export const eventsQuery = ({ sub, fresh, since, epoch, wait }) =>
  `path=%2Fevents&since=${since}${epoch ? `&epoch=${formEncode(epoch)}` : ""}&wait=${wait}&sub=${formEncode(sub)}${fresh ? `&fresh=${formEncode(fresh)}` : ""}`;

// The next poll for the sub list `list`, given the list the last reply answered (`subKey`, joined) and the held cursor `st`. A changed
// list keeps the cursor and asks for the tokens it added as fresh: ahd sends every held slice they cover whatever its version, so a
// change costs only the added slices. A change, or no cursor yet, answers at once (wait 0); else the long-poll of `waitS`.
export const pollQuery = (list, subKey, st, waitS) => {
  const sub = list.join(",");
  const changed = sub !== subKey;
  const had = new Set(subKey.split(","));
  const fresh = changed && st.seq ? list.filter((t) => !had.has(t)).join(",") : "";
  const long = st.seq && !changed;
  return {
    q: { sub, fresh, since: st.seq, epoch: st.epoch, wait: long ? waitS : "0" },
    timeout: long ? 35000 : 10000, // `--wait 25` plus 10 s; a `--wait 0` reply needs no long wait
  };
};

// The argv of the same poll through ah.
// `subFile`: the list's file instead of `--sub` (desk-stream P2b).
export const eventsArgs = ({ sub, fresh, since, epoch, wait }, subFile = null) =>
  ["view", "events", ...(subFile ? ["--sub-file", subFile] : ["--sub", sub]), ...(fresh ? ["--fresh", fresh] : []), "--since", String(since), "--wait", String(wait), ...(epoch ? ["--epoch", epoch] : [])];

// P2b: past this many argv characters a `local` or `wsl` exec poll passes the list by file (wsl.exe caps a command line at 32,767).
export const SUB_FILE_AT = 24000;

const ahdShaped = (doc) => doc !== null && typeof doc === "object" && "epoch" in doc && typeof doc.seq === "number";
const json = (text) => {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
};

// The stream (desk-stream P2, adr-79): GET /ui/v1/stream upgraded to a WebSocket; the client sends `sub` messages, ahd sends the
// poll's reply per frame. Herdr's socket (websocket.rs): one read() outstanding at most, 8 messages buffered with no read pending
// (the 9th closes it), an idle read never times out; so a stream with no frame for STREAM_IDLE_MS is taken as hung and closed.
export const STREAM_TOO_OLD = "ahd too old for the stream";
export const NO_WEBSOCKET = "herdr has no WebSocket client";
export const STREAM_IDLE_MS = 30000;
// One sub message stays under Herdr's 8 MiB message limit: a token's UTF-16 length is at most a third of its UTF-8 bytes' worth.
const SUB_BUDGET = 2 * 1024 * 1024;
const IDLE = Symbol("idle");
const RESUB_MS = 100; // the redraw check's spacing: animations redraw at frame rate

// The sub messages for adds and removes, split so none passes SUB_BUDGET; the first carries `first` ({since, epoch}).
export const subMessages = (add, remove = [], first = null) => {
  const out = [];
  let m = { op: "sub", ...first, add: [], remove: [] };
  let size = 96;
  const put = (list, t) => {
    if (size + t.length + 4 > SUB_BUDGET && (m.add.length || m.remove.length)) {
      out.push(m);
      m = { op: "sub", add: [], remove: [] };
      size = 96;
    }
    m[list].push(t);
    size += t.length + 4;
  };
  for (const t of add) put("add", t);
  for (const t of remove) put("remove", t);
  out.push(m);
  return out;
};

export class Link {
  // fetch: herdr's global fetch. runner: () => this copy's runner now (ah.js ah). sleep: ms => Promise. backoff: main.js BACKOFF_MS.
  // ws: () => Herdr's `websocket` module's WebSocket, or null when this herdr has none.
  // `files`: herdr's {read, write, home} (readTextFile, writeTextFile, appHome) for P2b's list file; null, no file route.
  constructor({ fetch, runner, sleep, backoff, now = () => Date.now(), ws = () => null, files = null }) {
    Object.assign(this, { fetch, runner, sleep, backoff, now, ws, files });
    this.subFile = null; // {path, text}: this copy's list file and the text last written to it
    this.reset(null);
  }

  // The exec poll's argv run on `r`; over SUB_FILE_AT on `local`/`wsl`, the list goes by file in herdr's app dir (P2b).
  async execEvents(r, q, opts) {
    const [cmd, ...args] = await this.eventsCommand(r, q);
    return r.exec(cmd, args, opts);
  }

  async eventsCommand(r, q) {
    const args = eventsArgs(q);
    if (!this.files || args.join(" ").length <= SUB_FILE_AT || (r.target.kind !== "local" && r.target.kind !== "wsl")) return ["ah", ...args];
    // one file per Desk copy: writeTextFile replaces only the text it expects, so copies never race on one file
    this.subFile ??= { path: `${this.files.home()}/ah2-sub-${Math.random().toString(36).slice(2, 10)}.txt`, text: null };
    const f = this.subFile;
    if (f.text !== q.sub) {
      const was = f.text ?? (await this.files.read(f.path).catch(() => null)) ?? undefined;
      await this.files.write(f.path, q.sub, was);
      f.text = q.sub;
    }
    // on WSL the Windows path is translated in the distro, as the runner's install does (target-model.js); ah missing from PATH there
    // is found in ~/.local/bin, the install line's prefix (ah2-1132)
    return r.target.kind === "wsl"
      ? ["sh", "-c", `${orPrefix("ah")}f="$(wslpath -u "$1")"; shift; exec ah view events --sub-file "$f" "$@"`, "sh", f.path, ...args.slice(4)]
      : ["ah", ...eventsArgs(q, f.path)];
  }

  // What Settings shows beside execReason: why the stream is not used; null while it is (or the poll is through ah anyway).
  get streamReason() {
    if (this.execWhy) return null;
    return this.streamOff() ?? (this.ws() ? null : NO_WEBSOCKET);
  }

  // One stream over the bridge, run until it closes. `view`: subs() the set, st the held cursor. `frame(doc, key)` applies one frame
  // synchronously (key: the acknowledged part of the set); false from it closes the stream. Resolves to the frames it delivered: 0 when
  // none opened or it closed before its first frame (the caller polls this turn).
  async stream(view, frame, sleep = this.sleep) {
    const WS = this.ws();
    this.runnerNow();
    if (!WS || this.streamOff() || this.execWhy || this.port === null) return 0;
    const port = this.port;
    let sock;
    try {
      sock = await WS.connect(`ws://127.0.0.1:${port}/ui/v1/stream`);
    } catch (e) {
      // Herdr's text for an upgrade ahd answered with another status: "WebSocket handshake failed: HTTP error: <status>"
      // (herdr-app 7fe7ac3 websocket.rs:192 over tungstenite 0.29.0 error.rs:69, raised at handshake/client.rs:223-224). A
      // refused or unreachable connect, a timeout or a closing ahd (503) is the poll's to meet and count (one accounting).
      const status = /WebSocket handshake failed: HTTP error: (\d{3})/.exec(e?.message ?? String(e))?.[1];
      if (status && status !== "503") this.streamWhy = { port, why: status === "404" ? STREAM_TOO_OLD : `the upgrade was answered ${status}` };
      return 0;
    }
    let open = true;
    let frames = 0;
    let writing = Promise.resolve();
    let reading = null;
    const acked = new Set(); // ahd's set on this connection, as of the last frame received
    const queued = []; // the sub messages, in send order, that no frame has acknowledged yet
    let taken = 0; // messages acknowledged
    let written = 0; // messages whose write has resolved
    const close = () => {
      if (!open) return;
      open = false;
      this.resub = null;
      reading?.catch(() => {});
      writing.catch(() => {}).then(() => sock.close()).catch(() => {});
    };
    // writes are serialised, so Herdr's command queue holds at most a write and a close
    const write = (m) => {
      queued.push(m);
      writing = writing.then(() => sock.write(JSON.stringify(m))).then(() => { written++; });
      writing.catch(close);
    };
    const send = (add, remove, first) => subMessages(add, remove, first).forEach(write);
    // takes the messages the frame's `applied` covers; an older ahd sends none: every message written by now
    const acknowledge = (doc) => {
      const applied = Number.isInteger(doc.applied) ? doc.applied : written;
      for (; taken < applied && queued.length; taken++) {
        const m = queued.shift();
        for (const t of m.remove) acked.delete(t);
        for (const t of m.add) acked.add(t);
      }
    };
    // desk-stream Amendment 4: the held cursor only when a frame has confirmed every token of the set; any other token (written
    // just before a drop, or added while disconnected) would miss its slices older than the cursor, so the set goes from 0
    let sent = view.subs();
    const whole = view.st.seq && sent.every((t) => this.confirmed.has(t));
    send(sent, [], { since: whole ? view.st.seq : 0, epoch: view.st.epoch ?? null });
    this.resub = () => {
      if (!open) return;
      const now = view.subs();
      const was = new Set(sent);
      const is = new Set(now);
      const add = now.filter((t) => !was.has(t));
      const remove = sent.filter((t) => !is.has(t));
      if (!add.length && !remove.length) return;
      sent = now;
      send(add, remove);
    };
    try {
      reading = sock.read();
      while (open) {
        const got = await Promise.race([reading, sleep(STREAM_IDLE_MS).then(() => IDLE)]);
        if (got === IDLE || !open) break; // no frame in 30 s: ahd is hung
        const doc = json(typeof got === "string" ? got : "");
        if (!ahdShaped(doc)) break;
        reading = sock.read(); // the next read is outstanding before anything else runs
        frames++;
        acknowledge(doc);
        // the frame answers the acknowledged part of the set; one not applied leaves the cursor, so it confirms nothing
        if (frame(doc, sent.filter((t) => acked.has(t)).join(",")) === false) break;
        this.confirmed = new Set(acked);
        this.resub();
      }
    } catch {
      // closed by ahd, or the read failed (Herdr's read gives no close code: "WebSocket closed by peer"): reconnect by the backoff
    } finally {
      close();
    }
    return frames;
  }

  // The stream-off reason, kept only while the bridge stays on the port it was learnt on.
  streamOff() {
    if (this.streamWhy && this.streamWhy.port !== this.port) this.streamWhy = null;
    return this.streamWhy?.why ?? null;
  }

  // A redraw's check for a sub change (main.js render), at most every RESUB_MS; a change inside that window is sent by one trailing
  // check. `later(ms, fn)` runs fn after ms (a spawned task's sleep).
  resubSoon(later) {
    if (!this.resub) return;
    const wait = RESUB_MS - (this.now() - (this.resubAt ?? -Infinity));
    if (wait <= 0) {
      this.resubAt = this.now();
      this.resub();
      return;
    }
    if (this.resubLater) return;
    this.resubLater = true;
    later(wait, () => {
      this.resubLater = false;
      this.resubAt = this.now();
      this.resub?.();
    });
  }

  // A new target (the setting, or herdr's machines, changed): what was learnt about the old one goes.
  reset(key) {
    this.key = key;
    this.port = null;
    // set: exec mode for the rest of this target's life, and why
    this.execWhy = typeof this.fetch === "function" ? null : "herdr has no HTTP client";
    this.odd = null; // the port a non-ahd reply came from
    this.noFresh = false; // set: this target's ah rejects `--fresh`; exec polls use the old form
    this.streamWhy = null; // set: {port, why}, the stream cannot be used on that port (an ahd without it); the poll carries on
    this.confirmed = new Set(); // the tokens a reply or a frame has answered: a reconnect resumes at the cursor only over these
    this.refused = { port: null, n: 0 }; // refusals of a port `ah where` reported live
    this.leaseWhy = null; // set: ahd refused this target's lease as user_only (ah2-1133); no `ahd ui start` again, and why
    this.fails = 0;
    this.nextFind = 0;
  }

  // What Settings shows: null while HTTP is in use or not yet tried. A refused lease shows only while no bridge is found.
  get execReason() {
    return this.execWhy ?? (this.port === null ? this.leaseWhy : null);
  }

  toExec(why) {
    this.execWhy = why;
    this.port = null;
  }

  runnerNow() {
    const r = this.runner();
    const key = targetKey(r.target);
    if (key !== this.key) this.reset(key);
    return r;
  }

  // One poll ({sub, since, epoch, wait}) within `timeout` ms; `held` counts given-up requests (model.js pollExec). Resolves to the
  // reply document; throws an Error whose message is the down reason.
  async poll(q, timeout, held, again = false) {
    const doc = await this.pollOnce(q, timeout, held, again);
    this.confirmed = new Set(q.sub ? q.sub.split(",") : []); // a reply answers the whole set it was asked for
    return doc;
  }

  async pollOnce(q, timeout, held, again) {
    const r = this.runnerNow();
    const viaExec = async () => {
      // an ah older than --fresh: the old form, the whole set from cursor 0 (desk-stream Amendment 3)
      const fresh = Boolean(q.fresh) && !this.noFresh;
      const asked = fresh || !q.fresh ? q : { ...q, fresh: "", since: 0, wait: "0" };
      let code;
      try {
        return JSON.parse((await pollExec(() => this.execEvents(r, asked, { timeout }).then((x) => ((code = x?.code), x)), this.sleep, timeout, held)).stdout);
      } catch (e) {
        if (!fresh || code !== 2) throw e;
        this.noFresh = true; // exit 2 (usage) on a poll with --fresh: this target's ah predates it; at once again in the old form
        return viaExec();
      }
    };
    if (!this.execWhy && this.port === null && r.target.kind !== "unresolved") await this.discover(r);
    if (this.execWhy || this.port === null) return viaExec();
    const port = this.port;
    let res;
    try {
      res = await this.request(held, timeout, this.sleep, `http://127.0.0.1:${port}/ui/v1/view?${eventsQuery({ ...q, wait: httpWait(q.wait) })}`, {});
    } catch (e) {
      if (e.message !== UNREACHABLE) throw e; // did not answer, stuck or too large: the same port, after the backoff
      this.port = null;
      // this computer: back to discovery (exec when the bridge is not live), so the link comes back with the bridge
      if (r.target.kind === "local") {
        if (again) throw e;
        return this.poll(q, timeout, held, true);
      }
      this.refused = { port, n: this.refused.port === port ? this.refused.n + 1 : 1 };
      if (this.refused.n < 2) throw e;
      this.toExec(r.target.kind === "wsl" ? `127.0.0.1:${port} not reachable from Windows (WSL localhost forwarding?)` : `127.0.0.1:${port} not reachable`);
      return viaExec();
    }
    if (res.status === 503) { // closing (ahd stopping or restarting): not down if the next try answers
      this.port = null;
      if (again) throw new Error(UNREACHABLE);
      await this.sleep(2000);
      return this.poll(q, timeout, held, true);
    }
    if (res.status === 421 || res.status === 403) {
      this.toExec(`bridge refused this client (${res.status})`);
      return viaExec();
    }
    if (res.status === 404) {
      this.toExec(TOO_OLD);
      return viaExec();
    }
    const doc = json(res.text);
    if (res.status === 200 && ahdShaped(doc)) {
      this.odd = null;
      this.refused = { port: null, n: 0 };
      return doc;
    }
    if (res.status !== 200 && typeof doc?.error === "string") throw new Error(`ahd answered ${res.status}`); // ahd's own error reply
    // not ahd: another program on a reused port. Rediscover; the same port twice is exec mode.
    this.port = null;
    if (this.odd === port) {
      this.toExec(`port ${port} is another program`);
      return viaExec();
    }
    this.odd = port;
    throw new Error(UNREACHABLE);
  }

  // The bridge's port, through `ah where`; when it reports none live, the service lease, then `ah where` again. Where ah runs elsewhere
  // (a herdr machine, WSL) the lease is `ahd ui start --no-open`, which also starts ahd. This computer never starts ahd (desk-stream
  // P3): its lease is `--no-start`, taken only while ahd runs; ahd down is the exec poll, as before. Paced by the backoff.
  async discover(r) {
    if (this.now() < this.nextFind) return;
    if (await this.find(r)) {
      this.fails = 0;
      this.nextFind = 0;
    } else {
      this.nextFind = this.now() + this.backoff[Math.min(this.fails++, this.backoff.length - 1)];
    }
  }

  async find(r) {
    const { port, off } = await this.look(r, true, r.target.kind === "local");
    if (off) this.toExec("AH_UI=off");
    this.port = port;
    return port !== null;
  }

  // The live bridge's port from `ah where`; with `start`, and none live, the service lease first. Resolves to { port, off }: the
  // port or null, and `off` when the start says the page is disabled. `noStart`: the lease form that never starts ahd.
  async look(r, start, noStart = false) {
    const live = async () => {
      const w = await r.exec("ah", ["where"], { timeout: 10000 }).catch(() => null);
      const ui = w?.code === 0 ? json(w.stdout)?.ui : null;
      return ui?.live && Number.isInteger(ui.port) ? ui.port : null;
    };
    let port = await live();
    let off = false;
    if (port === null && start && !this.leaseWhy) {
      const lease = await r.exec("ahd", ["ui", "start", "--no-open", ...(noStart ? ["--no-start"] : []), "--json"], { timeout: 30000 }).catch(() => null);
      off = /browser UI disabled/.test(lease?.stderr ?? "");
      if (lease?.code === 0) port = await live();
      // ah2-1133: exit 3 (UiVerb.Refused) with the daemon's user_only text: ahd grants this lease only to a terminal, which Herdr is not.
      // No more starts for this target (reset clears it); `ah where` still runs, so a bridge the user opens by hand is found.
      else if (lease?.code === 3 && /opened only by the user/.test(lease?.stderr ?? "")) {
        this.leaseWhy = `ahd opens the UI bridge only for a terminal: run "ahd ui start --no-open" in a ${r.target.kind === "wsl" ? "WSL " : ""}terminal for the live Desk`;
      }
    }
    return { port, off };
  }

  // ah2-848: make the page live for a user's click (a TUI member's row), on any target, this computer included: what `find` does for
  // a remote one. The port found is stored; nothing else the link has learnt changes. Resolves to { port, off } (look's).
  async pageLive() {
    const got = await this.look(this.runnerNow(), true);
    if (got.port !== null) this.port = got.port;
    return got;
  }

  // One request, bounded as model.js pollExec bounds an exec: a deadline `timeout` + 5 s, a given-up request counted in `held` until
  // it settles. Resolves to {status, text}; throws NO_ANSWER, UNREACHABLE, STUCK or the too-large reason.
  async request(held, timeout, sleep, url, init) {
    if (held.abandoned >= ABANDON_CAP) throw new Error(STUCK);
    const t0 = this.now();
    const call = Promise.resolve().then(() => this.fetch(url, init))
      .then(async (res) => ({ res: { status: res.status, text: await res.text() } }), (e) => ({ e }));
    const won = await Promise.race([call, sleep(timeout + 5000).then(() => null)]);
    if (!won) {
      held.abandoned++;
      call.then(() => held.abandoned--);
      throw new Error(NO_ANSWER);
    }
    if (won.e) {
      const why = won.e?.message ?? String(won.e);
      if (/byte limit/.test(why)) throw new Error("ahd's reply is over 8 MiB");
      throw Object.assign(new Error(/timed? ?out/i.test(why) || late(this.now() - t0) ? NO_ANSWER : UNREACHABLE), { raw: why });
    }
    return won.res;
  }

  // One read on a click (a History thread, an item's log): GET `pathQuery` on the bridge, bounded as a poll is. Resolves to the 200
  // reply's text; null when the read goes through ah instead (no bridge, exec mode, not reachable, or any other status: an older ahd
  // has no such route, and ah then gives the reason); throws when ahd took the request and did not answer, so no caller waits twice.
  async read(pathQuery, timeout, sleep = this.sleep) {
    this.runnerNow();
    if (this.execWhy || this.port === null) return null;
    let res;
    try {
      res = await this.request({ abandoned: 0 }, timeout, sleep, `http://127.0.0.1:${this.port}${pathQuery}`, {});
    } catch (e) {
      if (e.message !== UNREACHABLE) throw e;
      this.port = null;
      return null;
    }
    return res.status === 200 ? res.text : null;
  }

  // The answer (model.js sendAnswer): POST /ui/v1/answer with the web's own body, once. Resolves to {status, reply} for any reply,
  // null when nothing reached ahd (no bridge, exec mode, a refused connection, or the bridge turned this client away) so the caller
  // sends through ah instead. Any other failure may have reached ahd: it throws NO_ANSWER and is never sent again.
  // `sleep` is the caller's (a click's own task), for the deadline.
  answer(body, sleep = this.sleep) {
    return this.post("/ui/v1/answer", body, 30000, sleep);
  }

  // Dismiss a team (dismiss-model.js teamClose): POST /ui/v1/team-close, by the answer's rules. A fresh copy (the dialog) has no
  // port yet, so it looks once.
  async teamClose(body, timeout, sleep = this.sleep) {
    const r = this.runnerNow();
    if (!this.execWhy && this.port === null && r.target.kind !== "unresolved") await this.discover(r);
    return this.post("/ui/v1/team-close", body, timeout, sleep);
  }

  // Rename a team (rename-model.js teamRename): POST /ui/v1/team-rename, by the same rules as teamClose; ah2-856: a member with
  // `path` /ui/v1/member-rename.
  async teamRename(body, timeout, sleep = this.sleep, path = "/ui/v1/team-rename") {
    const r = this.runnerNow();
    if (!this.execWhy && this.port === null && r.target.kind !== "unresolved") await this.discover(r);
    return this.post(path, body, timeout, sleep);
  }

  async post(path, body, timeout, sleep) {
    this.runnerNow();
    if (this.execWhy || this.port === null) return null;
    let res;
    try {
      res = await this.request({ abandoned: 0 }, timeout, sleep, `http://127.0.0.1:${this.port}${path}`,
        { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    } catch (e) {
      // only a refused connect is known not to have reached ahd (assumption: herdr's error text names it; unprobed, E1)
      if (e.message === UNREACHABLE && /connection refused/i.test(e.raw ?? "")) {
        this.port = null;
        return null;
      }
      throw new Error(NO_ANSWER);
    }
    if (res.status === 421 || res.status === 403) {
      this.toExec(`bridge refused this client (${res.status})`);
      return null;
    }
    if (res.status === 404) {
      this.toExec(TOO_OLD);
      return null;
    }
    return { status: res.status, reply: json(res.text) };
  }
}

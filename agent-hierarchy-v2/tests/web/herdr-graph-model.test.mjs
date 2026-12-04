// The ah2 Herdr mod's Graph data side (spec-herdr-desktop.md § View: graph) over the shipped fixture.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";
import { graphModel, graphSubs, KNOB, FAINT, cursorAt, stepCursor, SCALE_MIN, SCALE_MAX, SCALE_STEP, clampScale, clampPan, panAround, drillTo, fitView, rescaleTo, frameOf, wheelAct, easedScale, EASE_MS, WHEEL_EASE_MS, spring, dragAct, DRAG_PX, wasDrag, dragDrawn, CLICK_MS, PAN_KEEP_PX, flowClamp, flowRescale } from "../../herdr-desktop/mods/ah2/graph-model.js";
import { hierarchy, pack, bundle } from "../../herdr-desktop/mods/ah2/graph-layout.js";
import { MAX_SPARKS } from "../../herdr-desktop/mods/ah2/graph-world.js";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const mod = join(root, "herdr-desktop", "mods", "ah2");
const reply = JSON.parse(readFileSync(join(root, "herdr-desktop", "fixture", "events.json"), "utf8"));
const slices = new Map(reply.slices.map((s) => [s.id, s]));

for (const f of ["flow-model.js", "graph-world.js", "plans-model.js", "select.js", "deeplink.js"]) {
  test(`the mod's ${f} is a byte-identical copy of web/ui/${f}`, () => {
    assert.ok(readFileSync(join(mod, f)).equals(readFileSync(join(root, "web", "ui", f))), `copy web/ui/${f} over herdr-desktop/mods/ah2/${f}`);
  });
}

// Herdr cannot load d3.min.js, so graph-layout.js ports the pieces the web Map uses; it must lay out exactly as the vendored d3 does.
test("graph-layout.js packs and bundles exactly as web/ui/vendor/d3.min.js", () => {
  const d3 = createRequire(import.meta.url)(join(root, "web", "ui", "vendor", "d3.min.js"));
  const m = (i) => ({ id: `m${i}`, type: "member" });
  const tree = { id: "t", children: [{ id: "g", children: [m(1), m(2)] }, { id: "s1", children: [m(3), m(4), m(5)] }, { id: "s2", children: Array.from({ length: 9 }, (_, i) => m(10 + i)) }, { id: "s3", children: [m(30)] }] };
  const pad = (n) => (n.depth === 0 ? 1.2 : 0.6);
  const want = d3.pack().radius(() => 1).padding(pad)(d3.hierarchy(tree).sum((d) => (d.type === "member" ? 1 : 0)));
  const got = pack(hierarchy(tree), () => 1, pad);
  assert.deepEqual(got.descendants().map((n) => [n.data.id, n.x, n.y, n.r]), want.descendants().map((n) => [n.data.id, n.x, n.y, n.r]));
  const cmds = [];
  const ctx = { moveTo: (x, y) => cmds.push(["M", x, y]), lineTo: (x, y) => cmds.push(["L", x, y]), bezierCurveTo: (...v) => cmds.push(["C", ...v]), closePath() {} };
  const [a, b] = [want.leaves()[0], want.leaves().at(-1)];
  d3.line().curve(d3.curveBundle.beta(0.85)).x((d) => d.x).y((d) => d.y).context(ctx)(a.path(b));
  assert.deepEqual(bundle(got.leaves()[0].path(got.leaves().at(-1)), 0.85), cmds);
});

test("the graph shows a team and its lane as members and links: the busier sender first, briefs in flight, the run's counts", () => {
  const m = graphModel(slices, "a1b2c3d4/ah2-tm4");
  assert.deepEqual(m.tabs.map((t) => t.name), ["engram-rc", "ah2-tm4"]);
  const [rc4, lane] = m.groups;
  assert.deepEqual([rc4.depth, lane.name, lane.depth], [0, "lane-herdr", 1]);
  assert.deepEqual(rc4.members.map((x) => `${x.glyph} ${x.name}`), ["● orchestrator", "● implementor", "❚❚ reviewer", "○ architect"]);
  assert.deepEqual(rc4.links.map((l) => `${l.a} ${l.arrow} ${l.b} ${l.n} ${l.inFlight}`.trim()),
    ["orchestrator ⇄ implementor 17 1 in flight", "implementor ⇄ reviewer 7 1 in flight, review", "orchestrator ⇄ architect 6", "orchestrator → reviewer 1"]);
  assert.equal(rc4.overflow, 3);
  // the Map: the members in their stream's circle, inside the square; an arc per pair and kind; a mark per brief in flight
  const { size, containers, leaves, arcs, flights } = rc4.map;
  assert.deepEqual(containers.map((c) => c.name), ["main"]);
  assert.ok(leaves.every((n) => Math.hypot(n.x - containers[0].x, n.y - containers[0].y) + n.r <= containers[0].r && n.x - n.r >= 0 && n.x + n.r <= size));
  assert.deepEqual([leaves.length, arcs.length, flights.length], [4, 7, 2]);
  assert.ok(graphSubs(slices).includes("flow:a1b2c3d4/lane-herdr"));
});

test("the Map marks a lane's report waiting in the lane's square and a lane-crossing brief once, in the parent's, at the lead", () => {
  const laned = new Map(slices);
  const t = laned.get("team:a1b2c3d4/ah2-tm4");
  laned.set(t.id, { ...t, body: { ...t.body, streams: [{ state: "open", child_team: "lane-herdr", sub_orchestrator: "architect" }] } });
  const topo = laned.get("topology:a1b2c3d4/lane-herdr");
  const rep = "exchange:a1b2c3d4/20261108-170000-r338";
  laned.set(topo.id, { ...topo, body: { ...topo.body, edges: { ...topo.body.edges, report: [{ id: rep, from_member: "member:a1b2c3d4/lane-herdr/@orchestrator", to_member: "member:a1b2c3d4/lane-herdr/ux-engineer" }] } } });
  const open = laned.get("list:open:team:a1b2c3d4/lane-herdr");
  const cross = "exchange:a1b2c3d4/20261108-171700-x338";
  laned.set(open.id, { ...open, body: { ...open.body, open: [...open.body.open, { id: cross, from_member: "member:a1b2c3d4/lane-herdr/architect", to_member: "member:a1b2c3d4/ah2-tm4/implementor" }] } });
  const [top, lane] = graphModel(laned, "a1b2c3d4/ah2-tm4").groups;
  assert.deepEqual(lane.map.reports.map((r) => r.key), [`back|${rep}`]);
  const flown = top.map.flights.map((f) => f.key);
  assert.ok(flown.includes(cross) && !flown.includes("exchange:a1b2c3d4/20261108-171400-g191"));
  const ids = [top, lane].flatMap((g) => [...g.map.flights.map((f) => f.key), ...g.map.reports.map((r) => r.key.replace(/^back\|/, ""))]);
  assert.equal(new Set(ids).size, ids.length, "no exchange in more than one group");
});

test("ah2-718: over MAX_SPARKS the Map keeps the team's own reports first, then its lanes', and drops the rest", () => {
  const top = (own) => {
    const laned = new Map(slices);
    const t = laned.get("team:a1b2c3d4/ah2-tm4");
    laned.set(t.id, { ...t, body: { ...t.body, streams: [{ state: "open", child_team: "lane-herdr", sub_orchestrator: "architect" }] } });
    const edge = (id, from, to) => ({ id, from_member: from, to_member: to });
    const mine = Array.from({ length: own }, (_, i) => edge(`exchange:a1b2c3d4/20261108-18${String(i).padStart(4, "0")}-own`, "member:a1b2c3d4/ah2-tm4/implementor", "member:a1b2c3d4/ah2-tm4/@orchestrator"));
    for (const [k, report] of [["topology:a1b2c3d4/ah2-tm4", mine], ["topology:a1b2c3d4/lane-herdr", [edge("exchange:a1b2c3d4/20261108-000000-lane", "member:a1b2c3d4/lane-herdr/ux-engineer", "member:a1b2c3d4/ah2-tm4/implementor")]]]) {
      const topo = laned.get(k);
      laned.set(k, { ...topo, body: { ...topo.body, edges: { ...topo.body.edges, report } } });
    }
    return { keys: graphModel(laned, "a1b2c3d4/ah2-tm4").groups[0].map.reports.map((r) => r.key), mine: mine.map((e) => `back|${e.id}`) };
  };
  const lane = "back|exchange:a1b2c3d4/20261108-000000-lane";
  const over = top(MAX_SPARKS);
  assert.deepEqual(over.keys, over.mine, "own reports survive in their order; the lane's is the one dropped");
  // at the cap: nothing dropped, the lane's after the team's own (its id sorts first)
  const at = top(MAX_SPARKS - 1);
  assert.deepEqual(at.keys, [...at.mine, lane]);
});

test("with no team named the first tab shows; a team that stopped running reads closed", () => {
  const first = graphModel(slices);
  assert.equal(first.id, "9f8e7d6c/engram-rc");
  assert.deepEqual([first.groups[0].run, first.groups[0].links.length], [false, 0]);
  assert.equal(graphModel(slices, "a1b2c3d4/old-spike").closed, true);
});

test("a closed team adds no graph subs; a running one does", () => {
  const subs = graphSubs(slices);
  assert.ok(!subs.some((s) => s.includes("old-spike")));
  assert.ok(subs.includes("team:a1b2c3d4/ah2-tm4"));
});

test("the scrubber: a 30 min window counts only its messages, fades the arcs outside it, and steps by the minute; a stream circle zooms", () => {
  const now = Date.parse(reply.observed_at);
  const live = graphModel(slices, "a1b2c3d4/ah2-tm4", 540, {}, now);
  assert.deepEqual([live.scrub.live, live.scrub.knob, live.scrub.say], [true, KNOB, "now · 40 messages"]);
  assert.ok(live.groups[0].map.arcs.every((a) => a.fade === null));
  const back = graphModel(slices, "a1b2c3d4/ah2-tm4", 540, { graphWindow: "30", graphCursor: now - 90 * 60000 }, now);
  const [rc4] = back.groups;
  assert.equal(rc4.windowed, true);
  assert.equal(rc4.links.reduce((n, l) => n + l.n, 0), rc4.count);
  assert.ok(rc4.count < 31 && rc4.map.arcs.some((a) => a.fade === FAINT) && rc4.links.every((l) => l.flight === 0));
  assert.ok(back.scrub.bars.some((b) => b.in) && back.scrub.bars.some((b) => !b.in));
  assert.equal(stepCursor(back.scrub, 1), back.scrub.cursorMs + 60000);
  assert.equal(stepCursor(live.scrub, 1), null);
  assert.equal(cursorAt(live.scrub, KNOB), null);
  // a second stream: the team's map shows both circles, either zooms in alone, and the crumb walks back out
  const two = new Map(slices);
  const arch = "member:a1b2c3d4/ah2-tm4/architect";
  two.set(arch, { ...two.get(arch), body: { ...two.get(arch).body, placement: { stream: "design" } } });
  const whole = graphModel(two, "a1b2c3d4/ah2-tm4", 540, {}, now).groups[0];
  assert.deepEqual(whole.map.containers.map((c) => [c.name, c.zoom]), [["design", true], ["main", true]]);
  const z = graphModel(two, "a1b2c3d4/ah2-tm4", 540, { graphZoom: { team: "a1b2c3d4/ah2-tm4", node: "stream:main" } }, now);
  assert.deepEqual([z.groups.length, z.crumb, z.groups[0].map.leaves.length], [1, ["ah2-tm4", "main"], 3]);
  assert.ok(z.groups[0].links.every((l) => l.a !== "architect" && l.b !== "architect"));
});

test("a scrub keeps the graph subs, so the poll cursor is kept: a page already fetched stays subscribed", () => {
  const now = Date.parse(reply.observed_at);
  const s = new Map(slices);
  const id = "flow:a1b2c3d4/ah2-tm4";
  const head = { ...s.get(id).body, page_size: 1, pages: [100, 400] };
  s.set(id, { ...s.get(id), body: head });
  const back = graphSubs(s, { graphWindow: "30", graphCursor: head.start_ms + 30 * 60000 }, now);
  const pages = back.filter((x) => x.startsWith("flow-page:a1b2c3d4/ah2-tm4/"));
  assert.equal(pages.length, 2);
  assert.ok(!graphSubs(s, { graphWindow: "30" }, now).some((x) => pages.includes(x)));
  pages.forEach((p, k) => s.set(p, { id: p, body: { events: [[head.pages[k], 0, 1, 0]] } }));
  assert.deepEqual(graphSubs(s, { graphWindow: "30" }, now + 60000), back);
});

test("the Graph's scale clamps at both ends, fit fills the frame, and a drill in or out goes back to fit", () => {
  const now = Date.parse(reply.observed_at);
  const team = "a1b2c3d4/ah2-tm4";
  const ui = {};
  drillTo(ui, null);
  const groups = (s) => graphModel(slices, team, 540 * s, ui, now).groups;
  const g0 = groups(1);
  assert.equal(g0[0].map.size, 540);
  // a step inside the range moves; past either end the scale stops there, and a further step is refused
  assert.ok(rescaleTo(ui, g0, 1 * SCALE_STEP));
  assert.equal(ui.graphScale, 1.25);
  assert.ok(rescaleTo(ui, groups(ui.graphScale), 100));
  assert.equal(ui.graphScale, SCALE_MAX);
  assert.equal(rescaleTo(ui, groups(ui.graphScale), SCALE_MAX * SCALE_STEP), false);
  assert.equal(ui.graphScale, SCALE_MAX);
  assert.ok(rescaleTo(ui, groups(ui.graphScale), 0.001));
  assert.equal(ui.graphScale, SCALE_MIN);
  assert.equal(rescaleTo(ui, groups(ui.graphScale), SCALE_MIN / SCALE_STEP), false);
  assert.equal(clampScale(SCALE_MIN + 0.01), SCALE_MIN + 0.01);
  // at rest the map sits centred; any pan that keeps PAN_KEEP_PX of it on the box is kept, smaller or larger than the box
  assert.deepEqual(clampPan(undefined, 540, 0.5), { x: 135, y: 135 });
  assert.deepEqual(clampPan({ x: 0, y: 0 }, 540, 0.5), { x: 0, y: 0 });
  assert.deepEqual(clampPan({ x: 50, y: -5000 }, 540, 2), { x: 50, y: PAN_KEEP_PX - 1080 });
  assert.deepEqual(clampPan({ x: -10, y: -530 }, 540, 2), { x: -10, y: -530 });
  // a wheel zoom about a point keeps the map point under it in place
  const p = panAround({ x: -100, y: -200 }, 540, 2, 3, 300, 100);
  assert.deepEqual([(300 - p.x) / 3, (100 - p.y) / 3], [(300 + 100) / 2, (100 + 200) / 2]);
  // fit: scale 1, the map laid out at the frame's size and drawn at its corner
  rescaleTo(ui, groups(ui.graphScale), 2, { id: team, x: 10, y: 10 });
  assert.notDeepEqual(ui.graphPan[team], clampPan(undefined, 540, 2));
  fitView(ui);
  assert.equal(ui.graphScale, 1);
  assert.deepEqual(clampPan(ui.graphPan[team], 540, ui.graphScale), { x: 0, y: 0 });
  assert.equal(groups(ui.graphScale)[0].map.size, 540);
  // a drill in, then out, each start back at fit
  for (const z of [{ team, node: "stream:main" }, null]) {
    rescaleTo(ui, groups(ui.graphScale), 3);
    ui.graphPan[team] = { x: -40, y: -40 };
    drillTo(ui, z);
    assert.deepEqual([ui.graphZoom, ui.graphScale, ui.graphPan], [z, 1, {}]);
  }
});

test("a zoomed map fills the view's room, not its square, and pans until PAN_KEEP_PX of it is left", () => {
  const room = { w: 900, h: 700 };
  assert.deepEqual(frameOf(540, 4, room), { w: 900, h: 700 });
  assert.deepEqual(frameOf(540, 4, room, 14), { w: 886, h: 700 });
  // not zoomed in, or a room smaller than the square, or none measured yet: the square
  assert.deepEqual(frameOf(540, 1, room), { w: 540, h: 540 });
  assert.deepEqual(frameOf(540, 4, { w: 300, h: 300 }), { w: 540, h: 540 });
  assert.deepEqual(frameOf(540, 4, undefined), { w: 540, h: 540 });
  // the 2160 px map pans until only PAN_KEEP_PX of it is left on the box
  assert.deepEqual(clampPan({ x: -9999, y: -9999 }, 540, 4, room), { x: PAN_KEEP_PX - 2160, y: PAN_KEEP_PX - 2160 });
  // growing from the square into the room keeps the point under the pointer (the box widens about its centre)
  const near = { w: 600, h: 600 };
  const b1 = frameOf(540, 1, near);
  const b2 = frameOf(540, 2, near);
  const p = panAround({ x: 0, y: 0 }, 540, 1, 2, 400, 400, b1, b2);
  assert.deepEqual([(400 + (b2.w - b1.w) / 2 - p.x) / 2, (400 - p.y) / 2], [400, 400]);
});

// ---- Flow (graph-model.js flowModel over flow-model.js, the web Flow's own maths)

const FM = await import("../../herdr-desktop/mods/ah2/graph-model.js");
const F = await import("../../herdr-desktop/mods/ah2/flow-model.js");
const SEL = await import("../../herdr-desktop/mods/ah2/select.js");
const TM4 = "a1b2c3d4/ah2-tm4";
const WIDE = { w: 1400, h: 700 };
const inside = (r, b) => r.x >= b.x && r.y >= b.y && r.x + r.w <= b.x + b.w && r.y + r.h <= b.y + b.h;

test("Flow draws one card per member of the shown team; a lane's members sit inside their band", () => {
  const m = FM.flowModel(slices, TM4, "horizontal", 1, WIDE);
  const ids = SEL.memberIds(slices.get(`team:${TM4}`));
  assert.deepEqual(m.cards.map((c) => c.id).sort(), [...ids].sort());
  assert.equal(new Set(m.cards.map((c) => c.id)).size, m.cards.length);
  // the architect leads an open lane whose child team is lane-herdr
  const laned = new Map(slices);
  const t = laned.get(`team:${TM4}`);
  laned.set(t.id, { ...t, body: { ...t.body, streams: [{ state: "open", child_team: "lane-herdr", sub_orchestrator: "architect" }] } });
  for (const orient of ["horizontal", "vertical"]) {
    const l = FM.flowModel(laned, TM4, orient, 1, WIDE);
    assert.equal(l.bands.length, 1, orient);
    const kids = slices.get("team:a1b2c3d4/lane-herdr").body.members;
    for (const id of [`member:${TM4}/architect`, ...kids]) {
      const c = l.cards.find((x) => x.id === id);
      assert.ok(c && inside(c.rect, l.bands[0]), `${id} inside the band, ${orient}`);
    }
  }
});

test("Flow's links are the reporting lines and the first 24 briefs in flight, one per pair, a brief's kind winning over the line", () => {
  const m = FM.flowModel(slices, TM4, "horizontal", 1, WIDE);
  const team = slices.get(`team:${TM4}`);
  const edges = slices.get(`topology:${TM4}`).body.edges.parent_child;
  const sparks = SEL.sparksOf(slices, team);
  assert.ok(edges.length > 0 && sparks.length > 0, "the fixture has both");
  const carded = new Set(m.cards.map((c) => c.id));
  const kinds = F.sparkKinds(sparks);
  const want = new Map();
  for (const [a, b] of [...edges.map((e) => [e.from, e.to]), ...sparks.slice(0, 24).map((s) => [s.from, s.to])]) {
    if (carded.has(a) && carded.has(b)) want.set(F.pairKey(a, b), kinds.get(F.pairKey(a, b)) ?? "edge");
  }
  assert.deepEqual(new Map(m.links.map((l) => [l.key, l.kind])), want);
  assert.ok(m.links.some((l) => l.kind !== "edge" && edges.some((e) => F.pairKey(e.from, e.to) === l.key)), "a pair that is both is drawn once, as the brief");
  // more than MAX_SPARKS: 24 drawn, the rest counted; an end with no card drops its link and dot
  const rects = new Map([["a", { x: 0, y: 0, w: 10, h: 10 }], ["b", { x: 100, y: 0, w: 10, h: 10 }]]);
  const many = Array.from({ length: 30 }, (_, i) => ({ id: `s${i}`, from: "a", to: i < 29 ? "b" : "ghost", slug: `x${i}`, review: i === 3 }));
  const fl = F.flowLinks([{ from: "a", to: "b" }], many, rects, "horizontal");
  assert.equal(fl.dots.length, 24);
  assert.equal(fl.rest, 6);
  assert.deepEqual(fl.links.map((l) => [l.key, l.kind]), [["a|b", "review"]]);
});

test("Flow's drawn scale is the fit times the scale, clamped, and every rect is the world rect × k from the box's corner", () => {
  for (const [scale, orient, room] of [[1, "horizontal", WIDE], [2, "vertical", { w: 420, h: 600 }], [4, "horizontal", { w: 300, h: 300 }], [0.25, "vertical", WIDE]]) {
    // the members alone (no jobs or subagents: ah2-225's rows are laid out with them and tested apart)
    const plain = new Map([...slices].filter(([sid]) => !/^(jobs|subagents):/.test(sid)));
    const m = FM.flowModel(plain, TM4, orient, scale, room);
    const team = slices.get(`team:${TM4}`);
    const ids = SEL.memberIds(team);
    const nodes = F.flowNodes(slices, team, ids, SEL.laneChildren(slices, team, ids));
    const active = F.flowActive(slices, team, nodes);
    const stage = { w: room.w, h: room.h - FM.LEGEND_H };
    const k = FM.clampScale(F.fitView(F.flowLayout(nodes, active, orient).box, stage.w, stage.h).k * scale);
    // ah2-456 N1: the fit is the titled layout's; the rects are laid out at k
    const lay = F.flowLayout(nodes, active, orient, k);
    assert.equal(m.k, k);
    for (const c of m.cards) {
      const r = lay.pos.get(c.id);
      assert.deepEqual(c.rect, { x: (r.x - lay.box.x) * k, y: (r.y - lay.box.y) * k, w: r.w * k, h: r.h * k });
    }
  }
  assert.equal(FM.flowModel(slices, TM4, null, 1, null).stage.w, FM.MAP_PX, "before the first measure the stage is the map's square");
});

test("the stored Map | Flow choice: Flow only when stored so; an orientation only when stored so, else the stage's shape picks it", () => {
  for (const stored of [undefined, null, {}, "flow", 7, { mode: "radial" }, { mode: "FLOW" }]) assert.equal(FM.graphChoice(stored).mode, "map", JSON.stringify(stored));
  assert.deepEqual(FM.graphChoice({ mode: "flow", orient: "vertical" }), { mode: "flow", orient: "vertical" });
  assert.deepEqual(FM.graphChoice({ mode: "flow", orient: "diagonal" }), { mode: "flow", orient: null });
  assert.deepEqual(FM.graphChoice({ mode: "map", orient: "horizontal" }), { mode: "map", orient: "horizontal" });
  // nothing stored: a narrow stage opens vertical, a wide one horizontal; a stored orientation is kept whatever the shape
  assert.equal(FM.flowModel(slices, TM4, null, 1, { w: 420, h: 700 }).orient, "vertical");
  assert.equal(FM.flowModel(slices, TM4, null, 1, { w: 420, h: 700 }).picked, "vertical");
  assert.equal(FM.flowModel(slices, TM4, null, 1, { w: 1600, h: 700 }).orient, "horizontal");
  assert.equal(FM.flowModel(slices, TM4, "horizontal", 1, { w: 420, h: 700 }).orient, "horizontal");
  assert.equal(FM.flowModel(slices, TM4, "horizontal", 1, { w: 420, h: 700 }).picked, null);
  assert.equal(FM.flowModel(slices, TM4, "vertical", 1, { w: 1600, h: 700 }).orient, "vertical");
});

test("Flow's pan: at rest centred across and at the top; any pan kept while PAN_KEEP_PX shows; a zoom keeps the point under it", () => {
  const stage = { w: 400, h: 300 };
  const small = { w: 200, h: 100 };
  assert.deepEqual(FM.flowPan(undefined, small, stage), { x: 100, y: 0 }, "no stored pan: today's rest");
  assert.deepEqual(FM.flowPan({ x: 200, y: 100 }, small, stage), { x: 200, y: 100 }, "smaller content: a 100 px pan is kept");
  assert.deepEqual(FM.flowPan({ x: 9999, y: -9999 }, small, stage), { x: 400 - FM.PAN_KEEP_PX, y: FM.PAN_KEEP_PX - 100 }, "held with PAN_KEEP_PX showing");
  const big = { w: 800, h: 600 };
  assert.deepEqual(FM.flowPan(undefined, big, stage), { x: -200, y: 0 });
  assert.deepEqual(FM.flowPan({ x: 50, y: 50 }, big, stage), { x: 50, y: 50 });
  assert.deepEqual(FM.flowPan({ x: -900, y: -900 }, big, stage), { x: FM.PAN_KEEP_PX - 800, y: FM.PAN_KEEP_PX - 600 });
  assert.deepEqual(FM.flowPan({ x: 0, y: 0 }, { w: 20, h: 20 }, stage), { x: 0, y: 0 });
  assert.deepEqual(FM.flowPan({ x: 999, y: -999 }, { w: 20, h: 20 }, stage), { x: 380, y: 0 }, "content under PAN_KEEP_PX stays whole");
  const p = { x: -100, y: -100 };
  const [px, py] = [150, 120];
  const q = FM.flowPanAround(p, big, stage, 1, 1.25, px, py);
  assert.deepEqual([(px - q.x) / 1.25, (py - q.y) / 1.25], [px - p.x, py - p.y], "the content point under (px, py) stays there");
});

test("Flow's frame: a team not arrived is pending, a stopped one closed, an empty one has no stage and no throw", () => {
  const noTeam = new Map([...slices].filter(([id]) => id !== `team:${TM4}`));
  assert.equal(FM.flowModel(noTeam, TM4, null, 1, WIDE).pending, true);
  assert.equal(FM.flowModel(slices, "a1b2c3d4/gone-team", null, 1, WIDE).closed, true);
  const empty = new Map(slices);
  const t = empty.get(`team:${TM4}`);
  empty.set(t.id, { ...t, body: { ...t.body, orchestrator: null, members: [] } });
  const m = FM.flowModel(empty, TM4, null, 1, WIDE);
  assert.equal(m.cards.length, 0, "the view shows Members 0 / None");
  assert.deepEqual([m.links.length, m.dots.length, m.bands.length], [0, 0, 0]);
});

test("the wheel: every scroll zooms, a line delta or a trackpad's pixel delta with no key, at the web's factors; never a pan", () => {
  const none = { control: false, platform: false };
  assert.deepEqual(wheelAct({ delta: { x: 0, y: 40 }, delta_lines: { x: 0, y: 2 }, modifiers: none }), { zoom: Math.exp(2 * 0.05) });
  assert.deepEqual(wheelAct({ delta: { x: 3, y: -12 }, modifiers: none }), { zoom: Math.exp(-12 * 0.002) });
  assert.deepEqual(wheelAct({ delta: { x: 0, y: 30 }, modifiers: none }), { zoom: Math.exp(30 * 0.002) }, "up zooms in");
  assert.deepEqual(wheelAct({ delta: { x: 0, y: -50 }, modifiers: { control: true, platform: false } }), { zoom: Math.exp(-50 * 0.002) });
  assert.deepEqual(wheelAct({ delta: { x: 0, y: 30 }, modifiers: { control: false, platform: true } }), { zoom: Math.exp(30 * 0.002) });
  assert.equal(wheelAct({ delta: { x: 25, y: 0 }, modifiers: none }), null, "a horizontal scroll is ignored");
  assert.equal(wheelAct({ delta: { x: 0, y: 0 }, modifiers: none }), null);
  for (const e of [{ delta: { x: 7, y: 9 }, modifiers: none }, { delta: { x: 0, y: 1 }, delta_lines: { x: 0, y: 1 }, modifiers: none }]) {
    assert.equal(wheelAct(e).pan, undefined, "a scroll never pans");
  }
});

test("the drag: no pan under DRAG_PX, a clamped pan from there on, and its release is not a click", () => {
  const clamp = (p) => clampPan(p, 100, 2); // a 200 px map in a 100 px frame: pan x, y in -152..52 (PAN_KEEP_PX shows)
  const press = { x0: 50, y0: 50, x: 50, y: 50, dragged: false };
  assert.deepEqual(dragAct(press, { x: 52, y: 52 }, { x: -50, y: -50 }, clamp), { dragged: false, pan: null }, "2.8 px is a click");
  assert.deepEqual(dragAct(press, { x: 50 + DRAG_PX, y: 50 }, { x: -50, y: -50 }, clamp), { dragged: true, pan: { x: -46, y: -50 } });
  assert.deepEqual(dragAct(press, { x: 90, y: 20 }, { x: -50, y: -50 }, clamp), { dragged: true, pan: { x: -10, y: -80 } });
  assert.deepEqual(dragAct(press, { x: 200, y: -200 }, { x: -50, y: -50 }, clamp), { dragged: true, pan: { x: 52, y: -152 } }, "clamped");
  const held = { x0: 50, y0: 50, x: 80, y: 80, dragged: true };
  assert.deepEqual(dragAct(held, { x: 81, y: 80 }, { x: -20, y: -20 }, clamp), { dragged: true, pan: { x: -19, y: -20 } }, "a drag stays one back under DRAG_PX");
  const fits = (p) => clampPan(p, 100, 0.5); // a 50 px map in its 100 px frame drags too, held with PAN_KEEP_PX on it
  assert.deepEqual(dragAct(press, { x: 60, y: 45 }, { x: 25, y: 25 }, fits).pan, { x: 35, y: 20 });
  assert.deepEqual(dragAct(press, { x: 90, y: 10 }, { x: 25, y: 25 }, fits).pan, { x: 52, y: -2 });
  assert.equal(wasDrag({ dragged: true, live: true, end: 0 }, 1000), true);
  assert.equal(wasDrag({ dragged: true, live: false, end: 1000 }, 1000 + CLICK_MS - 1), true, "the release of a drag does not click");
  assert.equal(wasDrag({ dragged: true, live: false, end: 1000 }, 1000 + CLICK_MS), false, "a key press later clicks");
  assert.equal(wasDrag({ dragged: false, live: false, end: 1000 }, 1001), false, "a click is a click");
  assert.equal(wasDrag(undefined, 1), false);
  const ui = { graphDrag: { dragged: true, live: true, end: 0 } };
  fitView(ui);
  assert.equal(wasDrag(ui.graphDrag, 1), false, "a drill, mode or team switch ends a drag whose stage may be gone");
});

test("the eased scale leaves its start, moves one way only, and lands exactly on the target at EASE_MS", () => {
  const at = (ms) => easedScale(1, 2, 1000, 1000 + ms);
  assert.equal(at(0), 1);
  const steps = [40, 100, 200, 300, 399].map(at);
  steps.reduce((prev, s) => (assert.ok(s > prev && s < 2), s), 1);
  assert.ok(at(100) - 1 > 0.5, "ease-out: past half way within a quarter of the time");
  assert.equal(at(EASE_MS), 2);
  assert.equal(at(EASE_MS * 3), 2);
  for (let ms = 0; ms <= EASE_MS; ms += 10) {
    const s = easedScale(SCALE_MAX, SCALE_MIN, 0, ms);
    assert.ok(s >= SCALE_MIN && s <= SCALE_MAX, `${s} at ${ms} ms`);
  }
});

// ah2-138: a wheel's ease has no slow start, so a turning wheel keeps up with the hand; it lands exactly at WHEEL_EASE_MS.
test("the wheel's ease is fastest at its start, shrinks every frame, and lands exactly on the target at WHEEL_EASE_MS", () => {
  const at = (ms) => easedScale(1, 2, 1000, 1000 + ms, true);
  assert.equal(at(0), 1);
  const steps = [];
  for (let ms = 8; ms <= WHEEL_EASE_MS; ms += 8) steps.push(at(ms) - at(ms - 8));
  steps.reduce((prev, d) => (assert.ok(d > 0 && d < prev, `step ${d} after ${prev}`), d), Infinity);
  assert.equal(at(WHEEL_EASE_MS), 2);
  assert.equal(at(WHEEL_EASE_MS * 3), 2);
  assert.ok(at(WHEEL_EASE_MS - 1) < 2, "never past the target");
  assert.ok(WHEEL_EASE_MS < EASE_MS);
  assert.equal(easedScale(1, 2, 1000, 1100), 1 + spring(100 / EASE_MS), "a button keeps the web's curve");
});

// ah2-103: a Graph member opens its pane by the sidebar's path, so the Map leaf and the Flow card carry the pane the sidebar's row does.
test("the Map leaf and the Flow card carry the member's pane when it has one, none when it does not", () => {
  const panes = (list) => Object.fromEntries(list.map((x) => [x.id.split("/").pop(), x.pane]));
  const want = { "@orchestrator": "t1", implementor: null, reviewer: null, architect: null };
  assert.deepEqual(panes(graphModel(slices, TM4).groups[0].map.leaves), want);
  assert.deepEqual(panes(FM.flowModel(slices, TM4, "horizontal", 1, WIDE).cards), want);
  // a lane's member reads its lane's summary; a proven-dead member has none
  const laned = new Map(slices);
  const t = laned.get(`team:${TM4}`);
  laned.set(t.id, { ...t, body: { ...t.body, streams: [{ state: "open", child_team: "lane-herdr", sub_orchestrator: "architect" }] } });
  const ls = laned.get("team-summary:a1b2c3d4/lane-herdr");
  const arch = "member:a1b2c3d4/lane-herdr/architect";
  laned.set(ls.id, { ...ls, body: { ...ls.body, member_states: { ...ls.body.member_states, [arch]: { ...ls.body.member_states[arch], pane_id: "t8" } } } });
  assert.equal(FM.flowModel(laned, TM4, "horizontal", 1, WIDE).cards.find((c) => c.id === arch).pane, "t8");
  const dead = new Map(slices);
  const sum = dead.get("team-summary:9f8e7d6c/engram-rc");
  const ms = sum.body.member_states;
  dead.set(sum.id, { ...sum, body: { ...sum.body, member_states: { ...ms, "member:9f8e7d6c/engram-rc/implementor": { ...ms["member:9f8e7d6c/engram-rc/implementor"], pane_id: "t9" } } } });
  assert.equal(graphModel(dead, "9f8e7d6c/engram-rc").groups[0].map.leaves.find((n) => n.id.endsWith("/implementor")).pane, null);
});

// ---- the Flow's look (spec herdr-graph-polish): the web's colours, glyphs, edges, age text and the briefs' moving dots

const WEB_CSS = readFileSync(join(root, "web", "ui", "ui.css"), "utf8");
const cssBlock = (head) => {
  const at = WEB_CSS.indexOf(head);
  return WEB_CSS.slice(at, WEB_CSS.indexOf("\n}", at));
};
const cssVar = (block, name) => new RegExp(`--${name}:\\s*(#[0-9a-f]{6})`, "i").exec(block)?.[1];

test("the mod's role, working and review colours are web/ui/ui.css's own, per appearance", () => {
  const blocks = { dark: cssBlock(":root {"), light: cssBlock(':root[data-theme="light"] {') };
  for (const [th, w] of Object.entries(FM.WEB)) {
    const b = blocks[th];
    for (const [k, css] of [["accent", "accent"], ["working", "working"], ["review", "review"], ["dim", "dim"], ["lineRow", "line-row"]]) assert.equal(w[k], cssVar(b, css) ?? cssVar(blocks.dark, css), `${th} ${k}`);
    for (const [role, hex] of Object.entries(w.role)) {
      if (hex === null) assert.match(b.includes("--role-orchestrator") ? b : blocks.dark, /--role-orchestrator:\s*var\(--ink\)/, `${th} ${role}`);
      else assert.equal(hex, cssVar(b, `role-${role}`), `${th} ${role}`);
    }
  }
});

test("a card's style: active ◐ tinted working, a reviewer at work ◆ tinted review, idle its state's glyph; an unknown role is neutral", () => {
  const card = (role, state, running = false) => ({ role, state, running });
  const work = FM.cardStyle(card("implementor", "working"), true, false, "#17191d");
  assert.deepEqual([work.glyph, work.mark, work.tag, work.name, work.line, work.bold], ["◐", FM.WEB.dark.working, FM.WEB.dark.working, FM.WEB.dark.role.implementor, FM.WEB.dark.accent, true]);
  assert.equal(work.fill, FM.mix(FM.WEB.dark.working, "#17191d", 0.12));
  const lightWork = FM.cardStyle(card("implementor", "working"), true, true, "#ffffff");
  assert.equal(lightWork.mark, FM.WEB.light.accent, "the light working mark is the accent, as --working-mark");
  const rev = FM.cardStyle(card("reviewer", "working"), true, true, "#ffffff");
  assert.deepEqual([rev.glyph, rev.mark, rev.tag, rev.name], ["◆", FM.WEB.light.review, FM.WEB.light.review, FM.WEB.light.role.reviewer]);
  assert.equal(FM.cardStyle(card("orchestrator", "working"), true, false, "#17191d").name, null, "the orchestrator's name is the theme's ink");
  for (const role of ["", "custom-role", undefined, "neutral", "__proto__"]) assert.equal(FM.cardStyle(card(role, "working"), true, false, "#17191d").name, FM.WEB.dark.role.neutral, String(role));
  const idle = FM.cardStyle(card("implementor", "idle"), false, false, "#17191d");
  assert.deepEqual([idle.glyph, idle.mark, idle.fill, idle.line, idle.name, idle.bold], ["○", FM.WEB.dark.dim, null, null, null, false]);
  assert.equal(FM.cardStyle(card("qa", "gone"), false, true, "#ffffff").glyph, "×");
  assert.equal(FM.cardStyle(card("x", "weird"), false, true, "#ffffff").glyph, "?");
  const off = FM.cardStyle(card("reviewer", "working"), false, true, "#ffffff");
  assert.deepEqual([off.glyph === "◆", off.fill, FM.isReviewing(card("reviewer", "working"), false)], [false, null, false], "a reviewer off the active set is not reviewing");
});

test("leaving the Graph stops the dot clock and closes the sheet; Go to pane finds an undrawn member's pane in the summaries", () => {
  let cancelled = 0;
  const v = { graphTravel: { cancel: () => cancelled++ }, graphSheet: "team:a/@implementor" };
  FM.leaveGraph(v);
  assert.deepEqual([cancelled, v.graphTravel, v.graphSheet], [1, null, null]);
  const slices = new Map([["view:summary", { body: {} }], ["team-summary:team:b", { body: { member_states: { "team:b/@qa": { liveness: "live", pane_id: "p7" } } } }]]);
  assert.equal(FM.paneOfMember(slices, "team:b/@qa"), "p7");
  assert.equal(FM.paneOfMember(slices, "team:b/@nobody"), null);
});

test("an edge's style: a reporting line thin in the theme's muted, a brief 2 px accent, a review 2 px dashed review", () => {
  assert.deepEqual(FM.edgeStyle("edge", false), { color: null, width: 1, dash: false });
  assert.deepEqual(FM.edgeStyle("brief", false), { color: FM.WEB.dark.accent, width: 2, dash: false });
  assert.deepEqual(FM.edgeStyle("review", true), { color: FM.WEB.light.review, width: 2, dash: true });
  assert.equal(FM.dotColor(false, false), FM.WEB.dark.working);
  assert.equal(FM.dotColor(true, true), FM.WEB.light.review);
});

test("the age text is the web's: seconds under 90, minutes under 90, then hours", () => {
  assert.deepEqual([0, 8000, 89999, 90000, 180000, 5399999, 5400000, 7200000].map((ms) => FM.ageText(ms)), ["0 s ago", "8 s ago", "89 s ago", "2 m ago", "3 m ago", "90 m ago", "2 h ago", "2 h ago"]);
});

test("a brief's dot is a pure function of time: along its link by length at the web's pace, sender to receiver, round again", () => {
  const cmds = [["M", 0, 0], ["L", 100, 0], ["L", 100, 100]]; // 200 long
  const fwd = FM.trackOf(cmds);
  const back = FM.trackOf(cmds, true);
  const near = (p, x, y) => assert.ok(Math.abs(p.x - x) < 1e-6 && Math.abs(p.y - y) < 1e-6, `${JSON.stringify(p)} ≠ ${x},${y}`);
  const T = FM.DOT_MS.brief;
  near(FM.dotAt(fwd, 1000, 1000), 0, 0);
  near(FM.dotAt(fwd, 1000, 1000 + T / 4), 50, 0);
  near(FM.dotAt(fwd, 1000, 1000 + T / 2), 100, 0);
  near(FM.dotAt(fwd, 1000, 1000 + T + T / 4), 50, 0);
  near(FM.dotAt(back, 1000, 1000), 100, 100);
  near(FM.dotAt(back, 1000, 1000 + T / 4), 100, 50);
  near(FM.dotAt(fwd, 0, FM.DOT_MS.review / 2, true), 100, 0);
  near(FM.dotAt(fwd, 0, 777, false, true), 100, 0); // reduced motion: the midpoint, whatever the time
  const curve = FM.trackOf([["M", 0, 0], ["C", 50, 0, 50, 100, 100, 100]]);
  near(curve.at(-1), 100, 100);
  const m = FM.flowModel(slices, TM4, "horizontal", 1, WIDE);
  assert.ok(m.dots.length > 0 && m.dots.every((d) => d.pts.length > 1));
});

test("the dots' clock: none with nothing in flight; one for all dots; it ends when the last brief lands or the Graph stops drawing", async () => {
  const spawned = [];
  const cx = { spawn: (f) => { const h = { done: false, is_done: () => h.done, run: f }; spawned.push(h); return h; } };
  const v = {};
  assert.equal(FM.travelClock(v, cx, FM.travelsOf(v, [], Date.now())), false);
  assert.equal(spawned.length, 0, "no timer with nothing in flight");
  assert.equal(FM.travelClock(v, cx, FM.travelsOf(v, [{ key: "a" }, { key: "b" }], Date.now())), true);
  assert.equal(FM.travelClock(v, cx, FM.travelsOf(v, [{ key: "a" }, { key: "b" }], Date.now())), false, "one clock for every dot");
  assert.equal(spawned.length, 1);
  let notes = 0;
  const run = (h, then) => h.run({ sleep: async () => then(), notify: () => notes++ }).then(() => { h.done = true; });
  await run(spawned[0], () => notes === 2 && FM.travelsOf(v, [], Date.now())); // the last brief lands after two frames
  assert.equal(notes, 2, "the clock stopped once nothing was in flight");
  FM.travelClock(v, cx, FM.travelsOf(v, [{ key: "c" }], Date.now()));
  v.graphSeen = Date.now() - FM.SHOWN_GAP_MS - 1; // the Graph tab was hidden: no render since
  notes = 0;
  await run(spawned[1], () => {});
  assert.equal(notes, 0, "a hidden Graph ends the clock");
});

test("Open in browser: the web's own Graph address for the shown team on ahd's port; disabled, saying why, with no port or team", () => {
  assert.deepEqual(FM.webGraphLink(55821, "cb701b81/ah2"), { url: "http://127.0.0.1:55821/ui/#/graph?team=team%3Acb701b81%2Fah2", why: null });
  const noPort = FM.webGraphLink(null, "cb701b81/ah2");
  assert.equal(noPort.url, null);
  assert.match(noPort.why, /not known/);
  assert.equal(FM.webGraphLink(55821, null).url, null);
  assert.match(FM.webGraphLink(55821, null).why, /no team/);
});

test("Amendment 4: a blocked card shows the blocked glyph in the theme's blocked colour; the light reviewing border is the full review", () => {
  for (const lt of [false, true]) {
    const base = lt ? "#ffffff" : "#17191d";
    const blocked = FM.cardStyle({ role: "implementor", state: "blocked" }, true, lt, base);
    const working = FM.cardStyle({ role: "implementor", state: "working" }, true, lt, base);
    assert.equal(blocked.glyph, "❚❚");
    assert.equal(blocked.mark, null, "null: the view draws it in theme().blocked");
    assert.notEqual(blocked.glyph, working.glyph, "working and blocked never look the same");
  }
  assert.equal(FM.cardStyle({ role: "reviewer", state: "working" }, true, true, "#ffffff").line, FM.WEB.light.review);
  assert.equal(FM.cardStyle({ role: "reviewer", state: "working" }, true, false, "#17191d").line, FM.mix(FM.WEB.dark.review, "#17191d", 0.6), "dark keeps the web's mix");
});

test("Amendment 4: seconds only while the dot clock runs; without it an age under a minute is 'just now', then minutes", () => {
  assert.deepEqual([0, 8000, 59999, 60000, 89999, 180000, 7200000].map((ms) => FM.ageText(ms, false)), ["just now", "just now", "just now", "1 m ago", "1 m ago", "3 m ago", "2 h ago"]);
  assert.deepEqual([8000, 89999].map((ms) => FM.ageText(ms, true)), ["8 s ago", "89 s ago"]);
});

// ---- the agent's sheet (spec herdr-graph-agent-details)
const MM = await import("../../herdr-desktop/mods/ah2/member-model.js");
const WEB_MS = await import("../../web/ui/member-summary.js");

test("the sheet's member model is the web's memberModel, field for field and in its order; a member not held reads as gone", () => {
  const ids = [...slices.keys()].filter((k) => k.startsWith("member:"));
  assert.ok(ids.length > 3);
  for (const id of [...ids, "member:a1b2c3d4/no-such-team/ghost"]) {
    const ui = FM.sheetUi({ graphTeam: id.split("/").slice(0, 2).join("/").replace(/^member:/, "") });
    const mine = MM.memberModel(slices, ui, id, MM.SUMMARY_MESSAGES);
    const web = WEB_MS.memberModel(slices, ui, id, WEB_MS.SUMMARY_MESSAGES);
    assert.deepEqual(Object.keys(mine), Object.keys(web), id);
    assert.deepEqual(mine, web, id);
    assert.deepEqual(MM.memberLeaseIds(slices, ui, id), WEB_MS.memberLeaseIds(slices, ui, id), id);
  }
  const gone = MM.memberModel(slices, {}, "member:a1b2c3d4/no-such-team/ghost");
  assert.deepEqual([gone.state, gone.gone, gone.ctx, gone.rows], ["gone", true, "—", []]);
  const withRows = ids.find((id) => (slices.get(id).body.last_exchanges ?? []).length > 0);
  if (withRows) assert.deepEqual(MM.exchangeRows(slices, slices.get(withRows).body.last_exchanges), WEB_MS.exchangeRows(slices, slices.get(withRows).body.last_exchanges, 12, { showInternal: false }));
  const x = MM.graphExtras(slices, {}, `team:${TM4}`, `member:${TM4}/implementor`);
  assert.deepEqual([x.tokens, x.files, x.task.length > 0, typeof x.busyLabel], [null, null, true, "string"], "tokens and files are not held: the sheet draws —");
});

test("the sheet's slices are held only while it is open: the web's lease for its member", () => {
  const id = `member:${TM4}/@orchestrator`;
  const lease = MM.memberLeaseIds(slices, FM.sheetUi({ graphTeam: TM4 }), id);
  assert.ok(lease.length > 0);
  const closed = FM.graphSubs(slices, { graphTeam: TM4 });
  const open = FM.graphSubs(slices, { graphTeam: TM4, graphSheet: id });
  for (const l of lease) assert.ok(open.includes(l), l);
  const extra = open.filter((s) => !closed.includes(s));
  assert.deepEqual(extra.sort(), lease.filter((l) => !closed.includes(l)).sort(), "opening adds the lease and nothing else");
  assert.deepEqual(FM.graphSubs(slices, { graphTeam: TM4, graphSheet: null }), closed, "closing drops it");
});

test("a click on a node opens its sheet, again closes it, another swaps it, a drag does not; Go to pane jumps or says why not", () => {
  const v = { graphSheet: null, graphDrag: null };
  assert.equal(FM.sheetClick(v, "a", 1000), true);
  assert.equal(v.graphSheet, "a");
  FM.sheetClick(v, "b", 1000);
  assert.equal(v.graphSheet, "b", "another node swaps it");
  FM.sheetClick(v, "b", 1000);
  assert.equal(v.graphSheet, null, "the same node closes it");
  v.graphDrag = { dragged: true, live: false, end: 1000 };
  assert.equal(FM.sheetClick(v, "a", 1000 + FM.CLICK_MS - 1), false, "the release of a drag is not a click");
  assert.equal(v.graphSheet, null);
  assert.deepEqual(FM.paneAct("t7", "implementor", false), { cmd: "pane.focus", args: { terminal: "t7" }, why: null });
  assert.deepEqual(FM.paneAct(null, "implementor", true), { cmd: null, args: null, why: "No pane: implementor is gone" });
  assert.equal(FM.paneAct(null, "implementor", false).why, "No pane for implementor on this herdr");
  assert.equal(FM.memberPageLink(55821, "member:cb701b81/ah2/implementor").url, "http://127.0.0.1:55821/ui/#/member/member%3Acb701b81%2Fah2%2Fimplementor");
  assert.equal(FM.memberPageLink(null, "member:x/y/z").url, null);
});

test("V10: each Flow lane takes its role class's web colour (Lead and Sub-orchestrators sub-orchestrator, Advise architect, Implement implementor, Review violet, Test QA); others neutral", () => {
  for (const lt of [false, true]) {
    const w = lt ? FM.WEB.light : FM.WEB.dark;
    assert.deepEqual([0, 1, 2, 3, 4].map((i) => FM.laneStyle(i, lt).color), [w.role["sub-orchestrator"], w.role.architect, w.role.implementor, w.review, w.role.qa]);
    assert.equal(FM.laneStyle(5, lt).color, w.role["sub-orchestrator"], "ah2-373: the Sub-orchestrators column");
    assert.equal(FM.laneStyle(6, lt).color, w.role.neutral, "a lane with no known class is neutral");
    assert.equal(FM.laneStyle(-1, lt).color, w.role.neutral);
    assert.equal(FM.laneStyle(2, lt).band, `${w.role.implementor}0d`, "the band is the colour at 5 %");
  }
  for (const o of ["horizontal", "vertical"]) {
    const m = FM.flowModel(slices, TM4, o, 1, WIDE);
    assert.equal(m.lanes.length, m.labels.length, o);
    // ah2-373 R6: only populated columns are drawn, each keeping its own column's colour
    assert.deepEqual(m.lanes.map((l) => l.i), m.labels.map((l) => l.i), o);
    assert.ok(m.lanes.every((l) => l.w > 0 && l.h > 0 && l.rule > 0), o);
  }
});

// ah2-373 Amendment 8: a layout change settles over SETTLE_MS on the dots' clock and then stops; the first draw and reduced motion are instant.
test("after a layout change Flow settles for SETTLE_MS, then is at rest; reduced motion never animates", () => {
  const card = (id, x) => ({ id, rect: { x, y: 10, w: 220, h: 64 }, card: { name: id } });
  const model = (cards) => ({ box: { x: 0, y: 0 }, k: 1, cards, unders: [], bands: [], labels: [] });
  const v = {};
  assert.equal(FM.settle(v, model([card("a", 0)]), 1000).active, false, "the first draw is placed at once");
  const moved = model([card("a", 100), card("b", 400)]);
  const s = FM.settle(v, moved, 2000);
  assert.equal(s.active, true, "a moved and an arriving card start a settle");
  assert.equal(s.at("c:a").x, 0, "it starts where the card was drawn");
  assert.ok(FM.settle(v, moved, 2200).at("c:a").x > 0 && FM.settle(v, moved, 2200).at("c:b").o < 1, "mid-way: moving, fading in");
  assert.equal(FM.settle(v, moved, 2000 + FM.SETTLE_MS).active, false, "at rest once SETTLE_MS has passed");
  assert.equal(FM.settle(v, moved, 2000 + FM.SETTLE_MS).at("c:a").x, 100);
  assert.equal(FM.settle({}, moved, 0, true).active, false);
  const r = {};
  FM.settle(r, moved, 0, true);
  assert.equal(FM.settle(r, model([card("a", 300)]), 10, true).active, false, "reduced motion: placed at once");
});

test("ah2-398 F2: Flow's scale stops where its drawing stops, and zooms back in on the first step", () => {
  // a large team fits at 0.5: under scale 0.5 the drawing (fit × scale) is held at SCALE_MIN, so the scale is too
  const m = { box: { x: 0, y: 0, w: 1000, h: 1000 }, fit: 0.5, k: 0.5, stage: { w: 500, h: 500 }, size: { w: 500, h: 500 } };
  const ui = { graphScale: 1, graphPan: {} };
  assert.ok(flowRescale(ui, m, 1 / SCALE_STEP / SCALE_STEP / SCALE_STEP / SCALE_STEP));
  assert.equal(ui.graphScale, 0.5);
  assert.equal(flowRescale(ui, { ...m, k: SCALE_MIN }, 0.5 / SCALE_STEP), false);
  assert.ok(m.fit * flowClamp(ui.graphScale * SCALE_STEP, m) > SCALE_MIN);
  // a team that fits at the minimum or above zooms as before: the plain clamp
  assert.equal(flowClamp(SCALE_MIN, { ...m, fit: 1.2 }), SCALE_MIN);
  assert.equal(flowClamp(0.1, null), SCALE_MIN);
});

test("ah2-718: under Reduced, a burst of wheel ticks with no frame between them keeps the world point under the cursor there", () => {
  const draw = (s) => FM.flowModel(slices, TM4, "horizontal", s, WIDE);
  const v = { graphMode: "flow", graphScale: 1, graphPan: {}, graphRoom: WIDE };
  const redraw = () => { v.graphMemo = { key: [0, 0, 0, 0, 0, v.graphScale, 0, 0, "flow"], m: draw(v.graphScale) }; }; // graph-view.js graphOf: key[5] is the scale, [8] the mode
  const at = { x: 300, y: 200 };
  const world = () => {
    const m = draw(v.graphScale);
    const p = FM.flowPan(v.graphPan.flow, m.size, m.stage);
    return { x: (at.x - p.x) / m.k, y: (at.y - p.y) / m.k, k: m.k };
  };
  const drift = (a, b) => Math.hypot(a.x - b.x, a.y - b.y) * b.k;
  const tick = () => FM.jumpTo(v, flowClamp(v.graphScale * 1.1, v.graphMemo.m), at);
  redraw();
  const w0 = world();
  for (let i = 0; i < 4; i++) tick();
  assert.ok(v.graphScale > 1, "the burst zoomed");
  assert.ok(drift(w0, world()) <= 0.5, `drift ${drift(w0, world())} px`);
  // the nearest case that must still zoom: a tick on a fresh drawing (after the redraw) rescales, about the same point
  redraw();
  const s = v.graphScale;
  assert.equal(tick(), true);
  assert.ok(v.graphScale > s);
  assert.ok(drift(w0, world()) <= 0.5, `drift ${drift(w0, world())} px`);
});

// ah2-722: graph-view.js easeTo under Reduced (zoomFrom, reducedJump) and graphOf's redraw (applyPending), Flow and Map. A Map tick's
// point is in the box drawn when it arrived (a box sits centred in the room: graph-view.js group()).
function reducedStage(mode) {
  const room = { w: 800, h: 700 };
  const flow = mode === "flow";
  const v = { graphMode: mode, graphScale: 1, graphPan: {}, graphRoom: flow ? WIDE : room };
  const draw = (s) => (flow ? FM.flowModel(slices, TM4, "horizontal", s, WIDE) : FM.graphModel(slices, TM4, FM.MAP_PX * s, v));
  const redraw = () => {
    v.graphMemo = { key: [0, 0, 0, 0, 0, v.graphScale, 0, 0, v.graphMode], m: draw(v.graphScale) }; // graphOf's key: [5] scale, [8] mode
    if (FM.applyPending(v, true)) redraw();
  };
  const SX = 330, SY = 260; // the cursor, in the room (Map) or on the stage (Flow)
  const left = (s) => (room.w - FM.frameOf(FM.MAP_PX, s, room).w) / 2;
  const id = () => draw(1).groups[0].id;
  const at = () => (flow ? { x: SX, y: SY } : { id: id(), x: SX - left(v.graphMemo.key[5]), y: SY });
  const world = () => {
    const s = v.graphScale;
    if (flow) {
      const m = draw(s);
      const p = FM.flowPan(v.graphPan.flow, m.size, m.stage);
      return { x: (SX - p.x) / m.k, y: (SY - p.y) / m.k, k: m.k };
    }
    const p = clampPan(v.graphPan[id()], FM.MAP_PX, s, FM.frameOf(FM.MAP_PX, s, room));
    return { x: (SX - left(s) - p.x) / s, y: (SY - p.y) / s, k: s };
  };
  const clamp = (x) => flowClamp(x, flow ? v.graphMemo.m : null);
  const tick = (by = 1.1) => FM.reducedJump(v, clamp(clamp(FM.zoomFrom(v)) * by), at());
  const fit = () => FM.reducedJump(v, 1, null, true);
  const fitBtn = () => FM.reducedFit(v, clamp(1), clamp(v.graphScale)); // graph-view.js easeTo's Reduced Fit
  return { v, redraw, world, tick, fit, fitBtn, drift: (a, b) => Math.hypot(a.x - b.x, a.y - b.y) * b.k };
}

for (const mode of ["flow", "map"]) {
  test(`ah2-722 (${mode}): under Reduced a burst of N ticks with no redraw ends at ×1.1^N after one redraw, the cursor's point kept`, () => {
    const { v, redraw, world, tick, drift } = reducedStage(mode);
    redraw();
    const w0 = world();
    const N = 4;
    assert.equal(tick(), true, "a tick on a fresh drawing jumps at once");
    assert.equal(v.graphPending, null, "and leaves nothing pending");
    for (let i = 1; i < N; i++) assert.equal(tick(), false, "a tick on the stale drawing is kept");
    assert.ok(Math.abs(v.graphPending.target - 1.1 ** N) < 1e-9, "the kept ticks compound");
    redraw();
    assert.ok(Math.abs(v.graphScale - 1.1 ** N) < 1e-9, `scale ${v.graphScale}`);
    assert.equal(v.graphPending, null, "cleared when applied");
    assert.ok(drift(w0, world()) <= 0.5, `drift ${drift(w0, world())} px`);
  });
}

test("ah2-722: a Fit on a stale drawing lands after the redraw; a Fit replaces kept ticks and a tick replaces a kept Fit; Full clears", () => {
  const { v, redraw, tick, fit } = reducedStage("flow");
  redraw();
  tick();
  tick(); // kept
  assert.equal(fit(), false);
  assert.deepEqual(v.graphPending, { target: 1, at: null, fit: true, drawn: 1 }, "the Fit replaced the kept tick");
  redraw();
  assert.deepEqual([v.graphScale, v.graphPan, v.graphPending], [1, {}, null], "the Fit landed, centred");
  // the nearest case that must not be a Fit: a tick after a kept Fit replaces it, compounding from the Fit's scale
  tick();
  fit();
  tick();
  assert.deepEqual([v.graphPending.target, v.graphPending.fit], [1.1, false]);
  // Motion set to Full: the slot is cleared, never applied
  v.graphMemo = { ...v.graphMemo, key: [...v.graphMemo.key.slice(0, 5), v.graphScale, 0, 0, "flow"] };
  const s = v.graphScale;
  assert.equal(FM.applyPending(v, false), false);
  assert.deepEqual([v.graphPending, v.graphScale], [null, s]);
});

test("ah2-722: a drill or a mode switch (fitView) clears a kept Reduced jump; a redraw still due keeps it", () => {
  const { v, redraw, tick } = reducedStage("map");
  redraw();
  tick();
  tick(); // kept
  assert.equal(FM.applyPending(v, true), false, "the nearest case that must keep it: the drawing is still due");
  assert.ok(v.graphPending);
  drillTo(v, null);
  assert.equal(v.graphPending, null);
});

test("ah2-725: under Reduced, + then − before the redraw keeps a target of exactly 1; a Fit then replaces it and lands centred at 1", () => {
  const { v, redraw, tick, fitBtn } = reducedStage("map");
  redraw();
  assert.equal(tick(SCALE_STEP), true, "+ on the fresh drawing jumps");
  assert.equal(tick(1 / SCALE_STEP), false, "− on the stale drawing is kept");
  assert.equal(v.graphPending.target, 1);
  assert.equal(fitBtn(), false, "the Fit is kept: the drawing is still stale");
  assert.deepEqual(v.graphPending, { target: 1, at: null, fit: true, drawn: 1 }, "the Fit replaced the kept −");
  redraw();
  assert.deepEqual([v.graphScale, v.graphPan, v.graphPending], [1, {}, null], "the Fit's scale and pan, the slot empty");
  // the nearest case that must not jump: a Fit at the drawn scale clears a kept tick and recentres, the scale left alone
  v.graphPending = { target: 1.1, at: null, fit: false, drawn: 1 };
  v.graphPan = { x: { x: 5, y: 5 } };
  assert.equal(fitBtn(), true);
  assert.deepEqual([v.graphScale, v.graphPan, v.graphPending], [1, {}, null]);
  // and with an eased zoom running the pan is the ease's, as before: only the slot is cleared
  v.graphPending = { target: 1.1, at: null, fit: false, drawn: 1 };
  v.graphPan = { x: { x: 5, y: 5 } };
  v.graphEase = { to: 1 };
  assert.equal(fitBtn(), false);
  assert.deepEqual([v.graphPan, v.graphPending], [{ x: { x: 5, y: 5 } }, null]);
});

test("ah2-722 nit 3: a drawing made in the other mode is not fresh, so a zoom right after Flow | Map never rescales from it", () => {
  const v = { graphMode: "flow", graphScale: 1, graphPan: {}, graphRoom: WIDE };
  v.graphMemo = { key: [0, 0, 0, 0, 0, 1, 0, 0, "flow"], m: FM.flowModel(slices, TM4, "horizontal", 1, WIDE) };
  assert.ok(FM.freshDrawing(v), "the nearest case that must stay fresh: the same mode at the same scale");
  v.graphMode = "map"; // graph-view.js choose: the mode switched, the scale back at 1, the Flow drawing still memoised
  assert.equal(FM.freshDrawing(v), null);
  assert.equal(FM.reducedJump(v, 1.1, { id: "x", x: 10, y: 10 }), false, "kept until the Map is drawn");
  assert.equal(v.graphScale, 1);
});

test("b93: a held drag lives while its stage was drawn this render or the last, and ends once it missed one", () => {
  assert.equal(dragDrawn(5, 5), true, "the render that drew the press");
  assert.equal(dragDrawn(4, 5), true, "drawn in the previous render");
  assert.equal(dragDrawn(3, 5), false, "missed a render: ended");
});

// ---- ah2-450: what a member works on, the one line under its name (flow-model.js workTitle, through Flow's card model)

const workSlices = ({ request = false, item = false } = {}) => {
  const s = new Map(slices);
  const team = s.get(`team:${TM4}`);
  const id = SEL.memberIds(team)[0];
  const m = s.get(id);
  const name = m.body.name;
  s.set(id, { ...m, body: { ...m.body, placement: { ...m.body.placement, stream: "wt" } } });
  s.set(`list:open:team:${TM4}`, { id: `list:open:team:${TM4}`, body: { open: request ? [{ id: "exchange:x/wt-1", to_member: id, from_member: null }] : [] } });
  s.set("exchange:x/wt-1", { id: "exchange:x/wt-1", body: { title: "Show each agent's work title in the Graph", item: "wt" } });
  s.set(`plan:${TM4}`, { id: `plan:${TM4}`, body: { streams: [{ stream: "wt" }] } });
  s.set(`plan-items:${TM4}/wt`, { id: `plan-items:${TM4}/wt`, body: { items: item ? [{ key: "wt:a", title: "The checklist item it holds", state: "in_progress", holder: name }] : [] } });
  return { s, id };
};

test("a member's work line is the title of its open request, before the item it holds", () => {
  const { s, id } = workSlices({ request: true, item: true });
  assert.equal(F.flowCardOf(s, `team:${TM4}`, id).work, "Show each agent's work title in the Graph");
});

test("a member's work line falls back to the title of the item it holds", () => {
  const { s, id } = workSlices({ item: true });
  assert.equal(F.flowCardOf(s, `team:${TM4}`, id).work, "The checklist item it holds");
});

test("a member with no open request and no item has no work line", () => {
  const { s, id } = workSlices();
  assert.equal(F.flowCardOf(s, `team:${TM4}`, id).work, "");
});

test("ah2-450 G6/G7: a working card with a work title is one line taller in the layout; one without, and an idle row, keep their height", () => {
  const nodes = [{ id: "a", role: "implementor", name: "a", column: 2, work: true }, { id: "b", role: "implementor", name: "b", column: 2 }, { id: "c", role: "implementor", name: "c", column: 2, work: true }];
  for (const orient of ["horizontal", "vertical"]) {
    const { pos } = F.flowLayout(nodes, new Set(["a", "b"]), orient);
    assert.deepEqual(["a", "b", "c"].map((id) => pos.get(id).h), [F.FLOW.card.h + F.FLOW.work, F.FLOW.card.h, F.FLOW.row.h], orient);
    const [a, b] = [pos.get("a"), pos.get("b")];
    assert.ok(orient === "horizontal" ? b.y >= a.y + a.h : b.x >= a.x + a.w, `no overlap, ${orient}`);
  }
});

test("ah2-456 N1: below WORK_MIN_K a working card with a work title is laid out at its pre-title height", () => {
  const nodes = [{ id: "a", role: "implementor", name: "a", column: 2, work: true }];
  for (const orient of ["horizontal", "vertical"]) {
    assert.equal(F.flowLayout(nodes, new Set(["a"]), orient, F.WORK_MIN_K).pos.get("a").h, F.FLOW.card.h + F.FLOW.work, orient);
    assert.equal(F.flowLayout(nodes, new Set(["a"]), orient, F.WORK_MIN_K - 0.01).pos.get("a").h, F.FLOW.card.h, orient);
  }
  const m = FM.flowModel(slices, TM4, "horizontal", 1, { w: 500, h: 300 });
  assert.ok(m.k < F.WORK_MIN_K, "the small room draws below the threshold");
  assert.ok(m.cards.every((c) => c.rect.h <= F.FLOW.card.h * m.k + 1e-9), "no card keeps the title line's height");
});

test("ah2-456 N2: a vertical lane is taller for the title line only when one of its own cards draws it", () => {
  const id = `team-summary:${TM4}`;
  const sum = slices.get(id);
  const rev = Object.keys(sum.body.member_states).find((m) => m.endsWith("/reviewer"));
  const idle = new Map(slices);
  idle.set(id, { ...sum, body: { ...sum.body, member_states: { ...sum.body.member_states, [rev]: { ...sum.body.member_states[rev], state: "idle" } } } });
  // the fixture's members all fall in Implement; the reviewer gets a lane of its own
  idle.set(rev, { ...slices.get(rev), body: { ...slices.get(rev).body, column: F.COLUMNS.indexOf("Review") } });
  const m = FM.flowModel(idle, TM4, "vertical", 1, WIDE);
  const card = (end) => m.cards.find((c) => c.id.endsWith(end));
  assert.ok(card("/implementor").active && card("/implementor").card.work, "Implement holds an active titled card");
  assert.ok(!card("/reviewer").active && card("/reviewer").card.work, "Review holds only an idle titled member");
  const lane = (text) => m.lanes[m.labels.findIndex((l) => l.text === text)].h / m.k;
  assert.ok(Math.abs(lane("Implement") - (24 + F.FLOW.card.h + F.FLOW.work)) < 1e-9, "the lane with the drawn title");
  assert.ok(Math.abs(lane("Review") - (24 + F.FLOW.card.h)) < 1e-9, "the idle lane has no extra height");
});

// ah2-750: the Map draws an end at the chief at the deputy while it holds orchestrator@<team> (Flow's onDuty rule), the chief's own line
// to the deputy and every other end staying; after duty off the ends are back at the chief, the Map as with no duty block.
test("ah2-750: on duty the Map's arcs and briefs at the Orchestrator end at the deputy; off duty they are back at the Orchestrator", () => {
  const chief = "member:a1b2c3d4/ah2-tm4/@orchestrator";
  const dep = "member:a1b2c3d4/ah2-tm4/architect";
  const names = slices.get("flow:a1b2c3d4/ah2-tm4").body.names;
  const [c, d] = [names.indexOf(chief), names.indexOf(dep)];
  const mapOf = (s) => graphModel(s, "a1b2c3d4/ah2-tm4").groups[0].map;
  const ends = (m) => m.arcs.map((a) => a.key.split("|").slice(0, 2).map(Number));
  const t = slices.get("team:a1b2c3d4/ah2-tm4");
  const on = new Map(slices);
  on.set(t.id, { ...t, body: { ...t.body, duty: { deputy: "architect", since: "2026-11-08T20:00:00Z", cause: "user", member: dep } } });
  const off = mapOf(slices);
  assert.ok(ends(off).some(([a, b]) => (a === c || b === c) && a !== d && b !== d), "the fixture has an arc at the Orchestrator with someone else");
  const duty = mapOf(on);
  assert.ok(ends(duty).every(([a, b]) => !(a === c || b === c) || a === d || b === d), "on duty only the chief's line to the deputy stays at the chief");
  assert.ok(ends(duty).some(([a, b]) => (a === d || b === d) && a !== c && b !== c), "the chief's other arcs end at the deputy");
  assert.deepEqual(off.flights.map((f) => f.title), ["in flight: b337-idle-alarms (orchestrator → implementor)", "in flight: review-b337 (implementor → reviewer), review"]);
  assert.deepEqual(duty.flights.map((f) => f.title), ["in flight: b337-idle-alarms (architect → implementor)", "in flight: review-b337 (implementor → reviewer), review"],
    "the brief from the Orchestrator is drawn from the deputy; the review between members is unchanged");
  assert.deepEqual(mapOf(new Map(slices)), off, "duty off: the Map as with no deputy");
});

// ah2-774 Amendment 1: on duty the chief's band is the top one and holds only the chief and its subagents and jobs; the deputy's band is
// next, holding the deputy (a full card, idle or not), its own job and the team's members; no two boxes meet. Off duty as before.
test("ah2-774: Flow on duty: the chief alone on top with its two subagents and two jobs, then the deputy's band, and no two boxes intersect", async () => {
  const { flowLayout, flowColumn, FLOW } = await import("../../herdr-desktop/mods/ah2/flow-model.js");
  const C = "member:d/t/@orchestrator";
  const D = "member:d/t/dep";
  const I = "member:d/t/impl";
  const under = (kind, k, after) => ({ id: `${kind}:${k}`, role: "", name: k, lane: "", column: 0, after, item: { kind } });
  const nodes = [{ id: C, role: "orchestrator", name: "orchestrator", lane: "", column: 0 },
    { id: D, role: "architect", name: "dep", lane: "", column: flowColumn("architect", 1, true), duty: true },
    { id: I, role: "implementor", name: "impl", lane: "", column: 2 },
    under("subagent", "s1", C), under("subagent", "s2", C), under("job", "j1", C), under("job", "j2", C), under("job", "jd", D)];
  const chiefs = [C, "subagent:s1", "subagent:s2", "job:j1", "job:j2"];
  const meet = (p, q) => p.x < q.x + q.w && q.x < p.x + p.w && p.y < q.y + q.h && q.y < p.y + p.h;
  for (const orient of ["horizontal", "vertical"]) {
    const across = orient === "vertical" ? "x" : "y";
    const len = orient === "vertical" ? "w" : "h";
    for (const active of [new Set(), new Set([C, D])]) {
      const { pos, bands } = flowLayout(nodes, active, orient);
      const all = [...pos];
      assert.equal(all.length, 8);
      assert.deepEqual(all.flatMap(([a, p], i) => all.slice(i + 1).filter(([, q]) => meet(p, q)).map(([b]) => `${a} × ${b}`)), [], orient);
      const end = Math.max(...chiefs.map((id) => pos.get(id)[across] + pos.get(id)[len]));
      // no other card is level with or above the chief, and the chief's band ends before the deputy's band begins
      for (const id of [D, I, "job:jd"]) assert.ok(pos.get(id)[across] >= end, `${id} is under the chief's band (${orient})`);
      assert.ok(chiefs.every((id) => pos.get(id)[across] >= pos.get(C)[across]));
      assert.equal(bands.length, 1);
      const band = bands[0];
      assert.equal(band.name, "dep · on duty");
      assert.ok(band[across] >= end, "the deputy's band starts under the chief's cards");
      for (const id of [D, I, "job:jd"]) assert.ok(pos.get(id)[across] >= band[across] && pos.get(id)[across] + pos.get(id)[len] <= band[across] + band[len], `${id} in the deputy's band`);
      assert.ok(pos.get(D)[across] + pos.get(D)[len] <= pos.get("job:jd")[across], "the deputy's own job under its card");
      assert.deepEqual([pos.get(D).w, pos.get(D).h], [FLOW.card.w, FLOW.card.h], "a full card, even idle");
    }
  }
  // off duty the layout is as before: no band, the chief first, a deputy chief a row under it
  const offNodes = nodes.map((n) => (n.id === D ? { ...n, role: "deputy-chief", duty: undefined } : n));
  const off = flowLayout(offNodes, new Set(), "horizontal");
  assert.equal(off.bands.length, 0);
  assert.ok(off.pos.get(C).y < off.pos.get(D).y && off.pos.get(D).h === FLOW.row.h);
  // a lane under the deputy's band shifts down by its height
  const L = "member:d/t/sub";
  const lane = [{ id: L, role: "sub-orchestrator", name: "sub", lane: L, column: 5 }, { id: "member:d/t/sub/impl", role: "implementor", name: "li", lane: L, column: 2 }];
  const onL = flowLayout([...nodes, ...lane], new Set(), "horizontal");
  const offL = flowLayout([...offNodes, ...lane], new Set(), "horizontal");
  assert.deepEqual(onL.bands.map((b) => b.name), ["dep · on duty", "sub"]);
  assert.ok(onL.bands[1].y >= onL.bands[0].y + onL.bands[0].h && onL.pos.get(L).y > offL.pos.get(L).y);
});

test("ah2-1056: Theme Studio overrides recolour the Graph's palette, validated, and clearing them restores Wrangl's own", () => {
  const roles = ["orchestrator", "architect", "qa", "reviewer", "custom-role"];
  const look = (lt) => ({ hue: roles.map((r) => FM.roleHue(r, lt)), card: [true, false].map((a) => FM.cardStyle({ role: "architect", state: "working" }, a, lt, "#000000")),
    edge: ["review", "brief", "subagent", "edge"].map((k) => FM.edgeStyle(k, lt)), dot: [true, false].map((r) => FM.dotColor(r, lt)), lane: [0, 1, 2, 3, 4, 5, 6].map((i) => FM.laneStyle(i, lt)) });
  FM.setThemeOverrides({});
  for (const lt of [false, true]) {
    const w = lt ? FM.WEB.light : FM.WEB.dark;
    assert.equal(FM.palette(lt), w, "no overrides: the WEB table itself");
    const before = look(lt);
    assert.deepEqual(before.hue, [null, w.role.architect, w.role.qa, w.role.reviewer, w.role.neutral], "no overrides: the WEB table");
    FM.setThemeOverrides({ architect: "#112233", review: "#aabbccdd", qa: "accent", bogus: "#ffffff" });
    assert.equal(FM.roleHue("architect", lt), "#112233");
    assert.equal(FM.laneStyle(1, lt).color, "#112233", "the architect's lane follows");
    assert.deepEqual(FM.laneStyle(3, lt), { color: "#aabbcc", band: "#aabbcc0d" }, "alpha dropped, the band's own added");
    assert.equal(FM.roleHue("qa", lt), w.role.qa, "a theme name is not a colour");
    assert.equal(FM.palette(lt).bogus, undefined);
    assert.equal(FM.crownOverride(), null);
    FM.setThemeOverrides(null);
    assert.deepEqual(look(lt), before, "cleared: as before");
  }
  for (const bad of ["#fff", [1], "x", { __proto__: { architect: "#123456" } }, { qa: 12, neutral: null }]) {
    FM.setThemeOverrides(bad);
    assert.equal(FM.palette(false), FM.WEB.dark, `ignored: ${JSON.stringify(bad)}`);
  }
  FM.setThemeOverrides({ crown: "#00ff00" });
  assert.equal(FM.crownOverride(), "#00ff00");
  FM.setThemeOverrides({});
});

test("ah2-1056: theme-studio.json offers exactly the overrides Wrangl reads, every one a colour with no default", () => {
  const j = JSON.parse(readFileSync(join(mod, "theme-studio.json"), "utf8"));
  const settings = j.sections.flatMap((s) => s.settings);
  assert.deepEqual(settings.map((s) => s.key).sort(), [...FM.THEME_KEYS].sort());
  for (const s of settings) {
    assert.match(s.key, /^[A-Za-z][\w-]{0,39}$/);
    assert.equal(s.type, "color");
    assert.equal(s.default, "");
  }
});

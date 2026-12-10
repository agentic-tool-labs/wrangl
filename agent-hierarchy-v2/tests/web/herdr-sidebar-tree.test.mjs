// ah2-207: the Wrangl pane draws each team as a tree (model.js teamTree, treeRows), each row in the Graph's colours (graph-model.js rowMark).
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { sidebarModel, teamTree, treeRows, teamTotals, teamScope, soOnce, memberClick, terminalFinder, focusMark } from "../../herdr-desktop/mods/ah2/model.js";
import { cardStyle, rowMark, memberPageLink } from "../../herdr-desktop/mods/ah2/graph-model.js";
import { isActive } from "../../herdr-desktop/mods/ah2/flow-model.js";

const NOW = Date.parse("2026-11-18T12:00:00Z");
const live = (state) => ({ state, liveness: "live", state_at: "2026-11-18T11:58:00Z" });
const summary = (name, members, lane = null) => [`team-summary:d1/${name}`, { id: `team-summary:d1/${name}`,
  body: { name, running: true, member_states: members, ...(lane ? { lane: { parent_team: lane } } : {}) } }];
const slicesOf = (...teams) => new Map([
  ["list:teams", { id: "list:teams", body: { teams: teams.map(([id]) => ({ dir_id: "d1", name: id.split("/").pop() })) } }],
  ...teams,
]);

test("a team with an orchestrator, two members and a lane with one member is a tree of those shapes, depths and roles", () => {
  const slices = slicesOf(
    summary("ah2", { "d1/ah2/@orchestrator": live("working"), "d1/ah2/@implementor": live("working"), "d1/ah2/@reviewer-2": { ...live("idle"), role: "reviewer" } }),
    summary("lane-a", { "d1/lane-a/@orchestrator": live("idle"), "d1/lane-a/@architect": live("blocked") }, "ah2"),
  );
  const [tm] = sidebarModel(slices, NOW).teams;
  const shape = (n) => [n.kind, n.depth, n.kind === "lane" ? n.team.name : n.name, n.role ?? null, n.children.map(shape)];
  assert.deepEqual(teamTree(tm).map(shape), [
    ["member", 0, "orchestrator", "orchestrator", [
      ["member", 1, "implementor", "implementor", []],
      ["member", 1, "reviewer-2", "reviewer", []],
      ["lane", 1, "lane-a", null, [
        ["member", 2, "orchestrator", "sub-orchestrator", [
          ["member", 3, "architect", "architect", []],
        ]],
      ]],
    ]],
  ]);
  // the rows a fully open tree draws: the lane is the last child, so nothing runs on past it at depth 1
  const rows = treeRows(teamTree(tm), () => true);
  assert.deepEqual(rows.map((r) => [r.node.depth, r.rails, r.last, r.kids]), [
    [0, [], true, true], [1, [], false, false], [1, [], false, false], [1, [], true, true], [2, [false], true, true], [3, [false, false], true, false]]);
  // negative: a folded lane hides its subtree and keeps its own row
  assert.equal(treeRows(teamTree(tm), (n) => n.kind !== "lane").length, 4);
});

test("a team with only an orchestrator is one node; a name that is no role's is the generic role", () => {
  const [solo] = sidebarModel(slicesOf(summary("solo", { "d1/solo/@orchestrator": live("idle") })), NOW).teams;
  const tree = teamTree(solo);
  assert.equal(tree.length, 1);
  assert.deepEqual([tree[0].children, treeRows(tree, () => true).length], [[], 1]);
  const [odd] = sidebarModel(slicesOf(summary("odd", { "d1/odd/@orchestrator": live("idle"), "d1/odd/@scout": live("idle") })), NOW).teams;
  assert.equal(teamTree(odd)[0].children[0].role, "");
});

// ah2-272 D2: a name carrying its team's prefix still gives the role when none is served; negative: a prefixed name that is no role's.
test("a member named <team>-<role>-N with no served role has that role; <team>-helper has none", () => {
  const [tm] = sidebarModel(slicesOf(summary("ah2", { "d1/ah2/@orchestrator": live("idle"), "d1/ah2/@ah2-ux-engineer-2": live("idle"), "d1/ah2/@ah2-helper": live("idle") })), NOW).teams;
  const roles = Object.fromEntries(teamTree(tm)[0].children.map((n) => [n.name, n.role]));
  assert.deepEqual(roles, { "ah2-ux-engineer-2": "ux-engineer", "ah2-helper": "" });
});

test("a row's glyph, mark and role hue for each state are the ones the Graph's card gives", () => {
  for (const light of [false, true]) {
    for (const [state, running] of [["working", false], ["running", true], ["blocked", false], ["idle", false], ["gone", false], ["unknown", false]]) {
      for (const role of ["implementor", "reviewer", "orchestrator", ""]) {
        const s = { role, state, running };
        const card = cardStyle(s, isActive(s), light, "#808080");
        const { glyph, mark } = rowMark(s, light);
        assert.deepEqual({ glyph, mark }, { glyph: card.glyph, mark: card.mark }, `${state} ${role} ${light}`);
        // the role hue is the active card's name colour, whatever the row's state
        assert.equal(rowMark(s, light).hue, cardStyle({ role, state: "working" }, true, light, "#808080").name);
      }
    }
  }
  // negative: a reviewer at work is the review mark, not the working one
  assert.notEqual(rowMark({ role: "reviewer", state: "working" }, false).mark, rowMark({ role: "implementor", state: "working" }, false).mark);
});

// ah2-220: a lane's orchestrator reads Sub-Orchestrator in the tree; the top team's reads as before; the key and name stay orchestrator.
test("a lane's orchestrator row is labelled Sub-Orchestrator, the top one and ordinary members are untouched, the key still matches", () => {
  const slices = slicesOf(
    summary("ah2", { "d1/ah2/@orchestrator": live("working"), "d1/ah2/@implementor": live("working") }),
    summary("lane-herdr", { "d1/lane-herdr/@orchestrator": live("idle") }, "ah2"),
  );
  const [tm] = sidebarModel(slices, NOW).teams;
  const [root] = teamTree(tm);
  const lane = root.children.find((n) => n.kind === "lane").children[0];
  assert.deepEqual([root.label, root.title, root.role], ["orchestrator", "orchestrator", "orchestrator"]);
  assert.deepEqual([lane.label, lane.title, lane.role], ["Sub-Orchestrator", "Sub-Orchestrator of lane-herdr", "sub-orchestrator"]);
  assert.equal(root.children[0].label, "implementor");
  // display only: the name and key a lookup uses keep orchestrator
  assert.deepEqual([lane.name, lane.key], ["orchestrator", "d1/lane-herdr/@orchestrator"]);
  assert.equal(tm.lanes[0].members.find((m) => m.name === "orchestrator")?.key, lane.key);
});

// ah2-239: a tree row draws a moving dot exactly when the Graph draws one ending at its member (model.js inFlightTo over select.js sparksOf).
test("a brief in flight to a member gives its row a dot; an answered one, a subagent row and the depth-0 orchestrator none", async () => {
  const { inFlightTo, rowDot, rowTrack } = await import("../../herdr-desktop/mods/ah2/model.js");
  const open = (list) => [`list:open:team:d1/ah2`, { id: "list:open:team:d1/ah2", body: { open: list } }];
  const brief = (id, to) => ({ id, from_member: "d1/ah2/@orchestrator", to_member: `d1/ah2/@${to}` });
  const team = summary("ah2", { "d1/ah2/@orchestrator": live("working"), "d1/ah2/@implementor": live("working"), "d1/ah2/@reviewer-2": { ...live("idle"), role: "reviewer" } });
  const subagents = ["subagents:d1/ah2", { id: "subagents:d1/ah2", body: { rows: [{ agent_id: "a1", owner: "implementor", agent_type: "task-runner", started_at: "2026-11-18T11:59:00Z" }] } }];
  const rowsOf = (slices) => {
    const [tm] = sidebarModel(slices, NOW).teams;
    const inFlight = inFlightTo(slices);
    return treeRows(teamTree(tm), () => true).map((r) => [r.node.kind, r.node.name ?? r.node.kind, rowDot(r, inFlight)?.key ?? null]);
  };
  const flying = rowsOf(slicesOf(team, open([brief("x1", "implementor"), brief("x2", "orchestrator")]), subagents));
  assert.deepEqual(flying.filter(([, , k]) => k), [["member", "implementor", "x1"]]); // the depth-0 orchestrator has no connector
  assert.ok(flying.some(([kind, , k]) => kind === "subagent" && k === null), "the subagent row is drawn, with no dot");
  // answered: it leaves the open list, and the dot goes with it
  assert.deepEqual(rowsOf(slicesOf(team, open([]), subagents)).filter(([, , k]) => k), []);
  // the track runs down the row's own elbow and across to its icon (a leaf at depth 1: no rails)
  assert.deepEqual(rowTrack({ rails: [], kids: false }, 16), [["M", 7.5, 0], ["L", 7.5, 14.5], ["L", 30, 14.5]]);
});

// ah2-252: a dot frame reuses the tree model (model.js paneTree) and moves only the dot; a changed input builds it again.
test("renders with the same inputs and a later now build the tree model once and move the dot; a changed input builds it again", async () => {
  const { paneTree, rowTrack } = await import("../../herdr-desktop/mods/ah2/model.js");
  const { dotAt, trackOf } = await import("../../herdr-desktop/mods/ah2/graph-model.js");
  const open = ["list:open:team:d1/ah2", { id: "list:open:team:d1/ah2", body: { open: [{ id: "x1", from_member: "d1/ah2/@orchestrator", to_member: "d1/ah2/@implementor" }] } }];
  const slices = slicesOf(summary("ah2", { "d1/ah2/@orchestrator": live("working"), "d1/ah2/@implementor": live("working") }), open);
  const fns = { shown: (l) => l, open: () => () => true, track: (r) => trackOf(rowTrack(r, 16)) };
  const memo = {};
  const key = (gen, age = 0, folds = "{}") => [gen, age, folds, "nested", ""];
  // one second of the dot clock's 33 ms frames: before ah2-252 each one built the model (30 builds a second); now one does
  const at = [];
  for (let f = 0; f < 30; f++) {
    const { trees } = paneTree(memo, key(1), slices, NOW + f * 33, fns);
    const row = trees[0].rows.find((x) => x.d);
    at.push(dotAt(row.pts, NOW, NOW + f * 33, row.d.review));
  }
  assert.equal(memo.builds, 1);
  assert.notDeepEqual(at[0], at[15], "the dot moves between frames");
  // negative: a poll (the generation), the age clock and a fold each build it again
  paneTree(memo, key(2), slices, NOW, fns);
  paneTree(memo, key(2, 1), slices, NOW, fns);
  paneTree(memo, key(2, 1, '{"x":false}'), slices, NOW, fns);
  assert.equal(memo.builds, 4);
});

// ah2-265: a report filed and not yet read (the topology's edges.report) runs back from its member's row; each icon takes its Flow lane's
// colour (graph-model.js laneHue over the served column) whatever the member's state.
test("an unread report gives its member's row a dot back to its briefer and a read one none; icons take their lane's colour in every state", async () => {
  const { paneTree, rowTrack } = await import("../../herdr-desktop/mods/ah2/model.js");
  const { laneHue, laneStyle, trackOf, WEB } = await import("../../herdr-desktop/mods/ah2/graph-model.js");
  const topo = (report) => ["topology:d1/ah2", { id: "topology:d1/ah2", body: { edges: { brief: [], report } } }];
  const col = { reviewer: 3, implementor: 2, qa: 3, "ux-engineer": 2, orchestrator: 0 };
  const states = (state) => Object.fromEntries(Object.entries(col).map(([r, c]) => [`d1/ah2/@${r}`, { ...live(state), role: r, column: c }]));
  const fns = { shown: (l) => l, open: () => () => true, track: (r, back) => trackOf(rowTrack(r, 16), back) };
  const rowsOf = (slices) => paneTree({}, [1], slices, NOW, fns).trees[0].rows;
  const report = { id: "r1", from_member: "d1/ah2/@orchestrator", to_member: "d1/ah2/@reviewer" };
  const waiting = rowsOf(slicesOf(summary("ah2", states("idle")), topo([report, { id: "r2", from_member: null, to_member: "d1/ah2/@qa" }])));
  assert.deepEqual(waiting.filter((x) => x.b).map((x) => [x.r.node.name, x.b.key]), [["reviewer", "back|r1"]]); // a null party draws none
  const row = waiting.find((x) => x.b);
  assert.deepEqual(row.bpts[0], { ...trackOf(rowTrack(row.r, 16)).at(-1), d: 0 }, "the report starts at the member's icon end of the track");
  // read: it leaves edges.report, and the dot goes with it
  assert.deepEqual(rowsOf(slicesOf(summary("ah2", states("idle")), topo([]))).filter((x) => x.b), []);
  // the icon colour of a reviewer, an implementor and a QA member is their lane's (Review, Implement, Test) in every state and theme
  for (const state of ["working", "idle", "blocked", "gone"]) {
    const nodes = rowsOf(slicesOf(summary("ah2", states(state)), topo([]))).map((x) => x.r.node);
    for (const light of [false, true]) {
      const hue = (name) => { const n = nodes.find((x) => x.name === name); return laneHue(n.role, n.column, light); };
      assert.equal(hue("reviewer"), laneStyle(3, light).color);
      assert.equal(hue("implementor"), laneStyle(2, light).color);
      assert.equal(hue("qa"), laneStyle(4, light).color);
      assert.equal(hue("ux-engineer"), laneStyle(2, light).color, "a role in the table takes its lane's, not its own hue");
      assert.equal(hue("orchestrator"), null, "the top orchestrator keeps the ink");
    }
  }
  // negative: a role not in the table, or no column served (an older ahd), keeps its role hue
  assert.equal(laneHue("custom-role", 2, false), WEB.dark.role.neutral);
  assert.equal(laneHue("reviewer", null, false), WEB.dark.role.reviewer);
});

// ah2-325 D8: a collapsed team's header counts the team and every lane under it, nested lanes too.
test("teamTotals sums needs-you, working and blocked over a team and its nested lanes", () => {
  const tm = (needsYou, working, blocked, lanes = []) => ({ needsYou, working, blocked, lanes });
  assert.deepEqual(teamTotals(tm(1, 2, 0, [tm(0, 1, 1, [tm(2, 0, 3)]), tm(0, 0, 0)])), { needsYou: 3, working: 3, blocked: 4 });
  // negative: a team with no lanes counts only itself
  assert.deepEqual(teamTotals(tm(0, 4, 1)), { needsYou: 0, working: 4, blocked: 1 });
});

// desk-per-team D7: a pinned Desk's scope is the pin and its lanes, recursively, never a lane's parent; an unknown pin is itself.
test("teamScope holds a team and its nested lanes, a lane's excludes its parent, an unknown id is a scope of itself", () => {
  const { teams } = sidebarModel(slicesOf(
    summary("ah2", { "d1/ah2/@orchestrator": live("working") }),
    summary("lane-a", { "d1/lane-a/@orchestrator": live("idle") }, "ah2"),
    summary("lane-b", { "d1/lane-b/@orchestrator": live("idle") }, "lane-a"),
    summary("other", { "d1/other/@orchestrator": live("idle") }),
  ), NOW);
  assert.deepEqual(teamScope(teams, "d1/ah2"), ["d1/ah2", "d1/lane-a", "d1/lane-b"]);
  // negative: a lane's scope is it and its own lanes, not its parent nor a sibling team
  assert.deepEqual(teamScope(teams, "d1/lane-a"), ["d1/lane-a", "d1/lane-b"]);
  assert.deepEqual(teamScope(teams, "d1/gone"), ["d1/gone"]);
});

// ah2-468: a lane's Sub-Orchestrator, tied to its parent's member row by the parent topology's live_paths, is drawn once: as the lane's
// lead row, named after the member, with the work text the parent's row carried.
test("soOnce drops the parent's row for a lane's Sub-Orchestrator and names the lane's lead row after it; no lane or no tie, unchanged", () => {
  // the served shapes (native TreeLanesLivePathTests): member keys `member:<dir>/<team>/<m>`, the path's member Seg-escaped "%40orchestrator"
  const so = { ...live("working"), item: "api lane" };
  const lane = summary("pantry-api", { "member:d1/pantry-api/@orchestrator": live("idle"), "member:d1/pantry-api/coder": live("working") }, "pantry");
  const parent = summary("pantry", { "member:d1/pantry/@orchestrator": live("working"), "member:d1/pantry/pantry-so-api": so });
  const tie = (path) => ["topology:d1/pantry", { id: "topology:d1/pantry", body: { nodes: { live_paths: { "member:d1/pantry/pantry-so-api": path } } } }];
  const slices = slicesOf(parent, lane).set(...tie("/t/d1/pantry-api/m/%40orchestrator"));
  const [tm] = soOnce(sidebarModel(slices, NOW).teams, slices);
  const [root] = teamTree(tm);
  assert.deepEqual(root.children.map((n) => n.kind === "lane" ? `lane:${n.team.name}` : n.name), ["lane:pantry-api"], "no parent row for it");
  const lead = root.children[0].children[0];
  assert.deepEqual([lead.name, lead.label, lead.title, lead.what], ["orchestrator", "pantry-so-api", "Sub-Orchestrator of pantry-api", "api lane"]);
  assert.equal(tm.working, 0, "the parent counts the session no more; the lane still does");
  // the path names the lane's real team (its id), so a lane whose summary name differs still ties
  const renamed = new Map(slices).set(lane[0], { ...lane[1], body: { ...lane[1].body, name: "api-renamed" } });
  assert.ok(!teamTree(soOnce(sidebarModel(renamed, NOW).teams, renamed)[0])[0].children.some((n) => n.name === "pantry-so-api"));
  // negative: with no tie (no live_paths), or a path with the member unescaped, both rows stay; a team with no lanes is as given
  const kept = (s) => teamTree(soOnce(sidebarModel(s, NOW).teams, s)[0])[0].children.some((n) => n.name === "pantry-so-api");
  assert.ok(kept(slicesOf(parent, lane)));
  assert.ok(kept(slicesOf(parent, lane).set(...tie("/t/d1/pantry-api/m/orchestrator"))));
  const solo = slicesOf(summary("ah2", { "d1/ah2/@orchestrator": live("working"), "d1/ah2/implementor": live("idle") }));
  assert.deepEqual(teamTree(soOnce(sidebarModel(solo, NOW).teams, solo)[0]), teamTree(sidebarModel(solo, NOW).teams[0]));
});

// ah2-820: on duty the deputy's row follows the chief's and holds what the Graph draws in its band (flow-model.js dutyBand), then the lanes (Amendment 1)
const dutyTeam = (duty) => new Map([...slicesOf(
  summary("ah2", { "d1/ah2/@orchestrator": live("idle"), "d1/ah2/ah2-deputy-chief": { ...live("working"), role: "deputy-chief" }, "d1/ah2/@implementor": live("working"), "d1/ah2/@reviewer": live("blocked") }),
  summary("lane-a", { "d1/lane-a/@orchestrator": live("idle") }, "ah2"),
), ...(duty ? [["team:d1/ah2", { id: "team:d1/ah2", body: { name: "ah2", duty: { deputy: "ah2-deputy-chief", member: duty } } }]] : [])]);
const dutyShape = (n) => [n.kind === "lane" ? n.team.name : n.name, n.depth, n.children.map(dutyShape)];

test("on duty the members in no lane nest under the deputy, after the chief; counts, keys and folding hold", () => {
  const [tm] = sidebarModel(dutyTeam("d1/ah2/ah2-deputy-chief"), NOW).teams;
  assert.deepEqual(teamTree(tm).map(dutyShape), [
    ["orchestrator", 0, []],
    ["ah2-deputy-chief", 0, [["implementor", 1, []], ["reviewer", 1, []], ["lane-a", 1, [["orchestrator", 2, []]]]]],
  ]);
  const [off] = sidebarModel(dutyTeam(null), NOW).teams;
  assert.deepEqual([tm.working, tm.blocked, tm.needsYou], [off.working, off.blocked, off.needsYou]);
  // folding the deputy hides its members and keeps its row
  assert.deepEqual(treeRows(teamTree(tm), (n) => n.key !== "d1/ah2/ah2-deputy-chief").map((r) => r.node.name ?? r.node.team.name), ["orchestrator", "ah2-deputy-chief"]);
});

// ah2-848: the served herdr flavour marks a TUI team, and decides a member row's click (model.js memberClick), over the mod's fixture
test("a team served as tui is marked; a tui member opens its page unlooked-up, any other focuses its terminal or does nothing", () => {
  const fixture = JSON.parse(readFileSync(new URL("../../herdr-desktop/fixture/events.json", import.meta.url), "utf8"));
  const teams = sidebarModel(new Map(fixture.slices.map((s) => [s.id, s])), NOW).teams.sort((a, b) => a.name.localeCompare(b.name));
  assert.deepEqual(teams.map((t) => [t.name, t.flavour, t.tui]), [["ah2-tm4", "core", false], ["engram-rc", "tui", true]]);
  // negative: a lane that serves no flavour (a daemon older than the field) is not a TUI team, nor are its members
  const lane = teams[0].lanes[0];
  assert.deepEqual([lane.flavour, lane.tui, ...lane.members.map((mb) => mb.flavour)], [null, false, null, null, null]);
  const tm4 = Object.fromEntries(teams[0].members.map((mb) => [mb.name, mb]));
  const asked = [];
  const find = (mb) => (asked.push(mb.name), mb.pane === "t1" ? "addr-t1" : null);
  // the mixed member: tui in a core team; a finder that would resolve it is never asked
  assert.deepEqual(memberClick(tm4.architect, () => "addr-shared"), { web: true });
  assert.deepEqual(memberClick(tm4.architect, find), { web: true });
  assert.deepEqual(memberClick(tm4.orchestrator, find), { focus: "addr-t1" });
  assert.equal(memberClick(tm4.implementor, find), null);
  assert.deepEqual(asked, ["orchestrator", "implementor"]);
  // a gone tui member still opens its page; the row's key is the member id the page link takes
  const gone = teams[1].members.find((mb) => mb.state === "gone");
  assert.deepEqual(memberClick(gone, find), { web: true });
  assert.equal(memberPageLink(4100, gone.key).url, "http://127.0.0.1:4100/ui/#/member/member%3A9f8e7d6c%2Fengram-rc%2Fimplementor");
});

test("off duty, or a duty naming no member of the team, the tree is as before", () => {
  const before = [["orchestrator", 0, [["ah2-deputy-chief", 1, []], ["implementor", 1, []], ["reviewer", 1, []], ["lane-a", 1, [["orchestrator", 2, []]]]]]];
  for (const duty of [null, "d1/ah2/@gone"]) assert.deepEqual(teamTree(sidebarModel(dutyTeam(duty), NOW).teams[0]).map(dutyShape), before);
});

// ah2-1272: the chief's row and a lane's lead row (a tied Sub-Orchestrator) carry no ah.name label of their own name, so they reach
// their terminal by the pane id ah serves. On WSL that id is bare (t5) while herdr-app's terminals() says wsl/t5.
const clickTeam = (panes) => {
  const at = (pane, m) => (pane ? { ...m, pane_id: pane } : m);
  const lane = summary("pantry-api", { "member:d1/pantry-api/@orchestrator": at(panes.lead, live("idle")), "member:d1/pantry-api/coder": at("t6", live("working")) }, "pantry");
  const parent = summary("pantry", { "member:d1/pantry/@orchestrator": at(panes.chief, live("working")), "member:d1/pantry/pantry-so-api": at(panes.so, live("working")) });
  const s = slicesOf(parent, lane).set("topology:d1/pantry", { id: "topology:d1/pantry", body: { nodes: { live_paths: { "member:d1/pantry/pantry-so-api": "/t/d1/pantry-api/m/%40orchestrator" } } } });
  const [root] = teamTree(soOnce(sidebarModel(s, NOW).teams, s)[0]);
  const lead = root.children[0].children[0];
  return { chief: root, lead, coder: lead.children.find((n) => n.name === "coder") };
};
const term = (address, name) => ({ address, state: "live", labels: name ? { "ah.name": name } : {} });
const PREFIXED = [term("wsl/t1"), term("wsl/t5", "pantry-so-api"), term("wsl/t6", "coder")];
const WSL = { kind: "wsl", distro: null, auto: true };
const focusOf = (row, terms, target) => memberClick(row, terminalFinder(terms, target))?.focus ?? null;

test("on a WSL target the chief's row focuses its wsl/-prefixed terminal by its bare pane id", () => {
  const { chief, coder } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(chief.label, "orchestrator");
  assert.equal(focusOf(chief, PREFIXED, WSL), "wsl/t1");
  assert.equal(focusOf(coder, PREFIXED, WSL), "wsl/t6", "a lane member still focuses by its label");
  // bare ids, this computer: unchanged
  assert.equal(focusOf(chief, [term("t1"), term("t5")], { kind: "local" }), "t1");
});

test("on a WSL target a lane's lead row (the tied Sub-Orchestrator) focuses its wsl/-prefixed terminal", () => {
  const { lead } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(lead.label, "pantry-so-api");
  // unlabelled, so only the bare pane id can find it
  assert.equal(focusOf(lead, [term("wsl/t1"), term("wsl/t5")], WSL), "wsl/t5");
});

test("a lane's lead row with no served pane is found by the Sub-Orchestrator's own label", () => {
  const { lead } = clickTeam({ chief: "t1", lead: null, so: null });
  assert.equal(focusOf(lead, [term("t9", "pantry-so-api")], { kind: "local" }), "t9");
  assert.equal(focusOf(lead, PREFIXED, WSL), "wsl/t5");
});

test("a row with no live terminal is not a click target, and a prefix is never guessed", () => {
  const { chief, lead } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(memberClick(chief, terminalFinder([term("wsl/t2")], WSL)), null, "no terminal: no click");
  assert.equal(focusOf(chief, [term("wsl/t1"), term("ubu/t1")], WSL), null, "two machines end in t1: neither is picked");
  assert.equal(focusOf(chief, [term("box/t1")], { kind: "local" }), null, "off WSL a prefixed terminal is another machine's");
  assert.equal(focusOf(lead, [term("t5", "someone-else")], { kind: "local" }), "t5");
});

// ah2-1272 review: the no-guess rule holds against terminals that are not live, Windows-side ones, and rows a label already found
test("on WSL a bare pane counts every prefixed terminal whatever its state: a gone wsl/t1 beside a live box/t1 matches nothing", () => {
  const { chief } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(focusOf(chief, [{ ...term("wsl/t1"), state: "finished" }, term("box/t1")], WSL), null);
});

test("on WSL a bare pane never matches an unprefixed (Windows-side) terminal", () => {
  const { chief } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(focusOf(chief, [term("t1"), term("wsl/t1")], WSL), "wsl/t1");
  assert.equal(focusOf(chief, [term("t1")], WSL), null);
});

test("on WSL a row its label finds keeps that terminal over a pane suffix", () => {
  const { coder } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  assert.equal(focusOf(coder, [term("wsl/t6"), term("wsl/t8", "coder")], WSL), "wsl/t8");
});

// ah2-1461 (adr-118): a row is marked iff its click address (the real memberClick + terminalFinder) is herdr's focused terminal
test("a member row is marked focused only when its live terminal is the focused one", () => {
  const { chief, coder } = clickTeam({ chief: "t1", lead: "t5", so: "t5" });
  const terms = [term("t1"), term("t5"), term("t6", "coder")];
  const marked = (row, focus, list = terms) => focusMark(memberClick(row, terminalFinder(list, { kind: "local" }))?.focus ?? null, focus);
  const cases = [
    [chief, "t1", true, "its own terminal is focused"],
    [coder, "t6", true, "a labelled member's terminal is focused"],
    [chief, "t6", false, "another terminal is focused"],
    [chief, null, false, "focus is on a mod pane (terminal null)"],
    [{ ...chief, flavour: "tui" }, "t1", false, "a tui member opens a page, never marked"],
  ];
  for (const [row, focus, want, why] of cases) assert.equal(marked(row, focus), want, why);
  assert.equal(marked(chief, "t1", [term("t9")]), false, "no live terminal: never marked");
  assert.equal(focusMark(null, null), false, "null/null is not a match");
});

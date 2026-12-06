# Workstreams: handing a stream to a sub-orchestrator

`<ah>` = the `ah` command in your context's `ah CLI root` line (newest wins).

Use this when one stream is large enough to run as its own team. You stay the manager (the Orchestrator of team `<X>`); a
sub-orchestrator runs the stream, owns the sub-team, and reports to you.

## Open

1. `<ah> roster stream-open <ws>` (the stream, its work tree and its tab).
2. `<ah> roster spawn-one sub-orchestrator --stream <ws>`. The member is `<X>-so-<ws>`. A refusal names its code
   (`stream-required`, `sub-orchestrator-depth`, `sub-orchestrator-name`, `sub-orchestrator-exists`, `sub-orchestrator-breadth`)
   and nothing was started. `sub-orchestrator-name` means the stream name collides with a derived member name: a stream ending in
   `-<digits>` (like `lane-434`) or in `-<role>` is refused, so name it without that ending (`lane-434a`).
3. Write the brief with `<ah> msg new --title "<few plain words, verb first>"` addressed to `<X>-so-<ws>`: the goal, the scope and what not to touch, the work tree and
   branch, the acceptance criteria, the sub-team roster, that it hands back commit and push (§ Hand-back) unless the brief names a
   recorded push grant for that member and branch, the `eta`, and
   that it must wind its sub-team down before reporting `done`. Send it with `<ah> msg send <X>-so-<ws>@<X> --ref <id>`.

The sub-orchestrator runs its own team. The spawn already made the child team `<X>-<ws>`, so the lead does not create it. Each
member it spawns into the child team takes `--cwd <the stream's work tree>`: a launch directory outside the lane's work tree is
refused `cwd-outside-lane`.

## Status

The `workstream` line of each stream in HIERARCHY STATE shows the sub-orchestrator, whether it is live, the state
(`working`, `blocked`, `review`, `done`), its one-line summary, its age and, once done, the path of its result. A request to a
sub-orchestrator counts its check-in clock from the later of the dispatch and its last report.

## Result

The sub-orchestrator writes a response beside the brief, runs `stream-report --state done --result <path>`, then sends the
response with `<ah> msg send orchestrator@<X> --kind report --ref <id>`. Read the response named by the `result` field (`<ah> msg show <id> response --cwd <abs cwd>`).

## Close

The sub-orchestrator closes its own sub-team once its members are idle. It dismisses a member with `dismiss`. A member with uncommitted or unlanded work is refused `not-clean`: dismiss the lane only after the top Orchestrator has landed its hand-back (the tree is then clean and a bare `dismiss` closes it); if you dismiss earlier, read the reasons and run the `next` command the refusal prints. A member that is working now is held, and it closes it with `--ignore-release <name>` only after reading the report. It never uses `--kill`.

## A lane: staff it in the child team

A lane is a stream of your team plus the sub-orchestrator that runs it and that sub-orchestrator's child team `<X>-<ws>`.

    <ah> roster stream-open lane-stab --team <X> --base <integration branch>
    <ah> roster spawn-one sub-orchestrator --stream lane-stab --team <X> --lane-members 4 --lane-streams 8

From then on the sub-orchestrator opens streams named `lane-stab-…` in its child team (branched from the lane base), spawns members into them up to the caps, reassigns an idle member with `move`, writes briefs, and receives reports. Its members and it message each other directly. It never needs a link, and you take no action after the spawn.

- Staff the lane in the child team, never from your own team: members of `<X>` stay with you.
- The lead runs one plain `<ah> roster …` per shell command. A sandboxed lead runs each `<ah>` command alone, with no pipe or redirection; only an unsandboxed top-level session may pipe or redirect (`2>&1 | tail -15`). Variables, `NAME=value` prefixes, `$(…)`, backticks, `sh -c`, `eval` and wrappers such as `nohup` are not.
- The sub-orchestrator never pushes, merges, tags or asks the user. It may park a pick inside its charter on Needs-you with `<ah> roster checklist set <item> --team <X>-<ws> --state waiting-user --note … --option …` (files go on with `<ah> work attach`). You are told at park, and the answer comes to the lead with a copy to you. Reserved, policy, product-direction, dangerous and design questions still come up to you as `QUESTION [<class>]`; no code checks that, and you can withdraw a park by setting the item back. A finished item comes back as a Hand-back block, and you land it ([§ Hand-back](#hand-back)).
- `stream-done` for a lane stream stays with you. It refuses `unshipped-commits` until the lane's work is in golden or a true flag records why; after the lane's members are dismissed, re-run it to archive the branch.

## Hand-back

A lane never runs `git commit` or `git push` (unless its brief names a recorded push grant for it and that branch). Its finished
item (a `--part` fill, or the final charter fill) carries this block, fields in this order:

```
Hand-back
- Work tree: <absolute path>
- Branch: <branch name>
- Commit: uncommitted | <sha>
- Files: <one repo-relative path per line; every path git status shows changed, added or deleted for this item>
- Suites: <suite lines, as today>
- Review: <verdict, as today>
- Push: <remote branch the top pushes to, e.g. origin <branch>> | none (local merge only)
- Message:
  <fenced block: subject line, blank line, body. NO trailer lines: no Co-Authored-By, no Claude-Session, no Signed-off-by>
```

- `Commit: uncommitted`: the changes sit in the tree uncommitted. `Message` is required.
- `Commit: <sha>`: already committed by the member flow (member commits on its branch, the lane merges locally on its lane
  branch). `Message` is omitted; `Files` lists the files the commit range changes.
- `Push: none`: you merge locally as today (SKILL.md ship flow); nothing goes outward. A run marked local-only always uses it.
- A draft PR the lane wants is said in the Hand-back; you open it.

You land it in one turn:

1. `git -C <tree> status --porcelain` lists exactly `Files` (for `Commit: <sha>`: clean, and the `<branch>` tip is `<sha>`).
   Any mismatch: commit nothing and send it back to the lane as a finding.
2. `Commit: uncommitted`: write `Message` to a file in your own scratch or `$TMPDIR`, strip any trailer line the lane left in
   it (note that as FRICTION), append the attribution lines your own session gives (system reminder or the user's CLAUDE.md
   rule), then `git -C <tree> add -- <Files>` and `git -C <tree> commit -F <file>`. Local; no push yet.
3. `Push:` not `none`: push in the canonical bare form of
   [push-regime.md § Push commands](../../autonomous-pipeline/reference/push-regime.md#push-commands), run with the tree as the
   working directory, not `git -C`. Your own permission check judges it as it judges any push.
4. Refused: [push-regime.md § When an outward action is refused](../../autonomous-pipeline/reference/push-regime.md#when-an-outward-action-is-refused)
   applies unchanged. Never route it back to the lane or to any other session.
5. Then dismiss or disband the lane as today; the tree is clean now, so a bare `dismiss` closes it. Dismissed before this step, the lane gets `not-clean`. After the lane's last member is gone its team record stays, and `teams` lists it as orphaned; clear it with `<ah> roster reap --commit`.

# Workstreams: handing a stream to a sub-orchestrator

`<ah>` = the `ah` command in your context's `ah CLI root` line (newest wins).

Contents

- Open
- Status
- Result
- Close
- A lane: staff it in the child team
- Hand-back

Use this when one stream is large enough to run as its own team. You stay the manager (the Orchestrator of team `<X>`); a
sub-orchestrator runs the stream, owns the sub-team, and reports to you.

## Open

1. `<ah> roster stream-open <ws>` (the stream, its work tree and its tab).
2. `<ah> roster spawn-one sub-orchestrator --stream <ws>`. The member is `<X>-so-<ws>`. A refusal names its code
   (`stream-required`, `sub-orchestrator-depth`, `sub-orchestrator-name`, `sub-orchestrator-exists`, `sub-orchestrator-breadth`)
   and nothing was started. `sub-orchestrator-name` means the stream name collides with a derived member name: a stream ending in
   `-<digits>` (like `lane-434`) or in `-<role>` is refused, so name it without that ending (`lane-434a`).
3. Write the brief with `<ah> msg new --title "<few plain words, verb first>"` addressed to `<X>-so-<ws>`: the goal, the scope and what not to touch, the work tree and
   branch (named as its lane branch), the acceptance criteria, the sub-team roster, that it commits and pushes that lane branch
   and hands back (§ Hand-back) only when a commit or push is refused, the `eta`, and
   that it must wind its sub-team down before reporting `done`. Send it with `<ah> msg send <X>-so-<ws>@<X> --ref <id>`.
   A request written with `msg new --to-name <X>-so-<ws>` shows in that sub-orchestrator's `<ah> msg list`, even though it is stored
   in the lead's team. The default `--closed` and `--all` lists (newest 200) filter by team only, so they do not show it; `--limit 0`
   or `--slug <slug>` does.

The sub-orchestrator runs its own team. The spawn already made the child team `<X>-<ws>`, so the lead does not create it. Each
member it spawns into the child team takes `--cwd <the stream's work tree>`: a launch directory outside the lane's work tree is
refused `cwd-outside-lane`.

## Status

The `workstream` line of each stream in HIERARCHY STATE shows the sub-orchestrator, whether it is live, the state
(`working`, `blocked`, `review`, `done`), its one-line summary, its age and, once done, the path of its result. A request to a
sub-orchestrator counts its check-in clock from the later of the dispatch and its last report.

## Result

The sub-orchestrator first runs `stream-report --state done --summary "<one line>"`: the charter response is refused
(`charter-open`) until the lane is done, and every `stream-report` needs `--summary`. It then writes the charter response
(`<ah> msg fill --id <id> --from sub-orchestrator --body-file -`), sends it with
`<ah> msg send orchestrator@<X> --kind report --ref <id>`, and attaches it with
`stream-report --state done --summary "<one line>" --result <its response file>`. Read the response named by the `result` field (`<ah> msg show <id> response --cwd <abs cwd>`).

## Close

The sub-orchestrator closes its own sub-team once its members are idle. It dismisses a member with `dismiss`. Once the lane has committed its work, the tree is clean and a plain `dismiss` closes its members. A member with uncommitted or unlanded work is still refused `not-clean`; that is the case when the lane's commit was refused and it filed a `Commit: uncommitted` hand-back. Dismiss it only after the top Orchestrator has landed that hand-back; if you dismiss earlier, read the reasons and run the `next` command the refusal prints. A member that is working now is held, and it closes it with `--ignore-release <name>` only after reading the report. It never uses `--kill`.

## A lane: staff it in the child team

A lane is a stream of your team plus the sub-orchestrator that runs it and that sub-orchestrator's child team `<X>-<ws>`.

    <ah> roster stream-open lane-stab --team <X> --base <integration branch>
    <ah> roster spawn-one sub-orchestrator --stream lane-stab --team <X> --lane-members 4 --lane-streams 8

From then on the sub-orchestrator opens streams named `lane-stab-…` in its child team (branched from the lane base), spawns members into them up to the caps, reassigns an idle member with `move`, writes briefs, and receives reports. Its members and it message each other directly. It never needs a link, and you take no action after the spawn.

- Staff the lane in the child team, never from your own team: members of `<X>` stay with you.
- The lead runs one plain `<ah> roster …` per shell command. A sandboxed lead runs each `<ah>` command alone, with no pipe or redirection; only an unsandboxed top-level session may pipe or redirect (`2>&1 | tail -15`). Variables, `NAME=value` prefixes, `$(…)`, backticks, `sh -c`, `eval` and wrappers such as `nohup` are not.
- The sub-orchestrator pushes only its own lane branch; it never merges into the integration or release branch, never tags and
  never asks the user. It may park a pick inside its charter on Needs-you with `<ah> roster checklist set <item> --team <X>-<ws> --state waiting-user --note … --option …` (files go on with `<ah> work attach`). You are told at park, and the answer comes to the lead with a copy to you. Reserved, policy, product-direction, dangerous and design questions still come up to you as `QUESTION [<class>]`; no code checks that, and you can withdraw a park by setting the item back. A finished item comes back as a Hand-back block, usually with `Push: done`, and you land it ([§ Hand-back](#hand-back)).
- `stream-done` for a lane stream stays with you. It refuses `unshipped-commits` until the lane's work is in golden or a true flag records why; after the lane's members are dismissed, re-run it to archive the branch.

## Hand-back

A lane commits on its own lane branch (the one its brief names, recorded at `stream-open`) in its own lane work tree, and pushes
only that branch, in the bare form of `skills/autonomous-pipeline/reference/push-regime.md` § Push commands,
with the lane tree as the working directory, after an item is signed off and committed. It checks `git branch --show-current`
first; on another branch, or when the lane branch is the integration, default or release branch, it does not push. When the
harness refuses its commit or push, it hands back. Its finished item (a `--part` fill, or the final charter fill) carries this
block, fields in this order:

```
Hand-back
- Work tree: <absolute path>
- Branch: <branch name>
- Commit: uncommitted | <sha>
- Files: <one repo-relative path per line; every path git status shows changed, added or deleted for this item>
- Suites: <suite lines, as today>
- Review: <verdict, as today>
- Push: done origin <lane branch> | done (forced) origin <lane branch> <old sha>..<new sha> | none (local-only) | rejected: <exact git text> | refused: <exact text> — origin <lane branch> | <remote branch the top pushes to, e.g. origin <branch>> | none (local merge only)
- Launch rule: present | absent   (only when an update of the lane branch was refused)
- Message:
  <fenced block: subject line, blank line, body. NO trailer lines: no Co-Authored-By, no Claude-Session, no Signed-off-by>
```

- `Commit: uncommitted`: the changes sit in the tree uncommitted. `Message` is required.
- `Commit: <sha>`: already committed, by the lane on its lane branch or by the member flow (member commits on its branch, the
  lane merges locally on its lane branch). `Message` is omitted; `Files` lists the files the commit range changes.
- `Push: done origin <lane branch>`: the lane pushed its lane branch. You may confirm the remote tip with
  `git ls-remote origin <branch>` (optional, read-only).
- `Push: done (forced) origin <lane branch> <old remote sha>..<new sha>`: the lane rebased and force-with-lease pushed its own
  lane branch. History was rewritten: anything you based on the old tip (a PR, a local merge) needs a look. A forced push
  without this value is a FRICTION item.
- `Push: none (local-only)`: the lane committed in a run marked local-only and pushed nothing.
- `Push: rejected: <exact git text>`: git rejected the lane's push (non-fast-forward, hook). The lane never forces, rebases or
  pulls past it; you decide.
- `Push: refused: <exact text> — origin <lane branch>`: the harness refused the lane's push. The lane pushes nothing more for
  the rest of the lane and reports FRICTION with the text. You push it only after reading that, under your own permission check
  (step 3).
- `Launch rule: present | absent`: one more line, after `Push:`, in the Hand-back of a lane whose update of its branch was
  refused. The lane reads it from `<ah> roster permissions show <its name>`: whether its launch file carries the rule for that
  update, so you and the user see whether the harness refused despite the rule.
- `Push: origin <branch>`: the lane did not push (its commit was refused, its current branch differs from the recorded lane
  branch, or the lane branch is the integration, default or release branch); you decide.
- `Push: none`: you merge locally as today (SKILL.md ship flow); nothing goes outward. A run marked local-only always uses it.
- Step 3 below is skipped when `Push:` is `done …` or `none …`.
- A draft PR the lane wants is said in the Hand-back; you open it.

You land it in one turn:

1. `git -C <tree> status --porcelain` lists exactly `Files` (for `Commit: <sha>`: clean, and the `<branch>` tip is `<sha>`).
   Any mismatch: commit nothing and send it back to the lane as a finding.
2. `Commit: uncommitted`: write `Message` to a file in your own scratch or `$TMPDIR`, strip any trailer line the lane left in
   it (note that as FRICTION), append the attribution lines your own session gives (system reminder or the user's CLAUDE.md
   rule), then `git -C <tree> add -- <Files>` and `git -C <tree> commit -F <file>`. Local; no push yet.
3. `Push:` not `none`: push in the canonical bare form of
   `skills/autonomous-pipeline/reference/push-regime.md` § Push commands, run with the tree as the
   working directory, not `git -C`. Your own permission check judges it as it judges any push.
4. Refused: `skills/autonomous-pipeline/reference/push-regime.md` § When an outward action is refused
   applies unchanged. Never route it back to the lane or to any other session.
5. Then dismiss or disband the lane as today; the tree is clean now, so a bare `dismiss` closes it. A lane that committed its own work was clean already; only a `Commit: uncommitted` hand-back gets `not-clean` if it is dismissed before this step. After the lane's last member is gone its team record stays, and `teams` lists it as orphaned; clear it with `<ah> roster reap --commit`.

# plan PRs — autonomous-pipeline reference

Read this at bootstrap when the anchor will say `prs: stacked`, and before each item's first push.

A plan run with `--stacked-prs` gives each item its own branch and its own draft PR, stacked where items depend on
each other. PR creation and stacking are `reference/issue-runs.md` § PR creation and § Ordering and stacking; this
file states only what differs.

## Anchor lines

Under `## constraints`, written at bootstrap step 6 and never changed:

- `prs: stacked` (absent: today's plan run, and nothing here applies).
- `pr-base: <branch>`: the branch the first PRs target. After `git fetch origin`, it is the branch HEAD is on at
  bootstrap when `origin/<it>` exists; otherwise the default branch (detached HEAD, or a branch that is not on the
  remote). When HEAD has commits `origin/<pr-base>` lacks, say so at bootstrap: item branches start from
  `origin/<pr-base>` and will not hold them.
- `stacked-ci: yes | no (<file>: <patterns>[; <file>: …])`: the result of the stacked-CI line
  (`reference/push-regime.md` § The CI-deploy check).
- One `stack: <slug> on <dep slug | base>[ also <slug>,…]` line per item, added right before that item's stream is
  opened. These lines are the durable record of the stack: read them back, never remember them.

`branch:` stays the run's integration branch (`ah/pipeline-<stem>` or `--branch`). The run-start notification gains
one line after `Branch:`: `PRs: one stacked draft PR per item, first into <pr-base>`.

## Branches, order, dependencies

- Every item is a stream. Stream name: the item slug. Branch: `ah/pr/<stem>/<slug>`, passed as `--branch`; `<stem>`
  is the anchor's `plan:` stem, slugged as SKILL.md § Bootstrap step 6 says.
- An item's dependencies are what the plan states (a dependency table, or a `Depends-On:` line in the item or in the
  first 40 lines of its spec), plus any earlier item whose files it changes. Nothing stated and no shared files:
  independent.
- Base:
  - no dependency → `stream-open <slug> --branch ah/pr/<stem>/<slug> --base origin/<pr-base>`; PR base `<pr-base>`;
  - one dependency → `--base ah/pr/<stem>/<dep slug>`; PR base that branch;
  - several → the base is the dependency latest in plan order. The item's first step merges each other dependency's
    branch that is not already an ancestor of the base (an Implementor commit). The anchor line names them after
    `also`, and the PR body says "Also contains #<n> until it merges" for each;
  - a dependency whose PR is already MERGED → the base is that PR's base (usually `<pr-base>`), from `origin/`.
- A dependent starts when its dependency is done: passed review, PR open. So the base rarely moves under it.
- Order: topological, ties by plan order. A cycle in the plan's dependencies cannot be ordered: say which items at
  bootstrap, with the user present, and start none of them.
- `refs/heads/ah/pr/<stem>/<slug>` or its `origin/` twin existing before the item's stream is first opened: that item
  stops and notifies, as SKILL.md § Bootstrap step 6 does for the run branch; its dependents wait. Never reuse or reset it.
- The pipelining rule's "same Implementor takes N+1" (`reference/cadence.md`) does not apply: each item's stream gets
  its own spawn. The budget and the one-stream-per-tick limit apply as written.

## Push and PR, per item

Once the item's review passes, in this order. Every push is the Orchestrator's (or the deputy's), in the bare
canonical form, under every rule of `reference/push-regime.md`; "never push a red build" applies to each pushed tip.

1. `git push --set-upstream origin ah/pr/<stem>/<slug>` (later pushes: `git push origin ah/pr/<stem>/<slug>`).
2. Create the PR exactly as `reference/issue-runs.md` § PR creation, with these substitutions and nothing else new:
   - head `ah/pr/<stem>/<slug>`; base as above; always draft;
   - title: the spec's `PR-Title:` line when it has one, else the item's title as the plan writes it;
   - body file `<root>/.claude/ah2/prs/<stem>/<slug>-body.md`, in this order: the item's id and title with the plan
     path, and `Refs <ticket>` when the plan gives the item a ticket; the stacked sentence of § PR creation, verbatim,
     with `<pr-base>` for `<default>`, when its base is another item; with `stacked-ci: no`, on a stacked PR, "CI does
     not run on this PR until its base merges (`<file>` runs only on PRs into `<patterns>`). It passed the run's
     local gate at `<sha7>`."; `## Acceptance criteria` from the plan or spec; `## Decisions made on your behalf` (as
     § PR creation); the footer "Opened by an ah /pipeline run (anchor `<id>`). A person merges.";
   - left out: the issue link, the `[skip ci]` line, the reviewer's guide, reviewers (`settings.*` is issue-run only);
   - failure: the item is still done; the final message carries the exact `gh pr create` command. Never retried.
3. Merge the item's branch into the anchor branch and push it, as `reference/cadence.md` says for a plan run.

- **Degraded mode** (CI-deploy check): nothing is pushed during the run. After the one end-of-run approval: push the
  integration branch, then each item branch in order, then open the PRs in order. A dependent is pushed only if its
  base was.
- The run never merges, marks ready, or closes these PRs. `--auto-merge` stays an issue-run flag.
- **Status after compaction, never from memory:** the items are the anchor's `stack:` lines; an item's PR is
  `gh pr list --head ah/pr/<stem>/<slug>` (the look-up that makes creation idempotent).
- **Final message:** the plan run's final message lists each item with its PR URL (or the manual command), its base,
  and the stack order.

## Rework after a PR is open

- Rework on item N lands on N's branch. Never on a dependent's, never directly on the integration branch.
- N's stream still open: its Implementor commits there. N's stream done: open `stream-open <slug>-fix --branch
  ah/pr/<stem>/<slug>` (the branch is adopted; restore it first with `git branch <b> origin/<b>` when it was archived).
- Then: push N's branch (the PR updates itself); merge N into the integration branch again and push that.
- Dependents are not rebased and not force-pushed, ever. A dependent's PR diff stays correct without it (GitHub diffs
  from the merge base). A dependent takes the fix only when it needs it: its build needs it, or the integration merge
  conflicted. Then it is a rework step on the dependent: its Implementor merges N's branch into the dependent's
  branch (one merge commit), and the Orchestrator pushes it. Conflicts are that step's work; a conflict nobody can
  place stops the item and notifies.
- Update the PR body when a decision is made on the item after it opened.

## When a lower item merges or changes on GitHub

Checked at the tick, after its `git fetch --prune origin`, only for PRs this run opened:

- A dependency's PR is MERGED and the dependent PR still targets the merged branch: retarget it to the merged PR's
  base through the same worker order ("update a PR"; fallback `gh pr edit <n> --base <branch>`). GitHub does this
  itself only when the merged branch is deleted.
- That PR was squash-merged, or the dependent now conflicts with its new base: the dependent's next rework step merges
  `origin/<new base>` into its branch. Never a rebase. If the item's stream is closed, list it in the final message
  with the command; do not reopen work for it alone.
- A PR closed without merging: the item's PR is reported as closed in the final message; nothing is reopened.
- Never edit, retarget or comment on a PR the run did not open.

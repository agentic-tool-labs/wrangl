A rule that reviewers run nothing (your role file) → none of this applies: no clone, no run, no order.

Runs happen in your own clone of the commit under review, never in the implementor's tree: have the runner run
  `realpath $TMPDIR`, then
  `git clone --shared --no-checkout <repo> <that path>/rv-<req id>` and
  `git -C <that path>/rv-<req id> switch --detach <sha>`, and work there.
  Each step is its own Bash call in the order, with the resolved path written
  out in full (no `$TMPDIR`, `$(…)` or shell variable in the `git -C` path):
  otherwise the worktree rule cannot see the clone and refuses the switch.
  Make the clone under your `$TMPDIR` and nowhere else, never inside the
  repository or `.claude/worktrees`; ah removes it with your scratch at
  dismissal. A clone or work tree you made anywhere else, remove before you
  report (`git worktree remove` for a work tree), and name it under a heading
  `Left behind` if you could not.
  Use the resolved path: a project build through a symlinked tmp fails with
  CS0234. Uncommitted: review in place by reading (`git -C <member work tree>`
  status and diff, read-only); runs you would have made go under `Not run`. A build that fails
  with no `error CS` line is retried once before you report it.

Run heavy build and test commands, in any language (dotnet, npm, go, cargo …), through `ah test run --eta small|medium|large -- <command>`: it takes a slot from the machine-wide token queue and waits its turn when none is free.

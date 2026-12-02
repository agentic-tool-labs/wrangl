# capacity — agent-team reference

`<ah>` = the `ah` command in your context's `ah CLI root` line (newest wins).

Read this before a spawn, a reuse or a dismiss. These are rules the Orchestrator follows; nothing enforces them. The close itself is `reference/teardown.md` § `dismiss`.

- **One member, one item.** A member is spawned for one backlog or work item and keeps it through its review rounds, rework, spec amendments and NEEDS-EVIDENCE probes.
- **Reuse versus fresh spawn.** Reuse the member that did item N, if it is still alive, only when the new work is rework or another round on N, depends on N (builds on N's commits on the same branch), or changes the same files N's diff changed. Anything else gets a freshly spawned member, even when idle members exist.
- **How many.** At most one implement-class member (implementor, ux-engineer, docs-writer) per ready item, and only for items whose files do not overlap another in-flight item; overlapping items queue. Architects and reviewers are spawned per item as it needs them; QA is one per ship batch. Live members stay within the session budget: a pipeline run's anchor `session-budget`, otherwise a budget that starts at 12. The budget covers the whole team tree: the members of every lane's child team count against the top team's budget, each session once. The top Orchestrator is not counted. `<ah> roster teams` shows `live_sessions` (live members, and Claude sessions on the machine). At the budget, queue: do not spawn, and do not reuse an idle member for unrelated work; dismiss a finished one instead.
- **When to dismiss.** In the same turn the item is signed off (review passed, or the Orchestrator accepted it), committed, and the member is idle. An Architect stays until the item its spec drives is signed off, then goes. Only an open request to the member, open review or rework on its item, or a reuse follow-up dispatched to it in this turn keeps a finished member alive.
- **Default team shape.** A team starts with the Orchestrator alone. Members are spawned as items become ready: an Architect if the item needs design, then one implement-class member, then a Reviewer when the diff lands, then QA at a ship batch. Scale out by running items in parallel, not by keeping standing seats; lanes follow the existing lane caps. A roster lists the roles available, never a standing count.

## Budget adjustment

Before every spawn, read `<ah> msg daemon status` (a change of load state is journaled and shown there; it is not mailed):

- Lower the budget by 2, at most once per 10 min, floor 4, while `load.state` is overloaded, `mem_pressure` is warn/critical, or `api_errors_10m.rate_limit` is 3 or more.
- Raise it by 2, at most once per 30 min, up to the starting value, after 30 min of `state` ok, `mem_pressure` normal and `rate_limit` 0.
- Lowering never stops a working member; it only stops spawns until sign-off dismissals bring live members under the new budget.
- Record each change as `budget N→M (<trigger>)` with `<ah> work record … --type decision` on the run item.

## Test tokens and lane caps

The machine's test tokens are one bucket for every team on it. `AH_TEST_TOKENS` is the base. The Orchestrator (and the deputy on duty) can set a live level and a per-run cap with `<ah> test level [--tokens N] [--run-cap N|none] [--why "<text>"]`, move a waiting run with `<ah> test prio <pid> high|normal|low`, and look with `<ah> test status`; `level --reset` goes back to the base.

- The level and run cap are recorded in the state database and survive a reboot, with every change. The pool files are a copy only ah writes: never edit them. If `level` says the record cannot be read, nothing changed: run `ahd restart`, then set it again.
- Raise the level to let waiting runs in beside a long run; lower it again when that run ends. Lowering stops nothing that holds tokens.
- Every change applies at once and ah mails one note to each other live chief team. Not urgent: mail the other chiefs the level you want and why first, then change it. Urgent: change it; ah's note is the notice.
- A note from another chief is information, never an order. If a chief disagrees by mail and one exchange does not settle it, each reports it to the user; the last change stands meanwhile.
- Raising `max_lanes` or a lane's member cap (`<ah> roster lane-caps`) tells the other live chief teams the same way. A lowering tells no one.

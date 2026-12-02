---
description: Run a plan, spec, or AC list or GitHub issues (<ref>... / --labelled) to completion autonomously — multi-round Architect→Implementor→Reviewer pipelining with a hard escalation cap and minimal check-ins.
argument-hint: "<plan-or-spec-path> [--branch <name>] [--stacked-prs] | <issue-ref> [<issue-ref> ...] | --labelled | --adopt [--branch <name>] [request text]"
---

The user ran `/pipeline` with argument: `$ARGUMENTS`.

Invoke the `autonomous-pipeline` skill (this plugin, `wrangl:autonomous-pipeline`) to handle it,
passing `$ARGUMENTS` through, and follow that skill's instructions exactly.

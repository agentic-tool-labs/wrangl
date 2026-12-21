# Wrangl: Agent Hierarchy changelog

Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versions are the plugin's `version` in `.claude-plugin/plugin.json`. Feature
detail lives in the README and in [docs/](./docs/).

## [Unreleased]

## [2.0.128] - 2026-12-21

### Fixed

- `ah rules goal`, `ah rules list`, `ah spend` and `ah msg decision add --rule` run by the chief Orchestrator use the team its session owns, as `ah lessons propose` does. A session that owns several is told their names: `rules goal` asks for `--team`, and `rules list` and `spend` still answer, for no team (b835).
- Herdr's Wrangl panel could leave a live team with no members out of its list and footer count: when another session that had held the team's Orchestrator box died, its newer registration was read in place of the live Orchestrator's. The Orchestrator the team record names now comes first (ah2-1676). Found while looking into b724, whose own cause is not confirmed.
- `ah roster checklist done` closes an unshipped row whose recorded commits do not match git; with many such commits it failed with "the note is longer than 300 characters", whatever note you gave (b839).
- `ah feedback`: when the question about how to handle reports is not among the team's questions, `draft` says so and names `ah feedback mode` as the way out; setting a mode yourself drops that question, so an old answer is not applied after you clear the mode; and a header line edited by hand in a draft is scrubbed like the rest of your text (b775).
- In a repository with a tag named like its default branch, such as a tag `main`, `ah roster stream-open` cuts a new stream from the branch, where git failed with "ambiguous object name", and unshipped work is judged against the branch, not the tag (b741, ah2-1505). `ah roster branch-sweep` does the same; without `ah work unshipped` it could plan to archive an unmerged branch the tag was on.
- Acking a report no longer closes its checklist item on someone else's shipped commit. A report sent without `--sha` records the HEAD of the checkout it was sent from, so the ack now closes the item only on a commit given with `--sha`, which the response keeps as a `sha:` line, or on one made on the item's own branch: its recorded one, its stream's or `ah/<slug>`, never the release branch. The Implementor, UX-Engineer and Docs-Writer texts show `--sha` in their report command. Any other item stays as it is and closes with `ah roster checklist ship` (b831, ah2-1677).
- Herdr's Wrangl panel no longer hides a live Orchestrator's team when the Orchestrator itself is not registered for the team and a dead session's registration is left behind. The process the team record names now decides (b837, ah2-1685).
- An approval card for one decision always holds "What is decided". When the text is over the card's limit, the background around the decision is cut, `--detail` included, where a long background could push the decision out (b829, ah2-1685).
- A member that gets only mail now recovers when its start hook failed or found no binary, and after a `/clear`: each mailed turn tries the start once more until it runs, and its start text arrives once. Before, only a typed prompt tried again (b833, ah2-1685).
- The hook error count at session start and in `ah roster doctor` leaves out the "trace: ask-record" lines written each time you answer a question. Real hook errors are still counted (b806, ah2-1588).
- A card about unmerged work shows every reason a person typed under "What is left to do", also one that starts with "the merge:", and no longer reads "done requested" (b808, ah2-1591).
- A reopened backlog item is no longer shown as planned because of checklist work finished before the reopen, so it is listed as up next again (b828, ah2-1661).
- `ah adr ask` tells the asker when its `--detail` text was cut to fit the card, and the card no longer says the rest of that text is in `ah adr show`, which does not have it (b840).
- After a reboot and a resumed Orchestrator session, one `ah roster checkin` is enough to read mail again. It said "checked in" while the team still named the old process, so `ah msg next` kept failing with `unknown_address`. When check-in cannot register the session's mail, its answer now has `mail_registered: false` and says what is missing (b800, ah2-1688).
- A brief a member acked during a turn is no longer delivered again when that turn ends. The plugin handed mail over mid-turn, where it waited in a queue nothing could take it out of; it now waits for the turn to end, checks again, and hands over only what is still unacked, within about 5 seconds. A repeat is still possible when one step runs for over 5 minutes, or when a new turn starts at once and the mail has already waited 5 minutes: the mail is then handed over mid-turn as before, so it is never stuck (b764, ah2-1688).

## [2.0.127] - 2026-12-21

### Added

- `ah backlog set <id> --state not_started --note <why>` reopens a done or dropped backlog item, such as one closed by mistake. It clears the holder, and checklist rows closed before the reopen no longer make the item read as in progress, so `ah backlog next` can offer it again (b721).

### Changed

- The approval card is easier to read: its labels are bold, a long part around the decision is folded so the decision stays in view, the commands are set off from the write-up list, and the "Answer with" command wraps instead of being cut off (b811, b812, b813, b814).
- A merge whose conflict was resolved by keeping both sides, in any order, is no longer reported as unshipped by itself; the commits it brought in decide. A resolution that drops, edits or adds a line is judged as before (b620, ah2-1244).
- The troubleshooting page explains why `hc ls` shows `working` for a member that sits idle at its prompt, and how `ah roster status` tells the two apart (b654).
- Dismissing an idle member that still has a background task or shell of its own open now says that it closes normally and there is nothing to do, instead of `closing anyway, check: …` (b781, wrangl #128).

### Fixed

- A checklist item whose work was already on the release branch when it was reported now closes when you ack the report, instead of staying `reported` for good. Work that is only on a side branch or on local main still waits for its ship (b830, ah2-1669).
- `ah roster branch-sweep` plans much faster in a repository with many work trees: it asks `ah work unshipped` once for all branches instead of up to four times for each. A run of more than 5 seconds prints how far it is on stderr while it works; `ah work unshipped` does the same (b823, ah2-1665).
- `ah roster stream-done --merged-into` accepts any local branch that holds every commit of the stream's branch, such as a release branch, and the members of a stream closed that way are clean for `dismiss` once its branch is merged there, before the release is pushed or on main (b673, ah2-1375).
- `ah adr link <id> --remove` with `--governs`, `--relates` or `--spec` removes that link; it failed with "column index out of range" (b710, ah2-1432).
- Closing a question row with `ah roster checklist done` no longer closes its backlog item when you answered in the session and no answer was recorded on the row, and a closed question nobody worked on no longer makes the item read as in progress (b721).
- `ah lessons propose` run by the chief Orchestrator uses the team its session owns; it said "you have no team". A session that owns several is told their names and asked for `--team` (b722).
- `ah msg show` and `ah msg index` leave the `team_file` and `team_guide` header lines out when no file is at that path (b758).
- A member whose first prompt is ah mail gets its start text (role notice, rules, `ah CLI root` line) in that turn, right after its first tool call. Before, the text waited for a typed prompt or a task notification, which many members never got (b768, adr-135).
- The lane lead's start text and the `charter-open` refusal show `ah msg send --kind note` with its `--text` (b821), and the messaging guide lists the two `delivery: queued` lines for a receiver that has not registered (b820).

## [2.0.126] - 2026-12-19

### Changed

- Fewer questions reach you: outside a pipeline run, the Orchestrator decides a question itself when the team is already building on its recommended default and a later commit can undo it. It records the decision on the work item and names it in its next report, instead of parking a question (b646).
- Questions parked for you are announced together: one push covers every question waiting in that session, at most once an hour. A question that blocks a member is still pushed at once, and every question is on Needs-you as soon as it is parked (b646).
- `ah adr ask <id> <id>...` asks you about up to eight proposed decisions in one question: accept all, reject all, or be asked one at a time (b646).

### Fixed

- A reviewer brief that states its intent as a `Goal:` / `Acceptance:` label, or under a `## Goal` / `## Acceptance criteria` heading, no longer draws the "needs its intent" warning from `ah msg new`, and `deliver` no longer refuses it (b630, ah2-1637).
- `ah roster checklist set <id> --state done` closes the item, the same as `checklist done <id>`; it was refused. Combined with `--owner`, `--todo`, `--parent`, `--after` or `--ref` it is still refused (b630, ah2-1637).
- Herdr desktop: the More and Less button on a Needs-you card is announced as "More: show the full text" and "Less: fold the text", which is true for a question's detail as well as an item's description (b633).
- The web UI guide quotes the notice a very large team shows as it reads today (b633).
- `ah work hold --why` takes a plain reason: text that names no known code is stored as `awaiting-user: <text>` when the user decided, else as `paused: <text>`; it was refused (b643).
- When you answer a question about unmerged work, the message to the Orchestrator carries the `ah work` command that applies your answer (b643).
- The "Restore" command in the question about work dropped without asking you is complete; it lacked the required `--why` and `--left` (b643).
- An item the unshipped check marked on a branch, then cleared, no longer holds that branch when it is reopened, and the check no longer replaces the item's own branch with it (b644).

## [2.0.125] - 2026-12-19

### Fixed

- Herdr desktop: after a dropped connection the Desk no longer shows late or missing data for something just opened, and a view no longer stays on "loading" for up to 10 seconds: ahd now tells the Desk which subscriptions each update covers. Up to 64 Desk copies (was 16) keep their live connection before the oldest is closed. With an older ahd the Desk works as before (b570).
- `ah msg send orchestrator@<team>` no longer prints `delivery: plugin prompt` when no live session holds that box: it says the mail is queued until one registers, and names the `ah msg status` command that checks it (b587).
- The unshipped check is off for a deleted repository even when a folder above it is inside another git repository; such items no longer read as unverified or as belonging to the wrong repository. A removed worktree of a repository that still exists is checked as before (b607).
- Closing a backlog item through a ship, or from ahd, now reports a failed branch lookup instead of skipping that branch silently, and ahd's own close also looks for the branch named after the item's request (b607).
- More of the commands ah tells an agent to run carry the flags they require: `--summary` on every `stream-report`, and in the role guides `--text` on a note and `--item` and `--body-file -` on `msg new`; a member refused for a missing `--body-file` is shown the standard-input form first (b615).
- `check-in-due`, `peer-silent` and `idle-without-report` wait while a member's brief is in review, and the member is not resumed by mail meanwhile; their clocks restart at the verdict. The check-in still fires when the reviewer sits idle on the review, or after 120 minutes (b784).

## [2.0.124] - 2026-12-17

### Fixed
- `ah roster checklist ship <sha>` no longer says items are done when the store keeps them unshipped because their work is not on the integration branch yet: it lists them as still unshipped, and the board audit no longer flags them as "expected done" (wrangl #133).
- `ah roster spawn-one` (and spawn-ad-hoc, resume) launched in a folder inside the member's own tree now gets the member's rules instead of launching bare; a real folder mismatch still launches bare but now names both folders and how to fix it (b600).
- A pending nudge could be skipped when the checklist row and the report landed in the same moment (a busy database or slow relay); a checklist row no newer than the report is no longer read as edited afterwards (b601).

- The unshipped check's notices (`unshipped.surface: notify`) no longer wake the Orchestrator: an `unshipped-notice` is read at its next prompt and is never rung, even when left unread for an hour, so it shows no mail toast. You are still asked about unshipped work when its team or lane closes (wrangl #132).
- "Some work could not be checked" is no longer mailed again every few minutes: under `notify` it is mailed only when it names work it has not named before; a name it already named is named again only after it has been absent for 7 days (wrangl #132).
- A squash-merged branch reads shipped: when some commit on the main branch since the branch started already holds the branch's whole content, every commit of the branch counts as merged, and it stays so as the main branch moves on (also for a stack of branches squash-merged in order). A branch merged with conflict resolution, or whose squash landed together with other edits to the same lines, still reads as before; the close-time ask still lists it (wrangl #132).

## [2.0.123] - 2026-12-17

### Fixed

- The card that asks you to approve a decision shows the whole decision: why it came up, what is decided, what follows from it and the linked write-up, open and as readable text in the web Inbox. `ah adr ask --detail` is now shown before that text instead of replacing it, and a text too long for the card ends with the command that shows the rest (wrangl #130).

## [2.0.122] - 2026-12-14

### Changed

- Questions for you are in plain language: the cards ah builds say what happened, why you are asked and what each option does, with ids only as references; agents are told to write theirs the same way, and `ah msg decision park`, `ah adr ask` and `checklist set --state waiting-user` print a hint on stderr when a question names an internal id outside parentheses. `ah adr ask` takes `--question` and `--detail`, and `ah msg decision park` takes `--detail` (ah2-1589).

### Fixed

- A spawned member never takes a name an earlier session of the team used: `spawn-one` and `spawn-ad-hoc` now also count the names in the team's messages, so a member dismissed before 2.0.117 kept `past_names` no longer gives its number (and its old briefs) to a new one; `spawn-one` applies the rule to roster members with no row, and `--names-in-use` no longer steps back to a past name (ah2-1183).

## [2.0.121] - 2026-12-11

### Fixed

- `ah feedback draft` no longer turns an unknown `component` into `other` silently: `dropped` names it as `{field, value, reason}` (value scrubbed), and the usage lists the allowed values (wrangl #128).
- SessionStart is fast again for a team with many streams: since 2.0.119 its HIERARCHY STATE block looked up each stream's lane team separately, so it read every team record once per stream. It now reads them once per block (wrangl#128). Lane-member sessions do not run this path; their #128 timeouts are not explained yet.
- Message address checks (#128): the chief acks a `chief@<team>` entry already delivered as a prompt after `duty off`, and an id still refused names the box it is in and who may ack it; `ah msg status` finds a brief the chief sent while a deputy is on duty; `ah msg new --to-name` refuses a past name of the team, with `msg send`'s message and the member's current name when it was renamed, before anything is written; any other name that is no current member still writes the request and warns on stderr that `msg send` will refuse it until one exists (ah2-1575, ah2-1585).
- `ah msg new` with no `--from` is a usage error (exit 2) naming `--from`, as a missing `--to` is, instead of the raw "The given key 'from' was not present in the dictionary."; nothing is written (ah2-1169).
- `ah msg decision sweep` judges a close-time card against the ref it was asked against (its new `unshipped_target`, else the ref its text names, else golden; a pre-2.0.119 card whose text names golden takes its stream's `--merged-into` target or base), so a lane's card based on a `runN` branch can close once its branches are on that base; a ref that no longer resolves leaves the card open as "could not tell", and every "could not tell" names the ref (#128, ah2-1576).

## [2.0.120] - 2026-12-11

### Added

- `ah feedback mode|draft|send`: the Orchestrator can file Wrangl's own friction as an issue on `agentic-tool-labs/wrangl`, built by code from an allow-list of fields scrubbed on your machine and posted under your GitHub account. `feedback.mode` in `agent-hierarchy.json` starts unset: the first report asks you once whether to send automatically, ask each time or never, and your answer sets it to `auto`, `ask` or `off`. The most restrictive of the project, user and per-repo files wins (adr-124, ah2-1561).
### Changed

- Needs-you cards close themselves when their subject is settled, each with a recorded reason (a shipped branch, a done item, a decided ADR, a resolved integration branch); `ah msg decision sweep [--commit]` re-checks every open card and the backlog groomer runs it each groom, `ah msg decision list --closed` lists closed cards, and an answer still wins over a close. Machine-made cards now lead with one plain sentence, each option says what it does, and commands move to the folded detail; answering a card parked for `orchestrator@<team>` no longer warns that it is not a member (ah2-1564).
- The web Inbox's Needs-you cards show what each option does under its label, read by screen readers as the option's description; the questions slice now sends each option's description (ah2-1568).

## [2.0.119] - 2026-12-10

### Fixed

- The HIERARCHY STATE block lists every workstream: a finished one says `done` with its age, not `unknown unreported`, and one with no lead yet is listed as `open, no lead`; done lanes are capped at the 5 newest from the last 24 h, the rest counted; `open exchanges` counts lane (child team) exchanges too (ah2-1548).
- `ah msg decision list --waiting` (text and `--json`) now shows a parked question's detail, and `ah msg decision show <q-id> [--json]` prints one question whole: text, detail, options, default and the answer command. A close-time unshipped question parked before 2.0.118 that is still open now counts when de-duplicating, so its branches are not asked about again. `stream-done`'s close question judges a stream's branches against the stream's base (or its `--merged-into` target) and names it, so a lane based on run15 asks only about what is not on run15; a main-based stream, `disband` and `checklist done` still use the integration branch (ah2-1543, ah2-1544, ah2-1545).
- A deputy whose row records a session and pid reads `orchestrator@<team>` in the turn `ah roster duty on` runs, and loses it at `duty off`: duty writes the box into its own bound registration, which refused the rewrite before (ah2-1542).
- The session holding `chief@<team>` can `ah msg ack` an entry left in `orchestrator@<team>` of the same team, such as mail sent while a deputy held the box and handed to the chief after `duty off` (ah2-1546).
- `ah where` takes `--cwd`; a dismiss or disband removes the member tmp its team-file row recorded when no grants record it, and reports `herdr.matched` from before the close; the `spawn-ad-hoc` brief hint carries `--body-file -`, and workstreams.md gives the lane's finish order and `--summary` (ah2-1549, ah2-1550, ah2-1552, ah2-1553).

## [2.0.118] - 2026-12-10

### Fixed

- A mail batch that holds a note now comes to a plugin-prompt (claude-mod) member in full, so the member sees the note's text or its `--ref` file's first line and pointer, never a bare `- note from X`. `ah msg inbox` and `ah msg next --peek` show a note the same way (ah2-1530).
### Changed
- The close-time unshipped question names the team and branch count in its header, and its detail lists each branch, up to 50, with its count and tip. Branches that the team's open close-time question already lists are not asked about again (ah2-1531).
- A session whose SessionStart hook was cut off at its 5 s bound runs that hook again within seconds, with no prompt needed, so a freshly spawned member registers and gets its first brief, with its role notice, instead of waiting for the delivery ladder (ah2-1500).
- ah no longer asks for a relay of an entry the plugin prompt is carrying, which the mail-claim gate then refused as "already delivered". The relay notice says no relay is needed (ah2-1500).
- The mail-claim gate's refusal of a hand-written pointer says the delivery ladder delivers an entry whose prompt claim was released, instead of naming the plugin prompt (ah2-1500).
- A deputy on duty always has `orchestrator@<team>` in its mailbox registration, even when its member row records no session or pid, so it reads, pulls and acks that box; `duty off` takes it away. The mail notice counts a ringing note as a note, not an alarm; `ah msg ack` of an unknown id names the two id kinds it takes (ah2-1532, ah2-1533, ah2-1534).

## [2.0.117] - 2026-12-10

### Changed
- `ah msg new --body-file` over 64 KiB names the cap and says to put the bulk in a file and name its path in the body (ah2-1514).
- A Codex spawn refused for an untrusted folder names the fix, `ah roster codex-trust <root> --yes`, in its message (ah2-1513).
### Fixed
- A new request with `--item` on an item a report closed on its own (a reviewer's PASS, an ack with nothing to ship) reopens it, as after a ship, instead of refusing it as done; an item closed with `checklist done` is still refused (ah2-1511).
- `ah msg fill --section <n>` replaces section n only up to the next `#` or `##` heading of any kind, so a brief with plain `## Context`-style headings keeps the text below them (ah2-1510).
- `ah msg send` to a Codex or other non-Claude member no longer says "plugin prompt — nothing more to do". It says ah types the brief into the member's pane and that the Orchestrator is told if that fails, or names the adapter's pull (ah2-1508).
- A brief to a member that does not read its mailbox is no longer marked delivered when its pane has no status. ah retries, then sends the Orchestrator a delivery-failed event (ah2-1508).
- A new member of the same role can now report on a request its predecessor left open; the report is recorded as the new member's, noting who abandoned the request, and is no longer refused (ah2-1509).
- A request's refusal no longer tells you to ask for a reopen that does not exist; it says to ask for a new brief (ah2-1509).
- A brief pasted to a pane member, and the instructions of a non-Claude member, name `ah msg show <id>` and `ah msg fill --id <id>` instead of message file paths that are not on disk (ah2-1509).
- A dismissed member's derived name is never handed out again in its team: the team record keeps leaving members' names (`past_names`), so `spawn-ad-hoc` numbers past them even when the member left no mailbox box (ah2-1512).
- spawn, `ah roster deliver` and the daemon recognise the new Codex start screen as an empty composer, by the composer's shape rather than the screen's banner (ah2-1507).

## [2.0.116] - 2026-12-10

### Changed
- The unshipped check sends a notice (a toast and a feed entry) instead of a Needs-you question and no longer opens a work item per branch; `unshipped.surface: needs-you` in agent-hierarchy.json restores the old behaviour (ah2-1497).
- The unshipped check watches only branches ah made or recorded (stream and lane branches, item branches, `ah/…`); `unshipped.scope` sets `all` or `off` (ah2-1497).
- Disbanding a team or finishing a stream with unshipped tracked branches parks one question for the user listing them, and still closes (ah2-1497).

### Fixed
- The unshipped check now finds an `origin/main` integration branch instead of reporting it unresolved (ah2-1494).
- `ah msg new --type response --req <request id>` writes the response as `--id <request id>` does, instead of failing with "--id is required for a response"; with neither flag the error names both forms, and the run-anchor reference passes the id (ah2-1471).
- `ah roster checklist add` no longer prints the "has no description" warning for a new item in the `_run` stream (the pipeline's per-dispatch rows); a new item in any other stream still gets it (ah2-1474).
- `ah msg close` of a request whose response holds only `--part` reports now really closes it: `msg list` reads it closed, not open; the pipeline run close lists the run's open exchanges with `ah msg withdraw` or `ah msg close` for each (ah2-1472).
- A note a member sends to its own address (for example the pipeline's orphan notes to `orchestrator@<team>`) is stored and listed but no longer comes back to the sender as a prompt to drain (ah2-1468).
- A delivered `--ref` note shows the first line of its file before the `[hierarchy-msg …]` pointer instead of the bare path (ah2-1468).
- The reviewer run instructions now forbid copying `.env`, keys or other secret files into a review clone, and say where to run tests that need them (ah2-1476).
- `ah backlog --help` (also `-h` and `help`) prints the usage and exits 0, instead of failing with "unknown flag --help" (ah2-1473).
- `ah msg show <id> response` with no response yet also prints `{"id":"<id>","response":null}` on stdout; the stderr line and exit 1 are unchanged (ah2-1475).
- `ah roster create` and `create --plan` with no `--team` no longer crash with a startIndex error under herdr when the folder name is too long and can't be used as is; the name is replaced as for a short one (ah2-1477).
- `ah msg send --kind note --ref <file>` sent again after the file was rewritten delivers the new note instead of answering "already delivered; unchanged" (ah2-1467).
- `ah test run` and the shell suites use `/tmp/ahprobe.slots` on every platform but macOS, even where a `/private/tmp` directory exists (as on some WSL2 hosts); macOS keeps `/private/tmp/ahprobe.slots` (ah2-1478).
- The idle-capacity alarm offers only ready items in a theme the team already holds work in (all ready items when it holds none), and does not repeat the same items while the idle members only come and go (ah2-1469).
- `ah msg decision` verbs run from a linked worktree of the repo resolve the run, its decision log and the Orchestrator's authority from the main checkout, as they do from the main checkout itself; a refusal caused by a directory mismatch names both directories and the `--cwd` to use (ah2-1470).
- A pipeline run on a feature branch no longer makes the unshipped check flag branches already on the default branch: with ah.releaseRef set, work on the default branch still counts as shipped (ah2-1466).
- The release watch no longer records "pushed <branch>" for a local commit when ah.releaseRef names a local branch; it watches that branch's remote-tracking ref (ah2-1466).

## [2.0.115] - 2026-12-09

### Fixed
- The Wrangl panel in Herdr highlights the agent whose terminal is focused, and follows focus across panes, tabs and workspaces (ah2-1461).
- A spawn outside a git repository warns that the member keeps the TMPDIR it inherits, instead of claiming TMPDIR is not set (ah2-1159).

## [2.0.114] - 2026-12-09

### Added
- With `lessons.dir` set in `agent-hierarchy.json`, repo and role lessons can be markdown files in the repo; briefs name the file (ah2-1450).
- With `lessons.dir` set, `ah lessons promote L<n> --to repo|role` writes the lesson's file in your work tree for you to commit; the database row is delivered until the file reaches main (ah2-1450).
- With `lessons.dir` set, `ah lessons retire` takes a lesson file's path and marks the file retired in your work tree; `retire L<n>` of a promoted lesson retires its file too when it is there (ah2-1450).
- `ah lessons list` shows how many briefs each lesson reached and when it last did; `--stats` adds how often a reviewer still sent the work back after the lesson was shown, and flags dead and not-working lessons (ah2-1449).

### Changed
- The Backlog-Groomer reviews the lessons journal on each groom: it retires duplicate and gone lessons with a reason, adds one backlog item (theme `lessons`) to make a recurring lesson enforce itself, and lists retired, not-retired and added items in its report (ah2-1448).
- The Orchestrator is asked to propose a lesson at sign-off as well as after rework, implementor reports end with a `lesson: L<n>` or `lesson: none` line, and reviewer reports end with the proposed lesson text for the Orchestrator or `lesson: none`; nothing checks that line (ah2-1447).

### Fixed
- A request's `msg show` footer, and `ah lessons list --brief`, now deliver `team` lessons to briefs of that team and its lane teams, and `global` lessons to every brief, under the same role and path match; before, only `repo` and `role` lessons reached a brief, so no proposed lesson did until promoted (ah2-1444).
- A brief whose front matter reads `team: null` no longer gets lessons for a team literally named "null"; it is treated as having no team, as its goal line already was (ah2-1446).

## [2.0.113] - 2026-12-08

### Fixed
- `ah roster doctor`'s "checklist behind its journal" names `ah progress show` and `ah progress item import` instead of a checklist file that no longer exists on disk (ah2-1441).
- `ah progress item` now accepts `main`, the team's default stream, which the team record never lists (ah2-1441).

## [2.0.112] - 2026-12-08

### Fixed
- A lane report reaches the deputy on duty again; only a report on the chief's own (non-lane) request goes to `chief@T` (ah2-1426).
- `ah msg send --kind note --body-file <path>` puts the file's text in the note, so a member that cannot read the path still sees it (ah2-1427).
- A deputy-chief is no longer told its background waits need a watcher (ah2-1428).
- `ah roster permissions show <member>` finds the launch file from a lane's work tree without `--cwd` (ah2-1429).
- `ah roster doctor`'s "checklist behind its journal" names the checklist file and says to update its `Updated:` line (ah2-1430).

## [2.0.111] - 2026-12-08

### Fixed
- A Reviewer reviews uncommitted work in place, reading the member's status and diff, and lists the runs it could not make under `Not run`, instead of answering NEEDS-EVIDENCE because the work is uncommitted. (ah2-1414, #115)
- `ah roster doctor` no longer warns "checklist behind its journal" for a stream whose checklist is rendered from its plan; a hand-kept checklist keeps the 30-minute rule. (ah2-1418, #115)
- `ah msg send --kind note` takes the note from `--body-file`: a file becomes the note's `--ref`, and `--body-file -` reads the text from standard input with its newlines kept. With `--ref`, or `-` with `--text`, it is a usage error. (ah2-1415, #115)
- A report answering the chief's own request now lands in `chief@T` while a deputy is on duty, not in the deputy's `orchestrator@T` box: a `kind: report` sent to `orchestrator@T` whose response says `to: chief` goes to the chief only. (ah2-1417, #115)

## [2.0.110] - 2026-12-08

### Fixed
- A reported item whose request was acked after the report no longer raises report-waiting or shows up in work-still-waiting every 20 minutes, and acking a stale DONE or PASS no longer moves an unshipped item back to reported or approved. (ah2-1407, #115)
- The unshipped check no longer files a "no item" row for a branch whose commits an item's DONE report recorded: an open item holding one of the branch's commits holds the branch, and a done one is unshipped as awaiting merge. (ah2-1410, #115)

## [2.0.109] - 2026-12-07

### Changed
- `ah roster status` names a member that reads `working` only because it is idle at its prompt with its own background work open: its row carries `background_open`. `ah roster duty off` no longer rings an idle deputy into a turn, so a plain dismiss right after it closes the deputy. (ah2-1393, #115)
- A member reads `blocked` on `permission` only while Claude Code shows it a permission dialog: the block is recorded from the dialog's PermissionRequest event, so a long command the auto-mode classifier approved no longer reads blocked. (ah2-1398, #115)

### Fixed
- A hook that gives up on its time budget logs the session it ran for: the event's `session_id` is read before the hook's services are built, so the `hook-errors.jsonl` row no longer has `session_id: null`. (ah2-1366)
- `ah roster duty off` leaves the deputy's reported, approved and testing items as they are, as it does unshipped ones, instead of handing finished work back to the chief. The chief's deputy tally counts only mail the deputy sent as escalated; other mail in the chief's box gets its own `sent to you directly` clause. A DONE report from a clean tree whose HEAD predates the item records no sha, so `checklist done` no longer warns `predates-item` for a lane that committed nothing. `ah --cwd <path> <verb>` works as `ah <verb> --cwd <path>`. (ah2-1394, ah2-1395, ah2-1396, ah2-1397)

## [2.0.108] - 2026-12-07

### Changed
- When three or more unshipped branches all sit on one branch other than golden, the unshipped check asks one question, whether to set `ah.releaseRef` to that branch, instead of one question per branch; their items stay done until it is answered. A pipeline run sets `ah.releaseRef` to its run branch at start when none is set. (ah2-1380)
- A lane lead's plain final report reads as DONE when it is filed, and the ack accepts it, so an acked lane item reads `reported` and closes at ship instead of going back to `dispatched`. A report filed in `--part`s is judged by its final section. (ah2-1364)
- A `--decider user` hold covers the branch tip it was taken at: the unshipped check asks again only when the tip moves. (ah2-1358)
- `ah roster checkin --harness` creates the project hierarchy folder, as SessionStart does for Claude, and `ah roster disband` mails a leave notice to each self-registered member it cannot close. (ah2-873, ah2-874)
- Mail to an idle member wakes it at once: a plain note is handed over at its next poll, a note in an idle Orchestrator box rings, and a lane lead always holds its member box, so a brief to its member name reaches it (ah2-1345, ah2-1215).
- A member may switch a tree it added under `.claude/worktrees/`, and a lane lead its stream's tree, without approval, under the same clean, nothing-unpushed, not-forced rule as a tree in its tmp. A tree it adds is recorded in its team row's `added_trees` (ah2-1372).
- `ah msg decision list --waiting` also lists proposed ADRs waiting on you that nobody has asked about yet (`kind: "adr"`, answered with `ah adr settle`); an asked ADR still shows once, as its `q<k>`. It is the one CLI listing of Needs-you, and the usage text now names it. (ah2-1381)
- `ah msg decision list` with no open run and no `--run` lists the team's own log (`run: team-<t>`) instead of failing. (ah2-1381)

### Fixed
- The suggested `ah msg decision answer` line names the question's default option, else its "(Recommended)" option, else a `<label>` placeholder. It used to name the first option, so an unshipped-branch question suggested "Merge it". (ah2-1367)
- A periodic flip to unshipped is logged under `ah:unshipped`, not the orchestrator; `ah work drop --abandon` closes an item whose commit is gone or was never recorded; a DONE report whose item is already done no longer asks for a ship merge and QA. (ah2-1383, ah2-1384, ah2-1385)
- The `ah CLI root` line names the plugin install `ah` actually runs (the one `~/.local/bin/ah` and the install stamp name), with its version and its `docs/cli-tools.md`, not the plugin cache the session's hooks started from. A session whose hooks predate this fix keeps the old line until it is restarted. (ah2-1382)
- `ah work --help`, `ah work -h` and `ah work help` print the usage, one verb form per line, on stdout, exit 0. (ah2-1382)

## [2.0.107] - 2026-12-07

### Fixed
- `ah roster quit` and `ah roster resume --hold` work again for a team whose snapshot is over 64 KiB. The daemon now accepts a team snapshot up to 4 MiB, the same as a whole-team record write. Before, both refused with "POST /v1/state/team/snapshot: body is … bytes; the limit is 65536", which left a quit team unable to resume. (ah2-1363)

## [2.0.106] - 2026-12-06

Fixes from a sixth two-lane run on Windows with WSL. You can answer questions from the Herdr panel on WSL, wound-down lanes leave no empty team records, and a busy database no longer turns into errors.

### Fixed
- Answering a question from the Herdr Wrangl panel works on Windows with WSL. `ah msg decision ui-answer` accepts any caller, as the UI bridge already does (ah2-1341, adr-105).
- `dismiss` measures a lane's unshipped commits against its stream's base, not the branch checked out in the main work tree (ah2-1342).
- `stream-done`, and the dismiss of a lane's lead, remove the lane's team record once it is empty. A record is kept while any member that moved out of it may still be running (ah2-1326, adr-107).
- If moving a lane member's row into the parent team fails, the row stays in the lane instead of being dropped from both (ah2-1354).
- A deputy chief's start no longer logs a `no-lane-row` hook error (ah2-1330).
- A busy mailbox database answers "busy" instead of a 500. The daemon's heartbeat skips a busy write, and the daemon no longer reports itself as "may be hung". Mesh routes answer a busy send, ack or withdraw with 423 and `Retry-After: 1` (ah2-1343).
- When a message that carries a brief misses its `[ah-entry]` marker, the refusal now quotes the exact line to send (ah2-1348).

### Changed
- The deputy chief's instructions say to ack the lane reports it has handled, so they are not handed to the chief at `duty off` (ah2-1344, adr-106).
- `POST /v1/register` of a team's `orchestrator@` or `chief@` box by a process other than the recorded Orchestrator succeeds with a warning in the reply. `ah roster checkin` warns about, and never refuses, an `--orchestrator-pid` that is not its ancestor (ah2-828).

### Added
- Built-in, non-Claude harnesses can check in as a team's seat with `ah roster checkin --harness --session`, and `ah rules directive` prints the seat directive (ah2-834, ah2-835).

## [2.0.105] - 2026-12-06

Fixes from a fifth two-lane run on Windows with WSL, plus several items from the backlog. Plain `dismiss` now works at the end of a run, status shows each dispatch's current state, and the Herdr sidebar can open the Desk.

### Fixed
- Plain `dismiss` closes a member whose only open work is its own background wait, such as a lane lead's or deputy's wake timer, and lists that work in the release warnings. A member with an open request is still held (ah2-1328, adr-102).
- `dismiss` releases a member whose "working" record has been silent for 30 minutes after a turn ended on an interrupt or an API error. It still holds the member when a process started after that, a request to it is open, or a process start time cannot be read (b543, adr-99).
- `ah roster duty off` hands back only the deputy's open items. Items held as unshipped, including those from earlier runs under the same deputy name, stay where they are. Marking an item held by the user done keeps the user's hold reason (ah2-1331).
- Item history in `ah work show --log` keeps the order entries were written in, so an entry written after the machine's clock moved back still lists last (ah2-1321).
- A Herdr paste goes to the Herdr server that the member's row records, and `create --yes` records that server. A tab that a spawn created is closed on failure only when the launcher says so (b528).
- The Herdr mod names the real cause when `ah` exits without a message, instead of "ahd not running" (b565).
- On the web Desk, a pending report reads "report" and a pending question reads "question", never "uncommitted".

### Added
- Each dispatch in `ah roster status` carries `state`, its current state. `states[]` is documented as the schedule of states it will reach (ah2-1319, adr-101).
- `ah roster create --only <role,role…>` creates or plans just the named roles of a roster (b531).
- `ah msg send --kind brief` warns when the request it sends is still the unfilled template (b564).
- `ahd status` accepts `--json` and ignores it, since its output is already JSON (ah2-1322).

### Changed
- The UI bridge lease is granted to any caller on the daemon socket, so the Herdr sidebar (including on WSL), a terminal or an agent can open the Desk. AH_UI=off still turns it off. After upgrading, restart Herdr or reload the Wrangl mod (b576, superseding adr-89's lease rule).
- `tests/test-skill-content-defects.sh` runs in every QA set again.

## [2.0.104] - 2026-12-06

The unshipped check stops reopening shipped work, members respawned under an old name read live again, and a fourth two-lane run's rough edges are gone.

### Fixed
- The periodic unshipped check judges an item that has its own commits by those commits alone. A stale branch that happened to contain a shipped commit had reopened 623 shipped items as unshipped; the check now clears them on its next pass. If git cannot find one of an item's commits, the item is judged by its record and branch as before (ah2-1278).
- A member respawned under a name an earlier session used reads live again, even when the machine's clock went back and the old record carries a later time. A closed session never holds the name and never reads live, and the Herdr panel sees a session end without a daemon restart. Plain `dismiss` works again for such members (ah2-1282).
- The Herdr panel's chief and sub-orchestrator rows open their panes on Windows with WSL, where Herdr names terminals with a `wsl/` prefix (ah2-1272).
- A stream reopened fresh under an old name no longer lists the old run's exchanges in status (ah2-1283).
- Closing one of two open requests on a checklist item leaves the item as it was, with a note; it used to park the whole item (ah2-1284).
- On WSL, the "mod is older than the plugin" notice reads the Windows home that `ah herdr install` wrote, not a stale Linux copy (ah2-1285).
- A conflicted merge is judged by how its conflict was resolved, and a branch with a merge still in progress is not reported as "git cannot classify" (ah2-1244).
- Lane sessions no longer ask the daemon for a status it does not serve (ah2-1241).
- `ah roster checklist set --state` and `show --state` accept hyphenated state names such as `in-progress` (ah2-1284).

### Added
- `ah work unshipped --recheck` lists, for every unshipped item, whether the check would clear it or keep it, and writes nothing.
- The unshipped branch question names the exact `ah work hold` and `ah work drop` commands for its branch (ah2-1286).

### Changed
- The agent-team skill passes its content check again.

## [2.0.103] - 2026-12-06

Needs-you questions are readable in full, members get panes on machines where the Herdr app does not answer, and a third two-lane run's rough edges are gone.

### Fixed
- Needs-you questions and their options reach the web UI and the Herdr mod whole. The daemon no longer cuts an option to 24 bytes and a question to 200; when there are too many to fit, whole rows wait (answered rows first) and the counts stay true. A question too large to fit alone is shortened and still shown, never hidden (ah2-1257).
- The periodic unshipped check asks a one-line question ("Merge, keep held, or abandon <branch>?") and puts the commit list in a detail fold under it (ah2-1257).
- `ah roster stream-open` on the name of a done, archived stream with a different `--base` starts a fresh stream from that base; before, it kept the old base and re-cut the work tree at the old tip (ah2-1246).
- `ah roster stream-done` archives into a numbered slot (`<branch>.2`, `.3`, …) when the day's archive ref already names another commit, where it used to refuse `archive-ref-exists` (ah2-1250).
- With the Herdr window closed, or on a machine where `herdr-app` does not answer, a spawn is no longer refused: the tab and each member's terminal are placed by labels through the local Herdr core and appear when the window lists them (ah2-1231, ah2-1255).
- At narrow widths the Inbox stacks its cards above "Recently answered"; a card was squeezed to one letter per line (ah2-1257).

### Changed
- A lane lead whose work is committed, whose tree is clean and whose every commit is on the stream's base in the team's own repository is clean for `dismiss`: no `--close --confirm`. A refusal for an unmerged branch names `stream-done --merged-into` (ah2-1247).
- The note that uncommitted work stays with the lane is in the warnings `dismiss` prints (ah2-1252).
- The session that sent a request may close it while a deputy is on duty, and the close records the caller's own address (ah2-1249).
- `stream-done` no longer warns about a tab that went with its lead's dismissal, or counts as In progress an item whose request was answered (ah2-1248).
- `ah roster permissions show` prints a cause after `lane rules:` only when there is one (ah2-1253).
- The deputy and sub-orchestrator instructions say how to wait before a check without ending the turn (ah2-1251).
- The "Large team" banner says what it means: live updates of work-tree and exchange panels pause until the view changes.

## [2.0.102] - 2026-12-06

Lanes: a lane's git rules now reach a newly spawned lane, and several rough edges from a two-lane run with a deputy on duty are gone.

### Fixed
- A sub-orchestrator's first launch now carries its lane git rules. In 2.0.100 and 2.0.101 the launch settings were written before the lane recorded its lead, so a newly spawned lane got none; only a resumed one did (ah2-1227).
- A lane closed with `stream-done` and later reopened is watched again: a lead that dies there is reported. A dissolved or finished lane no longer raises "the sub-orchestrator is dead" when its lead is dismissed on purpose (ah2-1225).
- A report sent to `orchestrator@<team>` in answer to a brief from `chief@<team>` now reads as sent, so the lane is not nudged for a report it delivered, and the chief cannot withdraw a brief that was already answered (ah2-1226).

### Changed
- A proven lane lead's owner commands (`spawn-ad-hoc`, `dismiss`, `untrack` and the others) default `--team` to its own lane team. `--team @default` is still refused (ah2-1222).
- A lane lead dismissing a member is no longer refused for uncommitted work in the lead's own shared lane tree; it gets a note that the work stays with the lane. Anyone else still sees the tree as dirty (ah2-1223).
- `ah roster stream-done --merged-into` accepts the stream's recorded base as well as the release branch and live stream branches, and its refusal names `--covered` (ah2-1224).
- A brief from `chief@<team>` names `orchestrator@<team>` as where to report, so the report reaches whoever is deciding: the deputy on duty, or the chief (ah2-1226).
- A plain cross-session nudge from the chief to the live deputy on duty no longer becomes an open request. A send that names a request is tracked as before (ah2-1229).

### Added
- `ah roster permissions show <member>` prints a `lane rules:` line for a lane lead: which of commit, branch update and rebase it has, or the cause when it has none (ah2-1227).
- The team summary carries `needs_you_parts`: what the "needs you" count is made of (ah2-1228).
- Hints: `ah msg fill --section` when only the request holds that section; `ah msg send --kind note --body`; `ah msg show` on a text note's entry id prints the note or says what it was (ah2-1229).

## [2.0.101] - 2026-12-06

Work that is on a branch but not on the release branch can no longer read as done or sit untracked.

### Added
- A new item state, `unshipped`: work exists on a branch, it is not on the release branch, and it is not finished. Its record carries the branch, its tip, the commits not yet shipped, why it stopped, what is left and who decides (ah2-1194).
- Marking an item done, dropping it or moving it back is never refused, but when its work is not on the release branch it is written as `unshipped` with a warning. This holds for backlog items and checklist rows. "Shipped" is checked against git: by ancestry, by patch, by content, and a merge commit is judged by its own content. When git cannot answer, the item reads `unshipped` with `unverified: <reason>`, never done (ah2-1194).
- `ah work unshipped [--branch|--item] [--json]` lists unshipped work and how far a held branch has drifted from the release branch. `ah work hold` sets the state by hand. `ah work drop --abandon` records a decision to abandon, with who decided; it removes nothing (ah2-1194).
- A periodic check, every 30 minutes and at each sweep, looks at every branch and work tree of the repository. A branch with unshipped commits that no item holds gets an item and one Needs-you question; a done item with later commits is reopened as `unshipped`; an unshipped item whose work has reached the release branch is cleared. A team's abandonment of work only the user may decide on raises a Keep or Restore question (ah2-1194).
- `unshipped` has its own Board column, checklist rank, sitrep group and status word in the terminal, the web UI and the Herdr mod. It counts as open work, never as done or blocked (ah2-1194).
- A process the Herdr app starts may take the UI bridge's service lease, so the Desk goes live from Herdr on macOS and Linux without `ahd ui start`. Other callers are refused as before (ah2-1133).
- Docs: "Windows with WSL2 and Herdr desktop (beta)" in getting-started, and "Unshipped work" in the CLI reference (ah2-1135, ah2-1194).

### Changed
- `ah roster stream-done --abandon|--covered` drops the stream's open checklist items, those finished only on that stream included, with an abandonment record. A dismiss by the user of a member with unshipped commits mails them to the Orchestrator. The end of a pipeline run reports orphaned branches (ah2-1194).
- At a ship, an `unshipped` checklist item clears only when every commit in its record is an ancestor of the shipped commit, its record is complete and its branch has not moved (ah2-1194).
- The Backlog-Groomer marks an item done only on a commit reachable from the release branch. Neither it nor the Housekeeper abandons, drops or removes unshipped work (ah2-1194).
- An ordinary `ah work done` takes about 90 ms where it took about 25 ms, for the check's git calls. Creating an item is unchanged.

## [2.0.100] - 2026-12-05

A lane manages the git work of its own branch, and housekeeping can sweep work trees again.

### Added
- A lane (its sub-orchestrator) commits on, pushes and rebases its own lane branch, and may update it with `git push --force-with-lease --force-if-includes`. Merges into the integration or release branch, PRs and tags stay with the top session. When the harness refuses a commit or a push, the lane files the Hand-back block as before (ah2-1177).
- A sub-orchestrator's launch settings carry exact allow rules for that git work, bound to its lane's work tree and recorded branch: add, commit, fetch of its base, rebase, push and the lease form of a forced update. No rule is written for the lane's base, `main`, `master` or the release branch, in a local-only run, or when a value cannot be read or fails the check. `ah roster permissions show <member>` prints them. Whether Claude Code honours the rules in a lane session is not yet tested (ah2-1177).
- `ah roster branch-sweep [-C <repo>] [--target <R>] [--commit]` runs the installed plugin's `branch-sweep.sh`. The Housekeeper uses it, so its sweep is no longer refused for calling a script by path (ah2-1181).

### Changed
- When two team records share a name and one is an empty implicit leftover, address resolution, team lookup and bare-name resolution ignore the empty one. A record with members is never ignored (ah2-1152, adr-81).
- Herdr desktop: Q&A auto-update is on by default. A stored "off" stays off (ah2-1120).
- A lane whose push was refused says in its Hand-back whether a launch rule was present (ah2-1177).
- The worktrees alarm and the `stream-done` hint name `ah roster branch-sweep` instead of the script (ah2-1181).

### Fixed
- Docs: a request written with `ah msg new --to-name <sub-orchestrator>` shows in that lane's `ah msg list`; the `dismiss` paragraph no longer quotes one fixed `next` command; the Sub-Orchestrator row in the roles table (ah2-1160, ah2-1161, ah2-1177).

## [2.0.99] - 2026-12-05

Windows + WSL2 with Herdr desktop works without manual fixes, and lanes with a deputy chief wind up and down cleanly.

### Added
- In WSL, `ah` finds Herdr's Windows program (`%LOCALAPPDATA%\Programs\herdr-app\herdr-app.exe`) when `herdr-app` is not on PATH, so members get panes. A `herdr-app` on PATH still wins (ah2-1129).
- `ah` handles Herdr's machine-prefixed ids (`wsl/t12`): it adds the prefix on the way into `herdr-app` and removes it on the way out, and learns the prefix from one `herdr-app ls`. `hc` only ever sees bare ids (ah2-1147).
- `ah roster doctor` has a `herdr-app` row under Herdr's core flavour: whether the app answers, and the id prefix in use (ah2-1129, ah2-1147).
- `install.sh` detects WSL with Herdr on Windows and offers the Herdr desktop step there too (ah2-1135).
- `ah roster teams` lists a team record that a live session names in another folder, marked `elsewhere` with its folder (ah2-1152).
- A marked caller's refused roster command names the check that failed (`walk: … so-check=<code>`), so a sub-orchestrator that cannot spawn into its lane says why (ah2-1151).

### Changed
- A spawn whose member got no pane says so in one warning line, on `create --spawn`, `spawn-one`, `spawn-ad-hoc` and `roster add`. The member stays usable (ah2-1129).
- `ah roster move` gives a terminal that has no pane a pane instead of refusing (ah2-1130).
- `ah herdr install` in WSL installs into the Windows Herdr home (`<USERPROFILE>/.config/herdr-app`) unless `HERDR_APP_HOME` is set, and prints the folder it used (ah2-1131).
- Herdr desktop with "ah runs on" set to WSL runs `ah` and `ahd` through a shell that has `~/.local/bin` on PATH, so no `sudo` links are needed (ah2-1132).
- Herdr desktop stops retrying a bridge lease that ahd refused as not opened by the user, and Settings says how to open it (ah2-1133).
- With a deputy on duty, the chief can send to any address again, and a session that holds `orchestrator@<team>` beside another address in that team sends as `orchestrator@<team>` without `--from`, to its own team and to a lane (ah2-1152, ah2-1154).
- A deputy on duty can create requests with `ah msg new`, and `ah msg list` shows a request addressed to the caller's own member name in another team (ah2-1161, ah2-1162).
- `ah roster duty on|off` warns with the real refusal when its event cannot be delivered (ah2-1153).
- `ah roster stream-done` no longer reports `branch-shared` for a lane's own mirror stream, also after its sub-orchestrator is dismissed (ah2-1163).
- `ah roster create --spawn` output carries each member's `effort`, and a non-git folder gets one warning line instead of one per member (ah2-1134, ah2-1136).

### Fixed
- `ah roster create --spawn` no longer drops the member temp-folder warnings when another warning is present (ah2-1129).
- Docs: the `ah msg new --slug` example, sending as the chief while a deputy is on duty, and what `ah roster dismiss` does for a member that is not clean (ah2-1157, ah2-1160).

## [2.0.98] - 2026-12-05

The Herdr Desk gets its data as a push stream.

### Added
- Herdr desktop: the Desk receives changed data over one WebSocket to ahd's loopback bridge (`GET /ui/v1/stream`) instead of a long poll. It subscribes once and sends only the subscriptions it adds or drops. When the stream cannot be reached (an older ahd, WSL localhost forwarding off) the poll carries on and Settings says why (ah2-1114).
- `ahd ui start --no-start` starts the bridge only when ahd is already running, and starts nothing otherwise. The Desk on this computer uses it, so it can stream without ever starting ahd (ah2-1114).
- `ah view events` takes `--fresh <ids>` for newly added subscriptions, sends its list in a request body when the daemon accepts one, and takes `--sub-file <path>` in place of `--sub` for a long list (ah2-1114).

### Changed
- Herdr desktop: a changed subscription list no longer restarts the Desk's poll from zero; only the added subscriptions are sent in full (ah2-1114).
- When a lead's `ah roster dismiss <member>` of a working member is refused, the `next` command it prints carries `--ignore-release <member>`, so one more call closes the member instead of two (ah2-1117).

## [2.0.97] - 2026-12-05

Fixes from a multi-lane review run: lanes hand commit and push back, a lead confirms before closing a member that is not clean, and a lane may switch its own scratch tree.

### Changed
- A member may run `git -C <tree> switch|checkout …` without `ah roster approve … worktree` when the tree's top lies inside its own recorded tmp, the tree is clean with nothing unpushed and no merge, rebase or other operation in progress, and the switch is not forced. Every other switch is refused as before, with the same text. Make scratch work trees under `$TMPDIR` (ah2-1098).
- `ah roster dismiss <member>` by a lead (an Orchestrator or deputy of the team) no longer closes a member that is not clean with only a warning. It is refused with the reasons and a plan token; the `next` command it prints closes the member. A clean member still closes in one call, and the user's own dismiss is unchanged (ah2-1104).
- A lane (sub-orchestrator) no longer tries `git commit` or `git push`. It files a Hand-back block with the tree, branch, files and a ready commit message, and the top Orchestrator commits and pushes. `skills/agent-team/reference/workstreams.md` has the block and the landing steps (ah2-1095).

## [2.0.96] - 2026-12-05

The Herdr Desk no longer reads "ahd not running" on a large team, and an Orchestrator's note reaches an idle member at once.

### Fixed
- Herdr desktop: the Desk showed "ahd not running" on every tab but Sitrep when a team had many open streams. The daemon socket kept an 8 KB limit on the request line, and the Desk's subscription list passed it. The socket now takes the same 32 KB the UI bridge does (ah2-1112).
- Herdr desktop: a failed poll now shows the reason `ah` gave, and says "ahd not running" only when there is no other reason (ah2-1112).
- A note from an Orchestrator (`orchestrator@<team>`) to an idle member is now delivered at the member's next mail poll, as a brief or report is, instead of waiting 5 minutes as a digest note. In another `orchestrator@` box such a note rings an idle session without interrupting a turn. Notes from other senders, notes to `chief@` boxes and an Orchestrator's notes to itself keep their timing (ah2-1096).

## [2.0.95] - 2026-12-04

The Herdr mod updates itself after `/reload-plugins`.

### Fixed
- Herdr desktop: when the `ah` binary is older than the installed plugin (the state `/reload-plugins` leaves), the Wrangl mod no longer reads as up to date. With Auto-update on it rebuilds `ah` (`ah doctor --fix --detach`) once per plugin version and installs the mod when the new binary is in place; with Auto-update off it shows one notice with an Update button that does the same. It never runs `ah herdr install` with the older binary, which used to write the earlier layout.

### Changed
- Herdr desktop: the mod checks for an update every 5 minutes instead of hourly.

## [2.0.94] - 2026-12-04

Fixes that follow from 2.0.92 and 2.0.93.

### Fixed
- `ah roster answer` reads a member's screen and sends its keys through the member's own herdr kind, so answering a member on the other kind no longer fails with `screen-changed`. Under Herdr desktop it can press Enter, Ctrl-C and Escape; a numbered row is still refused there.
- On a Herdr without the sheet-side mod, `ah herdr install` mentions the earlier layout only when it installs it, and says to start Herdr 0.1.19 or later once before running it again.
- `ah roster term` treats a member listed by herdr as on herdr, resolves your owned team without `--team`, and names a tmux pane only when the id is a real tmux pane id.
- Terminal herdr: a teardown no longer lists a member with capitals twice; a member name refused under terminal herdr is quoted as stored, not lower-cased; `ahd new -i` says a replaced team name once.

### Changed
- `ah test run` accepts `--cwd <dir>` before `--`.
- More per-call notices print the resolved `ah` command and directory instead of the `<ah>` and `<abs cwd>` placeholders: the stop notices, the msgs-files and reviewer-write gates, and the role-not-defined refusal.

## [2.0.93] - 2026-12-04

A verb to read and type into a member's terminal, team names that fix themselves, and spawns into capital-letter teams under terminal herdr.

### Added
- `ah roster term <member>` reads a member's recent terminal output, and with `--key` sends it keys, in whichever herdr the member runs on (terminal herdr or Herdr desktop). The skills now name this verb instead of herdr's own commands.

### Changed
- A team name that can't be used and has one valid replacement is now applied without asking, including a folder name that can't name a team file and `ahd new --team`. The `team-name-unusable` refusal no longer asks the user to choose a name.
- Spawning into a team whose name has capitals now works under terminal herdr: herdr is given the lower-cased member name, and ah keeps the stored name, address and `AH_MEMBER_NAME`.
- `ah msg decision add` names every missing or empty field in one refusal, so a line with several gaps takes one call to fix instead of one per field.

## [2.0.92] - 2026-12-04

Wrangl's Herdr layout is rebuilt on Herdr 0.1.19's new main layout.

### Changed
- The Wrangl layout for Herdr now uses Herdr 0.1.19's new look: the new sidebar, the tab strip and the joined pane surface, with Files and Changes beside the panes. Wrangl's parts are added to it as before: the Agents | Wrangl sidebar tabs, the Desk column (now inside the pane surface), the Needs-you drawer and the status row, which is now full width at the bottom.
- The layout carries Herdr's own layout options (pane gaps, sidebar button, space marks, helpers) in Settings > Look.
- The new layout needs Herdr 0.1.19 or newer. `ah herdr install` replaces an installed Wrangl layout with it and keeps an edited copy as `wrangl.json.bak-<time>` beside it. On an older Herdr, `ah herdr install` installs the earlier Wrangl layout instead and says so; update Herdr and run it again for the new one.

### Removed
- Herdr's own status segment is no longer in the Wrangl layout: Herdr's main layout dropped its status row, and the agent count is now in the Agents heading.

## [2.0.91] - 2026-12-03

The web Graph's Flow view has the Herdr desktop's coloured lanes, and the Theme Studio mod for Herdr can recolour Wrangl's Graph.

### Added
- The web Graph's Flow view draws each column in its lane's colour, as the Herdr desktop Graph does: a coloured header, a rule under it and a faint band behind the column's cards.
- Wrangl's Herdr mod ships a `theme-studio.json`, which gives the Theme Studio mod (0.11.0 or newer) a **Wrangl** tab with 15 colours: the role colours, the crown, and the accent, working, review, dim and row-line colours. A blank value keeps Wrangl's own colour. One value applies in light and dark.
- The Wrangl settings dialog in Herdr has a **Look** section with an **Open Theme Studio** button. It says when the Theme Studio is not installed or is too old.

## [2.0.90] - 2026-12-03

Updating the Herdr mod now brings a new Wrangl layout with it, even when the installed layout file was edited.

### Changed
- `ah herdr install` (the Herdr Updates panel's **Update** button) replaces an edited `layouts/wrangl.json` when the plugin ships a new layout. The edited file is kept beside it as `wrangl.json.bak-<time>`, and Herdr shows a notice. An edited layout is still kept when no new layout ships. Herdr 0.1.19 stores pane sizes and the theme pick outside the layout file, so those survive.

### Fixed
- The Updates panel says when `ah` is older than the installed plugin and what to run, where it used to read "Up to date". Its foot note says a newer release arrives through `claude plugin update wrangl@wrangl`.

## [2.0.89] - 2026-12-03

A team in a folder with capitals now spawns under herdr desktop, a plan says which herdr it is for, and a test run with a broken `AH_TEST` is refused before it can reach the real home.

### Added

- **`ah` refuses to run when `AH_TEST` is set but test mode is off** (adr-69). A typing slip such as `AH_TEST=1AH_HOME=...` used to send a test run to the real home with no word. Now every gated `ah` and `ahd` verb exits 2 and says what `AH_TEST` holds and how to fix it: unset it, or set `AH_TEST=1` with `AH_HOME` under a new `/tmp/ahprobe.*` directory. `AH_TEST=0` and an empty `AH_TEST` count as unset. `ah where`, `check`, `home`, help and `--version` still answer. Hooks stay silent and write no error row
- **`ah roster checkin --orchestrator-pid <pid>` warns when the pid is not an ancestor of the caller.** It still checks in, with the same exit code. The warning is on stderr and in a new `warnings` key

### Fixed

- **A team whose name has capitals could not spawn under herdr desktop.** The team is named after its folder, and ah applied the terminal herdr's member-name rule (lower case only) to both herdr apps. Herdr desktop now takes capitals and a leading digit, still at most 32 characters. The terminal herdr's rule is unchanged
- **A team name that cannot be used was refused even when one safe replacement existed.** `create`, `spawn-one`, `spawn-ad-hoc` and `stream-open` now carry on under the replacement, for a derived name and a typed `--team` alike, and say so on stderr and in a new `team_name_replaced` key. A name with no safe replacement is still refused
- **A daemon relaunch of a herdr desktop member applied the terminal herdr's name rule,** because the daemon has neither herdr variable. It now uses the herdr kind stored on the team
- **A failed herdr spawn left the new role tab open.** The spawn now closes a role tab it created itself. A tab that existed before, a stream tab and a tab whose pane hosts a live agent are left alone
- **Pastes to a member in a named terminal-herdr session went to the default server.** A paste now goes to the session that lists the member's pane. When the default session and a named one both list the same pane id, it still goes to the default one
- **The QA runner passed a .NET test project that crashed before running a test.** A run whose output says the test process returned no valid JSON, or whose result file is Failed with no tests, is now an error
- **The idle-exit contract case failed under load.** It now waits for the daemon to exit, up to 20 seconds, where it checked once after 4

### Changed

- **A `create` plan names the herdr it is for.** Under herdr it carries `herdr_flavour` (`tui` or `core`). Under herdr desktop a new `transport_note` says ah launches members through `hc` itself and the `launch` lines are not commands to type, and the layout plan no longer lists two terminal-herdr commands. Under tmux or a plain terminal the note says the session is in no herdr pane. A terminal-herdr plan gains only `herdr_flavour`
- **The team, roster and pipeline skills name both herdr apps,** say ah picks between them from the environment, and say members are started only through `ah roster`. See [CLI tools](docs/cli-tools.md)
- **The installer warns on Linux when glibc is older than 2.29** and goes on. The perf harness looks for a Linux Chrome before its macOS last resort. The Orchestrator's text about orphan processes names pid 1 on both systems

### Not verified

- That the real `hc` accepts a member name with capitals or a leading digit. Nothing here was run on a herdr desktop terminal
- The paste fix was not run against a real named herdr session, and the Linux changes were not run on Linux
- The QA runner change was checked with stand-in output only, and the idle-exit failure under load was not reproduced

## [2.0.88] - 2026-12-03

Linux follow-ups, and an end to check-in alarms on a request that was already replaced.

### Fixed

- **A Linux machine that updated from 2.0.85 kept the old login unit,** which killed the daemon at each login. An update now refreshes the unit when the login item is already on, including the `--rebuild-only` update. With `--no-daemon-restart` it leaves the unit alone and names the command to run, `ahd login on`. A `%` in the daemon's path is escaped in the unit
- **The uninstaller left the Herdr mod and layout behind,** and removed the `ah` that could have removed them. It now removes them first. Files in the Herdr folder that Wrangl did not install are left in place
- **The daemon kept raising check-in, silence and idle alarms for a request the Orchestrator had replaced with a follow-up to the same member.** Such a request is now quiet. A lane's charter is not affected. `ah msg close` can also retire a request whose only report is a part
- **The QA result store's writer accepted only `/private/tmp/ahprobe.*`,** while its reader also accepted `/tmp/ahprobe.*`. Both follow one rule. A state backup now fails when it cannot list a folder, and no longer fails when GNU tar reports a file that changed while it was read

### Changed

- **Docs and agent text name the Linux paths and terms** beside the macOS ones: the test sandbox, the systemd login unit, the browser lookup for the UX-Engineer, and the minimum glibc (2.29)

### Not verified

- Nothing in this release was run on a Linux machine with a user systemd session. The update of a real 2.0.85 login unit was checked by reading and by a dry run only

## [2.0.87] - 2026-12-02

Two more fixes from the Linux install test.

### Fixed

- **The Herdr pane's Flow view failed with "interrupted" when the pane was expanded.** Its dotted background was drawn one dot at a time and overran the render's time limit at large sizes. The background now draws at most 1,000 dots and spaces them further apart on a large pane. Run `ah herdr install` after updating to get the new pane code
- **Wrangl recommended task-gopher without saying it needs Node.js.** Without Node.js, task-gopher's hooks fail on every Bash call. The roster setup and `/wrangl:hierarchy` now say so, and the installer warns when `node` is missing. Wrangl itself does not need Node.js, so the install carries on

## [2.0.86] - 2026-12-02

Linux fixes from a first real install, and from an audit for code that assumed macOS.

### Fixed

- **The Herdr pane showed no teams for a project outside a git repository.** The daemon's team list left out a team whose directory was not in its known-directories index, while the team's own summary was served, so the web UI showed it and the pane did not. The list now names every team the daemon holds
- **The Herdr pane could not run `ah` when `~/.local/bin` was not on Herdr's PATH.** On this computer the pane now looks in `~/.local/bin` when `ah` or `ahd` is not on PATH. The installer warns when its folder is not on PATH and says how to fix it
- **`ah test run` failed on Linux before the command started.** The test slot directory was `/private/tmp/ahprobe.slots`, which exists only on macOS. It is `/tmp/ahprobe.slots` where `/private/tmp` does not exist, and `AH_SLOTS_DIR` may name either. A file's age is now read correctly with GNU `stat`
- **On Linux the login item killed the daemon it had just started.** The systemd unit now leaves the daemon running. A machine that already has the old unit gets the new one from `ahd login on`: run it once after updating
- **State backup and restore needed `cpio`,** which many Linux installs lack, and hid the error. They use `tar`, and show what failed
- **The installers did not check for git, and checked for clang and the zlib headers only after the plugin was installed.** Both now name what is missing, with the command to install it, before anything is changed
- **A stored QA result directory under `/tmp/ahprobe.*` was ignored,** and the installer's checksum helper reported success with no `shasum` or `sha256sum`

### Changed

- **A member's generated allow list has `/tmp` rows beside its `/private/tmp` rows** for removing its own probe and scratch directories

## [2.0.85] - 2026-12-02

A stop no longer reports a clean stop it could not see, and `dismiss` stops counting commits that are already merged.

### Fixed

- **A stop claimed "clean" when it could not list the processes below a job.** The job is still stopped, but its row now carries `descendants_listed: false`, the emergency stop (`ah roster stop --now`) exits 4 instead of 0, and `next` names the job's pid and says what may still be running. `dismiss` warns, and leaves that job's record open so the watch can end it, or raise the overdue alarm if something is still running
- **A stop showed an empty `session_processes` for a member whose processes it could not list.** Such a member is now listed under `session_processes_unlisted`, and the resume assessment says "not listed" instead of a count. The exit code is unchanged
- **`dismiss` counted commits already merged into the stream's base branch as unmerged.** It no longer does, and the line names each branch it compared
- **A member's display name was cleaned differently on each surface.** One rule now applies everywhere: control, escape and bidirectional-text characters removed, trimmed, cut at 60 characters

### Changed

- **`ah proc list` shows this home's `ahd` helpers** (`heal`, the UI holder, the detached start) with `kind: "helper"` and a hint saying which. They carry `--ah-home <home>` on their command line so the list can tell whose they are; it is never used to find the home. `ah proc stop` is unchanged
- **The process count in a held member's report says it includes the member's MCP servers.** See [CLI tools](docs/cli-tools.md)

## [2.0.84] - 2026-12-01

The test token level now survives a reboot, and an install is quiet again.

### Fixed

- **An install printed a `CA1014` warning for every project**, 19 lines in one install of 2.0.83. The installer's build no longer runs the code-analysis (`CA`) rules. Compiler, trim and AOT warnings still fail it, and the developer build and CI are as strict as before

### Changed

- **The test token level and run cap are recorded in the state database.** A level set with `ah test level` used to be lost at a reboot; it now stays until it is changed or reset. The files in the test pool's directory are a copy that only `ah` writes: it is made equal to the record when the daemon starts, at `ah test run` and at `ah test level`, so a file edited by hand is overwritten. A level left in those files by 2.0.83 is taken into the record once
  - The history of level and priority changes is in the database too, no longer in the pool's `journal.jsonl`. `ah test status` shows the last five
  - When the record cannot be read, `ah test level` with a change exits 1, changes nothing and says to run `ahd restart`; `ah test status` and `ah test level` with no flag still print what the pool holds and say so in one line. See [CLI tools](docs/cli-tools.md)

## [2.0.83] - 2026-12-01

A plan run can open one draft pull request per item, a member can carry a display name, and Linux and Intel macOS take another step toward being supported. Linux is still not a verified platform.

### Fixed

- **A lane lead was refused when it disbanded its own child team** unless the Orchestrator had given a green light. It no longer needs one: the safety report comes first, and a member that is working now still closes only by the call that names it. `--kill` is still refused to a lane lead
- **`stream-done` judged the wrong branch when a stream's work tree had been switched to another branch.** It now judges the branch the tree is on, says so, and records the branch it judged. It does this only when that is safe, since the verb can end in a branch delete: never the golden branch, the default branch, the stream's base, or another stream's branch
- **An approval written under two directories was used up in only one.** Using one now spends its twin
- **The deputy tally counted `ahd`'s own alarms as escalations.** They are now counted on their own (`, 2 alarms`)
- **An `adr settle` that named no decider left it empty.** It now records the caller, and never replaces one already stored
- **On Linux, the daemon could not find the SQLite library.** Every SQLite load now tries `libsqlite3.so.0`, then `libsqlite3.so`, and a missing library is one clear line, not a stack trace
- **Two skill files were over their size limit** and are trimmed. No rule in them changed

### Added

- **Stacked draft PRs for a plan run.** `--stacked-prs` (or "one draft PR per item", "stack the PRs") gives each item its own branch and its own draft PR, each into the one before it where items depend on each other. A plan run without the flag opens no PR, as before. The run says in one line when stacked PRs will get no CI until their base merges, naming the workflow files
- **Display names.** A member can carry a name like "Winston", shown beside its real name. The real name stays the address: messages, `dismiss` and every `--member` still take it. Without display names, everything works as it does today
  - Set one with `ah roster rename --member <name> "<text>"`, remove it with `--clear`, or use the **Rename** button on a member's page in the web UI or the Herdr sidebar
  - `--display-name "<text>"` on `spawn-one` and `spawn-ad-hoc` sets it at launch, and on `roster add` and `roster edit` sets the default for a roster row. Text of 1 to 60 characters with no control characters; bad text on a spawn is ignored and the output says why
  - It is drawn in the web UI, the Herdr sidebar and the Claude Code pane. The only other change, with none set, is a `display_name: null` key in the JSON of `ah roster teams --members`, `ah roster whoami` and a member's slice in the web UI
- **Herdr TUI teams in the desktop sidebar.** A team running in Herdr's terminal app is listed under **In herdr TUI** with a **TUI** badge, and clicking one of its members opens that member's page in the browser, starting the web page first if it is not running
- **Linux and Intel macOS groundwork.** File details are read through `statx` on Linux x64 and arm64, and through the `$INODE64` entry points on Intel macOS. On Linux, the daemon identifies a caller's process when it runs as the same user in the same process-id space and says why when it cannot, and process start times come from `/proc` with a per-boot anchor file (`$HOME/.claude/ah2/run/boot-anchor`). `ah roster doctor` shows a red `identity` row, and the daemon logs one line, when no start time can be worked out. The installer now checks for the SQLite library before the build. `scripts/linux-probe.sh` is a read-only probe that writes a report of what a Linux machine does. See [Troubleshooting](docs/troubleshooting.md#verified-platforms)

### Changed

- **The installer no longer stops on an unverified platform.** It warns and builds
- **SQLite is verified at install.** After the build the installer uses the binary it just built to prove the state database can be opened. If SQLite is missing, too old or not loadable, the install stops with one line saying what to install and places nothing
- **`ahd serve` does not start without a working SQLite library.** It prints that one line and exits, with or without a database file, also when the library is older than 3.24
- **The install smoke test comes up under any umask.** With umask 002 its sandbox was group-writable and the daemon rightly refused it, so the install failed

### Known issues

- **Linux and Intel macOS are not verified platforms.** The installer warns there and builds. On Linux the daemon starts and the read verbs answer; a team has not been run there yet

## [2.0.82] - 2026-12-01

Any lead can dismiss a member, a deputy on duty has the chief's rights, and the machine's test tokens can be raised, lowered and queued from the command line.

### Fixed

- **A sub-orchestrator or deputy on duty was refused when it dismissed a member that was not clean,** and a sub-orchestrator could not pass `--ignore-release` at all, so it had no way to close a member that was working. Both are open to them now
- **A held member's report said only "busy now".** It now says what the member is doing and how long since its last sign of life, and any open request, uncommitted work, unshipped commits and running processes it started
- **A deputy on duty was refused** by `ah rules`, `ah lessons`, `adr ask`, `work gate --ask`, `msg decision answer`, `ah proc list` and `stop` for its team, `roster recover`, `codex-trust`, `block-triage` and `allow`, and was denied `AskUserQuestion`, `SendUserFile`, `PushNotification` and `ExitPlanMode`. It was also missing the unread-reports line and the turn-end record
- **A relayed answer was refused** when the chief had sent the deputy the user's answer by note
- **`ah backlog health` reported a stalled loop** when its daemon was no longer running. It now says `job: "not running"`
- **The "orphaned team records" line was repeated in every state block.** A session is now told once, and again only when a new orphaned name appears
- **The installer failed with a syntax error when started with `sh` on a system where `sh` is not bash** (Ubuntu's dash). The install, uninstall and publish scripts now run themselves under bash, the messages say `bash`, and `ah doctor` starts the installer with bash
- **The installer's build took its .NET SDK from the directory it was run in,** so a `global.json` there, or a newer SDK first on `PATH`, could fail the build. It now selects the SDK from the plugin's own `native/` directory, and a new code-analysis warning from a newer SDK no longer fails it
- **On a platform that is not verified, the installer failed only after a full native build.** It now says so before the build. Supported today: macOS on Apple silicon. Linux and Intel macOS are in progress and refused by default; musl is not supported. The READMEs say the same
- **The troubleshooting page names the SDK versions that carry the fix** for the ILCompiler advisory warning, per feature band

### Changed

- **Dismiss never refuses a lead.** The user, the team's Orchestrator, a sub-orchestrator on its own lane and the deputy on duty close a member that is not clean with a note naming what was unsaved. A member that is working now is still held: the call exits 3, prints what it found and gives the exact command, with `--ignore-release <name>`, to close it in a second call. Any lead may run that command; `--kill` is still refused to a sub-orchestrator. A close says what it kept (`kept`: work tree, branch and HEAD). A dismiss is no longer bounced by the skill-load check, and a sub-orchestrator's dismiss needs no close green light (`disband` still does)
- **A deputy on duty passes every check the chief passes:** rules, lessons, decisions, `adr ask`, `work gate --ask`, `quit`, `pause`, `stop`, `disband`, `untrack`, `duty` and `lane-caps`, and the tools that reach the user from its own pane. `create`, `adopt` and `resume` are still refused to it, because each would record it as the team's owner. A deputy off duty and any other member are refused as before
- **The chief is told of each chief-level act the deputy makes** in a `DEPUTY-ACT` note (before the verb for `disband --close` and `untrack --all --commit`, which remove the team). The note does not ring; the chief's deputy tally counts them. `duty on` and `duty off` tell the deputy. A `chief@<team>` sender is proved against the team record
- **A deputy on duty can record the user's answer from the chief's note:** `msg decision answer` rests on a note from `chief@<team>` sent after the question was parked, and the result carries `relayed_chief`
- **`ah test run` has a live token level and a per-run cap.** The cap is three quarters of the level unless set. `AH_TEST_TOKENS` is now the base the level returns to; `ah test level --reset` clears both
- **A raised `max_lanes` or lane member cap tells the other live chief teams.** A lowering tells no one
- **QA in a repo with no `tests/run-set.sh` uses the repo's recorded suite** when its brief has no command, and records the commands of a passing run under the brief's set name

### Added

- **`ah test status`, `ah test level` and `ah test prio`.** `status` shows the capacity (live or base), the run cap, who holds tokens and who waits in grant order, the other live chief teams and the last five changes. `level --tokens N --run-cap N|none --why "<text>"` sets the live values; `--reset` clears them. `prio <pid> high|normal|low` moves a waiting run. The user, a chief or its deputy on duty can change them. Every change applies at once, is mailed to the other live chief teams and is written to the pool's `journal.jsonl`. The settings are cleared by a reboot
- **`ah test sets define|show|drop`** records a repo's test sets once for a repo with no `tests/run-set.sh`
- **`ah roster spawn-one --effort <E>`** launches a member at that effort this time only (`low`, `medium`, `high`, `xhigh` or `max`)
- **`ah roster checklist set --ref <request id>` and `done --ref <request id>`** act on the one item that lists that request, with no item id. Refused when no item or several list it
- **`ah proc list --all`** adds the processes under every other live session of this home, each with its owner and `stoppable: false`. Every `proc list` shows this home's `ahd` daemon, and a daemon the record does not name is marked `unrecorded-daemon` with how to find it by hand
- **Member contracts state the two-call commit form:** `git add <paths>` in one call, then `git commit -m "<message>"` in another

## [2.0.81] - 2026-12-01

Mail reaches an idle lane or deputy, a chief keeps its rights while its deputy is on duty, and a worktree approval for a lane now takes effect.

### Fixed

- **A lane lead's or deputy's start-up instructions were cut to "could not be built"** unless the `handoffs` setting was `confirm`
- **A worktree approval for a lane never matched,** so its branch switch was refused again. The lane's session is now matched to its member
- **A chief with a deputy on duty was refused** when it recorded your answer, parked a question (`decision park`, `adr ask`, `work gate --ask`), changed rules or lessons, or used `ah msg new --item`
- **`ah roster dismiss` called a lane member's commits unmerged after the lane changed branch.** They now count as merged if the lane branch, the lane's work tree or an `origin` branch has them (not `origin/ah/wip/*`)
- **After a dismissal, "left behind" listed other sessions' processes** that ran in the same work tree. It now lists only processes the dismissed member started
- **A team command carrying `--plan-token`, such as `dismiss`, was bounced** when the agent-team skill was not loaded
- **A queued checklist item with the role `deputy-chief` raised an alarm asking for a new deputy.** It no longer does

### Changed

- **An unread note wakes an idle receiver after 5 minutes.** An Orchestrator, deputy or lane lead is rung (it was 60 minutes). A member gets another session's plain note through normal delivery (it waited for the member's next turn). A chief's own box with a deputy on duty is as before
- **`ah msg fill`, with or without `--part`, marks the brief for that request as read**
- **The `report-waiting` alarm names the command that handles it,** and stays quiet once a new request for that item, or its parent, has gone out
- **The lead of an open lane is reported idle without a report only after 5 idle minutes** (it was 60 seconds). Time before its last request to its team was answered does not count
- **A chief may record an answer you gave in its own question dialog,** not only in a typed message. `--from orchestrator` on its `ah msg new` is recorded as `chief`, and the "ADRs waiting on you" line now offers `ah adr ask <id>`
- **`ah roster duty off`, and dismissing the deputy on duty, hand the deputy's open checklist items to the Orchestrator**
- **The chief's deputy tally shows what has sat unread in the deputy's box for 5 minutes or more**
- **A refused worktree switch prints the approve command filled in and says what approval was found.** `ah roster approve` writes where the member's own work tree reads it (and under `--cwd` too if that differs) and prints `dir` and `dirs`
- **An idle member that has answered its requests but still has background work open is no longer held** by `dismiss --close` or `disband --close`. It closes with a warning
- **A reviewer makes its clone only under its own temporary directory**

### Added

- **A `deputy-idle` alarm to the chief** when the deputy has been idle for 10 minutes while checklist items have waited that long on the Orchestrator
- **A chief may read, but not acknowledge, its deputy's inbox:** `ah msg inbox --address orchestrator@<team>`
- **`ah roster doctor` has an `approvals` row** listing approvals and the calls refused since the last one

## [2.0.80] - 2026-11-30

A lane whose command is refused tells its parent at once, `ah roster doctor` names the blocked `ah` call, and the commands `ah` hands a role use the full form.

### Fixed

- **A lane lead whose `ah` call was refused by a permission denial told nobody.** Its parent team is now mailed at once with a blocked event, and with a deputy chief on duty the mail reaches the deputy. An ordinary member's refusal is routed as before
- **`ah msg fill --part` on an open lane charter was refused,** so a lane could not record a block there. A part report is now accepted; a final report on an open charter is still refused
- **`ah roster stall-diagnose` failed with "no registered Orchestrator" while a deputy chief was on duty.** It now finds whoever holds the Orchestrator seat
- **A sub-orchestrator's start no longer logs a `no-lane-row` hook error** when its mailbox is registered after the launch
- **`ah roster doctor` filed a refused `cd <dir>; ah ...` under `cd`.** The block key now names the `ah` group and verb, and the row says when the call was not in the full form
- **The doctor's lifecycle-rules row warned about rules "written for" an older version even when every rule still read as it would be written today.** It is now ok in that case and warns only when a rule differs
- **The "To start a peer" line used the session's current directory for `--cwd`.** The top Orchestrator and a deputy now get the project root; a lane lead gets its own stream's work tree

### Changed

- **The commands `ah` prints for a role to run (spawn results, delivery lines, stop and report notices, refusals, alarms) and the role agent files use the full form:** the `ah` path, one command per call, with `--cwd`, and a path with a space is quoted. The text every session gets at start is unchanged

### Added

- **`ah roster permissions status`** prints one `ok` or `warn` line saying whether the installed lifecycle rules are current. `ah doctor` shows it as information

## [2.0.79] - 2026-11-30

A sub-orchestrator can start its own team members in auto mode however it writes the `ah` command, and a new `ah doctor` finds and repairs an install that is behind the plugin.

### Fixed

- **In auto permission mode, a role that wrote `cd <dir>; ah ...`, a bare `ah`, or two `ah` commands in one call had the command judged by the classifier, which refused it.** Sub-orchestrators could not spawn their members, and their lanes never started. The plugin's own hook now allows a bare `ah` call and a command made only of an optional leading `cd` and `ah` calls, each optionally piped into `head`, `tail`, `wc` or `grep`. Anything else chained is judged as before
- **The sub-orchestrator's prompt and the lines `ah` prints for spawning, streams and mail delivery now give the full form:** the absolute `ah` path, one command per call, with `--cwd`. They used to show a bare `ah`
- **After `claude plugin update`, `ah`, the built `ahd` and the Herdr mod could stay on the old version with nothing saying so.** `ah where` now reports the newest installed plugin version and whether `ah` is behind it, and `ah herdr install` says so when it is

### Added

- **`ah doctor` checks every layer of an install against the newest installed plugin** (the `ah` link, the built binaries, the running daemon, the Herdr mod, live sessions) and prints the command that fixes each one that is behind. `ah doctor --fix` repairs what it can; it restarts the daemon only with `--restart-daemon`. It has not yet been run against a real stale install

## [2.0.78] - 2026-11-30

Starting a member in the Herdr terminal app no longer fails on the pane it has just opened.

### Fixed

- **In the Herdr terminal app, `ah roster spawn-one` and `spawn-ad-hoc` no longer fail with "pane is busy" on a pane they have just opened.** The check that the pane runs only its shell was read once, while the shell could still be starting. It is now read again for up to 5 seconds before the launch gives up. A pane that really runs something else is refused as before

## [2.0.77] - 2026-11-29

The Wrangl pane in Herdr nests the team under a deputy chief on duty, and the tour video on the documentation site is a new 58-second cut with footage of a real run.

### Changed

- **While a deputy chief is on duty, the Wrangl pane in Herdr nests the team under the deputy.** Its row follows the chief's and holds the members and the lanes; the chief keeps only its own subagents and jobs. The Graph already showed the deputy's members in the deputy's band. Off duty, the pane is as before.
- **The tour video on the documentation site's landing page, linked from the README, now shows a real run.** After the roles, one request and the pipeline, it follows a team building a small app in Herdr and the web page: a question answered in Q&A, briefs going out, lanes working in parallel, a review that asks for changes, a deputy chief on duty, and the shipped app. It replaces the mocked views of the 43-second cut.

## [2.0.76] - 2026-11-29

A housekeeper agent cleans up leftover files, a deputy chief on duty works as the chief does and briefs it in batches, and a review verdict reaches the Orchestrator on its own.

### Added

- A `housekeeper` agent is in charge of cleanup. The daemon only plans: it writes what is removable and the Orchestrator gets one "housekeeping due" line, as it does for a backlog groom, and dispatches the housekeeper. The housekeeper checks the plan against its safeguards, removes only through `ah roster scratch-sweep` and `scripts/branch-sweep.sh`, and reports what it removed and kept. It parks a case for you instead of deleting when a safeguard fails, when a delete would be large (more than 20 items and more than half), or when it cannot prove something unused.
- Cleanup comes due when a stream is done, a stream member is dismissed, a release ships, a team retires, or free space is low (under 10 percent or 20 GB), and at least every 12 hours.
- `ah roster scratch-sweep` finds orphaned member scratch that no team record names. A member's scratch is kept unless that member is proven dead, across every known team home, and the sweep does nothing when it cannot read the records. Orphans are removed only by `--commit --orphans`; the daemon never removes them.
- A deputy chief on duty sends the chief briefs in batches, as quiet notes: what happened, what it decided, what waits on you and what the chief should tell you. Only a dangerous question, a team that cannot go on or an emergency stop interrupts the chief. The chief's duty tally counts briefs.

### Changed

- A deputy chief on duty is like the chief Orchestrator and stays subordinate to it. It may merge, tag, push, ship and run a pipeline, gets the Orchestrator's rules, is not held to the member-only work-tree rules, and can park a question with `ah msg decision park`. Tools that talk to you stay with the chief. Off duty it is an ordinary member.
- `ah roster dismiss` and `disband` stop processes left running in a member's temp folder, remove the folder, and report the cleanup. A cleanup that fails never stops the dismiss.

### Fixed

- A Reviewer's verdict on a review an Implementor opened is delivered to the Orchestrator as a report. Before, it arrived only if the Implementor forwarded it. The Implementor's copy now points at the verdict.

## [2.0.75] - 2026-11-29

The Graph shows a deputy on duty, and a deputy on duty may merge and tag.

### Changed

- In the Graph's Flow view, while a deputy is on duty the chief Orchestrator is alone in the top band. The deputy has its own band below it, with a full card, its own subagents and jobs, and the team's members. Lanes follow. Off duty, the view is as before.
- A deputy chief on duty may merge a member's branch, fast-forward the default branch and create a tag, as the chief does. It still never pushes. Off duty it merges and tags nothing. When a brief contradicts its role, it says so before acting.

### Fixed

- In the Graph's Map view, the lines at the Orchestrator move to the deputy while it is on duty. Before, only the Flow view moved them.

## [2.0.74] - 2026-11-29

Fixes from a recorded demo run: deputy duty, lanes, false alarms, and several command rough edges.

### Fixed

- The chief can send its deputy a brief before or after `ah roster duty on`. Before, a send after `duty on` was refused as from a removed member.
- A deputy chief no longer gets the sub-orchestrator start block, is no longer told to dismiss itself, and no longer sees its own report as an item it owes.
- A deputy on duty can run `stream-open`, `stream-status` and `stream-done` for its team.
- While a deputy is on duty, the Orchestrator's row opens the chief's own pane, and the daemon now serves the team's duty block, so the Graph can show who holds the team.
- Mail addressed to the chief's session keeps its hold when a deputy goes on duty. Before, it could be reported as failed during the handover.
- `member-blocked` is not raised for a member whose screen could not be read while it is working, and that member no longer shows as blocked. An alarm from an unread screen never says to tell the member to stop.
- The daemon finds the plugin through `CLAUDE_CONFIG_DIR`, so alarm hints name the running install.
- `queue-stall-unstaffed` skips items in `_run` that have no role. `report-waiting` is not sent for a report already read.
- Lanes: `create --parent` for a child team the spawn already made exits 0 and changes nothing, and the guide no longer asks for it. A lane lead can dismiss a member whose work is on the lane branch. `stream-report --state done` closes the lane's automatic checklist items. A lane charter's mail says to run `stream-report --state done` before the reply.
- `ah msg decision add` with a positional argument, or with a terminal as input, exits with its usage line. A home trusted with `ahd home trust` can record decisions. Outside a pipeline run, `--input` accepts a file under `$TMPDIR`.
- The Reviewer-intent notice from `ah msg new` is worded as a warning. The `--todo` length message says where longer text goes.

### Changed

- QA can test a commit its repository is not on: it makes a throwaway detached work tree under its `$TMPDIR` and removes it before it reports. A brief step with no command blocks only that step.

## [2.0.73] - 2026-11-28

A session that holds your admin grant can take a held team over with `resume`.

### Changed

- `ah roster resume` still refuses to take a team from an Orchestrator that is alive or cannot be proven gone. When the session running it holds the user's admin grant (`ah admin grant <pid>`, run by the user in a plain terminal), it now takes the team over, with no `--force`, and says so on stderr. Both refusal messages name the grant as the way through. `adopt` is unchanged.

## [2.0.72] - 2026-11-28

The memory adapter gets the inputs ahd states for it, and `resume` tells a reused process ID apart west of UTC.

### Fixed

- ahd's runner removed the three inputs the memory forward states for its adapter (`AH_MEMORY_REPO`, `AH_MEMORY_TEAM`, `AH_MEMORY_CACHE_DIR`) along with the identity variables it is meant to remove. The adapter therefore stored ledger facts under the repo name `repo`, and could not cache the Engram export header, so every run paid a full export. The three names now reach the adapter; identity variables are still removed. New ledger facts are stored under the real repo name; facts already stored under `repo` stay where they are.
- `ah-memory-engram` writes its header cache right after the export, not only after a successful import, so a run that is cut short still keeps the header.
- `ah roster resume` (and ahd's liveness checks) no longer answer "cannot be proven gone (its recorded start time cannot be compared with the process's)" for a process ID that was reused within a few hours in a time zone west of UTC. A start time later than the recorded one under either reading now proves the old process gone.

## [2.0.71] - 2026-11-28

A reviewer's test clone is no longer refused, and a slow memory adapter can no longer stall the ledger's forward.

### Fixed

- A review's test runner was refused the switch in its own scratch clone ("switching this member's tree or branch is the Orchestrator's call") whenever the clone came from a stream's work tree, because the path `.claude/worktrees/` in the clone's config was read as a worktree setting. The check now reads config keys and section names only, never values, and follows several section headers on one line.
- Memory forward: the adapter's timeout is 15 s (was 5 s, close to a healthy run's cost under load). After a timeout the ledger's next batch is at most half as many rows, until the ledger is caught up, so one slow batch cannot stop the forward for good.
- Under **Motion: Reduced**, a Fit pressed while a zoom is still waiting for the redraw replaces that zoom and lands centred.

### Changed

- The review runs guide says each clone step is its own command with the path written out.

## [2.0.70] - 2026-11-28

Zooming the herdr Graph under Reduced motion keeps the point under the cursor in place.

### Fixed

- Under **Motion: Reduced**, a fast burst of wheel ticks no longer makes the Graph's zoom drift away from the cursor. A tick or a Fit that arrives before the Graph has redrawn is kept and applied after the redraw, so a burst ends at the same zoom as the same ticks spaced out, in both Flow and Map.
- A zoom made right after switching between Flow and Map no longer rescales from the other view's drawing.

### Notes

- When more reports are in flight than the Map can mark, it keeps the team's own reports first, then its lanes'. The code now states this rule.

## [2.0.69] - 2026-11-27

The herdr Graph gains a motion setting and report-back marks on the Map, and a quit no longer sits out its window after a stop.

### Added

- Wrangl setting **Motion: Full | Reduced** (default Full) in the herdr mod. Reduced stills the Flow and tree dots and the spinners, places settles at once, and makes zoom jump instead of ease. herdr gives a mod no system motion signal, so this is a setting (adr-48).
- The herdr Graph's Map view draws a hollow report-back mark for each report in flight, and an exchange that crosses between a lane and its parent is drawn once, in the parent's square at the lane lead.
- `herdr-desktop/preview/capture.mjs` writes PNG captures of the Graph preview (Map and Flow, dark and light) from fixture data in headless Chrome. `DEVELOPING.md` says how to run it.

### Changed

- `ah roster quit`: a stop that lands during the wind-down ends the quit's wait at once. The stop still wins and the quit still exits non-zero with `team_stopped`; it no longer waits out the rest of `--wait`.

### Notes

- A top-team Flow line blocked at every port height keeps its four-bend route: four is the fewest possible there, and the code now says so.

## [2.0.68] - 2026-11-26

Installing a role pack is now the whole trust decision. This release finishes the change 2.0.67 began.

### Removed

- `ah roster role trust`, `ah roster role set --from`, `--pin` and `--slot`. Each answers with a pointer: give a roster its packs with `ah roster init --pack` or `ah roster roster pack <name> --add`.
- The pin as a gate, the stored trusted copy, the `pack-changed` and `pack-untrusted-here` states, the design-slot opt-in, and the trust refusal on a roster kit import.

### Changed

- ah's checks on a pack's agent file (frontmatter, tools list, an MCP server grant, the class contract) are warnings in `role list` and `pack show`. A pack role is unavailable only when the pack is missing, structurally invalid, or installed twice with differences.
- A pack manifest may name a role after a built-in, such as `reviewer` or `architect`. Under a roster that names the pack, that role replaces the built-in's agent; the user's model and dispatch settings stay. `orchestrator` stays reserved.
- A pack update is reported, not blocked: `role list` shows `updated`, doctor shows a `pack-updated` row, and the team's Orchestrator gets one mail.
- `role set` and `role remove` work on a role a roster's pack supplies: they write or remove a row holding only the user's own fields, at the level that row already lives.
- A role adopted before 2.0.67 still resolves; its pin is ignored. If its pack is no longer installed it is excluded as `pack-missing`.

### Docs

- The role pack sections of `custom-roles.md`, `rosters.md`, `cli-tools.md` and `troubleshooting.md` are rewritten for packs on rosters.

## [2.0.67] - 2026-11-26

### Added

- A named roster names its role packs: `ah roster init --pack <plugin>@<marketplace>`, and `ah roster roster pack <name> --add/--remove` to change them later. The roles of a roster's packs are available to teams built from that roster with no adopt step and no pin. `roster list`, `roster show` and `role list --roster <name>` show them; a roster kit and `roster copy` carry them.

### Changed

- A pack role spawns in any slot its class allows, in a pipeline run too. The spawn refusals for pack roles are gone (the design and review slot limit, and the refusal for a member with auto mode unset or in bypass mode), and the pipeline skill no longer halts on a pack reviewer or architect or keeps gate slots first-party.
- A roster kit naming a pack that is not installed imports with an info line instead of being refused.

### Notes

- This is the first part of a larger change: installing a role pack is the trust decision. The `role set --from`, `role trust` and `--slot` commands still work in this release and go in a later one.

## [2.0.66] - 2026-11-26

### Added

- The evidence route `GET /ui/v1/evidence/<msg>/e<k>` serves a single byte range (206, 416, `Accept-Ranges: bytes`), so video evidence can play inline in Safari.

### Changed

- An on-duty deputy's pane lists only its duty team and that team's lanes, not every team of its chief's owner group, and the owner sessions cap can no longer cut the deputy out.
- An exchange addressed to `chief@<team>` is filed on the team owner's card. Before, it was on no card.

## [2.0.65] - 2026-11-26

### Changed

- For a member that has not registered, `ah msg send` and the `member-unconfirmed` mail no longer ask for a SendMessage of the brief pointer, which the send gate refused. The send line says the entry is queued and that ah delivers it when the member registers or by its fallback; if ah asks for a relay, that printed relay is the one to send.
- A checkpoint lists a member for resume only when both the record and its snapshot have it, in `ah roster recover` and in the stall host alike.

### Fixed

- A failed clear of an empty implicit team is logged instead of swallowed.
- A local-only clean close is decided by the kind of its unshipped finding, not by a message prefix.
- An owed-relay reminder is cleared by a sibling entry only when both carry a creation time.

## [2.0.64] - 2026-11-26

### Changed

- A relay sent exactly as `ah msg send` or the reminder printed it is answered "already delivered; nothing to send" when the entry was delivered meanwhile, instead of a NOT DONE refusal. The owed-relay reminder clears once a newer entry of the same kind from the same sender for the same request was delivered, and a repeat send after ah took the delivery over asks for no SendMessage.
- `ah roster doctor` shows the off row with `AH_DAEMON=off` even when a daemon is still running, and reads the daemon's health once per run.
- A stream-open that fails names every undo step it could not finish, still reports the original error, and removes the deleted branch's tracking config.

### Fixed

- `tests/run-set.sh`: a rerun's outer timeout covers the kill grace and the settle time, so the inner TIMEOUT is recorded first.
- Tests that failed only under full-run load: two `Ah.Cli` tests, the drain-grace health test and `test-ahd-team-hold` F4 now wait on the state they assert.

## [2.0.63] - 2026-11-26

### Added

- A trusted pack role can fill a design slot in a pipeline run. Pass `--slot design` to `ah roster role set --from` or `ah roster role trust`; the dry run says what the opt-in gives up. Review slots and gate sign-off stay first-party, and `role remove` or a re-trust without the flag drops the opt-in.
- A reviewer that got work over a hand-off link files its verdict with `ah msg fill --id <id> --from <role> --review`. The Orchestrator gets one report naming the verdict, and `ah msg show <id> review` prints it.
- `tests/run-set.sh` takes a `list` set with `--tests <name>,...` for a targeted retest of named shell suites, with its own stored result.

### Changed

- A member's later task from the Orchestrator gets its hand-off link the same way its first task did, instead of `link_off_task`.
- A member whose start hook was skipped registers on its next hook. The `member-unconfirmed` mail and the "no single registered receiver" line now say to SendMessage the member its brief pointer.
- Six places that read `~/.claude` by fixed path now honour `CLAUDE_CONFIG_DIR`.

### Fixed

- A launch no longer types its environment line into a TUI pane where something other than the shell is running.
- `test-ahd-team-hold` F4 no longer races the quit's own registration under load.

## [2.0.62] - 2026-11-26

### Added

- **A pack agent can be granted one MCP server's tools.** An agent in a role pack may list `mcp__<server>__*` in
  `tools`. Only implement and legwork class agents may; every other class is refused. `role trust`, `role set --from`,
  `pack show` and the roster kit preview print each grant first, flagged as not pinned, with where the server comes
  from. Named MCP tools are grouped into one line per server.
- **`ah roster doctor` reports a daemon that is not running.** With no daemon it adds a `daemon` row that says so,
  or `off (AH_DAEMON=off)` when the daemon was turned off.

### Changed

- **The daemon keeps its socket for 2 seconds after a drain.** After it accepts a drain it answers every request
  `503` for at least 2 seconds before it closes its socket, so the request right after a drain is answered, not
  refused. A hook that replaces an older daemon sends `no_grace` and is not delayed. Other shutdowns are unchanged.
- **`ah roster doctor` never starts a daemon.** Its reads no longer launch one when none is running.
- **A failed `stream-open` leaves nothing behind.** When the stream cannot be recorded, the work tree, branch and
  tab that the call created are removed. Anything that could not be removed is named in the error. A work tree with
  changes is never force-removed.

### Fixed

- **`member-down` no longer says a member died before its last activity.** "dead since" is the later of the first
  dead sighting and the member's last recorded activity.
- **An approval is not applied to another session in a reused pane.** A team row is taken for the caller's pane only
  when it has no session id, has the caller's, or belongs to the same process.
- **A daemon relaunch no longer records its own Claude login on a member.** A value taken from a caller that is not
  the team's lead is used for that launch and not recorded.
- `test-team-history` waits for the history row before it reads it.

## [2.0.61] - 2026-11-25

### Changed

- **Alarms hold while a member's job is still running.** `check-in-due` and `peer-silent` are held while the member
  has an open job whose process is alive, for up to 120 minutes. `idle-without-report` is not raised while the member
  waits on background work, holds or waits for the test slot, or has a live job. `job-overdue` for a job whose process
  is still alive fires at twice its eta plus the margin, and its text names the pid. Each alarm still fires once when
  its hold ends.
- **`ah roster status` says when a permission block was not seen on screen.** A peer blocked on permission carries
  `blocked_confirmed`: `true` once the watcher read the prompt on its screen, `false` when no screen read exists
  (a tmux member, or the first seconds of a block). The member still reads `blocked`.

### Fixed

- **An old screen read no longer clears a new permission block.** A screen mark older than the current block is
  ignored, and a second permission prompt on a member already marked blocked restamps the block and drops old marks.
- A removed member's mail that is dropped after 5 retries is logged once.
- `ah roster disband` finishes its teardown, with a warning, when the store fails while releasing a work tree.
- No `member-remove-failed` row is written when a removal worked and only the re-read after it failed.
- Tests: `run-set` reads the rerun limit from the clone under test and gives a rerun 30 s more than its inner limit;
  three `test-with-slot` checks wait on the state they assert instead of on elapsed time.

## [2.0.60] - 2026-11-25

### Fixed

- **`ah roster status` no longer calls a working member blocked on permission.** A permission notice that auto mode
  or an allow rule resolved left the member reading `blocked`, `blocked_by: permission` until its tool call ended.
  Roster status now follows the web UI: once the watcher has read the member's screen and found no prompt on it, the
  member reads `working`. A member whose screen cannot be read still reads blocked.
- **A commit in another repository no longer creates `.claude/ah2` there.** After `git -C <other repo> commit` the
  commit log created a hierarchy directory in that repository, which changed a role pack's tree and so its trust pin.
  The commit log now does nothing for a repository that has no hierarchy directory.
- **Smaller fixes from the 2.0.59 reviews.** Any failure sending event mail is logged; a relay whose delivery record
  cannot be read is bounced as before; retries of an unsent removal mail stop after five; a pane close that fails
  after the capture was journaled leaves a `member-remove-failed` row; `ah roster dismiss` still stops the member's
  jobs when releasing its work tree fails, and `dismiss --many` then goes on to the next member.

### Tests

- `test-roster-team-home` is split in two (it sat at its 300 s limit), an isolated rerun gets the suite's own time
  limit, and the team-hold wind-down check waits on the state it asserts.

## [2.0.59] - 2026-11-25

### Changed

- **A member proven dead is removed.** When ahd proves a member's process gone it now removes the member, closes its
  pane and abandons the briefs sent to it, handing their checklist items back to the Orchestrator. The `member-down`
  mail says so (`removed: true`) and carries what was in flight: branch, work tree, head, uncommitted files, commits
  ahead and open requests, with the command that puts a new member in that work tree. The work tree is never deleted
  or cleaned. A held team, a lane lead, the deputy on duty and a member whose pane could not be closed are left in
  place, and the mail goes out as before.

### Fixed

- **A spawned member that never checks in raises an alarm.** The `member-unconfirmed` mail was never delivered: its
  id held characters the mailbox refuses, and the failed send was dropped. Ids of event mail are now mapped to the
  mailbox's character set, which also delivers `parent-action`, `member-launched-bare`, member pause and
  `lane-question-parked` mail for the first time. A send that is still refused goes to the hook-error log. The alarm
  now waits 60 seconds after the spawn, and names the pane and `ah roster checkin`.
- **A brief ah could not deliver can be relayed.** An entry the delivery ladder gave up on reads `delivery-failed`
  instead of `pending`, and a SendMessage relay of it is no longer refused.
- **The daemon says why a tick or job was skipped.** A job that is skipped because its previous run has not finished,
  a ladder pass that overlaps the last one, and a daemon that is no longer the owner of `run/ahd.json` each log the
  reason once. The ladder-daemon test's intermittent failure was a race in the test and is fixed there.

## [2.0.58] - 2026-11-24

### Fixed

- **A long task on an active Graph card is cut at its end.** Active cards' head and work rows now take the card's
  full width in herdr, as idle rows did in 2.0.57: the tag sits at the right edge and the full text is in the tooltip.
- **The member-down alarm names commands that work.** It suggested `spawn-one --resume`, a flag that does not exist.
  It now offers `ah roster resume --checkpoint --relaunch <member>` (ask the user first; only when the checkpoint
  lists the member) and a fresh `ah roster spawn-one <role>` on the member's stream. Ambiguous or contested rows
  get no command.
- **A spawn steps past a member the daemon reported down.** `spawn-one` and `spawn-ad-hoc` into a dead member's
  stream no longer need `--replace-live` when ahd reported that member down for its current session after its last
  sign of life. The output lists who was stepped past (`superseded`), and a refusal says why liveness could not be
  checked. A member reported down before this upgrade still needs `--replace-live` once.
- **A worktree approval lets the refused call through.** A member whose team row had no session stamp could never
  use an approval. `ah roster approve` and the refusal now say what one approval covers. A QA member checking out a
  commit in its own run-set clone is no longer refused.
- **A daemon is running again after an install.** When a newer client replaced an older daemon and its time ran
  out, no daemon was left. The client whose replace failed now starts one, and so does a client that finds a
  daemon lost (its record names a process that is gone). A daemon that exited in an orderly way, such as after
  `ahd stop`, stays stopped. `ahd start` checks that the pid is a live daemon for the home. Status and other
  diagnostic reads never start a daemon.

### Added

- **`local-only` rule.** In a run whose rules carry a `local-only` row, `ah roster stream-done` closes a finished
  stream with unshipped commits (nothing is archived) and `dismiss` reports them as a note.

## [2.0.57] - 2026-11-24

### Fixed

- **Idle member cards on the herdr Graph keep their text.** A card that went idle shrank to a one-line row narrower
  than its content, so the member name lost its start and the trailing value was cut. The idle row now takes the
  card's full width: the task text gives way first, and a long name is cut at its end and shown in full in the
  tooltip.
- **A Deputy Chief can be spawned.** `ah roster spawn-ad-hoc deputy-chief` was routed down the Sub-Orchestrator
  lane path and could not launch. It now starts as an ordinary top-team member, ready for `ah roster duty on`.

## [2.0.56] - 2026-11-23

### Fixed

- **A member also takes its Orchestrator's Claude login.** 2.0.55 carried only `CLAUDE_CONFIG_DIR`. A session
  started with a different stored login (`CLAUDE_SECURESTORAGE_CONFIG_DIR`) and the default config directory
  still got members on the default login. Both variables are now carried on every member launch, each set or
  explicitly unset to match the spawner, recorded on the team and member, and compared by `ah roster doctor`.

## [2.0.55] - 2026-11-23

### Fixed

- **A member starts in the same Claude environment as the Orchestrator that spawned it.** An Orchestrator
  started with an alternative `CLAUDE_CONFIG_DIR` used to get a team in the default one, because each terminal
  transport typed `claude` into a shell with the terminal server's environment. The value is now carried on every
  member launch (and explicitly unset when the spawner has none), recorded on the team and on each member so a
  resume keeps it, and shown by `ah roster doctor` when a live member's differs from its lead's. In the older
  herdr terminal UI the value is set by a line typed into the pane, which needs a POSIX-style shell.

## [2.0.54] - 2026-11-23

### Changed

- **A review-class member can write in its own scratch directory.** The built-in reviewer and every custom
  review role may now use Write and Edit inside their own `$TMPDIR` (the member's tmp under the `ah` home, outside
  every checkout) with nothing declared. Files in the work tree are still bounced unless the role has declared
  write folders. Another member's scratch directory, and a link in scratch that points into a checkout, are
  bounced.

## [2.0.53] - 2026-11-23

### Changed

- **Every review-class role is kept from editing files, not only the role named `reviewer`.** A custom role of
  class `review` now gets the same rule: its Write and Edit calls are bounced. A custom review role may declare
  the folders it may write, for test scripts for example: `ah roster role set <role> --writes tests/automation/**`.
  The folders apply only inside the member's own work tree. The built-in reviewer still writes nothing. The rule
  covers the Write and Edit tools; it is not a sandbox, and a shell command can still write a file.
- **A roster kit can carry an agent file with no `tools:` list.** The import preview flags each one as
  inheriting every tool, MCP servers included, and the pin approves it. Roles made with `--scaffold` can
  therefore be shared. Agent files with hooks, MCP server settings or a permission mode are still refused, and
  role packs are unchanged.

## [2.0.52] - 2026-11-23

### Added

- **A spend counter and cap.** `ah spend add <count> <unit> --what <text>` records what a member reports having
  spent, against the work item in hand; `ah spend show` sums it. `ah rules cap` (the user or the Orchestrator)
  sets a cap for a team's run or for a project or goal. Crossing a cap parks one question for the user. It never
  stops a call, and the counter measures nothing by itself.
- **Roster kits.** `ah roster kit export` writes one file with a roster, its role definitions and agent files.
  `ah roster kit import --dry-run` lists everything an import would write, and `--pin` commits it only when that
  listing is clean. An import never writes a permission rule, a hook, a setting or a setup command, and runs
  nothing. An agent file with no `tools:` list is refused.
- **The web UI shows a gate's needs** on the item log (filled or not, a reviewed need's verdict, the asked line)
  **and an item's attachments** on its Needs-you card.

## [2.0.51] - 2026-11-23

### Added

- **Named exclusive resources.** `ah roster resource claim|release|list` lets members take turns on one live
  thing only one session can use (an editor, a device). A hold ends when its holder's process is gone. Holds and
  waits show in `ah roster status --plain` and on the web Overview. It is cooperative: nothing stops a member
  that never claims.
- **Milestone gates.** A work item of kind `gate` lists the artifacts a phase needs (`ah work gate --need`,
  `ah work attach --as`); a need marked `--review` is met only by a report whose verdict passes.
  `ah work gate --ask` parks one Pass or Not yet question for the user. Starting work past an open gate prints
  and logs a warning. A gate never holds or refuses work.
- **Evidence on a report.** `ah msg fill --evidence <path>` (repeatable) stores files with the report, read-only
  and outside every checkout: at most 20 files, 20 MiB each, 50 MiB per report. The web UI shows images, audio,
  video and text inline; SVG and HTML are never drawn.
- **A lane lead can park a pick.** A Sub-Orchestrator may put a question for the user on one of its own lane's
  items with the waiting-user state. The top Orchestrator is told when it is parked and when it is answered.

## [2.0.50] - 2026-11-23

### Added

- **Role parameters.** A role can declare the values it needs with `ah roster role set <role> --params a,b`
  (built-in roles too). `ah roster create --param <name>=<value>` sets them when a team is created from a roster,
  and the plan lists any that are `NOT SET`; `ah roster param set|unset|list` changes them later. A member's
  session start and each brief to that role carry the values. A missing value never stops a spawn: the spawn
  output, the context and the brief say it is not set.
- **A stream setup command.** `stream_setup` in your own per-repo config file runs once when
  `ah roster stream-open` creates a work tree (an import cache, a package restore), with a timeout, and its result
  is in the output. A failure leaves the stream open and is reported. A value in a checked-in or global file is
  ignored with a warning. See `docs/cli-tools.md`.
- **`ah roster teams` shows `live_sessions`**: live members and harness processes on the machine.

### Changed

- **The session budget covers the whole team tree.** Lane members count toward the budget of the team that owns
  it, each session once; a Sub-Orchestrator counts once, as its parent team's member. A team with no lanes
  counts as before. The stall alarm names a lane team whose record could not be read.

### Fixed

- **`ah roster` usage lists `create --param` and the plain `role set` form.**

## [2.0.49] - 2026-11-23

### Added

- **`/wrangl:admin [on|off|show]`** gives the session you type it in an admin grant, so a grant no longer needs a
  plain terminal. It works for a prompt you type yourself, also through Remote Control. A nested or headless
  session started by a command gets nothing. `ah admin show` prints how a grant arrived (`via`). An agent on the
  same machine that forges terminal input or a process identity can still obtain a grant; that is left to the
  auto-mode classifier. See `docs/cli-tools.md`.
- **A lessons journal.** `ah lessons propose|list|promote|retire` keeps short lessons by role, team, repo or
  global scope. Lessons that match a brief's role and files ride on the brief's footer, at most 3 or 1,000
  characters. A team-scope lesson is delivered only once promoted. `--until <item>` retires a lesson when that
  work item is done. `ah roster disband --plan` asks for a retro.
- **Rules of engagement at two more levels.** `ah rules add --global` and `--roster <name>` add a rule for every
  repo, or for every team built from a named roster. Precedence is global, roster, repo, team, project, goal.

### Fixed

- **A team with many streams can open another.** The team record's write was limited to 64 KiB; at about 128
  streams `ah roster stream-open` and `stream-done` failed with `body is ... bytes; the limit is 65536`. That
  write now takes 4 MiB, and a too-large reply names its route. Restart the daemon to get the fix.

## [2.0.48] - 2026-11-23

### Added

- **A background job can be marked long-running.** `ah roster job start --eta server` and
  `ah roster job extend <id> --eta server` mark a job that is meant to run until it is stopped, such as a preview
  server. It raises no overdue alarm while its process is alive, and ends like any job when the process dies.
- **`ah roster checklist add-plan --file <path>`** adds a whole plan to the checklist in one call: one item per
  heading, or per top-level bullet when the file has no headings, each with its text as the description, in file
  order. `--sequential` makes each item wait on the one before. Running it again on the same file adds nothing.
- **`ah qa withdraw <id>`** closes a queued QA entry that nobody has claimed, whatever the machine load. The
  stall alarm stops for it. A claimed entry is not withdrawn: release or finish it.

### Fixed

- **An explicit `--eta` on `ah roster job start` is applied when the job already exists.** A job a hook had
  already recorded used to keep its old estimate and drop the flag.

## [2.0.47] - 2026-11-22

### Changed

- **A member blocked on a question stays blocked while it also owns an overdue job.** It used to be relabelled as
  waiting on its job and dropped from the blocked count. A member that is only waiting on its own job is not
  blocked in any view: the Graph now draws it as live, as the summary and the sidebar already counted it.

### Fixed

- **A member spawned into a reopened stream starts in the stream's work tree.** A stream opened again after it was
  done got a new tab in the main checkout, and the member launched there.
- **A tmux spawn into a team with no recorded transport records it.** `ah roster dismiss --close` and
  `disband --close` used to fail for such a team with `transport "" has no addressable pane to close`.
- **The site's egg bundle check sees a hand-edited bundle or a three.js or esbuild version change.**

### Docs

- The herdr desktop README describes the team Desk, its Sitrep tab and the row icon; `cli-tools.md` says
  `ah roster` takes `--flag=value`.

## [2.0.46] - 2026-11-22

### Added

- **A Desk for each team in herdr desktop.** The icon on a team's row in the Wrangl pane opens that team's own
  Desk window, pinned to the team and its lanes: Sitrep, Q&A, Board, Feed and Graph show only that team, and their
  team pickers are hidden. Several team Desks can be open at once. The side column and the all-teams Desk are
  unchanged. Run `ah herdr install` to get the changed mod.
- **Sitrep is a tab of the team Desk.** It replaces the separate sitrep window, and "Answer in Q&A" switches the
  same window to its Q&A tab.
- **`ah roster` accepts `--flag=value`.** A flag word that arrives glued together, as `--team pantry --cwd /p` does
  from an unsplit zsh variable, is split as a shell would have split it.

### Changed

- **The team row's "Sitrep" pill is an icon.** It opens the team's Desk on its Sitrep tab.
- **A Sub-Orchestrator shows once in the Wrangl pane.** The lane's lead row carries the member's name and what the
  parent's row showed; the parent team no longer lists it a second time, and the status bar, the Desk totals and
  the Feed's Now strip count it once.
- **An empty team named after the repo steps aside.** A session that works under a team name it chose no longer
  also owns the empty team its start created: that team is hidden, and its record is cleared when it has no
  members, streams, open exchanges or unfinished checklist rows.

### Fixed

- **`ah roster quit` reaches members of a lane team.** Mail to a member of a child team is sent from the parent
  team's address when the sender has none in the child team; it used to fail with `ambiguous_address`.
- **A lane of idle members is no taller than its cards in the herdr Graph.** A lane grows for a work title only
  when one of its own members shows one, and a card below zoom 0.65 has no empty title line.
- **The team-hold test no longer fails on a loaded machine.** It checks what the stop did, not how long it took.

## [2.0.45] - 2026-11-22

### Added

- **The Graph shows what each agent is working on.** In Flow, in herdr desktop and the web UI, an active
  member's card shows the title of its open request on its own line, or the title of the plan item it holds.
  A long title is cut with an ellipsis and stays whole in the hover text; a card with no title keeps its height.
  In the herdr Map the closest zoom tier shows the same title. Run `ah herdr install` to get the changed mod.

### Fixed

- **Not needed is disabled on a terminal-only question card in herdr.** It used to stay enabled and answer
  "Could not send: nothing picked".
- **A crashed build's stamp no longer holds back herdr's update notice.** A `started` stamp older than the
  rebuild watch window counts as no build in progress.
- **`ah roster stream-open` counts how far an adopted branch is behind when only the remote base exists.**
- **A pipeline run anchor no longer raises the not-sent alarm.** Any other unsent request still does.
- **The unreviewed-done alarm finds a review anywhere in the request's chain**, not only directly under the
  request that reported done. A review older than the follow-up brief does not count for it.

## [2.0.44] - 2026-11-22

### Added

- **An ADR can be settled from Needs-you.** `ah adr ask <id>` parks an Accept or Reject question for a proposed
  ADR. Choosing an option in the UI settles the ADR as decided by the user, recorded as `ui-answer`, and the
  Orchestrator is told. A typed answer, a dismissal, or an answer given from the terminal settles nothing.
- **`ahd heal` can stop a daemon that holds the life lock but left no record.** The daemon that wins the lock now
  writes `run/ahd.life.json` naming itself. A heal the user runs stops that process only when its pid, start time
  and command line still match, it is at least five minutes old, and it fails the health probes. A heal an agent
  runs, and the automatic triggers, still only report. A daemon started before this version has no such file,
  so heal only reports for it until it has been restarted once.

### Changed

- **A failing user-alarm command is retried every five minutes, not every sweep.** While an alarm is undelivered,
  a command that ran and failed waits `min(10 x period, repeat)` before it runs again. No command set, or a
  start that throws, is still retried on the next sweep.

### Fixed

- **The first prompt's wait for session-start text loses two latent cases.** A host that passes no abort signal no
  longer breaks every later prompt, and a second session start before the first prompt no longer drops the first
  run's text.

### Tests

- A test fails when a herdr mod file uses a name another mod file exports without importing it, the gap behind
  the dead Wrangl pane of 2.0.39 to 2.0.41.
- The directive size test no longer depends on the checkout path, and the test slot arrival-order test waits
  for each run to queue instead of sleeping.

## [2.0.43] - 2026-11-22

### Fixed

- **The herdr Graph's zoom stops where the drawing stops.** Zoom now reads 100% at Fit and has no dead steps
  below it; before, Fit read 25% and several steps did nothing.
- **A drag in the herdr Graph ends cleanly at the edges.** A held drag whose stage missed a render is ended
  instead of sticking to the pointer.

Run `ah herdr install` after updating to get the changed mod.

## [2.0.42] - 2026-11-22

### Fixed

- **The Wrangl pane in herdr loads again.** Since 2.0.39 the pane showed "ah is not defined" and "Retrying" in
  place of the team: the pane's main file used the `ah` runner without importing it. The import is back. Run
  `ah herdr install` after updating to get the fixed mod.

## [2.0.41] - 2026-11-22

### Fixed

- **A new session's first prompt carries its session-start text.** A prompt that arrived while the session-start
  hooks were still running went through without their output, so a member briefed seconds after it was spawned
  could miss the rules of engagement and the `ah CLI root` line until a later prompt, or for good. The first prompt
  now waits for those hooks, within the hook's own time budget; if the wait is cut, the text rides on the next
  prompt.
- **Closing an answered question row no longer marks its parent work item done.** A checklist row that only asked
  a question, closed with no commit, leaves the item it belongs to open.
- **herdr desktop shows build notices for a WSL target.** The mod reads the build stamp, changelog and rebuild log
  through `wsl.exe`.

## [2.0.40] - 2026-11-22

### Changed

- **The web UI's script is served with whole-line comments blanked.** The daemon removes them from first-party
  script as it serves it, keeping line numbers; source files and vendored files are untouched. The served script is
  back under its 1 MB budget.
- **`ah roster stream-open` says when it adopts an old branch.** A branch that already existed is reported with its
  commit and how far it is behind its base. Nothing is refused.
- **Q&A History search in herdr desktop keeps its depth on refresh,** shows each result's age, and says "No running
  team can be searched." when there is none.
- **A delivered user alarm's text stays current between repeats,** without running the alarm command again.

### Fixed

- **An Orchestrator started with `--agent` sees its teams in its first directive.** The directive rebinds the
  session's owned teams before it resolves them, and never for a start that is refused.
- **The release watch ticks a pool that has no progress folder.** Its teams come from the database.
- **A rebuild whose installer script cannot be read is marked failed at once.**
- **`ah test run` gives the command back an exported `AH_BIN`.**
- **The herdr desktop mod runs no `ah` during a herdr self-check.**

## [2.0.39] - 2026-11-22

### Fixed

- **The install click in herdr desktop keeps working after an error.** The mod's command listener survives a
  failure and listens again after a second. The update check reads the build state itself when the sidebar has not
  yet, and a build of an older version no longer holds the "available" notice.
- **A daemon replace that is only slow is not logged as failed.** When a hook's deadline comes before the new
  daemon is healthy and the daemon is still starting, the log says `start pending pid <N>`. A hook's life-lock
  reason is `life lock held`, without the long advice.

## [2.0.38] - 2026-11-21

### Changed

- **A terminal-only question card cannot be sent from the UI.** A card for an authority grant or a member launch
  consent is marked in the questions slice, and the web UI and herdr desktop no longer offer Send or Not needed on
  it; it is answered in a terminal, as before.
- **The stale-screen mail says what is known.** When a member's screen shows no prompt `ah` recognises and has not
  changed for five minutes, the mail now says the member may be blocked and that this is unconfirmed.
- **Waiting on a held daemon life lock is shorter and clearer.** A command stops waiting as soon as a healthy daemon
  answers, later commands back off for a minute after one gives up, the hint names this home's daemon only, and
  `ahd heal` reports `life-lock-held` for a live daemon that has no record.

### Fixed

- **A peer's report no longer writes a dispatch row for its own brief.** Since 2.0.28 every
  `ah msg send --kind report --ref <id>` did; the hook now resolves a bare id as `ah msg send` does.
- **A UI answer with a letter that is not an option, beside an "other" entry, is refused** and nothing is stored.
- **A no-op screen-clear mark emits no status refresh.**
- **The team hold shell test prints its whole output when it fails.**

## [2.0.37] - 2026-11-21

### Changed

- **A lone test run on an idle machine takes the whole test allowance.** `ah test run` with no `--tokens`, alone on
  an idle default pool, was granted three quarters of the pool; it now gets all of it. A run that arrives meanwhile
  waits for it to finish.

### Fixed

- **Two sends at the same instant open one link, not two.** A send that opens a link itself reuses any active link
  its pair already holds for that task.
- **A `star-warn` would-refuse log row keeps the reason,** not only the code.
- **Docs: an Ultra-Advisor link needs no ruling.** `ah msg link-request` grants it at once, as it always did; the
  comms protocol page said the user rules on it.

## [2.0.36] - 2026-11-21

### Added

- **The docs landing page has an easter egg.** Click the mascot: it opens full screen and turns into a spinning ASCII
  version in its own colours, with a settings bar to change how it is drawn. The renderer loads only after the first
  click. It uses the ASCII Object component from Canvas UI and three.js; see `NOTICE`.

## [2.0.35] - 2026-11-21

### Fixed

- **A question parked with no open run can be answered from the UI.** Its card's Send and Not needed buttons were
  always disabled in the web UI and in herdr desktop; they now work, and the answer reaches the asker as it does from
  `ah msg decision answer`. A terminal-only question (an authority grant, a member launch consent) is still answered
  only in a terminal.

## [2.0.34] - 2026-11-21

### Added

- **The Wrangl pane lists running subagents.** Each agent's running subagents appear under its row as
  `└─ <type> · <age>`, the lead's own at the top. A row goes when the subagent stops.
- **The Graph's Flow view draws leads in their own places.** Sub-orchestrators share a Sub-orchestrators column, a
  deputy chief sits under the Orchestrator, and a column is drawn only while an agent is in it. Cards, bands and
  columns ease in, move and ease out over 400 ms, in the web UI and in herdr desktop.
- **Dispatch lines follow the deputy on duty.** While a Deputy Chief is on duty the team's lines attach to its card,
  styled as a lead, and return to the Orchestrator when duty ends.

### Fixed

- **Flow lines are routed, not curved, in a team with lanes.** Lines run at right angles through the gaps between
  columns, do not pass behind cards, and are offset where they share a path.
- **A one-line code fence no longer hides a brief's sections.** A line such as three backticks, a command and three
  backticks is not a fence, so the brief check sees the section headings after it.
- **A lane's dispatches show in the Graph and the Wrangl pane.** Requests a Sub-Orchestrator sent to its lane team
  were stored but not drawn. The Graph (Flow view) now draws them from the Sub-Orchestrator's node, and the top
  Orchestrator's pane lists them.
- **Every open exchange is shown.** Member-to-member requests, requests sent up to a lead, and exchanges with an end
  that cannot be resolved are drawn or listed; an unresolved end lands on the team's lead.
- **A Sub-Orchestrator's pane shows its lane team**, and an on-duty Deputy Chief's pane shows the team it leads.
  A session that leads a team gets that team's view even when it is also a member of another.
- **A Deputy Chief's dispatches are drawn from the deputy's node** in the Graph.

## [2.0.33] - 2026-11-20

### Fixed

- **A second herdr desktop can spawn members.** In a herdr desktop started with `HERDR_APP_HOME` set, a stream spawn
  was refused `stream-tab-unavailable`, because ah removed that variable before it ran `herdr-app` and the request
  went to the default desktop. ah now keeps `HERDR_APP_HOME` on those calls.

## [2.0.32] - 2026-11-20

### Added

- **A lone test run gets more of the machine.** When nothing else is testing, `ah test run` without `--tokens` gives a
  run sized `half` up to three quarters of the test allowance (at most 12) instead of 2, and re-plans its parallel
  settings to match.
- **QA launches without a model set.** `spawn-one qa` uses `sonnet` when the roster names no model, as docs-writer and
  ux-engineer already use their defaults.

### Changed

- **An Implementor may run its project's whole test suite when nothing else is testing.** When something is, the
  refusal no longer suggests `--tokens 2`.
- **A member's send to a teammate opens its own link** when the team's auto-grant setting covers the pair on the
  current task, so an Implementor's handoff to its Reviewer needs no `ah msg link-request` first. Other pairs get the
  refusal with the reason and the command to request a link.
- **A brief's section markers are accepted in any heading form:** `[1] goal` as a heading of any level, a bare line or
  bold. A marker inside a closed code fence does not count.
- **Several checklist items may carry the same `--ref`.** A lookup by ref alone takes the newest open item.

### Fixed

- **An empty `ah msg list` says why:** one line on standard error with the team it filtered on, the pools it read, and
  how many exchanges the team filter hid.

## [2.0.31] - 2026-11-19

### Added

- **`ah work done <id>`** closes a work item wherever it lives: a backlog item through `ah backlog done`, a team's
  checklist item through `ah roster checklist done`. It takes `--commit` and `--note`.
- **A Recommended badge in Q&A.** An option whose label ends in "(Recommended)" shows a Recommended badge in the web
  page's questions, the board's item dialog and herdr desktop's Q&A. More than one option may be marked.
- **An alarm when a QA entry waits with no QA member.** After 10 minutes, the Orchestrator is told which entry is
  waiting and how to start a QA member.

### Changed

- **`done` is green everywhere.** The Claude Code mod and the shared status table now give `done` the `ok` tone the
  terminal view already used, and a test keeps the terminal view and the table in step.

### Fixed

- **Progress records name a report by its message id** (`<id> (ah msg show <id> response)`) instead of a path under
  `.claude/ah2/msgs/` that never existed, and read reports back from the message store.

## [2.0.30] - 2026-11-19

### Changed

- **The documentation site's landing page reads more plainly.** Same facts and commands, simpler wording.

## [2.0.29] - 2026-11-19

### Added

- **Order, pin and collapse teams in herdr desktop's Wrangl pane.** Each team row has a `⋯` menu: Pin to top, Unpin,
  Move up, Move down, Collapse or Expand, and Dismiss. A ▾/▸ arrow also collapses a team to its row, which still shows
  its counts and alerts. The order, pins and collapsed state are kept in herdr's settings, per user and per machine.

### Changed

- **Team rows in the Wrangl pane.** A click on a team row no longer opens its sitrep; the Sitrep pill does. Dismiss
  moved from the row's × into the `⋯` menu. The "Waiting on you" line under a team is gone; the team's count badge
  already shows it.

## [2.0.28] - 2026-11-19

### Fixed

- **`ah roster approve <member> worktree` now lifts the gate it approved.** The gate finds the member through the
  team's home, and a plain `git clone` the approval covers is let through.
- **Check-in alarms count from delivery.** A request's age runs from when it was sent, `ah msg send --ref <bare id>`
  records the send, a response holding only parts counts as filed, and an open review quiets the request it reviews.
  A request that was never sent gets one "was not sent" note.
- **A test run started after `cd` or a variable is joined to its test slot.**
- **QA and review prompts match by item**, the latest report decides whether QA is owed, and the QA cadence question
  is asked once.
- **Dismissed members leave the roster and the alarms.** A dismiss whose close is not confirmed no longer reports
  success.
- **The rerun line a refusal prints runs as printed.**
- **A member's TMPDIR is a real directory outside any checkout**, removed when the member is dismissed.
- **QA has a fallback when a repo has no `run-set.sh`.**
- **Three `ah msg` rough edges:** clearer send lines, and a text-only note with an empty `--ref` is sent.
- **A test killed at the time cap mails the Orchestrator.**
- **The Architect's shell nudge is checked** and stays a nudge, never a refusal.

## [2.0.27] - 2026-11-19

### Added

- **Colour in the terminal view.** `ahd tui` paints each member in its role's colour (the web page's palette), and
  working, blocked, waiting-on-you and done in their state colours. It uses 24-bit colour when the terminal says it
  can, otherwise 256 or 16 colours. `NO_COLOR`, `TERM=dumb` and `--once` are unchanged.
- **The mascot at launch.** An interactive `ahd tui` shows the Wrangl mascot above the first screen until your first
  key or click. It is skipped on a terminal with fewer than 24 rows.

### Changed

- **The documentation site's theme button is a glass switch** with a pixel sun and moon. The old button read "Dark
  theme" whatever the theme was.
- **Reviewer wording defers to a "reviewers run nothing" rule.** Where the directive, the role notice and the default
  reviewer order tell a Reviewer to delegate a run or ask for one, they now add: unless a rule of engagement says
  reviewers run nothing.

### Fixed

- **`ahd tui --once --team` could print a screen missing rows** on a busy machine: it judged the data as loaded on the
  live feed, then drew from an older copy. It now judges the copy it draws.
- **A rebuild lock held by another user's process is no longer taken over.** Only a process that does not exist counts
  as gone.
- **A background rebuild that cannot be started is recorded as failed at once**, where it used to read "in progress"
  for 15 minutes. `ah roster doctor --fix` says "rebuild could not start" with the reason.

## [2.0.26] - 2026-11-19

### Added

- **A 43-second tour video on the documentation site's landing page**, linked from the README. It shows the roles
  and hierarchy, one request from brief to merge, `/wrangl:pipeline`, the web page, the terminal view and the Herdr
  desktop layout. The plugin itself is unchanged from 2.0.25.

## [2.0.25] - 2026-11-19

### Added

- **A simpler theme menu in the web UI.** One light/dark toggle, then a list of looks and colour presets with the
  active one marked. The presets come from well-known terminal palettes and draw flat; the existing looks keep their
  names. "Customize…" opens the looks editor. A stored choice from an earlier version shows the same colours.
- **The web UI has a favicon**, the Wrangl icon.
- **`ah roster doctor --fix` rebuilds a stale ahd build.** When the `ahd-build` row says the binary is behind, `--fix`
  starts the same background rebuild session start does, also when `auto_rebuild` is off. Run doctor again to see
  the result.

### Fixed

- **A stale rebuild lock no longer makes "ahd is being rebuilt" repeat for ever.** Where `flock(1)` is absent, a lock
  older than 10 minutes whose process is gone is now taken over. When that process is still alive the rebuild fails
  with a line naming the lock and the pid, and session start shows the failure instead.

## [2.0.24] - 2026-11-19

### Added

- **`ah roster doctor` checks the ahd build.** A new `ahd-build` row compares the installed binary's stamp with the
  plugin. When the binary is behind it gives the reason no background rebuild started and the command that fixes it.
  It only reads.

### Fixed

- **A stale ahd build is no longer silent.** When the binary is behind the plugin and no background rebuild can start,
  session start now says why in one line and names `/wrangl:hierarchy update`.
- **The rebuild check runs whether or not the session registered with the daemon.** A session that had not registered
  at the moment of a plugin reload skipped the check and started no rebuild.
- **A background rebuild that stalled is retried after 15 minutes**, not left for 24 hours.
- **A failed background rebuild is recorded as failed.** The hook wrote the install stamp in a form the installer could
  not patch, so a failed rebuild stayed "started" and nothing reported it.

## [2.0.23] - 2026-11-19

### Added

- **`/wrangl:hierarchy update`.** Rebuilds the native binaries for the installed plugin version and updates the
  install stamp, with no questions. For after a plugin update when the background rebuild did not start. It leaves
  the `ahd` link, PATH and the login item alone.

### Changed

- **The Orchestrator's crown is gold in the herdr pane.** The top Orchestrator's icon was the theme's text colour.
  A Sub-Orchestrator's stays purple and members keep their lane colours.

## [2.0.22] - 2026-11-19

### Added

- **Answer a question on its herdr Board card.** A card in the Board's "Waiting on you" column is now the full
  question card: every option, Other with your own text, Send, and Not needed (Already done, No longer needed). It
  sends the same way the Q&A window does.
- **Item details from a waiting card.** A waiting item's card has a Details button that opens the item's sheet, which
  starts with who asked. An item that is not registered as work says so instead of showing an empty sheet.
- **Agent details on the herdr Board.** A member's name in an item's owner, a team's Members list or a lane's header
  opens the member's sheet in the Board: its state, pane and page links as on the Graph, and a History of the items
  it holds, each linking to its item sheet. The Graph's own agent sheet is unchanged.

### Fixed

- **Role icons and colours show for a real team's members in the herdr pane.** A member named `<team>-<role>` was
  drawn with the generic icon and no colour, because the pane was not sent the member's role and could only read it
  from a name that began with the role. The daemon now serves each member's role with its state, and the pane also
  reads the role from a team-prefixed name.

## [2.0.21] - 2026-11-19

### Added

- **The herdr pane shows a report going back.** While a member's report waits to be taken up, a dot travels from the
  member back up its line toward whoever briefed it. The daemon serves the waiting reports as `edges.report` on a
  team's topology. The Graph window does not draw this dot yet.

### Fixed

- **A Q&A History row stays readable in a narrow herdr pane.** In a pane about 400 px wide the question text was
  squeezed into a column a few characters wide and wrapped one or two letters per line. The row now wraps: time,
  header and source on the first line, the question on its own line, the answer under it. A long answer is cut to
  the chip's width with the full text in the tooltip; answers in History are no longer selectable text.

### Changed

- **The machine counts as overloaded on real CPU use, not the load average.** The load trigger was the 1-minute load
  average per CPU, which counts waiting threads and could read high on a machine whose CPUs were mostly idle. The
  trigger is now CPU use of 90% or more held for 180 seconds, read from the system's own CPU counters on macOS and
  Linux. The load average is still shown in `ah msg daemon status` and triggers nothing. In `ahd-load.json`,
  `cpu_busy` and `cpu_busy_seconds` set the rule; `load1_per_cpu` is accepted and ignored. Where CPU counters cannot
  be read there is no CPU trigger, and status says so.
- **Role icons in the herdr pane take their Graph lane's colour.** A member's icon is drawn in the colour of the
  lane the Graph puts its role in (Lead, Advise · design, Implement, Review, Test) in every state, so the pane and
  the Graph agree. A gone or no-signal member's icon is dimmed.
- **The herdr pane does less work while a dispatch dot moves.** The team tree's model was rebuilt on every frame of
  the dot, about 30 times a second. It is now built once per change of the data, the folds or the age clock.
- **The "idle and clean" hint reads a team once per check.** Its roster and open-exchange reads were repeated for
  every idle member inside the prompt hook. They are shared across the members of one check; the answers are the same.
- **The Orchestrator can override load pacing.** When a spawn is put off because the machine counts as overloaded,
  the Orchestrator that owns the team is told each trigger with its value, how many Claude sessions run and when the
  next paced spawn is allowed. Re-running `spawn-one` or `spawn-ad-hoc` with `--despite-load` spawns anyway, prints
  that it did, and writes a `load-override` row to the daemon's journal. Anyone else passing the flag is still paced.

## [2.0.20] - 2026-11-19

### Added

- **The herdr pane shows a dispatch in flight.** While a member is being briefed or reviewed, a small dot in that
  member's role colour travels down its connector line in the team tree, and the line takes the same colour, until
  the brief is picked up or answered. It follows the same rule and timing as the Graph window's dots; a dispatch
  into a folded sub-team shows on that sub-team's row. Nothing moves, and no timer runs, when nothing is in flight.

### Changed

- **A member reads Idle by default; "No signal" means it cannot be located.** A member with no activity record yet
  (just spawned, between heartbeats, or after a daemon restart) read "No signal". It now reads Idle. "No signal" is
  shown only for an idle member that nothing locates: no running registered process, no fresh heartbeat, no herdr
  pane showing an agent, and no sign of life for 30 minutes. Blocked and Gone are unchanged, and no stuck or blocked
  alert changes.
- **The Orchestrator's dismiss is never refused as not clean.** `ah roster dismiss <member>` run by the Orchestrator
  that owns the team (or the top Orchestrator for a sub-team's member) closes the member and returns the reasons it
  was not clean as `warnings`. The work tree, its branch and uncommitted files stay. Other callers are still refused
  and use `--close`.

### Fixed

- **A member that is starting up no longer flashes Blocked.** A permission notice during a member's first turn was
  read as blocked for a few seconds and could raise an alert. While a herdr member is starting it reads Working; a
  prompt actually seen on its screen still reads Blocked.
- **A question asked again shows as an open card in the herdr pane.** When the same checklist row was set to wait on
  the user again with a new question, the pane kept the closed card with the earlier answer.
- **The "idle and clean" hint agrees with dismiss.** The hint used a different check from the dismiss it suggested, so
  it could name a member that a bare dismiss then refused, and it suggested `--close`. It now runs the same check and
  names the bare dismiss.
- **Dismiss works in a repository with no `origin` remote.** Whether a member's work is shipped was judged only against
  `origin`, so without one no member was ever clean. It is now judged against the local main line.
- **Machine load no longer wakes Orchestrators.** Every change of the machine-load state (overloaded, ok) mailed each
  team's Orchestrator and started a turn, so a machine hovering near the threshold woke every Orchestrator again and
  again with nothing to act on. A change is now written to the daemon's journal and shown in `ah msg daemon status`,
  and nobody is mailed. Spawn pacing is unchanged.
- **An idle-capacity alarm is told once.** The 20-minute `work-still-waiting` reminder repeated the idle-capacity
  alarm for as long as the same members stayed idle. The reminder no longer lists it, and no reminder is sent when a
  team has no outstanding work.

## [2.0.19] - 2026-11-18

### Added

- **Running jobs are shown on the team.** A test run or other background job a member or the Orchestrator started
  now appears under whoever started it, in the web UI's tree, Map, Flow and Overview and in the herdr pane, so a
  long QA run no longer looks like nothing is happening.
- **The Flow has a Test column.** Work that is being tested is drawn in its own column between build and review.
- **Subagents are shown, and told apart from peers.** A subagent the Orchestrator or a member is running appears
  under its parent while it runs and leaves when it ends. Subagents are marked as such, and a peer's row and card say
  "peer session" in their tooltip.

## [2.0.18] - 2026-11-18

### Added

- **A team can be given a display name.** `ah roster rename "<name>"` (and `--clear`) stores a name of up to 60
  characters that both UIs show wherever the team is named. The web UI has a Rename button in the team's header and
  the herdr pane has one beside Dismiss in the team's sitrep window; each opens a small dialog with Save, Clear and
  Cancel. Only what is shown changes: member names, mail addresses, `--team` values and records keep the team's real
  name, which stays visible as a tooltip.

### Fixed

- **A member's waiter always ends.** A member that ran a background test and then waited with `ah roster wake` could
  wait for over an hour: the job was tied to the waiter's own process, so the waiter waited on itself, kept the
  member's session busy and blocked its dismiss. A waiter is never taken as a job's process, never counts a job tied
  to itself, and a member's waiter now ends at the same 20-minute limit as an Orchestrator's.
- **A job started with `ah test run` is tied to its real process.** It was matched by the word `ah`, which the
  wrapper script and the test command do not carry, so it took the next `ah` command the session ran, or none, and
  was then reported overdue or ended as unseen while the test ran on. It now binds the wrapper script's own process,
  the outer one when a test starts a nested run, and a label that begins with `cd <dir>` is read correctly.

- **No tall gap around a team's alert in the herdr pane.** A team-level alert such as "Waiting on you" grew to fill
  the free height of the pane, leaving a large empty space between the team header and its first row. It is one line
  high again.

## [2.0.17] - 2026-11-18

### Added

- **The team commands are put in front of the Orchestrator.** Its instructions now carry a short "Team commands"
  block (spawn a member, brief it, read its report, dismiss it, and what to run when a command refuses). It gets a
  one-time note the first time it runs a chain role through the Agent tool while peers are the setting, starts a
  session with raw herdr or tmux commands, or spawns or dismisses a member without having read the team rules. When
  the user asks it to start an agent that matches the hierarchy, it gets the exact spawn command with that prompt. A
  refused or failed spawn ends by naming `ah rules show peer-roster`, and each chain role's description says how the
  role is started. All of these are notes: no call is held.
- **A lane's Orchestrator is labelled "Sub-Orchestrator"** wherever the web UI and the herdr pane name it, with the
  lane in the tooltip. Addresses, filters and pane lookups still use the real name.

### Fixed

- **The "unreviewed" alarm counts a review the Orchestrator dispatched.** It fired for a report that had been
  reviewed, whenever the review was sent as its own request to a reviewer and not as a link from the reporting member.
  A review request on the same checklist item now counts, and an item already done or dropped is never alarmed.

- **An update restarts the daemon without an error.** After placing a new binary the installer asks the running daemon
  to restart. Run by the background rebuild or from the herdr mod, that request was refused with
  `error: drain_refused: a drain needs a caller the daemon can name`, and the old daemon kept running until the next
  `ah` command from a registered session. The daemon now accepts a restart from an unnamed caller when it can see that
  its own binary file was replaced, and still refuses one when nothing changed. Where a restart is refused anyway, the
  installer prints a plain warning and no longer exits with an error. On platforms other than macOS on Apple silicon
  the daemon cannot read that file's identity yet, so the restart still waits for the next `ah` command there.

## [2.0.16] - 2026-11-18

### Added

- **The Wrangl pane in herdr desktop is a tree.** Each team shows its Orchestrator at the root, its members under it and
  each lane as a nested subtree, with connector lines and a control to fold a branch. Every row has a role icon in the
  role's colour and the same state mark the Graph uses, so a role and its state look the same in both places.
- **Checklist items can be ordered.** `ah roster checklist add ... --after <item>` (or `--after last` for the item just
  added) and `checklist set <item> --after <item>` say an item waits for another. A waiting item shows what it waits on,
  becomes ready when that item is done or dropped, and draws no staffing alarm meanwhile. The staffing alarm's text also
  offers `--after` as the way out. Nothing is blocked: a waiting item can still be dispatched.

### Fixed

- **A session whose hooks are off is told so.** When the native binary is not built, or the state home is refused,
  every session is told at start, not only a team member, and the status line says "Wrangl: not built, hooks off".
  The session start is then retried on each prompt, so once the binary works the session gets its directive and is
  registered without a restart.
- **`checklist set --state` shows what was asked.** When the state is shown under another name, the answer carries both
  and says so in one line (for example, `in_progress` is shown as `dispatched`).

## [2.0.15] - 2026-11-18

### Added

- **You choose how the Orchestrator runs its roles.** A new `dispatch` setting has four values: `peers` (each role in
  its own session, the default and the behaviour until now), `subagents` (each role inside the Orchestrator's session),
  `prefer-peers` and `prefer-subagents` (a default the Orchestrator may depart from, saying so). `/hierarchy init` asks,
  and `/hierarchy dispatch <value>` changes it later. A subagent starts faster and needs no terminal, but it cannot be
  messaged while it works and the daemon's timers, mail and alerts do not cover it. Legwork roles stay subagents and
  sub-orchestrators stay peers under every value.
- **The Orchestrator's own subagents show on the Graph**, as nodes under the Orchestrator with their agent type, the
  way a member's subagents already did.

### Fixed

- **An Orchestrator session that was never registered can start its team.** When the session-start hook had not run
  for a session (for example, the native binary was not built yet when the session started), `ah roster spawn-one` and
  the other owner commands refused with `owner-unproven`. The session is now registered when it runs one, and the
  command carries on. A team member is still refused, and a team another live session owns is still not taken over.
  The refusals that remain say what to run next.

## [2.0.14] - 2026-11-18

### Changed

- **The installer makes sure the .NET SDK can build this version.** When the installed .NET 10 SDK is out of date (a
  NuGet advisory names one of the packages it supplies), the installer says so with the SDK's version and path. At a
  terminal it offers to install the current .NET 10 SDK privately under the Wrangl home and build with that; it offers
  the same when a build fails with the system SDK. Nothing is installed without a yes, and the build already made is
  kept if that update fails. Without a terminal it prints the command to run. A private SDK is used before the system
  one, and a private SDK that cannot build falls back to the system SDK.

## [2.0.13] - 2026-11-18

### Added

- **An update dialog in herdr desktop.** When the daemon is rebuilt after a plugin update, or the herdr mod is
  installed, a dialog shows the Wrangl logo, the two steps with their state, and a scrolling pane of the build log and
  the installer's output. Closing it stops nothing. With auto-update off it offers an "Install now" button once the
  daemon is built. It replaces the "Building ahd" and "ahd is ready" notices while it is open.

### Fixed

- **Installing no longer fails on a NuGet advisory.** The build treated every warning as an error, so once an advisory
  was published for the compiler package of an older .NET 10 SDK (`NU1903` on `Microsoft.DotNet.ILCompiler`), `ahd`
  could not be built on a machine with that SDK. Advisories are now reported as warnings. Updating the .NET SDK clears
  the warning.

### Changed

- **A ship leaves a backlog item open while it has an open sub-item.** A release used to mark an epic done when its own
  rows shipped, even with work open under it. It now stays open, and closing or dropping its last open sub-item closes
  it, unless it still has an open checklist row in any team. `ah backlog done` on the epic itself still closes it.

## [2.0.12] - 2026-11-18

### Fixed

- **The herdr desktop Graph opens again.** It failed with "This view could not be re-rendered" because it made focus
  handles while drawing. They are now made when the view starts and when a node is clicked.
- **The Orchestrator's own permission prompts no longer raise alerts.** 2.0.11 recorded each one as a blocked member,
  so every prompt in the user's own terminal raised a "waiting on a permission" alert. Members' prompts still do.

## [2.0.11] - 2026-11-18

### Fixed

- **The daemon keeps the lead Orchestrator from stalling.** An Orchestrator whose turn was interrupted sat idle for
  over an hour with a report and three alarms unread: Claude Code drops plugin prompts in a stopped session, and
  nothing else got through. Now:
  - unread mail in an Orchestrator's or Sub-Orchestrator's box ends in a turn. Alarms count as reports do, the wake
    is decided per box, and a stopped session is woken in its pane two minutes after its oldest unread item with the
    fixed line `ah: mail waiting, run ah msg next`. The wake does not type over a draft, a permission prompt or a
    running turn, and never into a team on hold;
  - the pane wake reaches herdr desktop. It typed through the terminal herdr whatever herdr the session was on;
  - work that waits on the Orchestrator is mail and stays mail: a row reported for ten minutes raises
    `report-waiting`, one idle member is enough for `idle-capacity`, and every twenty minutes `work-still-waiting`
    lists what was told and still waits;
  - when `ah` cannot wake the session, a new user alarm `owner-stalled` says so, and every raised user alarm
    (`owner-down`, `owner-asking`, `owner-stalled`) now shows as an alert in the web UI and the herdr desktop mod,
    with or without an `alarm.command`;
  - an Orchestrator waiting at a permission prompt shows as blocked, as a member does;
  - the stopped session's status line reads `ah: stopped with N unread; type anything to resume`, the doorbell
    trace records every wake attempt, and `ah roster doctor` prints the lead's oldest unread mail and last wake.
- **The daemon probes each member on the herdr it is on.** Its liveness, stall and teardown probes read a team
  without a herdr marker as the terminal herdr; they now follow each member's own stamp.
- **The herdr Graph after its review**: Go to pane finds a member that is not on screen, the agent sheet closes when
  you leave the Graph tab, the dots stop at once on that switch, a reviewer that is not active is not drawn as
  reviewing, and dots are the web's size.
- **`ah` with no arguments lists `where`**, and a refused `ah roster dismiss` says what a clean member is.

### Changed

- **A reviewer under a "reviewers run nothing" rule gives its verdict from reading.** It does not clone, run, order
  a run or ask for a work-tree approval, and lists what was not run for QA.
- The shell suite `test-run-set` is three suites, each well under the per-suite timeout. No product change.

## [2.0.10] - 2026-11-17

### Added

- **The herdr Graph looks like the web's.** The Flow's cards, edges and lanes take the web's styling: an active
  agent's border lights up, a blocked agent shows its glyph, lanes are colour-coded, and a dot travels along an edge
  while a brief is in flight. The dots run on a timer only while a brief is in flight and the Flow is shown.
- **Click an agent in the herdr Graph for its details.** A sheet shows what the web's member summary shows (role,
  model, state, lane, what it is doing now, its latest messages). Go to pane is the sheet's first button; Open page
  opens the member in the browser.
- **Open in browser from the herdr Graph**, scoped to the graph you are looking at.
- **`qa.cadence`** (`item` or `batch`) says when QA runs. `/hierarchy init` asks when it is not set and records your
  own words as a rule of engagement. With `batch`, the per-item "Dispatch QA" prompt is not raised.

### Fixed

- **A drag pans the herdr Graph at every scale.** A drag did nothing unless the graph was zoomed past its frame.
- **The daemon recognises a team's Orchestrator by its role**, as the CLI does, so a resumed Orchestrator session is
  not treated as a stranger by one and the owner by the other.
- **The Board shows shipped work as done.** Finishing the last checklist row of a backlog item closes the item, and
  `ah backlog done` on an item with an open question says the item closed and the question stays open, not
  "not closed".

## [2.0.9] - 2026-11-17

### Fixed

- **The rest of `ah` follows the herdr your session is on.** `ah roster move`, resume and teardown, and the daemon's
  relaunch and wake paths, no longer read a team record without a herdr marker as the terminal herdr: a member's own
  stamp decides, then the session's herdr environment. `ah roster dismiss` on such a team no longer reports "team
  transport is not herdr" for a member that is on herdr; a team whose record names no transport at all now says so.
- **An Orchestrator with an admin grant sends its briefs as the Orchestrator.** They were stored as from `user`, so
  members read "brief from user" and the check-in alarm said "No delivery recorded" for briefs that had arrived. The
  daemon accepts that sender only for a session the admin holds that itself holds the address; when it does not, the
  send goes out as `user`, as before.

### Changed

- The web tests' stand-in DOM now lets the looks boot run, so a passing run no longer prints hundreds of
  "looks: boot failed" lines. No product change.

## [2.0.8] - 2026-11-17

### Fixed

- **`ah` talks to the herdr your session is on.** On herdr desktop, a team re-formed by a spawn carried no herdr
  marker and was read as the terminal herdr, so spawns warned `no herdr server is running`, `ah roster resync` said
  the team had no panes and `ah roster teams` matched none of its members. The session's herdr environment now decides
  when the team record does not say, a spawn completes the record, `resync` and `move` accept an older record, and
  members working in a stream's work tree are matched.
- **Dismissing the last member keeps the team.** The Orchestrator used to lose its team, and with it its mail address
  (`unknown_address`, `not_your_session`), until the next spawn. The team now stays with no members; `ah roster
  disband` and `ah roster untrack --all` remove it as before.
- **The herdr mod's read never touches the daemon.** `ah view events` no longer runs the schema-upgrade wait, which
  could start or drain `ahd` from a poll.
- **`ah roster teams` no longer lists the Orchestrator's own session as untracked** after a restart of that session.

## [2.0.7] - 2026-11-17

### Changed

- **The Orchestrator's start text is indexed.** At session start the Orchestrator now receives a short resident core
  plus an index of on-demand sections, in four outputs that each fit Claude Code's limit, instead of one long text it
  had to read from a file: about 16,400 characters in a default setup, down from about 28,800. A section is read with
  `ah rules show <key>` when its trigger comes up (`ah rules index` lists them), and a resident rule says to do that
  before acting on anything an index entry relates to. Rules that nothing enforces at the moment they would be broken
  stay resident. Sub-Orchestrator, Deputy and member texts are unchanged.

### Fixed

- **Wheel zoom in the herdr desktop Graph follows the wheel.** A wheel or two-finger scroll now moves the view at
  once and eases only as it stops (about 120 ms), instead of restarting a slow-starting 400 ms animation on every
  wheel event. The − / + / Fit buttons are unchanged. Run `ah herdr install` again to get it.

## [2.0.6] - 2026-11-17

### Fixed

- **`ahd` comes back after a plugin update on a busy machine.** The hook that replaces an older daemon could read the
  old daemon's health reply before it had marked itself stopping, conclude nothing had changed, and start nothing;
  the old daemon then exited. A daemon now marks itself stopping before it answers the stop request, and the hook
  waits for the daemon it just stopped to exit, within its existing time limit, before starting the new one.
- **A brief's mail names the request.** Mail for a brief always carries the request id and the command that reads it;
  it is no longer cut to "brief from X" with a mailbox entry id. `ah msg show <entry id>` says which request the
  entry is for. A file path is printed only when the file exists.
- **A brief to a busy member is no longer reported as delivery-failed.** The daemon keeps the delivery while the
  member's session is still checking in, and fails it only when that stops.
- **herdr desktop: a member that has not had a turn shows as idle,** not "No signal", and the team's "Waiting on
  you" line sits under the team name instead of under the last member.

### Added

- **The herdr desktop Board matches the web Board.** Run `ah herdr install` again to get it.
  - Cards show the work id, size (the deliverable's when the item has none), epic, "blocked by N", queue markers
    and message counts, in the web's order.
  - A Backlog column by wave; a breadcrumb scope (All teams, team, lane, epic, deliverable); lane headers.
  - The item sheet shows what the web's item dialog shows: rows, description, notes, history, timeline, links and
    attachments. Backlog rows, teams and lanes open sheets too.
  - "Filter streams", "Show N older streams", "Show all N done today", expandable columns, stale teams shown on
    request, "Show only this stream", "Changed since last visit" kept across restarts with "Mark all seen", and
    arrow keys between cards.
  - Not included: zoom (herdr cannot scale a laid-out board) and the web's `item=` link.

## [2.0.5] - 2026-11-17

### Fixed

- **herdr desktop no longer says "ahd not running" across a plugin update.** After an update the new `ah` could run
  beside the previous `ahd` until a session replaced it, and the Wrangl mod's reads were refused in that time. The
  mod's read is now answered by a running daemon of an older version (same protocol); nothing else is, and no read
  stops or starts a daemon. After any failure the mod also retries at most every 8 s for its first two minutes down.
- **`ah where` exists.** It prints what `ahd where` prints. The herdr mod has always asked `ah where`, so until now it
  never found the daemon's local HTTP port, and the build notices added in 2.0.4 did not appear in herdr desktop.
  Run `ah herdr install` again to get the mod's part of this.

## [2.0.4] - 2026-11-17

### Added

- **Two-finger scroll zooms the herdr desktop Graph, and click and drag pans it.** A trackpad two-finger scroll now
  zooms about the pointer, as a mouse wheel does, with no key held; herdr gives mods no pinch gesture. Press and drag
  pans a zoomed Map or an oversized Flow. A plain click on a member still opens its pane. Run `ah herdr install`
  again to get it.
- **Notices while a new `ahd` is built.** After a plugin update `ahd` is rebuilt in the background. Claude Code now
  shows a toast, and herdr desktop a notice, when the build starts ("building ahd <version>…"), when it is ready, and
  if it fails (with the path of the build log). Each shows once per build.
- **Click the herdr "available" notice to update the Wrangl mod.** When the mod installed in herdr desktop is older
  than the plugin, the notice herdr already showed now says "Click to install", and a click runs `ah herdr install`.
  Nothing is installed without the click unless the existing auto-update setting is on. The notice waits for a running
  `ahd` build to finish. The "… → Update" menu item is unchanged and does the same thing.

### Changed

- **`ah where` names ah's home.** Its JSON has a new `home` field and `--plain` a `home:` line. The herdr desktop mod
  uses it to find the install stamp; with an older `ahd` it shows no build notices.

## [2.0.3] - 2026-11-17

### Added

- **Jump from the herdr desktop Graph to a member's pane.** In Map and Flow, a click on a member with a live pane
  focuses that pane, as its row in the Wrangl pane does; Tab reaches the members and Enter or Space opens the pane.
  Run `ah herdr install` again to get it.

### Fixed

- **`ahd` stayed down after a plugin update.** A prompt hook that met an older daemon told it to stop and left the
  start to "the next call", but the session's later calls never start a daemon, so herdr desktop said `ahd` was not
  running until `ahd start` was run by hand. The hook now starts the replacement within its time budget. `ahd stop`
  still leaves the daemon down.
- **A short false "Waiting on a permission" warning in herdr desktop.** 2.0.2 stopped the false mail, but until the
  watcher's next screen read (up to 15 seconds) a working member still showed as blocked and raised a desktop notice.
  The watcher now publishes which members it reads and records what each read showed. A member it reads shows working
  until a read sees a prompt, and a real prompt shows within one 15-second check. A member it does not read (not a
  Claude member, proven gone, or on a team with no live Orchestrator) shows blocked at once, as before, so it can still
  raise the false notice.

## [2.0.2] - 2026-11-17

Fixes and one addition from the first day of use on herdr desktop.

### Added

- **The Flow diagram in the herdr desktop Graph tab.** `Map | Flow` tabs in the Graph header. Flow shows the team's
  members as cards in columns by role (Lead, Advise · design, Implement, Review) with the links between them, and a
  button that flips it between horizontal and vertical. It starts vertical in a narrow pane. The choice is remembered.
  The web UI's Flow is unchanged; both now use one layout file. Run `ah herdr install` again to get it.
- **Mouse-wheel zoom in the herdr desktop Graph tab, with fine, eased steps.** A mouse wheel zooms about the pointer
  with no key held; ctrl or cmd + scroll zooms too; a trackpad two-finger scroll still pans. The steps are the web UI's,
  and wheel, − / + and Fit ease along the web's own transition. Herdr gives mods no pinch gesture, so pinch still does
  nothing.
- **A notice when the herdr desktop mod is older than the plugin.** After a plugin update `ahd` rebuilds itself, but
  nothing refreshed the mod `ah herdr install` copied. A session start now says so in one line and names the command.
  Nothing is written to the herdr config.

### Fixed

- **Searching the Q&A History tab found nothing.** The filtered list only read through the daemon's HTTP bridge. Where
  the mod talks to the daemon through the `ah` command, every search failed. It now falls back to
  `ah msg history`, as opening a thread already did. Search text that starts with `--` is sent with one leading dash,
  so a few extra rows can match.
- **Every working member in herdr desktop was shown as blocked.** The Wrangl pane said "Waiting on a permission" and
  the Orchestrator got "may be blocked" mail within seconds of a member starting. Members of the Orchestrator's
  automatic team had no transport recorded, so the daemon never read their screens. It now reads them, and the pane
  follows each read: no prompt on screen shows working within one 15-second check, and a real prompt shows blocked.

## [2.0.1] - 2026-11-17

Fixes found on the first clean installs of 2.0.0.

### Added

- **Search and filters on the Q&A History tab in herdr desktop.** A search box and Team, Time and State menus. With
  any of them set, the list comes from the stored question history of the running teams, newest first, with "Load
  more"; answered decisions are not included in a search. Run `ah herdr install` again to get it.

### Fixed

- **Members were slow: about 25 seconds per tool call.** The check for new mail that runs between a member's tool calls was
  held by the daemon for its full 25-second wait whenever no mail was due. The daemon now answers it at once.
- **First-run setup was refused.** `/wrangl:hierarchy init` hands off to the roster wizard, and `ah roster init` and
  `ah roster add` refused because the session already owned the empty team Wrangl creates for an Orchestrator. An empty
  team of that kind no longer blocks roster edits.
- **Hooks could hang for 30 seconds while the daemon was being replaced.** A hook's question to a daemon that is
  shutting down no longer waits for it to exit, and a hook reads its standard input for 5 seconds at most.
- **`ah roster dismiss` and `ah roster disband --close` could not close members started in herdr desktop** when the
  team was the Orchestrator's automatic one. They now close.
- **The Orchestrator could not be clicked in the herdr desktop Wrangl pane while it was idle or waiting at a
  question.** Its row keeps its pane until the session is proven gone. Run `ah herdr install` again to get the mod's half.
- **A "member is blocked at a permission prompt" alarm was sent with no screen to confirm it.** It now says it is
  unconfirmed.

### Changed

- The user, and the session made admin with `ah admin grant`, are no longer refused by: roster edits while a team is
  live, `dismiss` of a member that is not clean (it warns, then closes), `spawn-one` of a second member of a role on
  another stream (it spawns one, as `spawn-ad-hoc` does), `ah msg close`, and the "agent-team skill is not loaded" gate.
- A member's launch rules name its work tree and its scratch directory outright for the file tools.
- The installer, run in a herdr desktop terminal, offers to run `ah herdr install`. It asks first and never installs
  without a yes.
- The two hooks that run every turn (prompt tracking, Orchestrator liveness) have a 10-second limit.

## [2.0.0] - 2026-11-14

> **Early testing: use with caution.** Wrangl 2.0.0 is the first public release and is still being tested. Use it only on work you
> have committed or backed up, and expect changes between releases. Report problems at
> <https://github.com/agentic-tool-labs/wrangl/issues>, and include the output of `ah roster doctor --brief`.
>
> **ah v1.** `ah` (v1) and Wrangl are separate plugins. Disable v1 while you use Wrangl:
> `/plugin disable ah@agent-tools`. See [ah2 and ah v1](./README.md#ah2-and-ah-v1).

> **Name.** Before this release the product was called ah2 and lived in agent-tools. It is now Wrangl: Agent Hierarchy, and it ships from its own repository,
> <https://github.com/agentic-tool-labs/wrangl>, no longer as part of agent-tools. The commands are still `ah` and `ahd`, and
> the home `~/.claude/ah2` has not moved. The plugin id is now `wrangl`: install with
> `/plugin marketplace add agentic-tool-labs/wrangl` then `/plugin install wrangl@wrangl`; slash commands are `/wrangl:…`
> and agent types are `wrangl:…`. See [upgrading](./docs/upgrading.md#renamed-plugin-id).

Wrangl is a Claude Code plugin that turns one Claude Code session into a small software team. Your session becomes the Chief
Orchestrator, which splits a job up and hands each piece to a specialist. This entry lists what is in the first release.

**What you need.** Claude Code 2.1.289 or later and a .NET 10 SDK (Wrangl builds its program once on your machine). herdr and
gitleaks are optional. There is nothing to upgrade from: follow [Getting started](./docs/getting-started.md).

### The team

- **The admin grant and the pipeline branch answer are database rows.** `ah admin grant` records the admin session in the state database, not in `admin.json`; a grant left in that file is taken in once. The branches you allow a pipeline run to work on directly are kept per repository in the database too (`ah roster pipeline-branch show|allow|revoke`); a value in `git config ah.pipelineBranch` is taken in once and unset.
- **Eleven roles.** Chief Orchestrator, Architect, Implementor, Reviewer, Ultra-Advisor, Docs-Writer, UX-Engineer, QA,
  Sub-Orchestrator, Task-Runner and Backlog-Groomer. Each runs on the model that suits its job. The
  [README](./README.md#the-team) says what each one does and never does.
- **Your own roles.** Define a role of your own, or install a role pack. See [custom-roles.md](./docs/custom-roles.md).
- **A deputy for the Orchestrator.** A member in the `deputy-chief` role can run the team while you are away:
  `ah roster duty on <member>` puts it on duty and `ah roster duty off` takes it back. A deputy never asks you anything (a
  question goes to the chief as a `QUESTION:` note), does not push or merge, and cannot be put on duty on a lane team.
- **Rules of engagement.** `ah rules add|edit|off|remove|list` keeps your operating principles at four levels (the repo, a
  team, a project, a goal) and puts them in front of every member at its start, after a compaction and with each brief. They
  are guidance. A rule never widens permissions.
- **Capacity.** The Orchestrator follows a written rule for how many members to run and when to dismiss them. It is a rule the
  Orchestrator follows; ah does not enforce it.
- **Lanes.** A Sub-Orchestrator runs one separate line of work for the Orchestrator.
- **An Orchestrator with several teams.** The Orchestrator of a run can log its decisions while it owns more than one team.
- **The Architect's legwork.** A lookup by the Architect is nudged to a gopher instead of blocked, and the legwork subagents
  it starts are never gated as the Architect.

### Mail, the Board and the Sitrep

- **Members talk through mail.** `ah msg` sends briefs and reports, forwards an entry with a note (`ah msg forward`), takes a
  report in parts (`ah msg fill --part`), and closes a request nobody can answer (`ah msg withdraw`, `ah msg close`).
- **Members on the same work message each other directly.** Two members in one work stream, or holding open requests the
  Orchestrator dispatched on one item, are linked by that fact: the first `ah msg send` between them opens their link, with no request and no Orchestrator
  turn. The link is on record, the Orchestrator can read and revoke it, and it ends when the shared work does. `ah msg
  link-request` is for a teammate a member is not assigned with.
- **The Board follows what happens.** A member's `DONE` reply puts its item in review, a Reviewer's or QA's pass approves it,
  and a merge or ship closes the items it carried. `ah roster checklist show --trail <id>` lists an item's history and prints the
  command that undoes the last automatic move. `ah roster checklist ship <sha>` and `ah ledger ship <sha>` record a ship.
- **The Sitrep** shows what is waiting on you, blocked, in progress, up next and completed. Work items carry a description
  written for a person (`ah work add "<title>" --body-file -`). In progress lists the members at work and the jobs running,
  and a reported or waiting row more than an hour old says it is stale.
- **A follow-up re-arms the exchange.** A plain Orchestrator follow-up to a member records the dispatch and puts its item back
  to dispatched.
- **A brief is delivered once.** A brief the member has read or reported on is not delivered to it again.

### Keeping members in bounds, and getting them back

- **Work-tree gate and launch rules.** Members write only inside their own work area. Member launch rules are on by default;
  `ah allow off` opts out. ah does not turn on Claude Code's sandbox for a Claude member: it runs under the sandbox setting of
  your own Claude Code settings. A Codex member started through its app-server runs in Codex's sandbox: `workspace-write` unless its
  launch asks for `read-only`, with no network either way. ah is silent in a session that is not part of a team.
- **Alarms.** ah tells you when someone is stuck, silent, overdue or idle while work waits. With herdr installed, an alarm
  shows as a herdr notification with no setup; a set `alarm.command` wins. A user alarm repeats about every 60 minutes while a
  problem lasts, and says when it cleared. `ah alarm test` shows which route it used. If automatic recovery stays paused for
  10 minutes, the Orchestrator gets one message naming the cause. A Claude member is reported blocked only when its screen
  shows a prompt.
- **A hung daemon is replaced.** `ahd heal` replaces the daemon only when it has proven a hang itself: no reply to four
  health probes, after watching it for at least a minute and a half. A daemon that answers, however slowly, is never
  touched. A write that gives up on a busy database and the Orchestrator's overdue timer start the heal in the background when the daemon does not answer;
  hooks never do. It restarts the daemon at most three times in 24 hours, and `ahd heal --force` (yours alone) skips
  that cap, never the proof. `ah roster doctor` shows what the last heal did. Not in this release: a heal for a daemon
  that answers its health check while it holds a database write open, and `ahd stop --heal` / `ahd restart --heal`.
- **Pause one member.** `ah roster pause-member <member>` (or `--team <T>` for every member) stops ahd's nudges, re-deliveries
  and alarms for that member until `ah roster resume-member`, which restarts its request clocks. Each member is told by mail.
  Unlike `ah roster quit`, it closes nothing.
- **Recovery.** After a crash or reboot, `ah roster resume --all` brings back every team you own. `ah roster quit` holds a team
  so it is not relaunched on its own. `ah roster dismiss <name>` closes a clean member, and dismissing a member or disbanding a
  team closes the briefs it still owed. `resume` works on a home that has no `run` directory yet, and `dismiss` counts a member
  branch merged with `--no-ff` into a pushed train as shipped. An Orchestrator restarted with `--agent` registers when its
  session starts, so the views show its state at once. The recovery sweep skips a member whose record the database refuses
  and goes on with the others.
- **Hooks run as a mod.** Wrangl's hooks are one mod module (`hooks/register.ts`), so Wrangl works where an organization manages
  Claude Code and mods still run. Where the managed settings set `allowManagedHooksOnly`, Wrangl needs a managed install by your
  administrator. See [Managed Claude Code](./README.md#managed-claude-code).
- **Standing decision rules.** A rule can be proposed and then accepted with your proof; a rule that changed since it was shown
  is refused.
- **A team in another repo.** When `--team` names a team whose home is in another repo, that repo supplies the member launch
  settings, the consent records and the member-allow switch (`ah allow list --team` reads it there too).

### Decision records (ADRs)

- **`ah adr` keeps durable decisions** in the state database: `add`, `show`, `list` (`--waiting`, `--governs`), `settle`,
  `supersede`, `deprecate`, `link` and `sync`. Each record keeps its own history.
- **Members see the decisions that govern their work.** Every member's rules block ends with the standing ADR line, a brief's
  footer names the accepted and proposed ADRs that govern its item, and the Orchestrator's session start lists the ADRs
  waiting on you.

### One database, with backups

- **ah keeps its state in one database,** `<ah home>/state/ah.db` (by default `~/.claude/ah2/state/ah.db`): teams, member
  sessions, mail and peer records, and also the gate log, the question log, tracked jobs, decision logs, checkpoints, consent
  asks, team holds, progress documents (`ah progress list|show`) and work-tree grants. If a team's hold cannot be read, the
  team is treated as held.
- **The hierarchy's state is in the database only.** State files left by an earlier build are copied in once by an import pass
  and not read again; state locks live under `<ah home>/state/locks`. `ah progress off|on <team>` is a database switch, and an
  old `.off` file is ignored. The QA job queue, the known-dirs index, usage rows, the ultra-gate, session roles, the
  permissions ledger, stall and overdue state, wake stamps, recovery records, archived holds and the watch timeline are tables
  of the database too; their old files are not imported. So are the recovery switch and the Codex trust pre-approvals, and a
  fresh home writes no fallback files. Every folder is recorded under one canonical path, so a folder reached through a symlink,
  or as both `/tmp` and `/private/tmp`, is one record. Read connections cache their prepared statements, and a retried write whose result was too large
  is answered from its record, not run again.
- **Backups are made for you.** The daemon takes a scheduled backup about every hour when something changed, and one before
  every database upgrade. `ah db backup`, `ah db list`, `ah db check` and `ah db restore` are the tools. A restore only prints
  a plan until you add `--apply`, and it refuses while the daemon is running.
- **A broken database says so.** If the database is missing or unreadable, `ah` stops with a plain message that points at
  `ah db restore`. `ah roster doctor` reports it.

### Seeing it

- **The terminal view** (`ahd tui`) shows the teams and each member's state, process id and work tree.
- **The web page** (`ahd ui start`) has Overview, Board, Graph, Timeline and Conversation tabs and needs no sign-in. A card
  waiting on you shows its question with an answer form, plus **Already done** and **No longer needed**, and the item's
  description, folded to a few lines with **More** (in herdr's Q&A too).
- **Wrangl inside the herdr desktop app.** `ah herdr install` adds a sidebar with an **Agents** tab and a **Wrangl** tab, and five
  views: Sitrep, Q&A, Board, Feed and Graph. Q&A, Board, Feed and Graph open in a desk column beside the terminals or each in
  its own window, and the Graph has a scrubber to look back over the run. Every wait on `ah` is bounded, and when `ah` does
  not answer the view says why, so it cannot stall herdr. A team can be dismissed from its row or its sitrep: one with nothing
  running goes at once, and one still working offers **Pause, then quit** (members save their work and the team can be resumed)
  or **Force quit**. `ah herdr install --uninstall` removes it. See
  [herdr-desktop/README.md](./herdr-desktop/README.md).
- **Under herdr,** `ah roster spawn-one` and `spawn-ad-hoc` take `--here` or `--tab <tab id>` to place a new member, and
  `ah roster create --yes` plans, launches and records a team in one call. A team can have members on the herdr desktop app
  and on herdr in a terminal at the same time.
- **Cost and timing.** `ah usage-report --team <name>` and `--fleet` show tokens per member or per team. `ah roster timing`
  shows how long each stage of an item took.
- **Processes.** `ah proc list --match <text>`, `ah proc wait <pid>…` and `ah proc stop <pid>…` find, wait for and stop the
  processes you started.

### Known issues

- **Capacity rules are not enforced.** The Orchestrator follows them; ah does not stop a spawn that breaks them.
- **Labelled backups pile up.** No verb removes a backup with a label (`pre-migrate-…`, `pre-restore`, or one you took with
  `--label`). Check `ah db list` and the size of `<ah home>/state/`.
- **The daemon can be heavy.** On a very busy home it can use a noticeable share of one CPU core and a lot of memory. This
  release reduced its memory use: in a soak test its heap fell from 310–505 MB to 196–245 MB, and it no longer keeps every
  mail delivery attempt and several copies of each exchange listing in memory (measured live, 57,000 cached attempt rows fell
  to 23). To do less work when nothing changes, the status band and the views now show a member's liveness up to 5 seconds
  old (it was 2), the band asks the daemon every 4 seconds (it was 2), and the daemon looks for new dispatches of a session
  that has none once a minute or as soon as one is written. A status document that nothing has changed is served again
  with its times rewritten, not computed again; one whose change that check missed is at most 60 seconds stale. More work is under way.
- **herdr desktop sidebar.** The **‹ main** button always goes back to the `main` layout, even if you normally use another one.
  The sidebar needs `ah` on the PATH the herdr app sees.
- **A deputy cannot be put on duty on a lane team** (refused with `duty-lane-team`).
- **Managed Claude Code gaps.** Under the mod, a subagent's stop hook cannot send a finished subagent back to work (it is logged
  only), `transcript_path` is worked out from where Claude Code keeps transcripts, and `permission_mode` is not passed to the
  hooks.

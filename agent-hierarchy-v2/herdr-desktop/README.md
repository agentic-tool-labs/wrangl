# Wrangl in Herdr desktop

This page is for people who use the Herdr desktop app and want to see their Wrangl teams in it. After reading it you
will be able to install the Wrangl sidebar, switch to it, and read and act on what it shows: who is working, what
waits on you, and how the work moves. Words you have not met yet are in the [Glossary](../docs/glossary.md).

The Wrangl sidebar lives in Herdr's left sidebar, sharing the agents list's place behind two tabs, **Agents** and
**Wrangl**. Each running team is a group, with its lanes nested under it, and each member is a row. Beside it, the
**Desk** holds four larger views: **Q&A**, **Board**, **Feed** and **Graph**. Each team also has its own Desk, with a
**Sitrep** tab added (see [A team's Desk](#a-teams-desk)).

Wrangl 2.0.0 is a beta, and so is this sidebar. If you have the older `ah` plugin (v1), keep it turned off while you
use Wrangl (see [Wrangl and ah v1](../README.md#ah2-and-ah-v1)).

## Install

The `wrangl` layout is built on the look Herdr got in 0.1.19, so it needs Herdr 0.1.19 or later.

Run this once, in a terminal:

```sh
ah herdr install
```

It copies the Wrangl mod and the `wrangl` layout into Herdr's home folder (`$HERDR_APP_HOME`, else
`~/.config/herdr-app`). It writes nothing else, and it never overwrites a mod it did not install or a file you
edited. The one exception is the layout: when a new `wrangl` layout ships, an edited one is replaced, and the old one
is kept beside it as `wrangl.json.bak-<time>`. Herdr picks up the new files by itself, so there is no restart.
A Herdr older than 0.1.19 gets the earlier `wrangl` layout; on Herdr 0.1.19 or later, start Herdr once, then run
`ah herdr install` again to get the new one.

To remove it again:

```sh
ah herdr install --uninstall
```

If you edited the `wrangl` layout and it has lost the Desk column, the install says so. To put the shipped layout
back (your edited one is kept as a backup beside it):

```sh
ah herdr install --replace-layout
```

**On Windows with WSL2 (beta):** run `ah herdr install` in a WSL terminal. It installs into the Windows Herdr home,
`<USERPROFILE>/.config/herdr-app`, unless `HERDR_APP_HOME` is set. The sidebar then runs `ah` in WSL through a shell
that has `~/.local/bin` on PATH. The steps and what is still manual are in
[Windows with WSL2](../docs/getting-started.md#windows-with-wsl2-and-herdr-desktop-beta).

**Herdr must be able to find `ah`.** The sidebar runs `ah` to read your teams. Herdr started from the Finder loads your
login shell's PATH. The installer links `ah` into `~/.local/bin` by default, and on macOS and Linux the sidebar looks
there when `ah` is not on Herdr's PATH. If `ah` is in neither place (for example after an install with another
`--prefix`), the sidebar says "ah is not on Herdr's PATH". The installer warns when its folder is not on PATH and says
how to fix it.

## Switch to the Wrangl layout

- **Into Wrangl:** press `ctrl-shift-l` to step through Herdr's layouts until you reach `wrangl` (it can take more than
  one press), or go there directly:

  ```sh
  herdr-app do layout.switch --name wrangl
  ```

  To give it one key, add a line to Herdr's `keys.json`: `"global": { "<your key>": "layout.switch:wrangl" }`.
- **Back:** the same way, with `ctrl-shift-l` or `herdr-app do layout.switch --name main`. The Wrangl layout has no
  button of its own for it.

## The sidebar

### Tab strip

- **Agents** shows Herdr's own agents list; **Wrangl** shows your teams. One is shown at a time, and the choice is kept
  across restarts.
- The **Desk** button shows or hides the Desk (see [The Desk](#the-desk)).
- The **…** menu has **Wrangl settings…**, and **Update to vX** when the Wrangl plugin carries a newer version of the
  mod. A dot on the **Wrangl** tab means an update is ready.

### Header

The mascot, **Wrangl**, and the **Needs you N** badge: questions waiting on you plus blocked rows. Click the badge to
open Q&A. Q&A and the Board count only the questions, as **Waiting on you N**.

### Team rows

Each team row shows:

- the team's name (`↳` marks a lane, nested under its parent team);
- its **goal**, when the team has one of its own, as a second, muted line under the name. Hover the row to read the
  whole goal, with its "done when" if it has one;
- the counts: `N needs you`, then `N working · N blocked`;
- an icon that opens the team's own Desk (see [A team's Desk](#a-teams-desk));
- on a top-level team, a **⋯** menu (below).

Click the icon, or press Enter on it, to open that team's Desk on its **Sitrep** tab.

A top-level team also has a **⋯** button beside the icon that opens the team's menu. It can
**Pin to top** (or **Unpin**) the team, **Move up** or **Move down** it among the pinned or the unpinned teams, and
**Collapse** it to its header line (or **Expand** it; the `▾`/`▸` at the row's left does the same), and, last,
**Dismiss** it (see [Dismiss a team](#dismiss-a-team)). A collapsed team
still shows its alerts, and its counts include its lanes. The order, pins and collapsed teams are kept per machine in
Herdr; the web UI and the TUI keep their own order.

### Member rows

Each member row shows a state mark, the member's name, what it is working on, and for how long.

A Sub-Orchestrator shows once. Its row sits at the head of its lane, under the member's own name, and the parent team
does not list it a second time. The status bar, the Desk totals and the Feed's Now strip count it once as well.

| Mark | State |
|---|---|
| spinner | **Working** |
| steady dot | **Running**: the Orchestrator is live and between turns |
| ! | **Blocked** |
| ring | **Idle** |
| × | **Gone** |
| ? | **No signal** |

The Orchestrator's own row shows **Working** with the spinner while its turn is open, and the steady **Running** dot
when it is at rest between turns, so a quiet Orchestrator never looks like a stuck spinner.

When exactly one live Herdr terminal belongs to the member, clicking the row focuses that terminal. Otherwise the row
is not clickable. The row of the terminal Herdr has focused is highlighted, and the highlight follows focus;
nothing is highlighted while focus is on a panel.

**Teams running in Herdr's terminal app (TUI).** A team whose members run in the Herdr TUI, not in this desktop app,
is listed under its own **In herdr TUI** header, after the desktop teams, and carries a **TUI** badge beside its name.
A member of such a team, in a team that is not itself a TUI one, carries the badge on its row. Its terminal is not in
this app, so clicking its row opens the member's page in your browser instead. If the web page is not running, the
click starts it; if it cannot be started, the status line says why.

### Alerts, other agents and the status line

- **Alert lines** start with `⚠`. Alerts meant only for the Orchestrator are left out, as on the
  [web page](../docs/web-ui.md).
- **Other agents** lists Herdr agents that are not Wrangl members, so nothing the built-in list showed is lost. Click
  one to focus it.
- **The status line** at the foot reads `ahd · N teams · updated <age>`, or says why it cannot read your teams (see
  [If something looks wrong](#if-something-looks-wrong)).

## A team's Desk

The icon on a team's row opens that team's own Desk, in a window. Tabs: **Sitrep** (where it opens), **Q&A**,
**Board**, **Feed** and **Graph**. Every tab shows only that team and its lanes, and the team pickers are hidden. A
lane's row opens a Desk for that lane alone. The window has a maximize button and **×** (or `esc`), but no dock button:
a team Desk is always a window. Open the icons of several teams and you get several Desks at once. Clicking the icon of
a team whose Desk is already open switches that window to **Sitrep** and keeps any answer you have not sent.

The **Sitrep** tab has five regions: **Waiting on you**, **Blocked**, **In progress**, **Up next** and **Completed**.
Each region shows at most 10 rows, then `+ N more`. A decision waiting on you has an **Answer in Q&A** link, which
switches the same window to its **Q&A** tab. **Dismiss** and **Rename** sit in the tab's toolbar.

## Dismiss a team

Open the dialog from **Dismiss** in a team row's **⋯** menu or the **Dismiss** button on a team Desk's **Sitrep** tab.

- A team with no running session is dismissed at once, and a notice says so.
- A team that is still working lists its running members, with any uncommitted or unmerged work found, and offers:
  - **Pause, then quit:** each member is asked to save its work and the team is put on hold so it can be resumed
    later; then the sessions close. While it pauses you can still force quit, or leave the team paused.
  - **Force quit:** close the sessions now.
  - **Cancel.**

Dismissing marks the team closed and deletes nothing. The Orchestrator's own session is never closed. To bring a team
back:

```sh
ah roster reopen <team>
ah roster resume --hold --team <team>
```

The second command is only for a team you paused.

## The Desk

This Desk shows all teams, and holds **Q&A** (with the count waiting on you), **Board**, **Feed** and **Graph** as
tabs. (For one team's Desk, see [A team's Desk](#a-teams-desk).) It opens in one of
two places, and it remembers which one you used last:

- **The side column** (the default), beside Herdr's Files and Changes panel. **⧉** moves the whole Desk to a window on
  the tab shown; **×** closes the column.
- **A window.** The dock button moves it back to the column, the maximize button makes it larger (and restores it),
  and **×** or `esc` closes it.

Older or edited layouts without the side column open the Desk as a window. Settings can replace such a layout (and
keep a backup).

### Q&A

Two tabs:

- **For you:** each question waiting on you, grouped by team, with the recommended answer already picked. Nothing is
  sent until you press **Send**, or pick a **Not needed** reason.
- **History:** the 20 newest entries across your running teams, newest first: questions that were answered, and the
  things you asked the Orchestrator. A row for something you asked shows how many replies it got; click it to open
  its thread. The thread shows your words, then the **Reply** that answered them directly, then the rest of that turn
  and anything said later, each under **Later reply** with its time. `esc` or **← History** goes back.
  Above the list, a search box and **Team**, **Time** (All time, Today, Last 7 days) and **State** (All, Answered,
  Not answered) menus narrow it. ahd does the search, over your questions and their replies only: answered decisions
  are not included. Typing searches after a short pause, `enter` at once, `esc` clears the box, **Clear** resets
  everything, and **Load more** fetches older matches. The choice lasts while the window is open.

### Board

The web page's Board columns across every running team: **Next**, **In progress**, **In review**, **Waiting on you**,
**Stuck** and **Done today**. Filters along the top: **Blocked only**, **Changes only**, an owner menu, and a chip per
running team and lane.

- A card in **Waiting on you** is a Q&A card: answer it right there with **Send** or **Not needed**.
- A work item's card opens its sheet: what the item is, its owner (with **Focus terminal** when exactly one live
  terminal is theirs) and the item's log.

### Feed

What is happening now, across your running teams:

- a **Now** strip at the top: who is working on what, working members first, then blocked ones;
- filter chips: one team at a time or all, one chip per kind of event, and **Internal** (off by default);
- then one stream, newest first and grouped by minute: briefs and reports, checklist moves, alerts, questions waiting
  on you, and member state changes seen while the Feed was open, with "N new since you looked".

A row whose member has a live terminal is a button: click it, or press Enter, to focus that terminal. Nothing in the
Feed sends anything.

### Graph

The web page's Map, one team at a time, with a tab per running team. The team, then its lanes, are drawn as packed
circles: streams holding members, a busy ring per member, message arcs between them (briefs solid, reports dashed) and
a dot per brief in flight. Under each map are its links in words: who messages whom, how much, and what is in flight.

Under the maps is a time scrubber: messages per minute over the run, the **Run**, **60 min**, **30 min** and **10 min**
windows, and a knob to drag back in time. `←` and `→` step a minute; End or **Now** returns to now. Arcs outside the
window fade, and the links count only that window's messages. Click a stream's circle to show that stream alone; the
crumb above it, or `esc`, goes back out. The Graph is read only.

## Status bar and the Needs-you drawer

- **Status bar:** a row under the terminals shows working and blocked counts across every team, the **Needs you**
  badge (click it to open Q&A) and the newest event: a member's state change or an alert. Herdr's own layout has no
  status row; its agent count is in the Agents heading, on the **Agents** tab.
- **Needs-you drawer:** a small tab on the right edge of the terminals shows the Needs you count. Hover it to slide out
  the teams that need you; click it to open Q&A. It hides when nothing needs you or when Q&A is showing in the Desk.
  Drag it to another edge if it is in the way.

## Settings and About

Open **Wrangl settings…** from the **…** menu. Settings are kept by Herdr, not in files.

| Section | What you can set |
|---|---|
| Layout | shown only when your layout has no Desk column: **Replace layout (keeps a backup)** |
| Sidebar | **Opens on**: the tab shown each time you switch to the Wrangl layout, Agents or Wrangl |
| Tab strip | show or hide the Desk button |
| Teams and lanes | **Lanes** nested or collapsed (header row only), and which teams the sidebar lists. A hidden team's questions still count in Needs you and Q&A |
| Refresh and alerts | **Refresh**: Live, or at most every 5 s, 15 s or 1 min. **Alarms as herdr notices**. **Auto-update Q&A**: off keeps what you are reading and offers "Updates available"; on replaces the list as new questions arrive |
| Where ah runs | **ah runs on**: Auto, This computer, or a named Herdr machine (and WSL on Windows, beta). Auto is this computer, except on Windows. **Link** shows how the sidebar reaches the daemon |
| Updates | the installed version against the Wrangl plugin's, **What's new**, **Update** or **Reinstall** (each runs `ah herdr install`, which keeps any mod file you edited; an edited layout is replaced when a new one ships, with the old one kept as `wrangl.json.bak-<time>`), **Check now** and **Auto-update** |
| About | the mascot, what Wrangl is, the mod and `ah` versions, and the repository address |

A check for updates runs when the Wrangl layout opens, then every 5 minutes.

## If something looks wrong

| The sidebar says | What to do |
|---|---|
| ah is not on Herdr's PATH | `ah` is not on Herdr's PATH and not in `~/.local/bin`. Put the folder that holds `ah` on your login shell's PATH, then log out and back in. Quitting Herdr is not the fix: that closes its sessions. |
| ahd not running | The sidebar retries by itself, waiting a little longer each time, up to 30 seconds. On this computer it never starts the daemon itself: run `ahd start`, or see [The daemon](../docs/daemon.md). |
| ah did not answer | The daemon is slow or busy. It retries by itself. |
| ah is stuck (restart ahd) | Run `ahd restart`. |

For anything else, start with `ah roster doctor` and [Troubleshooting](../docs/troubleshooting.md).

## For contributors

How the mod is built, how to preview it without Herdr, and its time limits are in [DEVELOPING.md](DEVELOPING.md).

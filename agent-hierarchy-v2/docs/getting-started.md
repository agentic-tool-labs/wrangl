# Getting started

This page is for someone installing Wrangl for the first time. Follow it from top to bottom and you will end with a
running team that has done a first job, in about ten minutes. Words you have not met yet are in the
[Glossary](glossary.md).

## 1. Check what you need

- Claude Code 2.1.289 or later.
- A .NET 10 SDK. Wrangl builds its program once on your machine. If you have none, the installer offers to install one
  just for Wrangl, in `~/.claude/ah2/dotnet`. It can only ask in a terminal; see
  [What you need](../README.md#what-you-need).
- A C toolchain for the build: the Xcode command line tools on macOS (`xcode-select --install`), or clang and the zlib
  development headers on Linux. The installer checks and prints the command for your system.
- macOS or Linux, or Windows 11 with WSL2 (beta; see [Windows with WSL2 and Herdr desktop](#windows-with-wsl2-and-herdr-desktop-beta)).
- Optional: herdr, a terminal multiplexer for coding agents, so each member gets its own pane. Without it Wrangl uses
  tmux if a tmux server is running, and plain terminal windows otherwise.
- Optional: [gitleaks](https://github.com/gitleaks/gitleaks).

Wrangl is in early testing: use it with caution, and only on work you have committed or backed up. See
[Early testing](../README.md) at the top of the README.

## 2. Turn off the older `ah` plugin, if you have it

Skip this step if you never installed `ah` (v1). Running v1 and Wrangl together runs every hook twice. Inside Claude
Code:

```
/plugin disable ah@agent-tools
```

Then restart Claude Code, or run `/reload-plugins`. If v1 still answers in one project, look in that repository's
`.claude/settings.json`: an `enabledPlugins` entry for `ah@agent-tools` turns it back on there. To go back to v1 later,
see [Wrangl and ah v1](../README.md#ah2-and-ah-v1).

## 3. Install Wrangl

In a terminal:

```
curl -fsSL https://raw.githubusercontent.com/agentic-tool-labs/wrangl/main/install.sh | bash
```

It shows its plan and asks before it changes anything, installs the `wrangl` plugin into Claude Code, and builds and
links the `ah` and `ahd` commands. To read the script before you run it, or to see what each step prints, see
[Install with one command](../README.md#install-with-one-command).

Or step by step, inside Claude Code:

```
/plugin marketplace add agentic-tool-labs/wrangl
/plugin install wrangl@wrangl
/wrangl:hierarchy install
```

`/wrangl:hierarchy install` asks three questions: where to link the commands (default `~/.local/bin`), whether a
plugin update may rebuild the program in the background (default yes), and whether to start the daemon at login
(default no). Then it shows the installer's plan, and writes nothing until you agree. The details, and the terminal
form of the same installer, are in [Install step by step](../README.md#install-step-by-step).

Check the build. In a new terminal, or in Claude Code with a leading `!`:

```
ahd --version
```

It prints `ahd 2.0.117 (contract 1)`. If the terminal says `ahd` is not found, add the folder the installer printed (by
default `~/.local/bin`) to your `PATH`.

Optional: if you run `scripts/install.sh` yourself in a terminal, it can also add Claude Code allow rules so the
Orchestrator runs team commands without asking you each time. Nothing is added unless you agree. See
[Lifecycle permissions](lifecycle-permissions.md) for exactly what they allow.

## 4. Turn the hierarchy on

```
/wrangl:hierarchy init
```

It asks two things:

- **Where the setting applies:** **user** (every repository) or **project** (this repository only; the file can be
  committed).
- **How hand-offs work:** `auto` (the Orchestrator moves work between roles and tells you) or `confirm` (it asks you
  before each hand-off to a reasoning role). Change it any time with `/wrangl:hierarchy flow auto` or
  `/wrangl:hierarchy flow confirm`.

When it finishes, run `/clear` or start a new session. The Orchestrator's instructions load when a session starts, so
the session you ran `init` in does not follow them yet.

Check everything, in a terminal inside the repository:

```
ah roster doctor --brief
```

It prints one line per check and changes nothing. No line should start with `red`, and the `config` line should read
`ok config`. A `red` line names its own fix; if it does not make sense, look it up in
[Troubleshooting](troubleshooting.md).

## 5. Choose your team

With no roster yet, `/wrangl:hierarchy init` hands you on to the `/wrangl:agent-roster` wizard. It asks which roles you
want and which model each one runs. If you finished the wizard, go to step 6.

To skip the wizard, or to add a member later, use `add`. Each line adds one member to the roster you have, or starts a
roster for this repository if you have none:

```
/wrangl:agent-roster add --role architect
/wrangl:agent-roster add --role implementor
/wrangl:agent-roster add --role reviewer
```

The roster is only a template: changing it starts nothing. Setting the model per member, and keeping several rosters,
are in [Rosters](rosters.md). To add roles of your own, see [Custom roles](custom-roles.md).

## 6. Start the team

Say it in plain words to the Orchestrator: "set up my team". The `/wrangl:agent-team` skill asks how to lay out the
panes, then starts a session for each member on the roster.

Check that they are up:

```
ah roster teams
ah roster status --plain
```

`ah roster teams` lists your teams. `ah roster status --plain` shows each team's members and what they are doing.

## 7. Say what the team is for (optional)

Tell the Orchestrator the goal in one sentence, for example: "our goal is a working login page, done when the login
tests pass". It records your words as the **team goal**. Every member sees the goal at the start of its session and
with each brief. The goal is guidance: nothing is refused because of it. To see it:

```
ah rules goal --team <name>
```

## 8. Give it a job

Describe the change you want. A typo or a config edit the Orchestrator does itself. For a real change it:

1. asks the **Architect** for a design (a spec),
2. gives the spec to the **Implementor**, who builds it,
3. sends the result to the **Reviewer**, who checks it, and
4. merges it after the tests pass. [Shipping work](shipping.md) has the details.

Each hand-off is a written **brief**, kept as a file in `.claude/ah2/msgs/` so it survives a crash. You will see lines
like `[hierarchy-msg 20261105-060918-jz6b]` in the conversation; that is normal. It names the brief.

To watch the work:

| Command | What opens |
|---|---|
| `ahd ui` | the [web page](web-ui.md) in your browser; press Ctrl-C in the terminal to close it |
| `ahd tui` | the [terminal view](tui.md), read-only, good for a second pane |

To run a whole plan or a list of GitHub issues without sitting in front of it, use `/wrangl:pipeline`
([Shipping work](shipping.md#pipeline)).

## 9. Finish

When the work is merged, ask the Orchestrator to wrap up the stream and dismiss the team. `/wrangl:agent-team disband`
shows a plan, asks you, and then closes the member sessions. Your conversations are kept. In the herdr desktop app you
can also dismiss a team from its row in the sidebar ([herdr desktop](../herdr-desktop/README.md)).

To forget the team's records but leave the sessions running:

```
ah roster untrack --all --keep-sessions --commit
```

## You now have

- Wrangl installed and checked with `ah roster doctor --brief`.
- A roster that says which roles you want.
- A running team that has taken a job from brief to review.

## Windows with WSL2 and Herdr desktop (beta)

**Status: beta.** Wrangl is built and tested on macOS. One user reported it working on Windows 11 with WSL2 Ubuntu 22.04,
after manual workarounds on 2.0.98. The fixes in 2.0.99 that remove those workarounds are not yet confirmed on Windows.
If something here does not match what you see, please
[open an issue](https://github.com/agentic-tool-labs/wrangl/issues) with the output of `ah roster doctor --brief`.

### What runs where

- **Inside WSL2:** Claude Code, `ah`, `ahd` and Wrangl itself. Follow steps 1 to 4 above in a WSL terminal. There is no
  Windows build of Wrangl.
- **On Windows:** the [Herdr desktop app](../herdr-desktop/README.md), which gives each member a pane and shows the
  Wrangl sidebar. Install Herdr on Windows the usual way; `ah` looks for it in
  `%LOCALAPPDATA%\Programs\herdr-app`.

### Install

1. In a WSL terminal, run the installer from step 3:

   ```
   curl -fsSL https://raw.githubusercontent.com/agentic-tool-labs/wrangl/main/install.sh | bash
   ```

   When it finds Windows Herdr, it prints `Windows Herdr found: ah will use <path>`. When you answer its questions at
   the terminal, it then asks whether to add Wrangl to Herdr desktop (default no); with `--yes`, or without a
   terminal, it only prints the command. Either way, the next step covers it.

2. Add the Wrangl sidebar to Herdr. In a WSL terminal:

   ```
   ah herdr install
   ```

   In WSL this installs into the **Windows** Herdr folder, `<USERPROFILE>/.config/herdr-app`, not into your Linux
   home, and prints the folder it used with `(Windows home)` after it. To install somewhere else, set `HERDR_APP_HOME`
   to an absolute path first.

3. In Herdr on Windows, open **Wrangl settings…** from the **…** menu and check **ah runs on**. Auto picks the one
   Herdr machine, else WSL. If it does not say WSL, choose **WSL**.

### What Wrangl does by itself

- It finds `herdr-app.exe` under `%LOCALAPPDATA%\Programs\herdr-app` when no `herdr-app` is on your WSL `PATH`. A
  `herdr-app` on `PATH` is used first.
- It handles the machine prefix Herdr puts on ids when you ask from WSL (`wsl/t12`), so members get panes.
- The sidebar runs `ah` and `ahd` through a shell that has `~/.local/bin` on `PATH`. You need no `sudo` links.
- When a member could not get a pane, a spawn says so in one warning line, and the member still works.
  `ah roster move <member> --new-tab` gives it a pane.

### What you still do by hand

- **The live Desk.** `ahd` opens its link to the sidebar only for a terminal you started, so Herdr on Windows cannot
  start it. When Settings says so, run this once in a WSL terminal:

  ```
  ahd ui start --no-open
  ```

  Until then the Desk still works, but polls instead of streaming.
- **WSL localhost forwarding.** If Settings shows `127.0.0.1:<port> not reachable from Windows`, WSL
  localhost forwarding is off. The Desk keeps polling through `ah`.

### Check it

Inside a terminal in Herdr, run:

```
ah roster doctor --brief
```

The `herdr-app` line shows only in a Herdr terminal. `ok` means the app answers; when it names a prefix such as `wsl/`,
`ah` is translating ids. A `warn` that says `members start with no pane` means `herdr-app` did not answer. Check that
Herdr is running and installed under the usual folder, `%LOCALAPPDATA%\Programs\herdr-app`; when the `.exe` is missing
there, the line names that folder. Or put `herdr-app` on your WSL `PATH`.

### Known problems

- A launch that fails can leave an empty tab in Herdr. Close it by hand.
- The live Desk link is not automatic from Herdr on Windows (see above).

## Where next

| I want to | Read |
|---|---|
| understand the pieces | [How it works](how-it-works.md) |
| look up a word | [Glossary](glossary.md) |
| set models, or keep several rosters | [Rosters](rosters.md) |
| look up a command | [CLI reference](cli-tools.md) |
| move to a new release with a live team | [Upgrading](upgrading.md) |
| get a team back after a crash | [Recovery](recovery.md) |
| fix something | [Troubleshooting](troubleshooting.md) |

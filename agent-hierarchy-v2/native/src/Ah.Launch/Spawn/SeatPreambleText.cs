namespace Ah.Launch;

/// <summary>
/// The fixed prose <c>ah rules directive</c> prints ahead of the unmodified Orchestrator directive for a seat that is not Claude Code: each
/// Claude tool the directive names, read as its <c>ah</c> form (orch-seat S4). The Claude hook path never emits it.
/// </summary>
internal static class SeatPreambleText
{
    internal static readonly string Text = string.Join(
        '\n',
        "TOOL MAPPING — this Orchestrator seat is not Claude Code. The directive below is the Claude Orchestrator's, unmodified: read every Claude tool it names through this mapping.",
        "- **`ah` calls.** Run each `ah` call as its own plain command, with `--cwd <abs cwd>`: no `&&`, `;`, pipe or subshell around it.",
        "- **Dispatch.** This seat runs with `dispatch: peers`. Every role is a peer session; a native subagent of your harness never counts as a team member.",
        "- **`Agent(...)`** → `ah roster spawn-ad-hoc <role>`, then brief the name it prints with `ah msg send`.",
        "- **`SendMessage`** → `ah msg send <name@team> --ref <id>` (or `--text <s>`).",
        "- **`ListAgents`** → `ah roster teams --members`.",
        "- **`AskUserQuestion`** → ask the user in your own UI; record the question with `ah msg decision park --header <h> --question <q> --option <label> --option <label> --default <d>` and the user's answer with `ah msg decision answer <id> --choice <letter>`.",
        "- **`PushNotification`** → your harness's own notifier, if it has one; optional.",
        "- **`Skill(skill:\"wrangl:<x>\")` / `/wrangl:<x>`** → read `skills/<x>/SKILL.md` under the plugin root (`ahd where` prints it as `plugin.root`) and follow it.",
        "- **`CronCreate`** → none: `ahd` is the timer, and its events reach you through your harness's mail poll.",
        "- **Compaction** → any loss of your context: reload this text (`ah rules directive`), then read the session-start state.",
        "- **Session-start state.** A Claude seat gets a HIERARCHY STATE block and the checklist at start; you do not. At start and after any context loss run `ah roster whoami`, `ah roster teams`, `ah roster status --plain`, `ah roster checklist show` and `ah msg next --peek`.");
}

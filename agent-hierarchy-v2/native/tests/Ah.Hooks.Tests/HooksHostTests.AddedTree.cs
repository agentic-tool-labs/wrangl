using Ah.Core.Json;
using Ah.Hierarchy.StateCalls;

namespace Ah.Hooks.Tests;

/// <summary>ah2-1372 Part B: the Bash PostToolUse unit records a tree the member added under <c>.claude/worktrees/</c> in its row.</summary>
public sealed partial class HooksHostTests
{
    /// <summary>State calls whose <c>UpdateTeam</c> applies the mutate to <see cref="Doc"/> and records the call; anything else goes to the inner calls.</summary>
    public class CapturingTeamUpdate : System.Reflection.DispatchProxy
    {
        internal IHierarchyStateCalls? Inner { get; set; }

        internal JsonValue Doc { get; set; }

        internal List<(string Dir, string? Team)> Calls { get; } = [];

        internal bool Throws { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "UpdateTeam" && args is [string dir, var team, Func<JsonValue, TeamFileOutcome?> mutate, ..])
            {
                Calls.Add((dir, team as string));
                if (Throws)
                {
                    throw new InvalidOperationException("the store refused");
                }

                var outcome = mutate(Doc);
                if (outcome?.Record is { } written)
                {
                    Doc = written;
                }

                return new Ah.Abstractions.StateUpdateResult(outcome is not null, new Ah.Abstractions.StateResult(true, ReadOnlyMemory<byte>.Empty));
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
            {
                throw e.InnerException;
            }
        }
    }

    private static readonly string OtherRow = "{\"name\":\"impl-2\",\"role\":\"implementor\",\"session_id\":\"sess-2\",\"tmp\":\"/t/other\",\"added_trees\":[\"/r/.claude/worktrees/q\"]}";

    /// <summary>The own-tree rig (impl-1 is this session) with its git repo <c>src</c>, and state calls that capture <c>UpdateTeam</c> on a two-row record.</summary>
    private static (Rig Rig, CapturingTeamUpdate Calls, Func<GateServices> Services) AddedTreeRig(JsonValue? impl1 = null)
    {
        var (rig, _) = OwnTreeRig();
        var proxy = System.Reflection.DispatchProxy.Create<IHierarchyStateCalls, CapturingTeamUpdate>();
        var calls = (CapturingTeamUpdate)(object)proxy;
        calls.Inner = rig.Services.Hierarchy.StateCalls;
        calls.Doc = JsonText.Parse("{\"version\":1,\"members\":[" + (impl1 is { } row ? JsonText.Stringify(row, 0) : "{\"name\":\"impl-1\",\"role\":\"implementor\",\"session_id\":\"sess-1\"}") + "," + OtherRow + "]}");
        var services = rig.Services with { Hierarchy = rig.Services.Hierarchy with { StateCalls = proxy } };
        return (rig, calls, () => services);
    }

    private static string AddedBash(Rig rig, string command, string eventName = "PostToolUse", string session = "sess-1") =>
        "{\"hook_event_name\":\"" + eventName + "\",\"session_id\":\"" + session + "\",\"cwd\":\"" + rig.Sandbox.Root + "/proj\",\"tool_use_id\":\"toolu_9\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\""
        + command + "\"},\"tool_response\":{\"stdout\":\"\",\"stderr\":\"\",\"interrupted\":false}}";

    private static JsonValue RowOf(JsonValue doc, string name) =>
        doc.Member("members")!.Value.AsArray().First(m => m.Member("name") is { IsText: true } n && n.AsString() == name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASuccessfulWorktreeAddUnderClaudeWorktreesLandsInTheCallersRowOnly(bool relative)
    {
        var (rig, calls, services) = AddedTreeRig();
        var src = rig.Sandbox.Root + "/src";
        var tree = src + "/.claude/worktrees/x";
        GitIn(src, "worktree", "add", "-q", "--detach", tree, "HEAD");

        var outcome = rig.Run("posttooluse-merge-record", AddedBash(rig, "git -C " + src + " worktree add " + (relative ? "-b feat .claude/worktrees/x" : tree)), services: services);

        Assert.Equal(string.Empty, Text(outcome));
        Assert.Equal(HierDir(rig), Assert.Single(calls.Calls).Dir);
        Assert.Equal("tm", calls.Calls[0].Team);
        var listed = RowOf(calls.Doc, "impl-1").Member("added_trees")!.Value.AsArray();
        Assert.Equal(Ah.Core.Text.PathGuard.RealPath(tree, strict: true), Assert.Single(listed).AsString());
        Assert.Equal(OtherRow, JsonText.Stringify(RowOf(calls.Doc, "impl-2"), 0));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("outside")]
    [InlineData("missing")]
    [InlineData("no-member")]
    public void NegativeAFailedAddOrAPathOutsideClaudeWorktreesNeverCallsUpdateTeam(string shape)
    {
        var (rig, calls, services) = AddedTreeRig();
        var src = rig.Sandbox.Root + "/src";
        var tree = src + (shape == "outside" ? "/wt/z" : "/.claude/worktrees/x");
        if (shape != "missing")
        {
            GitIn(src, "worktree", "add", "-q", "--detach", tree, "HEAD");
        }

        rig.Run(
            "posttooluse-merge-record",
            AddedBash(rig, "git -C " + src + " worktree add " + tree, shape == "failed" ? "PostToolUseFailure" : "PostToolUse", shape == "no-member" ? "sess-9" : "sess-1"),
            services: services);

        Assert.Empty(calls.Calls);
    }

    [Fact]
    public void NegativeAnUpdateTeamThatThrowsIsLoggedAndTheToolCarriesOn()
    {
        var (rig, calls, services) = AddedTreeRig();
        calls.Throws = true;
        var src = rig.Sandbox.Root + "/src";
        GitIn(src, "worktree", "add", "-q", "--detach", src + "/.claude/worktrees/x", "HEAD");

        var outcome = rig.Run("posttooluse-merge-record", AddedBash(rig, "git -C " + src + " worktree add " + src + "/.claude/worktrees/x"), services: services);

        Assert.Equal(string.Empty, Text(outcome));
        Assert.Single(calls.Calls);
        Assert.Contains(rig.Errors.Records, r => r.Message.Contains("the store refused", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMutateKeepsOneEntryPerPathAndTheNewestThirtyTwo()
    {
        var doc = JsonText.Parse("{\"members\":[{\"name\":\"impl-1\",\"session_id\":\"sess-1\"}," + OtherRow + "]}");
        for (var i = 0; i < 33; i++)
        {
            doc = Ah.Hooks.Gates.SoftRules.WithAddedTree(doc, "impl-1", "sess-1", "/r/.claude/worktrees/t" + i)!.Record!.Value;
        }

        var listed = RowOf(doc, "impl-1").Member("added_trees")!.Value.AsArray().Select(e => e.AsString()).ToList();
        Assert.Equal(32, listed.Count);
        Assert.Equal("/r/.claude/worktrees/t1", listed[0]);
        Assert.Equal("/r/.claude/worktrees/t32", listed[^1]);
        Assert.Equal(OtherRow, JsonText.Stringify(RowOf(doc, "impl-2"), 0));

        // the same path again, a row now held by another session, and a row that is gone: no change
        Assert.Null(Ah.Hooks.Gates.SoftRules.WithAddedTree(doc, "impl-1", "sess-1", "/r/.claude/worktrees/t32"));
        Assert.Null(Ah.Hooks.Gates.SoftRules.WithAddedTree(doc, "impl-1", "sess-9", "/r/.claude/worktrees/new"));
        Assert.Null(Ah.Hooks.Gates.SoftRules.WithAddedTree(doc, "impl-3", "sess-1", "/r/.claude/worktrees/new"));
    }
}

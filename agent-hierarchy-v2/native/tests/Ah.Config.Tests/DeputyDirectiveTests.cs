namespace Ah.Config.Tests;

/// <summary>The Deputy-Chief's directive: the Orchestrator's lines minus the user-facing ones, plus what the deputy may not do.</summary>
public sealed class DeputyDirectiveTests
{
    private static readonly string[] OrchestratorLines =
    [
        "Agent hierarchy ACTIVE. You are the Orchestrator of this team.",
        "0. Handoff gate — ask the user.",
        "1. Gate: binds the top-level Orchestrator only.",
        "6. Review loop — findings still open after that → escalate to Ultra-Advisor, not another loop, then surface its verdict to the user.",
        "7. Ultra-Advisor — escalation apex.",
        "9. Friction loop (first-class) — report it.",
        "10. Flow control — handoffs are auto.",
        "Decide operational calls yourself; never ask the user.",
    ];

    [Fact]
    public void TheDeputyIsToldItsRefusedVerbsThatOrdersComeThroughItAndThatItShipsNothing()
    {
        var text = DirectiveText.DeputyLines(OrchestratorLines);

        foreach (var verb in new[] { "quit", "stop", "disband", "untrack", "adopt", "duty", "lane-caps", "resume", "create" })
        {
            Assert.Contains(verb, DirectiveText.DeputyDutyLine, StringComparison.Ordinal);
        }

        Assert.Contains(DirectiveText.DeputyDutyLine, text, StringComparison.Ordinal);
        Assert.Contains("orders to the team come through you", text, StringComparison.Ordinal);
        // ah2-780: like the chief, still subordinate to it
        Assert.Contains("On duty you are like the chief, still subordinate to it: you do what the chief does", text, StringComparison.Ordinal);
        // ah2-746, ah2-780: on duty it merges, tags, pushes and ships as the chief does; off duty it does none of it
        Assert.Contains("You may merge and tag as the chief does on the team's branches", text, StringComparison.Ordinal);
        Assert.Contains("You push, run a ship batch and start and close a pipeline run as the chief does.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("You never push", text, StringComparison.Ordinal);
        Assert.DoesNotContain("never push, merge, tag", text, StringComparison.Ordinal);
        Assert.Contains("Off duty you are an ordinary member: you run no owner verbs, merge no member's branch, create no tag, push nothing and ship nothing.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("0. Handoff gate", text, StringComparison.Ordinal);
        Assert.DoesNotContain("10. Flow control", text, StringComparison.Ordinal);
        Assert.DoesNotContain("surface its verdict to the user", text, StringComparison.Ordinal);
    }

    // deputy-briefs Part A: the brief line follows the duty line once, in the intact and the cut-down directive
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDeputyBriefsTheChiefInBatchesAndParksItsQuestions(bool intact)
    {
        IReadOnlyList<string> input = intact ? OrchestratorLines : OrchestratorLines.Where(l => !l.StartsWith("0. Handoff gate", StringComparison.Ordinal)).ToList();
        var lines = DirectiveText.DeputyLines(input).Split('\n');

        var at = Array.IndexOf(lines, DirectiveText.DeputyBriefLine);
        Assert.Single(lines, l => l == DirectiveText.DeputyBriefLine);
        Assert.Equal(DirectiveText.DeputyDutyLine, lines[at - 1]);
        foreach (var part in new[] { "open.md", "--kind note", "BRIEF ", "30 min", "8 or more" })
        {
            Assert.Contains(part, DirectiveText.DeputyBriefLine, StringComparison.Ordinal);
        }

        Assert.Contains("a `fallback` delivery line for a BRIEF note is not followed", DirectiveText.DeputyBriefLine, StringComparison.Ordinal);
        // the fallback exception is the brief's alone: it must not spread to QUESTION: notes or reports
        Assert.All(lines.Where(l => l != DirectiveText.DeputyBriefLine), l => Assert.DoesNotContain("fallback", l, StringComparison.Ordinal));
        Assert.All(lines, l => Assert.DoesNotContain("QUESTION [", l, StringComparison.Ordinal));
        Assert.Contains("waiting-user", DirectiveText.DeputyDutyLine, StringComparison.Ordinal);
    }

    // ah2-510 L6: the same Orchestrator lines, rewritten for a sub-orchestrator
    [Fact]
    public void ASubOrchestratorIsToldItMayParkAPickOnNeedsYouAndTheOrchestratorLineIsUnchanged()
    {
        var text = DirectiveText.SubOrchestratorLines(OrchestratorLines);

        Assert.Contains("A pick inside your charter may be parked on Needs-you with `ah roster checklist set <item> --state waiting-user", text, StringComparison.Ordinal);
        Assert.Contains("the answer comes to you and your parent", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Decide operational calls yourself; never ask the user.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeARewordedAnchorCutsTheDeputyDirectiveToItsDutyLines()
    {
        var text = DirectiveText.DeputyLines(OrchestratorLines.Where(l => !l.StartsWith("0. Handoff gate", StringComparison.Ordinal)).ToList());

        Assert.Contains(DirectiveText.DeputyDutyLine, text, StringComparison.Ordinal);
        Assert.DoesNotContain("1. Gate:", text, StringComparison.Ordinal);
    }
}

using Ah.Core.Json;
using Ah.TestKit;

namespace Ah.Hierarchy.Tests;

/// <summary>b630: a labelled goal and acceptance count as stated intent; what only looks like a label does not.</summary>
public sealed class IntentLabelTests
{
    private const string Ok = "\nAcceptance: tests pass.\n";

    [Theory]
    [InlineData("**Goal:** ship X" + Ok, "")]
    [InlineData("**Goal**: ship X" + Ok, "")]
    [InlineData("## [1] goal: ship X" + Ok, "")]
    [InlineData("[1] goal: ship X" + Ok, "")]
    [InlineData("## Goal\n\nShip X.\n\n## Acceptance criteria\n- tests pass\n", "")]
    [InlineData("## [0] tldr\n- [1] goal: \n- [2] context: \n- [5] acceptance: \n- [6] want_back: \n\n## [1] goal\n- none\n\n## [5] acceptance\n- none\n", "goal,acceptance")]
    [InlineData("Goal: none" + Ok, "goal")]
    [InlineData("Goal: TBD" + Ok, "goal")]
    [InlineData("Goal:" + Ok, "goal")]
    [InlineData("Goal:\n- none" + Ok, "goal")]
    [InlineData("- Goal:\n- ship X" + Ok, "goal")]
    [InlineData("## Goal\n## Context\nText." + Ok, "goal")]
    [InlineData("## Goal\n[2] context\nText." + Ok, "goal")]
    [InlineData("Goal\nship X" + Ok, "goal")]
    [InlineData("Non-goals: Y" + Ok, "goal")]
    [InlineData("The goal is to ship X" + Ok, "goal")]
    [InlineData("Goalkeeper: Z" + Ok, "goal")]
    [InlineData("```\nGoal: ship X\n```" + Ok, "goal")]
    public void OnlyALabelWithTextFillsItsKey(string body, string missing)
    {
        var c = new UnitCase("intent", new JsonObject { ["args"] = new JsonArray { new JsonObject { ["text"] = body } } });

        var result = HierarchyTableFns.Dispatch("lib-hier", "missingIntent", c, UnitSandbox.Create());

        Assert.Equal(missing, string.Join(',', result!.Value.AsArray().Select(static m => m.AsString())));
    }
}

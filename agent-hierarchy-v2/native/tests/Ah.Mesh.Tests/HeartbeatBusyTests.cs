using Ah.Abstractions;
using Ah.TestKit;

namespace Ah.Mesh.Tests;

/// <summary>ah2-1343: a heartbeat is best-effort, so a busy database writes nothing and does not throw; any other failure still throws.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class HeartbeatBusyTests
{
    /// <summary>A state writer whose every call fails with the given code.</summary>
    private sealed class FailingWriter(string code) : IStateWriter
    {
        internal List<string> Ops { get; } = [];

        public StateResult Invoke(string domain, string op, ReadOnlyMemory<byte> argsJson, RequestContext context, StateCallOptions? options = null)
        {
            Ops.Add(domain + "." + op);
            return new StateResult(false, ReadOnlyMemory<byte>.Empty, "database busy for 1 s; another writer holds the write lock", code);
        }

        public StateUpdateResult Update(string domain, StateUpdatePlan plan, RequestContext context, StateCallOptions? options = null) => throw new NotSupportedException();
    }

    private static IMailbox MailboxWith(IStateWriter writer)
    {
        var sandbox = UnitSandbox.Create();
        var vars = new Dictionary<string, string> { ["HOME"] = sandbox.Home, ["AH_HOME"] = sandbox.Root + "/ah" };
        var fx = MeshFixture.Create(vars, DateTimeOffset.Parse("2026-01-01T12:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture), sandbox.Root);
        return MeshModule.CreateMailbox(fx.Files, fx.Environment, fx.Clock, new SequenceRandom(), fx.Hierarchy, fx.Roster, writer);
    }

    [Fact]
    public void ABusyHeartbeatReturnsWithoutThrowing()
    {
        var writer = new FailingWriter("busy");

        MailboxWith(writer).WriteHeartbeat("/box", "claude-mod", "s-1", 5000);

        Assert.Equal(["mailbox.heartbeat"], writer.Ops);
    }

    [Theory]
    [InlineData("op_failed")]
    [InlineData("bad_request")]
    public void NegativeANonBusyHeartbeatFailureStillThrows(string code)
    {
        var mailbox = MailboxWith(new FailingWriter(code));

        _ = Assert.ThrowsAny<IOException>(() => mailbox.WriteHeartbeat("/box", "claude-mod", "s-1", 5000));
    }
}

using System.Net.Sockets;
using System.Text;
using Ah.Abstractions;

namespace Ah.Platform.Tests;

/// <summary>Which Linux peer gets a pid: the rule as a pure function, the real socket, and the rejection row that carries the reason.</summary>
public sealed class PeerIdentityTests : IDisposable
{
    private const uint Me = 1000;

    private readonly string _root = Directory.CreateTempSubdirectory("peer-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Status(string nsPidLine) => $"Name:\tx\nPid:\t4242\n{nsPidLine}\nThreads:\t1\n";

    [Fact]
    public void TheDaemonsOwnUserInItsOwnNamespaceGetsItsPid()
    {
        var reading = PeerIdentity.Decide(4242, Me, Me, _ => Status("NSpid:\t4242"));
        Assert.Equal(4242, reading.Pid);
        Assert.Null(reading.Reason);
    }

    [Fact]
    public void AnotherUserGetsNoPid()
    {
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonOtherUser), PeerIdentity.Decide(4242, 1001, Me, _ => Status("NSpid:\t4242")));
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonOtherUser), PeerIdentity.Decide(4242, 0, Me, _ => Status("NSpid:\t4242")));
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonOtherUser), PeerIdentity.Decide(4242, 65534, Me, _ => Status("NSpid:\t4242")));

        // The uid is checked first: a peer of another user is not looked up in /proc at all.
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonOtherUser), PeerIdentity.Decide(0, 0, Me, _ => throw new InvalidOperationException("status was read")));
    }

    [Fact]
    public void ARootDaemonAcceptsARootPeer()
    {
        Assert.Equal(4242, PeerIdentity.Decide(4242, 0, 0, _ => Status("NSpid:\t4242")).Pid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void APidTheDaemonCannotSeeOrInitGetsNoPid(int pid)
    {
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonNotVisible), PeerIdentity.Decide(pid, Me, Me, _ => throw new InvalidOperationException("status was read")));
    }

    [Theory]
    [InlineData("NSpid:\t4242\t1")]
    [InlineData("NSpid:\t4243")]
    [InlineData("NSpid:")]
    [InlineData("NStgid:\t4242")]
    [InlineData("NSpid:\t4242\nNSpid:\t4242")]
    [InlineData("NSpid:\t04242")]
    public void APeerWhoseOwnPidIsNotThatOneNumberGetsNoPid(string nsPidLine)
    {
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonNestedNamespace), PeerIdentity.Decide(4242, Me, Me, _ => Status(nsPidLine)));
    }

    [Fact]
    public void AnUnreadableStatusGetsNoPid()
    {
        Assert.Equal(new PeerReading(null, PeerIdentity.ReasonNestedNamespace), PeerIdentity.Decide(4242, Me, Me, _ => null));
    }

    [Fact]
    public void TheRealSocketNamesThisProcess()
    {
        var path = Path.Join(_root, "s");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        client.Connect(new UnixDomainSocketEndPoint(path));
        using var accepted = listener.Accept();

        var reading = new PeerIdentity().Read(accepted);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Assert.Equal(Environment.ProcessId, reading.Pid);
            Assert.Null(reading.Reason);
            Assert.Equal(Environment.ProcessId, new PeerIdentity().PeerPid(accepted));
        }
        else
        {
            Assert.Equal(default, reading);
        }
    }

    [Fact]
    public void ARejectionRowHasNoReasonFieldUnlessThereIsAReason()
    {
        var path = Path.Join(_root, "rejected.jsonl");
        var log = new RejectionLog(PlatformModule.CreateIo(null).Clock, path, new RawFileWriter(), new RecordAppender());

        log.Record(new RejectionRecord("POST", "/v1/a", 403, "anonymous", "m", null, 7, "1", null));
        log.Record(new RejectionRecord("POST", "/v1/b", 403, "anonymous", "m", null, null, "1", null, PeerIdentity.ReasonOtherUser));

        var rows = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, rows.Length);
        Assert.DoesNotContain("peer_reason", rows[0], StringComparison.Ordinal);
        Assert.EndsWith("\"path\":\"/v1/a\",\"status\":403,\"code\":\"anonymous\",\"message\":\"m\",\"field\":null,\"peer_pid\":7,\"client_version\":\"1\",\"caller\":null}", rows[0], StringComparison.Ordinal);
        Assert.EndsWith($"\"peer_pid\":null,\"client_version\":\"1\",\"caller\":null,\"peer_reason\":\"{PeerIdentity.ReasonOtherUser}\"}}", rows[1], StringComparison.Ordinal);
    }
}

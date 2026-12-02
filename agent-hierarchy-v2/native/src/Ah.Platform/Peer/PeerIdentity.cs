using System.Globalization;
using System.Net.Sockets;
using Ah.Abstractions;
using Ah.Platform.Interop;

namespace Ah.Platform;

/// <summary>
/// The connector of an accepted Unix socket. macOS answers <c>getsockopt(SOL_LOCAL, LOCAL_PEERPID)</c>. Linux answers
/// <c>getsockopt(SOL_SOCKET, SO_PEERCRED)</c>, and gives the pid only for a process of the daemon's own user that the daemon sees
/// under the same pid as the process sees itself; any other peer has no pid, with the reason. Other platforms answer nothing.
/// A request from a peer with no pid is anonymous, and a registration that claims a pid is then refused.
/// </summary>
internal sealed class PeerIdentity : IPeerIdentity
{
    internal const string ReasonUnreadable = "the caller's credentials could not be read from the socket";
    internal const string ReasonOtherUser = "the caller runs as another user than the daemon";
    internal const string ReasonNotVisible = "the caller's process is not visible to the daemon (it is in another pid namespace) or is the init process";
    internal const string ReasonNestedNamespace = "the caller is in a nested pid namespace, or its process could not be read";

    private const int SolLocal = 0;
    private const int LocalPeerPid = 2;
    private const int SolSocketLinux = 1;
    private const int SoPeerCredLinux = 17;
    private const uint UcredSize = 12;

    public int? PeerPid(Socket accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        if (!OperatingSystem.IsMacOS())
        {
            return OperatingSystem.IsLinux() ? ReadLinux(accepted).Pid : null;
        }

        try
        {
            unsafe
            {
                var pid = 0;
                var length = (uint)sizeof(int);
                var result = Libc.GetSockOptInt((int)accepted.Handle, SolLocal, LocalPeerPid, &pid, ref length);
                return result == 0 ? pid : null;
            }
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public PeerReading Read(Socket accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        return OperatingSystem.IsLinux() ? ReadLinux(accepted) : new PeerReading(PeerPid(accepted));
    }

    /// <summary>
    /// The rule for a Linux peer, from what the socket and <c>/proc</c> said: the pid when the peer is the daemon's own user, its pid
    /// is above 1, and <paramref name="statusOf"/> (the text of <c>/proc/&lt;pid&gt;/status</c>, null when unreadable) has an
    /// <c>NSpid:</c> line holding that one number; otherwise no pid and the reason.
    /// </summary>
    internal static PeerReading Decide(int pid, uint uid, uint ownUid, Func<int, string?> statusOf)
    {
        if (uid != ownUid)
        {
            return new PeerReading(null, ReasonOtherUser);
        }

        if (pid <= 1)
        {
            return new PeerReading(null, ReasonNotVisible);
        }

        return SameNamespacePid(statusOf(pid), pid) ? new PeerReading(pid) : new PeerReading(null, ReasonNestedNamespace);
    }

    /// <summary>Whether the status text has exactly one <c>NSpid:</c> line and that line holds exactly one number, <paramref name="pid"/>.</summary>
    private static bool SameNamespacePid(string? status, int pid)
    {
        if (status is null)
        {
            return false;
        }

        string? found = null;
        foreach (var line in status.Split('\n'))
        {
            if (line.StartsWith("NSpid:", StringComparison.Ordinal))
            {
                if (found is not null)
                {
                    return false;
                }

                found = line["NSpid:".Length..];
            }
        }

        var numbers = found?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return numbers is { Length: 1 } && numbers[0] == pid.ToString(CultureInfo.InvariantCulture);
    }

    private static PeerReading ReadLinux(Socket accepted)
    {
        try
        {
            LinuxUcred cred = default;
            var length = UcredSize;
            int result;
            unsafe
            {
                result = Libc.GetSockOptPeerCred((int)accepted.Handle, SolSocketLinux, SoPeerCredLinux, &cred, ref length);
            }

            return result == 0 && length == UcredSize
                ? Decide(cred.Pid, cred.Uid, Libc.GetEuid(), StatusOf)
                : new PeerReading(null, ReasonUnreadable);
        }
        catch (ObjectDisposedException)
        {
            return new PeerReading(null, ReasonUnreadable);
        }
    }

    private static string? StatusOf(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/status");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

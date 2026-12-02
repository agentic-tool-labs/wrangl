#!/bin/bash
# agent-hierarchy — a read-only probe of one Linux machine, for bringing Wrangl up on Linux. Run it as yourself, in a
# terminal, on the Linux machine (WSL2 counts):
#
#   bash scripts/linux-probe.sh
#
# It needs no root and asks for none. It changes nothing: no clock change, no sudo, no network, no install. (One thing
# it cannot prevent: if dotnet has never run for you, "dotnet --list-sdks" writes dotnet's own first-use files under
# your home.) It writes three things, all under ${TMPDIR:-/tmp}:
#   wrangl-linux-probe-report.txt   the report (replaced by each run)
#   wrangl-linux-probe-state.txt    four values from the first run, so a second run can show both (probe P4)
#   wrangl-linux-probe.XXXXXX/      a scratch directory for two small C programs and one Unix socket; removed on exit
# Before it starts it prints what it will read. At the end it prints the report's path. Read the report before you send
# it: it is plain text.
#
# The report's format (format 1):
#   line 1          "wrangl linux-probe report, format 1"
#   line 2          "run: <1|2> at: <UTC time>"
#   "== <ID> <title>"   starts one probe's section; the ids are E3, E4, P1, P3, P4, P5, P7 (the specs' probe ids)
#   "$ <command>"       a command the script ran; its output follows, indented two spaces
#   "<name>=<value>"    a value a C program or the script printed
#   "not run: <why>"    a probe, or a part of one, that could not run here; nothing is skipped silently
#   "== end"            the last line
# Privacy: no environment values are printed. The home directory is shown as "~", and a path under it keeps only its
# last two components ("~/…/a/b"). The user name and the host name are replaced by "<user>" and "<host>" where they
# stand as whole words; a name shorter than three characters is not replaced, and the report then says so. Probe P7
# prints a Claude Code process's executable and how many arguments it has, each shown as "<value>": never a value.
#
# Exit codes: 0 the report was written (whatever the probes found); 1 not Linux, no bash, or the report cannot be written.

# This script is bash; started by another shell (`sh linux-probe.sh` is dash on Ubuntu), it runs itself again under bash.
if [ -z "${BASH_VERSION:-}" ]; then
    if command -v bash >/dev/null 2>&1; then exec bash "$0" "$@"; fi
    echo "linux-probe.sh needs bash, and no bash is on PATH" >&2
    exit 1
fi

set -u

if [ "$(uname -s)" != Linux ]; then
    echo "linux-probe.sh: this probe is for Linux; this machine says $(uname -s). Nothing was read or written." >&2
    exit 1
fi

script_dir="$(cd "$(dirname "$0")" && pwd)"
native_dir="$(dirname "$script_dir")/native"
base="${TMPDIR:-/tmp}"
report="$base/wrangl-linux-probe-report.txt"
state="$base/wrangl-linux-probe-state.txt"
self=$$
shell_pid=$PPID
home="${HOME:-}"
while [ "$home" != / ] && [ "${home%/}" != "$home" ]; do home="${home%/}"; done
# The home as the kernel names it, when HOME reaches it through a symbolic link.
home_real=""
if [ -n "$home" ] && [ "$home" != / ]; then
    home_real="$(cd "$home" 2>/dev/null && pwd -P)" || home_real=""
    [ "$home_real" != "$home" ] && [ "$home_real" != / ] || home_real=""
fi
user_name="$(id -un 2>/dev/null || true)"
host_name="$(uname -n 2>/dev/null || true)"

cat <<EOF
linux-probe: this reads, and changes nothing:
  - the kernel release and architecture (uname), /etc/os-release, the C library version (getconf, ldd --version)
  - which of cc, gcc, clang and dotnet are on PATH, their versions, and "dotnet --list-sdks" (if dotnet has never
    run for you, that writes dotnet's own first-use files under your home)
  - whether /usr/include/zlib.h and a /lib/ld-musl-* file exist, and "ls -ln /bin/ps"
  - native/global.json beside this script, and "dotnet --version" run in that directory
  - constants and structure layouts from the system's C headers, by compiling and running two small C programs in a
    scratch directory (one calls statx on /etc/passwd; one opens a Unix socket to itself)
  - /proc/stat (btime), /proc/uptime, /proc/mounts (the /proc line), /proc/sys/kernel/random/boot_id
  - /proc/<pid>/stat and /proc/<pid>/status for this script, the shell that started it, and their parent processes
  - "ps" for those processes and for pid 1 (start time, parent, terminal, command name)
  - the command line of running processes of yours that name claude: the executable only, every argument hidden
It writes $report and $state, and a scratch directory it removes.

EOF

work="$(mktemp -d "$base/wrangl-linux-probe.XXXXXX")" || { echo "linux-probe.sh: cannot create a scratch directory under $base" >&2; exit 1; }
background=""
cleanup() {
    [ -z "$background" ] || kill "$background" 2>/dev/null
    case "$work" in "$base"/wrangl-linux-probe.??????) rm -rf "$work" ;; esac
}
trap cleanup EXIT
raw="$work/raw.txt"
: > "$raw" || { echo "linux-probe.sh: cannot write under $work" >&2; exit 1; }

# --- writing the report ------------------------------------------------------------------------------------------
out() { printf '%s\n' "$*" >> "$raw"; }
section() { out ""; out "== $1 $2"; }
not_run() { out "not run: $*"; }
# show CMD...: the command line, then its output (both streams) indented two spaces, then its exit status when not 0.
show() {
    local rc=0
    out "\$ $*"
    "$@" > "$work/cmd.out" 2>&1 || rc=$?
    sed 's/^/  /' "$work/cmd.out" >> "$raw"
    [ "$rc" -eq 0 ] || out "  (exit status $rc)"
    if [ "$rc" -eq 126 ]; then
        case "$1" in "$work"/*) not_run "the program could not be executed from $base (mounted noexec?); run this again with TMPDIR set to a directory you can execute from" ;; esac
    fi
}
have() { command -v "$1" >/dev/null 2>&1; }

# last_two PATH: the last two components of PATH.
last_two() {
    local path="${1%/}" leaf parent
    leaf="${path##*/}"
    parent="${path%/*}"
    if [ "$parent" = "$path" ] || [ -z "$parent" ]; then printf '%s' "$leaf"; else printf '%s/%s' "${parent##*/}" "$leaf"; fi
}

# The home directory under each name it has: $HOME, and where that leads when it is a symbolic link.
# The longer name is tried first, so that one name found inside the other is not cut in the middle.
home_roots=()
if [ -n "$home" ] && [ "$home" != / ]; then home_roots+=("$home"); fi
if [ -n "$home_real" ]; then
    if [ "${#home_real}" -gt "${#home}" ]; then
        home_roots=("$home_real" ${home_roots[@]+"${home_roots[@]}"})
    else
        home_roots+=("$home_real")
    fi
fi

# short_home PATH: PATH with the home directory as "~" and, under it, only the last two components.
short_home() {
    local path="$1" root rest
    for root in ${home_roots[@]+"${home_roots[@]}"}; do
        case "$path" in
            "$root") printf '~'; return ;;
            "$root"/*)
                rest="${path#"$root"/}"
                # shellcheck disable=SC2088  # a literal "~" is what the report shows
                case "$rest" in
                    */*/*) printf '~/…/%s' "$(last_two "$rest")" ;;
                    *) printf '~/%s' "$rest" ;;
                esac
                return ;;
        esac
    done
    printf '%s' "$path"
}

# The names the filter replaces: any name of three characters or more, whatever characters it holds. A shorter one
# would also match ordinary text, so it is left alone and the report says so (see the top of the report).
filter_user=""; filter_host=""
[ "${#user_name}" -lt 3 ] || filter_user="$user_name"
[ "${#host_name}" -lt 3 ] || filter_host="$host_name"

# swap_name LINE NAME MARK: LINE with each NAME that stands as a whole word replaced by MARK. A fixed-string search:
# no pattern is built from the name.
swap_name() {
    local rest="$1" name="$2" mark="$3" result="" before after prev next
    while [[ "$rest" == *"$name"* ]]; do
        before="${rest%%"$name"*}"
        after="${rest#*"$name"}"
        prev="$result$before"
        [ -z "$prev" ] || prev="${prev: -1}"
        next="${after:0:1}"
        if [[ "$prev" == [A-Za-z0-9_] || "$next" == [A-Za-z0-9_] ]]; then
            result="$result$before$name"
        else
            result="$result$before$mark"
        fi
        rest="$after"
    done
    printf '%s' "$result$rest"
}

# redact: the report's one privacy filter (stdin to stdout). Every home path is shortened; the user and host names go.
redact() {
    local line before rest path root
    while IFS= read -r line || [ -n "$line" ]; do
        for root in ${home_roots[@]+"${home_roots[@]}"}; do
            while [[ "$line" == *"$root"/* ]]; do
                before="${line%%"$root"/*}"
                rest="${line#*"$root"/}"
                path="${rest%%[[:space:]\"\'\]\):,]*}"
                line="$before$(short_home "$root/$path")${rest#"$path"}"
            done
            line="${line//"$root"/\~}"
        done
        [ -z "$filter_user" ] || line="$(swap_name "$line" "$filter_user" "<user>")"
        [ -z "$filter_host" ] || line="$(swap_name "$line" "$filter_host" "<host>")"
        printf '%s\n' "$line"
    done
}

# stat_tail PID: the text of /proc/PID/stat after the last ")", which is where the fixed fields start (field 3 on).
stat_tail() {
    local line
    line="$(cat "/proc/$1/stat" 2>/dev/null)" || return 1
    [ -n "$line" ] || return 1
    printf '%s' "${line##*) }"
}
# stat_field PID N: field N (3 or more) of /proc/PID/stat.
stat_field() {
    local tail words
    tail="$(stat_tail "$1")" || return 1
    read -r -a words <<< "$tail"
    printf '%s' "${words[$(($2 - 3))]:-}"
}

compiler=""
for candidate in cc gcc clang; do
    if have "$candidate"; then compiler="$candidate"; break; fi
done
# compile NAME: builds $work/NAME.c into $work/NAME; on failure the compiler's first lines go into the report.
compile() {
    if "$compiler" "$work/$1.c" -o "$work/$1" > "$work/$1.cc.out" 2>&1; then return 0; fi
    not_run "$compiler could not compile the probe program; its first lines:"
    head -8 "$work/$1.cc.out" | sed 's/^/  /' >> "$raw"
    return 1
}

run_number=1
[ -f "$state" ] && run_number=2
out "wrangl linux-probe report, format 1"
out "run: $run_number at: $(date -u '+%Y-%m-%d %H:%M:%S UTC')"
# A name the filter does not replace is said here, never left out silently. (The name itself is not printed.)
[ -n "$filter_user" ] || out "user name not filtered: it is ${#user_name} characters long, and a name under three characters would also match ordinary text"
[ -n "$filter_host" ] || out "host name not filtered: it is ${#host_name} characters long, and a name under three characters would also match ordinary text"

# --- E3: statx layout and constants --------------------------------------------------------------------------------
section E3 "statx layout and constants (C headers of this machine)"
cat > "$work/e3.c" <<'EOF'
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <gnu/libc-version.h>
#include <stddef.h>
#include <stdio.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>

int main(void) {
    struct statx b;
    memset(&b, 0, sizeof b);
    printf("sizeof(struct statx)=%zu\n", sizeof(struct statx));
    printf("stx_mask=%zu stx_uid=%zu stx_mode=%zu stx_ino=%zu stx_size=%zu\n",
           offsetof(struct statx, stx_mask), offsetof(struct statx, stx_uid), offsetof(struct statx, stx_mode),
           offsetof(struct statx, stx_ino), offsetof(struct statx, stx_size));
    printf("stx_ctime=%zu stx_mtime=%zu tv_nsec_in_statx_timestamp=%zu\n",
           offsetof(struct statx, stx_ctime), offsetof(struct statx, stx_mtime),
           offsetof(struct statx_timestamp, tv_nsec));
    printf("stx_dev_major=%zu stx_dev_minor=%zu\n",
           offsetof(struct statx, stx_dev_major), offsetof(struct statx, stx_dev_minor));
    printf("AT_FDCWD=%d AT_SYMLINK_NOFOLLOW=0x%x AT_EMPTY_PATH=0x%x AT_NO_AUTOMOUNT=0x%x\n",
           AT_FDCWD, (unsigned)AT_SYMLINK_NOFOLLOW, (unsigned)AT_EMPTY_PATH, (unsigned)AT_NO_AUTOMOUNT);
    printf("STATX_TYPE=0x%x STATX_MODE=0x%x STATX_UID=0x%x STATX_MTIME=0x%x STATX_CTIME=0x%x STATX_INO=0x%x STATX_SIZE=0x%x STATX_BASIC_STATS=0x%x\n",
           (unsigned)STATX_TYPE, (unsigned)STATX_MODE, (unsigned)STATX_UID, (unsigned)STATX_MTIME,
           (unsigned)STATX_CTIME, (unsigned)STATX_INO, (unsigned)STATX_SIZE, (unsigned)STATX_BASIC_STATS);
    printf("O_NOFOLLOW=0x%x O_NONBLOCK=0x%x O_CLOEXEC=0x%x ELOOP=%d ENOSYS=%d\n",
           (unsigned)O_NOFOLLOW, (unsigned)O_NONBLOCK, (unsigned)O_CLOEXEC, ELOOP, ENOSYS);
    printf("SOL_SOCKET=%d SO_PEERCRED=%d sizeof(struct ucred)=%zu\n", SOL_SOCKET, SO_PEERCRED, sizeof(struct ucred));
    printf("gnu_get_libc_version=%s\n", gnu_get_libc_version());
    int rc = statx(AT_FDCWD, "/etc/passwd", AT_NO_AUTOMOUNT, STATX_BASIC_STATS, &b);
    printf("statx(/etc/passwd) rc=%d errno=%d stx_mask=0x%x stx_uid=%u stx_ino=%llu\n",
           rc, rc == 0 ? 0 : errno, (unsigned)b.stx_mask, (unsigned)b.stx_uid, (unsigned long long)b.stx_ino);
    return 0;
}
EOF
if [ -z "$compiler" ]; then
    not_run "no C compiler (cc, gcc or clang) is on PATH; installing one (for example gcc) and running this again fills this in"
elif compile e3; then
    out "compiler=$compiler machine=$(uname -m)"
    show "$work/e3"
fi

# --- E4: what a build on this machine would use --------------------------------------------------------------------
section E4 "the facts a native build here would depend on (nothing is built)"
out "kernel=$(uname -s) $(uname -r) machine=$(uname -m)"
if [ -r /etc/os-release ]; then
    out "os-release: $(sed -n 's/^PRETTY_NAME=//p' /etc/os-release | tr -d '"' | head -1)"
else
    not_run "/etc/os-release is not readable"
fi
if getconf GNU_LIBC_VERSION > "$work/libc.out" 2>/dev/null; then
    out "getconf GNU_LIBC_VERSION=$(cat "$work/libc.out")"
else
    not_run "getconf GNU_LIBC_VERSION failed (not glibc?)"
fi
if have ldd; then
    out "ldd --version, first line: $(ldd --version 2>&1 | head -1)"
else
    not_run "ldd is not on PATH"
fi
if compgen -G '/lib/ld-musl-*' >/dev/null; then out "musl loader present: yes (/lib/ld-musl-*)"; else out "musl loader present: no"; fi
for tool in cc gcc clang; do
    if have "$tool"; then
        out "$tool: $(command -v "$tool"), $("$tool" --version 2>&1 | head -1)"
    else
        out "$tool: not on PATH"
    fi
done
if [ -f /usr/include/zlib.h ]; then out "zlib headers: /usr/include/zlib.h present"; else out "zlib headers: /usr/include/zlib.h absent"; fi
if have dotnet; then
    out "dotnet: $(command -v dotnet)"
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 show dotnet --list-sdks
    if [ -d "$native_dir" ]; then
        if [ -f "$native_dir/global.json" ]; then
            out "global.json that applies in native/ (the dotnet host reads it from the working directory upward):"
            sed 's/^/  /' "$native_dir/global.json" >> "$raw"
        else
            not_run "there is no global.json in $native_dir"
        fi
        out "\$ (cd native && dotnet --version)"
        version_rc=0
        (cd "$native_dir" && DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet --version) > "$work/cmd.out" 2>&1 || version_rc=$?
        head -6 "$work/cmd.out" | sed 's/^/  /' >> "$raw"
        [ "$version_rc" -eq 0 ] || out "  (exit status $version_rc)"
    else
        not_run "no native/ directory beside this script ($native_dir), so which SDK a build would pick was not asked; run the script from the plugin's scripts/ directory"
    fi
else
    not_run "dotnet is not on PATH, so no SDK list and no SDK choice from native/"
fi

# --- P1: SO_PEERCRED ----------------------------------------------------------------------------------------------
section P1 "SO_PEERCRED on a Unix socket, and the tick-rate constants"
cat > "$work/p1.c" <<'EOF'
#define _GNU_SOURCE
#include <errno.h>
#include <signal.h>
#include <stddef.h>
#include <stdio.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

static void ignore_alarm(int signal_number) { (void)signal_number; }

/* The parent listens. Child A connects and stays alive. A's child B writes its own pid on A's connection and exits.
   The parent then asks the socket who its peer is. */
int main(int argc, char **argv) {
    struct sockaddr_un addr;
    if (argc != 2 || strlen(argv[1]) >= sizeof addr.sun_path) { fprintf(stderr, "socket path missing or too long\n"); return 2; }
    memset(&addr, 0, sizeof addr);
    addr.sun_family = AF_UNIX;
    strcpy(addr.sun_path, argv[1]);
    int listener = socket(AF_UNIX, SOCK_STREAM, 0);
    if (listener < 0 || bind(listener, (struct sockaddr *)&addr, sizeof addr) < 0 || listen(listener, 1) < 0) { perror("listen"); return 1; }
    pid_t a = fork();
    if (a < 0) { perror("fork"); return 1; }
    if (a == 0) {
        /* A never outlives the probe: it dies with its parent, and after 15 s whatever happens. */
        prctl(PR_SET_PDEATHSIG, SIGKILL);
        alarm(15);
        int c = socket(AF_UNIX, SOCK_STREAM, 0);
        if (c < 0 || connect(c, (struct sockaddr *)&addr, sizeof addr) < 0) _exit(1);
        pid_t b = fork();
        if (b == 0) {
            pid_t me = getpid();
            _exit(write(c, &me, sizeof me) == (ssize_t)sizeof me ? 0 : 1);
        }
        if (b > 0) waitpid(b, NULL, 0);
        for (;;) pause();
    }
    /* The parent waits 10 s at most: the alarm interrupts accept() or read() instead of ending the program. */
    struct sigaction on_alarm;
    memset(&on_alarm, 0, sizeof on_alarm);
    on_alarm.sa_handler = ignore_alarm;
    sigaction(SIGALRM, &on_alarm, NULL);
    alarm(10);
    int fd = accept(listener, NULL, NULL);
    pid_t b = 0;
    ssize_t got = fd < 0 ? -1 : read(fd, &b, sizeof b);
    int wait_errno = (fd < 0 || got < 0) ? errno : 0;
    alarm(0);
    if (wait_errno == EINTR || got == 0) {
        printf("not run: timed out waiting for the peer (accept_fd_ok=%d bytes_read=%zd): the child did not connect or nothing was written\n", fd >= 0, got);
        kill(a, SIGKILL);
        waitpid(a, NULL, 0);
        unlink(argv[1]);
        return 0;
    }
    struct ucred cred;
    socklen_t len = sizeof cred;
    memset(&cred, 0, sizeof cred);
    int rc = fd < 0 ? -1 : getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &cred, &len);
    printf("SOL_SOCKET=%d SO_PEERCRED=%d sizeof(struct ucred)=%zu len=%u\n", SOL_SOCKET, SO_PEERCRED, sizeof(struct ucred), (unsigned)len);
    printf("offsetof(struct ucred, pid)=%zu\n", offsetof(struct ucred, pid));
    printf("offsetof(struct ucred, uid)=%zu\n", offsetof(struct ucred, uid));
    printf("offsetof(struct ucred, gid)=%zu\n", offsetof(struct ucred, gid));
    printf("accept_fd_ok=%d bytes_read=%zd getsockopt_rc=%d\n", fd >= 0, got, rc);
    printf("cred.pid=%d cred.uid=%u cred.gid=%u\n", (int)cred.pid, (unsigned)cred.uid, (unsigned)cred.gid);
    printf("A_pid=%d (connected, still alive) B_pid=%d (wrote, exited) geteuid=%u\n", (int)a, (int)b, (unsigned)geteuid());
    printf("peer_pid_is=%s\n", cred.pid == a ? "A" : cred.pid == b ? "B" : "neither");
    printf("_SC_CLK_TCK=%d CLOCK_BOOTTIME=%d sysconf(_SC_CLK_TCK)=%ld\n", (int)_SC_CLK_TCK, (int)CLOCK_BOOTTIME, sysconf(_SC_CLK_TCK));
    kill(a, SIGTERM);
    waitpid(a, NULL, 0);
    unlink(argv[1]);
    return 0;
}
EOF
if [ -z "$compiler" ]; then
    not_run "no C compiler (cc, gcc or clang) is on PATH"
    out "getconf CLK_TCK=$(getconf CLK_TCK 2>&1)"
elif compile p1; then
    show "$work/p1" "$work/p1.sock"
fi

# --- P3: /proc/<pid>/stat, the tick rate, and ps -------------------------------------------------------------------
section P3 "/proc/<pid>/stat fields, the tick rate, and what ps prints for the same process"
tick="$(getconf CLK_TCK 2>/dev/null || true)"
btime="$(sed -n 's/^btime //p' /proc/stat 2>/dev/null | head -1)"
if stat_line="$(cat "/proc/$self/stat" 2>/dev/null)" && [ -n "$stat_line" ]; then
    # One read: the line, its tail and the two fields are the same instant.
    tail_text="${stat_line##*) }"
    read -r -a stat_words <<< "$tail_text"
    out "pid=$self (this script's shell) PPID=$shell_pid"
    out "/proc/$self/stat: $stat_line"
    out "after the last ')': $tail_text"
    field4="${stat_words[1]:-}"
    field22="${stat_words[19]:-}"
    out "field4(ppid)=$field4 field22(starttime, ticks)=$field22"
    out "getconf CLK_TCK=${tick:-unavailable}"
    out "/proc/stat btime=${btime:-unavailable}"
    case "$tick:$btime:$field22" in
        *[!0-9:]*|:*|*::*|*:) not_run "the start instant was not computed: tick rate, btime or field 22 is not a number" ;;
        *)
            started=$((btime + field22 / tick))
            out "btime + field22 / CLK_TCK = $started (remainder $((field22 % tick)) ticks)"
            show date -u -d "@$started" '+%a %b %e %T %Y'
            ;;
    esac
else
    not_run "/proc/$self/stat is not readable"
fi
if have ps; then
    out "\$ TZ=UTC LC_ALL=C ps -o lstart= -p $self   (20 times, 0.3 s apart; each distinct line with its count)"
    : > "$work/lstart.out"
    for _ in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do
        TZ=UTC LC_ALL=C ps -o lstart= -p "$self" >> "$work/lstart.out" 2>&1
        sleep 0.3
    done
    sort "$work/lstart.out" | uniq -c | sed 's/^/  /' >> "$raw"
    show ps --version
else
    not_run "ps is not on PATH (the procps package), so there is nothing to compare /proc with"
fi
sleep 5 &
background=$!
new_ticks="$(stat_field "$background" 22 || true)"
uptime_now="$(cut -d' ' -f1 /proc/uptime 2>/dev/null || true)"
kill "$background" 2>/dev/null
wait "$background" 2>/dev/null
background=""
out "a process started just now: field22=${new_ticks:-unavailable} ticks, CLK_TCK=${tick:-unavailable}; /proc/uptime at that moment=${uptime_now:-unavailable} s"
case "$tick:$new_ticks" in
    *[!0-9:]*|:*|*:) ;;
    *) out "field22 / CLK_TCK = $((new_ticks / tick)).$(printf '%02d' $(((new_ticks % tick) * 100 / tick))) s" ;;
esac

# --- P4: does the boot instant move across a sleep (observation only) -----------------------------------------------
section P4 "the boot instant before and after the host sleeps (nothing is set; two runs of this script)"
p4_btime="${btime:-unavailable}"
p4_boot_id="$(cat /proc/sys/kernel/random/boot_id 2>/dev/null || echo unavailable)"
p4_ps1="$(TZ=UTC LC_ALL=C ps -o lstart= -p 1 2>/dev/null || echo unavailable)"
p4_now="$(date -u '+%Y-%m-%d %H:%M:%S UTC')"
if [ "$run_number" -eq 1 ]; then
    {
        printf 'btime=%s\n' "$p4_btime"
        printf 'boot_id=%s\n' "$p4_boot_id"
        printf 'ps1=%s\n' "$p4_ps1"
        printf 'now=%s\n' "$p4_now"
    } > "$state" || not_run "the state file $state could not be written, so a second run cannot show the first run's values"
    out "first run:  btime=$p4_btime boot_id=$p4_boot_id ps_lstart_pid1=$p4_ps1 wall_clock=$p4_now"
    out "second run: not yet. Put the host to sleep for at least ten minutes (on WSL2: the Windows machine), wake it, wait one minute, and run this script again."
else
    first_btime=""; first_boot_id=""; first_ps1=""; first_now=""
    while IFS='=' read -r key value; do
        case "$key" in
            btime) first_btime="$value" ;;
            boot_id) first_boot_id="$value" ;;
            ps1) first_ps1="$value" ;;
            now) first_now="$value" ;;
        esac
    done < "$state"
    out "first run:  btime=$first_btime boot_id=$first_boot_id ps_lstart_pid1=$first_ps1 wall_clock=$first_now"
    out "this run:   btime=$p4_btime boot_id=$p4_boot_id ps_lstart_pid1=$p4_ps1 wall_clock=$p4_now"
    case "$first_btime:$p4_btime" in
        *[!0-9:]*|:*|*:) ;;
        *) out "btime moved by $((p4_btime - first_btime)) s between the two runs" ;;
    esac
    out "(the first run's values are kept in the state file; delete it to start over)"
fi

# --- P5: pid namespace, terminal, ancestry -------------------------------------------------------------------------
section P5 "pid namespace, terminal and the chain of parent processes"
chain_pids=()
for pid in "$self" "$shell_pid"; do
    if [ -r "/proc/$pid/status" ]; then
        out "/proc/$pid/status: $(grep '^NSpid' "/proc/$pid/status" || echo 'no NSpid line')"
    else
        not_run "/proc/$pid/status is not readable"
    fi
done
if have ps; then
    show ps -o pid=,ppid=,tty=,comm= -p "$self"
    show ps -o pid=,ppid=,tty=,comm= -p "$shell_pid"
    out "the chain of parents from this script to pid 1, as ps shows it (pid, parent, command name):"
    pid="$self"
    hops=0
    while [ -n "$pid" ] && [ "$pid" -gt 0 ] 2>/dev/null && [ "$hops" -lt 64 ]; do
        row="$(ps -o pid=,ppid=,comm= -p "$pid" 2>/dev/null)"
        if [ -z "$row" ]; then out "  ps shows nothing for pid $pid: the chain stops here"; break; fi
        out "  $row"
        chain_pids+=("$pid")
        [ "$pid" -eq 1 ] && break
        read -r _ pid _ <<< "$row"
        hops=$((hops + 1))
    done
else
    not_run "ps is not on PATH, so the terminal and the chain of parents were not read"
fi
out "/proc/mounts, the /proc line:"
grep ' /proc ' /proc/mounts 2>/dev/null | head -3 | sed 's/^/  /' >> "$raw"

# --- P7: what a Claude Code process looks like to ps ----------------------------------------------------------------
section P7 "the command line of a running Claude Code process (the executable; every argument hidden)"
# describe_command PID: one line for PID's command line as ps prints it, split at spaces. The first word is the
# executable (a home path shortened). Every other word is "<value>", with a note when it ends in "/claude" or has a
# "claude-code" path component, which is all the harness detection looks at beyond the first word.
describe_command() {
    local words word index=0 text="" shown
    read -r -a words <<< "$(ps -ww -o command= -p "$1" 2>/dev/null)"
    [ "${#words[@]}" -gt 0 ] || return 1
    for word in "${words[@]}"; do
        if [ "$index" -eq 0 ]; then
            shown="$(short_home "$word")"
        else
            shown="<value>"
            case "$word" in */claude) shown="${shown}[ends in /claude]" ;; esac
            case "$word" in */claude-code/*|*/claude-code) shown="${shown}[has a claude-code path component]" ;; esac
        fi
        text="$text${text:+ }$shown"
        index=$((index + 1))
    done
    printf '%s' "$text"
}
if have ps; then
    # Two lists. First the shapes the harness detection knows (the executable is claude, node or bun), up to 12. Then
    # any other process whose command line names claude, up to 5: a session in a shape the detection does not know
    # would show there. Programs under ~/.claude/plugins (plugins' own servers) are left out of the second list.
    harness_rows=()
    other_rows=()
    seen=" "
    # This script's own parents come first (the session it was started from, if any), then your other processes.
    # shellcheck disable=SC2009  # the whole command line is wanted, which pgrep does not give portably
    while read -r pid _; do
        [ -n "$pid" ] || continue
        [ "$pid" -eq "$self" ] && continue
        case "$seen" in *" $pid "*) continue ;; esac
        seen="$seen$pid "
        command_line="$(ps -ww -o command= -p "$pid" 2>/dev/null)"
        [[ "$command_line" == *[Cc]laude* ]] || continue
        read -r first_word _ <<< "$command_line"
        line="$(describe_command "$pid")" || continue
        row="pid $pid: ps -ww -o command= : $line"
        [ ! -x /bin/ps ] || row="$row"$'\n'"pid $pid: /bin/ps -ww -o comm= : $(/bin/ps -ww -o comm= -p "$pid" 2>&1)"
        case "${first_word##*/}" in
            claude|node|bun)
                [ "${#harness_rows[@]}" -ge 12 ] || harness_rows+=("$row") ;;
            *)
                plugin_program=false
                for root in ${home_roots[@]+"${home_roots[@]}"}; do
                    case "$first_word" in "$root"/.claude/plugins/*) plugin_program=true ;; esac
                done
                $plugin_program || [ "${#other_rows[@]}" -ge 5 ] || other_rows+=("$row") ;;
        esac
    done < <(
        printf '%s\n' ${chain_pids[@]+"${chain_pids[@]}"}
        ps -u "$(id -u)" -ww -o pid=,command= 2>/dev/null | grep -i '[c]laude' | grep -v 'linux-probe'
    )
    out "processes in a shape the harness detection knows (executable claude, node or bun): ${#harness_rows[@]}"
    for row in ${harness_rows[@]+"${harness_rows[@]}"}; do out "$row"; done
    out "other processes of yours whose command line names claude (not a harness shape): ${#other_rows[@]}"
    for row in ${other_rows[@]+"${other_rows[@]}"}; do out "$row"; done
    if [ "${#harness_rows[@]}" -eq 0 ] && [ "${#other_rows[@]}" -eq 0 ]; then
        not_run "no running process of yours names claude in its command line; open a Claude Code session, leave it running, and run this script again from another terminal"
    fi
    if [ -e /bin/ps ]; then show ls -ln /bin/ps; else out "/bin/ps: absent (ps is $(command -v ps))"; fi
else
    not_run "ps is not on PATH"
fi

out ""
out "== end"

redact < "$raw" > "$report" || { echo "linux-probe.sh: cannot write $report" >&2; exit 1; }
echo "linux-probe: the report is at $report"
if [ "$run_number" -eq 1 ]; then
    echo "linux-probe: one probe (P4) needs a second run: put the host to sleep for at least ten minutes (on WSL2: the Windows machine), wake it, wait one minute, and run this script again."
fi
echo "linux-probe: read the report before you send it; it is plain text, and nothing has been sent anywhere."

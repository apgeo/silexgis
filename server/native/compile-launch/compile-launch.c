// SPDX-License-Identifier: AGPL-3.0-or-later
//
// silexgis-compile-launch: starts one survey compile under limits and, where asked, Landlock, waits
// for it, ends whatever it left running, and writes a report of how it ended.
//
//   silexgis-compile-launch probe
//   silexgis-compile-launch run --report FILE --stop-file FILE --confine landlock|none
//       --rw DIR [--ro PATH]... [--rw-file FILE]... --as BYTES --cpu SECONDS --fsize BYTES
//       --timeout SECONDS --kill-after SECONDS --chdir DIR
//       [--nofile COUNT] [--max-tasks COUNT] [--oom-from-container yes|no] [--keep-apart yes|no]
//       -- PROGRAM [ARG]...
//
// Why a program of its own: the confinement, the limits and "no new privileges" have to be laid on
// the compile's process between fork and exec, in a process with one thread; the .NET runtime runs
// none of our code there. And the one that started the compile is the only one that can collect
// its figures (wait4) and, as the subreaper, every process it detached.
//
// Exit status: the compile's own exit code; 128 + the signal that ended it; 124 when this program's
// own deadline ended it (what timeout(1) gives); 125 when this program failed or could not start
// the compile. Only a report that says "leftoversRemaining": 0 means nothing of the compile runs.
//
// Built static, in a stage of the compiler's image that the image itself does not keep:
//   gcc -std=c17 -O2 -static -Wall -Wextra -Werror -D_FORTIFY_SOURCE=2 -fstack-protector-strong
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/landlock.h>
#include <linux/seccomp.h>
#include <signal.h>
#include <stdarg.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

enum { EXIT_TIMED_OUT = 124, EXIT_LAUNCHER = 125 };
// How often the supervision looks: the deadline, the stop file and the task ceiling. A fork loop
// starts about a process a millisecond, so between two looks it passes the ceiling by some fifty at
// most, and two compiles past theirs stay well under the container's process limit.
enum { MAX_RO = 16, MAX_RW_FILES = 4, SLICE_MS = 50, LEFTOVER_MS = 10000, REPORT_MAX = 4096 };
// Open files per process unless --nofile says otherwise: TeX and MetaPost need a few dozen. Each
// open descriptor can hold a deleted file's blocks, which no walk of the run's folder can see.
enum { DEFAULT_NOFILE = 1024 };

// The kernel's own layout of a ruleset's attributes, written out here rather than taken from the
// header so that the program does not depend on how new the build machine's headers are. Fields a
// kernel does not know must be zero, and are for every ABI below the one that added them.
struct ruleset_attr {
    uint64_t handled_access_fs;
    uint64_t handled_access_net;
    uint64_t scoped;
};

// Rights by ABI version (Documentation/userspace-api/landlock.rst).
#define FS_EXECUTE (1ULL << 0)
#define FS_WRITE_FILE (1ULL << 1)
#define FS_READ_FILE (1ULL << 2)
#define FS_READ_DIR (1ULL << 3)
#define FS_V1_ALL ((1ULL << 13) - 1) // execute … make_sym
#define FS_MAKE_CHAR (1ULL << 6)
#define FS_MAKE_BLOCK (1ULL << 11)
#define FS_REFER (1ULL << 13)       // ABI 2
#define FS_TRUNCATE (1ULL << 14)    // ABI 3
#define FS_IOCTL_DEV (1ULL << 15)   // ABI 5
#define FS_FILE_RIGHTS (FS_EXECUTE | FS_WRITE_FILE | FS_READ_FILE | FS_TRUNCATE | FS_IOCTL_DEV)
#define NET_BIND_TCP (1ULL << 0)    // ABI 4
#define NET_CONNECT_TCP (1ULL << 1) // ABI 4
#define SCOPE_ABSTRACT_UNIX (1ULL << 0) // ABI 6
#define SCOPE_SIGNAL (1ULL << 1)        // ABI 6

struct options {
    const char *report, *stop_file, *rw, *chdir_to;
    const char *ro[MAX_RO], *rw_files[MAX_RW_FILES];
    int ro_count, rw_file_count, landlock, oom_from_container, keep_apart;
    unsigned long long as_bytes, cpu_seconds, fsize_bytes, timeout_seconds, kill_after_seconds, nofile, max_tasks;
    char **program; // PROGRAM and its arguments, ended by NULL (argv's own end)
};

static void complain(const char *format, ...) {
    va_list args;
    va_start(args, format);
    fputs("silexgis-compile-launch: ", stderr);
    vfprintf(stderr, format, args);
    fputc('\n', stderr);
    va_end(args);
}

// ---------------------------------------------------------------------------------------------
// The command line. Every value is its own argument; nothing is looked up on a search path.

static int parse_number(const char *text, unsigned long long *out) {
    if (text == NULL || *text < '0' || *text > '9') return -1;
    errno = 0;
    char *end = NULL;
    unsigned long long value = strtoull(text, &end, 10);
    if (errno != 0 || end == NULL || *end != '\0') return -1;
    *out = value;
    return 0;
}

static int parse_yes_no(const char *name, const char *text, int *out) {
    if (strcmp(text, "yes") == 0) *out = 1;
    else if (strcmp(text, "no") == 0) *out = 0;
    else return complain("%s is yes or no", name), -1;
    return 0;
}

static int parse_options(int argc, char **argv, struct options *o) {
    int have_as = 0, have_cpu = 0, have_fsize = 0, have_timeout = 0, have_kill = 0, have_confine = 0;
    int numbers_ok = 1;
    memset(o, 0, sizeof *o);
    o->nofile = DEFAULT_NOFILE;
    for (int i = 2; i < argc; i++) {
        const char *name = argv[i];
        if (strcmp(name, "--") == 0) {
            if (i + 1 >= argc || argv[i + 1][0] != '/') return complain("-- must be followed by an absolute program"), -1;
            o->program = &argv[i + 1];
            break;
        }
        const char *value = i + 1 < argc ? argv[++i] : NULL;
        if (value == NULL) return complain("%s needs a value", name), -1;
        if (strcmp(name, "--report") == 0) o->report = value;
        else if (strcmp(name, "--stop-file") == 0) o->stop_file = value;
        else if (strcmp(name, "--rw") == 0) {
            if (o->rw != NULL) return complain("--rw is given once"), -1;
            o->rw = value;
        } else if (strcmp(name, "--chdir") == 0) o->chdir_to = value;
        else if (strcmp(name, "--ro") == 0) {
            if (o->ro_count == MAX_RO) return complain("too many --ro"), -1;
            o->ro[o->ro_count++] = value;
        } else if (strcmp(name, "--rw-file") == 0) {
            if (o->rw_file_count == MAX_RW_FILES) return complain("too many --rw-file"), -1;
            o->rw_files[o->rw_file_count++] = value;
        } else if (strcmp(name, "--confine") == 0) {
            if (strcmp(value, "landlock") == 0) o->landlock = 1;
            else if (strcmp(value, "none") == 0) o->landlock = 0;
            else return complain("--confine is landlock or none"), -1;
            have_confine = 1;
        } else if (strcmp(name, "--oom-from-container") == 0) {
            if (parse_yes_no(name, value, &o->oom_from_container) != 0) return -1;
        } else if (strcmp(name, "--keep-apart") == 0) {
            if (parse_yes_no(name, value, &o->keep_apart) != 0) return -1;
        } else if (strcmp(name, "--as") == 0) have_as = parse_number(value, &o->as_bytes) == 0;
        else if (strcmp(name, "--cpu") == 0) have_cpu = parse_number(value, &o->cpu_seconds) == 0;
        else if (strcmp(name, "--fsize") == 0) have_fsize = parse_number(value, &o->fsize_bytes) == 0;
        else if (strcmp(name, "--timeout") == 0) have_timeout = parse_number(value, &o->timeout_seconds) == 0;
        else if (strcmp(name, "--kill-after") == 0) have_kill = parse_number(value, &o->kill_after_seconds) == 0;
        else if (strcmp(name, "--nofile") == 0) numbers_ok &= parse_number(value, &o->nofile) == 0;
        else if (strcmp(name, "--max-tasks") == 0) numbers_ok &= parse_number(value, &o->max_tasks) == 0;
        else return complain("unknown option %s", name), -1;
    }
    if (o->report == NULL || o->stop_file == NULL || o->rw == NULL || o->chdir_to == NULL || o->program == NULL
        || !have_confine || !have_as || !have_cpu || !have_fsize || !have_timeout || !have_kill || !numbers_ok)
        return complain("an option is missing or not a whole number"), -1;
    if (o->keep_apart && !o->landlock) return complain("--keep-apart needs --confine landlock"), -1;
    // Bounds that keep the deadline arithmetic below in range: a day at most.
    if (o->timeout_seconds == 0 || o->timeout_seconds > 86400 || o->kill_after_seconds > 600 || o->cpu_seconds == 0
        || o->cpu_seconds > 86400 * 2)
        return complain("--timeout, --kill-after or --cpu out of bounds"), -1;
    // A compile cannot start with fewer than its three standard streams and a few files; a task
    // count above a million is no ceiling (0 is none).
    if (o->nofile < 16 || o->nofile > 1048576 || o->max_tasks > 1000000)
        return complain("--nofile or --max-tasks out of bounds"), -1;
    return 0;
}

// ---------------------------------------------------------------------------------------------
// Landlock.

static int landlock_abi(void) {
    long abi = syscall(SYS_landlock_create_ruleset, NULL, 0, LANDLOCK_CREATE_RULESET_VERSION);
    return abi < 0 ? 0 : (int)abi;
}

static uint64_t fs_rights(int abi) {
    uint64_t rights = FS_V1_ALL;
    if (abi >= 2) rights |= FS_REFER;
    if (abi >= 3) rights |= FS_TRUNCATE;
    if (abi >= 5) rights |= FS_IOCTL_DEV;
    return rights;
}

// Adds a rule for what lies beneath `path`. A missing path is skipped when `optional`, as a missing
// read-only directory is; any other failure is the caller's to refuse. A path that is a single file
// is given only the rights a file can have: the kernel refuses a directory's rights on a file.
static int allow_beneath(int ruleset, const char *path, uint64_t access, int optional) {
    int fd = open(path, O_PATH | O_CLOEXEC);
    if (fd < 0) {
        if (optional && errno == ENOENT) return 0;
        complain("cannot open %s: %s", path, strerror(errno));
        return -1;
    }
    struct stat found;
    if (fstat(fd, &found) != 0) {
        complain("cannot look at %s: %s", path, strerror(errno));
        close(fd);
        return -1;
    }
    if (!S_ISDIR(found.st_mode)) access &= FS_FILE_RIGHTS;
    struct landlock_path_beneath_attr rule = { .allowed_access = access, .parent_fd = fd };
    long added = syscall(SYS_landlock_add_rule, ruleset, LANDLOCK_RULE_PATH_BENEATH, &rule, 0);
    int saved = errno;
    close(fd);
    if (added != 0) {
        complain("landlock_add_rule(%s): %s", path, strerror(saved));
        return -1;
    }
    return 0;
}

// Lays the ruleset on this process; everything it starts inherits it and none can lift it. Every
// right the kernel knows is handled, so whatever no rule grants is refused: TCP bind and connect
// (ABI 4) with no rule at all, and signals and abstract sockets beyond the domain (ABI 6). UDP and
// other socket families are not something Landlock handles at any version.
static int confine(const struct options *o, int abi) {
    if (abi < 1) return complain("Landlock is not available here"), -1;
    struct stat rw;
    if (stat(o->rw, &rw) != 0 || !S_ISDIR(rw.st_mode)) return complain("--rw %s is not a directory", o->rw), -1;

    uint64_t all = fs_rights(abi);
    struct ruleset_attr attr = { .handled_access_fs = all };
    if (abi >= 4) attr.handled_access_net = NET_BIND_TCP | NET_CONNECT_TCP;
    if (abi >= 6) attr.scoped = SCOPE_ABSTRACT_UNIX | SCOPE_SIGNAL;
    int ruleset = (int)syscall(SYS_landlock_create_ruleset, &attr, sizeof attr, 0);
    if (ruleset < 0) return complain("landlock_create_ruleset: %s", strerror(errno)), -1;

    int failed = 0;
    for (int i = 0; i < o->ro_count && !failed; i++)
        failed = allow_beneath(ruleset, o->ro[i], FS_EXECUTE | FS_READ_FILE | FS_READ_DIR, 1) != 0;
    // A single file takes only the rights of a file; truncate exists from ABI 3.
    uint64_t file = FS_READ_FILE | FS_WRITE_FILE | (abi >= 3 ? FS_TRUNCATE : 0);
    for (int i = 0; i < o->rw_file_count && !failed; i++) failed = allow_beneath(ruleset, o->rw_files[i], file, 0) != 0;
    // The one place it may write: every right but making devices, their ioctls, and running a file
    // from it. Therion, TeX and MetaPost run only the system's programs; a program a repository ships
    // in its project is not started.
    if (!failed) failed = allow_beneath(ruleset, o->rw, all & ~(FS_MAKE_CHAR | FS_MAKE_BLOCK | FS_IOCTL_DEV | FS_EXECUTE), 0) != 0;
    if (!failed && syscall(SYS_landlock_restrict_self, ruleset, 0) != 0) {
        complain("landlock_restrict_self: %s", strerror(errno));
        failed = 1;
    }
    close(ruleset);
    return failed ? -1 : 0;
}

// ---------------------------------------------------------------------------------------------
// A seccomp filter for what Landlock leaves open.
//
// Always: changing a file's mode or owner by path. The compile's account owns the directories of the
// work volume — the work root, every run's directory and its parents — so without this a compile
// could make them unreadable to the service, for good. An access list set by path changes the mode
// just the same, so the calls that set extended attributes and inode flags by path go with it, and
// so does io_uring, whose requests do the same things and which no filter sees. Changing the mode of
// a file it has open (fchmod, fchown) is still allowed: it can open nothing outside its own project.
//
// With --keep-apart, for programs that are a stranger's own: also every call by which one process
// touches another of the same account, or learns what another does. Landlock keeps signals,
// ptrace and what is checked like ptrace inside the confinement; it does not keep prlimit, which can
// take a neighbour's last descriptor or its processor time, nor the scheduler's calls. What has a
// harmless use on oneself is refused only for others; the rest answers as if the kernel did not have
// it, which programs are prepared for (tail falls back from inotify to looking, Python from pidfd
// to waiting).

#if defined(__x86_64__)
#define FILTER_ARCH AUDIT_ARCH_X86_64
#elif defined(__aarch64__)
#define FILTER_ARCH AUDIT_ARCH_AARCH64
#else
#error "the filter is written for x86_64 and aarch64"
#endif
#if __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__
#error "the filter reads the lower half of an argument first"
#endif
// The same numbers on every architecture, for headers older than the calls.
#ifndef SYS_fchmodat2
#define SYS_fchmodat2 452 // Linux 6.6
#endif
#ifndef SYS_setxattrat
#define SYS_setxattrat 463 // Linux 6.13
#endif
#ifndef SYS_removexattrat
#define SYS_removexattrat 466 // Linux 6.13
#endif
#ifndef SYS_file_setattr
#define SYS_file_setattr 469 // Linux 6.17
#endif

enum { FILTER_MAX = 256 };

struct filter {
    struct sock_filter code[FILTER_MAX];
    unsigned short length;
    int overflow;
};

static void emit(struct filter *f, struct sock_filter instruction) {
    if (f->length == FILTER_MAX) f->overflow = 1;
    else f->code[f->length++] = instruction;
}

#define EMIT(f, ...) emit(f, (struct sock_filter)__VA_ARGS__)
#define LOAD(f, offset) EMIT(f, BPF_STMT(BPF_LD | BPF_W | BPF_ABS, (offset)))
#define LOAD_NUMBER(f) LOAD(f, offsetof(struct seccomp_data, nr))
#define LOAD_ARGUMENT(f, n) LOAD(f, offsetof(struct seccomp_data, args) + (n) * sizeof(uint64_t))
#define ANSWER(f, error) EMIT(f, BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ERRNO | (error)))

// Each rule below begins and ends with the call's number loaded. A process id, a command and the
// low flags are 32-bit values, and the kernel itself looks at no more than the lower half.

static void refuse(struct filter *f, long number, int error) {
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, 1));
    ANSWER(f, error);
}

// Refused unless argument `who` is 0, the caller itself.
static void refuse_others(struct filter *f, long number, int who) {
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, 4));
    LOAD_ARGUMENT(f, who);
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, 0, 1, 0));
    ANSWER(f, EPERM);
    LOAD_NUMBER(f);
}

// The same for a call whose first argument says of what its second is the number: 0 is the caller
// itself, or its group, unless the first argument is `everybody`, all processes of the account.
static void refuse_others_of(struct filter *f, long number, uint32_t everybody) {
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, 6));
    LOAD_ARGUMENT(f, 0);
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, everybody, 2, 0));
    LOAD_ARGUMENT(f, 1);
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, 0, 1, 0));
    ANSWER(f, EPERM);
    LOAD_NUMBER(f);
}

// Refused unless argument `which` is one of `values`, or below `below`.
static void refuse_but(struct filter *f, long number, int which, uint32_t below, const uint32_t *values, int count, int error) {
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, (uint8_t)(count + 4)));
    LOAD_ARGUMENT(f, which);
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JGE | BPF_K, below, 0, (uint8_t)(count + 1)));
    for (int i = 0; i < count; i++) EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, values[i], (uint8_t)(count - i), 0));
    ANSWER(f, error);
    LOAD_NUMBER(f);
}

// Refused when argument `which` has any of `bits`.
static void refuse_bits(struct filter *f, long number, int which, uint32_t bits) {
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, (uint32_t)number, 0, 4));
    LOAD_ARGUMENT(f, which);
    EMIT(f, BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, bits, 0, 1));
    ANSWER(f, EPERM);
    LOAD_NUMBER(f);
}

// `mode` is what a change of mode is answered with; attributes are answered as on a file system
// that has none, which whatever copies them passes over.
static void refuse_changes_by_path(struct filter *f, int mode) {
#if defined(__x86_64__)
    refuse(f, SYS_chmod, mode);
    refuse(f, SYS_chown, EPERM);
    refuse(f, SYS_lchown, EPERM);
#endif
    refuse(f, SYS_fchmodat, mode);
    refuse(f, SYS_fchmodat2, mode);
    refuse(f, SYS_fchownat, EPERM);
    refuse(f, SYS_setxattr, EOPNOTSUPP);
    refuse(f, SYS_lsetxattr, EOPNOTSUPP);
    refuse(f, SYS_setxattrat, EOPNOTSUPP);
    refuse(f, SYS_removexattr, EOPNOTSUPP);
    refuse(f, SYS_lremovexattr, EOPNOTSUPP);
    refuse(f, SYS_removexattrat, EOPNOTSUPP);
    refuse(f, SYS_file_setattr, EOPNOTSUPP);
    refuse(f, SYS_io_uring_setup, ENOSYS);
    refuse(f, SYS_io_uring_enter, ENOSYS);
    refuse(f, SYS_io_uring_register, ENOSYS);
}

static void refuse_neighbours(struct filter *f) {
    // Another process's limits, and its share and turn of the processors and the disk.
    refuse_others(f, SYS_prlimit64, 0);
    refuse_others(f, SYS_sched_setparam, 0);
    refuse_others(f, SYS_sched_setscheduler, 0);
    refuse_others(f, SYS_sched_setaffinity, 0);
    refuse_others(f, SYS_sched_setattr, 0);
    refuse_others_of(f, SYS_setpriority, 2 /* PRIO_USER */);
    refuse_others_of(f, SYS_ioprio_set, 3 /* IOPRIO_WHO_USER */);
    // Another process's memory, descriptors and pages: Landlock holds these too, at every version.
    refuse(f, SYS_ptrace, ENOSYS);
    refuse(f, SYS_process_vm_readv, ENOSYS);
    refuse(f, SYS_process_vm_writev, ENOSYS);
    refuse(f, SYS_process_madvise, ENOSYS);
    refuse(f, SYS_process_mrelease, ENOSYS);
    refuse(f, SYS_kcmp, ENOSYS);
    refuse(f, SYS_move_pages, ENOSYS);
    refuse(f, SYS_migrate_pages, ENOSYS);
    // A handle on another process: to signal it, to take its files, to be told of its end.
    refuse(f, SYS_pidfd_open, ENOSYS);
    refuse(f, SYS_pidfd_getfd, ENOSYS);
    refuse(f, SYS_pidfd_send_signal, ENOSYS);
    // Being told what happens in a folder one may not read: the names of a neighbour's files. A
    // folder that may be read tells it by a descriptor (F_NOTIFY).
#if defined(__x86_64__)
    refuse(f, SYS_inotify_init, ENOSYS);
#endif
    refuse(f, SYS_inotify_init1, ENOSYS);
    refuse(f, SYS_inotify_add_watch, ENOSYS);
    refuse(f, SYS_fanotify_init, ENOSYS);
    refuse(f, SYS_fanotify_mark, ENOSYS);
    // Linux's own commands of fcntl begin at 1024. Among them are that notice, and the lease and the
    // delegation of a file, which make whoever opens it wait for its holder. The few that programs
    // use are let through, and any the kernel learns later is not: F_DUPFD_CLOEXEC, the size of a
    // pipe, seals.
    static const uint32_t used[] = { 1030, 1031, 1032, 1033, 1034 };
    refuse_but(f, SYS_fcntl, 1, 1024, used, sizeof used / sizeof *used, EINVAL);
    // Sockets of the machine they run on, and no other family: Landlock knows only TCP, and each of
    // the others (vsock, alg, packet, netlink and dozens more) is a way into the kernel.
    static const uint32_t local[] = { 1 /* AF_UNIX */ };
    refuse_but(f, SYS_socket, 0, 0, local, 1, EAFNOSUPPORT);
    refuse_but(f, SYS_socketpair, 0, 0, local, 1, EAFNOSUPPORT);
    // Modes and attributes of a file they have open, as those by path: whoever takes over what they
    // wrote reads it by its mode, and an access list would take that away whatever the mode says.
    refuse(f, SYS_fchmod, 0);
    refuse(f, SYS_fchown, EPERM);
    refuse(f, SYS_fsetxattr, EOPNOTSUPP);
    refuse(f, SYS_fremovexattr, EOPNOTSUPP);
    // Files by number instead of by path.
    refuse(f, SYS_name_to_handle_at, ENOSYS);
    refuse(f, SYS_open_by_handle_at, ENOSYS);
    // Keys belong to the account, not to the container: the application's is the same one.
    refuse(f, SYS_add_key, ENOSYS);
    refuse(f, SYS_request_key, ENOSYS);
    refuse(f, SYS_keyctl, ENOSYS);
    // Namespaces of one's own, with every privilege inside them, and ways into the kernel that
    // nothing here needs. The flags of clone3 are in memory, where no filter sees them; without it
    // the C library uses clone.
    refuse(f, SYS_unshare, EPERM);
    refuse(f, SYS_setns, EPERM);
    refuse_bits(f, SYS_clone, 0, 0x7E020000 /* CLONE_NEWNS, CGROUP, UTS, IPC, USER, PID, NET */);
    refuse(f, SYS_clone3, ENOSYS);
    refuse(f, SYS_userfaultfd, ENOSYS);
    refuse(f, SYS_perf_event_open, ENOSYS);
    refuse(f, SYS_bpf, ENOSYS);
    refuse(f, SYS_syslog, EPERM);
}

static int lay_filter(int keep_apart) {
    static struct filter f;
    // Another architecture's calls (a 32-bit program) have other numbers: refused outright.
    LOAD(&f, offsetof(struct seccomp_data, arch));
    EMIT(&f, BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, FILTER_ARCH, 1, 0));
    EMIT(&f, BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_KILL_PROCESS));
    LOAD_NUMBER(&f);
#if defined(__x86_64__)
    // The x32 calls of the same architecture carry this bit and would bypass the numbers below.
    EMIT(&f, BPF_JUMP(BPF_JMP | BPF_JGE | BPF_K, 0x40000000, 0, 1));
    EMIT(&f, BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_KILL_PROCESS));
#endif
    // A stranger's program is told that a change of mode was made, and none is: cp -a, tar and
    // Python's shutil give up when it is refused, and nothing here depends on the mode of what they
    // copy, since no file of theirs is run and only its bytes are taken.
    refuse_changes_by_path(&f, keep_apart ? 0 : EPERM);
    if (keep_apart) refuse_neighbours(&f);
    EMIT(&f, BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ALLOW));
    if (f.overflow) return complain("the filter did not fit"), -1;
    struct sock_fprog program = { .len = f.length, .filter = f.code };
    if (prctl(PR_SET_SECCOMP, SECCOMP_MODE_FILTER, &program) != 0) return complain("seccomp: %s", strerror(errno)), -1;
    return 0;
}

// ---------------------------------------------------------------------------------------------
// The child: everything between fork and exec. Any failure writes one byte to `failed_fd` (closed
// by a successful exec) and exits, so the parent knows nothing of the compile ran.

__attribute__((noreturn)) static void fail_child(int failed_fd) {
    (void)!write(failed_fd, "x", 1);
    _exit(EXIT_LAUNCHER);
}

static void set_limit(int resource, rlim_t soft, rlim_t hard, const char *name, int failed_fd) {
    struct rlimit limit = { .rlim_cur = soft, .rlim_max = hard };
    if (setrlimit(resource, &limit) != 0) {
        complain("setrlimit(%s): %s", name, strerror(errno));
        fail_child(failed_fd);
    }
}

// The compile is the first the kernel ends when the container runs out of memory, before the service
// or a launcher. Raising one's own score needs no privilege.
static int raise_oom_score(void) {
    int fd = open("/proc/self/oom_score_adj", O_WRONLY | O_CLOEXEC);
    if (fd < 0) return complain("oom_score_adj: %s", strerror(errno)), -1;
    ssize_t written = write(fd, "1000", 4);
    int saved = errno;
    close(fd);
    if (written != 4) return complain("oom_score_adj: %s", written < 0 ? strerror(saved) : "short write"), -1;
    return 0;
}

// Marks every descriptor above the standard three close-on-exec, so the compile inherits none of
// this program's. close_range does it at once (Linux 5.9); before that the open ones are listed.
static int close_inherited(void) {
    if (syscall(SYS_close_range, 3U, ~0U, 4U /* CLOSE_RANGE_CLOEXEC */) == 0) return 0;
    if (errno != ENOSYS && errno != EINVAL) return complain("close_range: %s", strerror(errno)), -1;
    DIR *open_fds = opendir("/proc/self/fd");
    if (open_fds == NULL) return complain("/proc/self/fd: %s", strerror(errno)), -1;
    int own = dirfd(open_fds), failed = 0;
    struct dirent *entry;
    while ((entry = readdir(open_fds)) != NULL && !failed) {
        char *end = NULL;
        long fd = strtol(entry->d_name, &end, 10);
        if (end == entry->d_name || *end != '\0' || fd < 3 || fd == own) continue;
        if (fcntl((int)fd, F_SETFD, FD_CLOEXEC) != 0 && errno != EBADF) failed = 1;
    }
    closedir(open_fds);
    return failed ? (complain("FD_CLOEXEC: %s", strerror(errno)), -1) : 0;
}

__attribute__((noreturn)) static void start_child(const struct options *o, int failed_fd, pid_t parent, const sigset_t *mask) {
    // A process group and session of its own: the stop reaches the whole group at once, and the
    // compile has no terminal of the server's.
    if (setsid() < 0) complain("setsid: %s", strerror(errno)), fail_child(failed_fd);
    // If this program is killed outright, the compile goes with it rather than run on unwatched.
    if (prctl(PR_SET_PDEATHSIG, SIGKILL) != 0 || getppid() != parent) fail_child(failed_fd);
    // Before Landlock, which leaves /proc out of the compile's reach.
    if (raise_oom_score() != 0) fail_child(failed_fd);
    set_limit(RLIMIT_AS, o->as_bytes, o->as_bytes, "AS", failed_fd);
    // The soft limit sends SIGXCPU, which names the cause; the hard one, a little later, ends a
    // program that ignores it.
    set_limit(RLIMIT_CPU, o->cpu_seconds, o->cpu_seconds + 5, "CPU", failed_fd);
    set_limit(RLIMIT_FSIZE, o->fsize_bytes, o->fsize_bytes, "FSIZE", failed_fd);
    set_limit(RLIMIT_CORE, 0, 0, "CORE", failed_fd);
    set_limit(RLIMIT_NOFILE, o->nofile, o->nofile, "NOFILE", failed_fd);
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0) complain("no_new_privs: %s", strerror(errno)), fail_child(failed_fd);
    if (o->landlock) {
        // ABI 0 — no Landlock here — is a failure like any other: nothing starts unconfined that
        // was to be confined. The filter belongs to the same confinement.
        if (confine(o, landlock_abi()) != 0 || lay_filter(o->keep_apart) != 0) fail_child(failed_fd);
    } else {
        struct stat rw;
        if (stat(o->rw, &rw) != 0 || !S_ISDIR(rw.st_mode)) complain("--rw %s is not a directory", o->rw), fail_child(failed_fd);
    }
    if (chdir(o->chdir_to) != 0) complain("chdir(%s): %s", o->chdir_to, strerror(errno)), fail_child(failed_fd);
    if (close_inherited() != 0) fail_child(failed_fd);
    // The parent's blocked signals and ignored SIGPIPE are inherited across exec; the compile
    // starts with neither.
    if (signal(SIGPIPE, SIG_DFL) == SIG_ERR || sigprocmask(SIG_SETMASK, mask, NULL) != 0) fail_child(failed_fd);
    execv(o->program[0], o->program);
    complain("execv(%s): %s", o->program[0], strerror(errno));
    fail_child(failed_fd);
}


// ---------------------------------------------------------------------------------------------
// The parent.

static long long now_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (long long)t.tv_sec * 1000 + t.tv_nsec / 1000000;
}

// The container's count of processes the kernel killed for want of memory; -1 when not readable.
static long long oom_kills(void) {
    FILE *events = fopen("/sys/fs/cgroup/memory.events", "re");
    if (events == NULL) return -1;
    char key[64];
    long long value, found = -1;
    while (fscanf(events, "%63s %lld", key, &value) == 2)
        if (strcmp(key, "oom_kill") == 0) found = value;
    fclose(events);
    return found;
}

// Whether the child has ended, without reaping it: while it is a zombie its id cannot be given to
// another process, so its process group can still be signalled safely. An error other than an
// interrupted call (ECHILD: it is not this program's child any more) also counts as ended, and the
// wait4 that follows says so.
static int child_ended(pid_t child) {
    siginfo_t info = { 0 };
    if (waitid(P_PID, (id_t)child, &info, WEXITED | WNOHANG | WNOWAIT) != 0) return errno != EINTR;
    return info.si_pid == child;
}

// Reaps processes the compile detached that have ended meanwhile, never the child itself.
static void reap_others(pid_t child) {
    for (;;) {
        siginfo_t info = { 0 };
        if (waitid(P_ALL, 0, &info, WEXITED | WNOHANG | WNOWAIT) != 0 || info.si_pid == 0 || info.si_pid == child) return;
        if (waitpid(info.si_pid, NULL, WNOHANG) <= 0) return;
    }
}

// ---------------------------------------------------------------------------------------------
// The processes of the compile: every process descended from this one, read from /proc (this
// program is not confined). As subreaper this program becomes the parent of every process whose
// own parent ends, so whatever the compile started, however it detached itself — a session of its
// own, a double fork — stays a descendant.

struct process {
    pid_t pid, parent;
    char state;
    long tasks; // threads, each of which counts against the container's process limit
    int mine;
};

struct process_table {
    struct process *items;
    size_t count, room;
};

static int table_add(struct process_table *t, struct process p) {
    if (t->count == t->room) {
        size_t room = t->room == 0 ? 256 : t->room * 2;
        struct process *grown = realloc(t->items, room * sizeof *grown);
        if (grown == NULL) return -1;
        t->items = grown;
        t->room = room;
    }
    t->items[t->count++] = p;
    return 0;
}

// One process's parent, state and thread count from /proc/PID/stat; -1 when it has ended or the
// line cannot be read.
static int read_process(pid_t pid, struct process *p) {
    char path[64], stat_line[1024];
    snprintf(path, sizeof path, "/proc/%d/stat", (int)pid);
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return -1;
    ssize_t length = read(fd, stat_line, sizeof stat_line - 1);
    close(fd);
    if (length <= 0) return -1;
    stat_line[length] = '\0';
    // "pid (name) state ppid … num_threads": the name may hold spaces and brackets, so the fields
    // are counted from the last ')'. num_threads is the 20th field.
    char *after = strrchr(stat_line, ')');
    *p = (struct process){ .pid = pid };
    if (after == NULL
        || sscanf(after + 1, " %c %d %*d %*d %*d %*d %*u %*u %*u %*u %*u %*u %*u %*d %*d %*d %*d %ld", &p->state, &p->parent,
                  &p->tasks)
               != 3)
        return -1;
    return 0;
}

// Lists every process, marking this one's descendants. -1 when /proc cannot be read or memory runs
// out: the caller then knows nothing, which is never taken for "none".
static int read_processes(pid_t self, struct process_table *t) {
    t->count = 0;
    DIR *proc = opendir("/proc");
    if (proc == NULL) return complain("/proc: %s", strerror(errno)), -1;
    int failed = 0;
    struct dirent *entry;
    while (!failed && (entry = readdir(proc)) != NULL) {
        unsigned long long pid;
        struct process p;
        if (parse_number(entry->d_name, &pid) != 0 || pid > INT32_MAX || read_process((pid_t)pid, &p) != 0) continue;
        failed = table_add(t, p) != 0;
    }
    closedir(proc);
    if (failed) return complain("out of memory listing processes"), -1;
    // Descendants: this one's children, then theirs, until a pass adds none.
    for (int added = 1; added;) {
        added = 0;
        for (size_t i = 0; i < t->count; i++) {
            if (t->items[i].mine) continue;
            int mine = t->items[i].parent == self;
            for (size_t j = 0; !mine && j < t->count; j++) mine = t->items[j].mine && t->items[j].pid == t->items[i].parent;
            if (mine) t->items[i].mine = added = 1;
        }
    }
    return 0;
}

static int is_living(const struct process *p) { return p->mine && p->state != 'Z' && p->state != 'X'; }

static int listed_living(const struct process_table *t, pid_t pid) {
    for (size_t i = 0; i < t->count; i++)
        if (t->items[i].pid == pid && is_living(&t->items[i])) return 1;
    return 0;
}

// Signals one descendant found in `t`. A process id is only a number: a grandchild that ended and
// was reaped by its own parent frees its number for any process at all. So the process is pinned
// with a pidfd first, then read again, and signalled only when its parent is still this program or
// one of its descendants; a number given meanwhile to a process outside the compile is left alone.
// Without pidfds (Linux before 5.3) the plain number is signalled.
static void signal_descendant(pid_t self, const struct process_table *t, pid_t pid, int signal_number) {
    int pidfd = (int)syscall(SYS_pidfd_open, pid, 0);
    if (pidfd < 0) {
        if (errno == ENOSYS) kill(pid, signal_number);
        return; // ESRCH: ended meanwhile
    }
    struct process again;
    if (read_process(pid, &again) == 0 && (again.parent == self || listed_living(t, again.parent)))
        (void)syscall(SYS_pidfd_send_signal, pidfd, signal_number, NULL, 0);
    close(pidfd);
}

// The threads of the compile's living processes; -1 when they cannot be counted.
static long compile_tasks(pid_t self, struct process_table *t) {
    if (read_processes(self, t) != 0) return -1;
    long tasks = 0;
    for (size_t i = 0; i < t->count; i++)
        if (is_living(&t->items[i])) tasks += t->items[i].tasks > 0 ? t->items[i].tasks : 1;
    return tasks;
}

// Stops every living descendant, then kills them all, and answers how many were alive: -1 when
// /proc could not be read. Stopped first, round after round and with no pause, until a round finds
// none it had not already stopped: a stopped process cannot fork, so the set then killed is the
// whole tree however fast it forks, where killing round by round lets what was not yet reached
// refill it. Gives up stopping at `give_up` and kills what it has found. Nothing is reaped here.
static int stop_and_kill(pid_t self, struct process_table *now, struct process_table *before, long long give_up) {
    before->count = 0;
    if (read_processes(self, now) != 0) return -1;
    for (;;) {
        int fresh = 0;
        for (size_t i = 0; i < now->count; i++) {
            if (!is_living(&now->items[i])) continue;
            if (!listed_living(before, now->items[i].pid)) fresh++;
            signal_descendant(self, now, now->items[i].pid, SIGSTOP);
        }
        if (fresh == 0 || now_ms() >= give_up) break;
        struct process_table swap = *before;
        *before = *now;
        *now = swap;
        if (read_processes(self, now) != 0) return -1;
    }
    int alive = 0;
    for (size_t i = 0; i < now->count; i++) {
        if (!is_living(&now->items[i])) continue;
        alive++;
        signal_descendant(self, now, now->items[i].pid, SIGKILL);
    }
    return alive;
}

enum reason { REASON_NONE, REASON_TIMEOUT, REASON_CANCELLED, REASON_CPU, REASON_FILE_SIZE, REASON_OOM, REASON_PROCESSES };

enum { STARTED_NO = 0, STARTED_YES = 1, STARTED_UNKNOWN = 2 };

struct outcome {
    int started, status, status_known, launcher_killed, exit_code;
    enum reason reason;
    long long wall_ms, child_cpu_ms, oom_delta;
    int leftovers_ended, leftovers_remaining;
    struct rusage usage;
};

// Ends everything of the compile still alive, and reaps it. When this program has no child left at
// all (ECHILD), nothing of the compile runs. Gives up after LEFTOVER_MS and says how many were
// still alive then — at least one, since the kernel has just said children exist.
static void end_leftovers(pid_t self, struct outcome *out, struct process_table *now, struct process_table *before) {
    long long give_up = now_ms() + LEFTOVER_MS;
    for (;;) {
        pid_t reaped;
        while ((reaped = waitpid(-1, NULL, WNOHANG)) > 0) out->leftovers_ended++;
        if (reaped < 0 && errno == ECHILD) {
            out->leftovers_remaining = 0;
            return;
        }
        int alive = stop_and_kill(self, now, before, give_up);
        if (now_ms() >= give_up || alive < 0) {
            // Unknown counts as one: only a count of zero may be believed.
            out->leftovers_remaining = alive < 1 ? 1 : alive;
            return;
        }
        // While something was alive the next round starts at once; with only processes that are
        // dying or dead and not yet reaped, a millisecond lets them finish.
        if (alive == 0) {
            struct timespec pause = { 0, 1000000L };
            nanosleep(&pause, NULL);
        }
    }
}

// Waits for the child's end, its deadline, a stop signal, the stop file, this program's own parent
// going away, or the compile passing its task ceiling. On a deadline or a stop the whole group gets
// SIGTERM, and SIGKILL after --kill-after; past the task ceiling, or when the tasks cannot be
// counted, every process of the compile is stopped and killed at once. Finding those processes needs
// a descriptor and memory; killing the group needs neither, so that is done whatever became of the
// rest, and again at the next look when it failed: only a kill that was sent counts as one. Returns
// with the child a zombie.
static void supervise(const struct options *o, pid_t child, pid_t self, pid_t parent, long long started_ms, struct outcome *out,
                      struct process_table *now, struct process_table *before) {
    sigset_t waited;
    sigemptyset(&waited);
    sigaddset(&waited, SIGTERM);
    sigaddset(&waited, SIGINT);
    sigaddset(&waited, SIGCHLD);
    sigaddset(&waited, SIGALRM);
    long long deadline = started_ms + (long long)o->timeout_seconds * 1000, kill_at = -1;
    for (;;) {
        if (child_ended(child)) return;
        long long now_at = now_ms();
        if (out->reason == REASON_NONE) {
            // The one that started this program is gone (a server that died, in local mode): nobody
            // waits for the compile any more, and a restarted server may sweep its directory.
            if (getppid() != parent) out->reason = REASON_CANCELLED;
            else if (now_at >= deadline) out->reason = REASON_TIMEOUT;
            else if (access(o->stop_file, F_OK) == 0 || errno != ENOENT) out->reason = REASON_CANCELLED;
            else if (o->max_tasks > 0) {
                long tasks = compile_tasks(self, now);
                if (tasks < 0 || (unsigned long long)tasks > o->max_tasks) {
                    out->reason = REASON_PROCESSES;
                    kill_at = now_at;
                    (void)stop_and_kill(self, now, before, now_at + LEFTOVER_MS);
                    out->launcher_killed = kill(-child, SIGKILL) == 0;
                }
            }
            if (out->reason == REASON_TIMEOUT || out->reason == REASON_CANCELLED) {
                kill(-child, SIGTERM);
                kill_at = now_at + (long long)o->kill_after_seconds * 1000;
            }
        } else if (!out->launcher_killed && now_at >= kill_at) {
            out->launcher_killed = kill(-child, SIGKILL) == 0;
        }
        struct timespec slice = { 0, SLICE_MS * 1000000L };
        siginfo_t info;
        int signal_number = sigtimedwait(&waited, &info, &slice);
        if ((signal_number == SIGTERM || signal_number == SIGINT) && out->reason == REASON_NONE) {
            out->reason = REASON_CANCELLED;
            kill(-child, SIGTERM);
            kill_at = now_ms() + (long long)o->kill_after_seconds * 1000;
        } else if (signal_number == SIGCHLD) reap_others(child);
        else if (signal_number < 0 && errno != EAGAIN && errno != EINTR) complain("sigtimedwait: %s", strerror(errno));
    }
}

// Why the compile ended, as far as this program can tell. Not attested: a process of the compile
// may itself send Therion SIGXCPU, SIGXFSZ or SIGKILL, which relabels a failure (it can never turn
// one into a success, since the exit code is the kernel's).
static enum reason reason_of(const struct options *o, const struct outcome *out) {
    if (out->reason != REASON_NONE || !out->status_known || !WIFSIGNALED(out->status)) return out->reason;
    int signal_number = WTERMSIG(out->status);
    if (signal_number == SIGXCPU) return REASON_CPU;
    if (signal_number == SIGXFSZ) return REASON_FILE_SIZE;
    if (signal_number == SIGKILL && !out->launcher_killed) {
        // The hard CPU limit kills outright; a kill the kernel sent for want of memory moves the
        // container's counter. Neither is guessed from anything else, and the counter is believed
        // only when the caller says this compile is the only one in the container: beside another,
        // it may have moved for the other's processes.
        if (out->child_cpu_ms >= (long long)o->cpu_seconds * 1000) return REASON_CPU;
        if (o->oom_from_container && out->oom_delta > 0) return REASON_OOM;
    }
    return REASON_NONE;
}

// ---------------------------------------------------------------------------------------------
// The report: written to FILE.part and renamed to FILE, so a reader never sees half of it.

struct text {
    char data[REPORT_MAX];
    size_t length;
    int overflow;
};

static void append(struct text *t, const char *format, ...) {
    va_list args;
    va_start(args, format);
    int n = vsnprintf(t->data + t->length, sizeof t->data - t->length, format, args);
    va_end(args);
    if (n < 0 || (size_t)n >= sizeof t->data - t->length) t->overflow = 1;
    else t->length += (size_t)n;
}

static const char *const REASONS[] = { "null", "\"timeout\"", "\"cancelled\"", "\"cpu\"", "\"file-size\"", "\"oom\"", "\"processes\"" };

static int write_report(const struct options *o, const struct outcome *out, int abi) {
    struct text t = { .length = 0, .overflow = 0 };
    const struct rusage *u = &out->usage;
    append(&t, "{\"schema\":\"silexgis/step-resources@1\",\"source\":\"wait4\",\"started\":%s",
           out->started == STARTED_YES ? "true" : out->started == STARTED_NO ? "false" : "null");
    if (out->started == STARTED_YES) {
        append(&t, ",\"wallMs\":%lld,\"userMs\":%lld,\"sysMs\":%lld,\"maxRssKiB\":%ld", out->wall_ms,
               (long long)u->ru_utime.tv_sec * 1000 + u->ru_utime.tv_usec / 1000,
               (long long)u->ru_stime.tv_sec * 1000 + u->ru_stime.tv_usec / 1000, u->ru_maxrss);
        append(&t, ",\"minorFaults\":%ld,\"majorFaults\":%ld,\"blockInKiB\":%ld,\"blockOutKiB\":%ld", u->ru_minflt, u->ru_majflt,
               u->ru_inblock / 2, u->ru_oublock / 2);
        if (out->status_known && WIFSIGNALED(out->status)) append(&t, ",\"signal\":%d", WTERMSIG(out->status));
        else append(&t, ",\"signal\":null");
        append(&t, ",\"killedBy\":%s", REASONS[reason_of(o, out)]);
    }
    // Whenever the compile may have run, what was left of it is said: also when whether it started
    // could not be told.
    if (out->started != STARTED_NO)
        append(&t, ",\"leftoverProcesses\":%d,\"leftoversRemaining\":%d", out->leftovers_ended, out->leftovers_remaining);
    append(&t, ",\"exitCode\":%d", out->exit_code);
    append(&t, ",\"limits\":{\"addressSpaceBytes\":%llu,\"cpuSeconds\":%llu,\"fileSizeBytes\":%llu,\"timeoutSeconds\":%llu}",
           o->as_bytes, o->cpu_seconds, o->fsize_bytes, o->timeout_seconds);
    if (o->landlock)
        append(&t, ",\"confinement\":{\"mechanism\":\"landlock\",\"abi\":%d,\"scopes\":[%s%s]}", abi,
               abi >= 6 ? "\"signal\",\"abstract-unix-socket\"" : "", abi >= 4 ? (abi >= 6 ? ",\"tcp\"" : "\"tcp\"") : "");
    else append(&t, ",\"confinement\":{\"mechanism\":\"none\",\"abi\":null,\"scopes\":[]}");
    // The container's counter, whoever's processes moved it: see reason_of.
    if (out->oom_delta >= 0) append(&t, ",\"container\":{\"oomKillsDelta\":%lld}", out->oom_delta);
    append(&t, "}\n");
    if (t.overflow) return complain("the report did not fit"), -1;

    char part[4096];
    if (snprintf(part, sizeof part, "%s.part", o->report) >= (int)sizeof part) return complain("--report is too long"), -1;
    int fd = open(part, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0600);
    if (fd < 0) return complain("cannot create %s: %s", part, strerror(errno)), -1;
    size_t written = 0;
    while (written < t.length) {
        ssize_t n = write(fd, t.data + written, t.length - written);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) {
            complain("cannot write %s: %s", part, strerror(errno));
            close(fd);
            unlink(part);
            return -1;
        }
        written += (size_t)n;
    }
    if (fsync(fd) != 0 || close(fd) != 0 || rename(part, o->report) != 0) {
        complain("cannot finish %s: %s", o->report, strerror(errno));
        unlink(part);
        return -1;
    }
    return 0;
}

// ---------------------------------------------------------------------------------------------

static int run(int argc, char **argv, const sigset_t *original_mask) {
    struct options o;
    if (parse_options(argc, argv, &o) != 0) return EXIT_LAUNCHER;
    // Everything this program does from here is for a report; a closed standard error must not
    // end it with SIGPIPE.
    if (signal(SIGPIPE, SIG_IGN) == SIG_ERR) return complain("signal(SIGPIPE)"), EXIT_LAUNCHER;
    if (prctl(PR_SET_CHILD_SUBREAPER, 1) != 0) return complain("subreaper: %s", strerror(errno)), EXIT_LAUNCHER;

    struct outcome out = { .exit_code = EXIT_LAUNCHER, .oom_delta = -1 };
    struct process_table now = { 0 }, before = { 0 };
    int abi = o.landlock ? landlock_abi() : 0;
    long long oom_before = oom_kills();
    int failed_pipe[2];
    if (pipe2(failed_pipe, O_CLOEXEC) != 0) return complain("pipe: %s", strerror(errno)), EXIT_LAUNCHER;

    pid_t self = getpid(), parent = getppid();
    long long started_ms = now_ms();
    pid_t child = fork();
    if (child < 0) return complain("fork: %s", strerror(errno)), EXIT_LAUNCHER;
    if (child == 0) {
        close(failed_pipe[0]);
        start_child(&o, failed_pipe[1], self, original_mask);
    }
    close(failed_pipe[1]);
    char byte;
    ssize_t got;
    do got = read(failed_pipe[0], &byte, 1);
    while (got < 0 && errno == EINTR);
    close(failed_pipe[0]);

    if (got != 0) {
        // Nothing of the compile ran: the child failed before exec. Or its state cannot be told —
        // and then it is killed rather than waited for without a deadline, in case it did start,
        // and the report says that it is not known whether it started, with what was left.
        if (got < 0) {
            out.started = STARTED_UNKNOWN;
            kill(-child, SIGKILL);
            kill(child, SIGKILL);
        }
        while (waitpid(child, NULL, 0) < 0 && errno == EINTR) { }
        if (got < 0) end_leftovers(self, &out, &now, &before);
        (void)write_report(&o, &out, abi);
        free(now.items);
        free(before.items);
        return EXIT_LAUNCHER;
    }

    out.started = STARTED_YES;
    supervise(&o, child, self, parent, started_ms, &out, &now, &before);
    // The child is a zombie: its process group can be killed without the id having been reused.
    kill(-child, SIGKILL);
    struct rusage child_usage;
    memset(&child_usage, 0, sizeof child_usage);
    int waited;
    while ((waited = (int)wait4(child, &out.status, 0, &child_usage)) < 0 && errno == EINTR) { }
    // A failed wait4 cannot happen to this program's own unreaped child; were it to, the exit code is
    // unknown (125), and what the compile left is still ended and reported below.
    if (waited < 0) complain("wait4: %s", strerror(errno));
    else out.status_known = 1;
    out.wall_ms = now_ms() - started_ms;
    out.child_cpu_ms = (long long)(child_usage.ru_utime.tv_sec + child_usage.ru_stime.tv_sec) * 1000
                       + (child_usage.ru_utime.tv_usec + child_usage.ru_stime.tv_usec) / 1000;
    long long oom_after = oom_kills();
    if (oom_before >= 0 && oom_after >= oom_before) out.oom_delta = oom_after - oom_before;

    end_leftovers(self, &out, &now, &before);
    free(now.items);
    free(before.items);
    // Everything this program reaped: the child and its tree, and what it left: the largest single
    // process, the sums of the times and the counts.
    if (getrusage(RUSAGE_CHILDREN, &out.usage) != 0) out.usage = child_usage;

    out.exit_code = out.reason == REASON_TIMEOUT                    ? EXIT_TIMED_OUT
                    : !out.status_known                             ? EXIT_LAUNCHER
                    : WIFEXITED(out.status)                         ? WEXITSTATUS(out.status)
                    : WIFSIGNALED(out.status)                       ? 128 + WTERMSIG(out.status)
                                                                    : EXIT_LAUNCHER;
    if (write_report(&o, &out, abi) != 0) return EXIT_LAUNCHER;
    return out.exit_code;
}

int main(int argc, char **argv) {
    // Blocked first of all: a stop that arrives before the wait loop is waiting for it is kept,
    // not acted on by the default disposition, which would end this program without a report.
    sigset_t blocked, original;
    sigemptyset(&blocked);
    sigaddset(&blocked, SIGTERM);
    sigaddset(&blocked, SIGINT);
    sigaddset(&blocked, SIGCHLD);
    sigaddset(&blocked, SIGALRM);
    if (sigprocmask(SIG_BLOCK, &blocked, &original) != 0) return complain("sigprocmask: %s", strerror(errno)), EXIT_LAUNCHER;

    if (argc == 2 && strcmp(argv[1], "probe") == 0) {
        printf("{\"launcher\":1,\"landlockAbi\":%d}\n", landlock_abi());
        return fflush(stdout) == 0 ? 0 : EXIT_LAUNCHER;
    }
    if (argc >= 2 && strcmp(argv[1], "run") == 0) return run(argc, argv, &original);
    complain("usage: silexgis-compile-launch probe | run --report FILE … -- PROGRAM [ARG]…");
    return EXIT_LAUNCHER;
}

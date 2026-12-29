// SPDX-License-Identifier: AGPL-3.0-or-later
//
// silexgis-shell-serve: the first process of the command runner's container. Runs one job the
// application leaves in a folder both containers mount, through silexgis-compile-launch, and then
// ends, whatever became of the job; the container's restart policy starts it anew for the next.
//
//   silexgis-shell-serve WORK
//
// Why one job in a life. When the first process of a process namespace ends, the kernel kills all
// the others in it and lets the end be seen only once the last of them is gone. That is the one
// statement about a stranger's processes that they have no part in: no report, no list of processes
// and no count of children is needed for it. So this program never says that a job is over. It ends,
// and the next life says it of the job the last one had.
//
// Why an account of its own. The kernel counts some things per account and for the whole machine,
// whatever container they are used in: what epoll watches, the pages of pipes, signals that wait,
// inotify. Commands that use one of them up take it from every other process of their account, so the
// application's must be another. The two share a group instead. What the commands made with rights for
// their own account only is opened to the group by the next life, before it says that the job is over.
//
// Why files and not a port: the container has no network at all, so nothing a command does can
// reach anything, and there is no request to authenticate.
//
//   WORK/life.lock             this program's: held for as long as it lives, so that two containers
//                              on one volume by mistake take turns
//   WORK/ready.json            this program's: the image it was built from and what the kernel can
//                              confine; written when it is ready to take a job
//   WORK/beat                  this program's: changes twice a second while it lives. What says so
//                              is that it changes, not when: a command can set the date of any file
//                              of this account
//   WORK/short-lives           this program's: see end_life
//   WORK/jobs/ID/script        the application's: the commands, for /bin/sh -eu
//   WORK/jobs/ID/in/           the application's: what they may read
//   WORK/jobs/ID/run/          the application's: where they run and may write (run/out, run/tmp)
//   WORK/jobs/ID/seconds       the application's: how long they may take
//   WORK/jobs/ID/bytes         the application's: the most they may have written under run/
//   WORK/jobs/ID/entries       the application's: the most files and folders they may have there
//   WORK/jobs/ID/go            the application's, last: the job is whole. Taking it is renaming it to
//                              taken, and taking it back is renaming it too, so that one side wins
//   WORK/jobs/ID/stop          the application's: stop it
//   WORK/jobs/ID/taken         this program's
//   WORK/jobs/ID/log           this program's: what they printed. They have a pipe and never the file,
//                              which they could cut, fill with nothing, or lock
//   WORK/jobs/ID/too-much      this program's: they were ended because they had written too much, or it
//                              is nested too deep to look at
//   WORK/jobs/ID/report        the launcher's: how it ended; worth nothing before over is there
//   WORK/jobs/ID/over          a later life's: nothing of the job can still be running
//
// A command can write only its own run/ and read only its own script and in/ and the system's
// folders: the launcher lays Landlock on it, and a kernel whose Landlock is too old runs nothing here.
//
// Built static, as the launcher is.
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <linux/landlock.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/random.h>
#include <sys/stat.h>
#include <sys/statvfs.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

static const char LAUNCHER[] = "/usr/local/bin/silexgis-compile-launch";
static const char IMAGE_FILE[] = "/etc/silexgis-shell-image";
enum { PATH_ROOM = 1024, ID_LENGTH = 32, TICK_MS = 100, BEAT_MS = 500 };
// The Landlock from which a command can signal nothing outside its own confinement (Linux 6.12).
enum { LEAST_LANDLOCK = 6 };
// What the launcher may need past the job's time: its SIGTERM's patience, its search for what was
// left (ten seconds), and a margin. After that this program ends without it.
enum { KILL_AFTER = 5, LAUNCHER_GRACE = KILL_AFTER + 10 + 5 };
// Docker waits 100 ms before it starts a container anew that lived for ten seconds, and twice as
// long as the last time, up to a minute, before one that lived for less.
enum { LONG_LIFE_MS = 10000, SHORT_LIVES = 4 };
// Between two containers on one volume the lock goes a moment before the last command does.
enum { AFTER_ANOTHER_MS = 5000 };
// How often what the commands wrote is summed; how deep their folders are followed; and what is kept
// of what they print.
enum { LOOK_MS = 1000, DEEPEST = 64, LOG_BYTES = 16 << 20 };
// The volume is on a disk that others use: below this the commands are ended, whatever they wrote.
static const unsigned long long FREE_FLOOR = 512ULL << 20;
// What this program makes is for the application too, which is in its group.
enum { SHARED_FILE = 0660, SHARED_FOLDER = 0770 };

static char work[PATH_ROOM / 2];
static int beat = -1;
static int printed = -1, log_file = -1;
static size_t logged;
static long long born;
static volatile sig_atomic_t stopping;

static void on_stop(int signal_number) {
    (void)signal_number;
    stopping = 1;
}

static long long now_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (long long)t.tv_sec * 1000 + t.tv_nsec / 1000000;
}

static int joined(char *out, const char *format, const char *a, const char *b) {
    int n = snprintf(out, PATH_ROOM, format, work, a, b);
    return n > 0 && n < PATH_ROOM ? 0 : -1;
}

// The first bytes of a small ordinary file, ended by a zero; -1 when it is not there or is not one.
static ssize_t read_small(const char *path, char *buffer, size_t room) {
    int fd = open(path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0) return -1;
    struct stat s;
    ssize_t length = fstat(fd, &s) == 0 && S_ISREG(s.st_mode) ? read(fd, buffer, room - 1) : -1;
    close(fd);
    if (length >= 0) buffer[length] = '\0';
    return length;
}

static int exists(const char *path) {
    struct stat s;
    return lstat(path, &s) == 0;
}

static int write_new(const char *path, const char *text) {
    int fd = open(path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, SHARED_FILE);
    if (fd < 0) return -1;
    size_t length = strlen(text);
    int ok = write(fd, text, length) == (ssize_t)length;
    return close(fd) == 0 && ok ? 0 : -1;
}

// Puts a small file in place whole, whatever was there.
static int put(const char *name, const char *text) {
    char path[PATH_ROOM], part[PATH_ROOM];
    if (joined(path, "%s/%s%s", name, "") != 0 || joined(part, "%s/%s%s", name, ".part") != 0) return -1;
    unlink(part);
    return write_new(part, text) == 0 && rename(part, path) == 0 ? 0 : -1;
}

// A limit from the environment, within what makes sense; the default when it is not a number.
static unsigned long long limit(const char *name, unsigned long long fallback, unsigned long long least, unsigned long long most) {
    const char *text = getenv(name);
    if (text == NULL || *text < '0' || *text > '9') return fallback;
    char *end = NULL;
    errno = 0;
    unsigned long long value = strtoull(text, &end, 10);
    return errno != 0 || *end != '\0' || value < least || value > most ? fallback : value;
}

static void keep(const char *text, size_t length) {
    while (length > 0) {
        ssize_t n = write(log_file, text, length);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return; // a full disk is met by the look at the disk
        text += n;
        length -= (size_t)n;
    }
}

// Takes what the commands printed and keeps it, up to LOG_BYTES; answers whether there was anything.
static int take_printed(void) {
    static char piece[64 << 10];
    static const char cut[] = "\n[the commands printed more than is kept; the rest was left out here]\n";
    ssize_t n = printed < 0 ? 0 : read(printed, piece, sizeof piece);
    if (n < 0) return errno == EINTR;
    if (n == 0) {
        if (printed >= 0) close(printed);
        printed = -1;
        return 0;
    }
    if (logged < LOG_BYTES) {
        size_t room = LOG_BYTES - logged, length = (size_t)n < room ? (size_t)n : room;
        keep(piece, length);
        logged += length;
        if (logged == LOG_BYTES) keep(cut, sizeof cut - 1);
    }
    return 1;
}

// Waits a moment, and shows meanwhile that this program lives. Needs no descriptor but those it has.
static void tick(void) {
    static long long shown;
    long long now = now_ms();
    if (beat >= 0 && (shown == 0 || now - shown >= BEAT_MS)) {
        struct timespec t;
        char text[32];
        clock_gettime(CLOCK_REALTIME, &t);
        int length = snprintf(text, sizeof text, "%020lld\n", (long long)t.tv_sec * 1000 + t.tv_nsec / 1000000);
        (void)!pwrite(beat, text, (size_t)length, 0);
        shown = now;
    }
    struct pollfd from = { .fd = printed, .events = POLLIN }; // one below 0 is passed over
    if (poll(&from, 1, TICK_MS) > 0) (void)take_printed();
}

// Holds the volume for this life. The lock goes with this process, which is a moment before the
// kernel has ended the others of its namespace; Docker orders the lives of one container, but not
// those of two. So after another held it, a while is let pass.
static int have_the_volume(void) {
    char path[PATH_ROOM];
    if (joined(path, "%s/%s%s", "life.lock", "") != 0) return -1;
    int lock = open(path, O_RDWR | O_CREAT | O_NOFOLLOW | O_CLOEXEC, SHARED_FILE);
    if (lock < 0) return fprintf(stderr, "cannot open %s: %s\n", path, strerror(errno)), -1;
    int waited = 0;
    while (flock(lock, LOCK_EX | LOCK_NB) != 0) {
        if (errno != EWOULDBLOCK && errno != EINTR) return fprintf(stderr, "cannot lock %s: %s\n", path, strerror(errno)), -1;
        if (!waited) fputs("another command runner uses this volume: waiting for it to end\n", stderr);
        waited = 1;
        if (stopping) return -1;
        tick();
    }
    for (long long until = now_ms() + AFTER_ANOTHER_MS; waited && !stopping && now_ms() < until;) tick();
    return 0; // the lock stays open until this program ends
}

static int is_id(const char *name) {
    return strlen(name) == ID_LENGTH && strspn(name, "0123456789abcdef") == ID_LENGTH;
}

struct tally {
    unsigned long long bytes, entries, most_bytes, most_entries;
    int too_much;  // past one of the two, nested too deep, or not to be looked at
    int hand_over; // nothing runs any more: open everything to the group, and go on whatever was found
    int top;       // the folder the walk began in
    unsigned moved;
    unsigned char key[16]; // makes the names of what is moved up: the commands cannot have taken them
    int have_key;
};

enum { UP_ROOM = 64 };

static void name_up(char *out, const struct tally *t, unsigned number) {
    int length = snprintf(out, UP_ROOM, ".deep-");
    for (size_t i = 0; i < sizeof t->key; i++) length += snprintf(out + length, UP_ROOM - (size_t)length, "%02x", t->key[i]);
    snprintf(out + length, UP_ROOM - (size_t)length, "-%u", number);
}

// Gives a file or folder this account made its group's rights; nothing for one of the application's.
// Where it fails, the application finds what it cannot read or remove, and says so.
static void share(int at, const char *name, const struct stat *s, mode_t mode) {
    if (s->st_uid == geteuid() && (s->st_mode & 07777) != mode) (void)!fchmodat(at, name, mode, 0);
}

// Removes a folder of this account with all that is in it, however deep, with nothing running any more:
// for one that cannot be handed over, since only this account could remove it later. One folder is
// open at a time; the way back up is "..". Gives up at the first thing that cannot be removed.
static int remove_whole(int at, const char *name) {
    int here = openat(at, name, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
    unsigned long long depth = 0;
    while (here >= 0) {
        int copy = fcntl(here, F_DUPFD_CLOEXEC, 0), down = -1, stuck = 0;
        DIR *listing = copy < 0 ? NULL : fdopendir(copy);
        if (listing == NULL) {
            if (copy >= 0) close(copy);
            break;
        }
        rewinddir(listing);
        struct dirent *entry;
        while (down < 0 && !stuck && (entry = readdir(listing)) != NULL) {
            const char *inner = entry->d_name;
            if (strcmp(inner, ".") == 0 || strcmp(inner, "..") == 0) continue;
            struct stat s;
            if (fstatat(here, inner, &s, AT_SYMLINK_NOFOLLOW) != 0) stuck = 1;
            else if (!S_ISDIR(s.st_mode)) stuck = unlinkat(here, inner, 0) != 0;
            else if (unlinkat(here, inner, AT_REMOVEDIR) != 0) {
                share(here, inner, &s, SHARED_FOLDER);
                down = openat(here, inner, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
                stuck = down < 0;
            }
        }
        closedir(listing);
        if (stuck) break;
        if (down >= 0) depth++;
        else if (depth == 0) {
            close(here);
            return unlinkat(at, name, AT_REMOVEDIR);
        } else {
            depth--;
            down = openat(here, "..", O_RDONLY | O_DIRECTORY | O_CLOEXEC);
        }
        close(here);
        here = down;
    }
    if (here >= 0) close(here);
    return -1;
}

static void remove_or_say(int at, const char *name) {
    if (remove_whole(at, name) != 0)
        fputs("a folder an earlier job left can be neither handed over nor removed: another account may have made it. It stays on the volume, under gone\n", stderr);
}

// Sums what is under an open folder, by handles and without following a link, since the commands may
// be changing it meanwhile. Closes the folder.
static void walk(int folder, int depth, struct tally *t) {
    DIR *listing = fdopendir(folder);
    if (listing == NULL) {
        close(folder);
        t->too_much = 1;
        return;
    }
    struct dirent *entry;
    while ((!t->too_much || t->hand_over) && (errno = 0, entry = readdir(listing)) != NULL) {
        const char *name = entry->d_name;
        if (strcmp(name, ".") == 0 || strcmp(name, "..") == 0) continue;
        if (++t->entries > t->most_entries) t->too_much = 1;
        struct stat s;
        if (fstatat(folder, name, &s, AT_SYMLINK_NOFOLLOW) != 0) {
            if (errno != ENOENT) t->too_much = 1; // one that is gone takes no room
            continue;
        }
        if (S_ISREG(s.st_mode)) {
            t->bytes += (unsigned long long)s.st_size;
            if (t->bytes > t->most_bytes) t->too_much = 1;
            if (t->hand_over) share(folder, name, &s, SHARED_FILE);
        }
        if (!S_ISDIR(s.st_mode)) continue;
        // With nothing left running the name is still the folder that was looked at.
        if (t->hand_over) share(folder, name, &s, SHARED_FOLDER);
        if (depth >= DEEPEST) {
            t->too_much = 1;
            // Handed over all the same, so that the application can remove it: from the top, one
            // after the other, so that no number of open folders is needed.
            if (t->hand_over) {
                char up[UP_ROOM];
                name_up(up, t, t->moved);
                if (t->have_key && renameat(folder, name, t->top, up) == 0) t->moved++;
                else remove_or_say(folder, name);
            }
            continue;
        }
        int inner = openat(folder, name, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
        if (inner >= 0) walk(inner, depth + 1, t);
        else if (errno != ENOENT && errno != ENOTDIR && errno != ELOOP) {
            t->too_much = 1;
            if (t->hand_over) remove_or_say(folder, name);
        }
    }
    closedir(listing);
}

static unsigned long long number_in(const char *id, const char *name, unsigned long long fallback) {
    char path[PATH_ROOM], text[64];
    if (joined(path, "%s/jobs/%s/%s", id, name) != 0 || read_small(path, text, sizeof text) <= 0) return fallback;
    unsigned long long value = strtoull(text, NULL, 10);
    return value > 0 ? value : fallback;
}

// Whether the commands have written more than they may.
static int look(const char *id, int hand_over) {
    char path[PATH_ROOM];
    struct tally t = {
        .most_bytes = number_in(id, "bytes", 512ULL << 20), .most_entries = number_in(id, "entries", 50000), .hand_over = hand_over,
    };
    if (joined(path, "%s/jobs/%s/%s", id, "run") != 0) return 1;
    t.top = open(path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
    int folder = t.top < 0 ? -1 : fcntl(t.top, F_DUPFD_CLOEXEC, 0);
    if (folder < 0) {
        if (t.top >= 0) close(t.top);
        return 1;
    }
    t.have_key = hand_over && getrandom(t.key, sizeof t.key, 0) == (ssize_t)sizeof t.key;
    walk(folder, 0, &t);
    // Each may move further ones up, which take the numbers after it.
    for (unsigned i = 0; hand_over && i < t.moved; i++) {
        char up[UP_ROOM];
        name_up(up, &t, i);
        int deep = openat(t.top, up, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC);
        if (deep >= 0) walk(deep, 1, &t);
        else if (errno != ENOENT) remove_or_say(t.top, up);
    }
    struct statvfs disk;
    if (!hand_over && fstatvfs(t.top, &disk) == 0 && (unsigned long long)disk.f_bavail * disk.f_frsize < FREE_FLOOR) t.too_much = 1;
    close(t.top);
    return t.too_much;
}

static void say_too_much(const char *id) {
    char path[PATH_ROOM];
    if (joined(path, "%s/jobs/%s/%s", id, "too-much") == 0) (void)write_new(path, "");
}

// Says of every job that was taken that it is over. This life has taken none and there is one life
// at a time, so each belonged to a life that has ended, and everything it had started ended with it.
static int mark_over(void) {
    char jobs[PATH_ROOM], path[PATH_ROOM];
    if (joined(jobs, "%s/%s%s", "jobs", "") != 0) return -1;
    DIR *folder = opendir(jobs);
    if (folder == NULL) return -1;
    int failed = 0;
    struct dirent *entry;
    while ((entry = readdir(folder)) != NULL) {
        if (!is_id(entry->d_name) || joined(path, "%s/jobs/%s/%s", entry->d_name, "taken") != 0 || !exists(path)) continue;
        if (joined(path, "%s/jobs/%s/%s", entry->d_name, "over") != 0 || exists(path)) continue;
        if (look(entry->d_name, 1)) say_too_much(entry->d_name);
        // The launcher's, for its own account; left out when there is none.
        char report[PATH_ROOM];
        if (joined(report, "%s/jobs/%s/%s", entry->d_name, "report") == 0) (void)!chmod(report, SHARED_FILE);
        // The application may remove a job it was told of; one that is not there needs no word.
        if (write_new(path, "") != 0 && errno != ENOENT) failed = 1;
    }
    closedir(folder);
    return failed ? -1 : 0;
}

static int announce(int abi) {
    char image[512], text[PATH_ROOM];
    if (read_small(IMAGE_FILE, image, sizeof image) <= 0) return fprintf(stderr, "%s is missing\n", IMAGE_FILE), -1;
    // Only what an image's name is made of: the text goes into JSON as it is.
    image[strspn(image, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-/:@")] = '\0';
    snprintf(text, sizeof text, "{\"schema\":\"silexgis/shell-runner@2\",\"image\":\"%s\",\"landlockAbi\":%d}\n", image, abi);
    return put("ready.json", text) == 0 ? 0 : (fprintf(stderr, "cannot write ready.json: %s\n", strerror(errno)), -1);
}

// The next job that is whole, by name, taken; 0 when there is none.
static int next_job(char *id) {
    char jobs[PATH_ROOM], go[PATH_ROOM], taken[PATH_ROOM];
    if (joined(jobs, "%s/%s%s", "jobs", "") != 0) return 0;
    DIR *folder = opendir(jobs);
    if (folder == NULL) return 0;
    int found = 0;
    struct dirent *entry;
    while (!found && (entry = readdir(folder)) != NULL) {
        if (!is_id(entry->d_name)) continue;
        memcpy(id, entry->d_name, ID_LENGTH + 1);
        found = joined(go, "%s/jobs/%s/%s", id, "go") == 0 && joined(taken, "%s/jobs/%s/%s", id, "taken") == 0
            && !exists(taken) && rename(go, taken) == 0;
    }
    closedir(folder);
    return found;
}

__attribute__((noreturn)) static void start(const char *id, unsigned long long seconds, int into) {
    static char script[PATH_ROOM], in[PATH_ROOM], run[PATH_ROOM], report[PATH_ROOM], stop[PATH_ROOM];
    static char home[PATH_ROOM + 32], tmp[PATH_ROOM + 32], given[PATH_ROOM + 32], out[PATH_ROOM + 32];
    static char timeout[32], cpu[32], memory[32], file[32], tasks[32], kill_after[32];
    if (joined(script, "%s/jobs/%s/%s", id, "script") != 0 || joined(in, "%s/jobs/%s/%s", id, "in") != 0
        || joined(run, "%s/jobs/%s/%s", id, "run") != 0
        || joined(report, "%s/jobs/%s/%s", id, "report") != 0 || joined(stop, "%s/jobs/%s/%s", id, "stop") != 0)
        _exit(125);
    snprintf(timeout, sizeof timeout, "%llu", seconds);
    snprintf(kill_after, sizeof kill_after, "%d", KILL_AFTER);
    // Several threads may each use the whole time; the launcher takes two days at most.
    snprintf(cpu, sizeof cpu, "%llu", seconds * 4 < 172800 ? seconds * 4 : 172800);
    snprintf(memory, sizeof memory, "%llu", limit("SILEXGIS_SHELL_MEMORY_BYTES", 1ULL << 30, 16ULL << 20, 1ULL << 40));
    snprintf(file, sizeof file, "%llu", limit("SILEXGIS_SHELL_FILE_BYTES", 256ULL << 20, 1ULL << 10, 1ULL << 40));
    snprintf(tasks, sizeof tasks, "%llu", limit("SILEXGIS_SHELL_TASKS", 64, 4, 4096));
    snprintf(home, sizeof home, "HOME=%s", run);
    snprintf(tmp, sizeof tmp, "TMPDIR=%s/tmp", run);
    snprintf(given, sizeof given, "SILEXGIS_IN=%s", in);
    snprintf(out, sizeof out, "SILEXGIS_OUT=%s/out", run);

    int nothing = open("/dev/null", O_RDONLY);
    if (nothing < 0 || dup2(nothing, 0) < 0 || dup2(into, 1) < 0 || dup2(into, 2) < 0) _exit(125);
    if (nothing > 2) close(nothing);
    if (into > 2) close(into);

    char *const arguments[] = {
        (char *)LAUNCHER, "run", "--report", report, "--stop-file", stop, "--confine", "landlock", "--keep-apart", "yes",
        "--rw", run, "--rw-file", "/dev/null", "--ro", in, "--ro", script,
        "--ro", "/usr", "--ro", "/bin", "--ro", "/sbin", "--ro", "/lib", "--ro", "/lib64", "--ro", "/etc", "--ro", "/opt",
        "--ro", "/dev/zero", "--ro", "/dev/urandom",
        "--as", memory, "--cpu", cpu, "--fsize", file, "--timeout", timeout, "--kill-after", kill_after, "--chdir", run,
        "--max-tasks", tasks, "--oom-from-container", "yes", "--", "/bin/sh", "-eu", script, NULL,
    };
    // Everything a command gets of its surroundings: none of this program's environment.
    char *const environment[] = {
        "PATH=/usr/local/bin:/usr/bin:/bin:/opt/bin", "LANG=C.UTF-8", home, tmp, given, out, NULL,
    };
    execve(LAUNCHER, arguments, environment);
    _exit(125);
}

// Runs one job until the launcher has ended or the time for that has passed. Whatever the launcher
// says or fails to say, and whatever still runs, is left to the end of this life.
static void serve(const char *id) {
    char path[PATH_ROOM], stop[PATH_ROOM];
    unsigned long long most = limit("SILEXGIS_SHELL_TIMEOUT_SECONDS", 600, 1, 86400), seconds = number_in(id, "seconds", most);
    if (seconds > most) seconds = most;
    int ends[2];
    if (joined(stop, "%s/jobs/%s/%s", id, "stop") != 0 || joined(path, "%s/jobs/%s/%s", id, "log") != 0 || pipe2(ends, O_CLOEXEC) != 0) return;
    log_file = open(path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, SHARED_FILE);
    pid_t child = log_file < 0 || fcntl(ends[0], F_SETFL, O_NONBLOCK) != 0 ? -1 : fork();
    if (child < 0) return;
    if (child == 0) start(id, seconds, ends[1]);
    close(ends[1]);
    printed = ends[0];
    long long looked = now_ms();
    long long until = now_ms() + ((long long)seconds + LAUNCHER_GRACE) * 1000;
    for (int ending = 0;;) {
        pid_t ended;
        // The first process of a namespace is given everything whose own parent has ended.
        while ((ended = waitpid(-1, NULL, WNOHANG)) > 0)
            if (ended == child) {
                // What is in the pipe now, and no more: something may be left that goes on printing.
                for (int pieces = 0; pieces < 32 && take_printed(); pieces++) { }
                return;
            }
        if (ended < 0 && errno == ECHILD) return;
        long long now = now_ms();
        if (now >= until) return;
        if (now - looked >= LOOK_MS) {
            if (look(id, 0)) {
                // Ended at once with this life, not asked to stop: every second more is more written.
                say_too_much(id);
                return;
            }
            looked = now_ms();
        }
        if (!ending && (stopping || access(stop, F_OK) == 0)) {
            // The launcher looks at the stop file itself; it is only told of this program's own end.
            ending = 1;
            if (stopping) kill(child, SIGTERM);
            if (now + LAUNCHER_GRACE * 1000 < until) until = now + LAUNCHER_GRACE * 1000;
        }
        tick();
    }
}

// Ends this life, and with it whatever is left of the job. A life of less than ten seconds makes
// Docker wait longer before the next, so after several of them in a row this one lasts until ten
// seconds are over, which sets Docker's delay back: a build with many short steps then waits a few
// seconds for each instead of a minute.
__attribute__((noreturn)) static void end_life(void) {
    kill(-1, SIGKILL);
    char path[PATH_ROOM], text[32] = "";
    unsigned long long before = 0;
    if (joined(path, "%s/%s%s", "short-lives", "") == 0 && read_small(path, text, sizeof text) > 0) before = strtoull(text, NULL, 10);
    if (now_ms() - born < LONG_LIFE_MS && before + 1 < SHORT_LIVES) snprintf(text, sizeof text, "%llu\n", before + 1);
    else {
        while (!stopping && now_ms() - born < LONG_LIFE_MS) {
            while (waitpid(-1, NULL, WNOHANG) > 0) { }
            tick();
        }
        snprintf(text, sizeof text, "0\n");
    }
    (void)put("short-lives", text);
    _exit(0);
}

// Whether this account may use what is on the volume. One an earlier version of the runner used is
// closed to it, and Docker sets the rights of a volume only while that is empty.
static int may_use_the_volume(void) {
    static const char *const used[] = { "", "jobs", "life.lock", "beat" };
    for (size_t i = 0; i < sizeof used / sizeof *used; i++) {
        char path[PATH_ROOM];
        struct stat s = { 0 };
        if (joined(path, "%s/%s%s", used[i], "") != 0) return 0;
        if (stat(path, &s) != 0 && errno == ENOENT) continue;
        if (access(path, S_ISDIR(s.st_mode) ? R_OK | W_OK | X_OK : R_OK | W_OK) == 0) continue;
        fprintf(stderr, "this account (%u, group %u) may not use %s: the volume is from an earlier version of the runner, or was made for "
                "another account. Stop the application and this runner, remove the runner's volume (docker volume rm "
                "silexgis_silexgis-shell-work) and start both again; it holds only the files of steps that have not ended\n",
                (unsigned)geteuid(), (unsigned)getegid(), path);
        return 0;
    }
    return 1;
}

int main(int argc, char **argv) {
    if (argc != 2 || argv[1][0] != '/' || strlen(argv[1]) >= sizeof work) return fputs("usage: silexgis-shell-serve WORK\n", stderr), 2;
    // Nothing here holds unless the end of this process is the end of every other.
    if (getpid() != 1)
        return fputs("the command runner has to be the first process of its container: start it without an init and without the host's process namespace\n", stderr), 2;
    struct stat s;
    if (stat(argv[1], &s) != 0) return fprintf(stderr, "cannot look at %s: %s\n", argv[1], strerror(errno)), 1;
    if (s.st_uid == geteuid() || geteuid() == 0)
        return fputs("the command runner has the application's account, or root's: give it one of its own, in the group of the folder it shares\n", stderr), 2;
    born = now_ms();
    memcpy(work, argv[1], strlen(argv[1]) + 1);
    struct sigaction stop = { .sa_handler = on_stop };
    sigaction(SIGTERM, &stop, NULL);
    sigaction(SIGINT, &stop, NULL);
    umask(007);
    char path[PATH_ROOM], id[ID_LENGTH + 1];
    if (!may_use_the_volume()) return 1;
    if (joined(path, "%s/%s%s", "jobs", "") != 0 || (mkdir(path, SHARED_FOLDER) != 0 && errno != EEXIST))
        return fprintf(stderr, "cannot make %s: %s\n", path, strerror(errno)), 1;
    if (have_the_volume() != 0) return 1;
    if (mark_over() != 0) return fputs("cannot say which jobs are over: the volume may be full. Starting anew\n", stderr), 1;
    long abi = syscall(SYS_landlock_create_ruleset, NULL, 0, LANDLOCK_CREATE_RULESET_VERSION);
    if (abi < 0) abi = 0;
    if (abi < LEAST_LANDLOCK)
        fprintf(stderr, "this server's kernel is too old to confine a command (Landlock %ld; %d is needed, which came with Linux 6.12): no command is run here\n",
                abi, LEAST_LANDLOCK);
    if (joined(path, "%s/%s%s", "beat", "") != 0 || (beat = open(path, O_WRONLY | O_CREAT | O_NOFOLLOW | O_CLOEXEC, SHARED_FILE)) < 0)
        return fprintf(stderr, "cannot open %s: %s\n", path, strerror(errno)), 1;
    if (announce((int)abi) != 0) return 1;
    while (!stopping) {
        if (abi >= LEAST_LANDLOCK && next_job(id)) {
            serve(id);
            end_life();
        }
        while (waitpid(-1, NULL, WNOHANG) > 0) { }
        tick();
    }
    return 0;
}

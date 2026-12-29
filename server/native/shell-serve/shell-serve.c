// SPDX-License-Identifier: AGPL-3.0-or-later
//
// silexgis-shell-serve: runs, one at a time, the commands the application leaves in a folder both
// containers mount, each through silexgis-compile-launch, and says there that it is running.
//
//   silexgis-shell-serve WORK
//
// Why files and not a port: the container it runs in has no network at all, so nothing a command
// does can reach anything, and there is no request to authenticate. The application writes a job,
// this program runs it, the application reads what it left:
//
//   WORK/ready.json            this program's: the image it was built from, whether the kernel can
//                              confine a command, and a word that is new with every start. Its time
//                              of change says it is alive.
//   WORK/jobs/ID/script        the application's: the commands, for /bin/sh -eu
//   WORK/jobs/ID/in/           the application's: what they may read
//   WORK/jobs/ID/run/          the application's: where they run and may write (run/out, run/tmp)
//   WORK/jobs/ID/seconds       the application's: how long they may take
//   WORK/jobs/ID/go            the application's, last: the job is whole
//   WORK/jobs/ID/stop          the application's: stop it
//   WORK/jobs/ID/taken, log    this program's
//   WORK/jobs/ID/report        the launcher's: it has ended, and how
//
// A command can write only its own run/ and read only its own script and in/ and the system's
// folders: the launcher lays Landlock on it, and a kernel without Landlock runs nothing here. This
// program ends when a command leaves a process behind that could not be ended, so that the
// container is started anew and nothing of one command is there for the next.
//
// Built static, as the launcher is.
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

static const char LAUNCHER[] = "/usr/local/bin/silexgis-compile-launch";
static const char IMAGE_FILE[] = "/etc/silexgis-shell-image";
enum { PATH_ROOM = 1024, ID_LENGTH = 32, TICK_MS = 200 };

static char work[PATH_ROOM / 2];
static volatile sig_atomic_t stopping;

static void on_stop(int signal_number) {
    (void)signal_number;
    stopping = 1;
}

static void tick(void) {
    struct timespec pause = { 0, TICK_MS * 1000000L };
    nanosleep(&pause, NULL);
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
    int fd = open(path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0600);
    if (fd < 0) return -1;
    size_t length = strlen(text);
    int ok = write(fd, text, length) == (ssize_t)length;
    return close(fd) == 0 && ok ? 0 : -1;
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

// The Landlock version the launcher finds; 0 when it cannot say.
static int landlock_abi(void) {
    FILE *probe = popen("/usr/local/bin/silexgis-compile-launch probe", "re");
    int abi = 0;
    if (probe == NULL) return 0;
    if (fscanf(probe, "{\"launcher\":1,\"landlockAbi\":%d}", &abi) != 1) abi = 0;
    pclose(probe);
    return abi;
}

static int announce(int abi) {
    char image[512], ready[PATH_ROOM], part[PATH_ROOM], text[PATH_ROOM];
    if (read_small(IMAGE_FILE, image, sizeof image) <= 0) return fprintf(stderr, "%s is missing\n", IMAGE_FILE), -1;
    // Only what an image's name is made of: the text goes into JSON as it is.
    image[strspn(image, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-/:@")] = '\0';
    struct timespec now;
    clock_gettime(CLOCK_REALTIME, &now);
    snprintf(text, sizeof text, "{\"schema\":\"silexgis/shell-runner@1\",\"image\":\"%s\",\"landlockAbi\":%d,\"start\":\"%lld-%ld-%d\"}\n", image, abi,
             (long long)now.tv_sec, now.tv_nsec, (int)getpid());
    if (joined(ready, "%s/%s%s", "ready.json", "") != 0 || joined(part, "%s/%s%s", "ready.json", ".part") != 0) return -1;
    unlink(part);
    if (write_new(part, text) != 0 || rename(part, ready) != 0) return fprintf(stderr, "cannot write %s: %s\n", ready, strerror(errno)), -1;
    return 0;
}

static void alive(void) {
    char ready[PATH_ROOM];
    if (joined(ready, "%s/%s%s", "ready.json", "") == 0) (void)utimensat(AT_FDCWD, ready, NULL, AT_SYMLINK_NOFOLLOW);
}

// The next job that is whole and not taken, by name; 0 when there is none.
static int next_job(char *id) {
    char jobs[PATH_ROOM], path[PATH_ROOM];
    if (joined(jobs, "%s/%s%s", "jobs", "") != 0) return 0;
    DIR *folder = opendir(jobs);
    if (folder == NULL) return 0;
    int found = 0;
    struct dirent *entry;
    while (!found && (entry = readdir(folder)) != NULL) {
        if (strlen(entry->d_name) != ID_LENGTH || strspn(entry->d_name, "0123456789abcdef") != ID_LENGTH) continue;
        memcpy(id, entry->d_name, ID_LENGTH + 1);
        found = joined(path, "%s/jobs/%s/%s", id, "go") == 0 && exists(path)
            && joined(path, "%s/jobs/%s/%s", id, "taken") == 0 && write_new(path, "") == 0;
    }
    closedir(folder);
    return found;
}

__attribute__((noreturn)) static void start(const char *id, unsigned long long seconds) {
    static char script[PATH_ROOM], in[PATH_ROOM], run[PATH_ROOM], log[PATH_ROOM], report[PATH_ROOM], stop[PATH_ROOM];
    static char home[PATH_ROOM + 32], tmp[PATH_ROOM + 32], given[PATH_ROOM + 32], out[PATH_ROOM + 32];
    static char timeout[32], cpu[32], memory[32], file[32], tasks[32];
    if (joined(script, "%s/jobs/%s/%s", id, "script") != 0 || joined(in, "%s/jobs/%s/%s", id, "in") != 0
        || joined(run, "%s/jobs/%s/%s", id, "run") != 0 || joined(log, "%s/jobs/%s/%s", id, "log") != 0
        || joined(report, "%s/jobs/%s/%s", id, "report") != 0 || joined(stop, "%s/jobs/%s/%s", id, "stop") != 0)
        _exit(125);
    snprintf(timeout, sizeof timeout, "%llu", seconds);
    // Several threads may each use the whole time.
    snprintf(cpu, sizeof cpu, "%llu", seconds * 4);
    snprintf(memory, sizeof memory, "%llu", limit("SILEXGIS_SHELL_MEMORY_BYTES", 1ULL << 30, 16ULL << 20, 1ULL << 40));
    snprintf(file, sizeof file, "%llu", limit("SILEXGIS_SHELL_FILE_BYTES", 256ULL << 20, 1ULL << 10, 1ULL << 40));
    snprintf(tasks, sizeof tasks, "%llu", limit("SILEXGIS_SHELL_TASKS", 64, 4, 4096));
    snprintf(home, sizeof home, "HOME=%s", run);
    snprintf(tmp, sizeof tmp, "TMPDIR=%s/tmp", run);
    snprintf(given, sizeof given, "SILEXGIS_IN=%s", in);
    snprintf(out, sizeof out, "SILEXGIS_OUT=%s/out", run);

    int nothing = open("/dev/null", O_RDONLY);
    int into = open(log, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, 0600);
    if (nothing < 0 || into < 0 || dup2(nothing, 0) < 0 || dup2(into, 1) < 0 || dup2(into, 2) < 0) _exit(125);
    if (nothing > 2) close(nothing);
    if (into > 2) close(into);

    char *const arguments[] = {
        (char *)LAUNCHER, "run", "--report", report, "--stop-file", stop, "--confine", "landlock",
        "--rw", run, "--rw-file", "/dev/null", "--ro", in, "--ro", script,
        "--ro", "/usr", "--ro", "/bin", "--ro", "/sbin", "--ro", "/lib", "--ro", "/lib64", "--ro", "/etc", "--ro", "/opt",
        "--ro", "/dev/zero", "--ro", "/dev/urandom",
        "--as", memory, "--cpu", cpu, "--fsize", file, "--timeout", timeout, "--kill-after", "5", "--chdir", run,
        "--max-tasks", tasks, "--oom-from-container", "yes", "--", "/bin/sh", "-eu", script, NULL,
    };
    // Everything a command gets of its surroundings: none of this program's environment.
    char *const environment[] = {
        "PATH=/usr/local/bin:/usr/bin:/bin:/opt/bin", "LANG=C.UTF-8", home, tmp, given, out, NULL,
    };
    execve(LAUNCHER, arguments, environment);
    _exit(125);
}

// Runs one job to its end; -1 when something of it may still run.
static int serve(const char *id) {
    char path[PATH_ROOM], text[8192];
    unsigned long long most = limit("SILEXGIS_SHELL_TIMEOUT_SECONDS", 600, 1, 86400), seconds = most;
    if (joined(path, "%s/jobs/%s/%s", id, "seconds") == 0 && read_small(path, text, sizeof text) > 0) {
        unsigned long long asked = strtoull(text, NULL, 10);
        if (asked > 0 && asked < most) seconds = asked;
    }
    pid_t child = fork();
    if (child < 0) return -1;
    if (child == 0) start(id, seconds);
    int status, asked_to_stop = 0;
    pid_t ended;
    while ((ended = waitpid(child, &status, WNOHANG)) == 0 || (ended < 0 && errno == EINTR)) {
        if (stopping && !asked_to_stop) asked_to_stop = kill(child, SIGTERM) == 0;
        alive();
        tick();
    }
    if (joined(path, "%s/jobs/%s/%s", id, "report") != 0) return -1;
    if (read_small(path, text, sizeof text) <= 0) {
        // The launcher refused before it started anything, and wrote why into the log.
        (void)write_new(path, "{\"started\":false,\"leftoversRemaining\":0,\"exitCode\":125}\n");
        return 0;
    }
    return strstr(text, "\"started\":false") != NULL || strstr(text, "\"leftoversRemaining\":0,") != NULL ? 0 : -1;
}

int main(int argc, char **argv) {
    if (argc != 2 || argv[1][0] != '/' || strlen(argv[1]) >= sizeof work) return fputs("usage: silexgis-shell-serve WORK\n", stderr), 2;
    memcpy(work, argv[1], strlen(argv[1]) + 1);
    struct sigaction stop = { .sa_handler = on_stop };
    sigaction(SIGTERM, &stop, NULL);
    sigaction(SIGINT, &stop, NULL);
    umask(077);
    char jobs[PATH_ROOM], id[ID_LENGTH + 1];
    if (joined(jobs, "%s/%s%s", "jobs", "") != 0 || (mkdir(jobs, 0700) != 0 && errno != EEXIST))
        return fprintf(stderr, "cannot make %s: %s\n", jobs, strerror(errno)), 1;
    int abi = landlock_abi();
    if (abi == 0) fputs("this kernel has no Landlock: no command is run here\n", stderr);
    if (announce(abi) != 0) return 1;
    while (!stopping) {
        alive();
        if (abi > 0 && next_job(id)) {
            if (serve(id) != 0) return fputs("a command left something running: starting anew\n", stderr), 1;
        } else tick();
    }
    return 0;
}

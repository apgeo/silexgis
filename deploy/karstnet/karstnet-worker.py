#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-or-later
"""The karstnet worker: runs the karstnet library over passage networks the application hands it.

It publishes no port and has no network. It watches a directory it shares with the application:

  capabilities.json            written here at every start: this worker, karstnet's version, the steps
  jobs/<id>/request.json       written by the application last, renamed into place
           /network.json       the network: {"stations": [[x, y, z], ...], "legs": [[i, j], ...]}
           /started            created here, once, when the job is taken
           /progress.json      written here while it runs
           /cancel             written by the application to call the job off
           /worker.log         figures and counts, never a coordinate
           /result.json        written here last, renamed into place

A step runs in a process of its own, forked from this one after the library is loaded: karstnet's
functions offer no way to stop them half way, and a process can always be stopped. A job that runs
out of memory then also takes only itself down, and is answered.
"""

from __future__ import annotations

import datetime as _dt
import json
import math
import os
import signal
import sys
import time
import traceback
from pathlib import Path

# One thread for the linear algebra: a forked child must not inherit a thread pool, and a sum split
# over a varying number of threads can differ in its last digit from run to run.
for _name in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"):
    os.environ.setdefault(_name, "1")

LIBRARY = Path(os.environ.get("SILEXGIS_KARSTNET_LIBRARY", "/opt/worker"))
ROOT = Path(os.environ.get("SILEXGIS_KARSTNET_ROOT", "/data/karstnet"))
POLL_SECONDS = os.environ.get("SILEXGIS_KARSTNET_POLL_SECONDS", "2")
DEFAULT_TIMEOUT_SECONDS = os.environ.get("SILEXGIS_KARSTNET_JOB_TIMEOUT_SECONDS", "3600")
WORKER_VERSION = os.environ.get("SILEXGIS_KARSTNET_WORKER_VERSION", "dev")
MAX_NETWORK_BYTES = 256 * 1024 * 1024
LOG_TAIL_LINES = 30
STOP_GRACE_SECONDS = 5

STEP_REFERENCE = "reference-figures"


def now() -> str:
    return _dt.datetime.now(_dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def say(message: str) -> None:
    print(f"{now()} {message}", flush=True)


def write_json(path: Path, value: object) -> None:
    """Writes under a temporary name and renames into place, so a reader never sees half a file.
    A number JSON cannot say (NaN, an infinity) is an error here, not a file the other side cannot read."""
    part = path.with_name(path.name + ".part")
    part.write_text(json.dumps(value, allow_nan=False) + "\n", encoding="utf-8")
    os.replace(part, path)


class Refused(Exception):
    """The request asks for something this worker will not do; nothing was run."""


class Impossible(Exception):
    """The request is a fair one and this network has no answer to it; the text is a fixed code."""


# -- the network ------------------------------------------------------------------------------

def read_network(directory: Path) -> tuple[list, list]:
    path = directory / "network.json"
    try:
        if path.stat().st_size > MAX_NETWORK_BYTES:
            raise Refused("the network is larger than this worker reads")
        document = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise Refused(f"network.json cannot be read: {type(error).__name__}") from error
    if not isinstance(document, dict):
        raise Refused("network.json is not an object")
    stations, legs = document.get("stations"), document.get("legs")
    if not isinstance(stations, list) or not isinstance(legs, list) or not legs:
        raise Refused("a network needs stations and at least one leg")
    for station in stations:
        if not (isinstance(station, list) and len(station) == 3
                and all(isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) for v in station)):
            raise Refused("a station is not three finite numbers")
    for leg in legs:
        if not (isinstance(leg, list) and len(leg) == 2
                and all(isinstance(i, int) and not isinstance(i, bool) and 0 <= i < len(stations) for i in leg)
                and leg[0] != leg[1]):
            raise Refused("a leg does not join two stations of the network")
    return stations, legs


# -- the steps --------------------------------------------------------------------------------

def step_reference(directory: Path, parameters: dict) -> dict:
    """Every figure the application computes for itself, by the reference implementation."""
    import karst_figures

    stations, legs = read_network(directory)
    raised: list = []
    figures = karst_figures.figures(karst_figures.build(stations, legs), raised)
    return {"figures": figures, "undefined": raised}


def analysis(name: str):
    """The step that runs one of the analyses somebody asks for, over the network as handed over."""
    def run(directory: Path, parameters: dict) -> dict:
        import karst_analyses

        stations, legs = read_network(directory)
        try:
            return karst_analyses.ANALYSES[name](stations, legs, parameters)
        except karst_analyses.NotPossible as error:
            raise Impossible(str(error)) from error
    return run


# Written out rather than taken from the module, so that a step is something this file offers on purpose.
RUNNERS = {
    STEP_REFERENCE: step_reference,
    "fractal-dimension": analysis("fractal-dimension"),
    "random-walk-dimension": analysis("random-walk-dimension"),
    "conductance-exponent": analysis("conductance-exponent"),
    "equivalent-conductance": analysis("equivalent-conductance"),
    "flow": analysis("flow"),
    "sectors": analysis("sectors"),
    "passage-size": analysis("passage-size"),
    "passage-size-estimate": analysis("passage-size-estimate"),
    "clean-up": analysis("clean-up"),
}


def karstnet_version() -> str:
    from importlib.metadata import version

    return version("karstnet")


# -- one job ----------------------------------------------------------------------------------

def child(directory: Path, step: str, parameters: dict) -> None:
    """The forked process: runs one step and leaves its answer in data.json. Never returns."""
    code = 1
    try:
        os.setsid()
        # The loop's own handlers only set a flag; here a stop has to stop.
        signal.signal(signal.SIGTERM, signal.SIG_DFL)
        signal.signal(signal.SIGINT, signal.SIG_IGN)
        # The library prints as it goes. What it prints is kept for whoever looks into a failure.
        log = os.open(directory / "worker.log", os.O_CREAT | os.O_WRONLY | os.O_APPEND, 0o644)
        os.dup2(log, 1)
        os.dup2(log, 2)
        try:
            answer = {"data": RUNNERS[step](directory, parameters)}
        except Refused as error:
            answer = {"refused": str(error)}
        except Impossible as error:
            answer = {"impossible": str(error)}
        except MemoryError:
            answer = {"failed": "the worker ran out of memory"}
        except Exception as error:  # noqa: BLE001 - a bug here must still answer the request
            # The kind of error and where it was raised, not its message: a message can quote the survey.
            frame = traceback.extract_tb(error.__traceback__)[-1]
            answer = {"failed": f"{type(error).__name__} in {Path(frame.filename).name}:{frame.lineno} ({frame.name})"}
        write_json(directory / "data.json", answer)
        code = 0
    finally:
        sys.stdout.flush()
        os._exit(code)


def stop_child(pid: int) -> None:
    for sent, wait in ((signal.SIGTERM, STOP_GRACE_SECONDS), (signal.SIGKILL, None)):
        # The child leads a session of its own; before it has made one, only the process is there.
        for kill in (os.killpg, os.kill):
            try:
                kill(pid, sent)
                break
            except (ProcessLookupError, PermissionError):
                continue
        until = time.monotonic() + wait if wait is not None else None
        while until is None or time.monotonic() < until:
            if os.waitpid(pid, os.WNOHANG)[0] != 0:
                return
            time.sleep(0.05)


def log_tail(directory: Path) -> list[str]:
    try:
        with (directory / "worker.log").open("rb") as handle:
            handle.seek(0, os.SEEK_END)
            handle.seek(max(0, handle.tell() - 16 * 1024))
            return handle.read().decode("utf-8", "replace").splitlines()[-LOG_TAIL_LINES:]
    except OSError:
        return []


def finish(directory: Path, step: object, status: str, reason: str = "", data: object = None, seconds: float = 0.0) -> None:
    write_json(directory / "result.json", {
        "status": status,
        "step": step if isinstance(step, str) else None,
        "reason": reason,
        "tool": "karstnet",
        "toolVersion": KARSTNET_VERSION,
        "worker": WORKER_VERSION,
        "finishedAt": now(),
        "seconds": round(seconds, 2),
        "logTail": log_tail(directory) if status == "failed" else [],
        "data": data if data is not None else {},
    })
    say(f"{directory.name}: {status} in {seconds:.1f} s" + (f" ({reason})" if reason else ""))


_beat = 0.0


def sign_of_life() -> None:
    """Says once a minute that this worker is running, during a job as well: the application takes a
    worker it has not heard of for three minutes for a stopped one."""
    global _beat
    if _beat == 0.0 or time.monotonic() - _beat > 60:
        (ROOT / "alive").touch()
        _beat = time.monotonic()


def claim(directory: Path) -> bool:
    try:
        handle = os.open(directory / "started", os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o644)
    except FileExistsError:
        return False
    with os.fdopen(handle, "w", encoding="utf-8") as out:
        out.write(now() + "\n")
    return True


def run_job(directory: Path) -> None:
    if not claim(directory):
        return
    began = time.monotonic()
    step: object = None
    pid = 0
    try:
        try:
            request = json.loads((directory / "request.json").read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            raise Refused(f"request.json cannot be read: {type(error).__name__}") from error
        if not isinstance(request, dict):
            raise Refused("request.json is not an object")
        step = request.get("step")
        if step not in RUNNERS:
            raise Refused("this worker does not run that step")
        parameters = request.get("parameters") or {}
        if not isinstance(parameters, dict):
            raise Refused("parameters must be an object")
        timeout = request.get("timeoutSeconds", int(DEFAULT_TIMEOUT_SECONDS))
        if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or timeout <= 0:
            raise Refused("timeoutSeconds must be a positive number")

        sys.stdout.flush()
        pid = os.fork()
        if pid == 0:
            child(directory, step, parameters)
        code = None
        wait = 0.01
        while code is None:
            done, status = os.waitpid(pid, os.WNOHANG)
            if done != 0:
                pid = 0
                code = os.waitstatus_to_exitcode(status)
                break
            sign_of_life()
            if not directory.exists():
                # Given up by the application, which removed the job under us.
                stop_child(pid)
                pid = 0
                say(f"{directory.name}: withdrawn")
                return
            stopped = ("cancelled", "the job was called off and stopped") if (directory / "cancel").exists() \
                else ("failed", f"the job reached its time limit of {int(timeout)} s and was stopped") \
                if time.monotonic() - began > timeout else None
            if stopped is None and not RUNNING:
                stopped = ("interrupted", "the worker was stopped while this job was running")
            if stopped is not None:
                stop_child(pid)
                pid = 0
                finish(directory, step, *stopped, seconds=time.monotonic() - began)
                return
            time.sleep(wait)
            wait = min(0.5, wait * 1.5)
        seconds = time.monotonic() - began
        try:
            answer = json.loads((directory / "data.json").read_text(encoding="utf-8"))
        except (OSError, ValueError):
            reason = "the worker ran out of memory" if code == -signal.SIGKILL else f"the step ended without an answer (exit {code})"
            finish(directory, step, "failed", reason, seconds=seconds)
            return
        if "refused" in answer:
            finish(directory, step, "refused", answer["refused"], seconds=seconds)
        elif "impossible" in answer:
            finish(directory, step, "impossible", answer["impossible"], seconds=seconds)
        elif "failed" in answer:
            finish(directory, step, "failed", answer["failed"], seconds=seconds)
        else:
            finish(directory, step, "ok", data=answer["data"], seconds=seconds)
    except Refused as error:
        finish(directory, step, "refused", str(error), seconds=time.monotonic() - began)
    finally:
        if pid:
            stop_child(pid)


# -- the loop ---------------------------------------------------------------------------------

RUNNING = True
KARSTNET_VERSION = ""


def sweep(jobs: Path) -> int:
    """Answers every waiting job once, oldest request first. Returns how many it took."""
    waiting = []
    for directory in jobs.iterdir():
        try:
            if directory.is_symlink() or not directory.is_dir() or (directory / "result.json").exists():
                continue
            waiting.append(((directory / "request.json").stat().st_mtime, directory.name, directory))
        except OSError:
            continue
    taken = 0
    for _, _, directory in sorted(waiting):
        if not RUNNING:
            break
        try:
            if (directory / "cancel").exists():
                finish(directory, None, "cancelled", "the job was called off before this worker ran it")
            elif (directory / "started").exists():
                finish(directory, None, "interrupted", "the worker stopped while this job was running")
            else:
                run_job(directory)
                taken += 1
        except OSError as error:
            # The application gave the job up and removed its directory under us; the next one goes on.
            say(f"{directory.name}: left ({type(error).__name__})")
    return taken


def serve(once: bool) -> int:
    global RUNNING, KARSTNET_VERSION
    if not POLL_SECONDS.isdigit() or int(POLL_SECONDS) < 1:
        say("SILEXGIS_KARSTNET_POLL_SECONDS must be a whole number of seconds above zero")
        return 1
    if not DEFAULT_TIMEOUT_SECONDS.isdigit() or int(DEFAULT_TIMEOUT_SECONDS) < 1:
        say("SILEXGIS_KARSTNET_JOB_TIMEOUT_SECONDS must be a whole number of seconds above zero")
        return 1

    sys.path.insert(0, str(LIBRARY))
    # Loaded once here, so that every forked step has them.
    import karst_analyses  # noqa: F401
    import karst_figures  # noqa: F401

    KARSTNET_VERSION = karstnet_version()
    jobs = ROOT / "jobs"
    try:
        jobs.mkdir(parents=True, exist_ok=True)
        write_json(ROOT / "capabilities.json", {
            "worker": WORKER_VERSION,
            "startedAt": now(),
            "steps": [{"id": step, "tool": "karstnet", "version": KARSTNET_VERSION} for step in RUNNERS],
        })
    except OSError as error:
        say(f"cannot write {ROOT} — the karstnet volume must be mounted there and owned by uid {os.getuid()}: {error}")
        return 1

    def stop(_signal, _frame):
        global RUNNING
        RUNNING = False

    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    say(f"karstnet worker {WORKER_VERSION} (karstnet {KARSTNET_VERSION}) watching {jobs}")
    while RUNNING:
        sign_of_life()
        sweep(jobs)
        if once:
            break
        time.sleep(int(POLL_SECONDS))
    say("karstnet worker stopping")
    return 0


def main(argv: list[str]) -> int:
    if argv[1:] == ["--once"]:
        return serve(once=True)
    if argv[1:]:
        say("unknown argument; use --once or nothing")
        return 2
    return serve(once=False)


if __name__ == "__main__":
    sys.exit(main(sys.argv))

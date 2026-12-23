"""Runs one job in a locked-down, throwaway container. The flags match scripts/sandbox_selftest.sh."""
from __future__ import annotations

import os
import socket
import subprocess
import time
import uuid
from dataclasses import dataclass
from pathlib import Path
from typing import Callable

JOBS = Path(__file__).parent / "jobs"
# Every flag here is part of the security boundary. There is deliberately no way to pass an environment variable.
ISOLATION = [
    "--pull", "never", "--network", "none", "--read-only", "--hostname", "localhost",
    "--tmpfs", "/tmp:rw,noexec,nosuid,size=512m", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
    "--pids-limit", "512", "--memory", "2g", "--memory-swap", "2g", "--cpus", "2",
    "--ulimit", "fsize=536870912", "--user", "10001:10001",
]


class SandboxUnavailable(Exception):
    """Docker itself didn't work: nothing to do with the data, so the run may be tried again."""


@dataclass(frozen=True)
class Outcome:
    result: str  # "ok", "crashed", "timed_out", "out_of_memory" or "too_much_output"
    seconds: float
    exit_code: int | None = None


class Sandbox:
    def __init__(self, image: str = "verity-sandbox:phase0", time_limit_s: int = 300, output_limit: int = 512 * 2**20):
        self.time_limit_s, self.output_limit = time_limit_s, output_limit
        self.image = self._docker("image", "inspect", "--format", "{{.Id}}", image)  # pin the exact image for the whole run

    @staticmethod
    def _docker(*args: str) -> str:
        env = {k: os.environ[k] for k in ("PATH", "HOME") if k in os.environ}
        try:
            r = subprocess.run(["docker", *args], capture_output=True, text=True, timeout=60, env=env)
        except (OSError, subprocess.TimeoutExpired) as exc:
            raise SandboxUnavailable(type(exc).__name__) from None
        if r.returncode:
            raise SandboxUnavailable(f"docker {args[0]} failed")
        return r.stdout.strip()

    def run(self, script: str, read_only: dict[Path, str], writable: dict[Path, str], tick: Callable[[], None] = lambda: None) -> Outcome:
        """tick is called about once a second; if it raises, the container is stopped and the error passes through."""
        name = f"verity-prepare-{uuid.uuid4()}"
        mounts = [f"{host}:{inside}:{mode}" for group, mode in ((read_only, "ro"), (writable, "rw")) for host, inside in group.items()]
        started = time.monotonic()
        try:
            self._docker("run", "-d", "--name", name, "--label", f"verity.sandbox={socket.gethostname()}", *ISOLATION, *(x for m in mounts for x in ("-v", m)), self.image, "python", script)
            while True:
                state = self._docker("inspect", "--format", "{{.State.Status}} {{.State.ExitCode}} {{.State.OOMKilled}}", name).split()
                seconds = round(time.monotonic() - started, 1)
                if state[0] == "exited":
                    code = int(state[1])
                    return Outcome("ok" if code == 0 else "out_of_memory" if state[2] == "true" else "crashed", seconds, code)
                if seconds > self.time_limit_s:
                    return Outcome("timed_out", seconds)
                if sum(folder_size(p) for p in writable) > self.output_limit:
                    return Outcome("too_much_output", seconds)
                tick()
                time.sleep(1)
        finally:
            try:  # only ever this run's own container
                self._docker("rm", "-f", name)
            except SandboxUnavailable:
                pass


def folder_size(folder: Path) -> int:
    total = 0
    for root, _, names in os.walk(folder):  # doesn't follow links
        for n in names:
            try:
                total += os.lstat(os.path.join(root, n)).st_size
            except FileNotFoundError:
                pass  # Spark renames its temporary files while we look
    return total

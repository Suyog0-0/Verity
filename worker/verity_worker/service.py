"""What the three workers share while they stay running: the connection, the wake-ups, a sign of life and a clean stop."""
from __future__ import annotations

import http.client
import logging
import os
import signal
import socket
import sys
import threading
import time
import urllib.request
from datetime import datetime, timezone
from urllib.parse import urlsplit

import psycopg
from psycopg.conninfo import conninfo_to_dict
from psycopg.rows import dict_row

log = logging.getLogger("verity.service")
CHECK_S = 60  # the longest sleep: a sign of life is due, and a wake-up call that got lost is made good
stopping = threading.Event()  # set by SIGTERM, which is how Docker asks a container to stop

# Read once, before any .env file is: production has to be asked for on the command itself and can't stay switched on by accident.
HOSTED_ALLOWED = os.environ.get("WORKER_ALLOW_HOSTED") == "yes"
# The last two are the containers in worker/compose.local.yaml.
LOCAL_HOSTS = {"localhost", "127.0.0.1", "::1", "verity-local-db", "verity-local-stand-ins"}


def refuse_hosted(found: dict[str, str]) -> None:
    """Stop before any job is claimed unless the database, the storage and the mail server are all on this computer."""
    if HOSTED_ALLOWED:
        return
    for name, value in found.items():
        try:
            if name == "VERITY_WORKER_DB":
                info = conninfo_to_dict(value)
                # Each of these can send the connection somewhere other than the host in the address.
                elsewhere = "hostaddr" in info or "service" in info or os.environ.keys() & {"PGHOSTADDR", "PGSERVICE"}
                hosts = [] if elsewhere else str(info.get("host", "")).split(",")
            elif name == "SUPABASE_S3_ENDPOINT":
                hosts = [urlsplit(value).hostname]
            elif name == "SMTP_HOST":
                hosts = [value]
            else:
                continue
        except (psycopg.ProgrammingError, ValueError):
            hosts = []
        if not hosts or not LOCAL_HOSTS.issuperset(hosts):  # never the value itself: it holds a password
            sys.exit(f"{name} doesn't point at this computer, so nothing was started and no job was claimed. "
                     "For local work use ./scripts/workers.sh. See docs/development.md, \"Run the workers on your computer\".")


class Stopping(Exception):
    """The worker was asked to stop. The job in hand goes back in the queue."""


def go_on() -> None:
    """Long jobs call this between steps."""
    if stopping.is_set():
        raise Stopping


def connect(url: str) -> psycopg.Connection:
    # autocommit: every statement is its own transaction, which claim-then-work relies on
    return psycopg.connect(url, autocommit=True, row_factory=dict_row, connect_timeout=15,
                           keepalives_idle=30, keepalives_interval=10, keepalives_count=3)


def report_alive(conn: psycopg.Connection, name: str, started: datetime) -> None:
    conn.execute("select worker_api.report_alive(%s, %s, %s)", (name, socket.gethostname()[:100], started))
    if base := os.environ.get("WORKER_PING_URL"):  # an outside monitor that emails when the pings stop, even if this whole machine is gone
        try:
            urllib.request.urlopen(f"{base.rstrip('/')}/verity-{name}", timeout=10).close()
        except (OSError, ValueError, http.client.HTTPException) as exc:
            log.warning("the monitor couldn't be reached (%s)", type(exc).__name__)  # never the address: whoever has it can fake a ping


def serve(name: str, url: str, channel: str, next_at: str, work) -> None:
    """Run work(conn) now, whenever Postgres notifies the channel, whenever a retry is due, and at least every CHECK_S."""
    if threading.current_thread() is threading.main_thread():
        signal.signal(signal.SIGTERM, lambda *_: stopping.set())
    begun, delay = datetime.now(timezone.utc), 1
    while not stopping.is_set():
        started = time.monotonic()
        try:
            with connect(url) as conn:
                conn.execute(f"listen {channel}")  # before the first look, so nothing slips in between
                log.info("%s: waiting for work", name)
                while not stopping.is_set():
                    report_alive(conn, name, begun)
                    work(conn)
                    wait = conn.execute(f"select extract(epoch from worker_api.{next_at}() - now())::float8 as s").fetchone()["s"]
                    until = time.monotonic() + (CHECK_S if wait is None else min(max(wait, 1), CHECK_S))
                    # One second at a time, so a request to stop is noticed. This only watches the socket and sends nothing.
                    while not stopping.is_set() and time.monotonic() < until and not list(conn.notifies(timeout=1, stop_after=1)):
                        pass
        except psycopg.OperationalError as exc:
            delay = 1 if time.monotonic() - started > 300 else min(delay * 2, 300)  # growing pause, at most 5 minutes
            log.warning("%s: database connection lost (%s); reconnecting in %ss", name, type(exc).__name__, delay)
            stopping.wait(delay)
    log.info("%s: stopped", name)

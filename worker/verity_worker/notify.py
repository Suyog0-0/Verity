"""Sends the emails waiting in the outbox.

    python -m verity_worker.notify          stay running; Postgres wakes it when an email is queued
    python -m verity_worker.notify --once   send what's due now, then stop

The outbox row is the durable record. NOTIFY is only a wake-up call, so if this program is stopped or a
wake-up is lost, the email waits in the table and goes out next time. Nothing here polls: between emails it
sleeps until Postgres wakes it, or until the next retry is due.

Delivery is at least once. If Gmail accepts an email and we crash before recording that, it is sent again.
"""
from __future__ import annotations

import logging
import os
import smtplib
import ssl
import sys
import time
from datetime import datetime
from email.message import EmailMessage
from html import escape

import psycopg
from dotenv import load_dotenv
from psycopg.rows import dict_row

log = logging.getLogger("verity.notify")
SMTP_TIMEOUT_S = 30


def arrival(p: dict) -> tuple[str, str, dict, str]:
    facts = {
        "Dataset": p["dataset"],
        "Batch": f"{p['batchId'][:8]} (revision {p['revision']})",
        "Received": datetime.fromisoformat(p["uploadedAt"]).strftime("%d %b %Y, %H:%M UTC"),
        "Size": f"{p['sizeBytes'] / 1024:,.1f} KB",
        "Checks": "Passed: size, SHA-256, header and CSV structure",
    }
    next_step = (f"Still to upload: {', '.join(p['missing'])}." if p["missing"]
                 else "Every expected file is here. Open Verity and choose Finish batch.")
    return f"{p['dataset']} file accepted, batch {p['batchId'][:8]}", f"Your {p['dataset']} file arrived", facts, next_step


def preparation(p: dict) -> tuple[str, str, dict, str]:
    short, t = p["batchId"][:8], p.get("totals")
    facts = {"Batch": f"{short} (revision {p['revision']})", "Finished": datetime.fromisoformat(p["finishedAt"]).strftime("%d %b %Y, %H:%M UTC")}
    if p["status"] == "ready_for_review":
        facts |= {"Rows received": f"{t['received']:,}", "Clean": f"{t['clean']:,}", "Set aside for you": f"{t['set_aside']:,}",
                  "Exact copies removed": f"{t['duplicates']:,}"}
        return f"batch {short} is ready for review", "Your batch is ready for review", facts, "Open the batch in Verity to see what changed. Nothing has been approved or loaded."
    facts["What happened"] = p["message"]
    return (f"batch {short} could not be prepared", "Your batch could not be prepared", facts,
            "Your uploaded files are unchanged. To try again, open the batch, choose Revise batch, then Finish batch.")


def loading(p: dict) -> tuple[str, str, dict, str]:
    short = p["batchId"][:8]
    facts = {"Batch": short, "Finished": datetime.fromisoformat(p["finishedAt"]).strftime("%d %b %Y, %H:%M UTC")}
    if p["status"] == "loaded":
        facts |= {f"{d.capitalize()} added": f"{n['added']:,}" + (f" ({n['alreadyThere']:,} were already loaded)" if n["alreadyThere"] else "")
                  for d, n in p["counts"].items()}
        return f"batch {short} is loaded", "Your batch is loaded", facts, "Nothing. The approved rows are saved and this batch is complete."
    facts["What happened"] = p["message"]
    return (f"batch {short} could not be loaded", "Your batch could not be loaded", facts,
            "Open the batch in Verity. You can try the load again, or revise the batch to correct its files.")


TEMPLATES = {"upload_accepted": arrival, "preparation_finished": preparation, "load_finished": loading}


def build_email(row: dict, sender: str) -> EmailMessage:
    """Only names, sizes, counts and times go in an email: never file contents or storage paths."""
    if row["event_type"] not in TEMPLATES:
        raise ValueError(f"no template for {row['event_type']}")
    subject, heading, facts, next_step = TEMPLATES[row["event_type"]](row["payload"])

    msg = EmailMessage()
    msg["Subject"] = f"Verity: {subject}"
    msg["From"], msg["To"] = sender, row["recipient"]
    msg["Message-ID"] = f"<{row['id']}@verity>"  # the same on every retry, so a duplicate is easy to recognise
    msg.set_content("\n".join([heading, "", *(f"{k}: {v}" for k, v in facts.items()), "", f"Next: {next_step}"]))
    rows = "".join(f'<tr><td style="padding:6px 16px 6px 0;color:#5B6675">{k}</td><td style="padding:6px 0">{escape(str(v))}</td></tr>'
                   for k, v in facts.items())
    msg.add_alternative(
        f'<div style="font:15px/1.5 -apple-system,Segoe UI,Arial,sans-serif;color:#1F2A37;max-width:520px">'
        f'<h1 style="font-size:20px;color:#0F1B2D">{escape(heading)}</h1><table style="border-collapse:collapse">{rows}</table>'
        f'<p style="margin-top:20px"><b>Next:</b> {escape(next_step)}</p></div>', subtype="html")
    return msg


def send(msg: EmailMessage, env=os.environ) -> None:
    with smtplib.SMTP(env["SMTP_HOST"], int(env["SMTP_PORT"]), timeout=SMTP_TIMEOUT_S) as smtp:
        smtp.starttls(context=ssl.create_default_context())
        smtp.login(env["SMTP_USER"], env["SMTP_APP_PASSWORD"])
        smtp.send_message(msg)


def safe_error(exc: Exception) -> str:
    """A label for the database and logs. A server's own reply can contain account details, so it's left out."""
    kinds = [(smtplib.SMTPAuthenticationError, "smtp_auth_failed"), (smtplib.SMTPRecipientsRefused, "recipient_refused"),
             (TimeoutError, "smtp_timeout"), (ssl.SSLError, "smtp_tls_failed"),
             (smtplib.SMTPException, "smtp_error"), (OSError, "smtp_unreachable")]
    label = next((name for kind, name in kinds if isinstance(exc, kind)), f"unexpected_{type(exc).__name__}")
    code = getattr(exc, "smtp_code", None)
    return f"{label} ({code})" if code else label


def drain(conn: psycopg.Connection, sender: str, deliver=send) -> int:
    """Send everything due. Each claim is committed before sending, so no transaction is open during SMTP."""
    sent = 0
    while rows := conn.execute("select * from worker_api.claim_outbox()").fetchall():
        for row in rows:
            error = None
            try:
                deliver(build_email(row, sender))
            except Exception as exc:  # one bad email must not stop the others; the attempt limit bounds it
                error = safe_error(exc)
            status = conn.execute("select worker_api.finish_outbox(%s, %s, %s) as s", (row["id"], row["claim_token"], error)).fetchone()["s"]
            sent += status == "sent"
            log.info("email %s attempt %s: %s%s", row["id"], row["attempts"], status, f" ({error})" if error else "")
    return sent


def connect(url: str) -> psycopg.Connection:
    # autocommit: every statement is its own transaction, which claim-then-send relies on
    return psycopg.connect(url, autocommit=True, row_factory=dict_row, connect_timeout=15,
                           keepalives_idle=30, keepalives_interval=10, keepalives_count=3)


def listen(conn: psycopg.Connection, sender: str, deliver=send) -> None:
    conn.execute("listen verity_outbox")  # before the first drain, so nothing slips in between
    while True:
        drain(conn, sender, deliver)
        wait = conn.execute("select extract(epoch from worker_api.next_outbox_at() - now())::float8 as s").fetchone()["s"]
        for _ in conn.notifies(timeout=None if wait is None else max(wait, 1), stop_after=1):
            pass


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    load_dotenv()
    missing = [k for k in ("VERITY_WORKER_DB", "SMTP_HOST", "SMTP_PORT", "SMTP_USER", "SMTP_APP_PASSWORD") if not os.environ.get(k)]
    if missing:
        sys.exit(f"Not set: {', '.join(missing)}. See .env.example.")
    url, sender = os.environ["VERITY_WORKER_DB"], os.environ["SMTP_USER"]
    if "--once" in sys.argv:
        with connect(url) as conn:
            print(f"{drain(conn, sender)} email(s) sent")
        return 0
    delay = 1
    while True:
        started = time.monotonic()
        try:
            with connect(url) as conn:
                log.info("waiting for emails")
                listen(conn, sender)
        except psycopg.OperationalError as exc:
            delay = 1 if time.monotonic() - started > 300 else min(delay * 2, 300)  # growing pause, at most 5 minutes
            log.warning("database connection lost (%s); reconnecting in %ss", type(exc).__name__, delay)
            time.sleep(delay)
        except KeyboardInterrupt:
            return 0


if __name__ == "__main__":
    raise SystemExit(main())

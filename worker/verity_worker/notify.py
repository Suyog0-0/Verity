"""Sends the emails waiting in the outbox.

    python -m verity_worker.notify          stay running; Postgres wakes it when an email is queued
    python -m verity_worker.notify --once   send what's due now, then stop

The outbox row is the durable record. NOTIFY is only a wake-up call, so if this program is stopped or a
wake-up is lost, the email waits in the table. Between emails it sleeps until Postgres wakes it or a retry is
due, and looks once a minute in case a wake-up was lost.

Delivery is at least once. If Gmail accepts an email and we crash before recording that, it is sent again.
"""
from __future__ import annotations

import logging
import os
import smtplib
import ssl
import sys
from email.message import EmailMessage

import psycopg
from dotenv import find_dotenv, load_dotenv

from .emails import TEMPLATES, build_email  # noqa: F401 (TEMPLATES is compared with the website's subjects)
from .service import connect, refuse_hosted, serve, stopping

log = logging.getLogger("verity.notify")
SMTP_TIMEOUT_S = 30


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
    if isinstance(exc, smtplib.SMTPRecipientsRefused) and exc.recipients:  # 5xx is a refusal for good, 4xx one for now
        code = next(iter(exc.recipients.values()))[0]
    return f"{label} ({code})" if code else label


def drain(conn: psycopg.Connection, sender: str, deliver=send) -> int:
    """Send everything due. Each claim is committed before sending, so no transaction is open during SMTP."""
    sent = 0
    while not stopping.is_set() and (rows := conn.execute("select * from worker_api.claim_outbox()").fetchall()):
        for row in rows:
            error = None
            try:
                deliver(build_email(row, sender, os.environ.get("FRONTEND_ORIGIN", "")))
            except Exception as exc:  # one bad email must not stop the others; the attempt limit bounds it
                error = safe_error(exc)
            status = conn.execute("select worker_api.finish_outbox(%s, %s, %s) as s", (row["id"], row["claim_token"], error)).fetchone()["s"]
            sent += status == "sent"
            log.info("email %s attempt %s: %s%s", row["id"], row["attempts"], status, f" ({error})" if error else "")
    return sent


def main() -> int:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s")
    if sys.argv[1:] not in ([], ["--once"]):  # never guess: anything else, such as --batch, would send every waiting email
        sys.exit(__doc__)
    load_dotenv(find_dotenv(usecwd=True))
    missing = [k for k in ("VERITY_WORKER_DB", "SMTP_HOST", "SMTP_PORT", "SMTP_USER", "SMTP_APP_PASSWORD") if not os.environ.get(k)]
    if missing:
        sys.exit(f"Not set: {', '.join(missing)}. See .env.example.")
    refuse_hosted({k: os.environ[k] for k in ("VERITY_WORKER_DB", "SMTP_HOST")})
    url, sender = os.environ["VERITY_WORKER_DB"], os.environ["SMTP_USER"]
    if sys.argv[1:]:
        with connect(url) as conn:
            print(f"{drain(conn, sender)} email(s) sent")
        return 0
    try:
        serve("email", url, "verity_outbox", "next_outbox_at", lambda conn: drain(conn, sender))
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

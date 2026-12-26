"""The words and the look of Verity's emails. Nothing here sends one or reads the database.

Only names, sizes, counts and times go in an email: never rows, answers, file contents or storage paths.
The look is the website's, in what mail programs understand: tables, inline styles, no images and no web fonts.
"""
from __future__ import annotations

from datetime import datetime
from email.message import EmailMessage
from html import escape
from typing import NamedTuple


class Words(NamedTuple):
    subject: str
    heading: str
    turn: str  # whose turn it is, which is the colour of the field, as on the website
    about: str
    facts: dict[str, str]
    next_step: str
    action: str = "Open the batch"
    page: str = "/batches/{id}"


#              field      text       quieter text
FIELDS = {"you": ("#ffd54a", "#0c2327", "#4a400e"), "done": ("#0d7470", "#ffffff", "#d9f1ed"),
          "stopped": ("#a3283a", "#ffffff", "#ffdde0"), "none": ("#e9f0ef", "#0c2327", "#4a5f63")}


def when(iso: str) -> str:
    return datetime.fromisoformat(iso).strftime("%d %b %Y, %H:%M UTC")


def batch(p: dict) -> dict[str, str]:
    return {"Batch": p["batchId"][:8] + (f" (revision\u00a0{p['revision']})" if "revision" in p else "")}


def ledger(t: dict) -> dict[str, str]:
    return {"Rows received": f"{t['received']:,}", "Clean": f"{t['clean']:,}", "Set aside for you": f"{t['set_aside']:,}", "Exact copies removed": f"{t['duplicates']:,}"}


def arrival(p: dict) -> Words:
    facts = {"File": p["dataset"], **batch(p), "Received": when(p["uploadedAt"]), "Size": f"{p['sizeBytes'] / 1024:,.1f} KB"}
    return Words(f"{p['dataset']} file accepted, batch {p['batchId'][:8]}", f"Your {p['dataset']} file arrived", "none" if p["missing"] else "you",
                 "It arrived complete, and Verity can read it. It’s stored exactly as you sent it.", facts,
                 f"Still to upload: {', '.join(p['missing'])}." if p["missing"] else "Every expected file is here. Open Verity and choose Finish batch.")


def preparation(p: dict) -> Words:
    short, facts = p["batchId"][:8], {**batch(p), "Finished": when(p["finishedAt"])}
    if p["status"] == "ready_for_review":
        return Words(f"batch {short} is ready for review", "Your batch is ready for review", "you", "Your files are cleaned and every check passed. Nothing is loaded until you decide.",
                     facts | ledger(p["totals"]), "Look at what changed, then approve the result or reject it.", "Review the result")
    return Words(f"batch {short} could not be prepared", "Your batch could not be prepared", "stopped", p["message"], facts,
                 "Your uploaded files are unchanged. To try again, open the batch, choose Revise batch, then Finish batch.")


def loading(p: dict) -> Words:
    short, facts = p["batchId"][:8], {**batch(p), "Finished": when(p["finishedAt"])}
    if p["status"] == "loaded":
        facts |= {f"{d.capitalize()} added": f"{n['added']:,}" + (f" ({n['alreadyThere']:,} were already loaded)" if n["alreadyThere"] else "")
                  for d, n in p["counts"].items()}
        return Words(f"batch {short} is loaded", "Your batch is loaded", "done", "Every row you approved is saved, so this batch is complete.", facts, "You can ask questions about this data now.", "Ask about your data", "/ask")
    return Words(f"batch {short} could not be loaded", "Your batch could not be loaded", "stopped", p["message"], facts,
                 "Your approval still stands. Open the batch to try the load again, or revise it to correct its files.")


def questions(p: dict) -> Words:
    return Words(f"batch {p['batchId'][:8]} needs your answers", "Verity has questions about your files", "you", "It read them and found something that only you can explain. Nothing is cleaned until you’ve approved a plan.",
                 {**batch(p), "Questions": f"{p['questions']} ({p['required']} must be answered)", "About": ", ".join(p["datasets"])},
                 "Answer the questions. Verity then writes a cleaning plan for you to approve.", "Answer the questions")


def plan(p: dict) -> Words:
    facts = {**batch(p), "Plan": f"version {p['version']}", "Rules from your answers": f"{p['fromAnswers']}"}
    if p.get("suggested"):  # only where a model really was asked
        facts["Rules suggested by an AI model"] = f"{p['suggested']}"
    return Words(f"batch {p['batchId'][:8]} has a plan to approve", "Approve the cleaning plan", "you", "This is the first approval. It’s only a plan: nothing has been cleaned.",
                 facts, "Read what Verity would do, then approve the plan or reject it.", "Read the plan")


def result(p: dict) -> Words:
    return Words(f"batch {p['batchId'][:8]} has a cleaned result to approve", "Approve the cleaned result", "you",
                 "This is the second approval. Your files are cleaned, and the final checks don’t start until you approve exactly this result.",
                 {**batch(p), **ledger(p["totals"])}, "Look at what changed, then approve the result or reject it. Nothing is loaded yet.", "Look at the result")


def reopened(p: dict) -> Words:
    return Words(f"batch {p['batchId'][:8]} is open again", "Your batch is open again", "you", f"Revision {p['revision']} has started. What was prepared or approved before it no longer counts.",
                 {**batch(p), "Reopened": when(p["at"])}, "Replace the files that need it, then choose Finish batch.")


def held(p: dict) -> Words:
    return Words(f"batch {p['batchId'][:8]} is on hold", "Your batch is on hold", "none", "Its files can’t be changed, and it can’t be finished, prepared or loaded.",
                 {**batch(p), "Reason": p["reason"], "Since": when(p["at"])}, "There’s nothing for you to do. Only an administrator can remove the hold.")


# What the database queues. The website shows the same subjects: app.email_subject.
TEMPLATES = {"upload_accepted": arrival, "preparation_finished": preparation, "load_finished": loading}
# Written, but never sent: nothing queues these events yet. That takes a migration.
NOT_QUEUED = {"questions_waiting": questions, "plan_waiting": plan, "result_waiting": result, "batch_reopened": reopened, "batch_held": held}

SENT_BY = "Verity sends these to the address it was set up with. They never contain rows, answers or the contents of a file."


def bodies(w: Words, batch_id: str, site: str = "") -> tuple[str, str]:
    """The same words as plain text and as HTML. Without the website's address there is no link, only what to do."""
    link = site.rstrip("/") + w.page.format(id=batch_id) if site else ""
    text = "\n".join([w.heading, "", w.about, "", *(f"{k}: {v}" for k, v in w.facts.items()), "", f"Next: {w.next_step}",
                      *([f"{w.action}: {link}"] if link else []), "", "-- ", SENT_BY, f"Full batch reference: {batch_id}", ""])

    field, ink, quiet = FIELDS[w.turn]
    font = "font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif"
    facts = "".join(f'<tr><th scope="row" align="left" valign="top" style="padding:10px 16px 10px 0;border-bottom:1px solid #d3dedd;font-size:15px;line-height:22px;font-weight:400;color:#4a5f63">{escape(k)}</th>'
                    f'<td align="right" valign="top" style="padding:10px 0;border-bottom:1px solid #d3dedd;font-size:15px;line-height:22px;font-weight:600;color:#0c2327;word-break:break-word">{escape(v)}</td></tr>'
                    for k, v in w.facts.items())
    button = (f'<table role="presentation" cellpadding="0" cellspacing="0" border="0" style="margin-top:20px"><tr><td bgcolor="#08343a" style="border-radius:2px">'
              f'<a href="{escape(link)}" style="display:inline-block;padding:13px 24px;font-size:16px;line-height:22px;font-weight:600;color:#ffffff;text-decoration:none">{escape(w.action)}</a></td></tr></table>') if link else ""
    html = f"""<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><meta name="color-scheme" content="light"><title>{escape(w.heading)}</title></head>
<body style="margin:0;padding:0;background-color:#e9f0ef">
<div style="display:none;max-height:0;overflow:hidden">{escape(w.about)}</div>
<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#e9f0ef" style="{font}"><tr><td align="center" style="padding:24px 12px">
<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#ffffff" style="max-width:600px;text-align:left">
<tr><td bgcolor="#08343a" style="padding:16px 24px;font-size:19px;line-height:24px;font-weight:700;color:#ffffff"><span aria-hidden="true" style="color:#ffd54a">&#10003;</span> Verity</td></tr>
<tr><td bgcolor="{field}" style="padding:28px 24px 26px;color:{ink}"><h1 style="margin:0;font-size:30px;line-height:34px;font-weight:800;letter-spacing:-0.5px;color:{ink}">{escape(w.heading)}</h1>
<p style="margin:12px 0 0;font-size:16px;line-height:24px;color:{quiet}">{escape(w.about)}</p></td></tr>
<tr><td style="padding:14px 24px 0"><table width="100%" cellpadding="0" cellspacing="0" border="0">{facts}</table></td></tr>
<tr><td style="padding:22px 24px 30px;font-size:16px;line-height:24px;color:#0c2327"><strong>Next:</strong> {escape(w.next_step)}{button}</td></tr>
<tr><td style="padding:16px 24px 20px;border-top:1px solid #d3dedd;font-size:13px;line-height:20px;color:#4a5f63">{escape(SENT_BY)}<br>Full batch reference:<br>{escape(batch_id)}</td></tr>
</table></td></tr></table></body></html>
"""
    return text, html


def build_email(row: dict, sender: str, site: str = "") -> EmailMessage:
    if row["event_type"] not in TEMPLATES:
        raise ValueError(f"no template for {row['event_type']}")
    words = TEMPLATES[row["event_type"]](row["payload"])
    text, html = bodies(words, row["payload"]["batchId"], site)
    msg = EmailMessage()
    msg["Subject"] = f"Verity: {words.subject}"
    msg["From"], msg["To"] = sender, row["recipient"]
    msg["Message-ID"] = f"<{row['id']}@verity>"  # the same on every retry, so a duplicate is easy to recognise
    msg.set_content(text)
    msg.add_alternative(html, subtype="html")
    return msg

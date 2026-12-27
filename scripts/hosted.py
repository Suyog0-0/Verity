"""For the scripts that work on the live project: they start only when that is asked for on the command itself."""
import os
import sys

# Read once, before any .env file is: a .env that points at the live project can't allow this as well.
ALLOWED = os.environ.get("VERITY_ALLOW_HOSTED") == "yes"


def refuse_unless_allowed() -> None:
    if not ALLOWED:
        sys.exit("This script uses the live project named in .env, so nothing was started. If you mean that, put VERITY_ALLOW_HOSTED=yes in front of the command.")

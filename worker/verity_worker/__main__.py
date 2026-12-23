"""`uv run python -m verity_worker` prints the versions the worker was built with."""
from importlib.metadata import version
import sys

PACKAGES = ("langgraph", "google-genai", "pydantic", "psycopg")  # only what the worker image holds: Spark and Great Expectations live in the sandbox


def main() -> int:
    print(f"verity-worker ready (python {sys.version.split()[0]})")
    for name in PACKAGES:
        print(f"  {name} {version(name)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

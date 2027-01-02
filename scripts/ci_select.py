#!/usr/bin/env python3
"""Decides on GitHub whether a pull request can affect the API tests or the worker tests. Explained in docs/development.md.

  python3 scripts/ci_select.py api|workers [<base commit>]

Answers needed=true unless every changed file is on the suite's list below. Without a base commit, or when git can't
compare, the answer is also true. The files on the list are then removed, so a test that reads one of them fails.
"""
import os
import re
import subprocess
import sys

# suite: (what its tests never read, and what they do read inside it)
UNUSED = {
    "api": (("frontend/", "data_gen/", "docs/", "README.md", "CLAUDE.md"), ("docs/v3/",)),
    "workers": (("frontend/", "backend/", "docs/", "README.md", "CLAUDE.md"), ("backend/Verity.Api/Application/Explanations.cs", "backend/Verity.Api/Prompts/")),
}


def unused(suite: str, path: str) -> bool:
    never, but = UNUSED[suite]
    return path.startswith(never) and not path.startswith(but)


def git(*args: str) -> list[str]:
    return [p for p in subprocess.run(["git", *args], check=True, capture_output=True, text=True, timeout=120).stdout.split("\0") if p]


def changed(base: str) -> list[str]:
    """Every file that differs between the two commits. A renamed file counts under both names. [] when that can't be told."""
    if not re.fullmatch("[0-9a-f]{40}", base):
        return []
    try:
        git("fetch", "-q", "--depth=1", "origin", base)
        return git("diff", "--name-only", "--no-renames", "-z", base, "HEAD")
    except (OSError, subprocess.SubprocessError, UnicodeError) as e:
        print(f"can't compare with {base}: {e}")
        return []


def needed(suite: str, paths: list[str]) -> bool:
    return not paths or not all(unused(suite, p) for p in paths)


def main(suite: str, base: str = "") -> None:
    paths = changed(base)
    run = needed(suite, paths)
    why = next((p for p in paths if not unused(suite, p)), "the whole suite, whatever changed") if run else f"none of the {len(paths)} changed files is used by these tests. They run after the merge"
    print(text := f"{suite}: {'needed' if run else 'not needed'} ({why})")
    if os.environ.get("GITHUB_ACTIONS") != "true":
        return  # never remove files from somebody's own folder
    for name, line in (("GITHUB_OUTPUT", f"needed={str(run).lower()}"), ("GITHUB_STEP_SUMMARY", text)):
        with open(os.environ[name], "a", encoding="utf-8") as f:
            f.write(line + "\n")
    for path in git("ls-files", "-z"):
        if unused(suite, path):
            os.remove(path)


if __name__ == "__main__":
    main(*sys.argv[1:])

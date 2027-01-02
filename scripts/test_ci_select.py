"""Run with: python3 scripts/test_ci_select.py. Uses a throwaway repository, and only Python's own library."""
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from ci_select import UNUSED, needed

SCRIPT = Path(__file__).with_name("ci_select.py")
BOTH, API, WORKERS, NONE = {"api", "workers"}, {"api"}, {"workers"}, set()


def suites(*paths):
    return {s for s in UNUSED if needed(s, list(paths))}


class Rules(unittest.TestCase):
    def test_each_kind_of_change(self):
        for expected, *paths in (
            (API, "backend/Verity.Api/Endpoints/AskEndpoints.cs"),
            (API, "backend/Verity.Api.Tests/AskTests.cs"),
            (API, "backend/Verity.Api/Verity.Api.csproj"),
            (API, "backend/global.json"),
            (API, "docs/v3/next-evaluation.md"),  # API tests compare pages of docs/v3 with their data
            (BOTH, "backend/Verity.Api/Application/Explanations.cs"),  # a worker test reads it
            (BOTH, "backend/Verity.Api/Prompts/ask-recipe-2.md"),  # so does candidate.py, which a worker test starts
            (BOTH, "worker/verity_worker/load.py"),
            (BOTH, "worker/tests/held_out.json"),
            (BOTH, "worker/tests/test_load.py"),
            (BOTH, "worker/uv.lock"),
            (BOTH, "worker/Dockerfile"),
            (BOTH, "worker/sandbox/Dockerfile"),
            (BOTH, "worker/compose.yaml"),
            (BOTH, "supabase/migrations/20270101000000_new.sql"),
            (BOTH, "experiments/v3-frameworks/candidate.py"),
            (BOTH, "scripts/test_db.sh"),
            (BOTH, "scripts/ci_select.py"),
            (BOTH, ".github/workflows/tests.yml"),
            (BOTH, ".gitignore"),
            (BOTH, "package-lock.json"),
            (BOTH, "something/new.txt"),
            (BOTH, "frontendish/file.ts"),
            (WORKERS, "data_gen/generate.py"),
            (NONE, "frontend/src/app/app.ts"),
            (NONE, "frontend/package-lock.json"),
            (NONE, "docs/development.md", "README.md"),
            (API, "frontend/src/app/app.ts", "backend/Verity.Api/Program.cs"),
            (BOTH, "docs/development.md", "unknown"),
            (BOTH,),  # nothing known about the change
        ):
            with self.subTest(paths):
                self.assertEqual(suites(*paths), expected)


class WithGit(unittest.TestCase):
    """The script as GitHub runs it: a clone with only the newest commit."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.top = Path(folder.name)
        self.origin = self.top / "origin"
        self.origin.mkdir()
        self.git("init", "-q", "-b", "trunk")
        self.git("config", "uploadpack.allowAnySHA1InWant", "true")  # as GitHub allows
        for name in ("frontend/a b.ts", "backend/x.cs", "worker/w.py", "docs/é.md"):
            self.write(name, name * 20)
        self.base = self.commit()
        self.git("checkout", "-q", "-b", "feature")

    def git(self, *args, cwd=None):
        return subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", *args], cwd=cwd or self.origin, check=True, capture_output=True, text=True).stdout.strip()

    def write(self, name, text):
        (self.origin / name).parent.mkdir(parents=True, exist_ok=True)
        (self.origin / name).write_text(text)

    def commit(self):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "x")
        return self.git("rev-parse", "HEAD")

    def ask(self, suite, base, actions="true"):
        clone = Path(tempfile.mkdtemp(dir=self.top))
        self.git("clone", "-q", "--depth=1", "-b", "feature", self.origin.as_uri(), str(clone), cwd=self.top)
        out = clone.parent / f"{clone.name}.out"
        env = os.environ | {"GITHUB_ACTIONS": actions, "GITHUB_OUTPUT": str(out), "GITHUB_STEP_SUMMARY": os.devnull}
        subprocess.run([sys.executable, SCRIPT, suite, base], cwd=clone, env=env, check=True, capture_output=True)
        return out.read_text().strip() if out.exists() else None, {str(p.relative_to(clone)) for p in clone.rglob("*") if p.is_file() and ".git" not in p.parts}

    def needs(self, base=None):
        return {s for s in UNUSED if self.ask(s, base or self.base)[0] == "needed=true"}

    def test_several_commits_count_together(self):
        self.write("backend/x.cs", "1")
        self.commit()
        self.write("frontend/a b.ts", "2")
        self.commit()
        self.assertEqual(self.needs(), API)

    def test_a_file_with_an_unusual_name(self):
        self.write("docs/é.md", "1")
        self.commit()
        self.assertEqual(self.needs(), NONE)

    def test_a_deleted_file_counts(self):
        self.git("rm", "-q", "worker/w.py")
        self.commit()
        self.assertEqual(self.needs(), BOTH)

    def test_a_renamed_file_counts_where_it_was(self):
        self.git("mv", "worker/w.py", "frontend/w.py")
        self.commit()
        self.assertEqual(self.needs(), BOTH)

    def test_when_the_base_moved_on_its_changes_count_too(self):
        self.write("frontend/a b.ts", "1")
        self.commit()
        self.git("checkout", "-q", "trunk")
        self.write("backend/x.cs", "1")
        self.assertEqual(self.needs(self.commit()), API)

    def test_after_a_merge_of_the_base(self):
        self.write("frontend/a b.ts", "1")
        self.commit()
        self.git("checkout", "-q", "trunk")
        self.write("worker/w.py", "1")
        moved = self.commit()
        self.git("checkout", "-q", "feature")
        self.git("merge", "-q", "trunk")
        self.assertEqual(self.needs(moved), NONE)

    def test_everything_runs_when_the_change_is_unknown(self):
        self.write("frontend/a b.ts", "1")
        self.commit()
        for base in ("", "0" * 40, "1234567", "trunk", "--upload-pack=x", "f" * 40, self.git("rev-parse", "HEAD")):
            with self.subTest(base):
                self.assertEqual(self.needs(base or " "), BOTH)

    def test_unused_files_are_removed_on_github_only(self):
        everything = {"frontend/a b.ts", "backend/x.cs", "worker/w.py", "docs/é.md"}
        self.assertEqual(self.ask("workers", self.base)[1], {"worker/w.py"})
        self.assertEqual(self.ask("workers", self.base, actions=""), (None, everything))


if __name__ == "__main__":
    unittest.main()

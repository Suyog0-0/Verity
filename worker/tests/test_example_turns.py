"""What LangChain writes for the third arm of docs/v3/next-evaluation.md is what a plain loop writes, byte for byte. So a difference between the arms is never the framework's."""
import subprocess
import sys
from pathlib import Path


def test_the_turns_need_no_framework():
    script = Path(__file__).parents[2] / "experiments" / "v3-frameworks" / "candidate.py"
    done = subprocess.run([sys.executable, str(script)], capture_output=True, text=True)
    assert done.returncode == 0, done.stderr

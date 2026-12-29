"""Compatibility entry point for the isolated Windows service and client tests."""
from pathlib import Path
import subprocess


def main():
    # The harness owns its pipe, temporary profile, disposable child process
    # and test credentials. Never target a system executable or a production pipe.
    project = Path(__file__).resolve().parents[1] / "tests" / "SecurityTests"
    return subprocess.run(["dotnet", "run", "--project", project, "-c", "Release"]).returncode


if __name__ == "__main__":
    raise SystemExit(main())

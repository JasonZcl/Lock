"""Report the installed Windows service state without connecting to the private app pipe."""
import os
from pathlib import Path
import subprocess


def main():
    if os.name != "nt":
        raise SystemExit("AppLockService is available only on Windows.")
    shell = Path(os.environ["SystemRoot"]) / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"
    query = """
    $ErrorActionPreference = 'Stop'
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='AppLockService'"
    if (!$service) { Write-Output 'AppLockService is not installed.'; exit 1 }
    $service | Select-Object Name,State,StartMode,ProcessId | ConvertTo-Json -Compress
    """
    return subprocess.run([shell, "-NoProfile", "-NonInteractive", "-Command", query]).returncode


if __name__ == "__main__":
    raise SystemExit(main())

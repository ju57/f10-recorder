"""Use the PowerShell SDK policy without executing a host during plan preparation."""
from functools import cache
from pathlib import Path
import subprocess


@cache
def sdk_host():
    script = Path(__file__).resolve().parents[1] / "resolve-sdk.ps1"
    output = subprocess.check_output(
        ["pwsh", "-NoProfile", "-File", script, "-Inspect"], encoding="utf-8"
    )
    return Path(output.strip())

"""Check new C# paths against a Git base without formatting legacy source."""
import os
from pathlib import Path
from sdk_host import sdk_host
import re
import shutil
import subprocess
import tempfile


# Freeze the last legacy tree so files stay covered after their first PR.
LEGACY_TREE = "be2a00d1dd8b5f8929ed7d8267ec21b6233b6e42"


def new_files(base=LEGACY_TREE):
    def paths(*args):
        data = subprocess.check_output(["git", *args, "-z", "--", "projects", "src"])
        return {Path(name.decode()) for name in data.split(b"\0") if name}

    added = paths("diff", "--no-renames", "--diff-filter=A", "--name-only", base)
    local = paths("ls-files", "--others", "--exclude-standard")
    return sorted(path for path in added | local if path.suffix.lower() == ".cs")


def check(files):
    if not files:
        print("No new C# files under projects/ or src/.")
        return True

    valid = True
    # Limit folder mode to the selected sources, even with large local artifacts.
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        shutil.copyfile(".editorconfig", root / ".editorconfig")
        for path in files:
            source = path.read_text(encoding="utf-8-sig")
            if not source.startswith("#nullable enable\n") or re.search(
                r"^\s*#\s*nullable\b", source.partition("\n")[2], re.MULTILINE
            ):
                print(f"{path}: start with #nullable enable and keep it enabled.")
                valid = False
            if not source.endswith("\n"):
                print(f"{path}: add a final newline.")
                valid = False
            target = root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, target)

        result = subprocess.run([
            sdk_host(), "format", "whitespace", str(root), "--folder",
            "--verify-no-changes", "--include-generated",
        ], capture_output=True, text=True, encoding="utf-8", errors="replace")
        if result.returncode:
            print((result.stdout + result.stderr).replace(str(root) + os.sep, ""))
        return valid and result.returncode == 0


if __name__ == "__main__":
    raise SystemExit(0 if check(new_files()) else 1)

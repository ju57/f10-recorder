"""Read the development ledger using the assignment's verified absolute Git common directory."""
from contextlib import closing, contextmanager
import json
from pathlib import Path
import sqlite3
import stat
import sys
from urllib.parse import quote

from artifact_inventory import redirected


APPLICATION_ID = 0x46313041  # F10A


def ledger(common=None):
    if common is None:
        import subprocess
        common = Path(subprocess.check_output(
            ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"], text=True).strip())
    if (not common.is_absolute() or ".." in common.parts or common.name != ".git"
            or not common.is_dir() or redirected(common.lstat())):
        raise ValueError("Expected the shared Git directory of a non-bare checkout")
    root = common.parent / "artifacts"
    if not root.is_dir() or any(redirected(p.lstat()) for p in (root, *root.parents)):
        raise ValueError("Expected an existing, direct artifacts directory in the primary checkout")
    path = root / "f10-reservations.sqlite3"
    for suffix in ("", "-journal", "-wal", "-shm"):
        candidate = path.with_name(path.name + suffix)
        try:
            info = candidate.lstat()
        except FileNotFoundError:
            continue
        if redirected(info) or not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise ValueError("Unsafe reservation ledger path")
    return path


@contextmanager
def transaction(path, *, write=False):
    mode = "rw" if write else "ro"
    # Path.as_uri imports the network stack on Windows Python 3.14.
    if not path.is_absolute():
        raise ValueError("Expected an absolute reservation ledger path")
    uri = ("file:///" + quote(path.as_posix(), safe="/:")
           if len(path.drive) == 2 and path.drive.endswith(":") else path.as_uri())
    with closing(sqlite3.connect(uri + "?mode=" + mode, uri=True)) as db, db:
        db.execute("BEGIN IMMEDIATE" if write else "BEGIN")
        if db.execute("PRAGMA application_id").fetchone()[0] != APPLICATION_ID:
            raise ValueError("Invalid reservation ledger. Reconcile existing commitments before recovery")
        yield db


def startup(path):
    """Report unfinished development commitments without opening any output."""
    pending = {}
    with transaction(path) as db:
        tables = {name for name, in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        if "allocations" not in tables or ("operation_context" in tables and "development" not in tables):
            raise ValueError("Incomplete reservation ledger. Reconcile existing commitments before recovery")
        if "retirements" in tables:
            for run, owner, cwd, journal in db.execute("SELECT run, owner, cwd, journal FROM retirements"):
                pending[run] = dict(run=run, owner=owner, cwd=cwd, journal=journal, plan=None,
                                    volumes={}, followUp="Inspect interrupted retirement before retrying.")
        if "development" not in tables:
            return dict(pending=list(pending.values()))
        # Older ledgers still need owner reconciliation even if context is missing.
        context = ("SELECT * FROM operation_context" if "operation_context" in tables else
                   "SELECT NULL AS run, NULL AS cwd, NULL AS plan, NULL AS journal WHERE 0")
        for run, owner, volume, budget, reserve, cwd, plan, journal in db.execute(f"""
                SELECT run, owner, volume, budget, reserve, cwd, plan, journal
                FROM allocations JOIN development USING (run) LEFT JOIN ({context}) USING (run)
                WHERE released IS NULL ORDER BY run, volume"""):
            row = pending.setdefault((run, owner), dict(
                run=run, owner=owner, cwd=cwd, plan=plan, journal=journal, volumes={},
                followUp="Verify original owner, shutdown, remaining files and journal before finish. "
                         "If uncertain or abandoned, retain commitment for explicit recovery."))
            row["volumes"][volume] = dict(budget=budget, reserve=reserve)
    return dict(pending=list(pending.values()))


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: artifact_startup.py <verified-absolute-git-common-dir>")
    try:
        print(json.dumps(startup(ledger(Path(sys.argv[1])))))
    except (ValueError, sqlite3.Error, OSError) as error:
        sys.exit(f"Cannot confirm reservation state: {error}")

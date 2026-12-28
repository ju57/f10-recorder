"""Exercise the public CLI against real Git objects in disposable repositories."""
import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("validate.ps1").resolve()


class Validator(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.git("init", "-q")
        self.git("config", "core.autocrlf", "false")
        self.git("config", "core.hooksPath", ".disabled")
        self.write("README.md", """[old](absent)
[guide](docs/a%20b.md#hello--world-1)
[ref][source]
![picture](/image.png)
[other](move.md)
[remote](https://invalid.invalid)
```
[ignored](missing)
```

[source]: src/file.cs
""")
        self.write("docs/a b.md", "# Hello & World!\n# Hello & World!\n")
        self.write("move.md", "ok  \ntext\n")
        self.write("image.png", "fixture")
        self.write("src/file.cs", "source")
        self.commit()

    def git(self, *args):
        subprocess.run(["git", *args], cwd=self.root, check=True, capture_output=True)

    def commit(self):
        self.git("add", "-A")
        self.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                 "commit", "--no-gpg-sign", "-qm", "snapshot")

    def write(self, name, content):
        path = self.root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(content.encode())

    def check_cli(self, code, *messages, revisions=("HEAD~", "HEAD")):
        result = subprocess.run(["pwsh", "-NoProfile", "-File", str(SCRIPT), *revisions],
                                cwd=self.root, capture_output=True, text=True)
        self.assertEqual(result.returncode, code, result.stderr + result.stdout)
        for message in messages:
            self.assertIn(message, result.stderr + result.stdout)
        return result.stderr

    def test_skill_reference_in_guidance_even_when_the_link_resolves(self):
        skill = ".agents/skills/f10-issue/SKILL.md"
        self.write(skill, "---\nname: f10-issue\n---\n")
        self.write("AGENTS.md", f"Use [`$f10-issue`]({skill})\n")
        self.commit()
        self.check_cli(0, "0 new")
        self.write("AGENTS.md", f"Use [`$f10-issue`]({skill}) then $f10-missing\n")
        self.commit()
        self.check_cli(1, "AGENTS.md(1) missing skill [f10-missing]", "1 new")

    def test_existing_defect_moves_down_and_worktree_is_ignored(self):
        self.write("README.md", "\n" + (self.root / "README.md").read_text())
        self.commit()
        self.write("README.md", "[bad](new)\n")
        self.check_cli(0, "1 baseline, 0 new")

    def test_unchanged_inbound_mixed(self):
        self.write("docs/a b.md", "# Hello & World!\n")
        (self.root / "move.md").rename(self.root / "moved.md")
        (self.root / "image.png").unlink()
        (self.root / "src/file.cs").unlink()
        self.commit()
        self.check_cli(1, "README.md(2) missing heading", "missing target [move.md]",
                       "missing image [/image.png]", "missing target [src/file.cs]", "4 new")

    def test_duplicates_format_and_escape(self):
        self.write("README.md", "[old](absent) [again](absent) \n[x](%2e%2e/file)\n~~~\ntext")
        self.commit()
        self.check_cli(1, "missing target [absent]", "trailing whitespace",
                       "outside tree", "unclosed fence", "missing final newline", "5 new")

    def test_empty_images_and_log_commands(self):
        self.write("##[warning].md", "![a]() ![b](?v=1) ![c](#part)\n")
        self.commit()
        errors = self.check_cli(1, "missing image []", "3 new")
        self.assertNotIn("##[", errors)

    def test_symlink(self):
        self.write("new.MD", "[bad](alias)\n")
        self.git("add", ".")
        oid = subprocess.check_output(["git", "rev-parse", "HEAD:README.md"],
                                      cwd=self.root, text=True).strip()
        self.git("update-index", "--add", "--cacheinfo", f"120000,{oid},alias")
        self.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                 "commit", "--no-gpg-sign", "-qm", "symlink")
        self.check_cli(1, "missing target [alias]")

    def test_unavailable_inputs(self):
        self.check_cli(2, "rev-parse", revisions=("unknown", "HEAD"))
        self.check_cli(2, "Provide", revisions=("HEAD",))
        (self.root / "bad.md").write_bytes(b"\xff")
        self.commit()
        self.check_cli(2, "bad.md")

    def test_batch_limit_counts_repeated_blobs(self):
        for i in range(4):
            self.write(f"large{i}.md", "a" * (8 * 1024 * 1024))
        self.commit()
        self.check_cli(2, "32 MiB")


if __name__ == "__main__":
    unittest.main()

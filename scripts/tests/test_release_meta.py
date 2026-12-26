"""版本号、第三方组件声明、工作流和镜像的固定版本。只用标准库。"""

from __future__ import annotations

import re
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/quality"))

import check_version  # noqa: E402  上一行把脚本目录加进了导入路径
import notices  # noqa: E402  同上

_VERSIONED = (
    "VERSION", "CHANGELOG.md", "api/pyproject.toml", "api/uv.lock", "api/compose.example.yml",
    "events/pyproject.toml", "events/uv.lock", "events/compose.example.yml", "mcp/u8co_mcp/__init__.py",
)
_DECLARED = (
    "LICENSE", "NOTICE", "api/uv.lock", "events/uv.lock",
    "THIRD-PARTY-NOTICES.txt", "api/THIRD-PARTY-NOTICES.txt", "events/THIRD-PARTY-NOTICES.txt",
)


def _copy(names: tuple[str, ...], target: Path) -> None:
    for name in names:
        (target / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / name, target / name)


def _replace(path: Path, old: str, new: str) -> None:
    text = path.read_text(encoding="utf-8")
    assert old in text, (path.name, old)
    path.write_text(text.replace(old, new, 1), encoding="utf-8")


class TreeCase(unittest.TestCase):
    files: tuple[str, ...] = ()

    def setUp(self) -> None:
        holder = tempfile.TemporaryDirectory()
        self.addCleanup(holder.cleanup)
        self.root = Path(holder.name)
        _copy(self.files, self.root)


class VersionTests(TreeCase):
    files = _VERSIONED

    def test_repository_agrees(self) -> None:
        self.assertEqual(check_version.problems(ROOT), [])

    def test_each_copy_is_checked(self) -> None:
        version = check_version.read_version(self.root)
        cases = (
            ("api/pyproject.toml", 'version = "%s"' % version),
            ("api/uv.lock", 'name = "u8co-api"\nversion = "%s"' % version),
            ("events/compose.example.yml", "u8-erp-co-events:" + version),
            ("mcp/u8co_mcp/__init__.py", '__version__ = "%s"' % version),
        )
        for name, old in cases:
            with self.subTest(name=name):
                _copy((name,), self.root)
                _replace(self.root / name, old, old.replace(version, "9.9.9"))
                found = check_version.problems(self.root)
                self.assertEqual(len(found), 1, found)
                self.assertIn(name, found[0])
                _copy((name,), self.root)

    def test_tag_and_bridge_sources(self) -> None:
        version = check_version.read_version(self.root)
        self.assertEqual(check_version.problems(self.root, "v" + version), [])
        self.assertEqual(len(check_version.problems(self.root, "v9.9.9")), 1)
        source = self.root / "co/bridge/src/Info.cs"
        source.parent.mkdir(parents=True)
        source.write_text('[assembly: AssemblyVersion("1.0.0.0")]\n', encoding="utf-8")
        self.assertEqual(len(check_version.problems(self.root)), 1)

    def test_notes_take_the_section_of_this_version(self) -> None:
        (self.root / "VERSION").write_text("1.2.3\n", encoding="utf-8")
        log = self.root / "CHANGELOG.md"
        log.write_text(
            "# 变更日志\n\n## [1.2.3] - 2026-01-01\n\n见 [写入](docs/a.md#b)、[锚点](#c)、[外部](https://example.com)。\n"
            "\n## [1.2.2]\n\n旧内容\n",
            encoding="utf-8",
        )
        self.assertEqual(
            check_version.notes(self.root, "https://example.com/org/repo/blob/v1.2.3"),
            "见 [写入](https://example.com/org/repo/blob/v1.2.3/docs/a.md#b)、[锚点](#c)、[外部](https://example.com)。\n",
        )
        log.write_text("## [1.2.2]\n\n旧内容\n", encoding="utf-8")
        with self.assertRaises(ValueError):
            check_version.notes(self.root)


class NoticeTests(TreeCase):
    files = _DECLARED

    def test_repository_is_current(self) -> None:
        self.assertEqual(notices.problems(ROOT), [])

    def test_runtime_only(self) -> None:
        names = {part.name for part, _ in notices.listed(self.root)["api/THIRD-PARTY-NOTICES.txt"]}
        self.assertIn("cryptography", names)
        self.assertIn("cffi", names)
        self.assertNotIn("pytest", names)

    def test_lock_change_is_reported(self) -> None:
        _replace(self.root / "events/uv.lock", 'name = "redis"\nversion = "', 'name = "redis"\nversion = "9')
        found = notices.problems(self.root)
        self.assertEqual(len(found), 2, found)
        self.assertIn("redis", found[0])

    def test_licence_change_is_reported(self) -> None:
        (self.root / "NOTICE").write_text("changed\n", encoding="utf-8")
        self.assertEqual(len(notices.problems(self.root)), 3)


class PinTests(unittest.TestCase):
    def test_actions_are_pinned_by_commit(self) -> None:
        for workflow in sorted((ROOT / ".github/workflows").glob("*.yml")):
            for used in re.findall(r"^\s*(?:- )?uses:\s*(\S+)", workflow.read_text(encoding="utf-8"), re.M):
                if not used.startswith("./"):
                    with self.subTest(workflow=workflow.name, used=used):
                        self.assertRegex(used, r"@[0-9a-f]{40}\Z")

    def test_published_images_share_pinned_bases(self) -> None:
        found = {}
        for name in ("api/Dockerfile", "events/Dockerfile"):
            text = (ROOT / name).read_text(encoding="utf-8")
            images = re.findall(r"^(?:FROM|COPY --from=)\s*(\S*[:/]\S+)", text, re.M)
            for image in images:
                self.assertRegex(image, r"@sha256:[0-9a-f]{64}\Z", name)
            found[name] = sorted(images)
        self.assertEqual(found["api/Dockerfile"], found["events/Dockerfile"])

    def test_required_check_covers_every_ci_job(self) -> None:
        text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        jobs = re.findall(r"^  ([\w-]+):$", text.split("\njobs:\n", 1)[1], re.M)
        needs = re.search(r"^  ci-ok:\n(?:    .*\n)*?    needs: \[([^\]]*)\]", text, re.M)
        self.assertEqual(sorted(needs.group(1).split(", ")), sorted(job for job in jobs if job != "ci-ok"))


if __name__ == "__main__":
    unittest.main()

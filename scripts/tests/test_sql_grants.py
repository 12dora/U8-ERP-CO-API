"""专用 SQL 登录的权限清单（co/bridge/src/SqlGrants.cs）：桥源码里访问的系统库表都在清单里，配置文档的表与清单一致。"""

from __future__ import annotations

import re
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
sys.path.insert(0, str(ROOT / "scripts/tests"))

from compat_cs import cs_literals  # noqa: E402
from ps_support import find_pwsh, run_ps  # noqa: E402

BRIDGE = ROOT / "co/bridge"
OWNER = BRIDGE / "src/SqlGrants.cs"
DOC = ROOT / "docs/configuration.md"
HEADER = "| 范围 | 权限 | 对象 | 条件 | 必需 | 用途 |\n"

_CONST = re.compile(r'const string (\w+) = "([^"]*)";')
_ROW = re.compile(r'^\s*Row\((\w+), "([^"]*)", ("[^"]*"|\w+), (\w+), (true|false), "([^"]*)"\),?$', re.M)
# 紧邻的写入关键字决定这处引用要的权限，没有时是 SELECT。
_SYSTEM = re.compile(r"(?:(DELETE\s+FROM|DELETE|UPDATE|INSERT\s+INTO|INSERT)\s+)?UFSYSTEM\.(?:dbo)?\.(\w+)", re.I)
# U8 组件自己访问、桥源码里没有的表，用途以此开头。
_BY_U8 = "U8 组件："


def grants() -> list[tuple[str, str, str, str, bool, str]]:
    text = OWNER.read_text(encoding="utf-8")
    names = dict(_CONST.findall(text))
    rows = []
    for scope, rights, on, when, required, use in _ROW.findall(text):
        target = on.strip('"') if on.startswith('"') else names[on]
        rows.append((names[scope], rights, target, names[when], required == "true", use))
    return rows


def system_rights(by_u8: bool) -> set[tuple[str, str]]:
    found = set()
    for scope, rights, on, _, _, use in grants():
        if scope == "UFSystem" and on and use.startswith(_BY_U8) == by_u8:
            found |= {(right, table.lower()) for right in rights.split(", ") for table in on.split(", ")}
    return found


def source_rights() -> dict[tuple[str, str], str]:
    """桥的 SQL 里 UFSYSTEM..表 的引用。账套维护（Account*.cs）用 sysadmin 连接，不看；自检里的样例也不看。"""
    found: dict[tuple[str, str], str] = {}
    for path in [*(BRIDGE / "src").glob("*.cs"), *(BRIDGE / "private").glob("*.cs"), *(BRIDGE / "sql").rglob("*.sql")]:
        if path.name.startswith("Account") or "SelfTest" in path.name:
            continue
        text = path.read_text(encoding="utf-8-sig")
        for part in cs_literals(text) if path.suffix == ".cs" else [text]:
            for verb, table in _SYSTEM.findall(part):
                right = verb.split()[0].upper() if verb else "SELECT"
                found.setdefault((right, table.lower()), path.name)
    return found


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SqlLeftoverTest(unittest.TestCase):
    def test_remove_data_picks_only_abandoned_copies(self) -> None:
        script = (ROOT / "installer/remove-data.ps1").read_text(encoding="utf-8-sig")
        function = re.search(r"^function Get-WriteLeftover.*?^}", script, re.M | re.S).group(0)
        left = f"sql.json.{'0a' * 16}.tmp"
        with tempfile.TemporaryDirectory() as folder:
            for name in (left, "sql.json", "sql.json.lock", "sql.json.old.tmp", f"sql.json.{'0a' * 16}.bak"):
                Path(folder, name).write_text("x", encoding="utf-8")
            self.assertEqual(run_ps(f"{function}\nGet-WriteLeftover '{folder}'"), [left])


class SqlGrantsTest(unittest.TestCase):
    def test_every_row_is_read(self) -> None:
        text = OWNER.read_text(encoding="utf-8")
        self.assertGreater(len(grants()), 10)
        self.assertEqual(len(grants()), len(re.findall(r"^\s*Row\(", text, re.M)))

    def test_tables_named_by_the_bridge_are_listed(self) -> None:
        source = source_rights()
        self.assertIn(("SELECT", "ua_accountdatabase"), source)
        self.assertIn(("DELETE", "ua_tasklog"), source)
        missing = {f"{right} {table}（{source[right, table]}）" for right, table in source.keys() - system_rights(False)}
        self.assertEqual(missing, set(), "桥访问了清单里没有的 UFSystem 表：在 SqlGrants.cs 和 docs/configuration.md 里补上")

    def test_listed_tables_are_used(self) -> None:
        unused = system_rights(False) - set(source_rights())
        self.assertEqual(unused, set(), "清单里有桥不再访问的 UFSystem 表")

    def test_doc_table_matches(self) -> None:
        table = DOC.read_text(encoding="utf-8").split(HEADER)[1].split("\n\n")[0]
        rows = [
            tuple(cell.strip().replace("`", "") for cell in line.strip("|").split("|"))
            for line in table.strip().splitlines()[1:]
        ]
        want = [
            (scope, rights, on or "—", when, "是" if required else "否", use)
            for scope, rights, on, when, required, use in grants()
        ]
        self.assertEqual(rows, want)


if __name__ == "__main__":
    unittest.main()

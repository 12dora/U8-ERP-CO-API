"""挑单排除登记（casespec/exclusions）：覆盖用例都存在，挑单模块与登记一致。不连接服务器。"""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from co.e2e.casespec import exclusions as ex
from co.e2e.casespec.catalog import known_names
from co.e2e.tests import support

_ROOT = Path(ex.__file__).resolve().parent


def setUpModule() -> None:
    support.install()


def tearDownModule() -> None:
    support.reset()


class RegistryTests(unittest.TestCase):
    def test_registry_matches_cases_and_pickers(self) -> None:
        self.assertEqual(ex.problems(set(known_names()), _ROOT), [])

    def test_unknown_covering_case_is_reported(self) -> None:
        item = ex.Exclusion("x", ("tax_no_required",), ("flow_pick_sql",), ex.COVERED, "原因", ("no-such-case",))
        found = ex._check_entry(item, set(known_names()), {"tax_no_required": {"flow_pick_sql"}})
        self.assertEqual(found, ["x：覆盖用例 no-such-case 不存在"])

    def test_unregistered_and_stale_modules_are_reported(self) -> None:
        item = ex.Exclusion("x", ("h",), ("a", "b"), ex.U8_RULE, "原因")
        found = ex._check_entry(item, set(), {"h": {"b", "c"}})
        self.assertEqual(len(found), 2)
        self.assertIn("挑单模块 c 调用了 h，登记里没有", found[0])
        self.assertIn("登记的模块 a 已不再调用 h", found[1])

    def test_kind_requirements(self) -> None:
        covered = ex.Exclusion("c", ("h",), (), ex.COVERED, "原因")
        gap = ex.Exclusion("g", ("h",), (), ex.GAP, "原因")
        bad = ex.Exclusion("b", ("h",), (), "other", "")
        users = {"h": set()}
        self.assertEqual(ex._check_entry(covered, set(), users), ["c：covered 类必须有覆盖用例"])
        self.assertEqual(ex._check_entry(gap, set(), users), ["g：gap 类必须写明缺什么"])
        self.assertEqual(ex._check_entry(bad, set(), users), ["b：类别或原因缺失"])

    def test_every_registered_helper_exists_in_a_module(self) -> None:
        # 登记的过滤函数名必须真有定义：改名或删掉后登记不会悄悄变空。
        text = "\n".join(path.read_text(encoding="utf-8") for path in _ROOT.glob("*.py"))
        for item in ex.EXCLUSIONS:
            for name in item.helpers:
                self.assertIn(f"def {name}(", text, name)

    def test_scan_sees_calls_and_imports_but_not_definitions(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "defn.py").write_text("def helper():\n    return 1\n", encoding="utf-8")
            (root / "caller.py").write_text("from defn import helper\n\nVALUE = helper()\n", encoding="utf-8")
            (root / "attr_caller.py").write_text("import defn\n\nVALUE = defn.helper()\n", encoding="utf-8")
            (root / "other.py").write_text("X = 1\n", encoding="utf-8")
            self.assertEqual(ex.scan_users(root, ("helper",)), {"helper": {"caller", "attr_caller"}})

    def test_new_caller_of_registered_helper_fails(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "new_picker_sql.py").write_text(
                "from co.e2e.casespec.flow_pick_sql import tax_no_required\nSQL = tax_no_required('h')\n", encoding="utf-8"
            )
            found = ex.problems(set(known_names()), root)
            self.assertTrue(any("new_picker_sql" in line and "登记里没有" in line for line in found))


if __name__ == "__main__":
    unittest.main()

"""casespec 改动影响哪些用例：case_deps、case_aggregate、case_roots。不连服务器。"""

from __future__ import annotations

import functools
import unittest
from unittest import mock

from co.e2e import case_deps, case_roots, multi_resume
from co.e2e.case_deps import CASE_DIR, PKG, Roots, build_graph, build_index
from co.e2e.casespec.model import CaseSpec, Step, keep_step

_TEXTS = {
    "co/e2e/run_e2e.py": "from co.e2e.casespec.runner import run\n",
    CASE_DIR + "__init__.py": "",
    CASE_DIR + "runner.py": (
        "from co.e2e.casespec.catalog import build_cases\nfrom co.e2e.casespec.steps import step\n"
        "from co.e2e.casespec.agg import AGG_CLEANUP\n"
    ),
    CASE_DIR + "catalog.py": "from co.e2e.casespec.a import a_cases\nfrom co.e2e.casespec.agg import agg_cases\n",
    CASE_DIR + "steps.py": "from co.e2e.casespec.shared import cell\nfrom co.e2e.casespec.bodies import BUILDERS\ndef _make(name): return BUILDERS[name]\n",
    CASE_DIR + "shared.py": "def cell(): pass\n",
    CASE_DIR + "bodies.py": "def body(): pass\nBUILDERS = {'x_body': body}\n",
    CASE_DIR + "a.py": "from co.e2e.casespec import a_sql as q\nfrom co.e2e.casespec.steps import invoke\ndef a_cases(): return [q.text()]\n",
    CASE_DIR + "a_sql.py": "def text():\n    from co.e2e.casespec.deep import part\n    return part\n",
    CASE_DIR + "deep.py": "part = ''\n",
    CASE_DIR + "b.py": "def b_cases(): return []\ndef op(): pass\nB_OPS = {'b': op}\n",
    CASE_DIR + "agg.py": (
        "from co.e2e.casespec.b import B_OPS, b_cases\nAGG_OPS = {'own': 1}\nAGG_OPS.update(B_OPS)\nAGG_CLEANUP = {}\n"
        "def agg_cases():\n    return [1] + b_cases()\n"
    ),
}
_ROOTS = {
    "case-a": Roots(frozenset((PKG + ".a",))),
    "case-b": Roots(frozenset((PKG + ".b",)), frozenset((PKG + ".agg",))),
    "case-agg": Roots(frozenset((PKG + ".agg",))),
}


def _index(roots: dict | None = None, names: dict | None = None, **changes: str):
    texts = {**_TEXTS, **{CASE_DIR + key + ".py": text for key, text in changes.items()}}
    return build_index(build_graph(texts), roots or _ROOTS, names or {})


def _cases(index, name: str) -> set[str] | None:
    return index.cases_of(CASE_DIR + name + ".py")


class GraphTests(unittest.TestCase):
    def test_handler_sql_and_transitive_modules(self) -> None:
        index = _index()
        self.assertEqual(index.doubts, ())
        for name in ("a", "a_sql", "deep"):
            with self.subTest(name=name):
                self.assertEqual(_cases(index, name), {"case-a"})

    def test_hub_and_engine_affect_all(self) -> None:
        index = _index()
        for name in ("__init__", "catalog", "runner", "steps", "shared", "samples", "wiring", "coverage", "coverage_infra", "select"):
            with self.subTest(name=name):
                self.assertIsNone(_cases(index, name))

    def test_deleted_unplaced_and_non_python_affect_all(self) -> None:
        self.assertIsNone(_cases(_index(), "gone"))
        self.assertIsNone(_cases(_index(fresh="x = 1\n"), "fresh"))
        self.assertIsNone(_index().cases_of(CASE_DIR + "data.json"))

    def test_new_file_imported_by_one_case(self) -> None:
        index = _index(deep="from co.e2e.casespec.fresh import x\npart = x\n", fresh="x = ''\n")
        self.assertEqual(_cases(index, "fresh"), {"case-a"})

    def test_any_doubt_affects_all(self) -> None:
        bad = {
            "dynamic": "import importlib\npart = importlib.import_module('x')\n",
            "syntax": "def (\n",
            "relative": "from . import b\n",
            "missing": "from co.e2e.casespec.nowhere import x\n",
        }
        for name, text in bad.items():
            with self.subTest(name=name):
                index = _index(deep=text)
                self.assertTrue(index.doubts)
                self.assertIsNone(_cases(index, "b"))
        for root in (Roots(frozenset((PKG + ".a",)), doubt="回读 SQL x 找不到"), Roots(frozenset())):
            self.assertIsNone(_cases(_index({"case-a": root}), "a"))

    def test_type_checking_import_ignored(self) -> None:
        index = _index(deep="from typing import TYPE_CHECKING\nif TYPE_CHECKING:\n    from co.e2e.casespec.b import op\nelse:\n    op = None\npart = ''\n")
        self.assertEqual(_cases(index, "b"), {"case-b"})

    def test_aggregating_import_is_not_a_dependency(self) -> None:
        index = _index()
        self.assertEqual(_cases(index, "b"), {"case-b"})
        self.assertEqual(_cases(index, "agg"), {"case-agg", "case-b"})

    def test_other_uses_of_an_aggregated_name_keep_the_dependency(self) -> None:
        head = "from co.e2e.casespec.b import B_OPS, b_cases\nAGG_CLEANUP = {}\n"
        bodies = {
            "table read in a function": "AGG_OPS = {**B_OPS}\ndef agg_cases():\n    return [AGG_OPS['b']] + b_cases()\n",
            "imported name read": "AGG_OPS = {**B_OPS}\ndef agg_cases():\n    return [B_OPS['b']] + b_cases()\n",
            "list inspected": "AGG_OPS = {**B_OPS}\ndef agg_cases():\n    return [b_cases()[0].steps]\n",
            "table value taken": "AGG_OPS = {'x': B_OPS['b']}\ndef agg_cases():\n    return b_cases()\n",
        }
        for name, body in bodies.items():
            with self.subTest(name=name):
                self.assertEqual(_cases(_index(agg=head + body), "b"), {"case-b", "case-agg"})

    def test_aggregated_table_read_by_another_case_module(self) -> None:
        index = _index(a="from co.e2e.casespec.agg import AGG_OPS\ndef a_cases(): return [AGG_OPS['b']]\n")
        self.assertIn("case-a", _cases(index, "b") or set())

    def test_aggregated_table_imported_inside_a_function(self) -> None:
        for text in ("from co.e2e.casespec.agg import AGG_OPS", "from co.e2e.casespec import agg"):
            with self.subTest(text=text):
                self.assertIn("case-a", _cases(_index(a=f"def a_cases():\n    {text}\n    return []\n"), "b") or set())

    def test_merged_constants_keep_the_dependency(self) -> None:
        index = _index(a="from co.e2e.casespec.fresh import COLS\nALL_COLS = COLS + ('x',)\n", fresh="COLS = ('a',)\n")
        self.assertEqual(_cases(index, "fresh"), {"case-a"})

    def test_registered_name_used_in_code(self) -> None:
        text = "from co.e2e.casespec.steps import _make\ndef a_cases(): return [_make('b_body')]\n"
        index = _index(names={"b_body": {PKG + ".b"}}, a=text)
        self.assertEqual(_cases(index, "b"), {"case-a", "case-b"})
        # 没有按名字取用的代码时，碰巧同名的字符串不算。
        index = _index(names={"b_body": {PKG + ".b"}}, a="def a_cases(): return ['b_body']\n")
        self.assertEqual(_cases(index, "b"), {"case-b"})
        self.assertTrue(_index(a="from co.e2e.casespec.steps import _make\ndef a_cases(k): return [_make(f'x_{k}')]\n").doubts)


class RootTests(unittest.TestCase):
    def test_modules_of_unwraps(self) -> None:
        inner = multi_resume.clip

        @functools.wraps(inner)
        def wrapped(names: list[str]) -> str:
            return inner(names)

        for func in (functools.partial(inner), functools.partial(map, inner), wrapped):
            with self.subTest(func=func):
                self.assertIn("co.e2e.multi_report", case_roots.modules_of(func))

    def test_unresolved_steps(self) -> None:
        for step in (Step("nokind"), Step("custom", sql_name="no_such_op"), Step("create", sql_name="no_such_body"), Step("pred", sql_name="no_such_sql")):
            with self.subTest(step=step):
                self.assertIn("找不到", case_roots.step_funcs(step)[1])

    def test_unknown_pick_key_is_a_doubt(self) -> None:
        self.assertIn("挑单键", case_roots._case_funcs(CaseSpec("x", "x", ("no_such_key",)), {})[1])

    def test_bag_keys_left_by_other_cases(self) -> None:
        specs = [
            CaseSpec("maker", "m", steps=(keep_step("left"), keep_step("both"))),
            CaseSpec("user", "u", steps=(keep_step("both"), Step("call", id_from="bag:left"), Step("pred", code="added:both", id_from="bag:both"))),
        ]
        self.assertEqual(case_roots.lenders(specs), {"maker": set(), "user": {"maker"}})


class CatalogTests(unittest.TestCase):
    """在真实登记表上核对。"""

    @classmethod
    def setUpClass(cls) -> None:
        cls.index = case_deps.live_index()

    def test_every_case_resolved(self) -> None:
        self.assertEqual(self.index.doubts, ())
        self.assertEqual(set(self.index.deps), {spec.name for spec in case_roots.build_cases({})})
        self.assertEqual([name for name, deps in self.index.deps.items() if not deps], [])

    def test_known_modules(self) -> None:
        self.assertEqual(_cases(self.index, "rpt_uap"), {"report-uap"})
        self.assertEqual(_cases(self.index, "row_snapshot_sql"), {"voucher-head-fix", "voucher-so-defines"})
        for name in ("catalog", "samples", "wiring", "runner", "steps", "steps_sql", "ops_run", "picks", "env", "sqlexec", "model", "sched", "coverage"):
            with self.subTest(name=name):
                self.assertIsNone(_cases(self.index, name))

    def test_resume_uses_index_and_falls_back_to_all(self) -> None:
        catalog = ("health", "report-uap", "voucher-head-fix")
        path = CASE_DIR + "rpt_uap.py"
        self.assertEqual(multi_resume.affected([path, "docs/a.md"], catalog), ({"report-uap"}, []))
        with mock.patch.object(multi_resume, "live_index", side_effect=RuntimeError("x")):
            self.assertEqual(multi_resume.affected([path], catalog), (set(catalog), [path]))


if __name__ == "__main__":
    unittest.main()

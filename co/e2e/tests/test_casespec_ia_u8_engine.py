"""非五项设置存货核算 U8 组件用例（ia_u8_engine）的离线测试：目录、seed 分片固定、标签与 SQL 守卫。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

from co.e2e import shard_assign
from co.e2e.casespec.catalog import build_cases, known_names
from co.e2e.casespec.ia_u8_engine import IA_U8_ENGINE_OPS, ia_u8_engine_cases
from co.e2e.casespec.ia_u8_engine_sql import (
    ia_u8_engine_samples,
    set_ia_p0_sql,
    set_sale_type_sql,
    set_value_style_sql,
    set_wh_style_sql,
)
from co.e2e.casespec.ops_run import has_op
from co.e2e.sqlguard import sql_block_reason
from co.e2e.tests import support

_NAMES = (
    "ia-post-u8-engine-moving",
    "ia-post-u8-engine-fifo",
    "ia-close-u8-engine",
    "ia-undo-non5-refused",
)
_SHARDS = Path(__file__).resolve().parents[1] / "shards.json"


class IaU8EngineCatalogTests(unittest.TestCase):
    def setUp(self) -> None:
        support.install()

    def test_cases_registered_exclusive_with_ops_and_tags(self) -> None:
        cases = {spec.name: spec for spec in build_cases({})}
        for name in _NAMES:
            self.assertIn(name, cases)
            spec = cases[name]
            self.assertTrue(spec.exclusive)
            self.assertEqual(spec.tags, frozenset(("ia:post", "period:close")))
            self.assertNotIn("opening:pu", spec.tags)
            self.assertTrue(all(has_op(step.sql_name) for step in spec.steps))
        self.assertEqual([spec.name for spec in ia_u8_engine_cases()], list(_NAMES))
        self.assertEqual(len(IA_U8_ENGINE_OPS), 4)

    def test_pinned_on_seed_lane_never_falls_back_to_ref(self) -> None:
        if not _SHARDS.is_file():
            self.skipTest("没有私有 shards.json")
        shards = json.loads(_SHARDS.read_text(encoding="utf-8"))
        seed = shards["lanes"]["seed"]
        pinned_seed = shards["pinned"]["seed"]
        for name in _NAMES:
            self.assertIn(name, seed)
            self.assertIn(name, pinned_seed)
            self.assertNotIn(name, shards["lanes"]["ref"])
            self.assertNotIn(name, shards["lanes"]["prod3"])
        planned = shard_assign.plan_detail(shard_assign.load(), known_names(), {"ref": "ref", "seed": "seed"})
        for name in _NAMES:
            self.assertIn(name, planned.cases["seed"])
            self.assertNotIn(name, planned.cases["ref"])

    def test_sql_samples_pass_guard_and_reject_bad_inputs(self) -> None:
        for label, sql in ia_u8_engine_samples():
            self.assertEqual(sql_block_reason(sql), "", label)
        with self.assertRaises(ValueError):
            set_wh_style_sql("06", "手工方式")
        with self.assertRaises(ValueError):
            set_wh_style_sql("06; DROP TABLE x", "移动平均法")
        with self.assertRaises(ValueError):
            set_sale_type_sql("其他")
        with self.assertRaises(ValueError):
            set_value_style_sql("按部门核算")
        with self.assertRaises(ValueError):
            set_ia_p0_sql(2026, 2)


if __name__ == "__main__":
    unittest.main()

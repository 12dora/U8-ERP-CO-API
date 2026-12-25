"""co/client 与 API 分包发布各存一份的名单和客户字段表，按共享夹具核对。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

from co.client.u8co_arc_cus_keys import _ROWS, CUSTOMER_FIELD_KEYS, check_customer_values
from co.client.u8co_change import CHANGE_KINDS
from co.client.u8co_cli_stats import GROUPS
from co.client.u8co_head_fix import HEAD_FIX_LIMIT
from co.client.u8co_kinds import INSPECT_KINDS, REJECT_KINDS, SRCLESS_CREATE_KINDS
from co.client.u8co_lookup import DEFINE_OPS
from co.client.u8co_notes_proc import _AP_TYPES, AP_NOTE_OPS
from co.client.u8co_openings import OPENING_ARAP_CREATE

_FIXTURES = Path(__file__).resolve().parent / "fixtures"
_SETS = json.loads((_FIXTURES / "kind_sets.json").read_text(encoding="utf-8"))
_FIELDS = json.loads((_FIXTURES / "customer_fields.json").read_text(encoding="utf-8"))


class SharedSetTests(unittest.TestCase):
    def test_kind_sets(self):
        copies = {
            "qm_inspect": INSPECT_KINDS,
            "qm_reject": REJECT_KINDS,
            "change": CHANGE_KINDS,
            "define_ops": DEFINE_OPS,
            "ap_note_types": _AP_TYPES,
            "ap_note_ops": AP_NOTE_OPS,
            "opening_arap_create": OPENING_ARAP_CREATE,
            "srcless_create": SRCLESS_CREATE_KINDS,
            "stats_groups": GROUPS,
        }
        for name, found in copies.items():
            self.assertEqual(found, tuple(_SETS[name]), name)
        self.assertEqual(HEAD_FIX_LIMIT, _SETS["head_fix_limit"])

    def test_customer_field_table(self):
        self.assertEqual([list(row) for row in _ROWS], _FIELDS["fields"])

    def test_customer_field_values(self):
        for name, writing in (("values", True), ("expect", False)):
            for key, value, ok in _FIELDS[name]:
                with self.subTest(name=name, key=key, value=value):
                    args = ({key: value}, name, tuple(CUSTOMER_FIELD_KEYS), writing)
                    if ok:
                        check_customer_values(*args)
                    else:
                        self.assertRaises(ValueError, check_customer_values, *args)

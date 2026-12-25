"""采购生单与入库改价字段族镜像：桥 PuPriceOverride 与 API co_gen_purchase、co_gen_source 共用同一份夹具。"""

from __future__ import annotations

import json
import re
from pathlib import Path

from u8co_api.co_gen_purchase import PRICE_KEYS, _priced_line
from u8co_api.co_gen_source import _ARR_IN_LINE

_ROOT = Path(__file__).resolve().parents[2]
_FIXTURE = json.loads((_ROOT / "co/bridge/res/pu-price-keys.json").read_text(encoding="utf-8"))


def _bridge_price_keys() -> tuple[frozenset[str], str, str]:
    text = (_ROOT / "co/bridge/src/PuPriceOverride.cs").read_text(encoding="utf-8")
    match = re.search(
        r"IsKey\(string low, bool allowUnitCost, bool allowMoney\)(.+?)internal static bool AnySent",
        text,
        re.S,
    )
    assert match is not None
    found = re.findall(r'low\s*==\s*"([a-z0-9_]+)"', match.group(1))
    assert len(found) == 5
    return frozenset(found[:3]), found[3], found[4]


def test_pu_price_keys_match_bridge_and_fixture() -> None:
    base = frozenset(_FIXTURE["base_keys"])
    unit_cost = _FIXTURE["unit_cost_key"]
    money = _FIXTURE["money_key"]
    assert PRICE_KEYS == base
    _priced_line(dict.fromkeys(base, 1))  # 单张与多来源生单的行都收这三个键
    assert base <= _ARR_IN_LINE
    assert unit_cost in _ARR_IN_LINE
    b_base, b_unit, b_money = _bridge_price_keys()
    assert b_base == base
    assert b_unit == unit_cost
    assert b_money == money

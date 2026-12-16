"""采购生单与入库改价字段族共享夹具完整性校验（供霰弹门禁与客户端测试共读）。"""

from __future__ import annotations

import json
from pathlib import Path

_FIXTURE = json.loads((Path(__file__).resolve().parents[2] / "bridge" / "res" / "pu-price-keys.json").read_text(encoding="utf-8"))


def test_pu_price_keys_fixture_shape() -> None:
    assert set(_FIXTURE["base_keys"]) == {"ioricost", "ioritaxcost", "itaxrate"}
    assert _FIXTURE["unit_cost_key"] == "iunitcost"
    assert _FIXTURE["money_key"] == "iprice"

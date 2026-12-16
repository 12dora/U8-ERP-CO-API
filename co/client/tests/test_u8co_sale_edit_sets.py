"""销售生单修改 / 销售出库生单镜像白名单夹具完整性校验。"""

from __future__ import annotations

import json
from pathlib import Path

_SETS = json.loads((Path(__file__).parent / "fixtures" / "sale_edit_sets.json").read_text(encoding="utf-8"))


def test_sale_edit_sets_fixture_shape() -> None:
    assert "itaxunitprice" in _SETS["price_keys"]
    assert set(_SETS["sale_out_gen_head_fixed"]) == {"cmemo", "ddate"}
    assert set(_SETS["add_specs"]) == {"dispatch", "sale_return", "sale_invoice"}

"""销售生单修改 / 销售出库生单镜像白名单：桥与 API 共用同一份夹具。"""

from __future__ import annotations

import json
import re
from pathlib import Path

from u8co_api.co_edit_dispatch_add import _ADD_SPECS, _BASE_KEYS, _PRICE_KEYS
from u8co_api.co_gen_sale_out import check_sale_out_head

_ROOT = Path(__file__).resolve().parents[2]
_SETS = json.loads((_ROOT / "co/client/tests/fixtures/sale_edit_sets.json").read_text(encoding="utf-8"))


def _bridge_price_csv() -> frozenset[str]:
    text = (_ROOT / "co/bridge/src/SaleEditMoreCalc.cs").read_text(encoding="utf-8")
    match = re.search(r'PriceCsv\s*=\s*"([^"]+)"', text)
    assert match is not None
    return frozenset(match.group(1).split(","))


def _bridge_sale_out_head_fixed() -> frozenset[str]:
    text = (_ROOT / "co/bridge/src/StockGenSaleHead.cs").read_text(encoding="utf-8")
    match = re.search(r"OutHeadAllowed\s*\([^)]*\)\s*\{([^}]+)\}", text, re.S)
    assert match is not None
    return frozenset(re.findall(r'low\s*==\s*"([a-z0-9_]+)"', match.group(1)))


def _bridge_add_line_lists() -> dict[str, tuple[frozenset[str], dict[str, tuple[int, int]], bool]]:
    text = (_ROOT / "co/bridge/src/SaleEditMore.cs").read_text(encoding="utf-8")
    add_text = (_ROOT / "co/bridge/src/SaleEditMoreAdd.cs").read_text(encoding="utf-8")
    price = _bridge_price_csv()
    names = {"dispatch": "DispLine", "sale_return": "RetLine", "sale_invoice": "InvLine"}
    out: dict[str, tuple[frozenset[str], dict[str, tuple[int, int]], bool]] = {}
    for kind, const in names.items():
        match = re.search(rf'const\s+string\s+{const}\s*=\s*"([^"]+)"\s*\+\s*PriceCsv\s*;', text)
        assert match is not None
        cols = frozenset(c for c in match.group(1).split(",") if c) | price
        spans: dict[str, tuple[int, int]] = {"cdefine": (22, 37)}
        if kind == "dispatch" and re.search(r'kind\.Name\s*==\s*"dispatch"\s*&&\s*ArapReq\.Span\(low,\s*"cfree",\s*1,\s*10\)', text):
            spans["cfree"] = (1, 10)
        need_wh = kind == "dispatch" and 'plan.Kind.Name == "dispatch" && (!row.Fields.TryGetValue("cwhcode"' in add_text
        out[kind] = (cols, spans, need_wh)
    return out


def test_price_keys_match_bridge_and_fixture() -> None:
    want = frozenset(_SETS["price_keys"])
    assert _PRICE_KEYS == want
    assert _bridge_price_csv() == want


def test_sale_out_gen_head_fixed_matches_bridge_and_fixture() -> None:
    want = frozenset(_SETS["sale_out_gen_head_fixed"])
    assert _bridge_sale_out_head_fixed() == want
    for key in want:
        check_sale_out_head({key: "2026-12-16" if key == "ddate" else "ok"})


def test_add_specs_match_fixture() -> None:
    expected = _SETS["add_specs"]
    bridge = _bridge_add_line_lists()
    assert set(_ADD_SPECS) == set(expected) == set(bridge)
    for kind, spec in expected.items():
        keys, spans, need_wh = _ADD_SPECS[kind]
        b_keys, b_spans, b_need_wh = bridge[kind]
        assert keys == _BASE_KEYS | frozenset(spec["extra_keys"])
        assert keys - {"op", "source_line_id"} == b_keys
        assert spans == {name: tuple(rng) for name, rng in spec["spans"].items()} == b_spans
        assert need_wh is spec["need_wh"] is b_need_wh

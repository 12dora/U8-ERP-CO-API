"""资产负债表行定义 U8CO_MGMT_BS_LINES_FILE：内置的通用一级科目定义、按账套覆盖、严格校验（问题即起不来）。不访问网络。"""

from __future__ import annotations

import json
import os

import pytest
from tests.test_co_mgmt_bs import site_lines
from decimal import Decimal

from u8co_api.co_mgmt_bs_lines import DEFAULT_BS_LINES, REQUIRED, load_bs_lines, parse_bs_lines
from u8co_api.config import load_settings


@pytest.fixture
def env(monkeypatch: pytest.MonkeyPatch, tmp_path):
    for name in list(os.environ):
        if name.startswith("U8CO_"):
            monkeypatch.delenv(name)
    trust = tmp_path / "trust.json"
    trust.write_text("[]", encoding="utf-8")
    monkeypatch.setenv("U8CO_TRUST_FILE", str(trust))
    monkeypatch.setenv("U8CO_ACCOUNTS", "801,802,803")
    return monkeypatch


def as_file(lines) -> dict:
    return {
        "version": 1,
        "lines": [
            {"id": line.id, "name": line.name, "group": line.group, "codes": {k: list(v) for k, v in line.codes.items()}, "sign": line.sign}
            for line in lines.lines
        ],
    }


def test_default_lines_are_generic_and_pass_the_file_checks() -> None:
    assert load_bs_lines("") is DEFAULT_BS_LINES
    parsed = parse_bs_lines(as_file(DEFAULT_BS_LINES))
    assert [line.id for line in parsed.lines] == [line.id for line in DEFAULT_BS_LINES.lines]
    codes = [code for line in DEFAULT_BS_LINES.lines for code in line.codes["*"]]
    assert all(len(code) in (1, 4) for code in codes)
    assert set(REQUIRED) <= {line.id for line in DEFAULT_BS_LINES.lines}
    assert not DEFAULT_BS_LINES.needs_leaf("801")
    assert DEFAULT_BS_LINES.line_for("801", "6401").id == "retained"
    assert DEFAULT_BS_LINES.line_for("801", "1602").id == "fixed_assets"
    assert DEFAULT_BS_LINES.line_for("801", "5101").id == "inventory"
    assert DEFAULT_BS_LINES.line_for("801", "3101") is None


def test_site_lines_override_per_account() -> None:
    data = site_lines()
    data["lines"][0]["codes"]["801"] = ["10029001"]
    found = parse_bs_lines(data)
    cash = found.lines[0]
    assert cash.codes_for("801") == ("10029001",) and cash.codes_for("802") == ("1001", "1002")
    assert found.needs_leaf("801") and not found.needs_leaf("802") and found.source == "file"
    assert found.line_for("801", "10029002") is None and found.line_for("802", "10029002").id == "cash"


@pytest.mark.parametrize(
    ("change", "needle"),
    [
        (lambda d: d.update(extra=1), "不认识的键"),
        (lambda d: d.update(version=2), "version"),
        (lambda d: d.update(version=True), "version"),
        (lambda d: d.pop("lines"), "缺少: lines"),
        (lambda d: d.update(lines=[]), "lines"),
        (lambda d: d["lines"].pop(0), "cash"),
        (lambda d: d["lines"][0].update(id="Cash"), "id"),
        (lambda d: d["lines"][1].update(id="cash"), "重复"),
        (lambda d: d["lines"][9].update(id="total_assets"), "合计行"),
        (lambda d: d["lines"][9].update(id="unclassified_assets"), "未归类行"),
        (lambda d: d["lines"][9].update(id="unclassified_liabilities"), "未归类行"),
        (lambda d: d["lines"][9].update(id="unclassified_equity"), "未归类行"),
        (lambda d: d["lines"][0].update(group="asset"), "group"),
        (lambda d: d["lines"][0].update(group=[]), "group"),
        (lambda d: d["lines"][0].update(group={}), "group"),
        (lambda d: d.update(lines=[d["lines"][0]] * 81), "1 到 80"),
        (lambda d: d["lines"][0].update(sign="credit"), "sign"),
        (lambda d: d["lines"][0].update(group="noncurrent_asset"), "cash 的 group"),
        (lambda d: d["lines"][0].update(note="x"), "不认识的键: note"),
        (lambda d: d["lines"][0]["codes"].update({"80": ["1001"]}), "账套号"),
        (lambda d: d["lines"][9]["codes"].update({"802": []}), "非空"),
        (lambda d: d["lines"][0]["codes"].update({"802": "1001"}), "科目前缀列表"),
        (lambda d: d.update(first_level=0), "first_level"),
        (lambda d: d.update(first_level=11), "first_level"),
        (lambda d: d.update(first_level=True), "first_level"),
        (lambda d: d.update(first_level="4"), "first_level"),
        (lambda d: d.update(unclassified=["1"]), "unclassified"),
        (lambda d: d.update(unclassified={"12": "asset"}), "一位数字"),
        (lambda d: d.update(unclassified={"x": "asset"}), "一位数字"),
        (lambda d: d.update(unclassified={"1": "cost"}), "unclassified.1"),
        (lambda d: d.update(unclassified={"1": []}), "unclassified.1"),
        (lambda d: d["lines"][0]["codes"].update({"802": ["10-01"]}), "数字"),
        (lambda d: d["lines"][0]["codes"].update({"802": ["1001", "1001"]}), "重复"),
        (lambda d: d["lines"][1]["codes"].update({"*": ["10"]}), "重叠"),
        (lambda d: d["lines"][2]["codes"].update({"801": ["10029001"]}), "重叠"),
    ],
)
def test_bad_lines_file_is_rejected(change, needle: str) -> None:
    data = site_lines()
    change(data)
    with pytest.raises(SystemExit, match=needle):
        parse_bs_lines(data)


def test_lines_file_is_loaded_at_startup(env, tmp_path) -> None:
    path = tmp_path / "bs-lines.json"
    path.write_text(json.dumps(site_lines(), ensure_ascii=False), encoding="utf-8")
    env.setenv("U8CO_MGMT_BS_LINES_FILE", str(path))
    assert load_settings().mgmt_bs_lines.source == "file"
    path.write_text("{", encoding="utf-8")
    with pytest.raises(SystemExit, match="U8CO_MGMT_BS_LINES_FILE"):
        load_settings()
    env.setenv("U8CO_MGMT_BS_LINES_FILE", str(tmp_path / "missing.json"))
    with pytest.raises(SystemExit, match="读不到"):
        load_settings()


def test_oversized_lines_file_is_rejected(env, tmp_path) -> None:
    path = tmp_path / "bs-lines.json"
    path.write_text(" " * 65537, encoding="utf-8")
    env.setenv("U8CO_MGMT_BS_LINES_FILE", str(path))
    with pytest.raises(SystemExit, match="64 KiB"):
        load_settings()


@pytest.mark.parametrize(
    ("code", "opening", "closing", "line_id"),
    [
        ("1485", 1, 2, "unclassified_assets"),
        ("5404", 1, 2, "unclassified_assets"),
        ("2207", -1, -2, "unclassified_liabilities"),
        ("4301", -1, -2, "unclassified_equity"),
        ("3101", -1, 2, "unclassified_assets"),
        ("3002", 1, -2, "unclassified_liabilities"),
        ("3002", -1, 0, "unclassified_liabilities"),
        ("3002", None, None, "unclassified_assets"),
        ("6901", 0, 1, None),
        ("9001", 0, 1, None),
    ],
)
def test_unclassified_subjects_follow_the_first_digit(code: str, opening, closing, line_id) -> None:
    def amount(value):
        return None if value is None else Decimal(value)

    found = DEFAULT_BS_LINES.unclassified_for(code, amount(opening), amount(closing))
    assert (found.id if found else None) == line_id


def test_unclassified_mapping_from_the_file_replaces_the_default() -> None:
    found = parse_bs_lines(dict(site_lines(), unclassified={"3": "equity", "4": "common"}))
    assert found.unclassified_for("3101", 0, -1).id == "unclassified_equity"
    assert found.unclassified_for("4001", 0, 1).id == "unclassified_assets"
    assert found.unclassified_for("4001", 0, -1).id == "unclassified_liabilities"
    assert found.unclassified_for("1485", 0, 1) is None


def test_required_lines_may_have_no_subjects() -> None:
    data = site_lines()
    data["lines"][1]["codes"] = {"*": []}
    found = parse_bs_lines(data)
    assert found.lines[1].id == "notes_receivable" and found.lines[1].codes_for("801") == ()
    assert found.line_for("801", "1121") is None


@pytest.mark.parametrize(("first_level", "leaf"), [(3, True), (4, False), (6, False)])
def test_first_level_decides_leaf_detail(first_level: int, leaf: bool) -> None:
    assert parse_bs_lines(dict(site_lines(), first_level=first_level)).needs_leaf("801") is leaf


def test_unset_lines_file_uses_the_defaults(env) -> None:
    assert load_settings().mgmt_bs_lines is DEFAULT_BS_LINES

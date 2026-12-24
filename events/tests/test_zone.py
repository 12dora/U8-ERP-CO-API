"""时区解析与按时区取今天；操作员凭证的年度和编码。"""

from __future__ import annotations

import json
import os
from datetime import UTC, datetime, timedelta
from pathlib import Path

import pytest
from u8co_events import zone
from u8co_events.bridge import BridgeLister, Operator, PageRequest, load_operator, require_year
from u8co_events.config import RV_ARCHIVES, AccountConf, ConfigError

_ZONES = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/zone_vectors.json").read_text(encoding="utf-8")
)


@pytest.mark.parametrize("case", _ZONES["valid"], ids=lambda case: f"{case['zone']} {case['date']}")
def test_zone_vectors(case: dict) -> None:
    noon = datetime.fromisoformat(case["date"] + "T12:00:00").replace(tzinfo=zone.zone_of(case["zone"]))
    assert noon.utcoffset() == timedelta(minutes=case["minutes"])


@pytest.mark.parametrize("raw", _ZONES["invalid"])
def test_zone_vectors_invalid(raw: str) -> None:
    with pytest.raises(ValueError):
        zone.zone_of(raw)


class _Frozen(datetime):
    @classmethod
    def now(cls, tz=None):
        return datetime(2026, 12, 31, 20, 0, tzinfo=UTC).astimezone(tz)


class _Client:
    def list_vouchers(self, call, _query):
        return call


@pytest.mark.parametrize(
    ("year", "where", "expected"),
    [
        ("", "+08:00", ("2027", "2027-01-01")),
        ("", "-05:00", ("2026", "2026-12-31")),
        ("2026", "+08:00", ("2026", "2026-12-31")),
        ("2025", "-05:00", ("2025", "2025-12-31")),
    ],
)
def test_login_period_per_request(monkeypatch, year: str, where: str, expected: tuple[str, str]) -> None:
    monkeypatch.setattr(zone, "datetime", _Frozen)
    operators = {"999": Operator("999", year, "op001", "pw")}
    lister = BridgeLister(_Client(), operators, zone.zone_of(where))  # type: ignore[arg-type]
    call = lister.list_page("999", PageRequest("sale_order"))
    assert (call.year, call.date) == expected


def _operator_file(tmp_path, **fields: object) -> str:
    path = tmp_path / "op.json"
    data = {"acc": "999", "operator": "op001", "password": "x", **fields}
    path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    os.chmod(path, 0o600)
    return str(path)


def test_year_is_optional(tmp_path) -> None:
    assert load_operator(_operator_file(tmp_path), "999").year == ""
    assert load_operator(_operator_file(tmp_path, year=None), "999").year == ""
    assert load_operator(_operator_file(tmp_path, year=2026), "999").year == "2026"


def _account(sources: tuple[str, ...], archives: tuple[str, ...]) -> AccountConf:
    return AccountConf(acc="999", operator_file="/x", types=(), sources=sources, archives=archives)


@pytest.mark.parametrize("name", ["account", "exchange_rate"])
def test_per_year_archives_need_a_year(name: str) -> None:
    account = _account(("archives",), ("customer", name))
    with pytest.raises(ConfigError, match=name + ".*要写 year"):
        require_year(account, Operator("999", "", "op001", "pw"))
    require_year(account, Operator("999", "2026", "op001", "pw"))


def test_year_stays_optional_without_per_year_archives() -> None:
    operator = Operator("999", "", "op001", "pw")
    require_year(_account(("archives",), ("customer",)), operator)
    require_year(_account(("vouchers", "gl"), RV_ARCHIVES), operator)


@pytest.mark.parametrize("year", ["", "26", 0, "abcd"])
def test_bad_year(tmp_path, year: object) -> None:
    with pytest.raises(ConfigError, match="年度"):
        load_operator(_operator_file(tmp_path, year=year), "999")


@pytest.mark.parametrize("code", ["op001", "张三", "op.001", "op@001", "a" * 20])
def test_operator_codes_accepted(tmp_path, code: str) -> None:
    assert load_operator(_operator_file(tmp_path, operator=code), "999").operator == code


@pytest.mark.parametrize(
    "code", ["", "a" * 21, "op 001", "op\t001", "op\n", "op\x7f", "op\x85", "op\xa0001", "op\u2028", "op\u3000001", "op'1", 'op"1', "op;1", "op\\1"]
)
def test_operator_codes_rejected(tmp_path, code: str) -> None:
    with pytest.raises(ConfigError, match="操作员编码"):
        load_operator(_operator_file(tmp_path, operator=code), "999")

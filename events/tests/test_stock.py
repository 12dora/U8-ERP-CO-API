"""现存量数据源（stock）：增量、合并、删除扫描、水位倒退。不连桥。"""

from __future__ import annotations

import json
import threading
from datetime import UTC, datetime
from typing import Any

import pytest
from u8co_events.bridge import BridgeLister, Operator
from u8co_events.diff import Scope
from u8co_events.source import BridgeContractError, SourceContext
from u8co_events.state import Store
from u8co_events.stock import StockSource

from fakes import make_config

NOW = datetime(2026, 10, 2, 1, 0, 0, tzinfo=UTC)
SCOPE = Scope("999", "current_stock", "2026-10-02T01:00:00Z")


class FakeStock:
    """按 stock/current 的契约回答：changed_since 按 ufts 过滤，按 id 翻页。"""

    def __init__(self) -> None:
        self.rows: dict[int, dict[str, Any]] = {}
        self.high = 0
        self.calls: list[dict[str, Any]] = []

    def put(self, row_id: int, qty: str) -> None:
        self.high += 1
        self.rows[row_id] = {
            "id": row_id,
            "wh_code": "W01",
            "inv_code": "I0001",
            "batch": "",
            "free1": None,
            "qty": qty,
            "ufts": str(self.high),
        }

    def touch(self, row_id: int) -> None:
        self.high += 1
        self.rows[row_id]["ufts"] = str(self.high)

    def list_stock(self, acc: str, fields: dict[str, Any]) -> dict[str, Any]:
        self.calls.append(dict(fields))
        since = int(fields["changed_since"] or 0)
        rows = [row for _, row in sorted(self.rows.items()) if int(row["ufts"]) > since]
        rows = [row for row in rows if row["id"] > (fields["after"] or 0)]
        page = [dict(row) for row in rows[: fields["limit"]]]
        following = page[-1]["id"] if len(rows) > fields["limit"] else None
        return {"ok": True, "items": page, "next": following, "watermark": str(self.high)}


@pytest.fixture
def setup(tmp_path):
    def build(**top: Any):
        cfg = make_config(
            str(tmp_path / "s.db"),
            accounts=[{"acc": "999", "operator_file": "/run/secrets/op.json", "sources": ["stock"]}],
            **top,
        )
        store = Store(cfg.state_path)
        store.register("999", "current_stock")
        fake = FakeStock()
        ctx = SourceContext(cfg, cfg.accounts[0], store, fake, lambda: NOW, threading.Event().is_set)
        return StockSource(ctx), store, fake

    return build


def _events(store: Store) -> list[dict[str, Any]]:
    rows = store._db.execute("SELECT payload FROM outbox ORDER BY rowid").fetchall()
    return [json.loads(row[0]) for row in rows]


def test_stock_is_off_by_default_and_has_its_own_type(tmp_path) -> None:
    assert make_config(str(tmp_path / "a.db")).accounts[0].source_types("stock") == ()
    cfg = make_config(
        str(tmp_path / "b.db"),
        accounts=[{"acc": "999", "operator_file": "/run/secrets/op.json", "sources": ["stock"]}],
    )
    assert cfg.accounts[0].all_types() == ("current_stock",)


def test_first_round_is_silent_then_changes_are_coalesced(setup) -> None:
    source, store, fake = setup()
    for row_id, qty in ((1, "5"), (2, "3"), (3, "1")):
        fake.put(row_id, qty)
    source.poll(SCOPE)
    assert _events(store) == []
    assert store.watermark("999", "current_stock") == "3"
    fake.put(1, "4")
    fake.put(1, "0")
    fake.touch(2)
    fake.put(4, "9")
    source.poll(SCOPE)
    events = _events(store)
    assert [(e["kind"], e["id"]) for e in events] == [("modified", 1), ("created", 4)]
    assert events[0]["prev"]["qty"] == "5" and events[0]["curr"]["qty"] == "0"
    assert events[0]["code"] == "I0001" and "free1" not in events[0]["curr"]
    assert fake.calls[-1]["changed_since"] == "3"


def test_backfill_emits_created(setup) -> None:
    source, store, fake = setup(backfill_events=True)
    fake.put(1, "5")
    source.poll(SCOPE)
    assert [e["kind"] for e in _events(store)] == ["created"]


def test_scan_finds_removed_rows(setup) -> None:
    source, store, fake = setup()
    for row_id in (1, 2, 3):
        fake.put(row_id, "5")
    source.poll(SCOPE)
    del fake.rows[2]
    source.scan(SCOPE)
    assert [(e["kind"], e["id"], e["curr"]) for e in _events(store)] == [("deleted", 2, None)]
    fake.rows.clear()
    with pytest.raises(BridgeContractError):
        source.scan(SCOPE)
    assert len(_events(store)) == 1


@pytest.mark.parametrize("first", [None, "x"])
def test_first_page_without_watermark_drops_the_round(setup, first) -> None:
    source, store, fake = setup(page_limit=1)
    fake.put(1, "5")
    fake.put(2, "5")
    answer = fake.list_stock

    def broken(acc: str, fields: dict[str, Any]) -> dict[str, Any]:
        response = answer(acc, fields)
        if fields["after"] is None:
            response["watermark"] = first
        return response

    fake.list_stock = broken
    with pytest.raises(BridgeContractError):
        source.poll(SCOPE)
    assert len(fake.calls) == 1
    assert store.watermark("999", "current_stock") is None
    assert store.all_entity_snaps("999", "current_stock") == {}


@pytest.mark.parametrize("bad", [{}, {"id": "2"}, {"id": True}, {"id": 1}, {"id": 0}, {"id": -2}, {"id": 2147483648}])
def test_scan_with_bad_ids_deletes_nothing(setup, bad) -> None:
    source, store, fake = setup()
    fake.put(1, "5")
    fake.put(2, "5")
    source.poll(SCOPE)
    fake.list_stock = lambda acc, fields: {"items": [{"id": 1}, bad], "next": None, "watermark": "9"}
    with pytest.raises(BridgeContractError):
        source.scan(SCOPE)
    assert _events(store) == []
    assert sorted(store.entity_keys("999", "current_stock")) == ["1", "2"]


def test_first_round_counts_as_a_scan(setup) -> None:
    source, store, fake = setup()
    fake.put(1, "5")
    assert store.last_scan_at("999", "current_stock") is None
    source.poll(SCOPE)
    assert store.last_scan_at("999", "current_stock") == SCOPE.detected_at


def test_watermark_going_back_rereads_everything(setup) -> None:
    source, store, fake = setup()
    for row_id in (1, 2, 3):
        fake.put(row_id, "5")
    source.poll(SCOPE)
    fake.high = 0
    fake.rows.clear()
    fake.put(1, "7")
    source.poll(SCOPE)
    assert sorted((e["kind"], e["id"]) for e in _events(store)) == [("deleted", 2), ("deleted", 3), ("modified", 1)]
    assert store.watermark("999", "current_stock") == "1"


def test_lister_sends_the_stock_query() -> None:
    sent: list[Any] = []

    class Client:
        def stock_current(self, call, query):
            sent.append((call.acc, query.changed_since, query.after, query.limit))
            return {}

    lister = BridgeLister(Client(), {"999": Operator("999", "2026", "op001", "x")})
    lister.list_stock("999", {"changed_since": "7", "after": 2, "limit": 500})
    assert sent == [("999", "7", 2, 500)]

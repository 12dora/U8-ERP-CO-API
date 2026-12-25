"""BOM (type=bom): alternate BOM (bom_type 2), free items and the list filter bom_type."""

from __future__ import annotations

import pytest
from tests.test_co_bom import _CREATE, _HEAD, _LINE, _UPDATE, _body, _BomBridge, _edit, _saved
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client

_LIST = "/v1/co/vouchers/list"
_SUB = {"inv_code": "S001"}
_ALT = {"inv_code": "P001", "bom_type": 2, "ident_code": "ALT1"}


class _AltBridge(_BomBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        saved = _saved(payload)
        del saved["version"]
        return dict(saved, bom_type=2, ident_code="ALT1")


@pytest.mark.parametrize(
    ("path", "body"),
    [
        (_CREATE, _body(dict(_ALT, ident_desc="说明", parent_scrap=1))),
        (_UPDATE, _edit({"ident_desc": "说明"})),
    ],
)
def test_alternate_response_has_ident_and_no_version(path: str, body: dict) -> None:
    fake = _AltBridge()
    done = _client(fake).post(path, json=body)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["head"] == body["head"]
    got = done.json()
    assert (got["bom_type"], got["ident_code"]) == (2, "ALT1")
    assert "version" not in got


def test_standard_response_has_no_alternate_fields() -> None:
    done = _client(_BomBridge()).post(_CREATE, json=_body(dict(_HEAD, bom_type=1)))
    assert done.status_code == 200, done.text
    assert not {"bom_type", "ident_code"} & set(done.json())


@pytest.mark.parametrize("kind", [{"version": 10}, {"bom_type": 2, "ident_code": "ALT1"}])
def test_load_keeps_identity(kind: dict) -> None:
    class _Load(FakeBridge):
        def call(self, path: str, payload: dict) -> dict:
            state = {"verified": False, "verifier": "", "verified_at": "", "closed": False}
            return {"ok": True, "type": "bom", "id": 7, "code": "P001", "head": {}, "lines": [], "state": state, **kind}

    done = _client(_Load()).post("/v1/co/vouchers/load", json={**_auth(), "type": "bom", "id": 7})
    assert done.status_code == 200, done.text
    assert {key: done.json().get(key) for key in ("version", "bom_type", "ident_code")} == {
        "version": None, "bom_type": None, "ident_code": None, **kind
    }


def test_free_items_are_forwarded() -> None:
    fake = _BomBridge()
    subs = [{"inv_code": "S001"}, {"inv_code": "S001", "free1": "A"}, {"inv_code": "S001", "free1": "B"}]
    lines = [dict(_LINE, free1="A", free10="B", substitutes=subs)]
    head = dict(_HEAD, free2="C")
    done = _client(fake).post(_CREATE, json=_body(head, lines))
    assert done.status_code == 200, done.text
    assert (fake.calls[-1][1]["head"], fake.calls[-1][1]["lines"]) == (head, lines)


@pytest.mark.parametrize(
    "body",
    [
        _body({"inv_code": "P001", "bom_type": 2}),
        _body(dict(_ALT, ident_code=" ")),
        _body(dict(_ALT, ident_code="A" * 21)),
        _body(dict(_ALT, ident_desc="A" * 61)),
        _body(dict(_ALT, bom_type=3)),
        _body(dict(_ALT, bom_type="2")),
        _body(dict(_ALT, version=10)),
        _body(dict(_ALT, version_desc="x")),
        _body(dict(_ALT, eff_date="2026-10-01")),
        _body(dict(_HEAD, ident_code="ALT1")),
        _body(dict(_HEAD, free1="A" * 21)),
        _body(dict(_HEAD, free11="A")),
        _body(lines=[dict(_LINE, free1=1)]),
        _body(lines=[dict(_LINE, substitutes=[dict(_SUB, free1="a"), dict(_SUB, free1="A")])]),
    ],
)
def test_create_rejects_before_the_bridge(body: dict) -> None:
    fake = _BomBridge()
    denied = _client(fake).post(_CREATE, json=body)
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


@pytest.mark.parametrize(
    "body",
    [
        _edit({"ident_code": "ALT2"}),
        _edit({"bom_type": 2}),
        _edit(None, [{"op": "update", "sort_seq": 10, "free1": "A"}]),
    ],
)
def test_update_cannot_change_identity(body: dict) -> None:
    fake = _BomBridge()
    denied = _client(fake).post(_UPDATE, json=body)
    assert denied.status_code in (400, 422), denied.text
    assert fake.calls == []


class _ListBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        return {"ok": True, "type": "bom", "items": [], "next": None, "watermark": "1"}


def test_list_filter_bom_type() -> None:
    fake = _ListBridge()
    done = _client(fake).post(_LIST, json=_auth(type="bom", filter={"bom_type": 2}))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["filter"] == {"bom_type": 2}
    for value in (0, 3, "2", True):
        assert _client(fake).post(_LIST, json=_auth(type="bom", filter={"bom_type": value})).status_code == 400

"""审批待办的节点名 node_name 和移动审批标记 mobile：桥给了就透传，旧版桥不给时为 null。桥是本地假桥。"""

from __future__ import annotations

from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_models_wf import CoPending, CoTaskItem

_PENDING = {
    "task_id": "00000000-0000-0000-0000-00000000001a",
    "activity_id": "00000000-0000-0000-0000-00000000001b",
    "person": "P01",
    "operator": "op001",
    "task_type": 1,
}
_TASK = {
    "task_id": "00000000-0000-0000-0000-00000000002a",
    "type": "qm_product_check",
    "biz": "QM04",
    "id": 12,
    "code": "QC-0001",
    "task_type": 1,
    "activity_id": "00000000-0000-0000-0000-00000000002b",
    "from": "提交人甲",
    "created_at": "2026-09-28 08:00:00",
    "node_name": "示例审批甲",
    "mobile": True,
}
_WF = {
    "controlled": True,
    "status": "in_approval",
    "verify_state": 1,
    "verify_state_new": 1,
    "pending": [
        dict(_PENDING, node_name="示例审批乙", mobile=False),
        dict(_PENDING, task_id="00000000-0000-0000-0000-00000000001c", node_name=None, mobile=False),
    ],
}


class _Bridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        if path == "/v1/workflow/tasks":
            return {"ok": True, "operator": "op001", "person": "P01", "tasks": [_TASK], "other_count": 0}
        if path == "/v1/workflow/state":
            return {"ok": True, "type": payload["type"], "id": payload["id"], "code": "QC-0001", "wf": _WF}
        return super().call(path, payload)


def test_tasks_pass_node_fields() -> None:
    client = _client(_Bridge())
    got = client.post("/v1/co/workflow/tasks", json=_auth())
    assert got.status_code == 200, got.text
    task = got.json()["tasks"][0]
    assert task["node_name"] == "示例审批甲"
    assert task["mobile"] is True


def test_state_pending_pass_node_fields() -> None:
    client = _client(_Bridge())
    got = client.post("/v1/co/workflow/state", json=_auth(type="qm_product_check", id=12))
    assert got.status_code == 200, got.text
    pending = got.json()["wf"]["pending"]
    assert pending[0]["node_name"] == "示例审批乙"
    assert pending[0]["mobile"] is False
    assert pending[1].get("node_name") is None  # 响应省略 null
    assert pending[1]["mobile"] is False


def test_node_fields_null_for_old_bridges() -> None:
    item = CoPending.model_validate(_PENDING)
    assert item.node_name is None
    assert item.mobile is None
    old = {key: value for key, value in _TASK.items() if key not in ("node_name", "mobile")}
    task = CoTaskItem.model_validate(old)
    assert task.node_name is None
    assert task.mobile is None


def test_node_fields_in_schema() -> None:
    for model in (CoPending, CoTaskItem):
        props = model.model_json_schema(by_alias=True)["properties"]
        assert {"node_name", "mobile"} <= set(props)

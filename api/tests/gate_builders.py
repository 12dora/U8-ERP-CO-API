"""假桥对审批流、总账凭证、应收/应付核销与档案名称解析的应答，并入 test_co_gate._BUILDERS。"""


def _flow(payload: dict) -> dict:
    return {
        "ok": True,
        "type": payload.get("type", "qm_product_check"),
        "id": payload.get("id", 1),
        "code": "QMPR202609290001",
        "action": "approve",
        "u8_message": "",
        "operator": payload.get("operator", "op001"),
        "person": "op001",
        "other_count": 0,
        "wf": _WF,
        "history": [_HISTORY],
        "tasks": [_TASK],
    }


_WF = {
    "controlled": True,
    "status": "in_approval",
    "verify_state": 0,
    "verify_state_new": 1,
    "return_count": 0,
    "current_auditor": "审批人乙",
    "verifier": "",
    "verified_at": "",
    "instance": {
        "piid": "pi",
        "running": True,
        "started_by": "op001",
        "started_at": "2026-09-27 02:39:43",
    },
    "pending": [
        {
            "task_id": "t1",
            "activity_id": "a1",
            "person": "op002",
            "operator": "OP-002",
            "task_type": 1,
        }
    ],
}

_HISTORY = {
    "action": 1,
    "action_name": "agree",
    "task": "t1",
    "opinion": "",
    "person": "op001",
    "operator": "OP-001",
    "name": "操作员甲",
    "at": "2026-09-27 02:40:04",
}

_TASK = {
    "task_id": "t1",
    "type": "qm_product_check",
    "biz": "QM04",
    "id": 1,
    "code": "QMPR202609290001",
    "task_type": 1,
    "activity_id": "a1",
    "from": "审批人乙",
    "created_at": "2026-09-27 02:39:43",
}


def _gl_key(payload: dict) -> dict:
    return {
        "ok": True,
        "period": payload.get("period", 9),
        "sign": payload.get("sign", "转"),
        "no": payload.get("no", 1),
        "state": {"void": False, "checker": "", "cashier": "", "posted": False},
    }


def _gl_deleted(payload: dict) -> dict:
    data = _gl_key(payload)
    data.pop("state")
    data["deleted"] = True
    return data


def _gl_loaded(payload: dict) -> dict:
    voucher = {"period": payload["period"], "sign": payload["sign"], "no": payload["no"], "date": "2026-09-27"}
    voucher.update({"maker": "张三", "checker": "", "posted": False, "void": False, "source_system": "GL"})
    line = {"entry": 1, "account": "100201", "digest": "付款", "debit": "0", "credit": "1.00"}
    line["cash_flow"] = [{"item": "07", "debit": "0", "credit": "1.00"}]
    return {"ok": True, "voucher": voucher, "lines": [line]}


def _gl_listed(_payload: dict) -> dict:
    item = {"period": 9, "sign": "转", "no": 1, "date": "2026-09-27", "maker": "张三", "debit_total": "1.00"}
    item.update({"checker": "", "cashier": "", "posted": False, "void": False, "lines": 2})
    return {"ok": True, "items": [item], "next": "9|转|1"}


_GL_BUILDERS = {f"/v1/gl/vouchers/{op}": _gl_key for op in ("create", "update", "void", "unvoid", "verify")}
_GL_BUILDERS.update({f"/v1/gl/vouchers/{op}": _gl_key for op in ("unverify", "sign", "unsign")})


def _written_off(payload: dict) -> dict:
    # 应收 / 应付核销（test_co_writeoff）：按请求回显，余额是假的。
    receipt = payload["receipt"]
    items = [
        {"type": item["type"], "id": item["id"], "line_id": item.get("line_id"), "amount": item["amount"], "remaining": 0}
        for item in payload["items"]
    ]
    head = {"type": receipt["type"], "id": receipt["id"], "line_id": receipt.get("line_id") or 7, "remaining": 1.5}
    return {"ok": True, "cancel_no": "HXAR0000000000001", "date": payload["date"], "receipt": head, "items": items}


def _unwritten(payload: dict) -> dict:
    # 取消核销（test_co_writeoff）：回显核销号，单据是假的。
    line = {"line_id": 7, "amount": 1, "remaining": 2.5}
    receipt = {"type": "ar_receipt", "id": 5, "line_id": 7, "code": "SK1", "remaining": 2.5, "lines": [line]}
    items = [{"type": "sale_invoice", "id": 9, "line_id": 11, "code": "SO1", "amount": 1, "remaining": 1, "memo": "x"}]
    return {"ok": True, "cancel_no": payload["cancel_no"], "flag": payload["flag"], "receipt": receipt, "items": items}


def _auto_written(payload: dict) -> dict:
    # 自动核销（test_co_writeoff_auto）：一批，按请求回显 flag、partner；dry_run 时回计划。
    head = {"ok": True, "flag": payload["flag"], "partner": payload["partner"], "total": 1}
    receipt = {"type": "ar_receipt", "id": 5, "line_id": 7, "code": "SK1", "remaining": 1.5}
    target = {"type": "sale_invoice", "id": 9, "line_id": 11, "code": "SO1", "amount": 1}
    if payload.get("dry_run"):
        return {**head, "dry_run": True, "plan": [{"receipt": receipt, "targets": [target], "amount": 1}]}
    batch = {"cancel_no": "HXAR0000000000002", "receipt": receipt, "items": [{**target, "remaining": 0}], "amount": 1}
    return {**head, "batches": [batch]}


def _resolved(payload: dict) -> dict:
    # 档案名称解析（test_co_resolve）：每项都没找到。
    results = [{"archive": item["archive"], "q": item["q"], "status": "none"} for item in payload["items"]]
    return {"ok": True, "results": results}


EXTRA_BUILDERS = {
    **_GL_BUILDERS,
    "/v1/gl/vouchers/load": _gl_loaded,
    "/v1/gl/vouchers/list": _gl_listed,
    "/v1/gl/vouchers/delete": _gl_deleted,
    # 应收 / 应付核销（test_co_writeoff）。
    "/v1/arap/writeoff": _written_off,
    "/v1/arap/writeoff/cancel": _unwritten,
    "/v1/arap/writeoff/auto": _auto_written,
    # 档案名称解析（test_co_resolve）。
    "/v1/archives/resolve": _resolved,
}

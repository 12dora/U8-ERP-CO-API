"""假桥对客户主数据专用写入（customer_person / customer_fields / customer_address 及其增删）、
历史发货单表头修正和销售订单表头自定义项写入的应答，以及幂等键执行判定（idempotency/status）的应答，
并入 test_co_gate._BUILDERS。"""


def _arc_customer_person(payload: dict) -> dict:
    return {"ok": True, "code": payload["code"], "before": None, "after": payload.get("person")}


def _arc_customer_fields(payload: dict) -> dict:
    return {"ok": True, "code": payload["code"], "changed": True, "before": {}, "after": dict(payload.get("fields", {}))}


def _arc_customer_address(payload: dict) -> dict:
    new = payload["fields"].get("code", payload["address"])
    return {
        "ok": True,
        "code": payload["code"],
        "address": payload["address"],
        "new_address": new,
        "changed": True,
        "before": [],
        "after": [],
    }


def _arc_customer_address_rows(payload: dict) -> dict:
    return {
        "ok": True,
        "code": payload["code"],
        "address": payload["address"],
        "changed": True,
        "before": [],
        "after": [],
    }


def _arc_customer_invoice_company(payload: dict) -> dict:
    return {"ok": True, "code": payload["code"], "changed": True, "before": [], "after": []}


def _arc_person_operator(payload: dict) -> dict:
    return {
        "ok": True,
        "person": payload["person"],
        "user": payload["user"],
        "linked": payload["action"] == "link",
    }


def _arc_person_salesperson(payload: dict) -> dict:
    return {
        "ok": True,
        "archive": "person",
        "code": payload["code"],
        "salesperson": payload["salesperson"],
        "changed": True,
    }


def _voucher_head_fix(payload: dict) -> dict:
    return {
        "ok": True,
        "type": payload["type"],
        "id": payload["id"],
        "code": "FH0001",
        "changed": True,
        "before": dict(payload["expect"]),
        "after": dict(payload["fields"]),
        "downstream": [],
    }


def _voucher_so_defines(payload: dict) -> dict:
    return {
        "ok": True,
        "type": payload["type"],
        "id": payload["id"],
        "code": "SO0001",
        "changed": True,
        "current": dict(payload["fields"]),
        "ufts": "0x00000000000A1B2C",
    }


def _voucher_change(payload: dict) -> dict:
    """已审核单据变更：响应同修改（CoUpdateOut）。"""
    state = {"verified": True, "verifier": "张三", "verified_at": "2026-09-27T00:00:00"}
    return {"ok": True, "type": payload["type"], "id": payload["id"], "code": "0000000001", "state": state, "lines": 2}


def _voucher_position_clear(payload: dict) -> dict:
    return {"ok": True, "type": payload["type"], "id": payload["id"], "code": "0000000001", "cleared": 1}


CUSTOMER_BUILDERS = {
    "/v1/vouchers/position_clear": _voucher_position_clear,
    "/v1/archives/customer_person": _arc_customer_person,
    "/v1/archives/customer_fields": _arc_customer_fields,
    "/v1/archives/customer_address": _arc_customer_address,
    "/v1/archives/customer_address_add": _arc_customer_address_rows,
    "/v1/archives/customer_address_delete": _arc_customer_address_rows,
    "/v1/archives/customer_invoice_company_add": _arc_customer_invoice_company,
    "/v1/archives/customer_invoice_company_delete": _arc_customer_invoice_company,
    "/v1/archives/customer_invoice_company": _arc_customer_invoice_company,
    "/v1/archives/person_salesperson": _arc_person_salesperson,
    "/v1/archives/person_operator": _arc_person_operator,
    "/v1/vouchers/head_fix": _voucher_head_fix,
    "/v1/vouchers/so_defines": _voucher_so_defines,
    "/v1/vouchers/change": _voucher_change,
    # 幂等键执行判定（test_co_idem_status）。
    "/v1/idempotency/status": lambda _payload: {"ok": True, "state": "not_executed", "fenced": True},
}

"""假桥对应收 / 应付制单、取消制单、凭证重做的应答（test_co_arap_voucher、test_co_arap_voucher_redo），
并入 test_co_gate._BUILDERS。"""


def _vouchered(payload: dict) -> dict:
    # 应收 / 应付制单（test_co_arap_voucher）：按请求回显，凭证是假的。
    no = int(payload.get("no") or 172)
    voucher = {"year": 2026, "period": 9, "sign": "转", "no": no, "num": f"转-{no:04d}", "date": "2026-09-24"}
    lines = [
        {"entry": 1, "account": "112201", "digest": "销售", "debit": 113, "credit": 0, "customer": "C001"},
        {"entry": 2, "account": "6001", "digest": "销售", "debit": 0, "credit": 100, "item_class": "ch", "item": "A"},
        {"entry": 3, "account": "222101", "digest": "销售", "debit": 0, "credit": 13, "memo": "x"},
    ]
    head = {"ok": True, "flag": payload["flag"], "type": payload["type"], "id": payload.get("id", 0), "code": "SO1"}
    pz = payload["flag"] + "0000000000001"
    return {**head, "pz_id": pz, "making_system": payload["flag"], "voucher": voucher, "lines": lines}


def _unvouchered(payload: dict) -> dict:
    # 取消制单（test_co_arap_voucher）：回显外部业务号。
    voucher = {"year": 2026, "period": 9, "sign": "转", "no": 172}
    return {"ok": True, "flag": payload["flag"], "pz_id": payload["pz_id"], "deleted": True, "voucher": voucher}


def _revouchered(payload: dict) -> dict:
    # 应收凭证重做（test_co_arap_voucher_redo）：回显外部业务号，凭证是假的；预演另带 dry_run、mode；
    # repair 的 after 同 before。
    voucher = {"year": 2026, "period": 9, "sign": "转", "no": 172, "num": "转-0172", "date": "2026-09-24", "pz_id": payload["pz_id"]}
    row = {"inid": 1, "account": "112201", "digest": "销售", "debit": 113, "credit": 0, "qty": 0, "customer": "C900001"}
    after = [row, {"inid": 2, "account": "6001", "digest": "销售", "debit": 0, "credit": 113, "qty": 5, "item": "A"}]
    line = {"id": 101, "inv_code": "A", "inv_name": "存货甲", "amount": 100}
    bills = [{"type": "sale_invoice", "id": 1, "code": "SV001", "vouch_type": "26", "digest": "销售", "lines": [line]}]
    head = {"ok": True, "flag": payload["flag"], "type": payload["type"], "pz_id": payload["pz_id"], "voucher": voucher}
    view = {"bills": bills, "current_accounts": {"101": "600101"}, "before": [row], "rows_hash": "a" * 64}
    body = {**head, **view, "hand_edited": False, "reset_lines": [], "reset_digest_lines": [], "repaired": False, "needs_repair": False, "memo": "x"}
    if payload.get("repair"):
        body = {**body, "after": [row], "after_hash": "a" * 64}
    else:
        body = {**body, "after": after, "after_hash": "b" * 64}
    if payload.get("rebuild"):
        body = {**body, "rebuild": True}
    if payload.get("dry_run"):
        return {**body, "dry_run": True, "mode": "validate"}
    return body


ARAP_VOUCHER_BUILDERS = {
    "/v1/arap/voucher": _vouchered,
    "/v1/arap/voucher/delete": _unvouchered,
    "/v1/arap/voucher/redo": _revouchered,
}

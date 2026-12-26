"""复合写入连带的写入，与桥 WriteClass.Implied（SaleOutJointImplied + 取消制单连带弃审）同一份内容。

写入策略（第 1 到 6 步、sameMonth）和只读例外都按「单独发这几条请求」判定：主请求和连带的每一条都要放行。
销售出库单复合修改（vouchers/update type=sale_out）：带 dispatch 时连带发货单变更（vouchers/change），
reverify: true 时连带出库单弃审与审核，unverify: true 时只有出库单弃审。
删除限额领料单（vouchers/delete type=limit_issue）：连带删除它生成的材料出库单。参照限额领料单生成材料出库单：可能连带结束上一轮（审核）。
连带删除哪些材料出库单由桥在删除的事务里查，请求体不带主键。
取消制单带 with_arap_unverify: true（arap/voucher/delete）：连带对应发票类型的应收 / 应付弃审（vouchers/verify action=arap_unverify）。
"""

from __future__ import annotations

UPDATE = "co:vouchers/update"
VOUCHER_DELETE = "co:arap/voucher/delete"
GENERATE = "co:vouchers/generate"
DELETE = "co:vouchers/delete"
LIMIT_ISSUE = "limit_issue"
WITH_ARAP_UNVERIFY = "with_arap_unverify"
# (触发键, 单据类型, 审计动作, 请求体 action 或 None)
IMPLIED: tuple[tuple[str, str, str, str | None], ...] = (
    ("dispatch", "dispatch", "co:vouchers/change", None),
    ("reverify", "sale_out", "co:vouchers/verify", "unverify"),
    ("reverify", "sale_out", "co:vouchers/verify", "verify"),
    ("unverify", "sale_out", "co:vouchers/verify", "unverify"),
)
# 派生请求体从原请求照抄的信封字段（组合写入的步骤也用它补齐信封）。
ENVELOPE_COPY = ("acc", "operator", "date", "year")


def _limit(action: str, payload: dict) -> list[tuple[str, dict]]:
    if action == DELETE and payload.get("type") == LIMIT_ISSUE:
        route, more = DELETE, {"type": "material_out"}
    elif action == GENERATE and (payload.get("type"), payload.get("source_type")) == ("material_out", LIMIT_ISSUE):
        route, more = "co:vouchers/verify", {"type": LIMIT_ISSUE, "action": "verify", "id": payload.get("id")}
    else:
        return []
    one = {name: payload[name] for name in ENVELOPE_COPY if name in payload}
    return [(route, {**one, **more})]


def implied(action: str, payload: dict) -> list[tuple[str, dict]]:
    """(审计动作, 单独发时的请求体) 列表；请求体带 acc、operator、date、year、type（销售出库单另带 id），有 action 的另带 action。"""
    if action == VOUCHER_DELETE:
        if payload.get(WITH_ARAP_UNVERIFY) is not True:
            return []
        one = {name: payload[name] for name in ENVELOPE_COPY if name in payload}
        one["type"] = payload.get("type") if isinstance(payload.get("type"), str) else ""
        one["action"] = "arap_unverify"
        return [("co:vouchers/verify", one)]
    if action in (DELETE, GENERATE):
        return _limit(action, payload)
    if action != UPDATE or payload.get("type") != "sale_out":
        return []
    found: list[tuple[str, dict]] = []
    for key, kind, route, verb in IMPLIED:
        raw = payload.get(key)
        disp = raw if key == "dispatch" and isinstance(raw, dict) else None
        if disp is None and raw is not True:
            continue
        one = {name: payload[name] for name in ENVELOPE_COPY if name in payload}
        one["type"] = kind
        one["id"] = disp.get("id") if disp is not None else payload.get("id")
        if disp is not None and disp.get("ddate") is not None:
            one["head"] = {"ddate": disp["ddate"]}
        if verb is not None:
            one["action"] = verb
            if "head" in payload:
                one["head"] = payload["head"]
        found.append((route, one))
    return found

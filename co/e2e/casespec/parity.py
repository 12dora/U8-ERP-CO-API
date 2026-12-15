"""新建或生成销售单据后的一致性核对：用桥的只读路由 vouchers/parity 复查本用例刚建的销售订单、发货单、退货单、销售发票。

steps 里的新建、生单步骤成功后登记单据（note_created），runner.walk 在每个步骤成功后核对（verdict）；
自定义步骤（stock_plus._Run、srcless、sale_return_so）在建单后、清理前调用同一入口核对。
有违规或刚建的单据出现在 missing 就判用例失败，说明以「parity」开头。桥没有这条路由（404，老版本通道）时跳过并提示一次，不判失败。
预演（dry_run）不会真建单据，不登记。
"""

from __future__ import annotations

import sys
from collections.abc import Callable

from co.client.u8co_client import U8CoError
from co.e2e.casespec.env import Env

PARITY = "/v1/vouchers/parity"
CREATE_ROUTES = frozenset({"/v1/vouchers/create", "/v1/vouchers/generate"})
LABELS = {
    "sale_order": "销售订单",
    "dispatch": "发货单",
    "sale_return": "退货单",
    "sale_invoice": "销售发票",
}
# 桥一次最多核对的单据数。
MAX_IDS = 200
# 说明里最多列出的违规条数。
SHOW = 3
_NOTICE = "桥没有 vouchers/parity 路由，跳过一致性核对"
_warned = False


def _ids(payload: dict) -> list[int]:
    found: list[int] = []
    extra = payload.get("ids")
    for raw in [payload.get("id")] + (list(extra) if isinstance(extra, list) else []):
        text = str(raw) if type(raw) in (int, str) else ""
        if text.isdigit() and int(text) > 0 and int(text) not in found:
            found.append(int(text))
    return found


def note_created(env: Env, route: str, fields: dict, status: int, payload: dict) -> None:
    """步骤成功新建或生成了销售订单、发货单、发票时，登记 (类型, id)，等步骤后核对。"""
    kind = fields.get("type")
    if status != 200 or route not in CREATE_ROUTES or kind not in LABELS:
        return
    docs = getattr(env, "parity_docs", None)
    if docs is None or fields.get("dry_run") or payload.get("dry_run"):
        return
    for doc in _ids(payload):
        docs.append((kind, doc))


def _one(kind: str, item: dict) -> list[str]:
    label = LABELS[kind] + " " + str(item.get("code") or item.get("id") or "")
    lines = []
    for bad in item.get("violations") or []:
        where = f"{bad.get('column', '')}（行 {bad['row']}）" if bad.get("row") else str(bad.get("column", ""))
        lines.append(f"{label.strip()} {bad.get('rule', '')} {where} 应为 {bad.get('expected', '')}，实际 {bad.get('actual', '')}")
    return lines


def explain(kind: str, payload: dict) -> list[str]:
    """parity 响应里的违规与缺失单据，逐条一句话。"""
    lines: list[str] = []
    for item in payload.get("items") or []:
        if isinstance(item, dict):
            lines.extend(_one(kind, item))
    for doc in payload.get("missing") or []:
        lines.append(f"{LABELS[kind]} {doc} 缺失（vouchers/parity 返回 missing）")
    return lines


def _summary(lines: list[str]) -> str:
    text = "；".join(lines[:SHOW])
    more = len(lines) - SHOW
    return "parity：" + text + (f"；另有 {more} 处" if more > 0 else "")


def _by_kind(docs: list[tuple[str, int]]) -> dict[str, list[int]]:
    grouped: dict[str, list[int]] = {}
    for kind, doc in docs:
        if doc not in grouped.setdefault(kind, []):
            grouped[kind].append(doc)
    return grouped


def verdict(env: Env, auth: Callable[[Env], dict]) -> str:
    """核对并清空待核对的单据。没有违规或跳过返回空串，否则返回失败说明（以 parity 开头）。"""
    global _warned
    docs = getattr(env, "parity_docs", None)
    if not docs:
        return ""
    pending, docs[:] = list(docs), []
    lines: list[str] = []
    for kind, ids in _by_kind(pending).items():
        for start in range(0, len(ids), MAX_IDS):
            fields = dict(auth(env), type=kind, ids=ids[start : start + MAX_IDS])
            try:
                payload = env.client.call(PARITY, fields)
            except U8CoError as exc:
                if exc.status == 404:
                    if not _warned:
                        _warned = True
                        print(_NOTICE, file=sys.stderr)
                    return ""
                return f"parity：核对没有完成（{exc.status} {exc.code}）"
            lines.extend(explain(kind, payload))
    return _summary(lines) if lines else ""

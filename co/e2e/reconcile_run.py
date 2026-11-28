"""对账的单项执行：一个配对（我们的路由 + U8 报表组件）或一个内部核对。只读（预演除外，见 reconcile_internal）。

错误只记 HTTP 状态和错误码，不记桥的消息原文（消息里可能带编码等业务数据）。
"""

from __future__ import annotations

from typing import Any, Callable

from co.client.u8co_errors import U8CoError
from co.e2e.reconcile_compare import ERROR, SKIPPED, evaluate
from co.e2e.reconcile_fetch import Fetched, Link, TooBig, walk_route, walk_uap
from co.e2e.reconcile_internal import RUNNERS
from co.e2e.reconcile_model import Ctx, Internal, Pair


def _head(pair: Pair) -> dict[str, Any]:
    return {"id": pair.id, "title": pair.title, "route": pair.route, "report": pair.report, "view": pair.view,
            "family": pair.family, "internal": False}


def _side(fn: Callable[[], Fetched], label: str) -> tuple[Fetched | None, str]:
    try:
        return fn(), ""
    except TooBig as exc:
        return None, label + "：too_big（" + str(exc) + "）"
    except U8CoError as exc:
        return None, f"{label}：{exc.status} {exc.code}"
    except ValueError as exc:
        return None, label + "：请求无效（" + str(exc)[:120] + "）"


def _sides(ours: Fetched | None, u8: Fetched | None) -> dict[str, Any]:
    out: dict[str, Any] = {
        "timing": {"ours_ms": ours.ms if ours else None, "u8_ms": u8.ms if u8 else None,
                   "u8": dict(u8.timing) if u8 else {}},
        "pages": {"ours": ours.pages if ours else None, "u8": u8.pages if u8 else None},
    }
    if u8 is not None:
        out["cache_hit"] = u8.cache_hit
        out["u8_columns"] = len(u8.columns)
    return out


def run_pair(link: Link, pair: Pair, ctx: Ctx) -> dict:
    out = _head(pair)
    missing = [name for name in pair.needs if not ctx.sample(name)]
    if missing:
        # 账套里没有这类样本（例如没有现金科目）不是路由的问题：记 skipped，不算失败。
        out.update(status=SKIPPED, reason="缺少样本 " + "、".join(missing) + "（账套没有可用的样本，或用 --set 指定）")
        return out
    ours, ours_err = _side(lambda: walk_route(link, pair.route, pair.params(ctx), pair.items), "我们的路由")
    u8, u8_err = _side(lambda: walk_uap(link, pair.report, pair.view, pair.filters(ctx)), "U8 报表")
    out.update(_sides(ours, u8))
    if ours is None:
        out.update(status=ERROR, reason="；".join(part for part in (ours_err, u8_err) if part))
        if u8 is not None:
            out["readonly"] = evaluate(pair, {"first": {}, "items": []}, _u8_doc(u8, ctx))["readonly"]
        return out
    if u8 is None:
        out.update(status=ERROR, reason=u8_err)
        return out
    out.update(evaluate(pair, {"first": ours.first, "items": ours.items}, _u8_doc(u8, ctx)))
    return out


def _u8_doc(u8: Fetched, ctx: Ctx) -> dict:
    return {"columns": u8.columns, "rows": u8.items, "readonly_check": u8.readonly_check,
            "first": ctx.period.first, "last": ctx.period.last}


def run_internal(link: Link, item: Internal, ctx: Ctx, dry_cap: int) -> dict:
    out: dict[str, Any] = {"id": item.id, "title": item.title, "routes": list(item.routes), "internal": True,
                           "note": item.note}
    runner = RUNNERS[item.kind]
    try:
        detail = runner(link, ctx.period, dry_cap)
    except TooBig as exc:
        out.update(status=ERROR, reason="too_big（" + str(exc) + "）")
        return out
    except U8CoError as exc:
        out.update(status=ERROR, reason=f"{exc.status} {exc.code}")
        return out
    out["status"] = detail.pop("status")
    out["timing"] = detail.pop("timing", {})
    out["detail"] = detail
    return out

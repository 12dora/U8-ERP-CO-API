"""现存量数据源（sources 含 stock）：类型 current_stock，读桥的 stock/current（只读 SQL，不登录 U8）。

- 事件种类 created、modified、deleted；键和事件的 id 是现存量行主键，code 是存货编码。
- 每轮按水位取 changed_since 之后的行，与快照比对。两轮之间的多次变化合并成一条事件；
  只有行版本变了、状态（见 _IDENTITY、_AMOUNTS）没变的行不发事件。数量变为 0 的行照常发 modified。
- 删掉的行不出现在增量里：按 delete_scan_minutes 整表读一遍（只留行主键），快照里有、表里没有的发 deleted。
  行主键缺失、不是整数或重复时整轮作废。首轮已读整表，记为扫描过。
- 首轮只记快照（backfill_events 见 SourceContext 的约定）。水位倒退（库被还原）时整表重读，与全部快照比对，并记告警。
- 整表一行都没读到而快照非空时没有逐行确认的路由，按出错处理，不发 deleted。
"""

from __future__ import annotations

import logging
from collections.abc import Callable, Collection, Iterator, Mapping, Sequence
from dataclasses import dataclass
from typing import Any

from u8co_events.diff import Scope
from u8co_events.entities import EntityCommit, EntityEvent, EntitySnap
from u8co_events.source import BridgeContractError, SourceContext, StopRequested, make_event

log = logging.getLogger("u8co_events")

# 指明是哪一行；空值省略。
_IDENTITY = (
    "wh_code", "inv_code", "batch", "free1", "free2", "free3", "free4", "free5", "free6", "free7", "free8", "free9",
    "free10", "vmi_ven_code", "so_type", "so_line",
)
# 数量和状态，总是给出。
_AMOUNTS = (
    "qty", "qty_aux", "qty_frozen", "qty_pending_in", "qty_trans_in", "qty_pending_out", "qty_trans_out",
    "qty_available", "stopped",
)


def state_of(item: Mapping[str, Any]) -> dict[str, Any]:
    state = {name: item[name] for name in _IDENTITY if item.get(name) not in (None, "")}
    state.update({name: item.get(name) for name in _AMOUNTS})
    return state


def row_id_of(item: Mapping[str, Any]) -> int:
    row_id = item.get("id")
    if isinstance(row_id, bool) or not isinstance(row_id, int) or not 1 <= row_id <= 2147483647:
        raise BridgeContractError("现存量行的 id 不是正整数")
    return row_id


def collect_keys(seen: set[str], items: Sequence[Mapping[str, Any]]) -> None:
    """把一批行的主键加进 seen。"""
    for item in items:
        key = str(row_id_of(item))
        if key in seen:
            raise BridgeContractError(f"现存量整表读取出现重复的行 {key}")
        seen.add(key)


def snap_of(item: Mapping[str, Any]) -> EntitySnap:
    row_id, ufts = row_id_of(item), item.get("ufts")
    if not isinstance(ufts, str) or not ufts.isdigit():
        raise BridgeContractError(f"现存量行 {row_id} 的 ufts 不是十进制字符串")
    code = item.get("inv_code")
    return EntitySnap(
        key=str(row_id),
        fingerprint=ufts,
        state=state_of(item),
        doc_id=row_id,
        code=None if code is None else str(code),
    )


def changes(
    scope: Scope, items: Sequence[Mapping[str, Any]], known: Mapping[str, EntitySnap], emit_created: bool
) -> tuple[list[EntitySnap], list[EntityEvent]]:
    """一批行对比已知快照，返回（要写入的快照，事件）。"""
    upserts: list[EntitySnap] = []
    events: list[EntityEvent] = []
    for item in items:
        curr = snap_of(item)
        prev = known.get(curr.key)
        if prev == curr:
            continue
        upserts.append(curr)
        if prev is None:
            if emit_created:
                events.append(make_event(scope, "created", None, curr))
        elif dict(prev.state) != dict(curr.state):
            events.append(make_event(scope, "modified", prev, curr))
    return upserts, events


def missing(seen: set[str], known: Collection[str]) -> list[str]:
    """seen 是整表的主键。快照里有、整表里没有的主键。"""
    if not seen and known:
        raise BridgeContractError(f"现存量整表读取为空而快照有 {len(known)} 行，疑似账套或权限问题，未发删除事件")
    return sorted((key for key in known if key not in seen), key=int)


def removals(scope: Scope, gone: Sequence[str], known: Mapping[str, EntitySnap]) -> list[EntityEvent]:
    return [make_event(scope, "deleted", known[key], None) for key in gone]


@dataclass(frozen=True)
class _Read:
    """一轮读到的行和查询前的水位。"""

    items: list[dict[str, Any]]
    watermark: str


class StockSource:
    def __init__(self, ctx: SourceContext) -> None:
        self._ctx = ctx

    def poll(self, scope: Scope) -> None:
        ctx = self._ctx
        mark = ctx.store.watermark(scope.acc, scope.type)
        read = self._read(scope.acc, mark or "")
        reset = mark is not None and int(read.watermark) < int(mark)
        if reset:
            read = self._read(scope.acc, "")
        if reset or mark is None:
            known = ctx.store.all_entity_snaps(scope.acc, scope.type)
        else:
            known = ctx.store.entity_snaps(scope.acc, scope.type, [str(item.get("id")) for item in read.items])
        emit = mark is not None or (
            ctx.cfg.backfill_events and ctx.store.backfill_allowed(scope.acc, scope.type)
        )
        upserts, events = changes(scope, read.items, known, emit)
        gone: list[str] = []
        note = None
        if reset:
            seen: set[str] = set()
            collect_keys(seen, read.items)
            gone = missing(seen, known)
            events += removals(scope, gone, known)
            note = f"{mark}->{read.watermark}"
            log.error("账套 %s %s 水位倒退（%s），整表重新对比", scope.acc, scope.type, note)
        ctx.store.commit_entities(
            scope,
            EntityCommit(
                upserts, gone, events, watermark=read.watermark, scanned=reset or mark is None, reset_note=note
            ),
        )

    def scan(self, scope: Scope) -> None:
        """只找删掉的行。数量变化由 poll 按水位发，这里不比对内容。"""
        store = self._ctx.store
        seen: set[str] = set()
        self._walk(scope.acc, "", lambda items: collect_keys(seen, items))
        gone = missing(seen, store.entity_keys(scope.acc, scope.type))
        events = removals(scope, gone, store.entity_snaps(scope.acc, scope.type, gone))
        store.commit_entities(scope, EntityCommit(deleted=gone, events=events, polled=False, scanned=True))

    def _read(self, acc: str, since: str) -> _Read:
        items: list[dict[str, Any]] = []
        watermark = self._walk(acc, since, items.extend)
        return _Read(items, watermark)

    def _walk(self, acc: str, since: str, take: Callable[[list[dict[str, Any]]], None]) -> str:
        """逐页读，每页的行交给 take；返回第一页的水位。"""
        watermark = ""
        for response in self._pages(acc, since):
            # 水位只认第一页的：桥在查询前取，之后的变化下一轮还能看到；缺了它整轮作废，不能用后面页的。
            if not watermark:
                watermark = str(response.get("watermark") or "")
                if not watermark.isdigit():
                    raise BridgeContractError("现存量响应缺少十进制 watermark")
            take(response["items"])
        return watermark

    def _pages(self, acc: str, since: str) -> Iterator[dict[str, Any]]:
        after: int | None = None
        while True:
            if self._ctx.stopping():
                raise StopRequested("读现存量途中收到停止信号")
            fields = {"changed_since": since, "after": after, "limit": self._ctx.cfg.page_limit}
            response = self._ctx.lister.list_stock(acc, fields)
            if not isinstance(response.get("items"), list):
                raise BridgeContractError("现存量响应缺少 items")
            yield response
            following = response.get("next")
            if following is None:
                return
            if isinstance(following, bool) or not isinstance(following, int) or following <= (after or 0):
                raise BridgeContractError("现存量响应的 next 没有前进")
            after = following


def build(ctx: SourceContext) -> StockSource:
    return StockSource(ctx)

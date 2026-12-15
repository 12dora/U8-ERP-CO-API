"""组合模式（--compose / --compose-negative）的报告汇总、运行判定与 Markdown 渲染。纯函数。"""

from __future__ import annotations

from collections.abc import Mapping, Sequence
from typing import Any

_CALL_TABLE_CAP = 200
_PROBLEM_CAP = 5


def _new_bucket(key: tuple[str, str, str]) -> dict[str, Any]:
    return {
        "route": key[0],
        "type": key[1],
        "op": key[2],
        "total_calls": 0,
        "composite_calls": 0,
        "standalone_calls": 0,
        "code_mismatches": 0,
        "negative_checks": 0,
        "negative_failures": 0,
        "negative_unproven": 0,
    }


def _tally_negative(item: dict[str, Any], row: Mapping[str, Any]) -> None:
    if not row.get("negative_checked"):
        return
    item["negative_checks"] += 1
    outcome = row.get("negative_ok")
    if outcome is False:
        item["negative_failures"] += 1
    elif outcome is None:
        item["negative_unproven"] += 1


def summarize_calls(calls: Sequence[Mapping[str, Any]]) -> list[dict[str, Any]]:
    """按 (route, type, op) 汇总组合调用次数、与单调期望不同的失败次数及回滚证明次数。"""
    buckets: dict[tuple[str, str, str], dict[str, Any]] = {}
    for row in calls:
        key = (str(row.get("route") or ""), str(row.get("type") or ""), str(row.get("op") or ""))
        item = buckets.setdefault(key, _new_bucket(key))
        item["total_calls"] += 1
        item["composite_calls" if row.get("composite") else "standalone_calls"] += 1
        if row.get("code_mismatch"):
            item["code_mismatches"] += 1
        _tally_negative(item, row)
    return [buckets[key] for key in sorted(buckets)]


def _row_tag(row: Mapping[str, Any]) -> str:
    case = str(row.get("case") or "")
    route = str(row.get("route") or "")
    return f"{case}:{route}" if case else route


def _clip(title: str, items: list[str]) -> str:
    shown = "；".join(items[:_PROBLEM_CAP])
    more = f" 等 {len(items)} 处" if len(items) > _PROBLEM_CAP else ""
    return f"{title}：{shown}{more}"


def _negative_problem(row: Mapping[str, Any], tag: str) -> tuple[str, str] | None:
    leaks = row.get("rollback_leak")
    if leaks:
        return "leak", f"{tag}（{'、'.join(str(x) for x in leaks)}）"
    if not row.get("negative_checked"):
        return None
    if row.get("negative_ok") is False:
        return "neg_fail", f"{tag}（{row.get('code') or 'rollback_proof_failed'}）"
    if row.get("negative_ok") is None:
        return "unproven", f"{tag}（{row.get('rollback_unproven') or '未校验'}）"
    return None


def _classify_problem(row: Mapping[str, Any]) -> tuple[str, str] | None:
    tag = _row_tag(row)
    found = _negative_problem(row, tag)
    if found is not None:
        return found
    if row.get("composite") and row.get("code_mismatch"):
        return "mismatch", f"{tag}（{row.get('status')} {row.get('code') or ''}）"
    return None


def compose_verdict_problems(compose: Mapping[str, Any] | None) -> list[str]:
    """从组合模式报告中提取须令本次运行判 FAIL 的问题列表（回滚泄漏、未证实、证明失败、码不符）。"""
    if not isinstance(compose, Mapping):
        return []
    groups: dict[str, list[str]] = {"leak": [], "neg_fail": [], "unproven": [], "mismatch": []}
    for row in compose.get("calls") or []:
        if not isinstance(row, Mapping):
            continue
        found = _classify_problem(row)
        if found is not None:
            groups[found[0]].append(found[1])
    labels = (
        ("leak", "组合回滚泄漏"),
        ("neg_fail", "组合回滚证明失败"),
        ("unproven", "组合回滚未证实"),
        ("mismatch", "组合响应码不符"),
    )
    return [_clip(title, groups[key]) for key, title in labels if groups[key]]


def _cell(value: object) -> str:
    return str(value if value is not None else "").replace("|", "/").replace("\n", " ")


def _summary_lines(summary: Sequence[Mapping[str, Any]], negative: bool) -> list[str]:
    if not summary:
        return ["- （没有记录到写调用）"]
    tail_head = " 回滚证明 | 回滚失败 | 回滚未校验 |" if negative else ""
    tail_sep = " --- | --- | --- |" if negative else ""
    lines = [
        "| 路由 | 类型 | 操作 | 总调用 | 组合 | 码不符 |" + tail_head,
        "| --- | --- | --- | --- | --- | --- |" + tail_sep,
    ]
    for row in summary:
        cells = [row.get("route"), row.get("type"), row.get("op"), row.get("total_calls"), row.get("composite_calls"), row.get("code_mismatches")]
        if negative:
            cells.extend([row.get("negative_checks", 0), row.get("negative_failures", 0), row.get("negative_unproven", 0)])
        lines.append("| " + " | ".join(_cell(item) for item in cells) + " |")
    return lines


def _neg_label(row: Mapping[str, Any]) -> str:
    if not row.get("negative_checked"):
        return ""
    outcome = row.get("negative_ok")
    if outcome is True:
        return "通过"
    return "失败" if outcome is False else "未校验"


def _call_row_line(row: Mapping[str, Any], negative: bool) -> str:
    cells = [
        row.get("case"),
        row.get("route"),
        row.get("type"),
        row.get("op"),
        "是" if row.get("composite") else "否",
        row.get("status"),
        row.get("code") or "",
        "是" if row.get("code_mismatch") else "",
    ]
    if negative:
        cells.append(_neg_label(row))
    return "| " + " | ".join(_cell(item) for item in cells) + " |"


def _call_lines(calls: Sequence[Mapping[str, Any]], negative: bool) -> list[str]:
    if not calls:
        return []
    head = "| 用例 | 路由 | 类型 | 操作 | 组合 | 状态 | 码 | 码不符 |" + (" 回滚证明 |" if negative else "")
    sep = "| --- | --- | --- | --- | --- | --- | --- | --- |" + (" --- |" if negative else "")
    lines = ["", "### 逐次写调用", head, sep]
    lines.extend(_call_row_line(row, negative) for row in calls[:_CALL_TABLE_CAP])
    if len(calls) > _CALL_TABLE_CAP:
        lines.append(f"- 其余 {len(calls) - _CALL_TABLE_CAP} 条见 report.json")
    return lines


def _section_header(compose: Mapping[str, Any], negative: bool) -> list[str]:
    label = "--compose-negative（含回滚证明）" if negative else "--compose"
    lines = ["", "## 组合模式", f"模式：{label}"]
    reads = compose.get("read_calls")
    if isinstance(reads, int) and reads > 0:
        lines.append(f"只读/非写跳过调用：{reads} 次")
    skipped = list(compose.get("skipped_tables") or [])
    if skipped:
        lines.append("超过行上限的大表：" + "、".join(str(item) for item in skipped))
    return lines


def render_compose_section(compose: Mapping[str, Any] | None) -> list[str]:
    """渲染报告中的「组合模式」一节；未开启（None）时返回空列表。"""
    if not isinstance(compose, Mapping) or not compose:
        return []
    negative = str(compose.get("mode") or "compose") == "negative"
    lines = _section_header(compose, negative)
    lines.extend(["", "### 按 (route, type, op) 汇总"])
    lines.extend(_summary_lines(list(compose.get("summary") or []), negative))
    lines.extend(_call_lines(list(compose.get("calls") or []), negative))
    return lines


def _lane_composes(results: Sequence[Any]) -> list[dict[str, Any]]:
    lanes: list[dict[str, Any]] = []
    for res in results:
        report = getattr(res, "report", None)
        comp = report.get("compose") if isinstance(report, Mapping) else None
        if isinstance(comp, Mapping):
            lanes.append(dict(comp))
    return lanes


def _collect_lane_items(lanes: Sequence[Mapping[str, Any]]) -> tuple[list[dict[str, Any]], list[str], int]:
    all_calls: list[dict[str, Any]] = []
    skipped: set[str] = set()
    reads = 0
    for item in lanes:
        all_calls.extend(row for row in (item.get("calls") or []) if isinstance(row, dict))
        skipped.update(str(tbl) for tbl in (item.get("skipped_tables") or []))
        reads += int(item.get("read_calls") or 0)
    return all_calls, sorted(skipped), reads


def merge_compose_reports(results: Sequence[Any]) -> dict[str, Any] | None:
    """合并多通道报告的组合模式统计；所有通道都未开启组合模式时返回 None。"""
    lanes = _lane_composes(results)
    if not lanes:
        return None
    mode = "negative" if any(item.get("mode") == "negative" for item in lanes) else "compose"
    all_calls, skipped, reads = _collect_lane_items(lanes)
    return {
        "mode": mode,
        "summary": summarize_calls(all_calls),
        "total_calls": len(all_calls),
        "read_calls": reads,
        "skipped_tables": skipped,
    }

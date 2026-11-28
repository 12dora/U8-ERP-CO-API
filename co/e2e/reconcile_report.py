"""对账报告：运行目录下的 reconcile.json 和 reconcile.md。

报告只写期间、日期、计数、合计和计时；样本编码不写。行键差异（前 20 个）只在 reconcile.json 里，留在运行目录，不进 git。
"""

from __future__ import annotations

import json
from pathlib import Path

from co.e2e.reconcile_compare import FAIL, PASS


def families(results: list[dict]) -> dict[str, dict]:
    """按组件类名汇总只读证明：全部通过才算通过；没跑到组件的配对不计。"""
    out: dict[str, dict] = {}
    for result in results:
        family = result.get("family")
        readonly = result.get("readonly")
        if not family or not isinstance(readonly, dict):
            continue
        row = out.setdefault(family, {"ok": True, "pairs": []})
        row["pairs"].append(result["id"])
        if readonly.get("ok") is not True:
            row["ok"] = False
    return out


def summary(results: list[dict]) -> dict[str, int]:
    counts: dict[str, int] = {}
    for result in results:
        counts[result["status"]] = counts.get(result["status"], 0) + 1
    return counts


def build_doc(meta: dict, results: list[dict]) -> dict:
    counts = summary(results)
    bad = counts.get(FAIL, 0) + counts.get("error", 0)
    return {"meta": meta, "verdict": PASS if bad == 0 else FAIL, "summary": counts,
            "families": families(results), "results": results}


def _fmt(value: object) -> str:
    if value is None:
        return "-"
    if isinstance(value, float):
        return f"{value:.6f}".rstrip("0").rstrip(".")
    return str(value)


def _timing(result: dict) -> str:
    timing = result.get("timing") or {}
    parts = [f"{key} {_fmt(value)}" for key, value in timing.items() if not isinstance(value, dict)]
    inner = timing.get("u8") if isinstance(timing.get("u8"), dict) else {}
    parts += [f"{key} {_fmt(value)}" for key, value in inner.items()]
    return "，".join(parts) or "-"


def _count_lines(count: object) -> list[str]:
    if not isinstance(count, dict):
        return []
    lines = [f"- 行数：我们 {count.get('ours')}，U8 {count.get('u8')}（{count.get('mode')}，{count.get('status')}）"]
    if count.get("grain"):
        lines.append("- 粒度：" + str(count["grain"]))
    return lines


def _key_lines(keys: object) -> list[str]:
    if not isinstance(keys, dict) or keys.get("status") in (None, "skipped"):
        return []
    return [f"- 行键 {','.join(keys.get('keys') or [])}：{keys['status']}，只在我们 "
            f"{keys.get('only_ours_count', '-')}，只在 U8 {keys.get('only_u8_count', '-')}（明细见 reconcile.json）"]


def _pair_lines(result: dict) -> list[str]:
    lines = [f"### {result['id']} {result.get('title', '')}：{result['status']}", ""]
    if result.get("reason"):
        lines.append("- 原因：" + str(result["reason"]))
    lines += _count_lines(result.get("count"))
    for total in result.get("totals") or []:
        lines.append(f"- {total['name']}：我们 {_fmt(total.get('ours'))}，U8 {_fmt(total.get('u8'))}"
                     f"（列 {total.get('column') or '未映射'}，{total['status']}）")
    lines += _key_lines(result.get("keys"))
    readonly = result.get("readonly")
    if isinstance(readonly, dict):
        lines.append(f"- 只读证明：{readonly.get('status')}")
    lines += [f"- 计时（ms）：{_timing(result)}", ""]
    return lines


def _internal_lines(result: dict) -> list[str]:
    lines = [f"### {result['id']} {result.get('title', '')}：{result['status']}", ""]
    if result.get("reason"):
        lines.append("- 原因：" + str(result["reason"]))
    detail = result.get("detail") or {}
    if "diff_count" in detail:
        lines.append(f"- 明细行 {detail.get('detail_rows')}，单元格 {detail.get('cells')}，不等 {detail.get('diff_count')}")
    for flag, one in (detail.get("flags") or {}).items():
        dry = one.get("dry_run") or {}
        bill = (one.get("counts") or {}).get("bill")
        lines.append(f"- {flag}：{one.get('status')}；清单 {one.get('items', '-')} 项，counts.bill {_fmt(bill)}，"
                     f"结账检查未制单 {_fmt(one.get('close_check_unvouchered'))}；预演 {dry.get('tried', '-')} 次，"
                     f"接受 {dry.get('accepted', '-')}，拒绝 {dry.get('rejected_count', '-')}，"
                     f"未试 {dry.get('not_tried', '-')}")
    lines += [f"- 计时（ms）：{_timing(result)}", ""]
    return lines


def render_markdown(doc: dict) -> str:
    meta = doc["meta"]
    lines = [
        "# 对账报告", "",
        f"- 通道 {meta.get('lane')}，账套 {meta.get('acc')}，期间 {meta.get('period')}（{meta.get('period_source')}）",
        f"- 开始 {meta.get('started')}，结束 {meta.get('finished')}",
        f"- 结论 {doc['verdict']}；" + "，".join(f"{key} {value}" for key, value in sorted(doc["summary"].items())),
        "", "## 只读证明（按组件）", "",
    ]
    for family, row in sorted(doc["families"].items()):
        lines.append(f"- {family}：{'通过' if row['ok'] else '未通过'}（{', '.join(row['pairs'])}）")
    if not doc["families"]:
        lines.append("- 本次没有运行 U8 报表组件")
    samples = meta.get("samples") or {}
    if samples:
        lines += ["", "## 样本", ""] + [f"- {name}：{how}" for name, how in sorted(samples.items())]
    lines += ["", "## 配对", ""]
    for result in doc["results"]:
        lines += _internal_lines(result) if result.get("internal") else _pair_lines(result)
    return "\n".join(lines).rstrip() + "\n"


def write_outputs(out: Path, doc: dict) -> tuple[Path, Path]:
    out.mkdir(parents=True, exist_ok=True)
    json_path = out / "reconcile.json"
    md_path = out / "reconcile.md"
    json_path.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    md_path.write_text(render_markdown(doc), encoding="utf-8")
    return json_path, md_path

"""按各线最近一次全量报告重算分片表（python -m co.e2e.shard_assign recompute）。不连接服务器，只读写分片表和报告文件。

- 每份报告对应分片表里的一个标签：--report 标签=report.json，可重复。分片表里必到的线（不在
  lane_classes 里的）都要有报告；类里的线没给报告就不分给它独占用例。没有原表时，default_lane
  取第一份 --report 的标签，各报告标签都当作必到线。
- --history 标签=报告目录（可重复）：这条线以往各轮次的报告按时间叠起来作实测依据，--report 盖在最上面。
  给了历史就不要求报告覆盖登记表。叠加规则见 shard_evidence.overlay。
- 第 0 波每条线都跑。其余用例只在最近结果为 PASS 的线里挑归属，且不越过分片表的 limits、known_na 和 reserve；原归属线仍可用就不动，再按耗时把较长线上的用例挪到较短的线（含各自准备、部署、还原的固定开销），
  见 shard_balance。哪条都不能归的：原线登记了 known_na 或在 limits 内就不动，否则归 known_na 的线、limits 的
  第一条或 default_lane。everywhere 用例在本类每条线都跑，归属只在类外挑。
- 分片表 pinned、tail 里的用例原样留在所固定的线，不看报告；tail 写在本线名单最后、顺序不变。只重分其余用例。
- known_na、limits、reserve 原样保留，只去掉登记表已没有的和现属第 0 波的用例。
- 全量里 PASS 的用例可能依赖前面用例留下的数据，重分后要跑一轮分片回归确认。
"""

from __future__ import annotations

import argparse
import json
import sys
from collections.abc import Iterable, Mapping
from pathlib import Path

from co.e2e.shard_assign import (
    CLASS_VERSION,
    DEFAULT_FILE,
    VERSION,
    Assign,
    classes_dict,
    from_dict,
    load,
    plan,
    wave0_of,
)
from co.e2e.shard_balance import balance, candidates, limits_list, parked
from co.e2e.shard_evidence import Run, history, overlay, read_report, report_statuses

__all__ = ["Run", "cost", "main", "predict", "read_report", "recompute", "report_statuses", "summary", "uncovered"]


def uncovered(statuses: Mapping[str, str], catalog: list[str]) -> list[str]:
    """登记表里（第 0 波除外）报告没有结果的用例。"""
    head = set(wave0_of(catalog))
    return [name for name in catalog if name not in head and name not in statuses]


def _check_cover(runs: Mapping[str, Run], catalog: list[str], allow_partial: bool) -> None:
    if allow_partial:
        return
    for label, run in runs.items():
        missing = uncovered(run.statuses, catalog)
        if missing:
            raise ValueError(
                label + " 报告没覆盖登记表，缺 " + str(len(missing)) + " 条：" + ",".join(missing[:20])
                + ("…" if len(missing) > 20 else "") + "。请用全量轮次的报告；确要按部分结果重算加 --allow-partial"
            )


def _check_labels(base: Assign, runs: Mapping[str, Run]) -> None:
    extra = sorted(set(runs) - base.labels())
    if extra:
        raise ValueError("分片表里没有标签 " + ",".join(extra) + "；新的线先在分片表 lane_classes 里登记")
    absent = sorted(base.labels() - base.optional() - set(runs))
    if absent:
        raise ValueError("缺标签 " + ",".join(absent) + " 的报告")


def cost(runs: Mapping[str, Run], label: str, name: str) -> int:
    """用例在这条线上的预计耗时：本线报告有就用本线的，否则取别的线里最长的。"""
    own = runs[label].durations.get(name, 0) if label in runs else 0
    return own or max((run.durations.get(name, 0) for run in runs.values()), default=0)


def spread_lanes(classes: Mapping[str, object], everywhere: Iterable[str] = (), labels: Iterable[str] = ()) -> dict[str, set[str]]:
    """用例 -> 要在哪几条线上都跑：类里的 everywhere 对类里的线，顶层 everywhere 对 labels（到场的所有线）。
    classes 是分片文件里 lane_classes 的字典形式。总时长预估、初始累计和「不是 PASS」提示都用这一张表，同一用例在一条线上只算一次。"""
    out: dict[str, set[str]] = {}
    for item in classes.values():
        if isinstance(item, dict):
            for name in item.get("everywhere") or ():
                out.setdefault(name, set()).update(item.get("lanes") or ())
    every = set(labels)
    for name in everywhere or ():
        out.setdefault(name, set()).update(every)
    return out


def _shared_owner(runs: Mapping[str, Run], name: str, where: set[str] | tuple, default: str, top_level: bool) -> str:
    """没有跑在 where 之外的 PASS 线时，共享用例的记账归属。顶层 everywhere 用例：在 where 里 PASS 的线
    （缺省线优先，再按报告顺序），都没有归缺省线；只在类里 everywhere 的用例：始终归缺省线（可选线不在时它仍要跑）。"""
    if not top_level:
        return default
    inside = [label for label in runs if label in where and runs[label].statuses.get(name) == "PASS"]
    return default if default in inside or not inside else inside[0]


def _base_totals(runs: Mapping[str, Run], wave0: list[str], rest: list[str], spread: dict[str, set[str]]) -> dict[str, int]:
    totals = {label: run.fixed_ms + sum(cost(runs, label, name) for name in wave0) for label, run in runs.items()}
    for name in rest:
        for label in spread.get(name, ()):
            if label in totals:
                totals[label] += cost(runs, label, name)
    return totals


def _pins_out(base: Assign, rest: list[str]) -> dict[str, dict[str, list[str]]]:
    """新分片表的 pinned、tail：去掉登记表已没有的和现属第 0 波的，空线不写。"""
    keep = set(rest)
    out: dict[str, dict[str, list[str]]] = {}
    for key, group in (("pinned", base.pinned), ("tail", base.tail)):
        lanes = {label: [name for name in names if name in keep] for label, names in group.items()}
        lanes = {label: names for label, names in lanes.items() if names}
        if lanes:
            out[key] = lanes
    return out


def _known_na_out(base: Assign, rest: list[str]) -> dict[str, dict[str, str]]:
    keep = set(rest)
    out = {label: {name: why for name, why in items.items() if name in keep} for label, items in base.known_na.items()}
    return {label: items for label, items in out.items() if items}


def _noted(base: Assign, name: str) -> list[str]:
    """known_na 里登记了这条用例的线。"""
    return [label for label, items in base.known_na.items() if name in items]


def _choices(runs: Mapping[str, Run], base: Assign, name: str, where: set[str] | tuple) -> dict[str, int]:
    """能归属这条用例的线及各线耗时：最近结果 PASS、不在已跑副本的线里，且过了 limits、known_na、reserve。"""
    if name in base.fixed():
        return {}
    passed = [label for label in runs if runs[label].statuses.get(name) == "PASS" and label not in where]
    lanes = candidates(passed, base.limits.get(name), _noted(base, name), base.reserve)
    return {label: cost(runs, label, name) for label in lanes}


def _owners(runs: Mapping[str, Run], base: Assign, rest: list[str], spread: dict[str, set[str]], totals: dict[str, int]) -> dict[str, str]:
    """用例 -> 归属线。固定的和没有可归属线的先定下并记账，其余交给 balance。"""
    current = {name: label for label, names in base.lanes.items() for name in names}
    fixed = base.fixed()
    choice: dict[str, str] = {}
    options: dict[str, dict[str, int]] = {}
    for name in rest:
        where = spread.get(name, ())
        found = _choices(runs, base, name, where)
        if found:
            options[name] = found
            continue
        owner = fixed.get(name) or parked(current.get(name), _noted(base, name), base.limits.get(name, ()))
        owner = owner or _shared_owner(runs, name, where, base.default_lane, name in base.everywhere)
        choice[name] = owner
        if owner not in where and owner in totals:  # 在 where 里的线已经按共享用例记过一次，归属不再重复记
            totals[owner] += cost(runs, owner, name)
    choice.update(balance(options, totals, current, base.default_lane))
    _check_limits(base, choice)
    return choice


def _check_limits(base: Assign, choice: Mapping[str, str]) -> None:
    """算出的归属线须全部在 limits 内，否则不出新表。"""
    stray = sorted(name + "→" + label for name, label in choice.items() if label not in base.limits.get(name, (label,)))
    if stray:
        raise ValueError("归属线不在 limits 里：" + ",".join(stray))


def _lane_lists(labels: list[str], rest: list[str], choice: Mapping[str, str], tail: Mapping[str, list[str]]) -> dict[str, list[str]]:
    """各线名单按登记表顺序，tail 用例按所列顺序放在最后。没给报告、但有用例只能归它的线排在后面。"""
    out = {}
    for label in dict.fromkeys([*labels, *choice.values()]):
        last = tail.get(label, [])
        out[label] = [name for name in rest if choice[name] == label and name not in last] + list(last)
    return out


def _base_assign(old: Assign | None, runs: Mapping[str, Run]) -> Assign:
    """有原表用原表；否则 default_lane 和必到线都来自报告标签（第一份为缺省）。"""
    if old is not None:
        return old
    labels = list(runs)
    if not labels:
        raise ValueError("至少要给一份报告")
    default = labels[0]
    return Assign((), {label: () for label in labels}, default)


def _policy_out(base: Assign, rest: list[str], pins: Mapping[str, object]) -> dict[str, object]:
    """原表里要带到新表的设置；有任何一项就是第 2 版。"""
    out: dict[str, object] = {"lane_classes": classes_dict(base), **pins, "known_na": _known_na_out(base, rest)}
    out["everywhere"] = [name for name in base.everywhere if name in rest]
    out.update(limits=limits_list(base.limits, rest), reserve=list(base.reserve))
    return {key: value for key, value in out.items() if value}


def recompute(runs: Mapping[str, Run], catalog: list[str], old: Assign | None = None, allow_partial: bool = False) -> dict:
    """按各线实测结果重算，返回新的分片文件内容。old 提供 default_lane、lane_classes、pinned、tail 等设置和原归属。"""
    base = _base_assign(old, runs)
    _check_labels(base, runs)
    _check_cover(runs, catalog, allow_partial)
    default = base.default_lane
    wave0 = wave0_of(catalog)
    rest = [name for name in catalog if name not in set(wave0)]
    spread = spread_lanes(classes_dict(base), base.everywhere, runs)
    pins = _pins_out(base, rest)
    choice = _owners(runs, base, rest, spread, _base_totals(runs, wave0, rest, spread))
    labels = [default, *(label for label in runs if label != default)]
    out = {"version": VERSION, "wave0": wave0, "lanes": _lane_lists(labels, rest, choice, pins.get("tail", {}))}
    out["default_lane"] = default
    policy = _policy_out(base, rest, pins)
    if policy:
        out.update(version=CLASS_VERSION, **policy)
    return out


def predict(new: dict, runs: Mapping[str, Run]) -> dict[str, int]:
    """按报告耗时预计每条有报告的线的总时长（毫秒）：固定开销 + 第 0 波 + 归属用例 + 本类 everywhere 用例 + 顶层 everywhere 用例。"""
    spread = spread_lanes(new.get("lane_classes") or {}, new.get("everywhere") or (), runs)
    out = {}
    for label, run in runs.items():
        names = dict.fromkeys([*new["wave0"], *new["lanes"].get(label, ())])
        names.update(dict.fromkeys(name for name, where in spread.items() if label in where))
        out[label] = run.fixed_ms + sum(cost(runs, label, name) for name in names)
    return out


def _minutes(ms: int) -> str:
    return f"{ms / 60000:.1f} 分钟"


def _moves(old: Assign | None, new: dict, label: str) -> str:
    before = set(old.lanes.get(label, ())) if old else set()
    after = new["lanes"].get(label, [])
    added = [name for name in after if name not in before]
    dropped = sorted(before - set(after))
    return label + " 线新进 " + str(len(added)) + " 条：" + (",".join(added) or "无") + "；移出 " + str(len(dropped)) + " 条：" + (",".join(dropped) or "无")


def _class_weak(new: dict, runs: Mapping[str, Run]) -> list[str]:
    lines = []
    for label in runs:
        weak = [name for name, where in spread_lanes(new.get("lane_classes") or {}, new.get("everywhere") or (), runs).items() if label in where and runs[label].statuses.get(name) != "PASS"]
        if weak:
            lines.append("everywhere 用例在 " + label + " 报告里不是 PASS 的：" + ",".join(weak))
    return lines


def _pin_lines(old: Assign | None, new: dict, runs: Mapping[str, Run]) -> list[str]:
    """固定用例：每条线几条、本线报告不是 PASS 的；原分片表里固定、新表里已去掉的。"""
    lines = []
    kept: set[str] = set()
    for key in ("pinned", "tail"):
        for label, names in (new.get(key) or {}).items():
            kept.update(names)
            weak = [name for name in names if runs[label].statuses.get(name) != "PASS"]
            lines.append(key + "." + label + " 固定 " + str(len(names)) + " 条（不重分）；本线报告不是 PASS 的：" + (",".join(weak) or "无"))
    dropped = sorted(set(old.fixed()) - kept) if old else []
    if dropped:
        lines.append("固定名单里登记表已没有或现属第 0 波的用例，已去掉：" + ",".join(dropped))
    return lines


def _lane_line(label: str, new: dict, guess: Mapping[str, int], fixed: int) -> str:
    head = label + " 线归属 " + str(len(new["lanes"][label])) + " 条；预计 " + _minutes(guess[label])
    return head + "（固定 " + _minutes(fixed) + "）；用例 " + str(round((guess[label] - fixed) / 1000)) + " 秒"


def summary(old: Assign | None, new: dict, runs: Mapping[str, Run], catalog: list[str]) -> list[str]:
    default = new["default_lane"]
    guess = predict(new, runs)
    lines = ["登记表 " + str(len(catalog)) + " 条；第 0 波 " + str(len(new["wave0"])) + " 条（每条线都跑）"]
    lines.extend(_lane_line(label, new, guess, runs[label].fixed_ms) for label in new["lanes"] if label in runs)
    weak = [name for name in new["lanes"][default] if runs[default].statuses.get(name) != "PASS"]
    lines.append(default + " 线里 " + default + " 报告不是 PASS 的：" + (",".join(weak) or "无"))
    lines.extend(_pin_lines(old, new, runs))
    lines.extend(_moves(old, new, label) for label in new["lanes"] if label != default)
    lines.extend(_class_weak(new, runs))
    stray = sorted({name for run in runs.values() for name in run.statuses} - set(catalog))
    if stray:
        lines.append("报告里有登记表外的用例（已忽略）：" + ",".join(stray))
    if old and list(old.wave0) != new["wave0"]:
        lines.append("第 0 波变了：" + ",".join(old.wave0) + " -> " + ",".join(new["wave0"]))
    return lines


def _old(path: Path, keep: bool) -> Assign | None:
    """原分片表。无效时：只看差异就按空表比较；要写回（keep）则拒绝，免得固定用例和归属限制被空表盖掉。"""
    if not path.exists():
        return None
    try:
        return load(path)
    except ValueError as exc:
        if keep:
            raise ValueError("原分片文件无效，不覆盖：" + str(exc)) from exc
        print("原分片文件无效，按空文件比较：" + str(exc), file=sys.stderr)
        return None


def _pairs(values: list[str], flag: str) -> list[tuple[str, str]]:
    out = []
    for text in values:
        label, sep, path = text.partition("=")
        if not sep or not label or not path:
            raise ValueError(flag + " 要写成 <标签>=<路径>：" + text)
        out.append((label, path))
    return out


def report_paths(args: argparse.Namespace) -> dict[str, str]:
    out: dict[str, str] = {}
    for label, path in _pairs(args.report, "--report"):
        if label in out:
            raise ValueError("标签 " + label + " 给了两份报告")
        out[label] = path
    if not out:
        raise ValueError("至少要给一份 --report")
    return out


def _evidence(args: argparse.Namespace) -> dict[str, Run]:
    """各标签的实测结果：历史报告按时间叠加，--report 盖在最上面。"""
    latest = {label: read_report(path) for label, path in report_paths(args).items()}
    past: dict[str, list[Run]] = {}
    for label, folder in _pairs(args.history, "--history"):
        if label not in latest:
            raise ValueError("--history 的标签 " + label + " 没有对应的 --report")
        past.setdefault(label, []).extend(history(folder))
    return {label: overlay([*past[label], run]) if label in past else run for label, run in latest.items()}


def _recompute_cmd(args: argparse.Namespace) -> int:
    from co.e2e.casespec import catalog as catalog_mod

    catalog = list(catalog_mod.known_names())
    runs = _evidence(args)
    path = Path(args.assign)
    old = _old(path, args.write)
    new = recompute(runs, catalog, old, args.allow_partial or bool(args.history))
    for line in summary(old, new, runs, catalog):
        print(line)
    if not args.write:
        print("未写入；加 --write 写入 " + str(path))
        return 0
    plan(from_dict(new), catalog, {label: label for label in runs})
    path.write_text(json.dumps(new, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("已写入 " + str(path))
    return 0


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="python -m co.e2e.shard_assign", description="e2e 分片：用例分到哪条线")
    sub = parser.add_subparsers(dest="command", required=True)
    rec = sub.add_parser("recompute", help="按各线报告重算分片文件")
    rec.add_argument("--report", action="append", default=[], metavar="标签=report.json", help="某条线最近一次全量的报告，可重复")
    rec.add_argument("--history", action="append", default=[], metavar="标签=目录", help="这条线的报告目录（各轮次报告叠加作依据），可重复")
    rec.add_argument("--assign", default=str(DEFAULT_FILE), help="分片文件（默认 co/e2e/shards.json，没有则新建）")
    rec.add_argument("--write", action="store_true", help="写回分片文件；不加只打印差异")
    rec.add_argument("--allow-partial", action="store_true", help="报告不是全量时也重算，报告里缺的用例不算这条线 PASS")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    try:
        return _recompute_cmd(args)
    except ValueError as exc:
        print("错误：" + str(exc), file=sys.stderr)
        return 2

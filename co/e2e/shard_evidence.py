"""重算分片表用的实测结果：读各线的报告，多份按时间叠成一份。不连接服务器。"""

from __future__ import annotations

import json
from collections.abc import Iterable
from dataclasses import dataclass
from pathlib import Path


@dataclass(frozen=True)
class Run:
    """一份报告里重算要用的：各用例状态、耗时（毫秒）、固定开销（准备 + 部署 + 还原），以及是否会话内运行。"""

    statuses: dict[str, str]
    durations: dict[str, int]
    fixed_ms: int = 0
    in_session: bool = False


def _ms(value: object) -> int:
    return value if isinstance(value, int) and not isinstance(value, bool) and value > 0 else 0


def _fixed_ms(phases: object) -> int:
    if not isinstance(phases, dict):
        return 0
    return sum(_ms(item.get("ms")) for key, item in phases.items() if key != "cases" and isinstance(item, dict))


def _load(path: str | Path) -> dict:
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        raise ValueError("读不了报告 " + str(path) + "：" + str(exc)) from exc
    tests = data.get("tests") if isinstance(data, dict) else None
    if not isinstance(tests, list) or not tests:
        raise ValueError("报告里没有用例结果：" + str(path))
    return data


def _run_of(data: dict) -> Run:
    rows = [item for item in data["tests"] if isinstance(item, dict) and item.get("case")]
    statuses = {str(item["case"]): str(item.get("status", "")) for item in rows}
    durations = {str(item["case"]): _ms(item.get("duration_ms")) for item in rows}
    return Run(statuses, durations, _fixed_ms(data.get("phases")), data.get("mode") == "in-session")


def read_report(path: str | Path) -> Run:
    """读报告。没有用例结果（如只做了还原的轮次）拒绝；耗时、阶段缺了按 0 算。"""
    return _run_of(_load(path))


def report_statuses(path: str | Path) -> dict[str, str]:
    """报告 tests 里 {用例名: 状态}。"""
    return read_report(path).statuses


def history(folder: str | Path) -> list[Run]:
    """一条线的报告目录下各轮次的报告，旧的在前（轮次目录名以时间开头）。合并报告、试运行和没有用例结果的跳过。"""
    root = Path(folder).expanduser()
    if not root.is_dir():
        raise ValueError("没有这个报告目录：" + str(folder))
    out = []
    for path in sorted(root.glob("*/report.json"), key=lambda item: item.parent.name):
        if path.parent.name.startswith("multi-"):
            continue
        try:
            data = _load(path)
        except ValueError:
            continue
        if not data.get("dry_run"):
            out.append(_run_of(data))
    return out


def overlay(runs: Iterable[Run]) -> Run:
    """旧的在前，每条用例取最近一次结果。例外：整轮记 N/A 之后，会话内的 PASS 不算数——会话里可以临时改账套选项、
    先跑别的用例造数，整轮回归里没有这个前提。固定开销取最后一份。"""
    statuses: dict[str, str] = {}
    durations: dict[str, int] = {}
    unavailable: set[str] = set()
    fixed = 0
    for run in runs:
        fixed = run.fixed_ms
        for name, status in run.statuses.items():
            if run.in_session and status == "PASS" and name in unavailable:
                continue
            if not run.in_session:
                (unavailable.add if status == "N/A" else unavailable.discard)(name)
            statuses[name] = status
            durations[name] = run.durations.get(name, 0)
    return Run(statuses, durations, fixed)

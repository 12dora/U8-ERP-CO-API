"""每日 U8 设置监视：设置变了就同步到测试通道，重跑销售用例，把结果推给监控。

    python -m co.e2e.settings_watch run [--config 文件] [--allow-daytime] [--dry-run]
    python -m co.e2e.settings_watch status [--config 文件]
    python -m co.e2e.settings_watch ack [--config 文件] [--acc 账套号]

每个被监视的账套：读正式桥的设置指纹，与状态文件比较。没变化推 up「设置无变化」。变了：对每条映射的测试通道，
session open（快照）→ 把所有可复制数据部分的当前全量行从生产复制到通道账套（不只是这次变化的部分：通道每次 close 都还原到快照，
以前的变化不会留在通道里；生产只读，写入走通道自己的 session sql）→ run_e2e --in-session 跑配置里的销售用例 → session close。
同步只为这一次验证，通道随后还原。结构类部分（视图、自定义项列）不能复制，报「需人工同步」，并留在待办里（之后每次都推 down）
直到人工同步后执行 ack。有用例失败、步骤出错或有待办推 down，否则推 up。状态文件只在这一轮跑完后更新（通过或失败都更新）；
出错不更新，下一轮重试。第一次运行只记录基线。
配置了 perm_check 时每轮另做一次操作员权限自检（settings_watch_perm.py），操作员不存在、已停用、缺功能权限或没有检查到任何操作员时推 down。
配置、映射方法和部署见 co/e2e/README.md「每日设置监视」。纯判断、同步计划和 SQL 生成分在 settings_watch_conf.py / settings_watch_plan.py / settings_watch_sync.py，
外部动作在 settings_watch_ops.py（单元测试替换）。
"""

from __future__ import annotations

import argparse
import fcntl
import os
import signal
import sys
import tempfile
from collections.abc import Callable
from contextlib import contextmanager
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

from co.e2e import daytime
from co.e2e.casespec.catalog import known_names
from co.e2e.plan import clamp_minutes
from co.e2e.settings_parse import ConfigError
from co.e2e.settings_watch_conf import (
    AccountWatch,
    WatchConf,
    acknowledge,
    config_path,
    lane_problem,
    load,
    load_state,
    save_state,
)
from co.e2e.settings_watch_ops import LiveOps, push
from co.e2e.settings_watch_perm import verdict
from co.e2e.settings_watch_plan import Change, Plan, build_plan
from co.e2e.settings_watch_sync import Table, table_batches

_ERRORS = (RuntimeError, OSError, ValueError, KeyError)
_SHOW = 3


@dataclass(frozen=True)
class Flags:
    allow_daytime: bool = False
    dry_run: bool = False


@dataclass(frozen=True)
class Ctx:
    """一轮监视共用的外部动作、配置和开关。"""

    ops: object
    wc: WatchConf
    flags: Flags


@dataclass
class LaneResult:
    status: str  # pass | fail | error
    text: str


@dataclass(frozen=True)
class Verdict:
    status: str  # up | down
    message: str
    result: str  # pass | fail | error | manual
    commit: bool  # 是否更新状态文件
    manual: tuple = ()  # 需人工同步的部分（中文名）


@dataclass
class Outcome:
    acc: str
    status: str  # up | down
    message: str
    entry: dict | None = None  # 要写进状态文件的账套记录；None 表示不更新


@dataclass
class Report:
    code: int
    status: str
    message: str
    lines: list[str] = field(default_factory=list)


def now_text() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def diff_parts(old: dict, parts: list[dict]) -> list[Change]:
    """与上次的指纹比较：哈希变了、新出现、消失的部分。"""
    changes = [
        Change(item["part"], item["label"], "new" if item["part"] not in old else "changed")
        for item in parts
        if old.get(item["part"]) != item["hash"]
    ]
    current = {item["part"] for item in parts}
    return changes + [Change(part, part, "removed") for part in sorted(old) if part not in current]


def names(items: list[str]) -> str:
    shown = "、".join(items[:_SHOW])
    return shown + (f" 等 {len(items)} 项" if len(items) > _SHOW else "")


def tail(text: str) -> str:
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    return (lines[-1] if lines else "无输出")[:120]


def sync_tables(ops, lane: str, cfg, tables: list[Table]) -> str:
    """经通道自己的 session sql 复制；返回空串或失败说明。"""
    with tempfile.TemporaryDirectory(prefix="u8co-watch-") as tmp:
        for index, table in enumerate(tables):
            database = cfg.data_db if table.db == "data" else cfg.meta_db
            for number, sql in enumerate(table_batches(table)):
                path = Path(tmp) / f"t{index}-{number}.sql"
                path.write_text(sql, encoding="utf-8")
                done = ops.session(lane, ["sql", "--db", database, "--file", str(path)])
                if done.code != 0:
                    return "复制设置到测试通道失败：" + tail(done.out)
    return ""


def e2e_args(wc: WatchConf, flags: Flags) -> list[str]:
    args = ["--in-session", "--cases", ",".join(wc.cases)]
    if wc.estimate_min is not None:
        args += ["--estimate-min", str(wc.estimate_min)]
    return args + (["--allow-daytime"] if flags.allow_daytime else [])


def in_session(ctx: Ctx, lane: str, cfg, plan: Plan) -> LaneResult:
    problem = sync_tables(ctx.ops, lane, cfg, plan.tables())
    if problem:
        return LaneResult("error", problem)
    done = ctx.ops.e2e(lane, e2e_args(ctx.wc, ctx.flags))
    if done.code == 0:
        return LaneResult("pass", "")
    if done.code == 1:
        failed = ctx.ops.failed_cases(done.out)
        return LaneResult("fail", "失败用例：" + (names(failed) if failed else "见回归报告"))
    return LaneResult("error", "回归没有跑起来：" + tail(done.out))


def open_args(wc: WatchConf, flags: Flags) -> list[str]:
    args = ["open"]
    if wc.watchdog_min is not None:
        args += ["--watchdog-min", str(wc.watchdog_min)]
    return args + (["--allow-daytime"] if flags.allow_daytime else [])


def run_lane(ctx: Ctx, account: AccountWatch, lane: str, plan: Plan) -> LaneResult:
    ops = ctx.ops
    try:
        cfg = ops.lane_cfg(lane)
    except ConfigError as exc:
        return LaneResult("error", "通道配置不可用：" + str(exc)[:100])
    problem = lane_problem(account.acc, cfg)
    if problem:
        return LaneResult("error", "通道配置不合格：" + problem)
    opened = open_session(ops, lane, open_args(ctx.wc, ctx.flags))
    if opened.code != 0:
        return failed_open(ops, lane, opened)
    try:
        try:
            result = in_session(ctx, lane, cfg, plan)
        except _ERRORS as exc:
            result = LaneResult("error", "同步或回归出错：" + type(exc).__name__)
    finally:
        closed = ops.session(lane, ["close"])
    if closed.code != 0:
        return LaneResult("error", "测试通道没有还原，需人工执行 session close：" + tail(closed.out))
    return result


def open_session(ops, lane: str, args: list[str]):
    """session open；被 SIGTERM 等中断时快照可能已经建好，先补一次 close 再继续往外抛。"""
    try:
        return ops.session(lane, args)
    except BaseException:
        ops.session(lane, ["close"])
        raise


def failed_open(ops, lane: str, opened) -> LaneResult:
    """session open 失败。超时（124）时快照可能已经建好，补一次 close；其余失败说明没有开成，不用还原。"""
    text = "测试通道打不开会话：" + tail(opened.out)
    if opened.code != 124:
        return LaneResult("error", text)
    closed = ops.session(lane, ["close"])
    if closed.code != 0:
        return LaneResult("error", text + "；打开超时后补做 close 也失败，需人工执行 session close")
    return LaneResult("error", text + "；已补做 close 还原")


def lane_line(result: LaneResult, lane: str, many: bool) -> str:
    return (Path(lane).stem + "：" if many else "") + result.text


def summarize(plan: Plan, results: list[tuple[str, LaneResult]]) -> Verdict:
    labels = names([change.label for change, _tables in plan.synced])
    pending = tuple(change.label for change in plan.manual)
    manual = f"需人工同步：{names(list(pending))}" if pending else ""
    if not results:
        return Verdict("down", "设置变化" + manual, "manual", True, pending)
    errors = [r for _lane, r in results if r.status == "error"]
    failures = [r for _lane, r in results if r.status == "fail"]
    if errors or failures:
        notes = [lane_line(r, lane, len(results) > 1) for lane, r in results if r.text]
        word = "出错" if errors else "未通过"
        text = f"设置变化验证{word}：{labels}；" + "；".join(notes)
        return Verdict("down", text, "error" if errors else "fail", not errors, pending)
    text = f"设置变化已验证：{labels}"
    if manual:
        return Verdict("down", text + "；" + manual, "manual", True, pending)
    return Verdict("up", text, "pass", True)


def verify_account(ctx: Ctx, account: AccountWatch, changes: list[Change], parts: list[dict]) -> Verdict:
    plan = build_plan(ctx.ops, account, changes, parts)
    results: list[tuple[str, LaneResult]] = []
    if plan.synced:
        # 一次一条通道，顺序执行；每条通道自己持通道锁（session / run_e2e 命令）。
        results = [(lane, run_lane(ctx, account, lane, plan)) for lane in account.lanes]
    return summarize(plan, results)


def entry_of(parts: list[dict], result: str, changes: list[Change], manual: tuple = (), previous: dict | None = None) -> dict:
    """状态文件里的账套记录。manual 是待人工同步的部分（含之前还没确认的），人工同步后用 ack 清掉。"""
    pending = sorted(set(manual) | set((previous or {}).get("manual") or []))
    return {
        "parts": {item["part"]: item["hash"] for item in parts},
        "checked_at": now_text(),
        "result": result,
        "changed": [change.label for change in changes],
        "manual": pending,
    }


def daytime_refusal(ctx: Ctx, accounts: list[AccountWatch], now: datetime) -> str:
    for account in accounts:
        for lane in account.lanes:
            try:
                cfg = ctx.ops.lane_cfg(lane)
            except ConfigError:
                continue  # 通道配置不可用由 run_lane 报告
            minutes = clamp_minutes(cfg.session_minutes if ctx.wc.watchdog_min is None else ctx.wc.watchdog_min)
            found = daytime.refusal(cfg.business_hours, ctx.flags.allow_daytime, False, now, minutes)
            if found:
                return found
    return ""


def classify(account: AccountWatch, state: dict, parts: list[dict]) -> tuple[list[Change], Outcome | None]:
    """没有基线：记录并结束；没变化：结束；有变化：返回变化列表。"""
    entry = state["accounts"].get(account.acc)
    if entry is None:
        return [], Outcome(account.acc, "up", "已记录设置基线", entry_of(parts, "baseline", []))
    changes = diff_parts(dict(entry.get("parts") or {}), parts)
    if not changes:
        pending = list(entry.get("manual") or [])
        if pending:
            text = f"设置无变化，但仍有需人工同步的部分：{names(pending)}（同步后执行 settings_watch ack）"
            return [], Outcome(account.acc, "down", text)
        return [], Outcome(account.acc, "up", "设置无变化")
    return changes, None


def dry_report(ops, account: AccountWatch, changes: list[Change], parts: list[dict]) -> list[str]:
    lines = [f"账套 {account.acc}：{len(changes)} 个部分变化"]
    try:
        plan = build_plan(ops, account, changes, parts)
    except _ERRORS as exc:
        return lines + ["  读取明细出错：" + str(exc)[:100]]
    lines += [f"  可复制：{change.label}" for change, _tables in plan.synced]
    lines += [f"  一并同步当前全量：{label}" for label, _tables in plan.context]
    return lines + [f"  需人工同步：{change.label}" for change in plan.manual]


def finish(outcomes: list[Outcome], many: bool) -> tuple[str, str]:
    status = "down" if any(item.status == "down" for item in outcomes) else "up"
    parts = [(f"账套 {item.acc}：" if many else "") + item.message for item in outcomes]
    return status, "；".join(parts)


def collect(ctx: Ctx, state: dict) -> tuple[list[Outcome], list[tuple[AccountWatch, list[dict], list[Change]]]]:
    """读各账套的指纹：已有结论的（基线、无变化、读取失败）进 outcomes，有变化的进待验证。"""
    outcomes: list[Outcome] = []
    pending: list[tuple[AccountWatch, list[dict], list[Change]]] = []
    for account in ctx.wc.accounts:
        try:
            parts = ctx.ops.fingerprint(account)
            changes, done = classify(account, state, parts)
        except _ERRORS as exc:
            outcomes.append(Outcome(account.acc, "down", "读取设置指纹失败：" + str(exc)[:100]))
            continue
        if done is not None:
            outcomes.append(done)
        else:
            pending.append((account, parts, changes))
    return outcomes, pending


def run(ctx: Ctx, state: dict, save: Callable[[dict], None], now: datetime) -> Report:
    outcomes, pending = collect(ctx, state)
    if ctx.flags.dry_run:
        lines = [line for account, parts, changes in pending for line in dry_report(ctx.ops, account, changes, parts)]
        return Report(0, "up", "试运行：未连通道、未写状态", lines or ["没有变化"])
    refused = daytime_refusal(ctx, [item[0] for item in pending], now) if pending else ""
    if refused:
        return Report(2, "up", refused, [refused])
    outcomes += [settle(ctx, task, state) for task in pending]
    updated = [item for item in outcomes if item.entry is not None]
    for item in updated:
        state["accounts"][item.acc] = item.entry
    if updated:
        save(state)
    status, message = finish(outcomes, len(ctx.wc.accounts) > 1)
    if ctx.wc.perm_check is not None:
        perm_status, text = verdict(ctx.ops, ctx.wc.perm_check)
        # 推送消息有长度上限，出问题的写在前面。
        message = f"{message}；{text}" if perm_status == "up" else f"{text}；{message}"
        status = "down" if "down" in (status, perm_status) else "up"
    return Report(0 if status == "up" else 1, status, message, [message])


def settle(ctx: Ctx, task: tuple[AccountWatch, list[dict], list[Change]], state: dict) -> Outcome:
    account, parts, changes = task
    try:
        verdict = verify_account(ctx, account, changes, parts)
    except _ERRORS as exc:
        return Outcome(account.acc, "down", "设置变化验证出错：" + str(exc)[:100])
    previous = state["accounts"].get(account.acc)
    verdict = carry_pending(verdict, previous)
    entry = entry_of(parts, verdict.result, changes, verdict.manual, previous) if verdict.commit else None
    return Outcome(account.acc, verdict.status, verdict.message, entry)


def carry_pending(verdict: Verdict, previous: dict | None) -> Verdict:
    """之前还没确认的「需人工同步」不会因为这次验证通过就消失：通过时也推 down，把待办写进消息。"""
    pending = list((previous or {}).get("manual") or [])
    if verdict.status != "up" or not pending:
        return verdict
    text = f"{verdict.message}；仍有需人工同步的部分：{names(pending)}"
    return Verdict("down", text, verdict.result, verdict.commit, verdict.manual)


@contextmanager
def single_instance(state_file: str):
    path = Path(state_file + ".lock")
    path.parent.mkdir(parents=True, exist_ok=True)
    fd = os.open(path, os.O_RDWR | os.O_CREAT, 0o600)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise RuntimeError("已有一次设置监视在运行") from None
        yield
    finally:
        os.close(fd)


def status_lines(ops, wc: WatchConf, state: dict) -> tuple[list[str], bool]:
    lines, ok = [], True
    for account in wc.accounts:
        entry = state["accounts"].get(account.acc)
        seen = f"上次检查 {entry.get('checked_at')}，结果 {entry.get('result')}" if entry else "还没有基线"
        lines.append(f"账套 {account.acc}：{seen}")
        if entry and entry.get("manual"):
            lines.append("  待人工同步：" + names(list(entry["manual"])) + "（同步后执行 settings_watch ack）")
        for lane in account.lanes:
            try:
                problem = lane_problem(account.acc, ops.lane_cfg(lane))
            except ConfigError as exc:
                problem = "通道配置不可用：" + str(exc)[:100]
            ok = ok and not problem
            lines.append(f"  通道 {Path(lane).name}：" + (problem or "配置合格"))
    return lines, ok


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="每日 U8 设置监视：变化 → 同步测试通道 → 重跑销售用例 → 推送结果。")
    sub = parser.add_subparsers(dest="cmd", required=True)
    for name, text in (
        ("run", "执行一轮监视"),
        ("status", "看状态文件和通道配置，不连生产"),
        ("ack", "人工同步完结构类变化后确认，清掉「需人工同步」待办"),
    ):
        item = sub.add_parser(name, help=text)
        item.add_argument("--config", default="", help="监视配置文件，缺省取环境变量或 ~/.config/u8co/settings-watch.json")
    sub.choices["ack"].add_argument("--acc", default="", help="只确认这个账套；缺省全部")
    runner = sub.choices["run"]
    runner.add_argument(daytime.FLAG, action="store_true", help="业务时间内也允许运行")
    runner.add_argument("--dry-run", action="store_true", help="只读生产设置并列出变化，不连通道、不推送、不写状态")
    return parser


def _terminate(signum, _frame) -> None:
    # systemd 停止时发 SIGTERM：转成 SystemExit，让 run_lane 的 finally 先把通道 session close 还原。
    raise SystemExit(128 + signum)


def _ack(wc: WatchConf, acc: str) -> int:
    state_path = Path(wc.state_file)
    with single_instance(wc.state_file):
        state = load_state(state_path)
        cleared = acknowledge(state, acc)
        if cleared:
            save_state(state_path, state)
    print("已确认账套：" + "、".join(cleared) if cleared else "没有待确认的人工同步")
    return 0


def main(argv: list[str] | None = None, ops=None, now: datetime | None = None) -> int:
    args = _parser().parse_args(argv)
    if ops is None and args.cmd == "run":
        signal.signal(signal.SIGTERM, _terminate)
    try:
        wc = load(config_path(args.config), known_names())
        state_path = Path(wc.state_file)
        ops = ops or LiveOps()
        if args.cmd == "status":
            lines, ok = status_lines(ops, wc, load_state(state_path))
            print("\n".join(lines))
            return 0 if ok else 1
        if args.cmd == "ack":
            return _ack(wc, args.acc)
        flags = Flags(args.allow_daytime, args.dry_run)
        with single_instance(wc.state_file):
            report = run(Ctx(ops, wc, flags), load_state(state_path), lambda s: save_state(state_path, s), now or daytime.current_time())
    except (ConfigError, RuntimeError, OSError) as exc:
        print(str(exc)[:300])
        return 2
    print("\n".join(report.lines))
    if report.code == 2 or flags.dry_run:
        return report.code
    failed = push(wc.kuma_push_url, report.status, report.message) if wc.kuma_push_url else ""
    if failed:
        print(failed, file=sys.stderr)
        return 1
    return report.code


if __name__ == "__main__":
    raise SystemExit(main())

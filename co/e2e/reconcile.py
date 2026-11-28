"""对账命令：我们的只读路由 ↔ U8 自己的报表组件（经桥的通用报表接口），用等价的过滤条件比较行数、合计和行键。

    python -m co.e2e.reconcile --lane l802=~/.config/u8co/lanes/802.json --all [--period 2026-08] [--out DIR]
    python -m co.e2e.reconcile --lane l802=<配置> --pair dispatch_match ia_journal
    python -m co.e2e.reconcile --list

开发时对正在做的报表跑；U8 升级或打补丁后、--compat-accept 之前对全部配对跑（docs/configuration.md「兼容性自检」）。
不在回归门禁里（run_e2e、multi 都不调用它）。

只读：不开调试会话、不建快照。但要持本通道 session.lock 的独占锁，并且通道上没有会话或回归的标记，
避免和回归分片、调试会话同时用一条通道。账套和操作员只取通道配置里的测试账套和测试操作员（cases.load_operator）；
桥把该账套列为只读账套（正式账套）时拒绝运行。待制单清单的核对会调用写路由的预演（dry_run，事务回滚）。
配对表见 reconcile_pairs*.py；报告写到运行目录的 reconcile.json / reconcile.md。
退出码：0 没有 fail / error（unmapped 不算失败）；1 有 fail 或 error；2 参数、配置或通道状态不允许运行。
"""

from __future__ import annotations

import argparse
import sys
import time
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from zoneinfo import ZoneInfo

from co.client.u8co_client import U8Call, U8CoClient
from co.client.u8co_errors import U8CoError
from co.e2e import reconcile_samples as samples
from co.e2e import settings
from co.e2e.bridge_job import read_service_secret
from co.e2e.cases import Operator, load_operator
from co.e2e.lanelock import session_lock
from co.e2e.markers import read_linux_marker
from co.e2e.multi import parse_lane
from co.e2e.reconcile_fetch import Link
from co.e2e.reconcile_internal import DRY_CAP
from co.e2e.reconcile_model import Ctx, Period
from co.e2e.reconcile_pairs_more import (
    ALL_PAIRS,
    INTERNALS,
    NO_COUNTERPART,
    NOT_PAIRED,
    find_internal,
    find_pair,
    resolve,
)
from co.e2e.reconcile_report import build_doc, write_outputs
from co.e2e.reconcile_run import run_internal, run_pair
from co.e2e.settings_parse import ConfigError

TIMEOUT = 300.0


@dataclass(frozen=True)
class Run:
    """一条通道上一次对账共用的连接、配置、操作员和期间来源。"""

    link: Link
    cfg: settings.E2EConfig
    operator: Operator
    source: str


class Refused(RuntimeError):
    """通道状态不允许运行（锁被占、有会话标记、账套不是测试账套）。"""


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="对账：我们的只读路由与 U8 报表组件比较（开发时、U8 升级后运行）。")
    parser.add_argument("--lane", action="append", default=[], metavar="通道名=配置文件", help="可重复")
    parser.add_argument("--pair", action="append", nargs="+", default=[], metavar="编号", help="配对编号，可重复")
    parser.add_argument("--all", action="store_true", help="全部配对和内部核对")
    parser.add_argument("--period", default="", help="YYYY-MM；缺省为总账最近已结账的月份")
    parser.add_argument("--out", default="", help="输出目录，缺省为通道 report.dir/reconcile-<时间>")
    parser.add_argument("--set", action="append", default=[], metavar="名称=值", help="指定样本：inv、bank_code、cash_code")
    parser.add_argument("--dry-cap", type=int, default=DRY_CAP, help=f"每个方向最多预演几项（缺省 {DRY_CAP}）")
    parser.add_argument("--timeout", type=float, default=TIMEOUT, help="单次调用超时秒数")
    parser.add_argument("--list", action="store_true", help="列出配对后退出")
    return parser


def list_text() -> str:
    lines = ["配对（我们的路由 ↔ U8 报表组件）："]
    lines += [f"  {p.id:<22} {p.route:<30} {p.report}  {p.family}" for p in ALL_PAIRS]
    lines.append("内部核对（没有 U8 报表组件）：")
    lines += [f"  {item.id:<22} {', '.join(item.routes)}：{item.note}" for item in INTERNALS]
    lines.append("没有 U8 对应报表的路由：")
    lines += [f"  {mark.route:<22} {mark.reason}" for mark in NO_COUNTERPART]
    lines.append("U8 有对应报表、尚未配对：" + "、".join(NOT_PAIRED))
    return "\n".join(lines)


def chosen_ids(args: argparse.Namespace) -> list[str]:
    names = [name for group in args.pair for name in group]
    if args.all and names:
        raise ConfigError("--all 和 --pair 只能给一个")
    if args.all:
        return resolve([p.id for p in ALL_PAIRS] + [item.id for item in INTERNALS])
    if not names:
        raise ConfigError("给出 --pair 或 --all（--list 列出全部）")
    try:
        return resolve(names)
    except ValueError as exc:
        raise ConfigError(str(exc)) from None


def account_refusal(cfg: settings.E2EConfig, operator: Operator, health: dict) -> str:
    """只在测试账套上运行：操作员凭证属于通道账套，账套不在禁止名单，桥没有把它列为只读账套。"""
    if operator.acc != cfg.account:
        return "操作员凭证不属于通道的测试账套"
    if cfg.account in cfg.denied:
        return f"账套 {cfg.account} 在禁止名单里"
    read_only = health.get("read_only_accounts")
    if isinstance(read_only, list) and cfg.account in [str(acc) for acc in read_only]:
        return f"桥把账套 {cfg.account} 列为只读账套（正式账套），对账只在测试账套上运行"
    return ""


def marker_refusal() -> str:
    marker = read_linux_marker()
    if marker is not None:
        owner = str(marker.get("owner") or "")
        return f"通道上有{'调试会话' if owner == 'session' else '回归运行'}的标记（session.json），等它结束再对账"
    return ""


def _stamp() -> str:
    return time.strftime("%Y%m%dT%H%M%SZ", time.gmtime())


def _utc() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _needs(ids: list[str]) -> set[str]:
    out: set[str] = set()
    for one in ids:
        pair = find_pair(one)
        if pair is not None:
            out.update(pair.needs)
    return out


def _call(cfg: settings.E2EConfig, operator: Operator, period: Period) -> U8Call:
    # 登录年度取期间的年度，登录日期取期间最后一天（资金日报的报表日期就是登录日期）。
    return U8Call(cfg.account, str(period.year), operator.code, operator.password, period.last)


def _period(
    args: argparse.Namespace, client: U8CoClient, cfg: settings.E2EConfig, operator: Operator
) -> tuple[Period, str]:
    if args.period:
        return Period.parse(args.period), "指定"
    # 取缺省期间时按通道操作员的年度、今天登录。
    today = datetime.now(ZoneInfo(cfg.timezone)).date().isoformat()
    call = U8Call(cfg.account, operator.year, operator.code, operator.password, today)
    return samples.default_period(Link(client, call), today)


def run_lane(args: argparse.Namespace, label: str, cfg: settings.E2EConfig, ids: list[str]) -> dict:
    operator = load_operator(Path(cfg.operator_file))
    secret = read_service_secret(Path(cfg.secret_file))
    client = U8CoClient(cfg.bridge_url, secret, timeout=args.timeout, long_timeout=args.timeout)
    refusal = marker_refusal() or account_refusal(cfg, operator, client.health())
    if refusal:
        raise Refused(refusal)
    period, source = _period(args, client, cfg, operator)
    link = Link(client, _call(cfg, operator, period))
    found, how = samples.resolve(link, period, _needs(ids), samples.parse_sets(args.set))
    meta = {"lane": label, "acc": cfg.account, "period": period.label, "period_source": source,
            "pairs": ids, "samples": how, "started": _utc()}
    results = [_one(args, Run(link, cfg, operator, source), one, Ctx(period, found)) for one in ids]
    meta["finished"] = _utc()
    return build_doc(meta, results)


def _one(args: argparse.Namespace, run: Run, one: str, ctx: Ctx) -> dict:
    pair = find_pair(one)
    if pair is not None:
        return run_pair(run.link, pair, ctx)
    item = find_internal(one)
    assert item is not None
    # 待制单清单要能制单：没指定期间时用最近已结账月份的下一个月（未结账）。
    period = ctx.period.next() if item.kind == "arap_pending" and run.source != "指定" else ctx.period
    link = run.link.with_call(_call(run.cfg, run.operator, period))
    result = run_internal(link, item, Ctx(period, ctx.samples), args.dry_cap)
    result["period"] = period.label
    return result


def _out_dir(args: argparse.Namespace, cfg: settings.E2EConfig, label: str, many: bool) -> Path:
    if args.out:
        base = Path(args.out).expanduser()
        return base / label if many else base
    return Path(cfg.report_dir) / ("reconcile-" + _stamp())


def lane_main(args: argparse.Namespace, text: str, ids: list[str], many: bool) -> int:
    label, path = parse_lane(text)
    cfg = settings.load_lane(path)
    settings.use(cfg)
    try:
        with session_lock(True):
            doc = run_lane(args, label, cfg, ids)
        json_path, md_path = write_outputs(_out_dir(args, cfg, label, many), doc)
    finally:
        settings.use(None)
    counts = "，".join(f"{key} {value}" for key, value in sorted(doc["summary"].items()))
    print(f"[{label}] 期间 {doc['meta']['period']}：{doc['verdict']}（{counts}）；输出 {json_path}、{md_path}")
    return 0 if doc["verdict"] == "pass" else 1


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    if args.list:
        print(list_text())
        return 0
    try:
        ids = chosen_ids(args)
        if not args.lane:
            raise ConfigError("至少给一条 --lane")
        if args.period:
            Period.parse(args.period)
        samples.parse_sets(args.set)
    except (ConfigError, ValueError) as exc:
        print("参数错误：" + str(exc)[:300], file=sys.stderr)
        return 2
    worst = 0
    for text in args.lane:
        try:
            worst = max(worst, lane_main(args, text, ids, len(args.lane) > 1))
        except (ConfigError, Refused, RuntimeError, OSError, ValueError, U8CoError) as exc:
            print(f"通道 {text.partition('=')[0]}：不能运行（{type(exc).__name__}）：" + str(exc)[:300], file=sys.stderr)
            worst = 2
    return worst


if __name__ == "__main__":
    raise SystemExit(main())

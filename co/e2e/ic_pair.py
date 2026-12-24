"""公司间路由的两账套实测：python -m co.e2e.ic_pair --seller <通道配置> --buyer <通道配置>。

两条通道都要先用 session open 打开会话（桥是当前源码时才有意义，改过桥先 session deploy）；本命令不打开、不关闭、不还原。
步骤见 README「公司间路由」。报告写在卖方通道的 report.dir 下，退出码 0 通过、1 失败或缺少前提。
"""

from __future__ import annotations

import argparse
import json
import signal
from datetime import datetime
from pathlib import Path
from zoneinfo import ZoneInfo

from co.e2e import daytime
from co.e2e.cases import scrub_text
from co.e2e.engine import hold_signals, release_signals
from co.e2e.ic_pair_api import LocalApi
from co.e2e.ic_pair_flow import FAILURES, PairFlow, StepFailed, StepLog, cleanup, say
from co.e2e.ic_pair_lane import LaneRun, locked, pair_lanes
from co.e2e.report import git_sha
from co.e2e.safety import unique_report_dir

ESTIMATE_MIN = 20
LEFT_NOTE = "以下单据没有撤回，由 session reset 或 close 的快照还原清掉"


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="在两条已打开会话的测试通道上，经本机 API 实测公司间生单和对账。")
    parser.add_argument("--seller", required=True, help="卖方通道的 e2e 配置")
    parser.add_argument("--buyer", required=True, help="买方通道的 e2e 配置")
    parser.add_argument("--estimate-min", type=int, default=ESTIMATE_MIN, help="预计用时（分钟）；两个会话的看门狗至少还要剩它加 5 分钟")
    parser.add_argument(daytime.FLAG, action="store_true", help="配置了 business_hours 时仍在业务时间内运行")
    return parser


def _stop_api(flow: PairFlow, api: LocalApi | None, folder: Path) -> None:
    # 先停 API，撤回时才不会还有在途的生单；停不下来也要继续撤回。
    if api is None:
        return
    try:
        (folder / "api.log").write_text(api.stop(), encoding="utf-8")
    except Exception as exc:
        flow.log.add("停止本机 API", "FAIL", f"{type(exc).__name__}: {exc}")


def _wind_down(flow: PairFlow, api: LocalApi | None, folder: Path) -> list[str]:
    """停 API，撤回剩下的单据（先买方后卖方），再看两个会话是否仍有效；返回没撤回的说明。"""
    lanes = (flow.buyer, flow.seller)
    held = hold_signals(flow.seller.run.env.ctx)
    try:
        _stop_api(flow, api, folder)
        left = [text for text in map(cleanup, lanes) if text]
        for lane in lanes:
            try:
                problem = lane.after_problem()
            except Exception as exc:
                problem = f"{lane.title}：运行结束后读不到会话状态：{str(exc)[:120]}"
            if problem:
                flow.log.add("会话状态", "FAIL", problem)
        if left:
            flow.log.add("撤回", "FAIL", "；".join([LEFT_NOTE, *left]))
        return left
    finally:
        release_signals(held)


def _execute(flow: PairFlow, folder: Path) -> list[str]:
    api = None
    try:
        plan = flow.pick()
        ends = (flow.seller.endpoint(), flow.buyer.endpoint())
        api = LocalApi(ends, plan.ic_map(flow.seller.acc, flow.buyer.acc), flow.seller.cfg.timezone, flow.log.needles)
        flow.log.step("启动本机 API", api.start)
        flow.api = api
        flow.scenario()
    except StepFailed:
        pass
    except KeyboardInterrupt:
        flow.log.add("中断", "FAIL", "收到中断，开始撤回")
    except Exception as exc:
        flow.log.add("运行", "FAIL", f"{type(exc).__name__}: {exc}")
    finally:
        left = _wind_down(flow, api, folder)
    return left


def _write_report(flow: PairFlow, folder: Path, left: list[str]) -> int:
    overall = "FAIL" if flow.log.failed else "PASS"
    sides = {name: {"account": lane.acc, "lane": lane.cfg.lane, "session_report_dir": lane.session_dir}
             for name, lane in (("seller", flow.seller), ("buyer", flow.buyer))}
    report = {"mode": "ic-pair", "overall": overall, "gate_evidence": False, "git_sha": git_sha(), **sides,
              "steps": flow.log.rows, "left": left}
    text = json.dumps(report, ensure_ascii=False, indent=2) + "\n"
    (folder / "report.json").write_text(scrub_text(text, flow.log.needles), encoding="utf-8")
    say(str(folder))
    say(overall)
    return 0 if overall == "PASS" else 1


def _run(lanes: list[LaneRun], args: argparse.Namespace) -> int:
    try:
        reasons = [text for text in (lane.refusal(args.estimate_min, args.allow_daytime) for lane in lanes) if text]
        if reasons:
            raise RuntimeError("；".join(reasons))
        seller, buyer = lanes
        stamp = datetime.now(ZoneInfo(seller.cfg.timezone)).strftime("%Y%m%d-%H%M%S")
        folder = unique_report_dir(Path(seller.cfg.report_dir), stamp + "-ic-pair")
        for lane in lanes:
            lane.attach(folder)
        flow = PairFlow(seller, buyer, StepLog([needle for lane in lanes for needle in lane.run.env.ctx.needles]))
        return _write_report(flow, folder, _execute(flow, folder))
    finally:
        for lane in lanes:
            lane.close()


def _on_term(signum, frame) -> None:
    raise KeyboardInterrupt


def main(argv: list[str] | None = None) -> int:
    args = _parser().parse_args(argv)
    signal.signal(signal.SIGTERM, _on_term)
    try:
        lanes = [LaneRun(lane) for lane in pair_lanes(args.seller, args.buyer)]
        with locked(lanes):
            return _run(lanes, args)
    except KeyboardInterrupt:
        say("收到中断")
        return 1
    except FAILURES as exc:
        say("不能运行：" + str(exc)[:600])
        return 1


if __name__ == "__main__":
    raise SystemExit(main())

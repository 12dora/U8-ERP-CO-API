"""命令行入口：u8co-events run | check | status | healthcheck | push-test。

run：一个轮询线程（写出箱）+ 一个发布线程（读出箱发 Redis 或 HTTP 推送）+ 可选的健康检查 HTTP。
每个线程各开一个 Store（SQLite 连接不跨线程）。任一线程异常退出就整体停下、非 0 退出，交给容器重启；
出箱和水位都在 SQLite 里，重启后接着发、接着轮询，不丢事件。

状态库是空的、Redis 里却已经有这些账套的 stream，多半是状态卷丢了：这时照常启动会悄悄重新回填，
丢掉上次水位之后的变化和没发出的事件。所以拒绝启动，除非 run --init 或配置 allow_reseed=true。
"""

from __future__ import annotations

import argparse
import json
import logging
import signal
import sqlite3
import sys
import threading
import time
from collections.abc import Callable, Sequence
from contextlib import closing
from dataclasses import dataclass
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from u8co_events import bridge, config, health
from u8co_events.config import Config, ConfigError
from u8co_events.http_push import ping_row
from u8co_events.outbox import OutboxLoop
from u8co_events.poller import Poller
from u8co_events.publisher import (
    DeliveryUnknown,
    Publisher,
    PublishError,
    RedisStreamsPublisher,
    RedisUnavailable,
    build_publisher,
    describe,
)
from u8co_events.readonly import ReadOnlyState
from u8co_events.source import SOURCE_MODULES, default_factory
from u8co_events.state import Store
from u8co_events.winhost import utf8_stdio

log = logging.getLogger("u8co_events")

EXIT_OK = 0
EXIT_FAIL = 1
EXIT_CONFIG = 2
EXIT_REDIS_DOWN = 3
EXIT_RESEED = 4
# 只用于 push-test：请求已发出，没有收到应答。
EXIT_UNKNOWN = 7

# 停机时在途的桥调用或 HTTP 推送之外再等的秒数；Windows 宿主程序的 EventsSpec 用同一个数。
STOP_MARGIN = 10


class ReseedRefused(RuntimeError):
    """状态库是空的，但 Redis 里已有 stream。"""


class StateUnavailable(RuntimeError):
    """状态库建不了或打不开。"""


@dataclass(frozen=True)
class Failure:
    """命令没有执行成的一类原因：check --json 的 code、文字前缀和退出码。"""

    error: type[Exception]
    code: str
    prefix: str
    exit_code: int


FAILURES = (
    Failure(ConfigError, "config_invalid", "配置错误", EXIT_CONFIG),
    Failure(RedisUnavailable, "redis_unavailable", "Redis 不可用（稍后重试或检查 redis.url）", EXIT_REDIS_DOWN),
    Failure(ReseedRefused, "reseed_refused", "拒绝启动", EXIT_RESEED),
    Failure(StateUnavailable, "state_unavailable", "状态库不可用", EXIT_FAIL),
    Failure(health.ListenFailed, "listen_failed", "拒绝启动", EXIT_FAIL),
)


class Runner:
    """run 子命令的线程编排。"""

    def __init__(self, cfg: Config, lister: Any, publisher: Publisher) -> None:
        self.cfg = cfg
        self.lister = lister
        self.publisher = publisher
        self.stop = threading.Event()
        self.loop: OutboxLoop | None = None
        self.failed: list[str] = []
        self.threads: dict[str, threading.Thread] = {}

    def _guard(self, name: str, body: Callable[[], None]) -> None:
        try:
            body()
        except BaseException:
            log.exception("线程 %s 异常退出，停止服务", name)
            self.failed.append(name)
            self.stop.set()

    def _poll(self) -> None:
        with closing(Store(self.cfg.state_path, self.cfg.codes())) as store:
            Poller(self.cfg, store, self.lister).run_forever(self.stop)

    def _publish(self) -> None:
        pub = self.cfg.publisher
        with closing(Store(self.cfg.state_path, self.cfg.codes())) as store:
            self.loop = OutboxLoop(store, self.publisher, pub.batch, pub.idle_seconds)
            self.loop.run_forever(self.stop)

    def outbox_problems(self) -> list[str]:
        loop = self.loop
        return [] if loop is None else loop.problems()

    def monitor(self) -> health.Monitor:
        return health.Monitor(self.cfg, self.threads, checks=[self.outbox_problems], notes=[self.publisher.warnings])

    def start(self) -> None:
        for name, body in (("outbox", self._publish), ("poller", self._poll)):
            th = threading.Thread(target=self._guard, args=(name, body), name=name, daemon=True)
            self.threads[name] = th
            th.start()

    def wait(self) -> int:
        while not self.stop.wait(1.0):
            if any(not th.is_alive() for th in self.threads.values()):
                self.stop.set()
        # 线程可能正卡在一次桥调用或 HTTP 推送里，合计最多等两个时限中较长的一个再加 STOP_MARGIN。
        push = self.cfg.push
        limit = max(self.cfg.bridge.timeout_seconds, push.timeout_seconds if push else 0) + STOP_MARGIN
        deadline = time.monotonic() + limit
        for th in self.threads.values():
            th.join(max(0.0, deadline - time.monotonic()))
        self.publisher.close()
        return EXIT_FAIL if self.failed else EXIT_OK


def guard_reseed(cfg: Config, publisher: Publisher, fresh: bool, init: bool = False) -> None:
    """状态库为空（fresh）且目标 stream 已存在时拒绝启动（见模块说明）。"""
    if not fresh or not isinstance(publisher, RedisStreamsPublisher):
        return
    existing = publisher.existing_streams([acc.acc for acc in cfg.accounts])
    if not existing:
        return
    if init or cfg.allow_reseed:
        log.warning("状态库是空的，Redis 里已有 %s；按 --init / allow_reseed 重新回填", ", ".join(existing))
        return
    raise ReseedRefused(
        f"状态库 {cfg.state_path} 为空，但 Redis 中已存在 {', '.join(existing)}，可能因状态卷丢失所致。"
        "直接启动将重新回填，并丢失上次水位之后的变更及未发出的事件。"
        "确认从当前重新开始时，请执行 u8co-events run --init（或配置 allow_reseed=true）"
    )


def _open_state(path: str) -> bool:
    """打开状态库，没有就建、旧结构就升级。返回库是不是空的。"""
    try:
        with closing(Store(path)) as store:
            return store.is_fresh()
    except (sqlite3.Error, OSError, RuntimeError) as exc:
        raise StateUnavailable(f"{path}：{exc}") from exc


def _look_at_state(path: str) -> bool:
    """只读地看状态库是不是空的，不建库、不升级结构；没有库文件算空的。"""
    try:
        if not Path(path).exists():
            return True
        with closing(ReadOnlyState(path)) as state:
            return state.is_fresh()
    except (sqlite3.Error, OSError) as exc:
        raise StateUnavailable(f"{path}：{exc}") from exc


def _prepare(cfg: Config, fresh: bool, init: bool = False) -> tuple[Any, Publisher]:
    """启动前检查：数据源模块、密钥和操作员文件、发布目标（Redis 持久化和状态卷是否丢失）。"""
    # 配置里开了、但还没有实现模块的数据源：启动前就报配置错误。
    for name in sorted({name for account in cfg.accounts for name in account.sources if name in SOURCE_MODULES}):
        default_factory(name)
    lister = bridge.build_lister(cfg)
    publisher = build_publisher(cfg)
    try:
        guard_reseed(cfg, publisher, fresh, init)
    except BaseException:
        publisher.close()
        raise
    return lister, publisher


def cmd_run(cfg: Config, args: argparse.Namespace) -> int:
    # 先占住状态地址再开始轮询和发布：端口被占时什么都还没做。
    server = health.bind(cfg.health.listen) if cfg.health.listen else None
    try:
        return _run(cfg, args.init, server)
    finally:
        if server is not None:
            health.stop_server(server)


def _run(cfg: Config, init: bool, server: Any) -> int:
    runner = Runner(cfg, *_prepare(cfg, _open_state(cfg.state_path), init))

    def _on_signal(signum: int, _frame: object) -> None:
        log.info("收到信号 %d，停止", signum)
        runner.stop.set()

    signal.signal(signal.SIGTERM, _on_signal)
    signal.signal(signal.SIGINT, _on_signal)
    # Windows 上外部只能用 Ctrl+Break 通知停止（服务主机用它）。
    if hasattr(signal, "SIGBREAK"):
        signal.signal(signal.SIGBREAK, _on_signal)
    runner.start()
    if server is not None:
        health.start_server(server, runner.monitor(), cfg.state_path, lambda: runner.loop)
    log.info("u8co-events 已启动：%d 个账套，发布到 %s", len(cfg.accounts), cfg.publisher.kind)
    return runner.wait()


def cmd_check(cfg: Config, args: argparse.Namespace) -> int:
    _lister, publisher = _prepare(cfg, _look_at_state(cfg.state_path))
    try:
        if isinstance(publisher, RedisStreamsPublisher) and not args.json:
            print("redis: " + describe(publisher.durability))
    finally:
        publisher.close()
    print(json.dumps({"ok": True, "problems": []}) if args.json else "配置检查通过")
    return EXIT_OK


def cmd_status(cfg: Config, _args: argparse.Namespace) -> int:
    try:
        with closing(ReadOnlyState(cfg.state_path, cfg.codes())) as state:
            report = health.Monitor(cfg).report(state)
    except sqlite3.Error as exc:
        print(f"无法读取状态库 {cfg.state_path}: {exc}", file=sys.stderr)
        return EXIT_FAIL
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return EXIT_OK


def cmd_healthcheck(cfg: Config, _args: argparse.Namespace) -> int:
    return health.probe(cfg.health.listen)


def cmd_push_test(cfg: Config, _args: argparse.Namespace) -> int:
    """发一个测试事件。不打开状态库，服务运行中也能执行。"""
    if cfg.publisher.kind != "http":
        raise ConfigError("push-test 只用于 publisher.kind=http")
    publisher = build_publisher(cfg)
    row = ping_row(cfg.accounts[0].acc, datetime.now(UTC))
    try:
        publisher.publish([row])
    except DeliveryUnknown as exc:
        print(f"测试事件 {row.event_id} 结果未知，请求已发出但未收到应答：{exc}", file=sys.stderr)
        return EXIT_UNKNOWN
    except PublishError as exc:
        print(f"测试事件 {row.event_id} 未送达：{exc}", file=sys.stderr)
        return EXIT_FAIL
    finally:
        publisher.close()
    print(f"测试事件 {row.event_id} 已送达（接收方应答 2xx）")
    return EXIT_OK


COMMANDS: dict[str, Callable[[Config, argparse.Namespace], int]] = {
    "run": cmd_run,
    "check": cmd_check,
    "status": cmd_status,
    "healthcheck": cmd_healthcheck,
    "push-test": cmd_push_test,
}


def parse_args(argv: Sequence[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="u8co-events", description="U8 单据事件服务")
    parser.add_argument("--config", help=f"配置文件（缺省取 U8CO_EVENTS_CONFIG 或 {config.DEFAULT_CONFIG}）".replace("%", "%%"))
    parser.add_argument("-v", "--verbose", action="store_true", help="输出调试日志")
    sub = parser.add_subparsers(dest="command", required=True)
    run = sub.add_parser("run", help="启动轮询和发布")
    run.add_argument(
        "--init",
        action="store_true",
        help="状态库为空而 Redis 里已有 stream 时仍然启动（重新回填，之前没发出的事件会丢）",
    )
    check = sub.add_parser("check", help="检查配置、密钥文件、状态库和发布目标（Redis 持久化和状态卷是否丢失），不轮询、不推送")
    check.add_argument("--json", action="store_true", help="结果为一行 JSON：ok、problems（code、text）")
    sub.add_parser("status", help="打印每种单据的水位、延迟、删除扫描和出箱积压（JSON，只读）")
    sub.add_parser("healthcheck", help="请求本机 /healthz，健康时退出码 0（给容器 HEALTHCHECK 用）")
    sub.add_parser("push-test", help="向 push.url 发一个签名的测试事件（publisher.kind=http），送达时退出码 0，结果未知时 7")
    return parser.parse_args(argv)


def _fail(args: argparse.Namespace, exc: Exception) -> int:
    failure = next(item for item in FAILURES if isinstance(exc, item.error))
    if getattr(args, "json", False):
        # 只含 ASCII：调用方按什么代码页读都一样。
        print(json.dumps({"ok": False, "problems": [{"code": failure.code, "text": str(exc)}]}))
    else:
        print(f"{failure.prefix}: {exc}", file=sys.stderr)
    return failure.exit_code


def _dispatch(args: argparse.Namespace) -> int:
    try:
        cfg = config.load(Path(args.config) if args.config else None)
        return COMMANDS[args.command](cfg, args)
    except tuple(item.error for item in FAILURES) as exc:
        return _fail(args, exc)


def main(argv: Sequence[str] | None = None) -> int:
    utf8_stdio()
    args = parse_args(argv)
    logging.basicConfig(
        level=logging.DEBUG if args.verbose else logging.INFO,
        format="%(asctime)s %(levelname)s %(name)s %(message)s",
        stream=sys.stderr,
    )
    return _dispatch(args)


if __name__ == "__main__":
    sys.exit(main())

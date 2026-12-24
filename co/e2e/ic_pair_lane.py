"""ic_pair 的一侧：一条已打开会话的通道。本命令不打开、不关闭、不还原会话。

settings.conf() 一个进程只有一份，两条通道轮流用：访问某条通道的桥、SQL 或会话标记都放在 LaneRun.active() 里。
"""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import ExitStack, contextmanager
from pathlib import Path

from co.client.u8co_client import U8CoClient
from co.e2e import account_values, daytime, settings
from co.e2e.bridge_job import load_service_secret
from co.e2e.cases import load_operator
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec
from co.e2e.casespec.stock_plus import _Run
from co.e2e.context import Run
from co.e2e.flow import local_day, make_remote, utc_stamp
from co.e2e.guard import fetch_status
from co.e2e.ic_pair_api import Endpoint
from co.e2e.insession import after_run_problem, check_session
from co.e2e.lanelock import session_lock
from co.e2e.markers import read_linux_marker
from co.e2e.multi import Lane, load_lanes
from co.e2e.protect import DEFAULT_RELEASE_CONFIG, ENV_RELEASE_CONFIG, assert_unprotected, load_protected

LABELS = {"seller": "卖方", "buyer": "买方"}


def pair_lanes(seller: str, buyer: str) -> list[Lane]:
    """读两份通道配置；缺正式桥保护配置、同一账套或撞名（load_lanes 核对）、指向正式桥时报错。不连服务器。

    本命令向配置里的 bridge.url 直接发写请求，服务器端的会话核对管不到这个地址，所以保护配置不可省：
    assert_unprotected 按它核对桥的主机（解析后比较）和端口。
    """
    if load_protected() is None:
        raise RuntimeError(f"没有正式桥保护配置，不能运行：用环境变量 {ENV_RELEASE_CONFIG} 指定，或放在 {DEFAULT_RELEASE_CONFIG}")
    lanes = load_lanes(["seller=" + seller, "buyer=" + buyer])
    for lane in lanes:
        assert_unprotected(lane.cfg)
    return lanes


def _marker_mismatch(local: dict | None, secret_file: str) -> str:
    """会话标记只记下了打开时用的桥密钥文件；与现在的配置不同时，配置在打开会话后换了通道。"""
    opened = str((local or {}).get("secret_path") or "")
    if opened and opened != secret_file:
        return "会话打开时用的桥密钥文件与现在的配置不同，先关闭会话再重新打开"
    return ""


class LaneRun:
    def __init__(self, lane: Lane) -> None:
        self.cfg = lane.cfg
        self.title = f"{LABELS[lane.label]} {lane.cfg.account}"
        self.session_dir = ""
        self.remote = None
        self.env: Env | None = None
        self._run: _Run | None = None

    @property
    def acc(self) -> str:
        return self.cfg.account

    @property
    def run(self) -> _Run:
        if self._run is None:
            raise RuntimeError(self.title + " 还没有准备好")
        return self._run

    @contextmanager
    def active(self) -> Iterator[None]:
        settings.use(self.cfg)
        try:
            yield
        finally:
            settings.use(None)

    def refusal(self, estimate_min: int, allow_daytime: bool) -> str:
        """会话是否可用（与 run_e2e --in-session 同一套核对）；不可用时返回原因。"""
        with self.active():
            reason = daytime.refusal(self.cfg.business_hours, allow_daytime, False, minutes=estimate_min)
            local = read_linux_marker()
            self.session_dir = str((local or {}).get("report_dir") or "")
            reason = reason or _marker_mismatch(local, self.cfg.secret_file)
            if not reason:
                self.remote = make_remote()
                reason = check_session(self.remote, local, estimate_min)
        return f"{self.title}：{reason}" if reason else ""

    def attach(self, report_dir: Path) -> None:
        """读操作员和桥密钥，建好请求与 SQL 的上下文。"""
        with self.active():
            ctx = Run(False, report_dir, self.remote or make_remote())
            operator = load_operator(Path(self.cfg.operator_file))
            ctx.needles.append(operator.password)
            load_service_secret(ctx)
            client = U8CoClient(self.cfg.bridge_url, ctx.secret, timeout=90)
            self.env = Env(ctx, client, operator, local_day(), operator.year, utc_stamp())
            self._run = _Run(self.env, CaseSpec("ic-pair-" + self.acc, "公司间路由", (), (), True))
            self.env.bag.update(account_values.parse(self._run.cell(account_values.read_sql())))

    def login(self) -> dict:
        env = self.run.env
        return {"acc": self.acc, "operator": env.operator.code, "password": env.operator.password, "year": env.year, "date": env.today}

    def endpoint(self) -> Endpoint:
        return Endpoint(self.acc, self.cfg.bridge_url, self.cfg.secret_file)

    def after_problem(self) -> str:
        with self.active():
            problem = after_run_problem(fetch_status(self.run.env.ctx.remote, self.run.env.ctx.report_dir, ensure=False))
        return f"{self.title}：{problem}" if problem else ""

    def close(self) -> None:
        """断开本通道的 SQL 工人和 SSH 主连接；会话保持打开。"""
        if self.remote is None:
            return
        with self.active():
            self.remote.close_sql()
            self.remote.close_master()


@contextmanager
def locked(lanes: list[LaneRun]) -> Iterator[None]:
    """两条通道都持独占锁：运行期间 close、reset、call、sql 都不能同时执行。"""
    with ExitStack() as stack:
        for lane in lanes:
            with lane.active():
                stack.enter_context(session_lock(True))
        yield

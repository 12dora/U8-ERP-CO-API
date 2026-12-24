"""设置变更监视的外部动作：读正式桥的设置指纹（只读），在测试通道上跑 session / run_e2e 子进程。

生产只读取：GET meta/settings_fingerprint（co/client 的 U8CoClient.settings_fingerprint，桥服务密钥签名，
不需要操作员口令，不登录 U8）。摘要给各部分哈希；明细（detail=1&part=&offset=&limit=）逐页给该部分的全列行，形状见
settings_watch_sync.py 文件头。这些读取用桥自己的数据库登录，只涉及设置类配置表，不含业务单据。
通道命令每条一个子进程，用 settings.lane_env 选通道配置，与 multi.py 同一做法；
通道锁、业务时间、快照和还原全由这些命令自己负责。编排在 settings_watch.py，单元测试用假的 Ops 替换本模块。
"""

from __future__ import annotations

import json
import subprocess
import sys
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path

from co.client.u8co_client import U8CoClient
from co.client.u8co_errors import U8CoError
from co.e2e import settings_watch_perm
from co.e2e.bridge_job import read_service_secret
from co.e2e.settings import E2EConfig, lane_env, load_lane
from co.e2e.settings_watch_conf import AccountWatch, PermCheckConf

_ROOT = Path(__file__).resolve().parents[2]
PAGE_ROWS = 500
PAGE_CAP = 200
OPEN_TIMEOUT = 1800
SQL_TIMEOUT = 900
E2E_TIMEOUT = 7500
CLOSE_TIMEOUT = 1800
_SHOW = 3


@dataclass(frozen=True)
class Result:
    code: int
    out: str


def check_parts(doc: object, acc: str) -> list[dict]:
    """校验指纹响应 {acc, parts: [{part, label, hash, items} 或 {part, label, error}]}，返回部分列表。

    有分块读取失败（带 error、没有 hash）时抛 RuntimeError：这一轮不能比较，状态不动，次日重试。
    """
    parts = doc.get("parts") if isinstance(doc, dict) else None
    if not isinstance(doc, dict) or str(doc.get("acc") or "") != acc or not isinstance(parts, list) or not parts:
        raise RuntimeError("设置指纹响应格式不对")
    seen: set[str] = set()
    failed: list[str] = []
    for item in parts:
        if not isinstance(item, dict) or not all(isinstance(item.get(k), str) and item[k] for k in ("part", "label")):
            raise RuntimeError("设置指纹响应格式不对")
        if item["part"] in seen:
            raise RuntimeError("设置指纹响应里部分重复")
        seen.add(item["part"])
        if isinstance(item.get("error"), str) and item["error"]:
            failed.append(item["label"])
        elif not isinstance(item.get("hash"), str) or not item["hash"]:
            raise RuntimeError("设置指纹响应格式不对")
    if failed:
        raise RuntimeError("分块读取失败：" + "、".join(failed[:_SHOW]) + (f" 等 {len(failed)} 项" if len(failed) > _SHOW else ""))
    return parts


class LiveOps:
    """正式桥只读调用 + 通道子进程。"""

    def __init__(self) -> None:
        self._clients: dict[str, U8CoClient] = {}

    def _client(self, account: AccountWatch) -> U8CoClient:
        found = self._clients.get(account.acc)
        if found is None:
            found = U8CoClient(account.bridge_url, read_service_secret(Path(account.secret_file)), timeout=120)
            self._clients[account.acc] = found
        return found

    def _get(self, account: AccountWatch, detail: dict | None) -> dict:
        try:
            return self._client(account).settings_fingerprint(account.acc, detail)
        except U8CoError as exc:
            raise RuntimeError(f"正式桥返回 {exc.status} {exc.code}") from None

    def fingerprint(self, account: AccountWatch) -> list[dict]:
        return check_parts(self._get(account, None), account.acc)

    def detail(self, account: AccountWatch, part: str) -> list[dict]:
        """一个部分的全部明细页（offset / limit 分页，直到 has_more 为 false）。"""
        pages: list[dict] = []
        offset = 0
        for _ in range(PAGE_CAP):
            page = self._get(account, {"detail": True, "part": part, "offset": offset, "limit": PAGE_ROWS})
            pages.append(page)
            if page.get("has_more") is not True:
                return pages
            rows = page.get("rows")
            offset += len(rows) if isinstance(rows, list) and rows else PAGE_ROWS
        raise RuntimeError("明细页数超过上限")

    def permissions(self, conf: PermCheckConf) -> dict:
        return settings_watch_perm.fetch(conf)

    def lane_cfg(self, lane: str) -> E2EConfig:
        return load_lane(Path(lane))

    def _run(self, lane: str, module: str, args: list[str], timeout: int) -> Result:
        cmd = [sys.executable, "-m", module, *args]
        try:
            done = subprocess.run(
                cmd, cwd=_ROOT, env=lane_env(Path(lane)), capture_output=True, text=True, timeout=timeout, check=False
            )
        except subprocess.TimeoutExpired:
            return Result(124, "命令超时")
        except OSError as exc:
            return Result(127, "命令启动失败：" + type(exc).__name__)
        return Result(done.returncode, (done.stdout or "") + (done.stderr or ""))

    def session(self, lane: str, args: list[str]) -> Result:
        timeout = {"open": OPEN_TIMEOUT, "close": CLOSE_TIMEOUT}.get(args[0] if args else "", SQL_TIMEOUT)
        return self._run(lane, "co.e2e.session", args, timeout)

    def e2e(self, lane: str, args: list[str]) -> Result:
        return self._run(lane, "co.e2e.run_e2e", args, E2E_TIMEOUT)

    def failed_cases(self, out: str) -> list[str]:
        """run_e2e 输出里的报告目录 → 没通过的用例名；读不到报告返回空列表。"""
        for line in out.splitlines():
            report = Path(line.strip()) / "report.json"
            if line.strip().startswith("/") and report.is_file():
                try:
                    doc = json.loads(report.read_text(encoding="utf-8"))
                except (OSError, json.JSONDecodeError):
                    return []
                rows = doc.get("tests") if isinstance(doc, dict) else None
                return [str(r.get("name")) for r in rows or [] if isinstance(r, dict) and r.get("status") not in ("PASS", "N/A")]
        return []


def push(url: str, status: str, message: str) -> str:
    """Uptime Kuma 推送监控：GET <url>?status=up|down&msg=…&ping=。成功返回空串，失败返回说明。"""
    parts = urllib.parse.urlsplit(url)
    query = urllib.parse.urlencode({"status": status, "msg": message[:200], "ping": ""})
    target = urllib.parse.urlunsplit((parts.scheme, parts.netloc, parts.path, query, ""))
    try:
        with urllib.request.urlopen(target, timeout=15) as response:  # noqa: S310 - 地址来自本机配置，只收 http(s)
            response.read(1024)
    except (OSError, ValueError) as exc:
        return "推送失败：" + type(exc).__name__
    return ""

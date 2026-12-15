"""测试账套维护客户端（仅通过 u8co-api 的 /v1/co/accounts/* 调用，绝不直连桥）。

要求 Bearer 令牌来自信任项配置了 account_ops: true 的调用方，确保与 API 维护权限门禁完全一致。
"""

from __future__ import annotations

import re
import time
from dataclasses import dataclass
from typing import Any

from co.client.u8co_api_http import ApiEndpoint, api_request, resolve_api_url

_ACC_RE = re.compile(r"^[0-9]{3}\Z")
_OP_RE = re.compile(r"^[^\s';]{1,20}\Z")
_JOB_RE = re.compile(r"^[A-Za-z0-9_-]{8,64}\Z")
_TERMINAL_STATES = frozenset(("succeeded", "failed", "interrupted"))
# 同步预演基础超时（秒），与 api/u8co_api/co_client.py::ACCOUNT_DRY_RUN_TIMEOUT 一致；客户端再留余量避免早于 API 断连占锁。
ACCOUNT_DRY_RUN_TIMEOUT = 300.0
_DRY_RUN_CLIENT_MARGIN = 30.0


@dataclass(frozen=True)
class AccountCopySpec:
    """复制账套参数对象（收拢参数个数，避免超过 5 个形参）。"""

    source: str
    target: str
    name: str | None = None
    dry_run: bool = False
    keep_operators: list[str] | None = None


def _valid_acc(value: object, field: str) -> str:
    if type(value) is not str or _ACC_RE.fullmatch(value) is None:
        raise ValueError(f"{field} 必须是 3 位数字账套号")
    return value


def _valid_bool(value: object, field: str) -> bool:
    if type(value) is not bool:
        raise ValueError(f"{field} 必须是布尔")
    return value


def _valid_ops(items: object) -> list[str] | None:
    if items is None:
        return None
    if not isinstance(items, list) or len(items) > 100:
        raise ValueError("keep_operators 必须是不超过 100 项的字符串列表")
    out: list[str] = []
    for raw in items:
        if type(raw) is not str or _OP_RE.fullmatch(raw) is None:
            raise ValueError("keep_operators 含无效操作员编码")
        out.append(raw)
    return out


def _valid_job_id(job_id: object) -> str:
    if type(job_id) is not str or _JOB_RE.fullmatch(job_id) is None:
        raise ValueError("job_id 格式无效")
    return job_id


class U8CoAccountsApiClient:
    """经由 u8co-api（Bearer 令牌 + account_ops 权限）调用测试账套维护接口。"""

    def __init__(self, api_url: str, token: str, timeout: float = 120.0) -> None:
        if not token:
            raise ValueError("缺少访问令牌")
        self._ep = ApiEndpoint(resolve_api_url(api_url), token, timeout)

    def _post_op(self, suffix: str, payload: dict[str, Any], dry_run: bool) -> dict[str, Any]:
        if _valid_bool(dry_run, "dry_run"):
            timeout = max(self._ep.timeout, ACCOUNT_DRY_RUN_TIMEOUT + _DRY_RUN_CLIENT_MARGIN)
            ep = ApiEndpoint(self._ep.base, self._ep.token, timeout)
            return api_request(ep, "POST", f"{suffix}?dry_run=true", payload)
        return api_request(self._ep, "POST", suffix, payload)

    def account_copy(self, spec: AccountCopySpec) -> dict[str, Any]:
        """从来源账套复制新建测试账套；dry_run=True 返回预演计划，否则返回异步任务 id。"""
        source = _valid_acc(spec.source, "source")
        target = _valid_acc(spec.target, "target")
        if source == target:
            raise ValueError("source 与 target 不能相同")
        payload: dict[str, Any] = {"source": source, "target": target}
        if spec.name is not None:
            if type(spec.name) is not str or not 1 <= len(spec.name.strip()) <= 120:
                raise ValueError("name 长度必须在 1 到 120 个字符之间")
            payload["name"] = spec.name.strip()
        keep = _valid_ops(spec.keep_operators)
        if keep is not None:
            payload["keep_operators"] = keep
        return self._post_op("/v1/co/accounts/copy", payload, spec.dry_run)

    def account_refresh(
        self,
        target: str,
        dry_run: bool = False,
        keep_operators: list[str] | None = None,
    ) -> dict[str, Any]:
        """刷新已标记的测试账套（来源取自标记表，保留指定操作员权限）。"""
        payload: dict[str, Any] = {"target": _valid_acc(target, "target")}
        keep = _valid_ops(keep_operators)
        if keep is not None:
            payload["keep_operators"] = keep
        return self._post_op("/v1/co/accounts/refresh", payload, dry_run)

    def account_delete(self, target: str, dry_run: bool = False) -> dict[str, Any]:
        """删除已标记的测试账套（或按失败任务记录清理残留产物）。"""
        payload: dict[str, Any] = {"target": _valid_acc(target, "target")}
        return self._post_op("/v1/co/accounts/delete", payload, dry_run)

    def account_cleanup(self, job_id: str, dry_run: bool = False) -> dict[str, Any]:
        """按失败或中断的维护任务 id 精确清理该任务登记的残留产物。"""
        payload: dict[str, Any] = {"job_id": _valid_job_id(job_id)}
        return self._post_op("/v1/co/accounts/cleanup", payload, dry_run)

    def account_adopt(self, target: str, source: str, confirm: str) -> dict[str, Any]:
        """一次性收编已有测试账套（须经 msdb.restorehistory 证明来源）并写入桥标记表。"""
        dst = _valid_acc(target, "target")
        src = _valid_acc(source, "source")
        if src == dst:
            raise ValueError("source 与 target 不能相同")
        if type(confirm) is not str or confirm != dst:
            raise ValueError("confirm 必须与 target 完全一致")
        payload = {"target": dst, "source": src, "confirm": confirm}
        return api_request(self._ep, "POST", "/v1/co/accounts/adopt", payload)

    def account_list(self) -> dict[str, Any]:
        """列出所有携带有效桥标记的测试账套。"""
        return api_request(self._ep, "GET", "/v1/co/accounts/list")

    def account_job(self, job_id: str) -> dict[str, Any]:
        """查询账套维护异步任务状态、产物与步骤耗时。"""
        return api_request(self._ep, "GET", f"/v1/co/accounts/jobs/{_valid_job_id(job_id)}")

    def account_wait(self, job_id: str, timeout: float = 1800.0, poll_interval: float = 2.0) -> dict[str, Any]:
        """轮询账套维护任务直至进入终态（succeeded / failed / interrupted）或超时。"""
        deadline = time.monotonic() + max(timeout, 0.1)
        interval = max(poll_interval, 0.05)
        while True:
            state = self.account_job(job_id)
            if state.get("status") in _TERMINAL_STATES:
                return state
            if time.monotonic() >= deadline:
                raise TimeoutError(f"等待账套维护任务超时：{job_id}")
            time.sleep(interval)

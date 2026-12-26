"""/v1/co/health 里分流桥（U8CO_BRIDGE_ROUTES_FILE）的探测：并行、短超时、总时限，一个卡住的桥拖不住健康检查。"""

from __future__ import annotations

import time
from concurrent.futures import Future, ThreadPoolExecutor
from typing import Any

from u8co_api.bridge_state import UNREACHABLE, state_of_error
from u8co_api.errors import ApiError

# 所有分流桥合计最多等这么久；单个桥的读取超时见 co_client.PROBE_READ_TIMEOUT（建连 5 秒）。
PROBE_DEADLINE = 10.0
# 桥健康检查里的兼容性自检字段（摘要、差异条数、最近探测时间），原样带上。
COMPAT_KEYS = ("compat", "compat_changes", "compat_checked_at")


class RouteProbes:
    """构造时就把各分流桥的探测并行发出去，调用方同时探测缺省桥；collect 按总时限收结果。"""

    def __init__(self, entries: tuple[tuple[str, tuple[str, ...], Any], ...]) -> None:
        self._deadline = time.monotonic() + PROBE_DEADLINE
        self._pool = ThreadPoolExecutor(max_workers=len(entries), thread_name_prefix="u8co-probe")
        self._pending: list[tuple[str, tuple[str, ...], Future]] = [
            (name, accounts, self._pool.submit(bridge.probe)) for name, accounts, bridge in entries
        ]

    def collect(self) -> list[dict]:
        return [self._one(name, accounts, future) for name, accounts, future in self._pending]

    def close(self) -> None:
        # 不等还没回来的探测：它们最迟在各自的读取超时后自行结束。
        self._pool.shutdown(wait=False, cancel_futures=True)

    def _one(self, name: str, accounts: tuple[str, ...], future: Future) -> dict:
        item: dict = {"route": name, "accounts": list(accounts)}
        try:
            reply = future.result(timeout=max(0.0, self._deadline - time.monotonic()))
        except ApiError as exc:
            item.update(ok=False, error=exc.code, bridge=state_of_error(exc.code))
            return item
        except Exception:
            # 含超过总时限（TimeoutError）和传输异常。
            item.update(ok=False, error="unavailable", bridge=UNREACHABLE)
            return item
        version = reply.get("version") if isinstance(reply, dict) else None
        ok = isinstance(reply, dict) and reply.get("ok") is True
        item.update(ok=ok, version=version if isinstance(version, str) else None)
        if isinstance(reply, dict) and "bridge" in reply:
            item["bridge"] = reply["bridge"]
        # 桥的写入策略状态原样带上（形状由 CoRouteHealth 校验，不认的丢掉）。
        policy = reply.get("write_policy") if isinstance(reply, dict) else None
        if isinstance(policy, dict):
            item["write_policy"] = policy
        # 桥的第二级写入总开关（enableReplicatedWrites）；旧版桥不报则省略。
        replicated = reply.get("replicated_writes") if isinstance(reply, dict) else None
        if isinstance(replicated, bool):
            item["replicated_writes"] = replicated
        # 桥的「登录状态不是 0」自愈（不含操作员）；形状由 CoRouteHealth 校验，不认的丢掉。
        wedged = reply.get("wedged_logins") if isinstance(reply, dict) else None
        if isinstance(wedged, dict):
            item["wedged_logins"] = wedged
        # 桥的兼容性自检摘要；值由 CoRouteHealth 校验，不认的丢掉。
        if isinstance(reply, dict):
            item.update({key: reply[key] for key in COMPAT_KEYS if key in reply})
            item["simulated"] = reply.get("simulated")
        return item

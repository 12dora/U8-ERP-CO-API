"""U8 兼容性自检 compat/status、compat/check。混入 U8CoClient。

status 同 meta：要签名，不带账套和口令，桥不登录 U8；check 是普通的读路由，登录一次，操作员须是账套主管。
桥只告警，差异不会拦任何读写。响应的 summary 只按调用方可见的账套库和服务器范围计算；recorded 是接受基线后自动记录的条目数。
"""

from __future__ import annotations

import json
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call


class U8CoCompatMixin:
    def _call(self, method: str, suffix: str, body: bytes | None, signed: bool) -> dict[str, Any]:
        raise NotImplementedError

    def compat_status(self, detail: bool = False) -> dict[str, Any]:
        """最近一次自检的结果。detail=True 另带 inventory（各范围当前的完整清单）。"""
        if type(detail) is not bool:
            raise ValueError("detail 必须是布尔")
        body = json.dumps({"detail": True} if detail else {}, separators=(",", ":")).encode("ascii")
        return self._call("POST", "/v1/compat/status", body, signed=True)

    def compat_check(self, call: U8Call) -> dict[str, Any]:
        """立即自检，含这次登录的账套库的结构探测。"""
        return self.call("/v1/compat/check", _common(call))

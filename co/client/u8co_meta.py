"""字段元数据 meta 和账套清单 meta/accounts。要签名，不带口令；桥不登录 U8。"""

from __future__ import annotations

import json
from typing import Any


class U8CoMetaMixin:
    def _call(self, method: str, suffix: str, body: bytes | None, signed: bool) -> dict[str, Any]:
        raise NotImplementedError

    def meta(self) -> dict[str, Any]:
        return self._call("POST", "/v1/meta", b"{}", signed=True)

    def account_sets(self, accounts: list[str]) -> dict[str, Any]:
        """accounts 里桥允许的账套：名称、启用年度、本位币、会计期间、是否只读。"""
        if not accounts or any(not isinstance(acc, str) or len(acc) != 3 or not acc.isdigit() for acc in accounts):
            raise ValueError("accounts 必须是非空的三位账套号列表")
        body = json.dumps({"accounts": list(accounts)}).encode("ascii")
        return self._call("POST", "/v1/meta/accounts", body, signed=True)

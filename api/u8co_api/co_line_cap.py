"""单据表体行数上限（默认 500，与桥 LineCap.Default 一致；可由 U8CO_MAX_LINES 覆盖，1 到 2000）。

注意：VOUCHER_LINES_MAX 在模块导入时即解析环境变量 U8CO_MAX_LINES，非法值会触发 SystemExit 拒绝启动；
load_settings() 也会再次调用 parse_max_lines。"""

from __future__ import annotations

import logging
import os
from typing import Any

DEFAULT_MAX_LINES = 500
MIN_MAX_LINES = 1
MAX_MAX_LINES = 2000
# 销售发票参照多张发货单时的来源张数上限（计来源单据张数，不是表体行数）。
SOURCES_MAX = 200
_log = logging.getLogger("u8co.api")


def parse_max_lines(raw: str) -> int:
    """校验 U8CO_MAX_LINES（空取缺省 500；非法值或超范围拒绝启动）。"""
    text = raw.strip()
    if not text:
        return DEFAULT_MAX_LINES
    try:
        val = int(text)
    except ValueError as exc:
        raise SystemExit(f"U8CO_MAX_LINES 必须是 {MIN_MAX_LINES} 到 {MAX_MAX_LINES} 的整数: {raw!r}") from exc
    if not MIN_MAX_LINES <= val <= MAX_MAX_LINES:
        raise SystemExit(f"U8CO_MAX_LINES 必须是 {MIN_MAX_LINES} 到 {MAX_MAX_LINES} 的整数: {raw!r}")
    return val


VOUCHER_LINES_MAX = parse_max_lines(os.environ.get("U8CO_MAX_LINES", ""))


def warn_if_cap_differs(bridge: Any, api_cap: int = VOUCHER_LINES_MAX, timeout: float | None = 8.0) -> bool:
    """启动时比对 API 的 U8CO_MAX_LINES 与桥 meta.features.max_lines；不一致时记警告，连不上桥不阻断启动。"""
    fetch = getattr(bridge, "meta", None)
    if fetch is None:
        return False
    try:
        meta = fetch(timeout=timeout) if timeout is not None else fetch()
    except TypeError:
        try:
            meta = fetch()
        except Exception:
            return False
    except Exception:
        return False
    features = meta.get("features") if isinstance(meta, dict) else None
    bridge_cap = features.get("max_lines") if isinstance(features, dict) else None
    if type(bridge_cap) is int and bridge_cap != api_cap:
        _log.warning("API 单据行数上限 U8CO_MAX_LINES=%d 与桥 maxLines=%d 不一致，请保持两边配置一致", api_cap, bridge_cap)
        return True
    return False

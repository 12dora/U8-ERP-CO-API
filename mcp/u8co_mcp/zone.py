"""时区与「今天」。写法同 API 的 U8CO_TIMEZONE：+HH:MM / -HH:MM 或 IANA 时区名。

zone_of 与 api/u8co_api/config.py、events/u8co_events/zone.py 三处镜像（三个包分别发布），共用 zone_vectors.json 核对。
"""

from __future__ import annotations

import re
from datetime import date, datetime, timedelta, timezone, tzinfo
from zoneinfo import ZoneInfo

_OFFSET = re.compile(r"^([+-])([0-9]{2}):([0-9]{2})\Z")


def zone_of(raw: str) -> tzinfo:
    """解析时区写法，无法识别时抛 ValueError。IANA 时区按日期取偏移（含夏令时）。"""
    match = _OFFSET.fullmatch(raw)
    if match is None:
        try:
            return ZoneInfo(raw)
        except (KeyError, ValueError, OSError):
            raise ValueError(f"必须是 +HH:MM、-HH:MM 或 IANA 时区名（时区名需要时区数据 tzdata）: {raw!r}") from None
    sign, hours, minutes = match.groups()
    if int(hours) > 14 or int(minutes) > 59:
        raise ValueError(f"的时区偏移超出范围: {raw!r}")
    delta = timedelta(hours=int(hours), minutes=int(minutes))
    return timezone(-delta if sign == "-" else delta)


def today_in(zone: tzinfo | None) -> date:
    """该时区的今天；None 为本机时区。"""
    return datetime.now(zone).date()

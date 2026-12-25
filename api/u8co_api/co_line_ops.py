"""请求行的公共处理：键名按小写收拢；修改行（vouchers/update 的 lines）里的控制键 op、line_id 不是单据字段。"""

from __future__ import annotations

LINE_CONTROL_KEYS = frozenset({"op", "line_id"})


def lowered_keys(row: dict) -> dict:
    """键不分大小写：按小写收拢，只差大小写的重复键抛 ValueError。"""
    found: dict = {}
    for key, value in row.items():
        low = str(key).lower()
        if low in found:
            raise ValueError("字段重复 " + str(key))
        found[low] = value
    return found

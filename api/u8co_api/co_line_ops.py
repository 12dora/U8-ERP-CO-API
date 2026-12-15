"""修改行（vouchers/update 的 lines）里的控制键：op（add / update / delete）和 line_id，不是单据字段。"""

from __future__ import annotations

LINE_CONTROL_KEYS = frozenset({"op", "line_id"})

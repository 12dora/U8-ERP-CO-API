"""vouchers/list、vouchers/search 的日期区间与来源单据筛选字段。哪些类型可以按哪种来源筛选由桥判断。"""

from __future__ import annotations

from typing import Annotated, Protocol

from pydantic import Field, StrictInt

# 只限长度：可用的来源类型因单据类型而异，由桥校验并在 400 里列出。
SourceKind = Annotated[str, Field(min_length=1, max_length=40)]
SourceId = Annotated[StrictInt, Field(ge=1, le=2147483647)]
SOURCE_TYPE_DESC = (
    "来源单据类型，与 source_id 或 source_code 之一同时给：只要明细行或生成单据记录了这张来源单据的单据。"
    "各类型可用的来源同 reports/doc_trace 的上游；不支持的组合桥返回 400"
)


def check_source(source_type: str | None, source_id: int | None, source_code: str | None) -> None:
    keys = (source_id is not None) + (source_code is not None)
    if keys != (source_type is not None):
        raise ValueError("source_type 要和 source_id、source_code 之一同时给")


class RangeFilter(Protocol):
    date_from: str | None
    date_to: str | None
    source_type: str | None
    source_id: int | None
    source_code: str | None


def check_range_source(spec: RangeFilter) -> None:
    """日期区间的先后顺序和来源条件。"""
    if spec.date_from and spec.date_to and spec.date_from > spec.date_to:
        raise ValueError("date_from 不能晚于 date_to")
    check_source(spec.source_type, spec.source_id, spec.source_code)

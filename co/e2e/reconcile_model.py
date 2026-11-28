"""对账命令（co.e2e.reconcile）的数据结构：期间、合计项、配对、无对应标记。纯数据，不连网络。

配对 = 我们的一条只读路由 + U8 自己的一张 UAP 报表（经桥的通用报表接口运行），两边用等价的过滤条件。
参数和过滤项由函数按期间和样本（存货、科目等，运行时从测试账套里取，不写进报告）生成。
"""

from __future__ import annotations

import calendar
import re
from dataclasses import dataclass, field
from typing import Any, Callable

_PERIOD = re.compile(r"^(\d{4})-(\d{2})\Z")

MONEY = "money"
QTY = "qty"
COUNT = "count"
# 金额两位小数、数量六位小数（与路由的舍入一致）；两边合计之差不超过容差即相等。
TOLERANCE = {MONEY: 0.01, QTY: 1e-6, COUNT: 0.0}
DIGITS = {MONEY: 2, QTY: 6, COUNT: 0}

# 行数比较：equal 两边粒度相同，必须相等；info 粒度不同，只记录（grain 写明差别）。
COUNT_EQUAL = "equal"
COUNT_INFO = "info"


@dataclass(frozen=True)
class Period:
    year: int
    month: int

    @staticmethod
    def parse(text: str) -> Period:
        match = _PERIOD.fullmatch(text or "")
        if match is None or not 1 <= int(match.group(2)) <= 12 or not 2000 <= int(match.group(1)) <= 2099:
            raise ValueError("--period 要写成 YYYY-MM，例如 2026-08")
        return Period(int(match.group(1)), int(match.group(2)))

    @property
    def first(self) -> str:
        return f"{self.year:04d}-{self.month:02d}-01"

    @property
    def last(self) -> str:
        day = calendar.monthrange(self.year, self.month)[1]
        return f"{self.year:04d}-{self.month:02d}-{day:02d}"

    @property
    def yyyymm(self) -> str:
        return f"{self.year:04d}{self.month:02d}"

    @property
    def label(self) -> str:
        return f"{self.year:04d}-{self.month:02d}"

    def next(self) -> Period:
        if self.month == 12:
            return Period(self.year + 1, 1)
        return Period(self.year, self.month + 1)

    def previous(self) -> Period:
        if self.month == 1:
            return Period(self.year - 1, 12)
        return Period(self.year, self.month - 1)


@dataclass
class Ctx:
    """一次配对运行的输入：期间和样本。样本是测试账套里的编码，只在内存里用，不写进报告。"""

    period: Period
    samples: dict[str, str] = field(default_factory=dict)

    def sample(self, name: str) -> str:
        return self.samples.get(name, "")


Builder = Callable[[Ctx], dict[str, Any]]


@dataclass(frozen=True)
class Total:
    """一项合计。ours：totals.x / 点分路径（首页字段）、sum:x（全部行求和）、count（行数）、last:x（最后一行）。
    u8：U8 结果表的列名或列标题候选，取第一个存在的；都不存在即 unmapped。agg：U8 侧 sum 或 last。"""

    name: str
    ours: str
    u8: tuple[str, ...] = ()
    kind: str = MONEY
    agg: str = "sum"


@dataclass(frozen=True)
class Pair:
    id: str
    title: str
    route: str
    params: Builder
    report: str
    view: str
    filters: Builder
    family: str
    totals: tuple[Total, ...] = ()
    keys: tuple[str, ...] = ()
    u8_keys: tuple[tuple[str, ...], ...] = ()
    count: str = COUNT_EQUAL
    grain: str = ""
    needs: tuple[str, ...] = ()
    items: str = "items"
    # U8 结果里要先去掉的行：(列候选, 取值)，例如明细账的「本月合计」「本年累计」行。
    u8_skip: tuple[tuple[tuple[str, ...], tuple[str, ...]], ...] = ()
    # U8 报表没有等价的日期过滤项时，按这一列（候选）在本期内的行比较；空表示不按日期筛。
    u8_window: tuple[str, ...] = ()


@dataclass(frozen=True)
class Internal:
    """没有 U8 报表组件、用内部恒等式核对的项（reconcile_internal 里按 kind 执行）。"""

    id: str
    title: str
    kind: str
    routes: tuple[str, ...]
    note: str = ""


@dataclass(frozen=True)
class NoCounterpart:
    route: str
    reason: str

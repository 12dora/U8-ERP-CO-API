"""模拟的单据类型。主键、行主键、可写字段取自元数据快照，这里只列快照里没有的：往来单位列、日期列和来源关系。"""

from __future__ import annotations

from dataclasses import dataclass

from co.simbridge import snapshot
from co.simbridge.errors import unsupported


@dataclass(frozen=True)
class Kind:
    name: str
    partner: str  # 表头往来单位列
    archive: str  # 往来单位的档案
    date: str
    source: str = ""  # 参照的来源类型
    link: str = ""  # 表体上的来源行主键列
    done: str = ""  # 来源行上由本类型累计的数量列

    @property
    def line_id(self) -> str:
        return snapshot.kinds()[self.name]["tables"]["line_id"].lower()

    @property
    def closable(self) -> bool:
        return snapshot.kinds()[self.name]["ops"]["close"]


_ALL = (
    Kind("sale_order", "ccuscode", "customer", "ddate"),
    Kind("dispatch", "ccuscode", "customer", "ddate", "sale_order", "isosid", "ifhquantity"),
    Kind("sale_invoice", "ccuscode", "customer", "ddate", "dispatch", "idlsid", "isettlequantity"),
    Kind("purchase_order", "cvencode", "vendor", "dpodate"),
    Kind("purchase_in", "cvencode", "vendor", "ddate", "purchase_order", "iposid", "ireceivedqty"),
)
KINDS = {kind.name: kind for kind in _ALL}


def kind_of(name: object) -> Kind:
    found = KINDS.get(name) if isinstance(name, str) else None
    if found is None:
        raise unsupported(f"单据类型 {name}", "type")
    return found


def children_of(kind: str) -> list[Kind]:
    return [item for item in _ALL if item.source == kind]

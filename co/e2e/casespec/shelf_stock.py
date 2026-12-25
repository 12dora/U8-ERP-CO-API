"""保质期存货出库用例的公共部分：自建存货、备料、按单据核对批次日期和结存。

出库方向的单据行不给日期，桥按结存带；核对行上七个日期列与备料时的结存记录一致，保存、审核、弃审后结存里
不多出另一组日期的记录，删除后结存完全复原。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.casespec.made_inv import Made, made_inventory
from co.e2e.casespec.shelf_out_sql import codes_sql, line_rows_sql, pos_rows_sql, stock_rows_sql
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run

CREATE = "/v1/vouchers/create"
UPDATE = "/v1/vouchers/update"
DELETE = "/v1/vouchers/delete"
VERIFY = "/v1/vouchers/verify"
MEMO = "u8co e2e shelf"
LOT = "E2ELOT"
LOT2 = "E2ELOT2"
# 备料入库带档案的保质期天数（U8 客户端入库时也带）；缺了它，改批号会让 U8 清掉原批号结存的生产日期。
SHELF_DAYS = {"imassdate": 30, "cmassunit": "日"}
_FLAGS = {"bInvBatch": 1, "bInvQuality": 1, "iMassDate": 30, "cMassUnit": 3, "bSerial": 0, "bPropertyCheck": 0}


def span(today: str, back: int) -> tuple[str, str]:
    """今天往前 back 天生产、按档案保质期 30 天到期的一组日期。日期与保质期对得上，U8 保存时不会重算生产日期。"""
    made = date.fromisoformat(today) - timedelta(days=back)
    return made.isoformat(), (made + timedelta(days=30)).isoformat()


class Item:
    """本用例新建的保质期存货和它的备料日期。"""

    def __init__(self, run: _Run, made: Made, template: str) -> None:
        codes = run.pick(codes_sql(), 3)
        if codes is None:
            raise _NotApplicable("账套缺末级收发类别或客户")
        self.rd_in, self.rd_out, self.customer = codes
        self.run = run
        # 货位仓的用例置 True：结存按货位结存核对。
        self.binned = False
        self.inv = made_inventory(run, made, template, "9196", _FLAGS)
        self.made, self.valid = span(run.env.today, 0)

    def lot(self, **more: object) -> dict:
        return {"cbatch": LOT, "dmadedate": self.made, "dvdate": self.valid, **SHELF_DAYS, **more}

    def stock_in(self, wh: str, lines: list[dict]) -> int:
        """其他入库并审核（备料），清理时弃审删除。"""
        head = {"ddate": self.run.env.today, "cwhcode": wh, "crdcode": self.rd_in, "cmemo": MEMO}
        doc = self.run.made(CREATE, {"type": "other_in", "head": head, "lines": lines}, "备料其他入库")
        self.run.drop("other_in", doc)
        verify(self.run, "other_in", doc)
        return doc

    def records(self) -> list[str]:
        sql = pos_rows_sql(self.inv) if self.binned else stock_rows_sql(self.inv)
        return self.run.cells(sql)

    def held(self) -> list[str]:
        """有数量的结存记录：仓库或货位、批号、生产日期、失效日期、数量。

        U8 删单后可能留下数量全 0 的记录，并可能在保存时按档案补保质期列，这两样不算差异。
        """
        rows = [row.split("|") for row in self.records()]
        return ["|".join(row[:4] + row[9:]) for row in rows if any(float(value or 0) for value in row[9:])]


def verify(run: _Run, kind: str, doc: int) -> None:
    run.ok(VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
    run.unverify(kind, doc)


def _dates(record: str) -> str:
    # 第 2 段起是批号和七个日期列。
    return "|".join(record.split("|")[1:9])


def lot_dates(item: Item) -> set[str]:
    """结存里各组（批号、七个日期列）。"""
    return {_dates(record) for record in item.records()}


def lines_match(item: Item, kind: str, doc: int, want: set[str], what: str) -> None:
    rows = item.run.cells(line_rows_sql(kind, doc, item.inv))
    if not rows:
        raise _Fail(f"{what}：单据 {doc} 没有该存货的行")
    for row in rows:
        if row.strip() not in want:
            raise _Fail(f"{what}：行上批次日期 {row} 与结存 {sorted(want)} 不一致"[:240])


def _days(dates: set[str]) -> set[str]:
    # 批号、生产日期、失效日期。
    return {"|".join(row.split("|")[:3]) for row in dates}


def same_lots(item: Item, want: set[str], what: str) -> None:
    extra = _days(lot_dates(item)) - _days(want)
    if extra:
        raise _Fail(f"{what}：结存多出另一组日期 {sorted(extra)}"[:240])


def checked(item: Item, kind: str, doc: int, base: set[str], what: str) -> None:
    """保存后的单据：行上日期、结存；审核、弃审后再看结存。末尾弃审（删除由调用方做）。"""
    lines_match(item, kind, doc, base, what)
    same_lots(item, base, what + "保存后")
    verify(item.run, kind, doc)
    same_lots(item, base, what + "审核后")
    item.run.settle(1)
    same_lots(item, base, what + "弃审后")


def cycle(item: Item, kind: str, body: dict, what: str) -> None:
    """新增 → 核对 → 审核 → 弃审 → 删除，结存复原。"""
    run = item.run
    before = item.held()
    base = lot_dates(item)
    doc = run.made(CREATE, body, what)
    run.drop(kind, doc)
    checked(item, kind, doc, base, what)
    run.settle(1)
    after = item.held()
    if after != before:
        raise _Fail(f"{what}：删除后结存没有复原 {before} → {after}"[:240])

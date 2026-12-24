"""挑科目：按科目档案的标志（银行、往来辅助核算、受控系统、科目类型、余额方向）和基本科目设置取。

常用的标准科目编码只用来排序：账套里有时取它们，没有时取其余符合条件的科目。
拼进 SQL 的只有本模块的常量和调用方写的表别名。
"""

from __future__ import annotations

from dataclasses import dataclass


@dataclass(frozen=True)
class Role:
    # 条件和次级排序里的 {a} 是科目表（code）的别名。
    where: str
    # 常用编码前缀，按优先级分组，同组不分先后。
    usual: tuple[tuple[str, ...], ...]
    then: str = ""
    # 基本科目设置（Ap_InputCode）里的（列, cNote_f）：常用编码都不在时优先取配置的科目。
    configured: tuple[str, str] | None = None

    def filter(self, alias: str) -> str:
        return self.where.format(a=alias)

    def _rank(self, alias: str) -> str:
        groups = [" OR ".join(f"{alias}.ccode LIKE N'{prefix}%'" for prefix in group) for group in self.usual]
        if self.configured:
            column, note = self.configured
            groups.append(
                f"{alias}.ccode IN (SELECT i.{column} FROM dbo.Ap_InputCode AS i"
                f" WHERE i.cNote_f = N'{note}' AND i.iyear = {alias}.iyear)"
            )
        whens = " ".join(f"WHEN {cond} THEN {rank}" for rank, cond in enumerate(groups))
        return f"CASE {whens} ELSE {len(groups)} END"

    def order(self, alias: str) -> str:
        """ORDER BY 的内容：常用编码、次级排序、科目编码。"""
        then = (self.then.format(a=alias),) if self.then else ()
        return ", ".join((self._rank(alias), *then, alias + ".ccode"))


_NOT_CASH = "ISNULL({a}.bbank, 0) = 0 AND ISNULL({a}.bcash, 0) = 0"


def _controlled_first(system: str) -> str:
    return "CASE WHEN UPPER(LTRIM(RTRIM(ISNULL({a}.cother, N'')))) = N'" + system + "' THEN 0 ELSE 1 END"


# 应收、应付往来受控科目：带客户（供应商）往来辅助核算，本系统受控的优先。
CONTROL = {
    "AR": Role("{a}.bcus = 1", (("1122",),), _controlled_first("AR"), ("cArCode", "kzkm")),
    "AP": Role("{a}.bsup = 1", (("2202",),), _controlled_first("AP"), ("cApCode", "kzkm")),
}
BANK = Role("{a}.bbank = 1", (("1002",),))
PROFIT_LOSS = Role("{a}.cclass = N'损益'", (("6",),))
EXPENSE_OR_COST = Role("{a}.cclass IN (N'损益', N'成本')", (("5", "6"),))
# 财务费用（汇兑损益）：名称带「汇兑」的优先。
FINANCE_EXPENSE = Role("{a}.cclass = N'损益'", (("6603",),), "CASE WHEN {a}.ccode_name LIKE N'%汇兑%' THEN 0 ELSE 1 END")
# 收入科目的常用一级。
INCOME_USUAL = "60"
NOTES_PAYABLE = Role("{a}.cclass = N'负债' AND ISNULL({a}.bbank, 0) = 0", (("2201",),), _controlled_first("AP"))
# 坏账准备是资产类的贷方科目；减值损失是损益类的借方科目。
BAD_DEBT_PROVISION = Role("{a}.cclass = N'资产' AND ISNULL({a}.bproperty, 1) = 0", (("1231",),))
IMPAIRMENT_LOSS = Role("{a}.cclass = N'损益' AND ISNULL({a}.bproperty, 1) = 1", (("6701", "6702"),))
# 应收单、应付单表体的对方科目（调用方另限定不带辅助核算）。
BILL_COUNTER = {
    "AR": Role(
        "{a}.cclass IN (N'损益', N'负债') AND " + _NOT_CASH,
        (("6001",), ("6051",), ("6301",), ("2241",)),
        configured=("cArCode", "xssrkm"),
    ),
    "AP": Role(
        "{a}.cclass IN (N'损益', N'资产', N'负债') AND " + _NOT_CASH,
        (("6401",), ("1403",), ("6602",), ("2241",)),
        configured=("cApCode", "cgkm"),
    ),
}

"""经营管理查询 mgmt/bs（资产负债表）、mgmt/ratios（财务比率）的请求模型和接口说明。

公共字段（logins、fiscal_year、期间、consolidate）和响应信封在 co_models_mgmt。
"""

from __future__ import annotations

from pydantic import Field, StrictBool

from u8co_api.co_models_mgmt import MgmtIn

_UNPOSTED = "为 true 时含未记账凭证（不含作废）"


class MgmtBsIn(MgmtIn):
    include_unposted: StrictBool = Field(False, description=_UNPOSTED)


class MgmtRatiosIn(MgmtIn):
    include_unposted: StrictBool = Field(False, description=_UNPOSTED + "，资产负债表和利润表一致")


BS_SUMMARY = "查询资产负债表"
BS_HELP = (
    "按账套出具资产负债表，opening 为 period_from 期初、closing "
    "为 period_to 期末（只读）。多个账套缺省合并并抵销公司间内部往来，consolidate=false "
    "不合并。"
)
RATIOS_SUMMARY = "查询财务比率"
RATIOS_HELP = (
    "按同一期间的资产负债表和利润表计算偿债、杠杆、盈利和营运比率（只读）。多个账套缺省合并，"
    "consolidate=false 不合并；取不到的比率为 null，原因见 missing。"
)

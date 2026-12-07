"""销售订单锁定与解锁（vouchers/lock）。校验规则与桥的 RequestsLock / VoucherLock 一致；采购订单暂不支持。"""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag

_OUT = ConfigDict(extra="ignore")
_ID_MAX = 2147483647

# 采购订单锁定暂不支持：U8 采购组件 DoLock 实测一律拒绝（「本张已经被修改,不能锁定.」），在模型上 400。
LockType = Literal["sale_order"]

LOCK_SUMMARY = "锁定或解锁单据"
LOCK_HELP = (
    "锁定或解锁销售订单，整单锁定，不按行。"
    "只有锁定人本人能解锁；订单被他人锁定时，修改、删除、审核、弃审都返回 409 state_mismatch。"
)


class CoLockIn(CoAuth):
    type: LockType = Field(..., description="可锁定的单据类型：销售订单（采购订单暂不支持）")
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键，1 到 2147483647")
    action: Literal["lock", "unlock"] = Field(..., description="lock 锁定，unlock 解锁")
    dry_run: DryRunFlag = False


class CoLockOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已锁定或解锁")
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    action: Literal["lock", "unlock"] = Field(description="lock 锁定，unlock 解锁")
    locked: bool = Field(description="回读的表头锁定人是否非空")
    locker: str = Field(description="锁定人（操作员姓名）。解锁后为空")
    already: bool | None = Field(None, description="本人此前已锁定、这次没有再调用 U8 时为 true。其它情况省略")

"""人员设置 / 取消业务员 /v1/co/archives/person_salesperson：走人员档案的 EAI 修改，只带「是否业务员」（及业务部门、有效日期）。"""

from __future__ import annotations

from typing import Annotated

from pydantic import BaseModel, Field, StrictBool, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arc import Code, check_read_code
from u8co_api.co_models_arc_cus import TRIMMED, check_ymd
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

# 业务部门编码最长 12（Person.cDepCode），写法同档案编码。
Dept = Annotated[
    str,
    Field(
        pattern=rf"^{TRIMMED.pattern}$",
        min_length=1,
        max_length=12,
        description="业务部门编码，1 到 12 个字符，首尾不能有空白，不含控制字符；须是已有的末级部门",
        examples=["D901"],
    ),
]

PERSON_SALESPERSON_HELP = op_doc(
    "设置或取消人员的业务员身份（U8「设置业务员」）。"
    "设为业务员须有业务部门（dept 缺省取人员档案的部门）；已在总账辅助核算中使用的人员不能取消。"
)


class ArcPersonSalespersonIn(CoAuth):
    code: Code = Field(description="人员编码")
    salesperson: StrictBool = Field(description="true 设为业务员，false 取消业务员")
    dept: Dept | None = Field(None, description="业务部门；只在 salesperson 为 true 时给，缺省取人员档案的部门")
    valid_date: str | None = Field(None, description="业务员有效日期 yyyy-MM-dd；只在 salesperson 为 true 时给，缺省取登录日期")
    expect: StrictBool | None = Field(None, description="调用方认为的当前是否业务员；省略则不校验")
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"person:{self.code}"

    @field_validator("dept", "valid_date", "expect", mode="before")
    @classmethod
    def _explicit(cls, value: object) -> object:
        # 省略时不进桥请求体；显式给出就不能是 null。
        if value is None:
            raise ValueError("不能为 null，不需要时请省略")
        return value

    @field_validator("valid_date")
    @classmethod
    def _date(cls, value: str | None) -> str | None:
        return value if value is None else check_ymd(value, "valid_date")

    @model_validator(mode="after")
    def _check(self) -> ArcPersonSalespersonIn:
        check_read_code("person", self.code, "code")
        if not self.salesperson and (self.dept is not None or self.valid_date is not None):
            raise ValueError("dept、valid_date 只在设为业务员时使用")
        return self


class ArcPersonSalespersonOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    archive: Scalar = Field(None, description="固定为 person")
    code: Scalar = Field(None, description="人员编码")
    salesperson: bool | None = Field(None, description="处理后是否业务员")
    changed: bool | None = Field(None, description="是否调用了 U8；已是请求的状态时为 false")

"""客户专管业务员 /v1/co/archives/customer_person：只改 Customer.cCusPPerson，不走 EAI。"""

from __future__ import annotations

from typing import Annotated

from pydantic import BaseModel, Field, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arc import Code, check_read_code
from u8co_api.co_models_arc_cus import TRIMMED
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

# 业务员编码最长 20（Person.cPersonCode），写法同档案编码。
Person = Annotated[
    str,
    Field(
        pattern=rf"^{TRIMMED.pattern}$",
        min_length=1,
        max_length=20,
        description="目标专管业务员编码（Person.cPersonCode），1 到 20 个字符，首尾不能有空白，不含控制字符",
        examples=["P900011"],
    ),
]

CUSTOMER_PERSON_HELP = op_doc(
    "只改客户档案的专管业务员，不改银行账号等无关列。"
    "分管部门为空或与原业务员的部门一致时，同步改为新业务员的部门；建议带 expect 核对当前值。"
)


class ArcCustomerPersonIn(CoAuth):
    code: Code
    person: Person
    expect: str | None = Field(
        None,
        max_length=20,
        description="调用方认为的当前专管业务员编码。空串表示当前为空；省略则不校验",
        examples=["P900012"],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"customer:{self.code}"

    @field_validator("expect")
    @classmethod
    def _expect(cls, value: str | None) -> str | None:
        if value is None or value == "":
            return value
        if TRIMMED.fullmatch(value) is None:
            raise ValueError("expect 必须是 1 到 20 个字符，首尾不能有空白，不含控制字符")
        return value

    @model_validator(mode="after")
    def _code(self) -> ArcCustomerPersonIn:
        check_read_code("customer", self.code, "code")
        return self


class ArcCustomerPersonOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    code: Scalar = Field(None, description="客户编码")
    before: Scalar = Field(None, description="修改前的专管业务员编码；空则为 null")
    after: Scalar = Field(None, description="修改后的专管业务员编码")
    dept_before: Scalar = Field(None, description="修改前的分管部门编码；空则为 null")
    dept_after: Scalar = Field(None, description="修改后的分管部门编码；空则为 null")
    dept_note: Scalar = Field(
        None,
        description="未修改分管部门的原因（新部门不存在、非末级或已停用）；已修改或无需修改时为 null",
    )

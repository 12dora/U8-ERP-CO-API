"""客户字段 /v1/co/archives/customer_fields：按白名单改 Customer 的列（键表见 keys 模块），不走 EAI。"""

from __future__ import annotations

from pydantic import BaseModel, Field, StrictStr, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arc import Code, check_read_code
from u8co_api.co_models_arc_cusfields_keys import (
    FIELD_KEYS,
    KEYS,
    check_date_order,
    check_expect_value,
    check_key_names,
    check_value,
)
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

CUSTOMER_FIELDS_HELP = op_doc(
    "按白名单只改客户档案的指定列，不会像 archives/update 那样清空银行账号等无关列。"
    "键表见文档页；建议带 expect 核对当前值，防止并发覆盖。"
)


def _check_fields(fields: dict[str, str]) -> None:
    check_key_names(fields, "fields", FIELD_KEYS)
    for key, value in fields.items():
        check_value(KEYS[key], value, f"fields.{key}")
    check_date_order(fields)


def _check_expect(expect: dict[str, str], fields: dict[str, str]) -> None:
    check_key_names(expect, "expect", tuple(fields))
    for key, value in expect.items():
        check_expect_value(KEYS[key], value, f"expect.{key}")


class ArcCustomerFieldsIn(CoAuth):
    code: Code
    fields: dict[str, StrictStr] = Field(
        description="要改的列：键见文档页（全小写）；值都是字符串，空串清空（必填键、0/1 键除外）；日期 yyyy-MM-dd；数值写十进制小数",
        examples=[{"abbrname": "示例简称", "contact": "联系人甲", "bank_open": "示例银行", "end_date": "2026-10-20"}],
    )
    expect: dict[str, StrictStr] | None = Field(
        None,
        description="调用方认为的当前值，键须在 fields 里；空串表示当前为空。省略则不校验（不建议）",
        examples=[{"abbrname": "示例客户有限公司", "contact": "", "bank_open": "", "end_date": ""}],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"customer:{self.code}"

    @model_validator(mode="after")
    def _check(self) -> ArcCustomerFieldsIn:
        check_read_code("customer", self.code, "code")
        if not self.fields:
            raise ValueError("fields 至少要有一项")
        _check_fields(self.fields)
        if self.expect is not None:
            _check_expect(self.expect, self.fields)
        return self


class ArcCustomerFieldsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    code: Scalar = Field(None, description="客户编码")
    changed: bool | None = Field(None, description="是否写了库；请求值都已等于当前值时为 false")
    before: dict[str, Scalar] | None = Field(None, description="修改前请求 fields 里各键的值（空为空串）")
    after: dict[str, Scalar] | None = Field(None, description="修改后（写后回读）请求 fields 里各键的值")

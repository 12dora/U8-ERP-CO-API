"""人员对应操作员 /v1/co/archives/person_operator：受控 SQL 只写账套库的对应表 UserHrPersonContro，系统库只读。"""

from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, Field

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arc import Code
from u8co_api.co_models_arc_cus import TRIMMED
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

# 被对应的操作员编码最长 20（UA_User.cUser_Id），写法同档案编码。
# 键名是 user：请求里的 operator 已经是登录用的操作员。
TargetUser = Annotated[
    str,
    Field(
        pattern=rf"^{TRIMMED.pattern}$",
        min_length=1,
        max_length=20,
        description="U8 操作员编码，1 到 20 个字符，首尾不能有空白，不含控制字符",
        examples=["op001"],
    ),
]

PERSON_OPERATOR_HELP = op_doc(
    "建立或解除人员与 U8 操作员的对应，只写账套库的对应表。"
    "一个人员只对应一个操作员，反之亦然；已对应的须先 unlink 再 link。"
)


class ArcPersonOperatorIn(CoAuth):
    person: Code = Field(description="人员编码")
    user: TargetUser = Field(description="被对应的操作员编码；不是登录用的 operator")
    action: Literal["link", "unlink"] = Field(description="link 建立对应，unlink 解除")
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"person:{self.person}"


class ArcPersonOperatorOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    person: Scalar = Field(None, description="人员编码（库里存的写法）")
    user: Scalar = Field(None, description="被对应的操作员编码（库里存的写法）")
    linked: bool | None = Field(None, description="处理后是否对应：link 为 true，unlink 为 false")

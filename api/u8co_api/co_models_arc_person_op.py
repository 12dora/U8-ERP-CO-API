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
    "建立或解除人员与 U8 操作员的对应（U8 人员档案的「对应操作员」）。",
    (
        "用法",
        (
            "person 是人员编码，user 是被对应的操作员编码（请求里的 operator 是登录用的操作员）；action 为 link 建立对应、unlink 解除",
            "一个人员只对应一个操作员，一个操作员只对应一个人员；已对应的要先 unlink 再 link，不会自动替换",
            "unlink 要求这一对正是现有的对应；操作员即使已从系统中删除也能解除",
            "dry_run 为 true 时真实执行并回读，提交前回滚（rollback），库不变",
        ),
    ),
    (
        "规则",
        (
            "只写账套库的对应表，不改人员档案，也不新增或修改系统库里的操作员",
            "操作员须存在、不是系统管理员（admin）且未停用；人员须在人员档案里",
            "账套启用了离职停用操作员的人事参数时，不在职的人员不能建立对应（U8 会同时停用操作员，本接口不改系统库）",
            "一个事务内先锁人员行和对应记录（系统库的操作员行只读、不加锁）再写，写后回读，提交后在新连接上再核对一次；解除即还原",
            "操作员须有「对应操作员」权限（AS020R），不连带人员档案编辑（AS020）和设置业务员（AS020T）；人员须在数据权限内，所在部门也须在部门权限内",
            "锁键 arc:person:<人员编码>、arc:write",
            "写入分类 (archives, person_operator)：放行 archives/update 不连带放行本路由；只读账套上返回 403 account_read_only",
        ),
    ),
    (
        "错误",
        (
            "404 not_found：人员不存在，或 link 时操作员不存在",
            "409 state_mismatch：link 时人员或操作员已有对应、操作员已停用、人员不在职（见上）；unlink 时没有这一对对应。"
            "error.detail.current 给现有的对应（user 或 person，空串表示没有）",
            "504 outcome_unknown：提交后回读与请求不一致，先 archives/get 查人员或操作员核对再决定是否重试",
        ),
    ),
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

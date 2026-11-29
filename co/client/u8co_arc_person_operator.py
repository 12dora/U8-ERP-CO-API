"""人员对应操作员（archives/person_operator，受控 SQL 只写账套库的 UserHrPersonContro）：arc_person_operator。混入 U8CoClient。

link=True 建立人员与操作员的对应，False 解除。user 是被对应的操作员编码（请求里的 operator 是登录用的操作员，所以键名叫 user）。
一个人员只对应一个操作员、一个操作员只对应一个人员；已对应的要先解除再建立，不会自动替换（409 state_mismatch，
error.detail.current 给现有的对应）。预演（dry_run）真实执行并回读，提交前回滚。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common, _text
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

_CODE_MAX = 30
_USER_MAX = 20


@dataclass(frozen=True)
class PersonOperator:
    """一次对应：person 人员编码；user 被对应的操作员编码；link 为真建立、为假解除。"""

    person: str
    user: str
    link: bool = True


class U8CoArcPersonOperatorMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def arc_person_operator(
        self, call: U8Call, ask: PersonOperator, idempotency_key: str | None = None
    ) -> dict[str, Any]:
        if type(ask.link) is not bool:
            raise ValueError("link 必须是布尔值")
        body = _common(call)
        body["person"] = _text(ask.person, "人员编码 person", _CODE_MAX)
        body["user"] = _user(ask.user)
        body["action"] = "link" if ask.link else "unlink"
        return self.call("/v1/archives/person_operator", with_key(body, idempotency_key))


def _user(value: str) -> str:
    text = _text(value, "操作员编码 user", _USER_MAX)
    if text != text.strip():
        raise ValueError("操作员编码 user 首尾不能有空白")
    return text

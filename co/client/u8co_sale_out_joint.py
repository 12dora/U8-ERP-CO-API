"""销售出库单修改的复合参数（vouchers/update type=sale_out）：dispatch、reverify、unverify，与桥 SaleOutJointReq、API co_sale_out_joint 一致；
以及参照生单的 code_to_head（接收最终单号的表头扩展自定义项）、allow_over_dispatch（按库存选项超发），与桥、API co_gen_sale_out 一致。

客户端只查形状和类型名，原样转给服务；来源核对、事务、结账、超发货单、库存由桥和 U8 判断。
"""

from __future__ import annotations

from typing import Any

JOINT_KEYS = ("dispatch", "reverify", "unverify")
GEN_KEYS = ("code_to_head", "allow_over_dispatch")


def code_fields(kind: str, names: Any) -> dict[str, Any]:
    """生单的 code_to_head：None 返回 {}；别的类型或不是非空的字段名列表抛 ValueError。"""
    if names is None:
        return {}
    if kind != "sale_out":
        raise ValueError("只有参照生成销售出库单收 code_to_head")
    if not isinstance(names, (list, tuple)) or not names or not all(type(name) is str for name in names):
        raise ValueError("code_to_head 必须是字段名（chdefineN）的列表")
    return {"code_to_head": list(names)}


def over_fields(kind: str, allow: Any) -> dict[str, Any]:
    """生单的 allow_over_dispatch：None 返回 {}；别的类型或不是布尔值抛 ValueError。"""
    if allow is None:
        return {}
    if kind != "sale_out":
        raise ValueError("只有参照生成销售出库单收 allow_over_dispatch")
    if type(allow) is not bool:
        raise ValueError("allow_over_dispatch 必须是布尔值")
    return {"allow_over_dispatch": allow}


def joint_fields(kind: str, extra: Any) -> dict[str, Any]:
    """extra 是 {dispatch?, reverify?, unverify?}；None 或空返回 {}。别的类型带了、键不认识、类型不对抛 ValueError。"""
    if not extra:
        return {}
    if not isinstance(extra, dict):
        raise ValueError("dispatch / reverify / unverify 必须放在对象里")
    unknown = [key for key in extra if key not in JOINT_KEYS]
    if unknown:
        raise ValueError("不认识的字段：" + "、".join(sorted(unknown)))
    if kind != "sale_out":
        raise ValueError("只有销售出库单的修改收 dispatch、reverify、unverify")
    out: dict[str, Any] = {}
    if extra.get("dispatch") is not None:
        if not isinstance(extra["dispatch"], dict):
            raise ValueError("dispatch 必须是对象")
        out["dispatch"] = extra["dispatch"]
    out.update(_flags(extra))
    return out


def _flags(extra: dict) -> dict[str, bool]:
    """reverify、unverify：布尔，不能同时为 true。"""
    out: dict[str, bool] = {}
    for key in ("reverify", "unverify"):
        if extra.get(key) is not None:
            if type(extra[key]) is not bool:
                raise ValueError(key + " 必须是布尔")
            out[key] = extra[key]
    if out.get("reverify") and out.get("unverify"):
        raise ValueError("reverify 与 unverify 不能同时为 true")
    return out

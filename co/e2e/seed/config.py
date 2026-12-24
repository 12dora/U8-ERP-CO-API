"""e2e 配置里可选的 seed 段：按测试账套改造数用的编码、科目、日期、币种、税率和人事字典值。

没写 seed 段（或写了空对象）时造数和缺省完全一样。写了的键逐项校验，不认识的键拒绝。
键和缺省值见 data.py 顶部的可覆盖值；改了哪些编码，造数前的预检（preflight.py）按账套的编码方案和科目表核对。

造数步骤模块在导入时就取 data 里的编码，所以 apply() 必须在导入 runner / steps_* 之前调用（__main__ 这样做）。
"""

from __future__ import annotations

import datetime
import re
import sys
from dataclasses import dataclass

from co.e2e import settings_parse as sp
from co.e2e.seed import data
from co.e2e.settings_parse import ConfigError

_CODE = re.compile(r"^[A-Za-z0-9]{1,20}\Z")
_SUBJECT = re.compile(r"^\d{4,30}\Z")
_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}\Z")
_TOP = frozenset(("date", "codes", "cycle_codes", "gl", "currency", "fx_currency", "tax_rate", "person"))
_PERSON_KEYS = frozenset(("employ_state", "person_type", "employment_form"))
_CODE_KEYS = frozenset(
    ("departments", "customer_class", "vendor_class", "inventory_class", "rd_style", "settle_style", "district_class",
     "position")
)
_LIST_SIZES = {"departments": len(data.DEPARTMENT_CODES), "inventory_class": len(data.INVENTORY_CLASS_CODES)}
_GL_KEYS = frozenset(("expense_account", "payable_account", "bank_account", "cash_flow_item"))


@dataclass(frozen=True)
class SeedOverrides:
    # 只存配置里写了的键（点分路径 → 值）；值是字符串、字符串元组或税率数值。
    items: tuple[tuple[str, object], ...] = ()

    def get(self, key: str, default: object = None) -> object:
        for name, value in self.items:
            if name == key:
                return value
        return default

    def keys(self) -> tuple[str, ...]:
        return tuple(name for name, _value in self.items)


def _code(value: object, label: str) -> str:
    if not isinstance(value, str) or _CODE.fullmatch(value.strip()) is None:
        raise ConfigError(f"配置项 {label} 必须是 1–20 位字母或数字的编码")
    return value.strip()


def _codes(value: object, label: str, size: int) -> tuple[str, ...]:
    if not isinstance(value, list) or len(value) != size:
        raise ConfigError(f"配置项 {label} 必须是 {size} 个编码的数组")
    codes = tuple(_code(item, label) for item in value)
    if len({code.upper() for code in codes}) != size:
        raise ConfigError(f"配置项 {label} 里的编码不能重复")
    return codes


def _date(value: object) -> str:
    text = value.strip() if isinstance(value, str) else ""
    try:
        if _DATE.fullmatch(text) is None:
            raise ValueError(text)
        datetime.date.fromisoformat(text)
    except ValueError:
        raise ConfigError("配置项 seed.date 必须是 YYYY-MM-DD 日期") from None
    return text


def _parse_codes(sec: dict, out: list) -> None:
    sp.known(sec, _CODE_KEYS, "配置项 seed.codes")
    for key, value in sec.items():
        label = "seed.codes." + key
        if key == "rd_style":
            _parse_rd(value, out)
        elif key in _LIST_SIZES:
            out.append(("codes." + key, _codes(value, label, _LIST_SIZES[key])))
        else:
            out.append(("codes." + key, _code(value, label)))


def _parse_rd(value: object, out: list) -> None:
    if not isinstance(value, dict):
        raise ConfigError("配置项 seed.codes.rd_style 必须是对象")
    sp.known(value, frozenset(data.RD), "配置项 seed.codes.rd_style")
    for role, code in value.items():
        out.append(("codes.rd_style." + role, _code(code, "seed.codes.rd_style." + role)))


def _parse_cycle(sec: dict, out: list) -> None:
    sp.known(sec, frozenset(data.CYCLE_CODES), "配置项 seed.cycle_codes")
    for kind, value in sec.items():
        size = len(data.CYCLE_CODES[kind])
        out.append(("cycle_codes." + kind, _codes(value, "seed.cycle_codes." + kind, size)))


def _parse_gl(sec: dict, out: list) -> None:
    sp.known(sec, _GL_KEYS, "配置项 seed.gl")
    for key, value in sec.items():
        label = "seed.gl." + key
        if key == "cash_flow_item":
            out.append(("gl." + key, _code(value, label)))
            continue
        if not isinstance(value, str) or _SUBJECT.fullmatch(value.strip()) is None:
            raise ConfigError(f"配置项 {label} 必须是 4–30 位数字的科目编码")
        out.append(("gl." + key, value.strip()))


def _currency(value: object, label: str) -> str:
    text = value.strip() if isinstance(value, str) else ""
    if data.SAFE_CODE.fullmatch(text) is None:
        raise ConfigError(f"配置项 {label} 必须是 1–30 个字符的币种名称")
    return text


def _rate(value: object) -> int | float:
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not 0 <= value < 100:
        raise ConfigError("配置项 seed.tax_rate 必须是 0 到 100（不含 100）的数")
    return int(value) if value == int(value) else value


def _parse_money(raw: dict, out: list) -> None:
    for key in ("currency", "fx_currency"):
        if raw.get(key) is not None:
            out.append((key, _currency(raw[key], "seed." + key)))
    if raw.get("tax_rate") is not None:
        out.append(("tax_rate", _rate(raw["tax_rate"])))


def _parse_person(sec: dict, out: list) -> None:
    sp.known(sec, _PERSON_KEYS, "配置项 seed.person")
    for key, value in sec.items():
        out.append(("person." + key, _code(value, "seed.person." + key)))


def _object(data_: dict, key: str) -> dict:
    value = data_.get(key, {})
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise ConfigError(f"配置项 seed.{key} 必须是对象")
    return value


def parse(raw: object) -> SeedOverrides:
    """e2e 配置顶层的 seed 段。没写或为 null 时返回空的 SeedOverrides（全用缺省）。"""
    if raw is None:
        return SeedOverrides()
    if not isinstance(raw, dict):
        raise ConfigError("配置项 seed 必须是对象")
    sp.known(raw, _TOP, "配置项 seed")
    out: list[tuple[str, object]] = []
    if "date" in raw and raw["date"] is not None:
        out.append(("date", _date(raw["date"])))
    _parse_codes(_object(raw, "codes"), out)
    _parse_cycle(_object(raw, "cycle_codes"), out)
    _parse_gl(_object(raw, "gl"), out)
    _parse_money(raw, out)
    _parse_person(_object(raw, "person"), out)
    return SeedOverrides(tuple(out))


# ---- 应用到 data ----

_LOADED_PREFIX = ("co.e2e.seed.runner", "co.e2e.seed.steps_")


def _loaded_steps() -> list[str]:
    return sorted(name for name in sys.modules if name.startswith(_LOADED_PREFIX))


def _consistency(rd: dict[str, str], inv_class: tuple[str, str]) -> list[str]:
    problems = []
    top, leaf = inv_class
    if not (leaf.startswith(top) and len(leaf) > len(top)):
        problems.append("seed.codes.inventory_class 的第二个编码必须以第一个开头且更长")
    for role, code in rd.items():
        parent = data.RD_PARENT.get(role)
        if parent and not (code.startswith(rd[parent]) and len(code) > len(rd[parent])):
            problems.append(f"seed.codes.rd_style.{role} 必须以 {parent}（{rd[parent]}）开头且更长")
    return problems


_SIMPLE = {
    "date": "SEED_DATE",
    "codes.departments": "DEPARTMENT_CODES",
    "codes.customer_class": "CUSTOMER_CLASS",
    "codes.vendor_class": "VENDOR_CLASS",
    "codes.inventory_class": "INVENTORY_CLASS_CODES",
    "codes.settle_style": "SETTLE_STYLE",
    "codes.district_class": "DISTRICT",
    "codes.position": "POSITION",
    "currency": "CURRENCY",
    "fx_currency": "FX_CURRENCY",
    "tax_rate": "TAX_RATE",
    "person.person_type": "PERSON_TYPE",
    "person.employ_state": "EMPLOY_STATE",
    "person.employment_form": "EMPLOYMENT_FORM",
}


def values(seed: SeedOverrides) -> dict:
    """缺省值（data.defaults）合并配置的覆盖值，交给 data.configure。"""
    out = data.defaults()
    for key, name in _SIMPLE.items():
        out[name] = seed.get(key, out[name])
    for key, value in seed.items:
        head, _, rest = key.partition(".")
        if key.startswith("codes.rd_style."):
            out["RD"][key.rsplit(".", 1)[1]] = value
        elif head == "cycle_codes":
            out["CYCLE_CODES"][rest] = value
        elif head == "gl":
            out["GL_BASE"][rest] = value
    out["BANK_FIXED"] = "gl.bank_account" in seed.keys()
    out["POSITION_FIXED"] = "codes.position" in seed.keys()
    return out


def apply(seed: SeedOverrides | None) -> None:
    """把配置的覆盖值写进 data 并重算档案表。没有覆盖时什么都不做。"""
    if seed is None or not seed.items:
        return
    loaded = _loaded_steps()
    if loaded:
        raise ConfigError("造数配置要在导入造数步骤之前应用，已导入：" + "、".join(loaded[:3]))
    merged = values(seed)
    problems = _consistency(merged["RD"], merged["INVENTORY_CLASS_CODES"])
    if merged["FX_CURRENCY"] == merged["CURRENCY"]:
        problems.append("seed.fx_currency 不能和本位币 seed.currency 相同")
    if problems:
        raise ConfigError("；".join(problems))
    data.configure(merged)

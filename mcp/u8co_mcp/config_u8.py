"""配置的 u8 段和 identities 列表：U8 身份（名称、说明、账套、操作员、年度、口令文件、只读）。

u8 段是默认身份；identities 是可选的其余身份（stdio 方式下每次调用用参数 as 选择）。
"""

from __future__ import annotations

import os
import re
import unicodedata
from pathlib import Path

from u8co_mcp.config import PASSWORD_ENV, ConfigError, TokenConfig, U8Config
from u8co_mcp.config_check import ACC_RE, check_keys, opt_path, text_value

DEFAULT_NAME = "default"
MAX_EXTRA = 15
_KEYS = {"name", "label", "acc", "year", "operator", "password_file", "read_only"}
_ITEM_REQUIRED = {"name", "acc", "operator", "password_file"}
_YEAR = re.compile(r"^\d{4}\Z")
_NAME = re.compile(r"^[a-z][a-z0-9_-]{0,31}\Z")
_LABEL_MAX = 32


def parse_u8_section(data: dict, token: TokenConfig) -> U8Config | None:
    if token.type == "incoming":
        # 托管方式任何地方都不能有共用的 U8 口令（通用工具本来就不提供，口令也不许配）。
        if isinstance(data.get("u8"), dict) and "password_file" in data["u8"]:
            raise ConfigError("token.type 为 incoming 时不能配置 u8.password_file：托管方式不保存共用的 U8 口令")
        if os.environ.get(PASSWORD_ENV):
            raise ConfigError(f"token.type 为 incoming 时不能设置环境变量 {PASSWORD_ENV}：托管方式不保存共用的 U8 口令")
    if data.get("u8") is not None:
        return parse_u8(data["u8"])
    if token.type == "incoming":
        return None
    raise ConfigError("配置 缺少 u8")


def parse_u8(obj: object) -> U8Config:
    return _parse_identity(obj, "u8", {"acc", "operator"})


def parse_identities(data: dict, token: TokenConfig, default: U8Config | None) -> tuple[U8Config, ...]:
    """其余身份。u8 是默认身份：没有 u8 不能配；名称、(账套, 操作员, 年度) 在全部身份里不能重复。"""
    if "identities" not in data:
        return ()
    if token.type == "incoming":
        raise ConfigError("token.type 为 incoming 时不能配置 identities：托管方式不保存共用的 U8 口令")
    if default is None:
        raise ConfigError("配置 缺少 u8：identities 需要 u8 作为默认身份")
    items = data["identities"]
    if not isinstance(items, list) or not 1 <= len(items) <= MAX_EXTRA:
        raise ConfigError(f"identities 必须是 1 到 {MAX_EXTRA} 项的数组")
    extra = tuple(_parse_identity(item, f"identities[{i}]", _ITEM_REQUIRED) for i, item in enumerate(items))
    _check_unique((default, *extra))
    return extra


def _parse_identity(obj: object, where: str, required: set[str]) -> U8Config:
    check_keys(obj, where, _KEYS, required)
    assert isinstance(obj, dict)
    acc = text_value(obj["acc"], f"{where}.acc")
    if not ACC_RE.match(acc):
        raise ConfigError(f"{where}.acc 必须是三位数字账套号")
    return U8Config(
        acc=acc,
        operator=text_value(obj["operator"], f"{where}.operator"),
        year=_year(obj.get("year"), where),
        password_file=_password_file(obj, where, required),
        name=_name(obj.get("name", DEFAULT_NAME), where),
        label=_label(obj.get("label", ""), where),
        read_only=_read_only(obj.get("read_only", False), where),
    )


def _password_file(obj: dict, where: str, required: set[str]) -> Path | None:
    # 其余身份必须有口令文件：null 与缺键同样拒绝。
    if "password_file" in required:
        return Path(text_value(obj["password_file"], f"{where}.password_file")).expanduser()
    return opt_path(obj.get("password_file"), f"{where}.password_file")


def _year(year: object, where: str) -> str:
    if isinstance(year, int) and not isinstance(year, bool):
        year = str(year)
    if year is not None and (not isinstance(year, str) or not _YEAR.match(year)):
        raise ConfigError(f"{where}.year 必须是四位年度")
    return year or ""


def _name(value: object, where: str) -> str:
    if not isinstance(value, str) or not _NAME.match(value):
        raise ConfigError(f"{where}.name 必须以小写字母开头，只含小写字母、数字、_ 和 -，最长 32 个字符")
    return value


def _label(value: object, where: str) -> str:
    bad = not isinstance(value, str) or len(value) > _LABEL_MAX or any(unicodedata.category(c) == "Cc" for c in value)
    if bad:
        raise ConfigError(f"{where}.label 必须是不超过 {_LABEL_MAX} 个字符、不含控制字符的字符串")
    return value.strip()


def _read_only(value: object, where: str) -> bool:
    if not isinstance(value, bool):
        raise ConfigError(f"{where}.read_only 必须是 true 或 false")
    return value


def _check_unique(everyone: tuple[U8Config, ...]) -> None:
    names: set[str] = set()
    logins: set[tuple[str, str, str]] = set()
    for who in everyone:
        login = (who.acc, who.operator, who.year)
        if who.name in names:
            raise ConfigError(f"身份名称重复：{who.name}（u8 的缺省名称是 {DEFAULT_NAME}）")
        if login in logins:
            raise ConfigError(f"身份 {who.name} 与另一个身份的账套、操作员、年度都相同，重复配置没有意义")
        names.add(who.name)
        logins.add(login)

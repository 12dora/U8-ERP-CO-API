"""配置的 u8 段：默认的 U8 登录（账套、操作员、年度、口令文件）。"""

from __future__ import annotations

import os
import re

from u8co_mcp.config import PASSWORD_ENV, ConfigError, TokenConfig, U8Config
from u8co_mcp.config_check import ACC_RE, check_keys, opt_path, text_value

_U8_KEYS = {"acc", "year", "operator", "password_file"}
_YEAR = re.compile(r"^\d{4}\Z")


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
    check_keys(obj, "u8", _U8_KEYS, {"acc", "operator"})
    assert isinstance(obj, dict)
    acc = text_value(obj["acc"], "u8.acc")
    if not ACC_RE.match(acc):
        raise ConfigError("u8.acc 必须是三位数字账套号")
    year = obj.get("year")
    if isinstance(year, int) and not isinstance(year, bool):
        year = str(year)
    if year is not None and (not isinstance(year, str) or not _YEAR.match(year)):
        raise ConfigError("u8.year 必须是四位年度")
    return U8Config(
        acc=acc,
        operator=text_value(obj["operator"], "u8.operator"),
        year=year or "",
        password_file=opt_path(obj.get("password_file"), "u8.password_file"),
    )

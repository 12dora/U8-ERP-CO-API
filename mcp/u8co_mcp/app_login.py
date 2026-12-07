"""给需要登录的路由注入 U8 登录（账套、操作员、口令、日期、年度）。"""

from __future__ import annotations

import datetime as dt

from u8co_mcp.app_errors import local_failure
from u8co_mcp.config import Config, U8Config, read_password

FORBIDDEN_BODY_KEYS = ("acc", "operator", "password", "password_enc")


def login_body(config: Config | None, body: dict, today: dt.date, secrets, who: U8Config | None = None) -> dict:
    """在调用者给的 body 上并入登录；body 里不许带登录字段。who 是选定的身份，缺省 u8 段。
    读到的口令记入 secrets，供错误文本脱敏。"""
    bad = sorted(k for k in body if str(k).lower() in FORBIDDEN_BODY_KEYS)
    if bad:
        raise local_failure("bad_arguments", f"body 不能带 {', '.join(bad)}：账套、操作员和口令由本服务注入")
    assert config is not None
    u8 = who or config.u8
    assert u8 is not None
    # 环境变量里的口令只属于默认身份。
    password = read_password(u8, use_env=u8 is config.u8)
    secrets.add(password)
    out: dict = {"date": today.isoformat()}
    if u8.year:
        out["year"] = u8.year
    out.update(body)
    out.update({"acc": u8.acc, "operator": u8.operator, "password": password})
    return out

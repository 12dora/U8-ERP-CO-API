"""配置解析共用的小校验：键检查、字符串、路径、超时、地址。"""

from __future__ import annotations

import ipaddress
import re
from pathlib import Path
from urllib.parse import urlsplit

from u8co_mcp.config import ConfigError

ACC_RE = re.compile(r"^\d{3}\Z")


def check_keys(obj: object, where: str, allowed: set[str], required: set[str]) -> None:
    if not isinstance(obj, dict):
        raise ConfigError(f"{where} 必须是 JSON 对象")
    unknown = sorted(set(obj) - allowed)
    if unknown:
        raise ConfigError(f"{where} 有未知的键：{', '.join(unknown)}")
    missing = sorted(required - set(obj))
    if missing:
        raise ConfigError(f"{where} 缺少 {', '.join(missing)}")


def text_value(value: object, where: str) -> str:
    if not isinstance(value, str) or not value.strip():
        raise ConfigError(f"{where} 必须是非空字符串")
    return value.strip()


def opt_path(value: object, where: str) -> Path | None:
    if value is None:
        return None
    return Path(text_value(value, where)).expanduser()


def timeout_value(value: object) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not 1 <= value <= 600:
        raise ConfigError("timeout_s 必须是 1 到 600 之间的数字（秒）")
    return float(value)


def url_value(value: object, where: str, keep_slash: bool = False, insecure: bool = False) -> str:
    text = text_value(value, where)
    parts = urlsplit(text)
    # 霰弹豁免：MCP 独立发布，不能引用 API 的协议名单。
    if parts.scheme not in ("http", "https") or not parts.hostname:
        raise ConfigError(f"{where} 必须是 http(s):// 开头的地址")
    if parts.username or parts.password or parts.query or parts.fragment:
        raise ConfigError(f"{where} 不能带用户名、口令、查询串或片段")
    if parts.scheme == "http" and not insecure and not is_loopback(parts.hostname):
        raise ConfigError(f"{where} 必须用 https（只有本机回环地址可以用 http，或显式设置 allow_insecure_http）")
    # 令牌端点照原样用（有的身份服务的令牌地址以 / 结尾，去掉会 404）；base_url 去掉结尾的 /。
    return text if keep_slash else text.rstrip("/")


def is_loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False

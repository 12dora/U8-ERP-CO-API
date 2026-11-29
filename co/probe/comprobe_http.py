"""comprobe 的 http.post 步骤（向本机 U8 自己的 HTTP 服务发 JSON POST）的脚本校验。与 comprobe/ProbeHttp.cs 对应。"""

from __future__ import annotations

import re

HTTP_WRITE = frozenset({"http.post"})
HTTP_KEYS = {"http.post": {"op", "url", "headers", "body", "var", "max", "timeout_s", "tolerate"}}
HTTP_NEED = {"http.post": ("url", "body")}
TIMEOUT_MAX = 300
BODY_MAX = 1024 * 1024
HEADER_MAX = 4096
MAX_MAX = 20000
# 由探针自己设、或 HttpWebRequest 不让直接设的头（与 ProbeHttp.Forbidden 相同）。
FORBIDDEN_HEADERS = frozenset({
    "accept", "connection", "content-length", "content-type", "date", "expect", "host",
    "if-modified-since", "keep-alive", "proxy-connection", "range", "referer",
    "transfer-encoding", "user-agent",
})

# 只认 http://localhost:<端口>/… 或 http://127.0.0.1:<端口>/…（无用户信息、无片段、不要空白和控制字符）。
_URL = re.compile(r"^http://(?:localhost|127\.0\.0\.1):([0-9]{1,5})(?:/[^\s#\x00-\x1f]*)?\Z")
_NAME = re.compile(r"^[A-Za-z0-9-]{1,64}\Z")
_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]{0,63}\Z")
_REF = re.compile(r"^\$[A-Za-z_][A-Za-z0-9_]{0,63}\Z")
_CONTROL = re.compile(r"[\x00-\x1f\x7f]")


def _is_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def check_http(step: dict) -> None:
    _url(step["url"])
    _text(step["body"], "body", BODY_MAX)
    _headers(step.get("headers"))
    if step.get("var") is not None and (not isinstance(step["var"], str) or _IDENT.fullmatch(step["var"]) is None):
        raise ValueError("名字无效")
    _range(step, "timeout_s", TIMEOUT_MAX)
    _range(step, "max", MAX_MAX)


def _url(value: object) -> None:
    match = _URL.fullmatch(value) if isinstance(value, str) else None
    if match is None or not 1 <= int(match.group(1)) <= 65535:
        raise ValueError("只允许本机地址")


def _range(step: dict, key: str, top: int) -> None:
    if key in step and (not _is_int(step[key]) or not 1 <= step[key] <= top):
        raise ValueError("%s 应为 1 到 %d" % (key, top))


def _text(value: object, label: str, cap: int) -> None:
    """字符串字面量，或 $变量引用（口令、连接串占位符不能用）。"""
    if not isinstance(value, str):
        raise ValueError("%s 必须是字符串或变量引用" % label)
    if value.startswith("$"):
        if _REF.fullmatch(value) is None or value in ("$__secret", "$__connstr"):
            raise ValueError("%s 的变量引用无效" % label)
        return
    if len(value) > cap:
        raise ValueError("%s 过长" % label)


def _headers(value: object) -> None:
    if value is None:
        return
    if not isinstance(value, dict):
        raise ValueError("headers 必须是对象")
    for name, text in value.items():
        if _NAME.fullmatch(name) is None:
            raise ValueError("头的名字无效")
        if name.lower() in FORBIDDEN_HEADERS:
            raise ValueError("头 %s 由探针设置，不能指定" % name)
        _text(text, "头 " + name, HEADER_MAX)
        if isinstance(text, str) and _CONTROL.search(text):
            raise ValueError("头 %s 的值含控制字符" % name)

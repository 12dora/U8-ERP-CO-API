"""与 CO 桥的连接状态：健康检查应答如何判定、时钟差如何计算，以及状态和处理办法的文字。

/healthz 的后台探测（bridge_watch）、/v1/co/health（co_client）和 setup --check 都用这里的判定和文字。
"""

from __future__ import annotations

import email.utils
import time
from typing import NamedTuple

PENDING = "pending"
OK = "ok"
UNHEALTHY = "unhealthy"
REFUSED = "refused"
UNREACHABLE = "unreachable"

# 桥只接受时间相差 120 秒以内的请求（co/bridge/src/Auth.cs）。
CLOCK_LIMIT = 120
CLOCK_NOTICE = 60

REFUSED_CAUSE = "本机（容器部署时是宿主机）的 IP 地址不在 U8 连接服务的允许名单中，或连接密钥不一致"
UNREACHABLE_CHECK = "请核对地址和端口，确认 U8 连接服务正在运行、Windows 防火墙已放行本机"
UNHEALTHY_TEXT = "U8 连接服务运行异常（503），请查看其日志"
CLOCK_FIX = "请校准双方计算机的系统时间"


class HealthReply(NamedTuple):
    """一次健康检查的应答。status 为 None 表示没有应答，error 是原因；auth 是桥对签名的结论，旧版桥不报为 None；
    skew 是本机时间减桥的时间（秒），桥没有返回时间为 None。"""

    status: int | None
    auth: bool | None = None
    skew: float | None = None
    error: str = ""


def state_of(reply: HealthReply) -> str:
    if reply.status == 200:
        return REFUSED if reply.auth is False else OK
    return UNHEALTHY if reply.status == 503 else UNREACHABLE


def state_of_error(code: str) -> str:
    """健康检查失败的错误码对应的状态，与 state_of 一致：桥回了 503 是 unhealthy，其余都归为 unavailable。"""
    return UNREACHABLE if code == "unavailable" else UNHEALTHY


def skew_of(date: str | None) -> float | None:
    """按响应的 Date 头计算；没有或写法不对为 None。"""
    try:
        return time.time() - email.utils.parsedate_to_datetime(date or "").timestamp()
    except (TypeError, ValueError):
        return None


def clock_text(skew: float) -> str:
    return f"与 U8 连接服务所在计算机的时间偏差 {abs(skew):.0f} 秒"


def clock_refused_text(skew: float) -> str:
    return f"{clock_text(skew)}，超过 {CLOCK_LIMIT} 秒时 U8 连接服务拒绝全部请求：{CLOCK_FIX}"


def describe(reply: HealthReply) -> str:
    """状态和处理办法，一句话。"""
    state = state_of(reply)
    skew = reply.skew
    if state == REFUSED and skew is not None and abs(skew) > CLOCK_LIMIT:
        return f"U8 连接服务拒绝了请求：{clock_refused_text(skew)}"
    if state == REFUSED:
        text = f"U8 连接服务拒绝了请求：{REFUSED_CAUSE}"
    elif state == UNHEALTHY:
        text = UNHEALTHY_TEXT
    elif state == OK:
        text = "与 U8 连接服务的连接正常"
    elif reply.status is None:
        text = f"无法连接 U8 连接服务（{reply.error or '无应答'}）：{UNREACHABLE_CHECK}"
    else:
        text = f"U8 连接服务地址返回 HTTP {reply.status}，可能不是 U8 连接服务"
    if skew is not None and abs(skew) > CLOCK_NOTICE:
        text += f"；{clock_text(skew)}，{CLOCK_FIX}"
    return text

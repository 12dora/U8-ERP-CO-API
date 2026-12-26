"""发布目标的配置：publisher、redis、push 三节。

redis 节按原样解析（只查写法，不连接）；push 节只在 publisher.kind=http 时解析。
"""

from __future__ import annotations

import re
import urllib.parse
from collections.abc import Mapping
from dataclasses import dataclass

from co.client.u8co_client import is_http_url

from u8co_events.conf_fields import ConfigError, file_path, flag, integer, number, section, text

KINDS = ("redis", "http", "stdout")
# 环境变量只覆盖路径。
ENV_REDIS_PASSWORD = "U8CO_EVENTS_REDIS_PASSWORD_FILE"

_REDIS_KEYS = frozenset(("url", "password_file", "stream_prefix", "maxlen", "allow_nondurable_redis"))
_PUBLISHER_KEYS = frozenset(("kind", "batch", "idle_seconds"))
_PUSH_KEYS = frozenset(("url", "secret_file", "ca_file", "timeout_seconds"))

_REDIS_URL = re.compile(r"^(?:redis|rediss|unix)://\S{1,500}\Z")
_PREFIX = re.compile(r"^[A-Za-z0-9:_.-]{1,100}\Z")


@dataclass(frozen=True)
class RedisConf:
    url: str
    password_file: str
    stream_prefix: str
    maxlen: int
    allow_nondurable_redis: bool


@dataclass(frozen=True)
class PublisherConf:
    kind: str
    batch: int
    idle_seconds: float


@dataclass(frozen=True)
class PushConf:
    url: str
    secret_file: str
    # 空串表示用系统的根证书。
    ca_file: str
    timeout_seconds: float


def _redis_url(sec: Mapping) -> str:
    url = text(sec, "url", "redis://redis:6379/0", "redis.url")
    if _REDIS_URL.fullmatch(url) is None:
        raise ConfigError("配置项 redis.url 必须以 redis://、rediss:// 或 unix:// 开头")
    # 口令只能放 0600 的 redis.password_file，不能写在地址里（配置文件不要求 0600）。
    try:
        parts = urllib.parse.urlsplit(url)
        inline = parts.password is not None
    except ValueError:
        raise ConfigError("配置项 redis.url 不是合法地址") from None
    query = {key.lower() for key in urllib.parse.parse_qs(parts.query, keep_blank_values=True)}
    if inline or "password" in query:
        raise ConfigError("配置项 redis.url 不能带口令；口令写进权限 600 的文件，用 redis.password_file 指定")
    return url


def redis_conf(data: Mapping, env: Mapping[str, str]) -> RedisConf:
    sec = section(data, "redis", _REDIS_KEYS)
    url = _redis_url(sec)
    prefix = text(sec, "stream_prefix", "u8co:events:", "redis.stream_prefix")
    if _PREFIX.fullmatch(prefix) is None:
        raise ConfigError("配置项 redis.stream_prefix 只能用字母、数字和 : _ . -")
    password = env.get(ENV_REDIS_PASSWORD, "").strip() or text(sec, "password_file", "", "redis.password_file")
    return RedisConf(
        url=url,
        password_file=password,
        stream_prefix=prefix,
        maxlen=integer(sec, "maxlen", 1_000_000, (1000, 100_000_000), "redis.maxlen"),
        allow_nondurable_redis=flag(sec, "allow_nondurable_redis", False, "redis.allow_nondurable_redis"),
    )


def publisher_conf(data: Mapping) -> PublisherConf:
    sec = section(data, "publisher", _PUBLISHER_KEYS)
    kind = text(sec, "kind", "redis", "publisher.kind")
    if kind not in KINDS:
        raise ConfigError("配置项 publisher.kind 只能是 redis、http 或 stdout")
    if kind == "http" and "batch" in sec:
        raise ConfigError("配置项 publisher.batch 不能与 publisher.kind=http 同时使用：HTTP 推送固定每次一个事件")
    return PublisherConf(
        kind=kind,
        # HTTP 推送一次请求一个事件，成功一个就要记一个已发：出箱循环每批只取 1 条。
        batch=1 if kind == "http" else integer(sec, "batch", 100, (1, 1000), "publisher.batch"),
        idle_seconds=number(sec, "idle_seconds", 1.0, (0.1, 60), "publisher.idle_seconds"),
    )


def _push_url_ok(value: str) -> bool:
    """http(s) 地址，只含 ASCII；不带账号口令和片段。"""
    # urlsplit 会悄悄丢掉换行和制表符，空白与控制字符要先挡掉。
    if not value.isascii() or any(char <= " " or char in "#\x7f" for char in value):
        return False
    try:
        parts = urllib.parse.urlsplit(value)
        port = parts.port
    except ValueError:
        return False
    return is_http_url(parts) and "@" not in parts.netloc and port != 0


def push_conf(data: Mapping, kind: str) -> PushConf | None:
    sec = section(data, "push", _PUSH_KEYS)
    if kind != "http":
        return None
    url = text(sec, "url", "", "push.url")
    # 查询串里可能带令牌，错误信息不回显地址。
    if not _push_url_ok(url):
        raise ConfigError("配置项 push.url 必须是 http(s)://主机[:端口]/路径：只用 ASCII 字符，不带账号口令和片段")
    ca_file = text(sec, "ca_file", "", "push.ca_file")
    return PushConf(
        url=url,
        secret_file=file_path(text(sec, "secret_file", "", "push.secret_file"), "push.secret_file"),
        ca_file=file_path(ca_file, "push.ca_file") if ca_file else "",
        timeout_seconds=number(sec, "timeout_seconds", 10, (1, 60), "push.timeout_seconds"),
    )

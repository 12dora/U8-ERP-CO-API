"""setup 生成的 compose.yml 和事件服务配置。可调的值都在 .env 里，compose.yml 生成后不再改写。

加固项和事件服务的 Redis 参数与 api/compose.example.yml、events/compose.example.yml 一致。
"""

from __future__ import annotations

import base64
import copy
import secrets

from u8co_api.config import http_url_ok

# Redis 单独一个 profile：HTTP 推送的部署不启动它。
REDIS_PROFILE = "events-redis"
PUSH_SECRET = "push.secret"
# 验签密钥按 Standard Webhooks：前缀加 24 到 64 个随机字节的 base64。
_SECRET_PREFIX = "whsec_"

COMPOSE_YML = """\
# 由 u8co-api setup 生成。地址、账套、版本都在同目录的 .env 里。
# 本机差异配置请写在同目录的 compose.override.yml（Docker Compose 自动读取，setup 不修改）。
# 升级：执行 u8co upgrade，或改 .env 的 U8CO_VERSION 后执行 docker compose pull && docker compose up -d。
services:
  u8co-api:
    image: ${U8CO_IMAGE_PREFIX}/u8-erp-co-api:${U8CO_VERSION}
    restart: unless-stopped
    env_file: .env
    environment:
      U8CO_BRIDGE_SECRET_FILE: /run/secrets/u8co_bridge_secret
      U8CO_KEYS_FILE: /keys/u8co-keys.json
    secrets:
      - u8co_bridge_secret
    volumes:
      - ./keys:/keys
      # 可选文件（信任配置、写入策略等）放 config/，在 .env 里写 /config/... 路径。
      # policy、oidc 命令在这里替换文件；不在容器里用这些命令时可以挂成只读（:ro）。
      - ./config:/config
      # 调用统计、按日审计文件。
      - ./data:/data
    ports:
      - "${U8CO_PUBLISH}:8080"
    read_only: true
    tmpfs:
      - /tmp
    cap_drop:
      - ALL
    security_opt:
      - no-new-privileges:true
    stop_grace_period: 100s

  # 单据事件服务：COMPOSE_PROFILES 含 events 时启动（u8co-api setup --events）。
  # Redis 另要 events-redis；事件改用 HTTP 推送（--events-push-url）时不需要。
  u8co-events:
    profiles: [events]
    image: ${U8CO_IMAGE_PREFIX}/u8-erp-co-events:${U8CO_VERSION}
    restart: unless-stopped
    depends_on:
      redis:
        condition: service_healthy
        required: false
    secrets:
      - u8co_bridge_secret
    volumes:
      - ./events:/etc/u8co-events:ro
      - events-state:/var/lib/u8co-events
    networks:
      - events
      - egress
    read_only: true
    tmpfs:
      - /tmp
    cap_drop:
      - ALL
    security_opt:
      - no-new-privileges:true
    stop_grace_period: 75s

  redis:
    profiles: [events-redis]
    image: redis:7-alpine
    restart: unless-stopped
    command:
      - redis-server
      - --appendonly
      - "yes"
      - --appendfsync
      - always
      - --no-appendfsync-on-rewrite
      - "no"
      - --maxmemory-policy
      - noeviction
    volumes:
      - redis-data:/data
    networks:
      - events
    healthcheck:
      test: ["CMD", "redis-cli", "ping"]
      interval: 10s
      timeout: 5s
      retries: 5
    stop_grace_period: 30s

networks:
  events:
    internal: true
  egress: {}

volumes:
  events-state:
  redis-data:

secrets:
  u8co_bridge_secret:
    file: ./secrets/bridge.secret
"""


def events_config(existing: dict, base_url: str, secret_file: str, operator_files: dict[str, str]) -> dict:
    """在已有配置上改桥地址和账套的操作员凭证路径；其余键保持原样。"""
    config = copy.deepcopy(existing)
    bridge = config.setdefault("bridge", {})
    bridge["base_url"] = base_url
    bridge.setdefault("secret_file", secret_file)
    accounts = config.setdefault("accounts", [])
    known = {row.get("acc"): row for row in accounts}
    for acc, path in operator_files.items():
        row = known.get(acc)
        if row is None:
            accounts.append({"acc": acc, "operator_file": path})
        else:
            row["operator_file"] = path
    return config


def use_push(config: dict, url: str, secret_file: str) -> None:
    """事件改为 HTTP 推送。publisher.batch 不能与 kind=http 同时给出。"""
    publisher = config.setdefault("publisher", {})
    publisher["kind"] = "http"
    publisher.pop("batch", None)
    push = config.setdefault("push", {})
    push["url"] = url
    push["secret_file"] = push.get("secret_file") or secret_file


def push_url_ok(url: str) -> bool:
    """事件服务对 push.url 的要求：通用的 http(s) 地址规则，另限只用 ASCII、不带 #。"""
    return url.isascii() and "#" not in url and http_url_ok(url)


def new_push_secret() -> bytes:
    return (_SECRET_PREFIX + base64.b64encode(secrets.token_bytes(32)).decode("ascii") + "\n").encode("ascii")


def push_secret_ok(data: bytes) -> bool:
    text = data.decode("ascii", "replace").strip()
    if not text.startswith(_SECRET_PREFIX):
        return False
    try:
        raw = base64.b64decode(text.removeprefix(_SECRET_PREFIX), validate=True)
    except ValueError:
        return False
    return 24 <= len(raw) <= 64

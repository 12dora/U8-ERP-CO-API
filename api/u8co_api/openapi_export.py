"""离线导出 /v1/co 的 OpenAPI 文档，给静态文档站点用。

运行：python -m u8co_api.openapi_export --out openapi.json [--accounts 801,802]

不读环境变量、不取 JWKS、不连桥：用空的信任项和空的桥地址在内存里建一个应用，
再调运行时同一个 co_document。和运行时文档只差两处：
info.description 的账套一行换成占位说明，servers 换成示例地址。
"""

from __future__ import annotations

import argparse
import json
import logging
from pathlib import Path

from u8co_api.co_routes import co_document
from u8co_api.openapi_document import describe, describe_with
from u8co_api.config import Settings, parse_accounts
from u8co_api.main import AppDeps, create_app

PLACEHOLDER_SERVER = {"url": "https://u8co.example.com", "description": "示例地址，换成你的部署地址"}
PLACEHOLDER_ACCOUNTS = "允许的账套以部署配置为准（环境变量 U8CO_ACCOUNTS）；名单为空时所有业务调用都返回 403。"

_METHODS = {"get", "post", "put", "delete", "patch", "head", "options", "trace"}


def offline_settings(accounts: tuple[str, ...] = ()) -> Settings:
    # 空信任项：不会取 JWKS。空桥地址：build_bridge 返回 None，不会连桥。审计关掉，不往 stdout 写。
    return Settings(trust=(), bridge_url="", bridge_secret="", accounts=accounts, audit_log="off")


def build_document(accounts: tuple[str, ...] = ()) -> dict:
    logger = logging.getLogger("u8co.api")
    old = logger.disabled
    # 离线构建必然缺配置，不打「配置不完整」的告警。
    logger.disabled = True
    try:
        app = create_app(AppDeps(settings=offline_settings(accounts)))
    finally:
        logger.disabled = old
    document = co_document(app, docs_url="")  # 文档链接保留相对站点根的地址
    document.setdefault("info", {})["description"] = _description(accounts)
    document["servers"] = [dict(PLACEHOLDER_SERVER)]
    return document


def _description(accounts: tuple[str, ...]) -> str:
    if accounts:
        return describe(accounts)
    return describe_with(PLACEHOLDER_ACCOUNTS)


def operations(document: dict) -> list[dict]:
    found: list[dict] = []
    for item in document.get("paths", {}).values():
        for method, operation in item.items():
            if method in _METHODS and isinstance(operation, dict):
                found.append(operation)
    return found


def dumps(document: dict) -> str:
    return json.dumps(document, sort_keys=True, ensure_ascii=False, indent=2) + "\n"


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(description="离线导出 /v1/co 的 OpenAPI 文档")
    parser.add_argument("--out", required=True, help="输出的 JSON 文件")
    parser.add_argument("--accounts", default="", help="写进说明的账套，逗号分隔；缺省写占位说明")
    args = parser.parse_args(argv)
    document = build_document(parse_accounts(args.accounts))
    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(dumps(document), encoding="utf-8")


if __name__ == "__main__":
    main()

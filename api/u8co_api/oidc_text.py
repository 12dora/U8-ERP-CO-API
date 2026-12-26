"""u8co-api oidc 不带 --json 时的文字输出。"""

from __future__ import annotations

from collections.abc import Callable

_DONE = {"add": "已新增。", "update": "已修改。", "delete": "已删除。", "disable": "已停用。", "enable": "已启用。"}
_TITLES = (
    ("issuer", "发行者"),
    ("audience", "受众"),
    ("jwks_url", "公钥地址"),
    ("algorithms", "签名算法"),
    ("write_claim", "写权限声明"),
    ("read_claim", "读权限声明"),
    ("write_scope", "写权限 scope"),
    ("read_scope", "读权限 scope"),
    ("write_role", "写权限角色"),
    ("read_role", "读权限角色"),
    ("mgmt_role", "经营管理角色"),
    ("roles_claim", "角色声明"),
    ("mgmt_claim", "经营管理声明"),
    ("mgmt_scope", "经营管理 scope"),
    ("accounts_claim", "账套声明"),
    ("accounts", "账套上限"),
)
_FLAGS = (
    ("perm_evaluate", "权限查询"),
    ("stats", "调用统计"),
    ("account_ops", "账套维护"),
    ("on_behalf_header", "代人调用"),
    ("allow_insecure_http", "允许 http 公钥地址"),
)


def render(command: str, result: dict) -> str:
    special: dict[str, Callable[[dict], str]] = {
        "list": _table,
        "discover": _provider,
        "test-token": _accepted,
        "presets": _presets,
    }
    if command in special:
        return special[command](result)
    return "\n".join([*([_DONE[command]] if command in _DONE else []), *_entry(result["entry"])])


def _state(entry: dict) -> str:
    return "已停用" if entry["disabled"] else "启用"


def _joined(value: object) -> str:
    return "、".join(value) if isinstance(value, list) else str(value)


def _table(result: dict) -> str:
    if not result["entries"]:
        return "没有信任项。"
    return "\n".join(
        "  ".join((item["name"], _state(item), item["source"], item["issuer"], item["audience"]))
        for item in result["entries"]
    )


def _operators(operators: dict | None) -> list[str]:
    named = (("allow", "可用操作员"), ("deny", "禁用操作员"))
    return [f"{title}：{_joined(operators[key])}" for key, title in named if (operators or {}).get(key)]


def _entry(entry: dict) -> list[str]:
    source = "环境变量（只读）" if entry["source"] == "env" else "信任配置文件"
    lines = [f"名称：{entry['name']}", f"状态：{_state(entry)}", f"来源：{source}"]
    lines += [f"{title}：{_joined(entry[key])}" for key, title in _TITLES if entry[key]]
    lines += _operators(entry["operators"])
    flags = [title for key, title in _FLAGS if entry[key]]
    return lines + ([f"开关：{'、'.join(flags)}"] if flags else [])


def _provider(result: dict) -> str:
    found = result["provider"]
    return "\n".join(
        (
            "可以连接。",
            f"发行者：{found['issuer']}",
            f"公钥地址：{found['jwks_uri']}",
            f"令牌端点：{found['token_endpoint']}",
            f"签名算法：{_joined(found['algorithms'])}",
            f"公钥数量：{found['key_count']}",
        )
    )


def _accepted(result: dict) -> str:
    found = result["result"]
    rights = [title for key, title in (("read", "读"), ("write", "写"), ("mgmt", "经营管理")) if found[key]]
    accounts = "全部" if found["accounts"] == "all" else _joined(found["accounts"]) or "无"
    lines = [
        "令牌有效。",
        f"信任项：{found['entry']}",
        f"到期：{found['valid_until']}",
        f"权限：{'、'.join(rights) or '无'}",
        f"账套：{accounts}",
        *_operators(found["operators"]),
    ]
    return "\n".join([*lines, f"令牌里的声明：{_joined(result['claims']['names'])}"])


def _presets(result: dict) -> str:
    blocks = []
    for item in result["presets"]:
        fields = "，".join(f"{key}={value}" for key, value in item["fields"].items())
        head = [item["name"], f"发行者：{item['issuer']}", f"受众：{item['audience']}", f"字段：{fields}"]
        blocks.append("\n".join([*head, *item["hint"]]))
    return "\n\n".join(blocks)

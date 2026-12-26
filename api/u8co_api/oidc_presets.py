"""u8co-api oidc presets：常见身份提供方的 client credentials 令牌怎么带权限。内容取自各提供方的官方文档。

issuer、audience 是带 <..> 占位的写法；fields 是可以直接填进信任项的字段；rights 是权限进入令牌的方式。
"""

from __future__ import annotations

PRESETS: tuple[dict, ...] = (
    {
        "id": "keycloak",
        "name": "Keycloak",
        "issuer": "https://<主机>/realms/<realm>",
        "audience": "<Audience mapper 写进 aud 的值>",
        "rights": "roles",
        "fields": {"roles_claim": "realm_access.roles", "write_role": "u8co-write", "read_role": "u8co-read"},
        "hint": [
            "客户端开启 Service account roles，把角色分给它的服务账号；客户端角色的 roles_claim 为 resource_access.<客户端>.roles。",
            "访问令牌缺省不含本服务的受众：给客户端范围加 Audience mapper。",
        ],
    },
    {
        "id": "authentik",
        "name": "authentik",
        "issuer": "https://<主机>/application/o/<应用 slug>/",
        "audience": "<提供方的 Client ID>",
        "rights": "claim",
        "fields": {"write_claim": "u8co_write", "read_claim": "u8co_read"},
        "hint": [
            "用 scope mapping 返回 {\"u8co_write\": true}，在提供方里选中它，取令牌时在 scope 里写它的名字。",
            "提供方要选 Signing Key（不选时用 HS256，本服务不接受）；issuer 末尾的 / 不能省。",
        ],
    },
    {
        "id": "entra",
        "name": "Microsoft Entra ID",
        "issuer": "https://login.microsoftonline.com/<租户 ID>/v2.0",
        "audience": "<API 应用的 Client ID>",
        "rights": "roles",
        "fields": {"roles_claim": "roles", "write_role": "u8co.write", "read_role": "u8co.read"},
        "hint": [
            "在 API 应用里定义 app roles，以应用权限分给调用方应用并由管理员同意；清单里 requestedAccessTokenVersion 设为 2。",
            "取令牌时 scope 为 <Application ID URI>/.default。",
        ],
    },
    {
        "id": "casdoor",
        "name": "Casdoor",
        "issuer": "https://<主机>",
        "audience": "<应用的 Client ID>",
        "rights": "scope",
        "fields": {"write_scope": "u8co.write", "read_scope": "u8co.read"},
        "hint": [
            "应用开启 Client Credentials；Category 设为 Agent 后添加自定义 scope。",
            "取令牌时用 scope 参数写明要的 scope；issuer 以发现文档为准。",
        ],
    },
    {
        "id": "zitadel",
        "name": "ZITADEL",
        "issuer": "https://<实例域名>",
        "audience": "<项目 ID>",
        "rights": "roles",
        "fields": {
            "roles_claim": "urn:zitadel:iam:org:project:<项目 ID>:roles",
            "write_role": "u8co-write",
            "read_role": "u8co-read",
        },
        "hint": [
            "服务账号的令牌类型改为 JWT（缺省是不透明令牌）；项目里开启 Assert Roles on Authentication 并给服务账号授角色。",
            "取令牌的 scope 带 openid、urn:zitadel:iam:org:project:id:<项目 ID>:aud 和 urn:zitadel:iam:org:projects:roles；<项目 ID> 换成实际值。",
        ],
    },
)

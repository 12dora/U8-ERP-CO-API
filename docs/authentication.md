# 调用方认证

API 服务使用 Bearer 令牌校验调用方身份，支持调用方密钥和 OIDC 访问令牌。本文面向部署与运维人员；调用时如何携带令牌及权限范围见 [认证与令牌](guide/auth.md)。

## 方式选择 {#choose}

| 项目 | 调用方密钥 | OIDC |
| --- | --- | --- |
| 适用场景 | 无身份提供方，或调用系统较少 | 已有支持 client credentials 的身份提供方 |
| 令牌形式 | `u8co_` 开头，长期有效，可设到期时间 | 短期 JWT，由调用方自动换取 |
| 配置文件 | `U8CO_KEYS_FILE` | `U8CO_TRUST_FILE` 或 `U8CO_OIDC_*` |
| Windows 管理工具 | 「调用方密钥」页 | 「统一登录」页 |
| Linux 命令 | `sudo u8co keys …` | `sudo u8co oidc …` |
| 限制来源地址 | 支持（`allowed_ips`） | 不支持 |
| 停用生效 | 停用或删除后数秒内生效 | 停用信任项后数秒内生效；单客户端停用在身份提供方操作 |

- 两种方式可同时启用，账套、操作员、限流和审计规则一致。
- 每个调用系统应使用独立 `name`，各占独立限流名额；调用方密钥与 OIDC 信任项不可同名。
- 建议先授予只读权限与测试账套，验证后再放宽。

## 管理方式

### Windows：管理工具

打开 Windows 客户端（U8 接口管理工具）：

- 调用方密钥：进入「调用方密钥」页，新建、停用、轮换或删除密钥（[管理工具](guide/manager.md)）。
- 统一登录（OIDC）：进入「统一登录」页，添加信任项并测试令牌。

### Linux：`u8co` 命令

在 Linux 主机上直接使用 `u8co` 命令管理，无需指定配置文件路径（[Linux 部署](linux.md#operate)）：

```bash
sudo u8co keys create --name app-a --accounts 801 --read --write
sudo u8co keys list
sudo u8co keys rotate 0123456789abcdef --old-valid-hours 24
```

### Windows 命令行

使用服务宿主程序执行（缺省运行目录为 `%ProgramData%\U8Co\api`）：

```powershell
& "$env:ProgramData\U8Co\api\app\u8co-api-service.exe" --root "$env:ProgramData\U8Co\api" --run keys create --name app-a --accounts 801 --read --write
```

管理 OIDC 信任项时将 `keys` 替换为 `oidc`。

## 调用方密钥 {#caller-keys}

请求头格式为 `Authorization: Bearer u8co_<编号>_<密钥正文>`。`u8co_` 开头的令牌仅按调用方密钥校验，其余按 OIDC 校验。

`U8CO_KEYS_FILE` 指向密钥文件，仅保存密钥正文的 SHA-256 摘要：

```json
{
  "version": 1,
  "keys": [
    {
      "id": "0123456789abcdef",
      "name": "app-a",
      "secret_sha256": "<64 位小写十六进制>",
      "read": true,
      "write": true,
      "accounts": ["801"],
      "created_at": "2026-01-01T00:00:00Z"
    }
  ]
}
```

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `id` | 必填 | 16 位小写十六进制，文件内唯一 |
| `name` | 必填 | 调用系统名称，记入审计 `trust` 与只读例外 `callers`；可有多把同名密钥，不可与 OIDC 信任项同名 |
| `secret_sha256` | 必填 | 密钥正文（43 字符）的 SHA-256 摘要 |
| `accounts` | 必填 | 账套号数组，或 `"all"`；实际可用账套取与 `U8CO_ACCOUNTS` 的交集 |
| `created_at` | 必填 | 创建时间（带时区的 ISO 8601） |
| `read`、`write`、`mgmt` | `false` | 读、写（含读）、经营管理查询；至少一项为 `true` |
| `perm_evaluate`、`stats`、`account_ops`、`on_behalf_header` | `false` | 专项权限与代人调用，含义同 OIDC 信任项 |
| `operators` | 不限制 | 允许或禁止登录的 U8 操作员，含义同 OIDC 信任项 |
| `allowed_ips` | 不限制 | 允许的来源 IP 地址或 CIDR 网段 |
| `expires_at` | 不到期 | 到期时间（带时区的 ISO 8601） |
| `disabled` | `false` | 设为 `true` 停用该密钥 |

文件含未知键、重复键、重复编号或无效项时整份失效。

### 密钥命令 {#keys-commands}

| 命令 | 作用 |
| --- | --- |
| `keys create` | 创建密钥（文件不存在时自动创建）。必填 `--name`、`--accounts`（逗号分隔或 `all`）及 `--read`/`--write`/`--mgmt` 之一 |
| `keys list`、`show <编号>` | 查看配置，不显示密钥正文；启用统计时 `list --json` 附带 `last_used_at` |
| `keys disable\|enable\|delete <编号>` | 停用、启用或删除密钥 |
| `keys rotate <编号>` | 按原设置生成新密钥；`--old-valid-hours N` 指定旧密钥宽限小时数（0 为立即失效） |

- `create` 可选参数：`--stats`、`--perm-evaluate`、`--account-ops`、`--on-behalf-header`、`--allow-operators`、`--deny-operators`、`--allow-ips`、`--expires-days N`、`--expires-at <时间>`。
- 原密钥设了到期时间时，`rotate` 须指定 `--expires-days`、`--expires-at` 或 `--no-expiry`。
- 密钥正文仅在 `create`、`rotate` 时显示一次，无法找回；遗失时执行 `rotate` 或新建密钥。
- 各命令均支持 `--file <路径>`（缺省取 `U8CO_KEYS_FILE`）和 `--json`；退出码为 0 成功、1 失败、2 参数无效。文件上限 1 MiB。
- 若文件已写入但目录同步失败，命令仍输出新密钥并返回 0（附带警告），切勿重复执行。

### 生效与轮换

- 服务有请求时最多每秒检查一次文件变更，自动重载，无需重启。启动时文件缺失或无效将导致启动失败。
- 运行中文件无效时，继续沿用上一份有效内容并告警，`/healthz` 的 `caller_keys` 与 `/v1/co/health` 的 `api_caller_keys` 变为 `degraded`。
- 停用全部密钥时将 `keys` 置为 `[]`，切勿删除文件。

轮换步骤：

1. 执行 `rotate` 生成新密钥并交付调用方。
2. 调用方更新为新密钥，通过审计日志中的 `caller`（密钥编号）确认旧密钥已无流量。
3. 停用或删除旧密钥。

同名密钥共享限流名额与幂等记录，轮换期间原 `Idempotency-Key` 仍有效。密钥 `name` 不可更改；从 OIDC 切换为调用方密钥时幂等记录不延续。

### 来源地址 {#caller-ip}

- `allowed_ips` 仅比对 TCP 对端地址，不读取 `X-Forwarded-For`。
- 启用 `U8CO_KEYS_FILE` 后，`u8co-api` 对全部请求（含 OIDC）忽略 `X-Forwarded-For` 与 `X-Forwarded-Proto`，`FORWARDED_ALLOW_IPS` 不再生效。未设置时沿用 uvicorn 缺省行为。
- 存在反向代理或容器 NAT 时，对端地址为代理或网关地址，按调用方限制来源应在代理层配置。
- 直接使用 `uvicorn` 启动且启用调用方密钥时，须附加 `--no-proxy-headers`。

### 文件权限 {#file-access}

- 密钥和信任文件须仅允许运行服务的账户与管理员写入，详见 [配置参考](configuration.md)。
- Linux 缺省创建为 `0600`，属组或其他用户可写时服务拒绝加载；Windows 上其他账户具备写入、删除或改权权限时服务拒绝加载。
- 写命令采用临时文件替换并在同目录保留 `.lock` 文件；容器部署须挂载整个目录，切勿挂载单个文件。

## OIDC 参考 {#oidc}

### 身份提供方设置 {#oidc-provider}

1. 为调用方创建 confidential client，启用 client credentials 授权模式。
2. 将受众（`aud`）设为信任项的 `audience`。
3. 通过声明、scope 或角色向访问令牌写入读写权限，各提供方样例见 `oidc presets`。
4. 通过管理工具、「`oidc add`」或信任文件写入发行者与受众；提供方不支持 discovery 时另行配置 `jwks_url`。
5. 使用 `oidc test-token` 验证命中的信任项、权限与账套。

令牌离线校验要求：`iss` 与 `aud` 精确命中一项，头部含 `kid`，签名算法在允许列表中（缺省 `RS256`，不接受 HS 系列），`exp`/`nbf` 时钟偏差不超过 `U8CO_JWT_LEEWAY`（缺省 60 秒）。

### 信任文件 {#trust-file}

信任文件为 JSON 数组，每项对应一组可信的（`issuer`、`audience`），样例见 `api/trust.example.json`：

```json
[
  {
    "name": "app-a",
    "issuer": "https://idp.example.com",
    "audience": "u8co-api",
    "jwks_url": "https://idp.example.com/oauth/jwks",
    "algorithms": ["RS256"],
    "write_claim": "u8co_write",
    "read_claim": "u8co_read"
  },
  {
    "name": "app-b",
    "issuer": "https://login.example.com/tenant-b/v2.0",
    "audience": "api://u8co-api",
    "write_scope": "u8co.write",
    "read_scope": "u8co.read",
    "accounts_claim": "u8co_accs",
    "accounts": ["801", "802"]
  }
]
```

### 认证键

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `name` | 必填 | 调用方名称（亦接受 `caller`），区分大小写，在信任文件、环境变量项与调用方密钥间全局唯一，不可更改 |
| `issuer` | 必填 | 令牌 `iss`，须为 `https` |
| `audience` | 必填 | 令牌 `aud` 须包含此值 |
| `jwks_url` | 无 | 公钥地址，须为 `https`；省略时读取 `{issuer}/.well-known/openid-configuration` 并校验其中 `issuer` 一致 |
| `allow_insecure_http` | `false` | 设为 `true` 方允许 `jwks_url` / `jwks_uri` 使用 `http`（本机回环地址除外），仅限可信内网 |
| `algorithms` | `["RS256"]` | 允许的签名算法，可选 RS、PS、ES 系列，不接受 HS 系列 |
| `disabled` | `false` | 设为 `true` 停用该项，其 `name` 与（`issuer`、`audience`）仍保留占用 |

### 授权键

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `write_claim` / `read_claim` | `u8co_write` / `u8co_read` | 写权限、只读权限的布尔声明名，值须为 JSON `true` |
| `write_scope` / `read_scope` | 无 | 令牌 `scope` 或 `scp` 包含该值时授予对应权限 |
| `mgmt_claim` / `mgmt_scope` | 无 | 经营管理查询（`/v1/co/mgmt/*`）权限，写权限不可替代（无权返回 403 `mgmt_forbidden`） |
| `write_role` / `read_role` / `mgmt_role` | 无 | 按角色授予写、读或经营管理权限，三者不可同名，区分大小写 |
| `roles_claim` | `roles` | 角色所在声明名；无同名顶层声明时按点号逐层查找（如 `realm_access.roles`） |
| `accounts_claim` | 无 | 令牌账套声明（数组或逗号/空格分隔字符串）；配置后令牌缺此声明则无可用账套 |
| `accounts` | 无 | 静态账套上限（非空不重复的三位数字字符串数组） |
| `perm_evaluate` | `false` | 设为 `true` 方可调用 `/v1/co/perm/evaluate` 与 `/v1/co/perm/check_operations` |
| `stats` | `false` | 设为 `true` 方可调用 `/v1/co/stats/*` 与 `GET /metrics` |
| `account_ops` | `false` | 设为 `true` 方可调用 `/v1/co/accounts/*`（[测试账套维护](guide/accounts.md)） |
| `on_behalf_header` | `false` | 设为 `true` 时审计终端用户取 `U8CO_USER_HEADER` 中的 UUID，令牌 `sub` 另记于 `sub` 字段 |
| `operators` | 无 | 限定可登录的 U8 操作员：`{"allow": [...], "deny": [...]}`，不分大小写，`deny` 优先，拒绝返回 403 `operator_forbidden` |

补充规则：

- 布尔声明、scope、角色任一命中即授权；`mgmt_claim` 不可与 `write_claim`、`read_claim`、`accounts_claim` 同名，`mgmt_scope` 不可与 `write_scope`、`read_scope` 相同。
- 实际可用账套为 `U8CO_ACCOUNTS`、令牌 `accounts_claim`（如配置）与静态 `accounts` 三者的交集，对单账套、经营管理及公司间路由均生效。
- 专项权限（`perm_evaluate`、`stats`、`account_ops`）须同时具备读或写权限，无法由令牌声明开启；`perm/evaluate` 与 `perm/check_operations` 另须在 U8 连接服务侧放行。
- 信任项的（`issuer`、`audience`）不可重复；无任何启用信任项且未配置调用方密钥时，`/v1` 请求一律返回 401。
- 拉取发现文档与 JWKS 仅跟随 `https` 至 `https` 的重定向；修改、停用或删除信任项时立即作废其公钥缓存。

### 信任配置生效

- 信任配置文件有请求时最多每秒检查一次并自动重载；`U8CO_OIDC_*` 环境变量项修改后须重启服务。
- 运行中新内容无效（含与密钥同名或文件被删除）时，继续沿用上一份有效内容并告警，`/healthz` 的 `oidc_trust` 变为 `degraded`。
- 停用文件中全部信任项时将内容改为 `[]`，切勿删除文件。

### OIDC 命令 {#oidc-commands}

Linux 使用 `sudo u8co oidc …`，Windows 使用 `u8co-api-service.exe --root %ProgramData%\U8Co\api --run oidc …`：

```bash
sudo u8co oidc discover --issuer https://idp.example.com
echo '{"name":"app-a","issuer":"https://idp.example.com","audience":"u8co-api","accounts":["801"]}' | sudo u8co oidc add
sudo u8co oidc test-token < token.txt
```

| 命令 | 作用 |
| --- | --- |
| `oidc list`、`show <名称>` | 查看信任项；环境变量定义项标为 `env` 且只读 |
| `oidc add` | 从标准输入读取 JSON 对象新增信任项 |
| `oidc update <名称>` | 按标准输入 JSON 修改字段（`null` 表示删除该键，`name` 不可改） |
| `oidc disable\|enable\|delete <名称>` | 停用、启用或删除信任项 |
| `oidc discover --issuer <地址>` | 检查发现文档、证书、签名算法、公钥数与令牌端点（`http` 须加 `--allow-insecure-http`） |
| `oidc test-token` | 从标准输入读取令牌并核对命中的信任项、权限、账套与拒绝原因 |
| `oidc presets` | 查看常见身份提供方（Keycloak、authentik、Microsoft Entra ID、Casdoor、ZITADEL）的填写方式 |

- 除 `discover`、`presets` 外均支持 `--file <路径>`（缺省取 `U8CO_TRUST_FILE`）；全部命令支持 `--json`。
- `add`、`update` 校验重名时读取 `--keys-file` 或 `U8CO_KEYS_FILE`。
- `discover --json` 错误码：`unreachable`、`tls_untrusted`、`not_provider`、`issuer_mismatch`。
- 令牌仅从标准输入读取，不接受命令行参数，不写入日志。`discover` 与 `test-token` 须在代理和根证书与服务一致的主机上执行。

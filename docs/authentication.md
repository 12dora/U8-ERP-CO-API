# 调用方认证

API 服务的调用方使用 Bearer 令牌表明身份。令牌有两种：API 服务签发的调用方密钥，或身份提供方签发的 OIDC 访问令牌。本文供部署人员配置认证；调用时如何携带令牌及各类权限的调用范围，见 [认证与令牌](guide/auth.md)。

## 选择 {#choose}

| | 调用方密钥 | OIDC |
| --- | --- | --- |
| 适用 | 没有身份提供方，或调用方只有几个系统 | 已有支持 client credentials 的身份提供方 |
| 令牌 | `u8co_` 开头，长期有效，可设到期时间 | 访问令牌（JWT），短期有效，由调用方自动换取 |
| 配置 | `U8CO_KEYS_FILE` | `U8CO_TRUST_FILE` 或 `U8CO_OIDC_*` |
| 管理命令 | `u8co-api keys` | `u8co-api oidc` |
| Windows 管理工具 | 「调用方密钥」页 | 「统一登录」页 |
| 权限来源 | 密钥自身的设置 | 令牌里的布尔声明、scope 或角色 |
| 限制来源地址 | 支持（`allowed_ips`） | 不支持 |
| 停用 | 停用或删除密钥，几秒内生效 | 停用信任项，几秒内生效；停用单个客户端在身份提供方进行，已签发的令牌到期前仍有效 |

- 两种可以同时启用。账套、操作员、限流和审计的规则相同。
- 每个调用系统使用单独的名称（密钥的 `name`、信任项的 `name`），各有一份限流名额。密钥与信任项不能同名。
- 先给只读权限和测试账套，验证后再放宽。
- 容器部署在命令前加 `docker compose exec u8co-api`（从标准输入读内容时用 `exec -T`）；Windows 服务方式用 `u8co-api-service.exe --root <目录> --run keys …`、`--run oidc …`；从源码运行用 `uv run u8co-api …`。

## 调用方密钥 {#caller-keys}

请求头不变：`Authorization: Bearer u8co_<编号>_<密钥正文>`。`u8co_` 开头的令牌只按调用方密钥校验，其余按 OIDC 校验。

`U8CO_KEYS_FILE` 指向密钥文件。文件由命令 `u8co-api keys` 维护，只存密钥正文的 SHA-256：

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
      "operators": {"allow": ["op001"]},
      "allowed_ips": ["192.0.2.20", "198.51.100.0/24"],
      "expires_at": "2027-01-01T00:00:00Z",
      "created_at": "2026-01-01T00:00:00Z"
    }
  ]
}
```

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `id` | 必填 | 16 位小写十六进制，文件内唯一 |
| `name` | 必填 | 调用系统的名称，写法同信任项的 `name`，作用也相同（审计的 `trust`、只读例外的 `callers`）。可以有多把同名密钥，不能与 OIDC 信任项同名 |
| `secret_sha256` | 必填 | 密钥正文（43 个字符）的 SHA-256 |
| `accounts` | 必填 | 账套号数组，或 `"all"`（`U8CO_ACCOUNTS` 里的全部账套）。实际可用账套还要与 `U8CO_ACCOUNTS` 取交集 |
| `created_at` | 必填 | 创建时间，带时区的 ISO 8601 |
| `read`、`write`、`mgmt` | `false` | 读、写（含读）、经营管理查询。至少一项为 `true` |
| `perm_evaluate`、`stats`、`account_ops`、`on_behalf_header` | `false` | 同信任项的同名键 |
| `operators` | 不限 | 同信任项的同名键 |
| `allowed_ips` | 不限 | 允许的来源：IP 地址或 CIDR 网段 |
| `expires_at` | 不到期 | 到期时间，带时区的 ISO 8601 |
| `disabled` | `false` | 停用 |

有未知键、重复键、重复编号，或任何一项不合规则时，整份文件无效。

### 密钥命令 {#keys-commands}

```bash
u8co-api keys create --name key-a --accounts 801 --read --write
u8co-api keys list
u8co-api keys rotate 0123456789abcdef --old-valid-hours 24
```

| 命令 | 作用 |
| --- | --- |
| `create` | 创建密钥，文件不存在时一并创建。必须给 `--name`、`--accounts`（逗号分隔，或 `all`），以及 `--read`、`--write`、`--mgmt` 中至少一项 |
| `list`、`show <编号>` | 查看设置，不显示密钥。`list` 可加 `--name`；启用调用统计时 `list --json` 的每把密钥另带 `last_used_at`（精确到小时，`null` 表示统计保留期内未使用） |
| `disable <编号>`、`enable <编号>`、`delete <编号>` | 停用、启用、删除 |
| `rotate <编号>` | 按原设置创建一把新密钥，原密钥继续有效。`--old-valid-hours N` 让原密钥 N 小时后失效，0 为立即失效 |

- `create` 的可选参数：`--stats`、`--perm-evaluate`、`--account-ops`、`--on-behalf-header`、`--allow-operators`、`--deny-operators`、`--allow-ips`（后三项逗号分隔）、`--expires-days N` 或 `--expires-at <时间>`。
- 原密钥有到期时间时，`rotate` 必须给 `--expires-days`、`--expires-at` 或 `--no-expiry`。
- 密钥只在 `create`、`rotate` 时显示一次，不能找回；遗失时创建新密钥。
- 每个命令都可加 `--file <路径>`（缺省取 `U8CO_KEYS_FILE`）和 `--json`（输出一行 JSON，供程序调用）。
- 退出码：0 成功，1 失败，2 用法无效。
- 写入后文件超过 1 MiB 时命令失败，原文件不变。
- 文件已写入但目录未能同步至磁盘时，结果照常输出（含新密钥），退出码为 0；`--json` 另带 `warning`，否则警告输出至标准错误。切勿因此重复执行 `create`、`rotate`。

### 密钥生效

- 有请求到达时，服务最多每秒核对一次文件，内容变更后自动加载，无需重启。
- 启动时文件不存在或无效，进程启动失败。
- 运行中文件无效时，继续使用上一份有效内容并记一条警告；`/healthz` 的 `caller_keys` 和 `/v1/co/health` 的 `api_caller_keys` 为 `degraded`。此时停用、删除不会生效，应尽快修复文件。
- 如需立即停用全部密钥，将 `keys` 改为空数组，切勿删除文件。

### 轮换

1. 执行 `rotate`，将新密钥交付给调用方。
2. 调用方更新为新密钥。审计的 `caller` 为密钥编号，据此确认旧密钥不再使用。
3. 停用或删除旧密钥。

密钥的 `name` 是调用方身份，不能改，轮换出的新密钥沿用原名称；要用新名称时另建密钥。

同名的多把密钥是同一个调用方：共用限流名额和幂等记录，轮换期间带原 `Idempotency-Key` 重试仍取回原结果。不同的系统用不同的 `name`。从 OIDC 改用密钥时幂等记录不延续，先确认没有结果未定的写请求。

### 来源地址 {#caller-ip}

- `allowed_ips` 与 TCP 连接的对端比较，不看 `X-Forwarded-For`。
- 设置 `U8CO_KEYS_FILE` 后 `u8co-api` 对所有请求（含 OIDC）不再采信 `X-Forwarded-For`、`X-Forwarded-Proto`，访问日志记对端地址，`FORWARDED_ALLOW_IPS` 不起作用。没设置时保持 uvicorn 缺省：采信来自 `127.0.0.1`（或 `FORWARDED_ALLOW_IPS`）的代理。
- API 前有反向代理时，对端是代理，`allowed_ips` 只能写代理的地址；按调用方来源限制要在代理上做。
- 容器发布端口经过地址转换时，对端可能是容器网关。先不设限制，从 uvicorn 访问日志确认实际地址。
- 直接用 `uvicorn` 启动且启用了调用方密钥时加 `--no-proxy-headers`，否则来自本机代理的 `X-Forwarded-For` 会改写对端地址。

### 文件权限 {#file-access}

- 文件不含密钥正文，但具备写权限的账户可自行添加密钥。目录和文件权限仅限运行服务的账户和管理员。
- Linux：新文件为 0600；属组或其他用户可写、或属主既不是运行服务的用户也不是 root 时，服务拒绝使用。用 root 执行命令时，新文件的属主取自目录，已有文件的属主不变。锁文件是链接或有多个硬链接时命令失败。
- Linux 上写配置和密钥的命令（`keys`、`oidc`、`policy`、`tls import-pfx`、`backup`、`restore`、`setup`）只跟随「只有 root 或当前账户能建」的符号链接（链接和它所在目录都属于它们，且别的账户不可写）；别的链接报错。`setup`、`restore` 在部署目录以内一概不跟随链接。
- Windows：其他账户对文件有写入、删除或改权限的权限时，服务拒绝使用。新文件继承目录的 ACL，在目录上设置：只给 SYSTEM、Administrators 和服务账号，关闭从上级继承。继承来的权限会让新文件被拒绝时，命令不写入并报错。
- 命令以「写临时文件再替换」的方式保存，并在同目录留存 `.lock` 文件。容器中须挂载目录，切勿仅挂载单个文件，否则容器无法感知替换后的文件。

## OIDC {#oidc}

### 身份提供方的设置 {#oidc-provider}

1. 为调用方建一个 confidential client，开启 client credentials。
2. 受众（`aud`）设为信任项的 `audience`。
3. 通过协议映射、scope 或角色，将读写权限写入访问令牌。各提供方的配置方式见 `u8co-api oidc presets`。
4. 使用 `u8co-api oidc add` 或编辑文件，将发行者、受众写入信任配置；提供方不支持 discovery 时另行配置 JWKS 地址。
5. 取一个令牌，用 `u8co-api oidc test-token` 核对命中的信任项、权限和账套。

令牌离线校验：`iss`、`aud` 恰好命中一个信任项，头部有 `kid`，签名算法在允许范围内（缺省 RS256，不接受 HS），`exp` / `nbf` 的时钟偏差不超过 `U8CO_JWT_LEEWAY`（缺省 60 秒）。

### 信任文件 {#trust-file}

信任文件是 JSON 数组，每项对应一个可信的（发行者、受众）。样例 `api/trust.example.json`：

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
| `name` | 必填 | 调用方名称。见下文「调用方名称」 |
| `issuer` | 必填 | 令牌的 `iss`，必须是 https |
| `audience` | 必填 | 令牌的 `aud` 必须包含它 |
| `jwks_url` | 无 | 签名公钥地址，必须是 https。不写时读取 `{issuer}/.well-known/openid-configuration`，要求其中 `issuer` 一致，再用其 `jwks_uri`（同样必须是 https） |
| `allow_insecure_http` | `false` | 设为 JSON `true` 才允许 `jwks_url` / `jwks_uri` 使用 http。见下文 |
| `algorithms` | `["RS256"]` | 允许的签名算法，可选 RS、PS、ES 系列，不接受 HS |
| `disabled` | `false` | 设为 JSON `true` 停用该项：不接受它的令牌，它的 `name`、（`issuer`、`audience`）仍占用 |

`allow_insecure_http`：本机回环地址（`127.0.0.1`、`::1`、`localhost`）不必设置。http 上的中间人替换公钥即可伪造令牌，只在可信网络中使用。

### 授权键

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `write_claim` / `read_claim` | `u8co_write` / `u8co_read` | 写权限、只读权限的布尔声明名，值必须是 JSON `true` |
| `write_scope` / `read_scope` | 无 | 也可用 scope 授权：令牌的 `scope` 或 `scp` 含该值 |
| `mgmt_claim` / `mgmt_scope` | 无 | 经营管理查询（`/v1/co/mgmt/*`）的权限。见下文「经营管理权限」 |
| `write_role` / `read_role` / `mgmt_role` | 无 | 按角色授写、只读、经营管理权限。见下文「按角色授权」 |
| `roles_claim` | `roles` | 角色所在的声明 |
| `accounts_claim` | 无 | 设置后令牌只能使用该声明中列出的账套，再与 `U8CO_ACCOUNTS` 取交集。见下文「账套限制」 |
| `accounts` | 无 | 该信任项的静态账套上限。见下文「账套限制」 |
| `perm_evaluate` | `false` | 设为 JSON `true` 才能调用 `/v1/co/perm/evaluate`、`/v1/co/perm/check_operations`。见下文「专项权限」 |
| `stats` | `false` | 设为 JSON `true` 才能调用 `/v1/co/stats/*` 和读取 `GET /metrics`。见下文「专项权限」 |
| `account_ops` | `false` | 设为 JSON `true` 才能调用 `/v1/co/accounts/*`。见下文「专项权限」 |
| `on_behalf_header` | `false` | 设为 JSON `true` 表示这是代人调用的机器调用方。见下文「代人调用」 |
| `operators` | 无 | 限定该调用方能用的 U8 登录操作员。见下文「操作员限制」 |

调用方名称（`name`）：

- 与令牌的客户端标识共同组成限流键，并记入审计的 `trust` 字段。也接受键名 `caller`。
- 信任文件各项与环境变量定义的那一项（`U8CO_OIDC_NAME`，缺省 `default`）合起来必须唯一。
- 逐字比较、区分大小写（`app-a` 与 `APP-A` 是两项）；重名时 API 启动失败，即使发行者、受众都不同。
- 名称是调用方身份，不能改：`oidc update` 拒绝改名。要用新名称时删除原项再新建；新名称是另一个调用方，先核对完结果未定的写请求，并同步修改只读例外的 `callers`。
- 只读例外的 `callers` 按它认调用系统。

经营管理权限（`mgmt_claim` / `mgmt_scope`）：

- 令牌中该布尔声明为 JSON `true`，`scope` / `scp` 含该值，或角色里有 `mgmt_role`。
- `mgmt_claim`、`mgmt_scope`、`mgmt_role` 都不设置时，该发行者的令牌一律没有经营管理权限，写权限也不能代替（403 `mgmt_forbidden`）。
- `mgmt_claim` 不能与 `write_claim`、`read_claim`、`accounts_claim` 同名，`mgmt_scope` 不能与 `write_scope`、`read_scope` 相同，否则启动失败。
- 经营管理查询可查看各账套的利润、往来、资金，仅授予确有需要的调用方。

按角色授权（提供方将应用权限放入列表时）：

- `roles_claim` 先按声明名整体匹配；没有同名声明时按点号逐层取，如 `realm_access.roles`、`resource_access.<客户端>.roles`。
- 声明值可以是字符串、字符串数组，或键为角色名、值都是对象的对象（及这种对象的数组，ZITADEL 的写法）。
- 角色名逐字比较、区分大小写。`write_role` 与 `read_role` 不能相同，`mgmt_role` 不能与二者相同，否则启动失败。
- 布尔声明、scope、角色任一命中即授权。只想按角色授权时，不要在提供方发出缺省名称的布尔声明。

账套限制：

- `accounts_claim` 的值是数组，或逗号、空格分隔的字符串；令牌没有该声明时一个账套都不能用。不设置时令牌不限制账套。
- `accounts` 是非空、不重复的三位数字字符串数组。
- 实际可用账套 = `U8CO_ACCOUNTS` ∩ 令牌账套声明（配置了 `accounts_claim` 时）∩ `accounts`，令牌声明不能放宽它。
- 单账套路由、经营管理查询和公司间多账套路由都按该结果判定（403 `account_not_allowed`）。
- `accounts` 适合为测试或机器客户端固定可用账套，防止身份提供方的映射误加其他账套。

专项权限（`perm_evaluate`、`stats`、`account_ops`）：

- 令牌还须有读或写权限；令牌中的声明不能打开它们。读、写、经营管理、调用统计权限均不能代替 `account_ops`。
- `perm_evaluate`：查询其他操作员的权限、检查写入操作所需的权限，只授予专门的系统后台调用方。
- 桥一侧 `perm/evaluate` 另须将调用操作员列入 `permEvaluateOperators`，`perm/check_operations` 另须开启 `permCheckOperations`。
- `stats`：见[调用统计](configuration.md#调用统计)。可查看全部调用方和账套的调用计数，仅授予运维调用方。同一权限可读取[监控指标](configuration.md#metrics)。
- `account_ops`：测试账套维护，见 [测试账套维护](guide/accounts.md)。

代人调用（`on_behalf_header`）：审计的终端用户取 `U8CO_USER_HEADER` 头中的 UUID，令牌自身的 `sub` 另记在审计的 `sub` 字段。不设置时令牌有 `sub` 即以 `sub` 为终端用户，该头被忽略。

操作员限制（`operators`，写法 `{"allow": [...], "deny": [...]}`，两个列表都可省略，只收这两个键）：

- 编码去首尾空白、不分大小写比较；`allow` 为空或没写表示不限，`deny` 优先。
- 登录操作员不在范围内时 403 `operator_forbidden`，不访问桥。
- 单账套、公司间、经营管理、`perm/*`、`idempotency/get` 都判定；`perm/evaluate` 的 `subject` 不算。
- 与写入策略的操作员规则是两层。用于让只给后台服务用的操作员不被其他调用方使用。

信任配置的通用规则：

- 令牌的 `iss` 和 `aud` 必须恰好命中一项。重复的（`issuer`、`audience`）和未知键都使启动失败。
- 没有任何启用的信任项，也没有配置调用方密钥时，所有 `/v1` 请求返回 401。
- JWKS 按地址缓存：遇到未知 `kid` 才刷新，同一地址两次成功刷新至少间隔 300 秒，失败记忆 30 秒，响应上限 256 KiB。信任项停用、删除或修改后，它的公钥缓存作废，下次用到时重新拉取。
- 拉取发现文档和公钥时只跟随 https 到 https 的跳转；跳到 http 或其他协议、以及 http 来源的任何跳转都按拉取失败处理。
- 身份提供方已在令牌中使用其他声明名时，在信任项中修改 `write_claim` / `read_claim` 即可。

### 信任配置生效

- 有请求到达时，服务最多每秒核对一次信任配置文件，内容变更后自动加载，无需重启。`U8CO_OIDC_*` 定义的项修改后须重启。
- 启动时文件无效，进程启动失败。
- 运行中新内容无效（含与调用方密钥同名、读过之后文件被删除）时，继续使用上一份有效内容并记一条警告，`/healthz` 的 `oidc_trust` 为 `degraded`。此时停用、删除不会生效，应尽快修复。既没有信任配置文件也没有 `U8CO_OIDC_*` 时没有 `oidc_trust`。
- 如需立即停用文件中的全部信任项，可停用各项或将文件改为 `[]`，切勿删除文件。`U8CO_OIDC_*` 定义的项不受影响，须移除对应变量并重启 API。
- 具备该文件写权限的账户可添加自定义身份提供方，须仅授予管理员写权限。属组或其他账户可写时服务将记录警告。
- 容器中须挂载目录，切勿仅挂载单个文件，否则无法感知替换后的文件。

### 命令 {#oidc-commands}

```bash
u8co-api oidc discover --issuer https://idp.example.com
echo '{"name":"app-a","issuer":"https://idp.example.com","audience":"u8co-api","accounts":["801"]}' | u8co-api oidc add
u8co-api oidc test-token < token.txt
```

| 命令 | 作用 |
| --- | --- |
| `list`、`show <名称>` | 查看信任项。环境变量定义的项标为 `env`，只读 |
| `add` | 从标准输入的 JSON 对象新增一项，文件不存在时一并创建 |
| `update <名称>` | 按标准输入的 JSON 对象修改：给出的字段替换，`null` 删除，其余不变；`name` 不能改 |
| `disable <名称>`、`enable <名称>`、`delete <名称>` | 停用、启用、删除 |
| `discover --issuer <地址>` | 读取发现文档和签名公钥：能否连接、证书、`issuer` 是否一致、签名算法、公钥数、令牌端点 |
| `test-token` | 验证标准输入里的访问令牌：命中的信任项、到期时间、权限、账套、操作员；拒绝时给出确切原因和令牌里的声明名 |
| `presets` | 常见身份提供方（Keycloak、authentik、Microsoft Entra ID、Casdoor、ZITADEL）的填写方法 |

- 除 `discover`、`presets` 外都可加 `--file <路径>`（缺省取 `U8CO_TRUST_FILE`，没设时用缺省路径）；全部可加 `--json`（输出一行 JSON，供程序调用）。
- `add`、`update` 核对名称时用的密钥文件取 `--keys-file` 或 `U8CO_KEYS_FILE`。
- `discover` 的 `jwks_uri` 要用 http 时加 `--allow-insecure-http`。
- 退出码：0 成功，1 失败，2 用法无效。写入、锁和文件权限规则同调用方密钥文件；改写后属组和其他账户仅保留读权限。
- `discover` 的 `--json` 错误码：`unreachable`、`tls_untrusted`、`not_provider`、`issuer_mismatch`。
- 令牌只从标准输入读，不接受参数，不记录。`test-token` 的确切原因只在本机命令里给出，HTTP 一侧仍只回 401。
- 命令读取当前环境中的 `U8CO_OIDC_*`、`U8CO_ACCOUNTS`、`U8CO_JWT_LEEWAY`，须与服务保持一致：Windows 服务方式使用 `u8co-api-service.exe --root <目录> --run oidc …`；容器中使用 `docker compose exec -T`。
- `discover`、`test-token` 从命令所在的主机访问身份提供方，代理和根证书要与服务一致。

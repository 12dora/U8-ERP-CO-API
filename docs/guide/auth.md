---
title: 认证与令牌
summary: Bearer 令牌、读写分级、账套与操作员限制、调用方标识。
---

API 服务用 Bearer 令牌（调用方密钥或 OIDC 令牌）识别调用方，再用请求体里的 U8 操作员和口令登录 U8。两层认证互相独立：令牌决定能调哪些接口，U8 操作员决定能读写哪些数据（见 [U8 权限](permissions.md)）。

## 令牌 {#token}

- 每个请求带 `Authorization: Bearer <令牌>`。令牌有两种，部署方启用其中一种或两种：
  - 调用方密钥：`u8co_` 开头，由 API 服务签发，见 [调用方认证](../authentication.md#caller-keys)。
  - OIDC 访问令牌（JWT）：由身份提供方签发，见 [调用方认证](../authentication.md#oidc)。
- 请求体带账套、操作员编码和口令。口令只用于本次请求，不保存，不写审计。
- 直接调桥（`/u8co/v1/*`）不用令牌，用 HMAC 签名和来源 IP 白名单，没有下面的读写分级，见 [架构](../architecture.md)。
- 调用方密钥的权限写在密钥文件里（`read`、`write`、`mgmt`、`perm_evaluate`、`stats`、`account_ops`）。下文「信任项写了」的各项，密钥有同名设置，作用相同。
- 密钥未知、无效、已停用、已到期或来源地址不符，均返回 401 `unauthorized`，不说明具体原因；管理员可在审计日志中查询。
- OIDC 令牌的权限来自它命中的信任项：布尔声明（缺省 `u8co_write`、`u8co_read`），`scope` / `scp` 里配置的 scope，或角色列表里配置的角色。声明值必须是 JSON 布尔 `true`，字符串 `"true"` 不算。

## 读写分级 {#access-levels}

OpenAPI 里每个 `/v1/co` 操作带扩展字段 `x-u8co-access`，取值 `read`、`write`、`mgmt`、`perm_evaluate`、`stats`、`account_ops`。接口页上的 读 / 写 / 管理 徽章与它一致。

| 权限 | 能调用 | 没有时 |
| --- | --- | --- |
| 写权限 | 全部路由（另有要求的除外，见下） | — |
| 只读权限 | 标「读」的路由 | 写路由 403 `forbidden`「只读权限不能调用写操作」，不访问桥 |
| 两个都没有 | 无 | 403 `forbidden`「无权使用 CO 接口」 |
| 经营管理权限（信任项的 `mgmt_claim` 声明为 `true`，`scope` 含 `mgmt_scope`，或角色里有 `mgmt_role`） | 经营管理查询 `/v1/co/mgmt/*`，公司间对账、多账套汇总、合并试算 `reports/intercompany_match`、`reports/aggregate`、`reports/consolidation`。写权限不代替它 | 403 `mgmt_forbidden`「无权查询经营管理数据」 |
| 信任项写了 `perm_evaluate: true`，且令牌有读或写权限 | `perm/evaluate`（查别的操作员的权限，见 [权限查询](../ref/system/perm.md)），桥上另按 `permEvaluateOperators` 校验；`perm/check_operations`（写入操作的权限自检），桥上另须开启 `permCheckOperations` | 403 `forbidden`「无权查询其他操作员的权限」，不访问桥 |
| 信任项写了 `stats: true`，且令牌有读或写权限 | `stats/usage`、`stats/candidates`（见 [调用统计](../ref/system/stats.md)）。写权限、经营管理权限都不代替它 | 403 `forbidden`「无权查询调用统计」 |
| 信任项写了 `account_ops: true`，且令牌有读或写权限 | `accounts/copy`、`accounts/refresh`、`accounts/delete`、`accounts/cleanup`、`accounts/adopt`、`accounts/list`、`accounts/jobs/{id}`（见 [测试账套维护](accounts.md)）。读、写、经营管理、调用统计权限均不能代替它 | 403 `forbidden`「无权执行账套维护操作」 |

没登记读写级别的路由按写处理。配置了写入策略时，写路由还要过策略的放行规则、冻结和时段，见 [写入](writes.md)。

## 账套 {#accounts}

- 请求的 `acc` 必须在 `U8CO_ACCOUNTS` 里，否则 403 `account_not_allowed`「账套不在允许列表」。
- 信任项配置了 `accounts_claim` 时，`acc` 还必须在令牌的这个声明里，否则 403 `account_not_allowed`「令牌无权使用该账套」。
- 使用调用方密钥时，`acc` 还必须在密钥的 `accounts` 里，否则同上。
- `acc` 在 `U8CO_READONLY_ACCOUNTS` 里时，写路由 403 `account_read_only`「该账套只开放读取」，见 [写入](writes.md#read-only)。
- 上面几种情况都不访问桥。

## 操作员 {#operators}

信任项可写 `operators`，限定这个调用方能用哪些 U8 登录操作员：

```json
{"operators": {"allow": ["op001"], "deny": ["op900"]}}
```

- 两个列表都可省略，也不能有别的键，否则启动失败。
- 操作员编码去首尾空白后不分大小写比较。`allow` 为空或没写表示不限；`deny` 优先于 `allow`。
- 请求里登录用的操作员不在范围内时 403 `operator_forbidden`「该调用方不能使用此 U8 操作员」，错误体带 `field: "operator"`，`retryable` 为 `false`，不访问桥，审计行 `outcome` 记 `denied`。
- 所有带操作员的路由都判定：单账套读写路由、`login-check`、`perm/snapshot`、`perm/evaluate`、`idempotency/get`，以及公司间和经营管理的多账套路由（`logins` 里任一个不符，整个请求拒绝，一个桥都不调）。
- `perm/evaluate` 仅校验登录操作员，被查询的 `subject` 非登录操作员，不受此限制；`meta` 不携带操作员，不受影响。
- 该配置与写入策略中的操作员 allow / deny 相互独立，互不合并，须同时满足。
- 用途：将专供后台服务使用的操作员排除在其他调用方之外，例如在前台应用的信任项中配置 `deny`，或仅 `allow` 其专用操作员。

## 调用方与审计 {#callers}

- 调用方按「信任项:客户端:sub」区分。令牌不含 `sub`，或 `sub` 与客户端相同时，记为「信任项:客户端」。调用方密钥仅按 `name` 区分，同名的多把密钥视为同一调用方。
- 幂等记录（`caller` 字段）、`idempotency/get` 及各调用方的并发与频率限额均按此标识计算。同一 `azp` 下的两个用户无法查询彼此的幂等结果。
- 审计的终端用户（`user`）：令牌含 `sub` 时取 `sub`，`U8CO_USER_HEADER` 头被忽略。仅当信任项或密钥配置了 `on_behalf_header: true` 的机器调用方（代人调用）才取请求头中的 UUID，令牌自身的 `sub` 另记于 `sub` 字段。
- 错误消息截断、编码清单折叠与 `detail` 过滤规则见 [错误码](errors.md#shape)。

## 不需要令牌的路由 {#no-token}

`GET /healthz` 只用于容器和负载均衡的存活检查，不需要令牌，详见 [健康检查](../ref/system/health.md#healthz)。其余 `/v1/co/*` 和 `GET /v1/openapi.json` 都要令牌。

<details markdown="1"><summary>U8 实现</summary>

- 读写登记表只有一张：`api/u8co_api/co_access.py` 的 `ACCESS`。
- 经营管理缓存的键包含调用方与各账套「账套、操作员、口令、年度、日期」的 HMAC（进程内随机密钥）。每次请求先由桥按本次口令登录读取 `mgmt/meta`；口令无效的请求将收到桥的登录错误，无法命中缓存。

</details>

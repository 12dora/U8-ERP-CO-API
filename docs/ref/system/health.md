---
title: 健康检查与登录检查
summary: 检查服务与桥是否可用，以及某个 U8 操作员能否登录。
---

`health` 报告桥和 API 的运行状态，不需要账套和口令。`login-check` 用请求里的账套、操作员和口令真正登录一次 U8，确认三者可用。

另有无需令牌的存活检查 `GET /healthz`，见[文末](#healthz)。

## 健康检查 {#health}

检查桥是否可达，并返回版本、许可点数、写入策略和各开关状态。

```op
GET health
```

- 不带请求体，不需要账套。
- API 的 `/v1/co/health` 需要令牌（读权限）；桥的 `GET /u8co/v1/health` 可以不签名，另有[运行状态字段](#bridge-fields)。
- 桥有任务超过时限（缺省 3 分钟，长任务另行放宽）仍未结束，或工作线程退出时返回 503 `{"ok":false,"code":"unhealthy"}`。经 API 时桥回了这个错误的，原样是 503 `unhealthy`；桥无法连接或应答无效的是 503 `unavailable`。均不计入调用方的每分钟次数。

```json 响应
{"ok": true, "version": "1", "bridge": "ok", "license": "ok",
 "license_detail": {"SA": {"used": 3, "limit": 10, "full_24h": 0}},
 "license_source": "leases",
 "license_packs": {"XX": {"used": 3, "limit": 10, "modules": ["PU", "SA", "ST"]}},
 "write_policy": {"state": "off"}, "read_only_accounts": ["803"], "replicated_writes": false,
 "wedged_logins": {"active": false, "count_24h": 0, "last_at": null, "recycles_24h": 0, "restarts_24h": 0},
 "compat": "ok", "compat_changes": 0, "compat_checked_at": "2026-01-01T00:00:00Z",
 "stats": {"state": "ok", "pending_keys": 0, "dropped": 0}}
```

### 响应字段 {#health-fields}

API 返回 `ok`、`version`，以及桥报告的下列字段；桥未报告或值为 `null` 的省略（例如桥未完成第一次探测时没有 `compat_checked_at`）。

| 字段 | 说明 |
| --- | --- |
| `version` | 桥协议版本，当前为 `1`。产品版本号见[桥直连另有的字段](#bridge-fields)的 `release` |
| `bridge` | 仅 API。与缺省桥的连接状态，取值同 [`/healthz`](#healthz)：`ok`，或 `refused`（桥可达但拒绝本服务的请求，其他接口均会失败；状态码仍为 200）。桥不可达或不健康时本接口返回 503，没有这个字段 |
| `simulated` | 桥是[模拟桥](../../development.md#simbridge)（开发用，不连 U8）时为 `true`；真实桥省略 |
| `license` | U8 许可点数：`ok`、`near`（将满）、`full`（已满）、`unknown`（读不到或未采到） |
| `license_detail` | 按子系统两位码给出点数，如 `{"SA":{"used":3,"limit":10,"full_24h":0}}`：`used` 已用、`limit` 总数、`full_24h` 近 24 小时出现「已满」的次数 |
| `license_source` | 点数来源：`leases` 或 `tasklog`，见下「许可点数来源」 |
| `license_packs` | 只在 `leases` 时有内容（`tasklog` 时为 `{}`），见下 |
| `write_policy` | 写入策略状态，见下「写入策略状态」 |
| `read_only_accounts` | 桥的只读账套，这些账套的写路由一律 403 `account_read_only` |
| `read_only_exceptions` | 桥的只读例外（`readOnlyExceptions`）的非机密摘要，命中的写入可通过只读限制，见 [只读账套](../../guide/writes.md#read-only)。未配置时省略 |
| `replicated_writes` | 默认关闭的写入的总开关（桥的 `enableReplicatedWrites`，缺省 `false`），见 [写入](../../guide/writes.md#enable-writes) |
| `wedged_logins` | 「登录状态不是 0」自愈状态，见下；不含操作员 |
| `compat`、`compat_changes`、`compat_checked_at` | U8 兼容性自检摘要，见下和 [兼容性自检](compat.md) |
| `api_write_policy` | 仅 API。配了 `U8CO_WRITE_POLICY_FILE` 时本服务的策略状态，形状同 `write_policy` |
| `api_caller_keys` | 仅 API。配了 `U8CO_KEYS_FILE` 时为 `ok`，或 `degraded`（文件的新内容无效，仍用上一份） |
| `api_read_only_accounts` | 仅 API。配了 `U8CO_READONLY_ACCOUNTS` 时的只读账套 |
| `api_read_only_exceptions` | 仅 API。配了 `U8CO_READONLY_EXCEPTIONS` 时的只读例外摘要，字段同 `read_only_exceptions`（`callers` 是信任项 `name`） |
| `stats` | 仅 API。调用统计写入状态，见 [调用统计](stats.md#writer) |
| `routes` | 仅 API，配了按账套分流的桥（`U8CO_BRIDGE_ROUTES_FILE`）时才有，见下 |

#### 许可点数来源 {#license-source}

| `license_source` | 含义 |
| --- | --- |
| `leases` | 加密服务器上实时的点数租约，按产品包计数，与 U8「许可管理」一致。`license_detail` 里某子系统的数字是它所在产品包的数（U8 报「加密点数已饱和」即该包已满），独立模块给自身的数 |
| `tasklog` | 读不到租约时使用。`used` 是登记的工作站数（偏少，只是下限），`limit` 是 U8 许可总数或配置的 `licenseLimits` |

- `license_packs` 形如 `{"XX":{"used":3,"limit":10,"modules":["PU","SA","ST"]}}`：包码、占点的租约数、总数（桥不知道时省略）和包内模块，最多 32 个包、每包 16 个模块。
- `license`、`license_detail` 仅统计桥自身会登录的子系统（桥未使用的包满了不影响 `license`），`license_packs` 列出全部产品包。
- `leases` 时 `near`、`full` 按包的数字算，已用 ≥ 总数也算 `full`。只有数字和子系统码，不含授权方信息。

#### 写入策略状态 {#write-policy-state}

字段含义见 [写入](../../guide/writes.md#policy)。不影响健康检查的状态码。

- 没配策略文件时为 `{"state":"off"}`。
- 配了时为 `{"state","version","loaded_at","freeze":{"global","accounts"},"window_open"}`。
- `state`：`ok`；`invalid`（新内容无效，仍按上一份有效策略判定）；`missing`（没有可用策略，写入全拒）。
- `version`、`loaded_at`（UTC）是当前有效策略的，没有时为 null；`window_open` 是此刻能否写入（已计入 `denyDates`）。
- 策略里有跨月检查时另有 `same_month`：`{"hash","rules"}`。`hash` 是 `sameMonth` 段规范 JSON（键排序、无空白）的 SHA-256 十六进制，桥与 API 对同一份文件相同；`rules` 是各行 `{acc,type,op,mode}`。

#### 只读例外、卡住状态、兼容性摘要

- `read_only_exceptions` 每项：账套、`operators` 或 `callers`，以及 `open`（操作编号列表）；按类型写的项列 `type`、`op`，另有 `archives` 或 `voucher`。
- 命中只读例外的写入，审计字段 `read_only_exception` 为 `true`，`read_only_match` 记 `operator` 或 `caller`。
- `wedged_logins`：`active` 有操作员此刻判为阻塞；`count_24h` 近 24 小时判为阻塞的次数；`last_at` 最近一次（UTC）；`recycles_24h` 换写线程次数；`restarts_24h` 因此请求重启进程的次数。
- `compat` 为 `pending`、`ok`、`drift`、`no_baseline`、`unknown`；`compat_changes` 是与基线不同的条目总数；`compat_checked_at` 是最近一次各节都成功的服务器侧探测的时间（UTC），没有时为 `null`。只是告警，不影响状态码，不含账套信息。

#### 分流桥 {#routed-bridges}

- `routes` 每个分流桥一项：`route`（`routes[序号]`）、`accounts`、`ok`、`bridge`（`ok`、`refused`、`unhealthy`、`unreachable`）。
- 可用时带 `version`、`simulated`、`write_policy`、`replicated_writes`、`wedged_logins`、`compat`、`compat_changes`、`compat_checked_at`，不可用时带错误码 `error`。
- 顶层字段只描述缺省桥，某个分流桥不通不影响整体状态码。
- 分流桥并行探测，每个读取超时 8 秒，合计最多等 10 秒，超时记 `ok: false`、`error: "unavailable"`、`bridge: "unreachable"`。

### 桥直连另有的字段 {#bridge-fields}

| 字段 | 说明 |
| --- | --- |
| `release` | 产品版本号（仓库根的 `VERSION`，构建时写入程序）。不是发布流水线构建的带[后缀](../../development.md#version)，如 `1.2.3+local`。构建时没有 `VERSION` 的省略 |
| `auth` | 只在请求带签名头时有：桥是否接受这个来源的签名请求。不说明原因，见 [架构](../../architecture.md) 第 3 节 |
| `workers`、`read_workers` | 写、读线程数 |
| `queued`、`read_queued` | 写、读队列里的任务数 |
| `running` | 正在执行的任务数 |
| `pinning` | 是否将需要登录的任务按操作员固定写线程 |
| `worker_queued` | 按写线程序号列出排给各线程的任务数 |
| `signatures` | COM 签名自检摘要：`pending`、`ok`、`mismatch:<n>`、`unknown`，细节见 [`meta`](meta.md) 的 `features.signatures` 和 [签名自检](../../manual-install.md#签名自检) |

## 登录检查 {#login-check}

校验操作员能否登录 U8。

```op
POST login-check
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…"}
```

```json 响应
{"ok": true, "operator": "op001", "operator_name": "示例操作员"}
```

- `operator_name` 是 U8 的操作员姓名。
- 口令随请求提交，不保存。登录会在 U8 里留下登录记录，占一个许可点数。
- 登录失败是 422 `login_failed`，`message` 是 U8 的原文，见 [错误码](../../guide/errors.md)。
- 登录子系统用 `SA`。
- 客户端命令：`health`、`login-check`。

## 存活检查 {#healthz}

`GET /healthz`（仅 API）：不需要令牌，请求本身不访问桥。用于容器、负载均衡的存活检查，以及监控对桥的可达性告警（`bridge` 不是 `ok`）。

```json 响应
{"ok": true, "version": "0.2.0", "configured": true, "bridge": "ok", "bridge_checked_at": "2026-01-01T00:00:00Z"}
```

| 字段 | 说明 |
| --- | --- |
| `version` | 本服务的产品版本号，与 OpenAPI 的 `info.version` 相同 |
| `configured` | CO 已启用，且桥地址和密钥都已配置 |
| `bridge_routes` | 配了按账套分流的桥时才有，分流桥的个数 |
| `bridge`、`bridge_checked_at` | 已配置时才有：与缺省桥的连接状态和最近一次探测时间（UTC），取值见下 |
| `caller_keys` | 配了 `U8CO_KEYS_FILE` 时才有：`ok`，或 `degraded`（文件的新内容无效，仍用上一份，应尽快修复） |
| `oidc_trust` | 有信任配置文件或 `U8CO_OIDC_*` 时才有：`ok`，或 `degraded`（信任配置文件的新内容无效，仍用上一份，应尽快修复） |
| `tls_cert`、`tls_cert_expires_at` | HTTPS 证书 30 天内到期时才有：`expiring` 或 `expired`，到期时间（UTC） |
| `stats` | 启用了调用统计时才有：`ok`、`degraded`，见 [调用统计](stats.md#writer) |

连接状态由后台线程每 30 秒探测一次（带签名的 `GET /u8co/v1/health`，超时 3 秒），改变时服务日志记一行，写明处理办法：

| `bridge` | 含义 |
| --- | --- |
| `pending` | 第一次探测未完成，`bridge_checked_at` 为 `null` |
| `ok` | 桥回 200 并接受签名；旧版桥不报告签名检查的结果，回 200 即为 `ok` |
| `refused` | 桥回 200 但拒绝签名：本机地址不在桥的 `allowedClients`、共享密钥不一致，或时间相差超过 120 秒 |
| `unhealthy` | 桥返回 503，自行报告不健康 |
| `unreachable` | 其他状态、无法连接、超时，或应答不完整 |

- 不论桥状态如何，本端点都回 HTTP 200，不列账套号。
- 分流桥不探测，见 `/v1/co/health` 的 `routes`。
- 不含兼容性自检摘要，那在已认证的 `/v1/co/health` 里。
- `/docs`、`/redoc`、`/openapi.json` 均为 404；OpenAPI 文档在 `GET /v1/openapi.json`，见 [请求约定](../../guide/conventions.md#openapi)。

<details markdown="1"><summary>U8 实现</summary>

**API 对桥返回值的校验。** API 转出 `/v1/co/health` 时只收合法形状，其余丢掉：

- `license` 只收 `ok`、`near`、`full`、`unknown`。
- `license_detail` 只收两位大写字母的子系统码和三个非负整数。
- `license_source` 只收 `leases`、`tasklog`。
- `license_packs` 的包码和模块码只收两位大写字母或数字；`used`、`limit` 须为非负整数、`modules` 须为列表；最多 32 个包、每包 16 个子系统。
- `write_policy`、`wedged_logins` 格式无效时整项丢弃。
- `compat` 只收 `pending`、`ok`、`drift`、`no_baseline`、`unknown`；`compat_changes` 须为非负整数。

**`pinning` 与 `worker_queued`**

- `worker_queued` 不含不带操作员和已过期、已放弃的任务。
- 命中登录缓存但已失效的读转到写线程时，可能返回 429 `busy` 或 503 `stopping`。


</details>

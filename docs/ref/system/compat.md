---
title: 兼容性自检
summary: 将桥所在的 U8 环境与已接受的基线比较，列出每一项差异。
---

U8 被服务商打补丁或升级后，桥所在的 U8 可能与上次验收时不同。桥将当前环境与已接受的基线比较，两条路由给出每一项差异。

- **只告警，不拦任何读写。**
- 基线由运维在桥上用命令 `--compat-accept` 接受，步骤见 [配置参考](../../configuration.md)「兼容性自检」。每个部署各建自身的基线。
- 只比较 U8 的状态：接受基线后才开始监控的条目（升级桥后新增的监控项、新年度库、新账套）第一次见到时自动记录，不算差异，之后照记录比较。没有可比的基线时不自动记录。
- 比较的范围：COM 签名、组件与程序集文件、EAI 报文文件、已装补丁、账套库结构。

| 路由 | 登录 | 权限 | 作用 |
| --- | --- | --- | --- |
| `compat/status` | 不登录 | 读 | 返回最近一次自检结果，不触发探测 |
| `compat/check` | 登录一次 | 读；操作员须是该账套的账套主管，否则 403 `no_permission` | 立即做一次自检，含这次登录的账套库的结构探测 |

## 响应 {#response}

两条路由的响应相同，成功 200，值为 `null` 的键保留；账套库部分的范围见[账套授权](#authorization)。

| 字段 | 说明 |
| --- | --- |
| `summary` | `pending`（服务器侧探测尚未完成）、`drift`（任一范围或账套库与基线或自动记录不同，或 COM 签名自检不通过）、`unknown`（服务器侧探测失败，或自检的文件无法读写；只有账套库探测失败时不算）、`no_baseline`（尚无可比的基线）、`ok`。按这个顺序取第一个成立的 |
| `checked_at` | 最近一次各节都成功的服务器侧探测的时间（UTC）；尚无时为 `null` |
| `baseline` | `{"accepted_at","note"}`；没有基线，或基线的格式与这一版桥不同时为 `null` |
| `sections` | 服务器侧各范围，见下；`compatPatchVendors` 为 `[]` 时没有 `patches` |
| `databases` | 已探测过的账套库，每项 `key`（`UFDATA_<账套>_<年度>`、`UFSystem`）、`acc`、`year`、`checked_at`、`status`、`objects`（探测到的表、视图、存储过程、函数个数）、`changes`、`error` |
| `changes` | 差异明细，见下 |
| `recorded` | 接受基线之后自动记录的条目数，重新接受基线后归零 |
| `inventory` | 只在 `detail: true` 时给：`{范围: {键: 当前值}}`；账套库的键是 `<对象>`、`<对象>.<列>`、`<对象>(params)`、`<对象>#body`、`<对象>#deps`、`<对象>#trigger.<触发器>`，对象名含 `.`、`(`、`#`、`[` 的写成 `[名字]`（其中的 `]` 写两个），`changes` 的 `key` 同样；探测失败（如库登录没有 VIEW DEFINITION 权限）或未执行的范围值为 `null` |
| `inventory_truncated` | 只在 `detail: true` 且响应超过 8 MiB、省略了清单时给，值为 `true`，见下 |

`sections` 每项含 `name`、`status`、`items`（当前条数）、`changes`（与基线不同的条数）、`error`（探测失败的原因、自检的文件读写不了的原因，或基线不能比较的原因；没有为 `null`）。账套库的 `checked_at` 是最近一次成功探测的时间，从未成功为 `null`；`error` 含义相同。各范围：

| `name` | 内容 |
| --- | --- |
| `signatures` | COM 签名自检：不匹配或缺失的行总是差异，不看基线 |
| `components` | 桥用到的 COM 组件所在文件的版本、大小、SHA-256（修改时间只供查看，不比较） |
| `assemblies` | 桥加载的 .NET 程序集和原生 DLL，同样的指纹 |
| `eai` | 桥读取的 EAI 报文文件 |
| `patches` | Windows 已装程序的名称、发行者、版本、安装日期，键是 `<64 或 32>\|<注册表子键>`。清单和 `items` 含全部程序，只有匹配桥配置 `compatPatchVendors` 的才比较 |

`changes`：

- 按范围、键排序，最多 200 条：`scope`（范围名，账套库为 `db:<库名>`）、`key`、`change`（`added`、`removed`、`changed`）、`before`、`after`。
- 被监控的视图、过程、函数所依赖的对象变了、消失了，列在 `<对象>#deps` 上；`before`、`after` 只含有差异的对象，如 `{"dbo.view_b": "<定义的摘要>"}`。
- 值为 `not compared` 的定义由 U8 在正常使用中改写，不比较；以后不再是这样的，第一次读到时自动记录，之后照它比较。
- `changes_truncated` 为 `true` 表示桥存在更多变更。它是桥的服务器范围标志，与调用方看得到几条无关（收窄后看到的条数可以少于 200）。

清单超限：响应超过 8 MiB（UTF-8）时先省略所有账套库的清单；仍超时服务器范围的清单也省略，`inventory` 为 `{}`；省略清单后仍超限返回 500 `internal`。

范围和账套库的 `status`：

| 值 | 含义 |
| --- | --- |
| `ok` | 与基线一致，基线之后自动记录的部分也没有变化 |
| `drift` | 有差异。最近一次探测失败时按最近一次成功的结果判断，已有的差异不会因此消失 |
| `new` | 已接受的基线里没有这个范围或账套库，也没有与自动记录不同的地方；不使 `summary` 变 `drift`。没有可比的基线时，COM 签名不匹配或缺失仍是 `drift`，探测失败仍是 `unknown`，其余均为 `new`，且不自动记录（`recorded` 为 0） |
| `unknown` | 探测失败或尚未执行，且最近一次成功的结果没有差异 |

基线和当前均监控、当前缺失的条目为 `removed`；桥不再监控的条目不列。名字不区分大小写。响应不含连接串和口令。

## 监控范围 {#coverage}

桥依赖的内容都在清单里，新增依赖而没有登记时仓库的测试（`scripts/tests`）失败：

- 库对象：桥的 SQL 和登记表引用的表、视图、存储过程、函数；项目大类表、扩展自定义项表按名字模式监控。
- COM：桥创建的组件和按名字调用的成员（系统组件和组件返回的子对象除外），以及 EAI 分发表转给的组件。
- `assemblies`：除桥加载的 .NET 程序集和原生 DLL 外，含 U8 应用服务（`U8FAGHttpPool`）、生产制造服务（`U8MPool`）的程序文件和它们自身的程序集。
- `eai`：档案的字段表（`EAI\XML\RsXml`）、分发表与目录（`EAI\XML\Operation`）、桥用到的根标签的导入样式表（`EAI\XML\StyleSheet`）。

## 账套授权 {#authorization}

桥的自检是服务器范围的：`sections`、`checked_at`、`baseline` 任何有读权限的调用方均可查看。账套库的信息按调用方可用的账套（`U8CO_ACCOUNTS` 与令牌的账套声明的交集，与其他路由判定 `acc` 的是同一个集合）收窄。

- `databases`、`scope` 为 `db:<库名>` 的 `changes`、`inventory` 里 `db:<库名>` 的清单，只留 `acc` 在这个集合里的库。每个普通库必须有明确的 `acc` 且在这个集合里，缺 `acc` 的不给。
- `UFSystem`（键不分大小写）是服务器范围的系统库，只给至少被授权一个账套的调用方。桥附在它上面的 `acc`、`year`（最近一次探测它的登录）在响应里一律为 `null`。
- 没有任何可用账套的调用方看不到任何账套库。
- `compat/check` 只含检查的这个账套的库和 `UFSystem`。
- `summary` 只按调用方看得到的内容给：桥的 `drift` 全部来自看不到的账套库时，按服务器范围的结果给 `unknown`、`no_baseline` 或 `ok`。
- `recorded`、`changes_truncated` 仍是桥的服务器范围的值，与调用方看得到几条无关。

## 状态 {#status}

读取桥最近一次兼容性自检的结果，不登录 U8。

```op
POST compat/status
```

<!-- params -->

```json 请求
{"detail": false}
```

```json 响应
{"ok": true, "summary": "drift", "checked_at": "2026-01-01T00:00:00Z",
 "baseline": {"accepted_at": "2025-12-01T00:00:00Z", "note": "验收基线"},
 "sections": [{"name": "signatures", "status": "ok", "items": 40, "changes": 0, "error": null},
              {"name": "components", "status": "drift", "items": 25, "changes": 1, "error": null}],
 "databases": [{"key": "UFDATA_801_2026", "acc": "801", "year": 2026, "checked_at": "2026-01-01T00:00:00Z",
                "status": "ok", "objects": 1200, "changes": 0, "error": null}],
 "changes": [{"scope": "components", "key": "Demo.Component", "change": "changed",
              "before": {"file_version": "18.0.1"}, "after": {"file_version": "18.0.2"}}],
 "changes_truncated": false, "recorded": 0}
```

- 同 `meta`：要签名，**不带** `acc`、`year`、`operator`、`password`（带了 400）。请求体是 `{}` 或 `{"detail": true}`（必须是 JSON 布尔）。
- 不登录 U8，不占许可点数。任何有读权限的调用方均可调用，信任项的 `operators` 限制不适用。
- API 配了按账套分流的桥（`U8CO_BRIDGE_ROUTES_FILE`）时只查缺省桥，分流桥各自的摘要看 [`/v1/co/health` 的 `routes`](health.md#health-fields)。
- 服务器侧探测在桥启动时和每隔 `compatIntervalMinutes` 分钟各执行一次；账套库结构在每个账套库当日第一次业务登录时一并探测。
- 桥不可达 503 `unavailable`（传输中断也按它处理，只读可直接重试）；桥版本没有这条路由时 404。

## 检查 {#check}

立即做一次自检，含本账套库的结构探测。

```op
POST compat/check
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…"}
```

响应同[状态](#status)。

- 请求体同其他读路由：公共字段，其余字段 400。与其他读路由一样登录一次，占一个许可点数。
- 操作员须是该账套的账套主管，否则 403 `no_permission`。
- 只读账套（`U8CO_READONLY_ACCOUNTS`）也能调用；不带 `dry_run`，也不收 `Idempotency-Key`（带了 400）。
- 探测预算 60 秒，超过 503 `busy_timeout`，可稍后重试。登录失败 422 `login_failed`。

## 其他出口 {#outlets}

- 自检摘要 `compat`、`compat_changes`、`compat_checked_at` 在桥的健康检查和 API 已认证的 `/v1/co/health` 里，见 [健康检查](health.md#health-fields)。
- 无需令牌的 `/healthz` 不含摘要，只带缺省桥的可达性 `bridge`、`bridge_checked_at`。
- 命令行：`compat status [--detail]`（不读口令）、`compat check --acc … --year … --operator … --date …`。
- Python 客户端：`compat_status(detail=False)`、`compat_check(call)`。
- MCP 的 `u8_read` 读路由 `compat/status`（不登录，body 只收 `detail`）和 `compat/check`。
- 自动回归用例 `compat`，见 [测试](../../testing.md)。

<details markdown="1"><summary>U8 实现</summary>

- 结构探测只读系统目录：桥引用的对象的列（类型、长度、可空）、触发器，视图、存储过程和函数的参数与定义指纹，以及它们逐层依赖的视图、过程、函数的定义指纹。每个账套库每天在第一次业务登录时探测一次，`compat/check` 立即探测。探测失败的常见原因是库登录没有 VIEW DEFINITION 权限。
- `eai` 范围读取的 EAI 报文文件在 U8 安装目录的 `EAI\XML\RsXml`。
- `signatures` 范围是 COM 签名自检（`--check-signatures`）。

</details>

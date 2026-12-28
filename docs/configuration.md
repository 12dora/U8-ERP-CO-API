# 配置参考

所有站点相关的值都来自配置，代码里没有内置的服务器地址、账套或来源 IP。缺省值偏安全：

- 白名单为空即拒绝全部，没有缺省的桥地址。
- 密钥和口令只从文件或环境变量读取，不接受命令行参数。

本文是配置项的权威说明。各写入的风险分级见 [已知限制](limitations.md)「写入分级」。

| 节 | 内容 |
| --- | --- |
| 1 | 桥的 `config.json`、密钥、命令行、安装脚本 |
| 2 | API 服务的环境变量与站点文件 |
| 3 | 写入控制与账套开放 |
| 4 | Python 客户端 |
| 5 | 本地 MCP 服务 |
| 6 | 事件服务的环境变量 |

## 1. 桥（Windows）

### 运行目录

桥的程序、配置、密钥和日志都在一个运行目录下（下文写作 `<root>`）：

| 文件 | 内容 |
| --- | --- |
| `<root>\bin\u8co-bridge.exe`、`u8co-bridge.exe.config` | 程序和 CLR 配置 |
| `<root>\config.json` | 桥的配置（下节） |
| `<root>\secret.hex` | 共享密钥，一行 64 位小写十六进制 |
| `<root>\sql.json` | 可选，专用 SQL 登录 |
| `<root>\logs\u8co-yyyyMMdd.log` | 审计日志（缺省位置）。超过 `auditLogRetentionDays` 的按日文件（`.log` 与 `.log.gz`）会清理 |
| `<root>\logs\write-quota.json` | 写入策略的日限额计数（配置了写入策略和审计目录时） |
| `<root>\compat\baseline.json`、`state.json` | 兼容性自检已接受的基线；最近一次清单和基线之后自动记录的部分（见下文「兼容性自检」） |
| `<root>\unhandled.log` | 未处理异常和程序集解析诊断 |
| `<root>\startup-error.txt` | 启动失败的原因 |

`<root>` 缺省为 `%ProgramData%\U8Co\u8co`，由服务的命令行参数 `--root` 指定（安装脚本的 `-Root`）。要求：

- 带盘符的绝对路径，至少在盘符下两级，不含引号。
- `<root>` 的 ACL 只给 SYSTEM 和 Administrators。
- `<root>` 的每一级上级都不能是重解析点。
- 每一级上级的所有者必须是 SYSTEM、Administrators 或 TrustedInstaller。
- 除这三者和 CREATOR OWNER 外，没有账户能删除、改名、改权限或改所有者（允许新建）。
- `secret.hex`、`sql.json` 被授予其他 SID 读取、更改权限或取得所有权时，服务拒绝启动。

上级目录不满足要求时安装脚本停止、服务拒绝启动，处理方法见 [用脚本安装](manual-install.md#安装)。

### config.json

- 只在服务启动时读取，修改后须重启服务（`writePolicyFile` 指向的策略文件除外，见第 3 节）。
- 未知键（值为空对象 `{}` 也算）、类型不正确或超出范围的值均导致启动失败。缺少的键按缺省处理。
- 升级时先升级桥二进制，再写入新键；回滚到不支持某个键的版本前先删除它。
- 示例见 `co/bridge/config.example.json`。
- `--check-config` 打印账套名单、写入开关和各功能的实际取值，并列出警告。

**站点与白名单**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `listenPrefix` | 是 | 安装脚本写 `http://+:18089/u8co/` | HttpListener 前缀，见下文「监听前缀」 |
| `u8Server` | 是 | 无 | 传给 U8 登录的应用服务器：U8 中登记的服务器计算机名或 IP。1 到 255 个字符，不含空白、控制字符、引号和 `;<>&\|` |
| `allowedAccounts` | 否 | `[]` | 允许登录的账套号（三位数字）。为空时拒绝所有账套：请求在登录 U8 之前返回 403 `account_not_allowed` |
| `allowedClients` | 否 | `[]` | 允许调用的来源 IP。逐字比较，只写单个地址的规范写法，不支持网段和主机名。为空时拒绝所有来源 |
| `auditLog` | 否 | `<root>\logs` | 审计目录，必须位于 `<root>` 之下。安装脚本不写这个键 |
| `auditLogRetentionDays` | 否 | 30 | 审计日志保留天数，0 到 3650；0 表示不清理。见下文「审计日志保留与压缩」 |
| `auditLogCompressAfterDays` | 否 | 0 | 审计日志压缩天数，0 到 3650；0 表示不压缩。见下文「审计日志保留与压缩」 |
| `u8Home` | 否 | `C:\U8SOFT` | U8 安装目录，见下文「U8 安装目录」 |

`listenPrefix`（监听前缀）的写法为 `http://<主机>:<端口>/u8co/`：

- 只支持 `http`；路径固定为 `/u8co/`。
- 主机可以是 `+`、`*`、主机名、IPv4 或 `[IPv6]`。
- 端口必须写明（1 到 65535）。

`u8Home`（U8 安装目录）：

- 缺省是 U8 安装程序的缺省目录，按实际安装目录填写。
- 桥只从这里读取 .NET 程序集和 EAI 字段对照表（`EAI\XML\RsXml`），从不写入。
- 必须是带盘符的绝对路径，不能是盘符根，不能与 `<root>` 相同或互相包含。

**写入分级、只读与权限评估**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `enableReplicatedWrites` | 否 | `false` | 第二级写入的总开关，只能写 `true` / `false`。见下文「第二级写入开关」 |
| `allowMixedReturnInvoices` | 否 | `false` | 是否允许混合退货的销售发票，只能写 `true` / `false`。见下文「混合退货发票」 |
| `testAccounts` | 否 | `[]` | 测试账套（三位数字）。第二级写入只对这些账套开放，**不要放正式账套**。见下文「第二级写入开关」 |
| `readOnlyAccounts` | 否 | `[]` | 只读账套（三位数字）：拒绝一切写入，只读例外除外。健康检查、`meta` 列出 `read_only_accounts`。见第 3 节「只读账套」 |
| `readOnlyExceptions` | 否 | `[]` | 只读账套的例外写入，账套须同时在 `readOnlyAccounts` 里；修改后须重启桥。健康检查、`meta` 列出 `read_only_exceptions`。见第 3 节「只读例外」 |
| `permEvaluateOperators` | 否 | `[]` | 允许调用 `perm/evaluate` 的 U8 操作员编码。见下文「权限评估与自检」 |
| `permCheckOperations` | 否 | `false` | 是否开放 `perm/check_operations`，只能写 `true` / `false`。见下文「权限评估与自检」 |
| `writePermission` | 否 | `off` | 写入前检查操作员的 U8 功能权限：`off` 不检查、`log` 只记录、`enforce` 缺权限时拒绝。安装脚本新建的 `config.json` 写 `enforce`。见下文「写入前的功能权限检查」 |
| `taxInvoiceNoFields` | 否 | `{}` | 各账套的数电 / 金税发票号列。见下文「销售发票数电号列」 |
| `parity` | 否 | `{}`（全部 `enforce`） | 销售单据写后一致性校验的按账套设置。见下文「写后一致性校验」 |
| `parityProfile` | 否 | `{}`（关闭） | 按账套配置的单据画像目录。见下文「单据画像」 |
| `writePolicyFile` | 否 | 无 | 写入策略文件路径。见下文「写入策略文件键」和第 3 节「写入策略」 |

**线程、队列与超时**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `staWorkers` | 否 | 4 | 写线程数，1 到 8 |
| `readWorkers` | 否 | 4 | 读线程数，1 到 16 |
| `queueCap` | 否 | 32 | 写队列、读队列各自的上限，1 到 256 |
| `authCacheSeconds` | 否 | 600 | 登录缓存有效秒数，0 到 3600，0 关闭 |
| `permCacheSeconds` | 否 | 60 | 权限快照缓存有效秒数，0 到 3600，改后须重启桥。当前值见健康检查 `perm_cache_s`。0 表示不缓存：每个读请求均重新读取操作员权限，用于测试中修改 U8 权限后须立即生效的场合 |
| `iaCommandSeconds` | 否 | 900 | 长时操作的请求级时间预算（秒），300 到 7200，从任务开始执行时起算。见下文「长时操作」 |
| `maxLines` | 否 | 500 | 单据表体行数上限，1 到 2000。见下文「单据行数上限」 |
| `composeMaxSteps` | 否 | 10 | 组合写入（`transactions`）单次请求的最多步骤数，1 到 20；超出返回 400 |
| `composeMaxMs` | 否 | 20000 | 组合写入步骤间检查的总耗时上限（毫秒），1000 到 30000；超出即回滚并返回 503 `compose_time_cap` |
| `composeSelfBlockMs` | 否 | 3000 | 组合写入自阻塞看门狗的等待阈值（毫秒），1000 到 20000。见下文「组合写入自阻塞」 |
| `u8AppServiceUrl` | 否 | `http://localhost:11525/u8api/fag/` | 本机 U8 应用服务地址。见下文「本机 U8 应用服务」 |
| `u8AppServiceSeconds` | 否 | 60 | 单次调用本机 U8 应用服务的超时（秒），10 到 60 |
| `glStateViaService` | 否 | `true` | 总账凭证状态操作是否经本机 U8 应用服务。见下文「本机 U8 应用服务」 |
| `glSaveViaService` | 否 | `true` | 已停用，填写后不生效（保留读取以兼容既有配置；所有凭证均经本机 U8 应用服务保存） |
| `glCloseViaService` | 否 | `true` | 总账月末结账、取消结账是否经本机 U8 应用服务 |
| `serializeWrites` | 否 | `true` | 写闸门：`true`、`false` 或 `"account"`。见下文「写闸门」 |
| `templateCache` | 否 | `true` | 空白模板缓存开关，只能写 `true` / `false`。见下文「空白模板缓存」 |
| `mobilePush` | 否 | `false` | 经本服务审批时是否推送 U8 移动审批（友空间），只能写 `true` / `false`。见下文「移动审批推送」 |

`composeMaxSteps`、`composeMaxMs`、`composeSelfBlockMs` 的当前值见 `meta` 的 `features.compose`（`max_steps`、`max_ms`、`self_block_ms`）。

**登录复用**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `loginReuse` | 否 | `false` | 登录复用，只能写 `true` / `false`。见下文「登录复用」 |
| `loginReuseOffHours` | 否 | 无 | 登录复用的停用时段，例如 `{"days": "1-6", "start": "08:00", "end": "20:00"}`。见下文「登录复用」 |
| `wedgedLoginRecycle` | 否 | 2 | 「登录状态不是 0」自愈：同一操作员连续几次判为卡住后换掉它固定的写线程，0 到 10，0 关闭。见下文「登录状态不是 0 自愈」 |
| `wedgedLoginRestart` | 否 | 不写：以服务运行且服务的失败动作开头至少两条为重启（或全部为重启）时 `true` | 换线程后仍卡住时是否重启进程，只能写 `true` / `false`。控制台模式一律不重启。见下文「登录状态不是 0 自愈」 |

**许可点数与审批流孤儿任务**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `licenseRetries` | 否 | 2 | 「加密点数已饱和」或登录状态不是 0 时的登录重试次数，0 到 5，0 不重试。见下文「许可点数」 |
| `licenseSampleMinutes` | 否 | 5 | 许可采样间隔（分钟），0 到 60，0 关闭采样。采样不为此登录 U8 |
| `licenseLimits` | 否 | 无 | 读不到 U8 许可总数时的备用总数。键是两位大写字母的子系统号，值 1 到 9999，如 `{"SA":99,"PU":99}` |
| `licenseWarnFree` | 否 | 1 | 某子系统登记的工作站数 ≥ 总数减此数时视为「接近用满」（`near`），0 到 50 |
| `licenseServer` | 否 | 空 | 加密服务器（许可服务器）的计算机名或 IP。见下文「许可点数」 |
| `licenseLeases` | 否 | 见说明 | 是否读取加密服务器的点数使用情况，只能写 `true` / `false`。编译含读取实现时缺省 `true`，否则 `false`。见下文「许可点数」 |
| `cleanOrphanTasks` | 否 | `false` | 审批流操作后清理 U8 质量管理终审在本机留下的孤儿任务行，只能写 `true` / `false`。见下文「审批流孤儿任务」 |

**幂等台账**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `idemLedger` | 否 | `U8CoLedger` | 幂等台账的库名，与账套库在同一个 SQL Server 实例上。字母开头，只含字母、数字、下划线，至多 64 个字符；空串关闭台账。见下文「幂等台账」 |
| `idemLedgerKeepDays` | 否 | 180 | 台账行保留天数，90 到 3650 |

最小示例（地址使用文档保留段；`999` 是 U8 的演示账套号，请替换为测试账套）：

```json
{
  "listenPrefix": "http://+:18089/u8co/",
  "u8Server": "198.51.100.10",
  "allowedAccounts": ["999"],
  "allowedClients": ["192.0.2.20"]
}
```

白名单为空或 `u8Home` 不存在时服务仍能启动，但 `--check-config` 和启动时给出警告。

#### 审计日志保留与压缩

两项都只处理 `auditLog` 目录顶层的普通文件，审计目录或其上级是重解析点时不处理。今天及以后日期的文件不删、不压。

- 执行时机：服务启动 60 秒后一次，之后每 6 小时一次；同一轮先压缩，再按保留天数删除。
- 保留（`auditLogRetentionDays`）：清理超过天数的 `u8co-yyyyMMdd.log` 和 `u8co-yyyyMMdd.log.gz`（文件名不区分大小写）。
- 压缩（`auditLogCompressAfterDays`）：将早于 N 天的 `u8co-yyyyMMdd.log` 压缩为同名 `.log.gz`（gzip）。
- 解压后长度和 SHA-256 与原文件一致才替换原文件。
- 同一天已有 `.log.gz` 且内容不同时两份都保留，记 `audit_log_compress_conflict`。
- 回滚到不支持 `auditLogCompressAfterDays` 的版本后，`.log.gz` 不会被清理，须手工处理。

#### 第二级写入开关

第二级写入是复现 U8 界面 SQL 的写入，清单见 [已知限制](limitations.md)「写入分级」。开放条件和例外见第 3 节「第二级写入」。

- `enableReplicatedWrites` 为 `false` 时，第二级写入（含预演）返回 403 `feature_disabled`，账套在 `testAccounts` 里也一样。
- 只读账套的 `open` 逐个写明的操作除外。
- 为 `true` 时只对 `testAccounts` 里的账套开放，其他账套返回 403 `test_account_only`。
- 健康检查的 `replicated_writes`、`meta` 的 `features.replicated_writes` 报告开关值。
- `testAccounts` 中的账套还须在 `allowedAccounts` 里，否则 `--check-config` 和启动时给出警告。
- `testAccounts` 不为空而 `enableReplicatedWrites` 不是 `true` 时同样警告（第二级写入仍全部关闭）。

#### 混合退货发票

`allowMixedReturnInvoices` 控制两类发票：蓝字销售发票（`source_type=dispatch` 或省略）并入已开票退货单行；红字销售发票（`source_type=sale_return`）使用多来源 `sources`。

为 `false` 时下列请求返回 400 `bad_request`；纯蓝字发票与单来源红字发票不受影响：

- 退货单走发货单路径（「仅支持蓝字发货单」）。
- 蓝字路径负数量。
- 多来源 `sale_return`（「sources 只用于参照发货单生成销售发票」）。

- 须配合 API 环境变量 `U8CO_ALLOW_MIXED_RETURN_INVOICES=1` 一起开启。
- `meta` 的 `features.sale_invoice_mixed_return`、`features.sale_invoice_red_sources` 报告该值。
- 见 [销售发票](ref/sales/sale-invoice.md#generate)。

#### 权限评估与自检

`permEvaluateOperators`：允许调用 `perm/evaluate`（查询其他操作员的有效权限）的 U8 操作员。见 [权限快照与评估](ref/system/perm.md)。

- 每项 1 到 20 个字符，不含空白、单引号、分号，不区分大小写。
- 为空时一个都不放行，账套主管也不例外。
- 名单外的调用操作员在登录 U8 之前返回 403 `no_permission`。
- `perm/snapshot`（查询本人权限）不受影响。
- 建议只配置专门的系统后台身份，不需要时留空。

`permCheckOperations`：开放 `perm/check_operations`（[写入操作的权限自检](ref/system/perm.md#check-operations)）。

- 该接口不要操作员口令，会返回操作员的状态和所缺的功能权限。
- 为 `false` 时一律 403 `feature_disabled`。
- 使用命令 `perm-check` 或每日设置监视的 `perm_check` 前须打开。

#### 写入前的功能权限检查 {#write-permission}

U8 的功能权限多数由客户端窗体检查，销售、采购、应收应付、生产订单和多数档案的组件自己不检查。`writePermission` 让桥在登录之后、调用组件之前统一检查：

| 取值 | 行为 |
| --- | --- |
| `off` | 不检查，没有这个键时相同。桥自己带检查的接口照常检查 |
| `log` | 不拒绝。操作员缺的功能编码记入桥审计日志的 `perm_missing` |
| `enforce` | 缺权限时 403 `no_permission`，消息写明权限名称和编码。预演、组合写入同样检查；拒绝时不写幂等台账 |

- 只接受这三个值，其他值拒绝启动。修改后重启桥；也可以用 `set-access.ps1 -WritePermission` 或管理工具「账套与访问」页修改。
- 账套主管不受限。每次写入重新读取授权，在 U8 中改权限后立即生效。
- 所需权限与 [`perm/check_operations`](ref/system/perm.md#check-operations) 用同一份登记。没有登记依据的操作（该接口列在 `undeclared`）不拦。
- 专用发票与普通发票等按子类型分开授权的操作，有其中一种的完整权限即通过。

已有的系统启用前，先设为 `log` 运行一段时间（覆盖月末等不常做的操作），再列出缺权限的操作。在桥所在的服务器上以管理员身份运行，运行目录不同时改路径：

```powershell
Get-Content "$env:ProgramData\U8Co\u8co\logs\u8co-*.log" -Encoding UTF8 | Where-Object { $_ -match '"perm_missing"' } | ConvertFrom-Json | Group-Object acc, operator, route, type, action, { $_.perm_missing -join ',' } -NoElement | Sort-Object Count -Descending | Format-Table Count, Name -AutoSize -Wrap
```

- 每组依次为账套、操作员、路由、单据类型、动作、所缺的功能编码。一组里的 `|` 表示有其一即可；`unread` 表示没有读到授权。
- 在 U8 系统管理中补授权，或改用有权限的操作员。没有新的记录后改为 `enforce`。

#### 销售发票数电号列

数电 / 金税发票号存在哪一列因账套而异，由部署方在 `taxInvoiceNoFields` 中配置，不是 U8 固定列。

- 对象，键是三位账套号（须同时在 `allowedAccounts` 里），值是 `SaleBillVouch` 表头文本列名。
- 只认 `cDefine1`–`3`、`cDefine8`–`14`、`cTaxBillCode`（大小写不敏感，写入时用规范大小写）。
- 键不是三位数字、账套不在 `allowedAccounts`、值不是字符串或列名不在白名单时服务不启动。

有配置时，`vouchers/search`（`type` 为 `sale_invoice`）的行为：

- `code_like` 同时匹配 U8 单号（`cSBVCode`）和配置列（同一模式）。
- 操作员被拒绝查看该列时只匹配 U8 单号，行上 `tax_invoice_no` 为 `null`。
- 未配置或该账套没有键时，`code_like` 只匹配 U8 单号，列表 / 搜索行的 `tax_invoice_no` 为 `null`。
- 其他单据类型不受影响。

示例（账套号是占位）：

```json
{
  "allowedAccounts": ["801", "802"],
  "taxInvoiceNoFields": { "801": "cDefine14", "802": "cTaxBillCode" }
}
```

#### 写后一致性校验

桥在保存销售订单、发货单、退货单、销售发票后、提交事务前做一致性校验。依据是账套当前 U8 设置（收付款协议、银行档案、销售选项等）和来源单据。

`parity` 是对象，键是三位账套号（须在 `allowedAccounts` 里）或 `"*"`（全局缺省），值是 `{"mode": …, "skipRules": ["P01", …]}`。两键均可省，缺省 `enforce`、空数组。

| `mode` | 行为 |
| --- | --- |
| `enforce`（缺省） | 提交前不符即回滚，返回 409 `parity_violation`，`detail.violations` 逐条列出 |
| `warn` | 照常保存，违规项在响应的 `parity_warnings`（对象数组，不写入字符串数组 `warnings`） |
| `off` | 跳过写后校验 |

- 预演（`dry_run`）同样执行校验。
- 可跳过的规则号为 `P01`–`P05`、`P07`。
- 只读路由 `vouchers/parity` 不受此开关影响。
- 未知键、无效模式、未知规则号或账套不在白名单时服务不启动。
- 临时放宽某个账套后须重启桥生效。

示例（账套号是占位）：

```json
{
  "allowedAccounts": ["801", "802"],
  "parity": {
    "801": { "mode": "warn", "skipRules": ["P03"] },
    "802": { "mode": "off" }
  }
}
```

#### 单据画像

`parityProfile` 按账套指向存放画像文件的目录，不配置则功能关闭。

- 键是三位账套号（须在 `allowedAccounts` 里），值是位于 `<root>` 之下的目录（相对路径按 `<root>` 解析）。
- 目录内放置 `meta/parity_profile` 或客户端 `parity-profile build` 生成的 `dispatch_from_order.json`、`invoice_from_dispatch.json`。
- 启动时严格校验：目录不存在、没有画像文件、JSON 格式无效、列分类与 `counts` 算出的不一致时，服务启动失败。

每列分四类：

| 分类 | 条件（非双空样本） | 含义 |
| --- | --- | --- |
| `copy` | 样本 ≥ 30 且 `SAME ≥ 99%` | 手工照搬 |
| `own` | 样本 ≥ 30 且 `SAME ≤ 1%` | 手工几乎从不照搬 |
| `mixed` | 样本 ≥ 30 的其余列 | 照搬与不照搬都有 |
| `unknown` | 样本 < 30 | 样本不足 |

启用后参照生单（发货单 ← 订单、蓝字销售发票 ← 发货单）只跳过 `own` 列；`mixed` 列照搬且不告警。下列受保护的列永不跳过：

- 一致性规则 P01–P07 读写的列。
- 立账字段、本单位开户银行、销售出库关联、含税标志的处理读写的列。
- 表头的键与标识列。
- 按数量折算金额和表体校验依赖的数量、金额列。
- 自定义项族（`cdefine*`、`cbdefine*`、`chdefine*`）。

画像文件的 `skipped` 列出生效后停止照搬的列。确认画像时用 `parity-profile diff` 核对这些列及与旧画像的差别。

写入后和 `vouchers/parity` 核对画像，输出下列告警；画像告警从不阻断写入，也不影响一致性规则（P0x）的结果。

| 告警 | 含义 |
| --- | --- |
| `profile_copy` | `copy` 列与来源不同 |
| `profile_own` | 非保护的 `own` 列与来源相同 |
| `profile_new_column` | 视图中有画像未包含的新列 |
| `profile_error` | 画像检查本身出错（此时只输出它） |

- 写响应中的告警在 `parity_warnings`，`vouchers/parity` 中在 `items[].warnings`。
- 写入的画像检查在提交之后执行，不占用写事务；预演不做画像检查。

示例（账套号是占位）：

```json
{
  "allowedAccounts": ["801", "802"],
  "parityProfile": {
    "801": "profiles/801",
    "802": "profiles/802"
  }
}
```

#### 写入策略文件键

`writePolicyFile` 相对路径按 `<root>` 解析，必须位于 `<root>` 之下。文件格式和判定见第 3 节「写入策略」。

- 不配置时不启用写入策略。
- 配置后文件不存在或无效时，所有写入（含预演）返回 503 `write_policy_unavailable`，读路由不受影响。
- 策略文件改动不必重启（按内容哈希每 `reloadSeconds` 秒重读）；增加或修改这个键须重启。
- 健康检查多出 `write_policy`；`--check-config` 打印路径和状态。
- `license.maxConcurrentLogins` 小于 2，或开启 `loginReuse` 而该值不大于 `staWorkers` 时，`--check-config` 给出警告。

#### 单据行数上限

`maxLines` 是桥解析单据行数的硬上限。写入策略的 `defaults.maxLines` 是按账套 / 规则收紧的策略上限，两者不同。

- 销售、采购、库存、关闭、应收应付、BOM、质量、生产订单参照生单及预演明细，以及 `arap/voucher` 的 `income_accounts` / `line_digests` 都跟随 `maxLines`。
- `meta` 按类型报告实际生效的上限，`features.max_lines` 报告 `maxLines`。

下列类型受 U8 自身限制，保留固定上限：

| 对象 | 上限 |
| --- | --- |
| 采购手工结算 | U8 选项 `PU.iSettleLoadRowCount`（出厂 400，最多 2000） |
| 生产订单新增与修改 | 50 |
| 产成品入库、采购入库参照合并检验的检验单 | 每张检验单 20 |
| 检验单参照报检单 | 普通检验 1 行；来料、产品合并检验用 `source_ids`，每张 2–20 条不重复的报检单表体行 |
| 总账手工凭证分录 | 2–200 |
| 应收应付制单与处理制单的凭证分录 | 1000 |
| 多来源生单 `sources` 来源张数 | 1–200（合计行数随 `maxLines`） |

超过 200 行的单据：

- 桥的 HTTP 等待仍为 75 秒（小于 API 最低超时 80 秒）。
- 任务开始时要求的剩余时间按 (行数 − 200) × 30 ms 增加，上限 70 秒，保留 5 秒排队预算。
- 不能参与组合写入：`transactions` 返回 400 `not_composable`「超过 200 行的单据不能参与组合写入」。

API 的 `U8CO_MAX_LINES` 与桥 `maxLines` 不一致时，API 启动时记一条警告。Python 客户端不做通用行数拦截，由桥判定。

#### 组合写入自阻塞

组合写入的当前步骤可能在等一个被它自己的事务阻塞的会话。看门狗约每秒检查一次，同时满足下列条件才中止一个会话（每轮至多一个）：

- 当前步骤耗时超过 `composeSelfBlockMs`。
- 组合自身的 SQL 会话未运行任何请求，且空闲超过该阈值（正在执行 SQL 的慢步骤不会中止）。
- 本机本桥进程有会话被组合会话阻塞超过该阈值。

中止哪一个：

- 没有其他桥读写或后台 SQL 任务在运行时，中止被阻塞的会话。
- 有其他任务在运行时，只中止组合自身的会话（由 SQL Server 回滚）。
- 不会中止其他请求或别的机器上 U8 客户端的会话。
- 两种处置在事务未失守时都返回 409 `compose_self_block`（`rolled_back: true`）。

权限与停用：

- 桥的 SQL 登录须有 `VIEW SERVER STATE` 和 `ALTER ANY CONNECTION`。
- 无法启动、缺权限、首次查询失败或连续查询失败时，记审计事件 `compose_self_block_unavailable` 后停用；偶发的单次失败会重连重试。
- 中止会话失败时记 `compose_self_block_kill_failed` 后继续。

#### 长时操作

`iaCommandSeconds` 适用于 `ia/post`、`ia/period_end`、`module` 为 `ia` 的 `openings/post`，以及 `periods/close` 中有数据月份的存货核算结账、取消结账。

- 每个存货核算脚本的命令超时取「本值」与「预算剩余减 120 秒回滚预留」中的较小者。
- 剩余不足 30 秒时不再开始新脚本：409（已回滚）。
- 脚本超时：503 `ia_timeout`（已回滚，可重试）。
- 这几类请求（`periods/close` 为 `module` 是 `ia` 或 `through` 为 `true`，`openings/post` 为 `module` 是 `ia`）桥的 HTTP 等待为本值加 60 秒（缺省 960 秒），排队容忍度仍是 45 秒。
- 回滚超过 HTTP 等待时调用方收到 504 `outcome_unknown`，实际没有写入。

卡死检测时限：

| 阶段 | 时限 |
| --- | --- |
| 平时 | 3 分钟 |
| 脚本执行期间 | 脚本超时的两倍加 120 秒 |
| 脚本结束后（提交、回读或回滚） | 已执行脚本总时长加 120 秒，至少 3 分钟 |

调用方对这几条路由的超时必须大于桥的 HTTP 等待，调大本值时一并调整：

| 调用方 | 设置 | 缺省 |
| --- | --- | --- |
| API | `U8CO_BRIDGE_LONG_TIMEOUT` | 1000 秒 |
| Python 客户端 | `U8CoClient` 的 `long_timeout` | 1000 秒 |
| MCP | `long_timeout_s` | 1000 秒 |

#### 本机 U8 应用服务

`u8AppServiceUrl` 指本机 U8 应用服务（Windows 服务 U8FAGHttpPool，U8 新界面总账的 Web API）。

- 只许 `http://localhost` 或 `http://127.0.0.1`（含端口和路径，末尾的 `/` 可省），其他地址服务不启动。
- 端口是 U8FAGHttpPool 配置里的 `HttpListenPort`。
- 用到它的操作：汇兑损益结转（`gl/transfer/fx`）和期间损益结转（`gl/transfer/pnl`）保存凭证，以及下表三个开关控制的操作。
- 安装前探测（`--probe-host`）的检查项 `u8_app_service` 核对本机 `U8FAGHttpPool` 服务状态：运行中为 `ok`，未运行或未安装为 `warn`（不阻止安装，读取与其余业务单据不受影响）。

`u8AppServiceSeconds` 是单次调用超时，连接、发送、接收共用一个时限：

- 实际超时还按本请求剩余的 HTTP 等待（75 秒；`periods/close` 的 `through` 见「长时操作」）减去 10 秒回读预留收紧，至少 5 秒。
- 超时后桥回读定性：结转按外部业务号查到完整凭证、状态操作和结账 / 取消结账回读到目标状态才算成功，否则 504 `outcome_unknown`。
- 月末结账检查超时返回 502 `u8_service_error`（未结账）。

以下开关只能写 `true` / `false`（写成其他值服务不启动）。`true`：桥做完自己的检查后调用 U8FAGHttpPool，U8 自己写库并提交。`false`：供 U8 应用服务异常时运维回退，改后重启桥生效，不需要重新部署。

| 开关 | 控制的操作 | `true` 时调用 | `false` 时 |
| --- | --- | --- | --- |
| `glStateViaService` | 凭证作废、取消作废、审核、取消审核、出纳签字、取消签字、删除（`gl/vouchers/void` 等） | `voucher/CancelVoucher`、`RestoreVoucher`、`VoucherAudit`、`CancelVoucherAudit`、`CashierSign`、`CancelCashierSign`、`DeleteVoucher` | 桥按 U8 界面 SQL 写入 |
| `glCloseViaService` | `periods/close` 的总账步骤 | `balance/MonthCheck`（只在结账时，按结账条件 `GLMonthCheck` 放行）和 `balance/MonthSettle`；不在桥的事务里 | 只改 `GL_mend.bflag`，不做 U8 的对账检查，不改 `bflag_GLGZ`；与其他模块同一事务 |

- `glSaveViaService`：已停用，填写后不生效；所有凭证保存（新增、修改、复制、红字冲销、自定义转账、应收应付制单与重做、存货核算制单）均经本机 U8 应用服务 `voucher/SaveVoucher`。预演在保存前直接停止的路由（`gl/vouchers/create`、`update`、`copy`，`gl/transfer/*`，以及走 U8 制单引擎路径的 `arap/voucher`、`arap/process/voucher`）返回 `detail.stopped_before` 为 `U8FAGHttpPool voucher/SaveVoucher`；`gl/vouchers/reverse`、非引擎路径的 `arap/voucher` / `arap/process/voucher` 和 `ia/voucher` 在准备事务提交点回滚结束，`arap/voucher/redo` 返回专用前后对比正文，均不带 `stopped_before`。
- `glStateViaService`：两种做法的门槛和响应相同，差异见 [U8 说明](u8-notes.md)第 10 节。
- 预演（`dry_run`）：状态操作和结账不论开关都走 `false` 的做法（状态操作在事务里写完回滚）。
- 月末结账检查超过超时时也可用 `glCloseViaService: false`。见 [结账与取消结账](ref/period/close.md#gl-step)。

#### 写闸门

`serializeWrites` 控制经 U8 组件的写入（单据新增、修改、删除、审核、关闭、生单、锁定，审批流操作，总账凭证写入，档案写入）在单据锁之外是否再持闸门键。

| 取值 | 闸门 |
| --- | --- |
| `true`（缺省） | 全局键 `u8:write`，整个桥同一时刻只执行一笔写入 |
| `"account"` | 按账套的键 `u8:write:<账套>`，同一账套一次一笔，不同账套并行（限制见第 3 节「按账套串行写入」） |
| `false` | 只按单据锁排程 |

- 读路由不受影响。
- 开启后写入在桥上排队，超过 75 秒排队期限按原样返回。
- 见 [架构](architecture.md)「写闸门」。

#### 空白模板缓存

新建采购订单、调拨单、采购入库、材料出库、产成品入库时，桥缓存空白单据模板（`templateCache`）。

- 每次使用前自动核对表结构和相关组件是否变化；最长保留 30 分钟，重启即清空。
- U8 打补丁、改视图后不必手动清缓存。
- 需要完全排除缓存影响时写 `"templateCache": false` 并重启服务。
- 见 [架构](architecture.md)「空白模板缓存」。

#### 移动审批推送

`mobilePush` 缺省 `false`：桥不加载审批引擎的 `YonYou.U8.MA.*` 程序集，经本服务审批的单据不会出现在 U8 移动审批中。

- 写 `true` 并重启服务后，桥从 `<u8Home>\U8AuditWebSite\bin` 和 `bin\Query` 加载这些程序集，审批引擎照常推送。
- `u8Home` 下没有 `U8AuditWebSite\bin` 时，`--check-config` 和启动时给出警告。
- `meta` 的 `features.mobile_push` 报告实际生效值。
- 见 [架构](architecture.md)「程序集解析和崩溃防护」。

#### 登录复用

配置键 `loginReuse`、`loginReuseOffHours`。开启后，写线程把用过的 U8 登录对象留在本线程（读线程不保留），同一账套、年度、操作员、口令、子系统、登录日期的下一笔请求直接复用。用途是减少登录次数、缩短登录耗时。

先在测试账套上对比核对，再在其他账套开启。

保留与作废：

- 每个写线程最多保留 16 个。
- 闲置 60 秒作废（线程空闲时也按时关闭）。
- 从真正登录起最长使用 600 秒，到期重新登录；口令修改、操作员停用最迟此时生效。
- 复用前确认登录状态仍为 0、操作员姓名可读，否则关闭重登。
- 请求出现任何错误、请求连接上仍有未结束的事务时，本次登录不保留。
- 登录子系统为质量管理（QM）、应收（AR）、应付（AP）的请求一律不复用，用完即关。

对许可和操作员的影响：

- 保留的登录在作废前占用本机该子系统的 1 个许可点数，`UA_TaskLog` 中的登记行亦持续存在；许可紧张时人工用户可能因此无法登录。
- 同一操作员不能在同一台机器上同时保持两个登录（第二个回「登录状态不是 0」）。
- 因此不论是否开启复用，桥均将需要登录的请求按操作员固定在一个写线程上，同一操作员的请求逐笔执行。见 [架构](architecture.md)「按操作员固定写线程」。
- U8 客户端或其他计算机上的程序以同一操作员登录时仍会冲突。
- 每个操作员在本机只留一个复用登录：换账套、子系统或登录日期时先关掉旧的闲置登录（计入 `logins_closed`）。
- 因此复用主要对同一账套的连续请求有效。

健康检查多出 `login_reuse`、`login_reuse_active`（此刻是否在复用）、`logins_opened`、`logins_reused`、`logins_closed`、`pinning`、`worker_queued`。

`loginReuseOffHours` 设置停用时段（`loginReuse` 为 `false` 时不起作用）：时段内每笔请求新建登录、用完即关，时段外复用。缺少或写 `null` 表示不设时段。

| 字段 | 写法 |
| --- | --- |
| `days` | ISO 星期（1 为星期一，7 为星期日）：`1-5`、`1,3,5` 或 `1-3,6` |
| `start`、`end` | `HH:MM`，含 `start`、不含 `end`；`end` 必须晚于 `start`（不支持跨午夜） |

- 按桥所在机器的本地时间判断，每次取用、放回都按当时时间判断，不必重启。
- 进入时段时，已保留的登录在该线程下一次取用或空闲清理（约 0.5 秒）时关闭，最迟到原有效期。
- 写错（不是对象、未知字段、星期或时刻不合法、`end` 不晚于 `start`）时服务不启动。
- `--check-config` 打印如「开（工作时间 周一至周六 08:00–20:00 关闭）」的取值。
- 见 [架构](architecture.md)「登录复用」。

#### 登录状态不是 0 自愈

配置键 `wedgedLoginRecycle`、`wedgedLoginRestart`。

现象：某操作员的每次登录都返回 422 `login_failed`「登录状态不是 0」，而桥并没有这个操作员的登录。桥在每次登录前复位登录组件的错误状态，正常情况下不会出现；自愈用于复位无效的情形。判定和实现见 [架构](architecture.md)「登录状态不是 0 自愈」。

**触发与动作**

1. 同一操作员的写线程连续 `wedgedLoginRecycle` 次（缺省 2，相邻不超过 10 分钟，登录成功清零）判为卡住：换掉它固定的写线程。触发的请求仍返回 422（可重试）。
2. 换线程后 30 分钟内又判为卡住，且 `wedgedLoginRestart` 开着：桥重启进程。健康检查先变为 503，排队中的请求返回 503 `stopping`，手上的任务做完（最多 75 秒）后退出，由服务的失败动作拉起。

**重启的限制**

- `wedgedLoginRestart` 不写或写 `true`：只有以服务运行，且服务的失败动作开头至少两条是「重启」或全部是「重启」时才执行。写 `false` 关闭第二步。控制台模式（`--console`）一律不重启。
- 两次自愈重启之间至少隔 30 分钟。
- 失败动作含「无操作」等非重启条目时，桥按重置周期内自己结束进程的次数（`<root>\bridge-failfast.log`）计数，始终留一次重启给看门狗。
- `install.ps1` 设置的失败动作是「重启、重启、无操作」，重置周期一天：此时每 24 小时最多自愈重启 1 次，且只在此前 24 小时内桥没有结束过进程时发生。
- 失败动作全部为重启时不按次数封顶。
- 不重启时照常返回 422，健康检查 `wedged_logins.active` 保持 `true`。

另一个程序或机器以同一操作员登录造成的冲突，桥分不出来，同样走上面两步；要在 U8 一侧排查。

**观测**

审计事件：

| 事件 | 内容 |
| --- | --- |
| `login_wedged` | `operator`、`worker`、`strikes`、`action`（`counted` / `recycle` / `restart` / `restart_rate_limited` / `restart_scm_reserve` / `restart_off`） |
| `worker_recycled` | 写线程已换掉 |
| `login_probe` | 换线程后用本次请求参数试登录一次：`action` 为 `ok` 或 `failed:<错误码>`；`previous_alive` 表示旧线程 5 秒后是否仍未退出 |
| `restart_requested` | 请求重启进程 |

- 健康检查 `wedged_logins`：`{active, count_24h, last_at, recycles_24h, restarts_24h}`，不含操作员。
- `count_24h`、`recycles_24h` 从本进程启动起算；`restarts_24h` 取近 24 小时的自愈重启次数（不含看门狗）。
- `--check-config` 打印两个键的取值、`--service-name`（缺省 `u8co`）服务的失败动作，以及第二步最多可用的次数。

#### 许可点数

配置键 `license*`。U8 许可按「工作站 × 子系统」占点：桥所在机器每个子系统只占 1 点，点数被其他工作站用满时登录会失败。

重试与错误：

- `licenseRetries` 的等待固定为 3 秒、8 秒，写 3 到 5 也只重试 2 次。
- 连同各次登录本身总共不超过 20 秒（下一次等待加上次登录用时会超出时不再重试）。
- 任何一次见过饱和、最后一次仍是饱和或状态不是 0 时，返回 503 `u8_license_full`（不占幂等键，可稍后重发）。
- 审计事件 `license_full`；该子系统之后第一次登录成功时记 `license_ok`。

采样（`licenseSampleMinutes` 不为 0 时）：

- 后台经 U8 自带的本机许可客户端库向加密服务器读取实时点数，按产品包计算已用和总数（许可总数和产品包每小时读一次），与 U8「许可管理」一致。
- 无法读取（库不在、服务器不通、回复无效、产品包为空、超时）时，本轮回落为按子系统统计 `UFSYSTEM..UA_TaskLog` 中登记的工作站数。
- 回落时许可总数每 6 小时经 U8 客户端库读取一次（最多等 20 秒）；读不到时保留上一次的总数，从未读到时用 `licenseLimits`。
- 回落后尚无人登录时，第一次登录后约 15 秒即采样。
- `UA_TaskLog` 统计会少算，见 [已知限制](limitations.md)。

`licenseServer`：

- 只含字母、数字和 `.` `-` `:`，不超过 80 个字符。
- 留空时读取 `<u8Home>\AppServer\UFSoft.U8.Framework.Login.BO.config` 中 `U8.AA.AppServerConfig.RightServerName` 的值（即 U8 自身使用的地址），一般不必配置。

`licenseLeases`：

- `false` 时桥不调用许可客户端库，只用 `UA_TaskLog` 统计（`license_source` 为 `tasklog`）。
- 该库出现卡住、访问冲突等异常时用它关闭。
- 不含点数租约读取实现的版本写 `true` 也只用 `UA_TaskLog`：`--check-config` 显示「此版本不含点数租约读取」，许可总数只取 `licenseLimits`。

健康检查 `GET /u8co/v1/health` 多出（HTTP 状态仍为 200）：

| 字段 | 含义 |
| --- | --- |
| `license` | `ok` / `near` / `full` / `unknown`。只看桥用到的子系统 SA、AS、PU、ST、QM、AR、AP、GL、MO、BO 和 `licenseLimits` 的键 |
| `license_detail` | 按子系统的 `used`、`limit`、`full_24h`，只有数字 |
| `license_source` | `leases` / `tasklog` |
| `license_packs` | 全部产品包的数字 |

- `full` 指 15 分钟内见过饱和；`unknown` 指从未采样也未见过饱和，或从租约回落后尚未采到 `UA_TaskLog`。
- 租约数字超过 3 个采样间隔未更新时不再采用，按 `tasklog` 显示。
- 审计事件：总体状态变化记 `license_near` 或 `license_state`；数字来源变化记 `license_source`（带回落原因，不含地址和身份信息）。
- 配置了 `sql.json` 时，专用登录须能读 `UFSYSTEM..UA_TaskLog`，否则采样失败（只影响采样，记 `license_sample_error`）。
- `--check-config` 打印这些键（`licenseServer` 为空时打印从应用服务器配置读到的地址）。

#### 审批流孤儿任务

配置键 `cleanOrphanTasks`。开启后，每次调到 U8 的审批流操作（提交、撤销提交、同意、不同意、退回、弃审、重新提交，含 U8 拒绝）之后，删除 U8 质量管理终审在本机留下的 QM 孤儿任务行（`UA_TaskLog` / `ua_Task_Common`）。

只删除同时满足下列条件的行：

- 本机 `cStation`，`cSub_Id` 为 `QM`。
- 调用前快照中没有。
- 登录时间在调用前与 U8 返回后两次数据库时间之间。
- `ua_Task_Common` 有该任务的行时，操作员和账套必须属于本次请求；否则不删，记 `orphan_tasks_skipped`（原因 `foreign_owner`）。
- 同一任务没有其他子系统的行。

注意事项：

- 开启后桥的审批流操作串行执行：后到的在调用 U8 之前排队，最多等 60 秒且不超过请求期限减 30 秒；等不到返回 503 `busy_timeout`（未调用 U8，可重发）。
- 服务器控制台上同一时间窗口内、同一操作员和账套的 QM 登录无法区分，见 [U8 行为说明](u8-notes.md)。
- 这是对 `UFSystem` 的写操作：配置了 `sql.json` 时专用登录须能读写 `UFSYSTEM..UA_TaskLog` 和 `UFSYSTEM..ua_Task_Common`，否则每次审批流操作都记 `orphan_tasks_failed`。

#### 幂等台账 {#idem-ledger}

配置键 `idemLedger`、`idemLedgerKeepDays`。

- 带幂等键的写请求在台账库的 `dbo.co_idem_mark` 记一行；能放进桥事务的写入与 U8 单据同一事务提交。
- `idempotency/status`（[幂等记录查询](ref/system/idempotency.md#status)）据此判定原请求是否执行过。
- 不在 `UFDATA_*` / `UFSystem` 里建任何对象。过期行由桥分批清理。

**建库与权限。** 库、表、索引在第一次用到时由桥建立，使用处理该请求的数据库连接：

- 不配 `sql.json` 时是 U8 登录给出的连接。它须能 `CREATE DATABASE`（库已存在时不需要），并能在该库建表、建索引和读写。
- 配了 `sql.json` 时，由 DBA 先执行 `--database script` 生成的脚本（见 [sql.json](#sql-json)），其中包括建库、建表、建索引和授权。

主键三列必须是 `Latin1_General_BIN2` 排序规则（幂等键区分大小写）；已有的表不符时按台账不可用处理，按下面的步骤迁移。

台账是「原请求是否已执行」的依据，不要删除或清空：丢掉的行对应的请求可能被判为未执行，换键重发会重复写单。

1. 停止使用这个台账库的全部桥服务。
2. 备份台账库并校验备份：`BACKUP DATABASE [U8CoLedger] TO DISK = N'<备份文件>' WITH COPY_ONLY, CHECKSUM;`，`RESTORE VERIFYONLY FROM DISK = N'<备份文件>' WITH CHECKSUM;`。
3. 由 DBA 执行下面的脚本：在一个事务里把全部行复制到结构正确的新表，行数一致才改名，原表保留为 `co_idem_mark_old`。任何一步报错整体回滚。

```sql
USE [U8CoLedger];
SET XACT_ABORT ON;
BEGIN TRANSACTION;
CREATE TABLE dbo.co_idem_mark_new (
  caller nvarchar(200) COLLATE Latin1_General_BIN2 NOT NULL, acc nvarchar(16) COLLATE Latin1_General_BIN2 NOT NULL,
  idem_key nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL, state varchar(16) NOT NULL, route nvarchar(64) NULL,
  body_sha char(64) NULL, doc_kind nvarchar(32) NULL, doc_id nvarchar(64) NULL, doc_code nvarchar(64) NULL,
  created_utc datetime2 NOT NULL, CONSTRAINT pk_co_idem_mark_bin2 PRIMARY KEY (caller, acc, idem_key));
INSERT INTO dbo.co_idem_mark_new (caller, acc, idem_key, state, route, body_sha, doc_kind, doc_id, doc_code, created_utc)
SELECT caller, acc, idem_key, state, route, body_sha, doc_kind, doc_id, doc_code, created_utc
  FROM dbo.co_idem_mark WITH (TABLOCKX, HOLDLOCK);
IF (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark_new) <> (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark)
BEGIN
  ROLLBACK TRANSACTION;
  RAISERROR(N'行数不一致，没有做任何改动', 16, 1);
  RETURN;
END;
EXEC sp_rename N'dbo.co_idem_mark', N'co_idem_mark_old';
EXEC sp_rename N'dbo.co_idem_mark_new', N'co_idem_mark';
CREATE INDEX ix_co_idem_mark_created ON dbo.co_idem_mark (created_utc);
COMMIT TRANSACTION;
SELECT (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark) AS new_rows, (SELECT COUNT_BIG(*) FROM dbo.co_idem_mark_old) AS old_rows;
```

4. 配了 `sql.json` 时对新表重新授权：`GRANT SELECT, INSERT, UPDATE, DELETE, VIEW DEFINITION ON dbo.co_idem_mark TO [<login>];`。
5. 确认两个行数一致后启动桥。`co_idem_mark_old` 和备份至少保留 `idemLedgerKeepDays` 天。

**库不可用时**（不存在且无法创建、无法连接、权限不足、表结构不符）：

- 带幂等键的写请求返回 503 `ledger_unavailable`，没有执行。
- `idempotency/status` 回答 `indeterminate`（`reason` 为 `ledger_unavailable`）。
- 不带幂等键的写请求和读请求不受影响。
- 原因记审计事件 `idem_ledger_unavailable`、`idem_status_ledger_unavailable`。
- 修好后下一个请求自动恢复，不需要重启。

**关闭。** `"idemLedger": ""` 后重启桥：带幂等键的写请求照常执行，重复发送仍按桥的记录文件处理（见 [写入](guide/writes.md#idempotency)），`idempotency/status` 一律回答 `indeterminate`。

#### 兼容性自检

配置键 `compatIntervalMinutes`、`compatDailyDb`、`compatPatchVendors`。服务商给 U8 打补丁或升级后，桥检查当前 U8 与验收时是否一致并列出差异。只告警，不拦截读写。每个部署自己建基线。

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `compatIntervalMinutes` | 否 | 60 | 服务器侧探测间隔（分钟），0 到 1440。服务启动时均运行一轮；0 表示仅在启动时运行 |
| `compatDailyDb` | 否 | `true` | 每个账套库每天第一次业务登录之后，在后台探测一次库结构（不另外登录、不占许可点数，与 `authCacheSeconds` 无关）。`false` 时只有 `compat/check` 探测库结构 |
| `compatPatchVendors` | 否 | `["用友", "yonyou", "ufida"]` | 「已装补丁」一节只比较发行者或显示名含其中之一（不区分大小写）的程序；改这个配置不影响已接受的基线。至多 20 项，每项 1 到 64 个字符，不能重复；`[]` 关掉这一节 |

**服务器侧探测**（不登录 U8、不创建 COM 对象、不写注册表）单轮超过 120 秒记探测失败；超时的探测线程还没结束时，下一轮也记失败（「上一轮仍未结束」）。探测失败时没有已知差异的范围为 `unknown`，已有的差异仍为 `drift`。

| 节 | 内容 |
| --- | --- |
| `signatures` | COM 签名自检（同 `--check-signatures`）逐行状态。不匹配或缺失的行总是差异，没有基线也是 `drift` |
| `components` | 签名表里每个 ProgID 登记的服务器文件：路径、文件版本、大小、修改时间、SHA-256。.NET 组件登记里没有 `CodeBase` 时记 `unresolved`、原因和程序集名 |
| `assemblies` | 桥从 `u8Home` 加载的 .NET 程序集和本机 DLL（总账记账、许可、生产订单生单用到的），取查找目录里的第一个；本机 DLL 先按系统标准搜索顺序查找（不看当前目录和 `PATH` 里的相对目录），再查这些目录 |
| `eai` | `<u8Home>\EAI\XML\RsXml` 下档案读写用到的报文字段表 |
| `patches` | Windows「卸载程序」（64 位与 32 位视图）中有显示名的全部条目：显示名、发行者、版本、安装日期，按注册表子键识别。只比较匹配 `compatPatchVendors` 的。不记安装路径 |

**账套库探测**（使用调用方已有的数据库连接，仅执行 `SELECT`；当前库和 `UFSystem` 各一份）：

- 范围是桥的 SQL 引用到且库里真实存在的表、视图、存储过程和函数。
- 其中的视图、过程、函数另记它们逐层依赖的同库 `dbo` 视图、过程、函数的定义（`<对象>#deps`），依赖的对象变了、消失了都算差异。依赖的表不记（U8 的过程会删除并重建工作表）。
- 表和视图记每列的类型、长度、精度、小数位、可空、标识列（只看表）、计算列（不记列序），以及触发器的名字、是否启用和定义。
- 视图、过程和函数记定义文本的 SHA-256（换行和首尾空白不计）；数据库目录标明加密的没有文本，记 `encrypted` 和对象的修改时间。过程和函数另记参数。
- 引用清单里可以写名字模式（如 `abc%`，只有 `%` 是通配符）：匹配的对象新增、消失是正常使用，内容变了才算差异；基线直接监控过的对象按基线，出现、消失都算差异。
- 直接引用这些对象的视图由 U8 随它们增减重新生成：定义不比较（记 `not compared`），列照常比较。
- 扩展自定义项表（`*_extradefine`）新增列是正常使用；列减少或变化算差异。
- 登录没有 `VIEW DEFINITION` 权限（如权限收紧的 `sql.json` 登录）或访问不了 `UFSystem` 时，该库记探测失败和原因。
- 有定义读不到，或对象在探测中被删除时，整个库这一次记探测失败，不采用残缺的结果。
- 桥自己删除后重建的工作表（如存货核算期末处理的工作表）不监控。

**顺带探测**（`compatDailyDb`）：

- 写线程每次真正登录（不是复用登录）后排队；该库当天未探测且不在队列中才入队。
- 队列至多 8 个，满了丢弃；排队超过 10 分钟的丢弃。
- 每个库（含 `UFSystem`）每个进程每天至多探测一次；同一库同一时刻只有一次探测（与 `compat/check` 共用），结果发布后才开始下一次。
- 在后台线程自开一条连接，连接串只用于打开这条连接。取不到库名且探测失败时不留记录。
- 探测超时后，正在进行的调用要等驱动或组件返回才结束：期间同一范围记探测失败，其他库不派出，也不算当天已探测。

**文件**在 `<root>\compat\` 下（UTF-8，不含口令和连接串；先写临时文件再替换）：

| 文件 | 内容 |
| --- | --- |
| `baseline.json` | 已接受的基线：服务器侧各节，以及每个账套库的快照（键为库名，如 `UFDATA_801_2024`，另记账套号、年度、探测时间；`UFSystem` 的账套号和年度为 `null`），另有 `id`、`accepted_at`、`note`、`bridge_version`。只由 `--compat-accept` 写 |
| `state.json` | 最近一次成功的同样的清单，以及自动记录（`recorded`）：接受基线之后才开始监控的部分，第一次见到时记下，之后照它比较，包括新增的监控项、新年度库、新账套、正常使用中新增的表和列。记录属于 `id` 相同的基线，重新接受后作废。只由服务写，两部分一次替换 |

- 仅比较双方均监控的条目：监控的对象、签名表变化不计为差异。文件的修改时间不比较，名称不区分大小写。
- 某一范围探测失败时记录原因，保留最近一次成功的清单及其时间，差异按其计算。单个文件一时无法读取、类型库无法打开时，未读到的部分沿用上次内容。
- 基线的格式与当前版本桥不同（桥升级后自检格式有变）时不能比较：`compat` 为 `no_baseline`，各范围的 `error` 写明原因，核对后重新接受一次基线。`state.json` 格式不同按不存在处理，各账套库在下一次业务登录时重探。
- 文件缺失或损坏不影响启动。无访问权限按无法读取处理，不按缺失处理。内容为 `{}` 的 `baseline.json` 按不存在处理（记审计）。
- 文件无法读取或格式不正确（含存在自动记录但未标明所属基线）时，记 `compat_store_error`，无已知差异时 `compat` 为 `unknown`，各范围的 `error` 写明原因；每分钟重读一次。
- `state.json` 无法读取时保留原文件，恢复前不写入、亦不自动记录。持续无法读取时，须重新接受基线：原文件改名为 `state-<时间>.bad`，服务从空白状态开始。
- `state.json` 写不进去时同样记审计和原因，留着至多每分钟重写一次；写成功之前重启会丢失这期间的自动记录。
- 服务每分钟检查 `baseline.json` 的修改时间，换了就用已有清单重新比较，不重新探测。

**状态。** 每一节、每个账套库为 `ok`（与基线相同）、`drift`（有差异，探测失败时按最近一次成功的清单判断）、`new`（基线里没有，或该库账套号与基线不同，且没有与自动记录不同的地方；没有可比的基线时，除 COM 签名不匹配或缺失为 `drift`、探测失败为 `unknown` 外都是 `new`，不自动记录）或 `unknown`（探测失败或还没跑，且没有已知差异）。

总体 `compat` 按下列顺序取第一个成立的：

| 值 | 条件 |
| --- | --- |
| `pending` | 本进程尚未完成一轮服务器侧探测 |
| `drift` | 任一处 `drift` |
| `unknown` | 服务器侧探测失败、某一节整体失败、`state.json` 或 `baseline.json` 无法读写，或后台线程未能启动（桥照常启动） |
| `no_baseline` | 暂无可比基线 |
| `ok` | 其余情况。基线里没有的账套库是 `new`，不算 `drift` |

**查看结果。**

- 健康检查多出 `compat`、`compat_changes`（与基线不同的条目总数）、`compat_checked_at`（最近一次各节都成功的服务器侧探测的 UTC 时间，没有时为 `null`）。
- `meta` 的 `features.compat` 只有 `summary`。
- 明细用 `compat/status`（不登录）或 `compat/check`（现在探测本账套库，限账套主管），见 [兼容性自检](ref/system/compat.md)。

审计事件（只含 ProgID、文件名、库名和对象名，没有完整路径和连接串）：

| 事件 | 内容 |
| --- | --- |
| `compat_check` | 每轮服务器侧探测：总体状态、各节状态与条数、耗时 |
| `compat_drift` | 总体状态变成 `drift`：至多 20 条差异键，补丁带显示名，依赖带对象名 |
| `compat_db` | 每次账套库探测：库名、状态、对象数、差异数、耗时 |
| `compat_accepted` | 接受基线：各范围条数、备注，`kept`、`unread`（见下文「接受基线时」） |
| `compat_store_error` | `baseline.json`、`state.json` 读写不了的原因 |

**U8 打补丁或升级之后：**

1. 告警：健康检查 `compat` 变成 `drift`（或审计出现 `compat_drift`），用 `compat/status` 或 `--check-compat` 看差异。
2. 在测试账套的桥上运行回归（与验收时同一套用例），未通过项须先修正桥或请服务商处理。
3. 在与正式账套同源的测试账套通道上对账：`python -m co.e2e.reconcile --lane <通道名>=<通道配置> --all`（每条通道一个 `--lane`）。它用 U8 自己的报表组件核对报表路由的行数和合计，见 [co/e2e/README.md](../co/e2e/README.md)「对账」。
4. 结论为 `fail` 或 `error` 的先查明并修正，再接受基线。
5. 回归和对账通过后，在每台桥的服务器上执行 `u8co-bridge.exe --compat-accept --root <root> --note "<补丁说明>"`。

接受基线时：

- 账套库快照取 `state.json` 里各库最近一次成功的那份。要纳入某个库，先让它被探测一次（当天有过业务登录，或调一次 `compat/check`）。
- 没有读全的文件保留这次读到的字段，其余（如 SHA-256）沿用上次读到的，没有就沿用原基线（连同自动记录）的；没有快照的账套库沿用原基线的。都列在输出的 `kept`；没有可沿用的列在 `unread`，第一次读到时自动记录。
- 升级桥后若监控的对象清单变了，各账套库在下一次业务登录时重探（当天探测过也重探），新增的对象自动记录，不列为差异。
- 服务一分钟内读到新基线，用它最近一次的观测重新比较，不重新探测。观测早于接受时的变化的，差异要到下一轮探测才消失；`compatIntervalMinutes` 为 0 时没有下一轮，调一次 `compat/check` 或重启服务。
- 签名自检报的不匹配或缺失不是基线差异：接受后 `signatures` 仍为 `drift`（命令会提示），修好桥或组件后才回到 `ok`。

#### 通用报表（uapReports）

`reports/uap/*`（[通用报表](ref/reports/uap.md)）的开关与护栏，一个对象。不写这个键时接口关闭。

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | 开放通用报表接口 |
| `ratePerMinute` | 6 | 每个调用方、每个账套每分钟最多运行几次报表组件（1 到 120；缓存命中、翻页不计） |
| `timeBudgetSeconds` | 60 | 一次运行的时间预算（5 到 70 秒）。`run` 的等待时间为预算加 75 秒 |
| `cacheMinutes` | 10 | 结果保留分钟数（1 到 60） |
| `scarcePacks` | `["HK"]` | 稀缺产品包：其中子系统的登录用完即注销、不复用。包成员取自许可租约，读不到时 HK 按成本管理 CA |
| `readonlyVerifiedFamilies` | 四个已验证的报表组件 | 只读账套上允许运行的报表组件 ClassName |
| `debugWhere` | `false` | `run` 响应带 U8 生成的查询条件 |

桥建的结果表名记在 `<root>\uap\tables.txt`（只有表名）。进程重启后第一次运行时删除上次留下的表；只删桥自己建的 `tempdb..u8co_uap_*`。

#### 账套维护（accountOps）

测试账套复制、刷新、删除与收编（[测试账套维护](guide/accounts.md)）的配置对象。缺省关闭。启动时与 `--check-config` 校验并打印配置摘要；配置非法时服务拒绝启动。

基本项（`enabled: true` 时，`targets`、`dataRoot`、`backupRoot`、`secretFile`、`namePrefix` 必填）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | 启用 `/u8co/v1/accounts/*`；为 `false` 或省略时一律 403 `feature_disabled` |
| `targets` | 空 | 允许作为维护目标的三位账套号范围或列表（`"801-803"`、`"802,803"`、`["801-803"]`）。见下文「目标账套」 |
| `protect` | `[]` | 受保护账套号数组：即使落在 `targets` 内也永不作为维护目标（403 `account_protected`） |
| `dataRoot` | 空 | 新建测试账套数据库文件的根目录（如 `D:\U8Lanes`，单库落在 `<dataRoot>\ZT<账套>\<年度>`）。不能与 `u8Home`、运行目录或 `backupRoot` 重叠 |
| `backupRoot` | 空 | 临时 `COPY_ONLY` 备份与可选 `UFSystem` 备份目录。不能与 `u8Home`、运行目录或 `dataRoot` 重叠 |
| `secretFile` | 空 | 账套维护专用 HMAC 密钥文件。见下文「专用密钥与来源」 |
| `allowedClients` | 沿用桥 `allowedClients` | 只放行 `/u8co/v1/accounts/*` 的来源 IP 列表（例如只放行 `u8co-api` 所在主机） |

目标账套：

- `targets` 不得覆盖 `allowedAccounts` 中非 `testAccounts` 且未列入 `protect` / `readOnlyAccounts` 的正式账套。
- `readOnlyAccounts` 及非测试业务账套自动受保护。

专用密钥与来源：

- `secretFile` 位于运行目录之下，64 位小写十六进制，ACL 同 `secret.hex`。
- `/u8co/v1/accounts/*` 只认这把密钥，不回退普通桥密钥。
- API 侧用 `U8CO_ACCOUNT_OPS_SECRET_FILE`（权限 `0400` / `0600`）配置对应密钥。

账套名称与权限复制：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `namePrefix` | 空 | 测试账套名称必须携带的前缀（如 `【测试】`），长度须小于账套名称上限 |
| `nameTemplate` | `{prefix}{target} {sourceName}` | 默认名称模板，须以 `{prefix}` 开头，支持 `{prefix}`、`{target}`、`{source}`、`{sourceName}`；超长按 `UA_Account.cAcc_Name` 列长截断 |
| `maxNameLength` | `40`（目录列长度） | 额外收紧账套名称上限（10–120），实际取它与 `UA_Account.cAcc_Name` 列长的较小值 |
| `keepOperators` | `[]` | 刷新测试账套时保留目标账套原有 `UA_HoldAuth` 权限行的操作员 / 角色编码 |
| `excludeOperators` | `[]` | 从来源复制 `UA_HoldAuth` 时排除的操作员编码（如仅限生产使用的集成账号），不得与 `keepOperators` 重叠 |
| `referenceAccount` | 空 | 三位参考测试账套号；`copy` 传入 `keep_operators` 时从该账套合并对应操作员的 `UA_HoldAuth` 行 |
| `dbOwners` | `{}` | 按目标账套号指定还原后数据库的属主 SQL 登录名（如 `{"802": "DOMAIN\\u8co-lane"}`） |
| `accPath` | `dataRoot\` | 写入 `UA_Account.cAcc_Path` 的父目录路径（缺省为 `dataRoot` 加尾反斜杠，与 U8 习惯一致） |
| `systemBackup` | `false` | `true` 时复制 / 刷新前先对 `UFSystem` 做一次 `COPY_ONLY` 备份留档 |

`systemBackup` 的备份不是常规回退手段：恢复旧 `UFSystem` 会回退正式账套的 `UA_Identity` 单据计数器。回退须用针对目标账套的 `accounts/cleanup` 或 `accounts/delete`。

测试通道检测（以下各键可选）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `laneRoot` | 运行目录上级 | 检测测试通道会话标记文件的根目录（同时检查桥主机本地文件与 SQL 主机 `xp_fileexist`） |
| `laneRoots` | `{}` | 按账套号覆写测试通道目录（优先于 `laneRoot` + `laneDirPattern`） |
| `laneDirPattern` | `u8co-e2e-{acc}` | 通道目录名模板（须含 `{acc}`） |
| `laneSessionFile` | `session.json` | 通道会话标记文件名 |
| `laneSnapshotMarker` | `_u8co_e2e` | 识别通道快照库名的特征子串（缺省值取自 `res/account-copy.json`） |

预检、超时与重试（以下各键可选）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `minDataDriveFreeGb` | `15` | 数据盘预检最小可用空间（GB），同时不少于来源库估算体积 + 1 GB |
| `minBackupDriveFreeGb` | `5` | 备份盘预检最小可用空间（GB） |
| `shortTimeoutSeconds` | `30` | 元数据与预检 SQL 超时（秒，5–600） |
| `txnTimeoutSeconds` | `120` | `UFSystem` 事务内单句超时（秒，10–1800） |
| `backupTimeoutSeconds` | `1800` | `BACKUP` / `RESTORE` / `DROP DATABASE` 超时（秒，60–14400） |
| `lockTimeoutMs` | `5000` | `UFSystem` 事务的 `SET LOCK_TIMEOUT`（毫秒，1000–60000） |
| `holdAuthBatchSize` | `2000` | `UA_HoldAuth` 分批删插大小（100–4000，低于 5,000 的锁升级阈值） |
| `txnRetries` | `3` | `UFSystem` 事务遇锁超时（1222）或死锁（1205）的回滚重试次数（0–10） |
| `txnRetryDelayMs` | `1000` | 事务重试的线性退避基数（毫秒，100–30000） |

U8 系统表清单（6 张核心表、删除顺序、6 张运行期清理表、`UA_Account_sub` 排除 `PP` 规则与库 / 文件命名模式）在随桥嵌入的数据文件 `co/bridge/res/account-copy.json` 中，启动与 `--check-config` 时自动校验。

数据库连接与权限（无需单独配置维护连接文件）：

- 复用桥经 U8 登录组件拿到的数据库连接，默认库切为 `master`。连接串只存内存，不写日志、审计或响应。
- 没有 `sql.json` 时，连接按此顺序取：相关账套最近登录 → 进程内任一已登录账套。
- 未配置 `sql.json` 且桥重启后尚未有过任何 U8 登录时，返回 503 `unavailable`，提示「需先有一次 U8 登录」。
- 需要 `sysadmin`（执行 `BACKUP` / `RESTORE` / `CREATE` / `DROP DATABASE`、`xp_create_subdir` 和 `UFSystem` 跨库注册）。
- 配置了 `sql.json` 时，U8 登录给出的连接也换成这个专用登录，账套维护只能用它：它不是 `sysadmin` 时返回 503 `unavailable`。要用账套维护就不要配置 `sql.json`（不要为此给专用登录授予 `sysadmin`）。

### secret.hex

32 字节随机数，64 位小写十六进制，一行。

- 文件不存在时安装脚本生成（先写临时文件再改名）；已有文件不改内容。
- API 服务和 Python 客户端使用同一份密钥（协议见 [架构](architecture.md)）。
- 更换密钥须两端同时更换，并重启桥。

### sql.json（可选） {#sql-json}

缺省情况下，桥使用 U8 登录对象给出的数据库连接串（`UfDbName`），与 U8 客户端相同；U8 自己的连接通常是数据库的特权登录。需要让桥的直接 SQL 使用专用登录时，用管理工具的「服务器连接」页，或按下面的步骤：

1. 生成授权脚本，由 DBA 填写密码后在 U8 的 SQL Server 上执行：`u8co-bridge.exe --database script --user u8co_sql --root <目录>`。
2. 从标准输入给出登录名和密码（数据库服务器不是 `u8Server` 的 1433 端口时再给 `server`），核对通过后保存：`u8co-bridge.exe --database set --root <目录>`。
3. 重启桥服务。退回缺省连接用 `--database clear`，同样要重启。

文件内容：

```json
{"user": "u8co_sql", "password": "密码里不能有分号", "server": "192.0.2.10,14330"}
```

- `user` 是 SQL Server 登录名：1 到 128 个字符，首尾不能有空白，不能以引号开头，不能含分号、反斜杠和控制字符，不能是 `sa`。`password` 不能含分号。未知键导致启动失败。
- `server` 可省略：专用登录连接的 SQL Server 地址，写成 `地址`、`地址,端口` 或 `地址\实例`，不能含分号、空白和引号，至多 255 个字符；省略时用 `u8Server`。0.2.0 不认识这个键，`sql.json` 含它时启动失败：回退到 0.2.0 前先删除。
- 带 U8 登录的请求沿用登录对象连接串中的服务器和库名，只把凭据换成这里的；`server` 用于没有 U8 登录时的数据库连接和 `--database`。
- `--database set` 写入的文件只有 SYSTEM 和 Administrators 能读；手工建立的文件由安装脚本收紧为同样的权限。

**需要的权限。** 每一行只在它的条件成立时需要。没有 `readOnlyExceptions` 例外的只读账套（`readOnlyAccounts`），账套库只要「总是」的部分；启用 `uapReports`、`idemLedger`、`cleanOrphanTasks` 或许可采样（`licenseSampleMinutes` 大于 0）时，相应的行照样需要。「否」表示缺少时 `--database test` 仍通过，只有该行用途受影响。

「第二级写入的测试账套」指 `enableReplicatedWrites` 为 true 时 `testAccounts` 里的账套（存货核算记账、期末处理和存货期初记账只对它们开放）；其中的只读账套还要有放行这些写入的例外。

| 范围 | 权限 | 对象 | 条件 | 必需 | 用途 |
| --- | --- | --- | --- | --- | --- |
| 账套年度库 | `SELECT` | — | 总是 | 是 | 读取单据、档案和报表 |
| 账套年度库 | `INSERT`, `UPDATE`, `DELETE`, `EXECUTE` | — | 可写账套 | 是 | 写入单据，调用 U8 存储过程 |
| 账套年度库 | `CREATE TABLE` | — | 第二级写入的测试账套 | 是 | 存货核算期末处理和恢复记账建立 U8 的工作表 |
| 账套年度库 | `ALTER` | `SCHEMA::dbo` | 第二级写入的测试账套 | 是 | 在 dbo 架构下建立和删除上述工作表 |
| 账套年度库 | `EXECUTE` | — | 启用 uapReports | 否 | 通用报表组件调用 U8 存储过程 |
| 账套年度库 | `VIEW DEFINITION` | — | 总是 | 否 | 兼容性自检读取库结构 |
| UFMeta 库 | `SELECT` | — | 启用 uapReports | 是 | 通用报表的目录和定义 |
| UFSystem | `SELECT` | `UA_Account`, `UA_AccountDatabase`, `UA_Account_sub`, `UA_Period` | 总是 | 是 | 账套、年度库、启用模块和会计期间 |
| UFSystem | `SELECT` | `UA_User`, `UA_Group`, `UA_Role`, `UA_HoldAuth`, `UA_Auth_lang` | 总是 | 是 | 操作员、角色和功能权限 |
| UFSystem | `SELECT` | `UA_TaskLog` | 启用许可采样 | 是 | 许可采样 |
| UFSystem | `SELECT` | `UA_PatchList` | 总是 | 否 | 账套体检的补丁记录 |
| UFSystem | `SELECT`, `DELETE` | `UA_TaskLog`, `ua_Task_Common` | 启用 cleanOrphanTasks | 是 | 清理审批流孤儿任务 |
| UFSystem | `SELECT`, `INSERT`, `UPDATE` | `UA_Identity` | 可写账套 | 是 | U8 组件：单据主键计数 |
| UFSystem | `UPDATE` | `UA_Account_sub` | 可写账套 | 是 | U8 组件：结账更新模块期间 |
| UFSystem | `VIEW DEFINITION` | — | 总是 | 否 | 兼容性自检读取库结构 |
| tempdb | `SELECT`, `INSERT`, `UPDATE`, `DELETE`, `CREATE TABLE` | — | 可写账套或启用 uapReports | 是 | 应收应付制单和通用报表的暂存表 |
| tempdb | `ALTER` | `SCHEMA::dbo` | 可写账套或启用 uapReports | 是 | 在 dbo 架构下建立和删除上述暂存表 |
| 台账库 | `SELECT`, `INSERT`, `UPDATE`, `DELETE`, `VIEW DEFINITION` | `co_idem_mark` | 启用 idemLedger | 是 | 幂等台账 |
| 服务器 | `VIEW SERVER STATE` | — | 可写账套 | 否 | 组合写入读取事务标识，缺少时组合写入不可用 |
| 服务器 | `VIEW SERVER STATE` | — | 启用 uapReports 且有测试账套 | 否 | 通用报表的只读核对（verify_readonly）读索引更新计数 |
| 服务器 | `ALTER ANY CONNECTION` | — | 可写账套 | 否 | 组合写入中止自阻塞的会话 |

- 可写账套的权限是已知的最小范围，不保证完整：写入时 U8 组件在同一连接上运行，还可能访问别的对象，权限不足时由 U8 组件报错。启用前先在测试账套上验证要用的写入。
- SQL Server 每次启动都重建 `tempdb`，其中的授权随之消失：重启 SQL Server 后须再执行一次脚本，或由 DBA 设为启动时执行。
- 修改账套名单、只读名单、例外、`testAccounts`、`enableReplicatedWrites` 或表中的配置键，或 U8 新建年度库后，须重新生成并执行脚本。
- 脚本先核对各库的用户，出现以下情况时不作任何修改：登录已对应到另一个名字的用户；同名的用户或角色不是失去登录的用户（例如其属于另一个有效的登录）。失去登录的同名用户（还原账套留下的）重新对应到该登录。执行中任何错误均会停止脚本，后续授权不再执行。
- 账套维护（`accounts/*`）需要 `sysadmin`，不使用这个登录，见「账套维护」。不要给专用登录授予 `sysadmin`。

### u8co-bridge.exe.config

CLR 在进程启动时读取 exe 旁的这份文件（不是 `config.json`）。不要删改其中的设置，原因见 [架构](architecture.md)「程序集解析和崩溃防护」：

- `supportedRuntime` 为 `v4.0`，不写 sku：缺 .NET Framework 4.8 时由桥自己提示。服务启动和 `--check-config` 检查 4.8，`--probe-host` 等管理命令不受限。
- `runtime` 中 `legacyUnhandledExceptionPolicy enabled="1"`。

### 命令行

| 参数 | 作用 |
| --- | --- |
| （无） | 作为 Windows 服务运行 |
| `--console` | 在控制台前台运行，Ctrl+C 退出。仍需 urlacl、配置和密钥 |
| `--check-config [--json]` | 加载配置和密钥并执行全部检查，0 成功，1 失败。加 `--json` 时输出一行纯 ASCII 的 JSON：成功 `{"ok":true,"warnings":[…]}`，失败 `{"ok":false,"code":"config_invalid","message":…}` |
| `--check-signatures [--strict]` | 核对本机 U8 业务组件的运行时类型库签名（方法名、参数个数、按引用方式），不需要运行目录和配置。加 `--strict` 时有不匹配即以退出码 2 结束 |
| `--check-compat [--strict]` | 兼容性自检的前台单轮探测，见下文 |
| `--compat-accept [--note <备注>]` | 接受新的兼容性基线，见下文 |
| `--selftest` | 核对密钥派生、口令解密和签名的测试向量，并运行桥内部各模块的自检；不连 U8、不读 `secret.hex` |
| `--dump-meta [--out <文件>]` | 把 `meta` 中与账套无关的静态部分输出为 JSON，见下文 |
| `--probe-host` | 安装前探测本机，见下文「管理命令」 |
| `--login-check --acc <账套> --year <年度> --operator <操作员> [--date <日期>]` | 用 U8 操作员登录一次，口令从标准输入读 |
| `--set-access` | 改账套名单、只读名单和来源地址，JSON 从标准输入读 |
| `--diagnose --out <文件.zip>` | 生成脱敏的诊断包 |
| `--compat-report --out <文件.json>` | 生成可公开提交的兼容报告，见下文「管理命令」 |
| `--errors --last <条数>` | 最近的失败请求和启动错误 |
| `--peers` | 最近 24 小时各台计算机与桥的连接情况 |
| `--accounts` | 查看已缓存的账套名称清单 |
| `--write-policy show\|check\|set\|draft` | 查看、校验和修改写入策略，见下文「修改策略」 |
| `--database show\|test\|set\|clear\|script` | 查看、核对和切换桥连接数据库用的登录，生成授权脚本，见下文「管理命令」 |
| `--app-server show\|test\|set` | 查看、测试和更改 `config.json` 中的 `u8Server`，见下文「管理命令」 |
| `--json` | 只用于 `--check-config` 和上面的管理命令：标准输出一行纯 ASCII JSON |
| `--root <目录>` | 运行目录 |
| `--service-name <名字>` | 服务名，缺省 `u8co`。只含字母、数字、`.`、`_`、`-`，以字母或数字开头，最长 64 |
| `--u8-home <目录>` | U8 安装目录（缺省 `C:\U8SOFT`），只用于部分命令，见下文 |

`--check-compat`：

- 只探测服务器侧（不探测账套库），与 `<root>\compat\baseline.json` 加 `state.json` 里自动记录的服务器侧各节比较（两份文件的账套库部分不读、不校验）。
- 本次未读到的条目沿用 `state.json` 中上次读到的内容；`state.json` 无法读取时，无差异的 `compat` 为 `unknown`，有差异的仍为 `drift`。
- 第一次见到的条目不算差异，不写进 `state.json`，也不计入 `recorded`，由服务记录。
- 打印与 `compat/status` 相同形状的 JSON（纯 ASCII），不写文件。
- 必须给 `--root`。加 `--strict` 时总体状态不是 `ok` 即以退出码 2 结束。

`--compat-accept`：

- 执行一轮服务器侧探测，连同 `state.json` 中的账套库快照写入新的 `baseline.json`。
- 输出各范围条数和 `kept`、`unread`，记审计 `compat_accepted`。无法读取的 `state.json` 改名留存。
- 必须给 `--root`。备注至多 200 字。服务器侧探测失败时拒绝，退出码 1。

`--dump-meta` 供文档生成用：不登录 U8、不连库、不读配置。不给 `--out` 时写标准输出；读不到 U8 的档案字段表时输出 `complete: false`，退出码仍为 0。

#### 管理命令

供安装程序和管理工具调用。不加 `--json` 时输出简短中文。退出码：0 成功；1 命令行写法错误或意外错误；2 执行了但结果为否（探测有 `fail`、登录失败、输入被拒绝等，JSON 里有 `code`）；3 需要管理员身份或无权读写。`--login-check`、`--set-access`、`--diagnose`、`--accounts`、`--write-policy`、`--database`、`--app-server` 需要管理员身份；除 `--probe-host`、`--compat-report` 外都必须给 `--root`。标准输入按 UTF-8 读。

`--probe-host`：

- 不要配置和运行目录，没装 .NET Framework 4.8 的机器也能运行（exe 可单独复制出来执行）。
- 检查项 `id`：`windows`、`os64`、`dotnet`、`powershell`、`u8_home`、`u8_version`、`u8_server`、`u8_app_service`、`license_server`、`u8_products`、`signatures`、`port`、`existing`，注册表读不出时另有 `u8_registration`、`u8_install_records`（`warn`），各有 `state`（`ok` / `warn` / `fail`）和中文 `text`。
- `u8_app_service` 检查本机 Windows 服务 `U8FAGHttpPool`：运行中为 `ok`，未运行或未安装为 `warn`（不会是 `fail`），影响总账、应收应付、存货核算凭证的保存与月末结账。
- `u8_version`（`"18.0"` 或 `null`）取 U8 安装目录下 `Framework\UFSoft.U8.Framework.Login.BO.dll` 的文件版本，读不到时取安装记录中补丁的名称（`CP-U8V18.0-…`、`KB-U8V18.0-…`，版本不一致时不认）。检查项 `u8_version` 在版本为 18.0 时是 `ok`，其他版本或认不出时是 `warn`，不会是 `fail`；没有找到安装目录时不列。
- `signature_problems` 列出 COM 签名自检中不匹配或缺失的功能（至多 50 项，没有为空数组）：`feature`、名称 `title`、组件成员 `components`、受影响的路由 `routes`。
- `api_service` 表示本机能否运行 API 服务（64 位 Windows 6.3 及以上，即 Server 2012 R2、Windows 8.1 起）。
- 不给 `--u8-home` 时取 U8 登录组件登记所在的安装目录，其次 `C:\U8SOFT`。端口建议取 18089 起第一个未被监听的。

`--login-check`：与 `/u8co/v1/login-check` 同样校验（含 `allowedAccounts`）和登录，登录不复用，写一行审计（`ip` 为 `local`）。口令只从标准输入读一行；在控制台直接运行时提示输入且不回显。

`--set-access`：

- 输入 `{"accounts":[],"read_only_accounts":[],"clients":[],"make_writable":[],"write_permission":"log"}`，键都可省略，给出的名单整体替换 `allowedAccounts`、`readOnlyAccounts`、`allowedClients`。
- `write_permission` 写入 `writePermission`，取值 `off`、`log`、`enforce`。
- 原来只读、改后可写的账套必须同时列在 `make_writable`，否则拒绝（`confirm_writable`）。
- 用服务启动的解析器校验；`config.json` 其余内容逐字保留，原访问权限，原子替换；输出新旧值，记审计 `access_changed`。
- 不修改防火墙、不重启服务：修改来源地址后重新执行 `install.ps1`，其他改动重启服务后生效。

`--database`（不登录 U8，不重启服务；密码不进输出、报错和审计）：

- `show`：`mode`（`u8` 使用 U8 登录给出的连接，`dedicated` 使用专用登录）、`user`、`server`（专用登录连接的地址）、`server_source`（`u8` 取自 `u8Server`，`file` 由 `sql.json` 指定）、`accounts`、`revision`（`sql.json` 原始字节的 SHA-256，没有文件时为 `none`）。
- `test`：标准输入 `{"user":"…","password":"…","server":"…"}`（`server` 可省略，省略时用 `u8Server`），为空时核对已保存的 `sql.json`。用专用登录连接该地址上的各个库，按「[sql.json](#sql-json)」的权限表核对，每个连接至多等 10 秒。连不上时 `message` 写明地址。启用 `idemLedger` 且台账表已存在时，还核对主键列的排序规则（与启用台账时的核对相同），不符时按「[幂等台账](#idem-ledger)」迁移。
  - `databases` 每项有 `name`、`required`、`state`（`ok` / `missing` / `unreachable`）、`missing`（缺少的必需权限）、`optional_missing`。以前年度的账套库不是必需的；服务器级权限列在 `master`。
  - 不通过时退出码 2，`error` 为 `login_refused`、`server_unreachable`、`database_unreachable`、`right_missing` 或 `ledger_schema`（台账表须迁移），`code` 同值。
  - 命令未作核对即拒绝时（输入无效、未配置专用登录 `not_configured` 等），仅返回 `ok`、`code` 和 `message`，不含 `error` 和 `databases`。
- `set`：标准输入同 `test`。先执行相同核对，通过后方写入 `sql.json`；`server` 与 `u8Server` 不同时才写入。`--force` 在缺少权限或有库无法访问时仍保存；登录被拒绝、无法连接服务器或台账表须迁移时不保存。
- `clear`：删除 `sql.json`，不留副本。
- `set`、`clear` 可带 `--expect <revision>`，现有文件与它不符时不改，返回 `conflict`（退出码 1）。成功时带 `restart_required`，记审计 `database_login_changed`。
- `script [--user <登录名>]`：输出 `script` 和 `file_name`。脚本可以重复执行：登录名不存在时用脚本里填写的密码建立，在需要的各库建用户并授权；启用 `idemLedger` 时建台账库和表。不给 `--user` 时用 `sql.json` 的登录名。脚本的说明里写明专用登录连接的数据库服务器。

`--app-server`（不影响运行中的服务，每次登录用完即关；密码仅从标准输入读取，不进输出、报错和审计）：

- `show`：`server`（当前 `u8Server`）、`revision`（`config.json` 原始字节的 SHA-256）、`database_server_follows`（未配置 `sql.json` 或 `sql.json` 未指定 `server` 时为 `true`，表示数据库服务器地址随 `u8Server` 走）。
- `test`：标准输入 `{"server":"…","acc":"…","year":"…","operator":"…","password":"…","date":"…"}`（`date` 可省略，省略时取当天日期）。经目标服务器执行真实 U8 登录（与 `--login-check` 同一路径，登录等待上限 30 秒），登录成功后使用登录返回的连接对账套数据库执行 `SELECT 1`（连接与查询超时各 10 秒）。
  - 返回 `server`、`database_ok`（布尔值）、`message`；登录成功时另含 `operator` 和 `operator_name`。
  - 未通过时退出码 2，`error` 与 `code` 同值（如 `server_unreachable`、`login_failed`、`database_unreachable`、`login_refused`、`account_not_allowed`）。服务器地址错误或无法连接时，`message` 包含目标服务器地址。
  - 输入格式无效时未作测试即拒绝（退出码 2），仅返回 `ok`、`code` 和 `message`，不含 `database_ok`。
- `set`：标准输入同 `test`。先执行相同测试，通过后方写入 `config.json`（不提供强制保存）。仅修改顶层 `u8Server`（校验规则同 `config.json`），其余内容及 BOM、文件权限逐字保留并原子替换；写入后记审计 `app_server_changed`。
  - 可带 `--expect <revision>`；`config.json` 已被其他会话修改时拒绝写入，返回 `conflict`（退出码 1）。
  - 成功时另含 `changed`、`restart_required`、`database_server_follows` 和新的 `revision`；地址有变化时须重启服务方可生效。

`--diagnose`：

- 包内 `files.txt` 是文件清单。内容：主机探测、脱敏后的 `config.json`、配置检查结果、签名报告、兼容性探测、健康检查、`startup-error.txt`、`unhandled.log`、最近 7 个审计日志文件（每个至多最后 20000 行）。
- `secret.hex`、`account-ops.hex`、`sql.json` 和 `compat` 下的文件不进包。
- 审计日志只保留 `ts`、`path`、`route`、`action`、`op`、`outcome`、`duration_ms`、`trancount_before`、`trancount_after`、`policy`、`dry_run`、`event`，其余字段（含账套、操作员、IP、单据主键、消息）丢弃。配置里的名单只给条数，服务器和地址用占位。异常日志只留类型和调用栈。

`--errors`：审计日志里 `outcome` 不是 `ok` 的请求，新的在前，至多 500 条，不含消息、明细和单据主键；另给 `startup-error.txt` 的内容。

`--peers`：

- 只读，取自审计日志（最近 24 小时，至多最新的 32 MB），不连接桥服务，也不需要管理员身份，但须能读 `config.json` 和审计目录。
- `peers` 每个来源地址一项。先是 `allowedClients` 中的地址，没有请求的也列出；其后是名单以外、带过签名头的地址，最多 20 个。
- 字段：`address`、`allowed`、`last_contact`（最近的请求）、`last_accepted`（最近通过检查的请求）、`last_probe`（`u8co-api` 最近一次带签名的健康检查）、`client`、`problem`（最近一次没有通过：`kind`、`time`、`skew`）。时间为 UTC，没有时为 `null`；`kind` 的取值见 [架构](architecture.md) 审计字段 `auth`。
- 账套维护接口（`accounts/*`）使用另一把密钥，不计入。

`--accounts`：

- 只读，取自运行目录下的缓存文件 `account-names.json`（不连接数据库，不登录 U8），需要管理员身份并指定 `--root`。
- 缓存文件由 U8 连接服务在真实登录后后台读取并按日刷新，也可在 `--login-check` 成功后立即更新；文件缺失或损坏时返回空列表。
- `--json` 时输出 `{"ok":true,"accounts":[{"acc":"801","name":"…"}]}`，按账套号升序排列；不加 `--json` 时每行输出一项（`801 示例账套`），为空时输出「暂无账套名称，U8 连接服务登录 U8 后自动读取」。

`--compat-report`：

- 生成[版本兼容性](compatibility.md#report)反馈用的 JSON 文件（UTF-8 带 BOM，不超过 60 KB），`--out` 须以 `.json` 结尾，已有同名文件时覆盖。内容见[报告内容](compatibility.md#报告内容)；不连接数据库，不登录 U8。
- 可带 `--root <运行目录>`：按其中 `config.json` 的 `u8Home` 查找 U8（`--u8-home` 优先），并做一轮与 `--check-compat` 相同的服务器侧探测写入 `compat_sections`。运行目录只对管理员开放，带 `--root` 时须以管理员身份运行。
- 可带 `--api-version <版本>`、`--manager-version <版本>`：记入报告的 `programs`，不是版本号写法的值记为 `null`。
- `--json` 时输出 `{"ok":true,"file":…}`。

`--u8-home`：

- 只用于 `--selftest`、`--check-signatures`、`--check-compat`、`--compat-accept`、`--dump-meta`、`--probe-host`、`--compat-report`。
- 服务和 `--check-config` 用 `config.json` 的 `u8Home`。
- `--selftest` 给了 `--root` 时，自检的临时目录建在该目录下，不用缺省运行目录。
- 两个兼容性自检命令不给时按 `<root>\config.json` 的 `u8Home`、`compatPatchVendors`。

用法：

```text
u8co-bridge.exe [--console|--selftest|--check-config|--check-signatures [--strict]
  |--check-compat [--strict]|--compat-accept [--note <备注>]|--dump-meta [--out <文件>]]
  [--root <目录>] [--service-name <名字>] [--u8-home <目录>]
u8co-bridge.exe [--probe-host|--login-check --acc <账套> --year <年度> --operator <操作员> [--date <日期>]
  |--set-access|--diagnose --out <文件.zip>|--errors --last <条数>|--peers|--accounts] [--json] [--root <目录>] [--u8-home <目录>]
u8co-bridge.exe --compat-report --out <文件.json> [--api-version <版本>] [--manager-version <版本>]
  [--json] [--root <目录>] [--u8-home <目录>]
u8co-bridge.exe --write-policy show|check|set [--confirm <项,项>] [--expect <SHA-256>|none] [--json] --root <目录>
u8co-bridge.exe --write-policy draft --freeze all|<账套,账套>|none [--reason <原因>] [--json] --root <目录>
u8co-bridge.exe --database show|test|clear [--expect <SHA-256>|none] [--json] --root <目录>
u8co-bridge.exe --database set [--force] [--expect <SHA-256>|none] [--json] --root <目录>
u8co-bridge.exe --database script [--user <登录名>] [--json] --root <目录>
u8co-bridge.exe --app-server show|test [--json] --root <目录>
u8co-bridge.exe --app-server set [--expect <SHA-256>|none] [--json] --root <目录>
```

### 安装脚本参数

`co/bridge/install.ps1`（64 位 Windows PowerShell 5.1 或 PowerShell 7，管理员）：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `-Root` | `%ProgramData%\U8Co\u8co` | 运行目录 |
| `-ServiceName` | `u8co` | 服务名。防火墙规则同名（分组 `U8Co`），显示名「U8 CO Bridge (服务名)」。同名服务已存在时，其可执行文件必须是 `<root>\bin\u8co-bridge.exe`，否则脚本停止 |
| `-U8Server` | 无 | 首次安装必填，写入 `u8Server` |
| `-AllowedClients` | 无 | 首次安装必填，写入 `allowedClients`，同时作为防火墙规则的远程地址。逗号或空白分隔 |
| `-AllowedAccounts` | 空 | 写入 `allowedAccounts`。不给时为空名单，服务能启动但拒绝所有账套（脚本会警告） |
| `-TestAccounts` | 空 | 写入 `testAccounts`，逗号或空白分隔，每项三位数字。第二级写入另需 `-EnableReplicatedWrites`（或 `config.json` 的 `enableReplicatedWrites`） |
| `-Port` | 18089 | 与 `-ListenHost` 组成 `listenPrefix` |
| `-ListenHost` | `+` | 同上 |
| `-MobilePush` | 不给 | 开关参数。给出时新 `config.json` 写 `"mobilePush": true`，否则写 `false` |
| `-EnableReplicatedWrites` | 不给 | 开关参数。给出时新 `config.json` 写 `"enableReplicatedWrites": true`；不给时不写这个键 |
| `-U8Home` | `C:\U8SOFT` | 写入 `u8Home`，按实际安装目录填写。已有 `config.json` 时以其中的 `u8Home` 为准，给出不一致的值时脚本停止 |
| `-ValidateOnly` | 不给 | 开关参数。只核对参数和本机环境，不改任何东西，不记日志 |
| `-Json` | 不给 | 开关参数。标准输出的最后一行是一个 JSON 对象，见「Windows 服务方式」的「脚本输出」 |

- 脚本把服务的失败动作设为「60 秒后重启、60 秒后重启、无操作」，一天后重置计数（`sc failure <服务名> reset= 86400 actions= restart/60000/restart/60000//`）。
- 看门狗和「登录状态不是 0 自愈」的第二步靠前两条重新拉起服务。
- 除 `-Root`、`-ServiceName`、`-U8Home` 外，参数仅在 `config.json` 尚不存在时生效。已有时脚本不覆盖，并逐个提示未生效的参数；修改配置请直接编辑 `config.json` 后重新执行脚本。
- 新建的 `config.json` 写 `"writePermission": "enforce"`；已有的 `config.json` 不改。
- `allowedClients` 为空或只有回环地址时脚本不建防火墙规则，端口不开放。
- 脚本拒绝写入 `u8Home` 之下的路径；U8 安装于非系统盘上时，整块盘均拒绝写入。

`uninstall.ps1`：

- `-Root`、`-ServiceName` 须与安装时相同。
- `-Port` 只在运行目录里没有 `config.json` 时用于拼出要删除的 urlacl；这时不给 `-Port` 就不删除 urlacl（缺省端口上登记的可能属于另一套安装），脚本给出警告。
- `-U8Home` 同样以 `config.json` 的 `u8Home` 为准。
- 只删除可执行文件为 `<root>\bin\u8co-bridge.exe` 的同名服务和分组为 `U8Co` 的同名防火墙规则。

## 2. API 服务

全部配置从环境变量读取，样例在 `api/.env.example`。共享密钥只从文件读取。

格式不正确的变量使进程启动失败。下列情况例外：进程照常启动，`/v1/co/*` 返回 503 `unavailable`，`/healthz` 报告 `"configured": false`。

- 桥地址、密钥缺失或不合法。
- `U8CO_BRIDGE_TIMEOUT`、`U8CO_BRIDGE_LONG_TIMEOUT`、`U8CO_CONCURRENCY`、`U8CO_CALLER_CONCURRENCY`、`U8CO_RPM` 不是整数（按 0 处理）或超出范围。

### 环境变量

**桥与超时**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_BRIDGE_URL` | 无，必须设置 | 桥的前缀，例如 `http://192.0.2.10:18089/u8co`。只收 `http` / `https`，路径必须是 `/u8co` |
| `U8CO_BRIDGE_SECRET_FILE` | 无，必须设置 | 共享密钥文件，内容为 64 位小写十六进制。权限要求见下文「密钥文件权限」 |
| `U8CO_ACCOUNT_OPS_SECRET_FILE` | 无 | 可选，测试账套维护（`/v1/co/accounts/*`）专用桥签名密钥文件。见下文「账套维护密钥」 |
| `U8CO_BRIDGE_TIMEOUT` | 90 | 读桥的超时（秒），至少 80（桥自身最多等 75 秒）。`reports/uap/run` 不低于 150 秒 |
| `U8CO_BRIDGE_LONG_TIMEOUT` | 1000 | 长时操作读桥的超时（秒）。见下文「长时操作超时」 |
| `U8CO_BRIDGE_ROUTES_FILE` | 无 | 可选，按账套分流的桥配置文件（JSON）。文件有任何问题时进程启动失败。见下文「按账套分流的桥」 |
| `U8CO_SHUTDOWN_GRACE` | 100 | 停机时等待在途请求的秒数。见下文「停机等待」 |

密钥文件权限：普通文件对属组或其他用户有任何权限（不是 0400 / 0600 这类）时拒绝使用，记一条警告并按未配置处理；`/run/secrets/` 下（docker secrets）不查权限。Windows 上见下文「Windows 上的文件权限」。

<a id="windows-acl"></a>

Windows 上的文件权限：`st_mode` 不反映 NTFS 权限，服务读文件的 DACL，规则同桥的 `secret.hex`。

- 适用于：桥密钥文件（含分流桥和账套维护的）、TLS 私钥和口令文件，以及事件服务的密钥、凭证、口令和推送签名密钥文件。
- 读权限只能给 SYSTEM、Administrators 和运行服务的账户；给了其他账户（含 Users、个人管理员账户）时按权限过宽处理，只给「更改权限」「取得所有权」也算。「所有者权限」按文件所有者判断。以别的账户离线检查 Windows 服务的配置时，环境变量 `U8CO_SERVICE_SID` 给出服务账户的 SID（一个 `S-1-5-80-…`，其他写法忽略），按运行服务的账户看待；由服务程序自动设置。
- 文件所有者始终能改 DACL，除上一条的「所有者权限」外不另查所有者：这些文件的所有者应是 Administrators、SYSTEM 或服务账户。
- 调用方密钥文件（`U8CO_KEYS_FILE`）只含散列，按写权限判断：其他账户有写、删除或改权限时拒绝使用。
- 收紧示例（管理员命令行）：`icacls <文件> /inheritance:r /grant:r *S-1-5-18:(F) *S-1-5-32-544:(F) "NT SERVICE\u8co-api:(R)"`。
- 授给服务账户的文件，管理员在控制台直接运行 `u8co-api` 时会被拒绝：运行账户不同。

账套维护密钥（`U8CO_ACCOUNT_OPS_SECRET_FILE`）：

- 格式与权限要求同 `U8CO_BRIDGE_SECRET_FILE`，须与桥的 `accountOps.secretFile` 一致。
- 未配置时所有 `/v1/co/accounts/*` 请求返回 503 `unavailable`（提示「未配置 U8CO_ACCOUNT_OPS_SECRET_FILE」），不回退 `U8CO_BRIDGE_SECRET_FILE`。

长时操作超时（`U8CO_BRIDGE_LONG_TIMEOUT`）：

- 适用于 `ia/post`、`ia/period_end`、`module` 为 `ia` 的 `openings/post`，以及 `module` 为 `ia` 或 `through` 为 `true` 的 `periods/close`。
- 须大于桥的等待时间 `iaCommandSeconds` + 60 秒（缺省 960）。
- 不写时取 1000 与 `U8CO_BRIDGE_TIMEOUT` 中的较大者；写了就不能小于 `U8CO_BRIDGE_TIMEOUT`，否则按未配置处理。
- API 前的反向代理对这几条路径的读超时也须放长。

停机等待（`U8CO_SHUTDOWN_GRACE`）：

- 即 uvicorn 的 `timeout_graceful_shutdown`，只在用 `u8co-api` 命令启动时生效。
- 要让在途的长时操作完成，设为不小于 `U8CO_BRIDGE_LONG_TIMEOUT`，并同步调整容器的停止宽限（compose 的 `stop_grace_period`）。
- 不是正整数时按 100 并记警告。

**账套与写入控制**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_ACCOUNTS` | 空 | 允许的账套，逗号分隔的三位数字。为空时所有业务调用返回 403 `account_not_allowed` |
| `U8CO_READONLY_ACCOUNTS` | 空 | 可选，只开放读取的账套。见下文「只读账套变量」 |
| `U8CO_READONLY_EXCEPTIONS` | 空 | 可选，只读例外（JSON 数组）。见下文「只读例外变量」 |
| `U8CO_WRITE_POLICY_FILE` | 无 | 可选，写入策略文件，与桥的 `writePolicyFile` 使用同一份 JSON。见下文「写入策略变量」 |
| `U8CO_ENABLED` | `1` | 设为 `0` 时 `/v1/co/*` 返回 404，用作总开关 |
| `U8CO_ALLOW_MIXED_RETURN_INVOICES` | `0` | 对应桥 `allowMixedReturnInvoices`：设为 `1` / `true` 后 API 才在蓝字销售发票路径放行负数量、在 `sale_return` 路径放行多来源 `sources` |
| `U8CO_MAX_LINES` | `500` | API 预检的单据行数上限（1 到 2000，须与桥 `maxLines` 一致）。设为非整数或超出范围时启动失败 |

只读账套变量（`U8CO_READONLY_ACCOUNTS`）：

- 写法同 `U8CO_ACCOUNTS`，每个账套都必须同时在 `U8CO_ACCOUNTS` 中，否则启动失败。
- 这些账套的写路由（含 `dry_run` 预演、带 `Idempotency-Key` 的重试、`intercompany/generate_buyer` 的买方）一律返回 403 `account_read_only`。
- 在调桥和写入策略之前判定，不重放幂等结果，不带 `Retry-After`；读路由、经营管理查询不受影响。
- 与桥的 `readOnlyAccounts` 相互独立，建议两侧同时配置。见第 3 节「只读账套」。
- `/v1/co/health` 的 `api_read_only_accounts` 列出本值（未配置时省略），`read_only_accounts` 是桥报告的列表。

只读例外变量（`U8CO_READONLY_EXCEPTIONS`）：

- 与桥的 `readOnlyExceptions` 使用同一份内容；账套必须是 `U8CO_READONLY_ACCOUNTS` 的子集。
- 内容不合规则时进程启动失败。在写入策略之前判定。
- `/v1/co/health` 的 `api_read_only_exceptions` 列出本服务摘要（未配置时省略），`read_only_exceptions` 透传桥的摘要。
- 撤回：去掉本变量并重启。见第 3 节「只读例外」。

写入策略变量（`U8CO_WRITE_POLICY_FILE`，格式见第 3 节「写入策略」）：

- API 在调桥之前判定冻结、时段、放行规则、操作员、行数和金额上限；限额和许可保护只在桥上。
- 设置后文件不存在或无效时所有写入返回 503 `write_policy_unavailable`；无效的新内容不替换上一份有效内容。
- 文件不超过 1 MiB。判定或健康检查时距上次读取超过 `reloadSeconds` 即按内容哈希重读，不必重启。
- 时段按 `U8CO_TIMEZONE`。

**限流**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_RPM` | 30 | 每个调用方每分钟的大约次数。调用方按「信任项 `name` + 客户端」区分，客户端依次取令牌的 `azp`、`client_id`、`sub`；调用方密钥只按 `name`。健康检查不计入 |
| `U8CO_CONCURRENCY` | 8 | 全体同时在途请求的上限 |
| `U8CO_CALLER_CONCURRENCY` | 4 | 每个调用方（同上）同时在途请求的上限 |

**认证与审计**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_KEYS_FILE` | 无 | 调用方密钥文件，见 [调用方认证](authentication.md#caller-keys)。不设置时不接受调用方密钥；设置后文件不存在或无效时启动失败 |
| `U8CO_TRUST_FILE` | `/config/u8co-trust.json`（Windows：`%ProgramData%\U8Co\api\config\u8co-trust.json`） | 信任配置文件，见 [调用方认证](authentication.md#oidc)。缺省路径的文件不存在时跳过；显式设置但文件不存在时启动失败。改动自动生效 |
| `U8CO_OIDC_*` | 无 | 单发行者的简写，见下文 |
| `U8CO_JWT_LEEWAY` | 60 | 校验 `exp` / `nbf` 的时钟偏差（秒），0 到 300 |
| `U8CO_USER_HEADER` | `X-U8co-User` | 可选的终端用户标识头（UUID），只记审计，不参与授权。见下文「终端用户标识头」 |
| `U8CO_AUDIT_LOG` | `stdout` | 审计输出：`stdout`、`stderr`、`off`，或一个绝对路径 |
| `U8CO_AUDIT_DIR` | 空（不写） | 审计按日文件的目录（绝对路径）。见下文「审计按日文件」 |
| `U8CO_AUDIT_RETENTION_DAYS` | 180 | `U8CO_AUDIT_DIR` 下压缩文件的保留天数，1 到 3660；不是整数或越界时启动失败 |

单发行者简写：设置了 `U8CO_OIDC_ISSUER` 和 `U8CO_OIDC_AUDIENCE` 即相当于多一条信任项，与信任文件中的项合并。其余变量对应信任项的同名键：

- `U8CO_OIDC_JWKS_URL`、`U8CO_OIDC_NAME`（缺省 `default`）、`U8CO_OIDC_ALGORITHMS`。
- `U8CO_OIDC_WRITE_CLAIM`、`U8CO_OIDC_READ_CLAIM`、`U8CO_OIDC_WRITE_SCOPE`、`U8CO_OIDC_READ_SCOPE`。
- `U8CO_OIDC_ACCOUNTS_CLAIM`、`U8CO_OIDC_MGMT_CLAIM`、`U8CO_OIDC_MGMT_SCOPE`。
- `U8CO_OIDC_WRITE_ROLE`、`U8CO_OIDC_READ_ROLE`、`U8CO_OIDC_MGMT_ROLE`、`U8CO_OIDC_ROLES_CLAIM`。
- `U8CO_OIDC_ALLOW_INSECURE_HTTP`（取 `1` / `true` / `yes` / `on` 为真）。

终端用户标识头：只对信任项设置了 `on_behalf_header: true` 的调用方生效；其余令牌有 `sub` 时审计的终端用户就是 `sub`，该头被忽略。

审计按日文件（`U8CO_AUDIT_DIR`）：

- 每条审计行另追加到 `audit-YYYY-MM-DD.jsonl`（日期取 `U8CO_TIMEZONE` 的本地日），与 `U8CO_AUDIT_LOG` 互不影响。
- 目录不存在时创建（0750，文件 0640）。
- 换日和启动时把更早的 `.jsonl` 压成 `.jsonl.gz`，并删除文件名日期早于保留天数的 `audit-*.jsonl.gz`，其他文件不动。
- 写入失败不影响请求，向标准错误报告（每分钟最多一条）。
- 容器内的目录须挂卷并让 uid 10001 可写。

**调用统计**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_STATS_DB` | 无（停用） | 调用统计的 SQLite 库文件，绝对路径；不设或写 `off` 时停用。相对路径使进程启动失败；目录不可写只使统计降级。见下文「调用统计」 |
| `U8CO_STATS_FLUSH_SECONDS` | 30 | 落库间隔（秒），1 到 3600 |
| `U8CO_STATS_RETENTION_DAYS` | 400 | 保留天数，1 到 3660，更早的数据每天清理 |

**其他**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TIMEZONE` | `+08:00` | U8 服务器所在时区。见下文「时区变量」 |
| `U8CO_IC_MAP_FILE` | 无 | 可选，公司间对照文件，见下文「公司间对照」。不设置时公司间接口和多账套合并返回 404 `ic_not_configured`；文件有任何问题时启动失败 |
| `U8CO_MGMT_LINES_FILE` | 无 | 可选，经营管理利润表的行定义，见下文「利润表行定义」。不设置时用内置通用定义；文件有任何问题时启动失败 |
| `U8CO_MGMT_BS_LINES_FILE` | 无 | 可选，经营管理资产负债表的行定义，见下文「资产负债表行定义」。不设置时用内置通用定义；文件有任何问题时启动失败 |
| `U8CO_DOCS_URL` | 无 | 可选，文档站点根地址（绝对的 `http` / `https` 地址，例如 `https://docs.example.com/u8co/`）。见下文「文档链接」 |
| `U8CO_API_HOST`、`U8CO_API_PORT` | `0.0.0.0`、`8080` | `u8co-api` 启动命令的监听地址。只给本机程序用时设 `127.0.0.1`；对外监听时用 [HTTPS](#https) 或反向代理 |

时区变量（`U8CO_TIMEZONE`）：

- 固定偏移 `+HH:MM` / `-HH:MM`，或 IANA 时区名（如 `America/New_York`，按日期取偏移，含夏令时；需要系统有 tzdata，Windows 上随依赖安装）。
- 无法识别时启动失败。
- 用于计算缺省登录日期 `date`，以及 API 侧写入策略的时段和禁写日期；不看容器的 `TZ`。

文档链接（`U8CO_DOCS_URL`）：

- 设置后 `/v1/openapi.json` 的文档链接换成以它开头的绝对地址，包括整份文档和各操作的 `externalDocs`、说明末行的「文档：」、按类型请求体分支的链接。
- 不设置时是相对站点根的地址；离线导出（`openapi_export`）始终是相对地址。
- 不是 `http` / `https` 地址时启动失败。

以下属于桥协议，不是配置（见 [架构](architecture.md)）：桥的路径 `/u8co`，密钥派生标签 `u8co/v1/mac`、`u8co/v1/enc`，请求头 `X-U8co-Ts`、`X-U8co-Nonce`、`X-U8co-Sig`。

<a id="https"></a>

### HTTPS

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TLS_CERT_FILE` | 空（明文 HTTP） | PEM 证书文件，服务器证书在前，后面可接中间证书 |
| `U8CO_TLS_KEY_FILE` | 空 | PEM 私钥文件，权限要求同密钥文件（见上文） |
| `U8CO_TLS_KEY_PASSWORD_FILE` | 空 | 可选，私钥口令文件（UTF-8，末尾换行不算），权限要求同密钥文件（见上文） |

- 证书和私钥要同时设。读不到、权限过宽、私钥与证书不匹配、证书已过期时进程启动失败。
- 设置后同一端口只说 HTTPS。换证书后重启服务。
- 证书 30 天内到期时 `/healthz` 带 `tls_cert: "expiring"` 和 `tls_cert_expires_at`；运行中到期时为 `expired`。
- `python -m u8co_api.healthcheck` 访问监听地址（监听全部地址时为本机回环）；设置了 `U8CO_TLS_CERT_FILE` 时用 HTTPS，不校验证书。
- 手上是 PFX（`.pfx` / `.p12`）时转换一次：`u8co-api tls import-pfx server.pfx --cert server.crt --key server.key --password-file pfx.pass`。
  - `--cert`、`--key` 缺省取上面两个变量；`--password-file -` 从标准输入读口令；口令不能写在命令行上。
  - 覆盖已有文件，输出的私钥不加密。POSIX 上两个文件权限 0600；使用 root 执行时属主沿用原文件（新文件沿用目录），原文件属于其他用户而当前用户无法更改属主时失败。
  - Windows 上关闭继承，只给 SYSTEM、Administrators（非管理员运行时另加当前账户）；服务账户用 `--read-account "NT SERVICE\u8co-api"` 授读权限。

### Windows 服务方式

`api/windows/` 下的脚本把 API 服务装成 Windows 服务（64 位 Windows Server 2012 R2 及以上、Windows 8.1 及以上）。脚本在 64 位的 Windows PowerShell 5.1 和 PowerShell 7 上运行，需要管理员，可重复执行。安装步骤见 [用脚本安装](manual-install.md#api-windows)。

离线包（`build-payload.ps1` 生成）自带运行所需的全部组件，安装时不下载：

- Python：[python-build-standalone](https://github.com/astral-sh/python-build-standalone) 的固定版本（`api/windows/payload.lock.json`，按 SHA-256 核对），去掉 tcl/tk、IDLE、测试、编译用文件和 pip。
- Universal CRT：`ucrtbase.dll`、`api-ms-win-crt-*.dll`，取自构建机 Windows SDK 的可再发行目录；`version.json` 列出版本和每个文件的 SHA-256。Windows 10 起系统用自己的那份。
- `api/uv.lock` 和 `events/uv.lock` 锁定的依赖、API 服务和事件推送服务、两个宿主程序和各部分的许可文件。
- 生成时检查包内程序引入的系统函数在 Server 2012 R2 上都有。升级 Python 或依赖后按检查结果重新生成 `system-imports.txt`。

运行目录 `<root>` 缺省 `%ProgramData%\U8Co\api`，除下表外只有 SYSTEM 和 Administrators 能访问。服务以虚拟账户 `NT SERVICE\<服务名>` 登录：

| 目录 | 内容 | 服务账户权限 |
| --- | --- | --- |
| `app\` | 宿主程序 `u8co-api-service.exe`、自带的 Python、Universal CRT 和依赖、许可文件 | 读取和执行 |
| `config\` | `api.env`、`bridge-secret.hex`（桥共享密钥的副本）、`u8co-trust.json`、HTTPS 证书和私钥 | 读取 |
| `keys\` | 调用方密钥文件 `caller-keys.json` | 读取 |
| `data\` | 调用统计 `stats.db` | 修改 |
| `logs\` | 服务日志 `service-yyyyMMdd.log`、审计 `audit\` | 修改 |

`api.env` 是唯一的设置来源：UTF-8，一行一个 `名称=值`，`#` 开头为注释，值不加引号。

- 名称就是本节的环境变量；另可写 `HTTP_PROXY`、`HTTPS_PROXY`、`NO_PROXY`、`SSL_CERT_FILE`、`SSL_CERT_DIR`。
- 系统环境里的 `U8CO_*` 和 `PYTHON*` 不生效。
- `U8CO_SERVICE_LOG_DAYS`（缺省 30，1 到 3660）只由宿主程序使用：服务日志的保留天数。
- 修改后重启服务。

宿主程序 `u8co-api-service.exe`：

| 命令 | 作用 | 退出码 |
| --- | --- | --- |
| `--root <目录> [--service-name <服务名>] --check-config [--json] [--skip-tls]` | 检查 `api.env` 的写法、端口和文件路径，再按服务启动时的规则核对全部设置；私密文件允许该服务的账户读取（服务名缺省 `u8co-api`）。`--skip-tls` 不核对 `U8CO_TLS_*`。`--json` 的结果字段与桥的相同 | 0；3 不通过 |
| `--root <目录> --health` | 访问正在运行的服务的 `/healthz`，并输出应答 | 0；1 |
| `--root <目录> --get-settings` | 以一行 JSON 输出全部设置 | 0；3 |
| `--root <目录> [--service-name <服务名>] --set-settings` | 从标准输入读 JSON 对象（值为 `null` 是删除），按 `--check-config` 检查通过后写入，注释保留 | 0；3 |
| `--root <目录> --run <参数...>` | 用 `api.env` 的设置执行 `u8co-api <参数...>`，例如 `--run keys list` | 该命令的退出码 |
| `--root <目录> --console [--stop-event <名字>]` | 前台运行，Ctrl+C 或指定的事件停止 | 0；5 进程自行结束；6 超时强制结束 |
| `--version` | 离线包的版本号 | 0；3 |
| `--selftest` | 自检 | 0；1 |

另有退出码 2（参数错误）和 4（Python 启动失败）。停止服务时先等在途请求，最多 `U8CO_SHUTDOWN_GRACE` 加 10 秒，之后强制结束。Python 自行结束时服务按失败处理，60 秒后重启，一天内最多两次。

`install-api.ps1`：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `-Root`、`-ServiceName`、`-Port` | 见上、`u8co-api`、18090 | 同一台计算机装第二套时三个都要不同 |
| `-Payload` | `api\windows\out\payload` | 离线包目录，逐个文件核对 SHA-256 |
| `-BridgeRoot` | `%ProgramData%\U8Co\u8co` | 本机桥的运行目录 |
| `-BridgeUrl`、`-BridgeSecretFile` | 取自本机桥 | 桥位于其他计算机时必填。`-BridgeSecretFile:-` 从标准输入读一行 |
| `-AllowedAccounts`、`-ReadOnlyAccounts` | 取自本机桥 | 写入 `U8CO_ACCOUNTS`、`U8CO_READONLY_ACCOUNTS` |
| `-ListenAddress` | `127.0.0.1` | `0.0.0.0` 必须同时配置 HTTPS 证书 |
| `-AllowedClients` | 无 | 防火墙放行的来源 IP。没有 HTTPS 证书时拒绝；重新执行时未指定则保留现有规则 |
| `-TlsCertFile`、`-TlsKeyFile`、`-TlsKeyPasswordFile` | 无 | PEM 证书和私钥，复制到 `config\` |
| `-TlsPfx`、`-TlsPfxPasswordFile` | 无 | PFX 证书，转换为 PEM。`-TlsPfxPasswordFile:-` 从标准输入读口令 |
| `-KeyName`、`-KeyAccounts`、`-KeyPermissions` | 无、无、`read` | 尚未配置调用方密钥时创建首个密钥；账套为 `all` 或名单，权限取自 `read`、`write`、`mgmt` |
| `-U8Home` | 取自本机桥 | 脚本拒绝写入的 U8 目录 |
| `-ValidateOnly` | 不给 | 开关参数。只做与安装相同的核对，不改任何东西，不记日志。已安装时也核对现有的 `api.env`；同时更换证书时只跳过现有的证书 |
| `-BridgeLater` | 不给 | 开关参数，仅与 `-ValidateOnly` 配合使用：本机桥随后安装，当前不读取其地址、账套和密钥 |

- `api.env` 已存在时不覆盖，仅提示未生效的参数；证书参数每次均生效（续期即重新执行）。
- 更新、`rotate-secret.ps1` 和 `restore-config.ps1` 均按 `api.env` 的 `U8CO_BRIDGE_SECRET_FILE` 查找共享密钥文件；未设置该项时，在停止服务前拒绝。
- 任一步失败时，恢复原程序、设置和证书；首次安装则撤回刚登记的服务和写入的设置。

其他脚本：

- `set-access.ps1`、`set-policy.ps1`、`rotate-secret.ps1`、`backup-config.ps1`、`restore-config.ps1` 的 `-Root`、`-BridgeRoot`（后三个另有事件推送服务的 `-EventsRoot`）写 `none` 表示本机没有安装这一侧，脚本不到缺省目录查找，也不改那里的服务。
- `uninstall-api.ps1`：删除服务、防火墙规则和 `app\`，其余目录保留。服务没能删除时程序放回原处，可以重新执行。
- `rotate-secret.ps1`：更换桥与 API 之间的共享密钥；本机事件推送服务使用同一密钥时一并更换，桥位于其他计算机而本机仅有事件推送服务时使用 `-Target Events -SecretFile <文件>`。两者位于同一计算机时一次完成；分开安装时须先在桥所在计算机执行 `-Target Bridge`，再在 API 所在计算机执行 `-Target Api -SecretFile <文件>`。失败时恢复原密钥。其他直接调用桥的客户端亦须更新为新密钥。
- `set-access.ps1`：一次性修改账套（`-Accounts`、`-ReadOnlyAccounts`，只读改为可写须写入 `-MakeWritable`）、桥的调用方（`-BridgeClients`）、写入前的功能权限检查（`-WritePermission off|log|enforce`）、API 的监听范围（`-ListenScope Local|Network`）和调用方（`-ApiClients`），同步双方配置和防火墙并重启服务。未指定的项不作修改，`none` 为清空，失败时全部恢复。新账套名单与保留的分流路由、只读例外冲突时拒绝，不写入。
- `set-policy.ps1`：将写入策略应用于桥和 API 服务，以及冻结、解除、回退。见第 3 节「修改策略」。

脚本输出：加 `-Json` 时标准输出的最后一行是一个纯 ASCII 的 JSON 对象。成功为 `{"ok":true,"action":…,"service":…,"warnings":[…],…}`，失败为 `{"ok":false,"error":{"code":…,"message":…},…}`。退出码 0 成功，1 失败，3 表示服务已装好但没有创建调用方密钥。

组策略规定了脚本执行策略时，`-ExecutionPolicy Bypass` 不起作用，要由管理员放行这些脚本。组策略改过「作为服务登录」时，要包含 `NT SERVICE\ALL SERVICES`。

### 按账套分流的桥

同一台 U8 服务器上可以安装多个桥实例（各自的服务名、端口、`config.json` 和 `secret.hex`），例如按账套分开。`U8CO_BRIDGE_ROUTES_FILE` 指定哪些账套走哪个桥。

未列出的账套和不带账套的调用（`/v1/co/health`、`/v1/co/meta`）走缺省桥 `U8CO_BRIDGE_URL`。

```json
{
  "routes": [
    {
      "accounts": ["998"],
      "url": "http://203.0.113.10:18100/u8co",
      "secret_file": "/run/secrets/u8co_bridge_secret_998",
      "timeout": 90
    },
    {
      "accounts": ["802", "803"],
      "url": "http://203.0.113.10:18101/u8co",
      "secret_file": "/etc/u8co/bridge-802.secret"
    }
  ]
}
```

| 键 | 必填 | 说明 |
| --- | --- | --- |
| `routes` | 是 | 顶层只有这一个键，值为数组 |
| `accounts` | 是 | 该桥服务的账套号，三位数字的字符串，非空。一个账套只能出现在一条路由中 |
| `url` | 是 | 桥的前缀，规则同 `U8CO_BRIDGE_URL`：`http(s)://主机[:端口]/u8co` |
| `secret_file` | 是 | 该桥的共享密钥文件，格式和权限要求同 `U8CO_BRIDGE_SECRET_FILE`。相对路径以环境变量 `U8CO_RUNTIME_ROOT` 指定的目录为准（Windows 服务自动传入运行目录），没设时以工作目录为准 |
| `timeout` | 否 | 读桥的超时（秒），不小于 80；不写时沿用 `U8CO_BRIDGE_TIMEOUT`。长时操作的超时取 `U8CO_BRIDGE_LONG_TIMEOUT` 与本值中的较大者 |

校验与授权：

- 存在未识别的键、缺必填键、账套号格式不正确或重复、地址不合法、密钥文件无法读取 / 内容无效 / 权限过宽、`timeout` 不合法时，进程启动失败。
- 错误信息指出路由序号（`routes[序号]`，从 0 起），不含密钥内容。不会退回缺省桥。文件不超过 64 KiB。
- 分流不放宽授权：路由中的账套必须同时在 `U8CO_ACCOUNTS` 中（否则启动失败）。
- 令牌配置了账套声明时声明中也须有该账套；分流桥自己的 `allowedAccounts` 同样须包含它。
- 缺省桥未配置好（`/healthz` 的 `configured` 为 `false`）时整个 `/v1/co/*` 返回 503，分流桥也不使用。

密钥：

- 每个桥使用独立的共享密钥，不要共用密钥文件。
- 密钥文件属主设为运行用户、权限 0600 或 0400，或挂载为 docker secrets。
- 分流文件本身不含密钥，但不应让其他用户可写。

运行行为：

- 幂等记录按桥隔离：`Idempotency-Key` 重放和 `idempotency/get` 都落到服务该账套的桥。
- 把账套迁到另一个桥后旧记录查不到，带同一个键重试会再执行一次；迁移前先确认没有待重试的写请求。
- 不同桥上的两个账套使用同一个键不会被识别为重复，调用方不要跨账套复用幂等键。
- `/v1/co/meta` 总是读缺省桥；分流桥版本不同时，以 `/v1/co/health` 的 `routes[].version` 为准。
- 审计行的 `bridge` 字段记录服务该次调用的桥：`default` 或 `routes[序号]`；未访问桥的请求为 `null`。

健康检查：

- `/v1/co/health` 顶层只描述缺省桥。配置了分流时多一个 `routes` 数组，每个分流桥一项。
- 每项含 `route`、`accounts`、`ok`、`bridge`；可用时带 `version`、`write_policy`、`replicated_writes`，不可用时带错误码 `error`。
- 缺省桥和分流桥并行探测，缺省桥的读取超时取 `U8CO_BRIDGE_TIMEOUT`。
- 分流桥每个读取超时 8 秒（建连 5 秒），分流桥合计最多等 10 秒，超时记 `ok: false`、`error: "unavailable"`。
- 某个分流桥不可用不影响整体状态码。
- 顶层和每项的 `bridge` 是连接状态，取值同 `/healthz`。桥可达但拒绝本服务的请求时为 `refused`，状态码仍为 200，`ok` 仍为 `true`。
- 无需令牌的 `/healthz` 另有 `bridge_routes`（分流桥个数，不列账套号）。
- 已配置时 `/healthz` 还有 `bridge`（与缺省桥的连接：`pending`、`ok`、`refused`、`unhealthy`、`unreachable`）和 `bridge_checked_at`；后台每 30 秒探测一次，请求本身不访问桥。状态改变时服务日志记一行，写明处理办法。

### 公司间对照

`U8CO_IC_MAP_FILE` 指向一份 JSON，说明哪些账套属于同一组公司、各公司在对方账套中的客户 / 供应商编码、哪些存货和科目是「同一个」，以及合并时的抵销规则。

公司间对账、多账套汇总和合并、经营管理查询的合并依赖它（见 [多账套与公司间](ref/reports/group.md)、[经营管理查询](ref/reports/mgmt.md)）。

文件含站点的往来单位编码和科目，应放在仓库之外，不要提交。示例（账套和编码均为占位）：

```json
{
  "groups": [
    {
      "id": "grp1",
      "accounts": ["801", "802", "803"],
      "names": { "801": "甲公司", "802": "乙公司", "803": "丙公司" },
      "as_customer": { "801": { "802": "C900001", "803": "C900002" }, "802": { "801": "C900003" } },
      "as_vendor": { "802": { "801": "S900001" }, "803": { "801": "S900002" } },
      "inventory": [
        { "id": "inv1", "codes": { "801": "A901", "802": "A901" } },
        { "id": "inv2", "codes": { "801": "INV0021", "803": "INV0031" }, "match": "qty_date" }
      ],
      "gl": [
        { "logical": "ic_ar", "codes": { "801": "112201" } },
        { "logical": "ic_ap", "codes": { "802": "220201" } }
      ],
      "elim": [
        { "rule": "ar_ap", "pairs": [ { "ar": ["801", "ic_ar", "C900001"], "ap": ["802", "ic_ap", "S900001"] } ] },
        { "rule": "rev_cogs", "seller": "801", "buyer": "802", "revenue_source": "sales_to_customer", "cost_source": "ia_to_customer" }
      ]
    }
  ]
}
```

| 键 | 说明 |
| --- | --- |
| `groups` | 顶层只有这一个键，非空数组。组 `id` 不能重复，一个账套只能属于一个组。请求中的账套必须都在同一组（否则 400 `ic_group_mismatch`） |
| `id` | 组名，`[A-Za-z0-9_-]`，1 到 40 个字符 |
| `accounts` | 本组的账套，至少 2 个，三位数字，不重复 |
| `names` | 可选，`{账套: 公司名}`（1 到 60 个字符），用于响应的 `accounts[].name`、汇总的 `totals[].name`；未写时用账套号 |
| `as_customer` / `as_vendor` | 可选，`{所在账套 x: {公司账套 y: 编码}}`：账套 x 中代表公司 y 的客户（供应商）编码。x、y 都在本组且不相同，同一个 x 下编码不能重复 |
| `inventory` | 可选，`[{id, codes, match}]`，见下文「存货对照」 |
| `gl` | 可选，`[{logical, codes}]`：逻辑科目（`[a-z0-9_]`，1 到 40 个字符）在各账套的科目编码（1 到 20 位数字）。按编码精确匹配，不按前缀 |
| `elim` | 可选，合并抵销规则，见下文「抵销规则」 |

存货对照（`inventory`）：

- `codes` 是各账套中「同一存货」的编码。
- `match` 为 `code`（缺省，对账时同存货、同数量按日期窗口配对）或 `qty_date`（只认数量和同一日期）。
- `id` 不能重复，同一账套的同一编码只能出现一次。

抵销规则（`elim`）有两种。

`{"rule": "ar_ap", "pairs": [{ar, ap}]}`，用于 `reports/consolidation` 的往来抵销：

- `ar`、`ap` 各为 `[账套, 逻辑科目, 往来单位编码]`。
- 逻辑科目须在 `gl` 中有该账套的编码；往来单位编码须与 `as_customer` / `as_vendor` 一致。

`{"rule": "rev_cogs", seller, buyer, revenue_source, cost_source}`（全部必填）：经营管理利润表合并时从营业收入、营业成本中减去 seller 卖给 buyer 的部分。同一对 seller → buyer 只能有一条。

| 字段 | 取值 |
| --- | --- |
| `revenue_source` | `sales_to_customer`（seller 按 buyer 这个客户的销售统计）或 `gl_revenue_all`（seller 的全部营业收入） |
| `cost_source` | `ia_to_customer`（按客户的销售成本）或 `gl_cogs_all`（全部营业成本） |

按客户取数时 `as_customer[seller][buyer]` 必须存在。

校验与生效：

- 任何一层存在未识别的键、缺必填键、编码格式不正确或重复，进程启动失败（`U8CO_IC_MAP_FILE: <原因>`）。
- 文件不超过 256 KiB，UTF-8。不与 `U8CO_ACCOUNTS` 交叉校验：对照中有、白名单中没有的账套照样不能调用。
- 对照不放宽授权：公司间和经营管理接口要求请求中的每个账套都通过账套白名单和令牌的账套声明，有一个不通过即整体 403。
- 修改后须重启 API。

### 利润表行定义

经营管理利润表（`/v1/co/mgmt/pnl`）把损益科目的发生额归入利润表各行。不设置 `U8CO_MGMT_LINES_FILE` 时使用内置的通用定义，按 2007 年企业会计准则的一级科目前缀：

| `id` | 行 | 科目前缀 | 方向 |
| --- | --- | --- | --- |
| `revenue` | 营业收入 | 6001、6051 | 收入（贷减借） |
| `cogs` | 营业成本 | 6401、6402 | 费用（借减贷） |
| `tax` | 税金及附加 | 6403 | 费用 |
| `selling` | 销售费用 | 6601 | 费用 |
| `admin` | 管理费用 | 6602 | 费用 |
| `finance` | 财务费用 | 6603 | 费用 |
| `impairment` | 资产减值损失 | 6701、6702 | 费用 |
| `fair_value` | 公允价值变动收益 | 6101 | 收入 |
| `invest` | 投资收益 | 6111 | 收入 |
| `other_gain` | 其他收益 | 6117、6115 | 收入 |
| `nonop_in` | 营业外收入 | 6301 | 收入 |
| `nonop_out` | 营业外支出 | 6711 | 费用 |
| `income_tax` | 所得税费用 | 6801 | 费用 |

派生行按下列公式计算：

| `id` | 行 | 公式 |
| --- | --- | --- |
| `gross_profit` | 毛利 | 营业收入 − 营业成本 |
| `operating_profit` | 营业利润 | 毛利 + 公允价值变动收益 + 投资收益 + 其他收益 − 税金及附加 − 销售费用 − 管理费用 − 财务费用 − 资产减值损失 |
| `total_profit` | 利润总额 | 营业利润 + 营业外收入 − 营业外支出 |
| `net_profit` | 净利润 | 利润总额 − 所得税费用 |

科目表与此不同的账套须在站点文件中写自己的定义，例如在 6602 下级自设 660201 研发费用、660202 财务费用，或使用小企业会计准则的 5 字头科目：

```json
{
  "version": 1,
  "lines": [
    { "id": "revenue", "name": "营业收入", "codes": { "*": ["6001", "6051"] }, "sign": "income" },
    { "id": "cogs", "name": "营业成本", "codes": { "*": ["6401", "6402"] }, "sign": "expense" },
    { "id": "rd", "name": "研发费用", "codes": { "*": ["660201"], "803": ["66029001"] }, "sign": "expense" },
    { "id": "finance", "name": "财务费用", "codes": { "*": ["660202"] }, "sign": "expense" }
  ],
  "derived": [
    { "id": "gross_profit", "name": "毛利", "plus": ["revenue"], "minus": ["cogs"] },
    { "id": "net_profit", "name": "净利润", "plus": ["gross_profit"], "minus": ["rd", "finance"] }
  ]
}
```

- 顶层是 `version`（`1`）、`lines`、`derived`（这三项必填）和可选的 `first_level`，其他键无效。
- 文件不超过 64 KiB，UTF-8；有任何问题时进程启动失败（`U8CO_MGMT_LINES_FILE: <原因>`）。修改后须重启 API。

`lines`：1 到 60 项，每项恰好 `{id, name, codes, sign}`。

| 字段 | 规则 |
| --- | --- |
| `id` | `[a-z][a-z0-9_]`（不超过 40 个字符），不重复；必须有 `revenue` 和 `cogs` |
| `name` | 1 到 40 个字符 |
| `sign` | `income`（贷减借）或 `expense`（借减贷） |
| `codes` | 键为 `"*"`（各账套缺省）或三位账套号，值为科目前缀（1 到 20 位数字）列表；账套自己的列表整体替换 `"*"` 的列表 |

其他规则：

- 科目按前缀匹配（`6001` 匹配 `600101`）。一个科目可以命中多行，每行都计入，因此一行可以是另一行的「其中」项。
- 未命中任何行的损益科目列在响应的 `unmapped` 中并给出提醒。
- `derived`：0 到 60 项，`{id, name, plus, minus}`，`plus` 非空，只能引用前面已定义的行或派生行，按顺序计算。
- 毛利率、净利率依赖 `gross_profit`、`net_profit` 这两个 `id`，缺少时这两个比率为 null。
- `first_level`：账套的一级科目编码长度，1 到 10 的整数，缺省 4。
- 取数粒度：`first_level` 为 4 且前缀都不超过 4 位时按一级科目（`prefix4`，科目前 4 位）取数；有超过 `first_level` 的前缀，或 `first_level` 不是 4 时，按末级科目（`leaf`）取数。

### 资产负债表行定义

经营管理资产负债表（`/v1/co/mgmt/bs`，财务比率 `mgmt/ratios` 也用它）把科目余额归入资产负债表各行。

不设置 `U8CO_MGMT_BS_LINES_FILE` 时使用内置的通用定义，按 2007 年企业会计准则的一级科目前缀（资产类借减贷，负债和所有者权益类贷减借）：

**流动资产 `current_asset`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `cash` | 货币资金 | 1001、1002、1012 |
| `trading_assets` | 交易性金融资产 | 1101 |
| `notes_receivable` | 应收票据 | 1121 |
| `accounts_receivable` | 应收账款 | 1122、1231 |
| `prepayments` | 预付款项 | 1123 |
| `other_receivables` | 其他应收款 | 1221、1131、1132 |
| `inventory` | 存货 | 1401–1408、1411、1421、1471、5001、5101、5201、5401、5402、5403 |
| `other_current_assets` | 其他流动资产 | 1901 |

**非流动资产 `noncurrent_asset`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `held_to_maturity` | 持有至到期投资 | 1501、1502 |
| `available_for_sale` | 可供出售金融资产 | 1503 |
| `long_term_receivables` | 长期应收款 | 1531、1532 |
| `long_term_equity_investment` | 长期股权投资 | 1511、1512 |
| `investment_property` | 投资性房地产 | 1521 |
| `fixed_assets` | 固定资产 | 1601、1602、1603、1606 |
| `construction_in_progress` | 在建工程 | 1604、1605 |
| `biological_assets` | 生产性生物资产 | 1621、1622 |
| `intangible_assets` | 无形资产 | 1701、1702、1703 |
| `development` | 开发支出 | 5301 |
| `goodwill` | 商誉 | 1711 |
| `long_term_prepaid` | 长期待摊费用 | 1801 |
| `deferred_tax_assets` | 递延所得税资产 | 1811 |

**流动负债 `current_liability`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `short_term_loans` | 短期借款 | 2001 |
| `trading_liabilities` | 交易性金融负债 | 2101 |
| `notes_payable` | 应付票据 | 2201 |
| `accounts_payable` | 应付账款 | 2202 |
| `advances_from_customers` | 预收款项 | 2203 |
| `payroll_payable` | 应付职工薪酬 | 2211 |
| `taxes_payable` | 应交税费 | 2221 |
| `other_payables` | 其他应付款 | 2241、2231、2232 |

**非流动负债 `noncurrent_liability`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `long_term_loans` | 长期借款 | 2501 |
| `bonds_payable` | 应付债券 | 2502 |
| `long_term_payables` | 长期应付款 | 2701、2702、2711 |
| `provisions` | 预计负债 | 2801 |
| `deferred_income` | 递延收益 | 2401 |
| `deferred_tax_liabilities` | 递延所得税负债 | 2901 |

**所有者权益 `equity`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `paid_in_capital` | 实收资本（或股本） | 4001 |
| `capital_reserve` | 资本公积 | 4002 |
| `treasury_stock` | 库存股（贷减借，通常为负数） | 4201 |
| `surplus_reserve` | 盈余公积 | 4101、4102 |
| `retained` | 未分配利润 | 4103、4104、6 |

归行规则：

- 备抵科目（坏账准备、累计折旧、减值准备、累计摊销）在所抵减的资产行里。
- `retained` 含全部损益科目（前缀 `6`），期末没有结转的本年损益也计入，结转前报表照样平衡。
- 没有命中任何行、有余额的科目列在响应的 `unmapped`，并在 `warnings` 里列出。
- 未归类科目按科目编码首位归入未归类行，报表照样平衡；可用行定义文件的 `unclassified` 改写，或明确归类。

缺省对应关系：

| 首位 | 归入 |
| --- | --- |
| 1、5 | 「其他资产（未归类）」`unclassified_assets`（非流动资产） |
| 2 | 「其他负债（未归类）」`unclassified_liabilities`（流动负债） |
| 4 | 「其他权益（未归类）」`unclassified_equity` |
| 3（共同类） | 按自己的期末余额方向归资产或负债 |
| 其他 | 不计入各行，差额见 `difference` |

科目表与此不同的账套须在站点文件中写自己的定义。文件整体替换内置定义，所以要写全所有行。下例只示意格式，账套 801 的货币资金只取 100201 一个明细科目：

```json
{
  "version": 1,
  "lines": [
    { "id": "cash", "name": "货币资金", "group": "current_asset", "codes": { "*": ["1001", "1002", "1012"], "801": ["100201"] }, "sign": "debit" },
    { "id": "accounts_receivable", "name": "应收账款", "group": "current_asset", "codes": { "*": ["1122", "1231"] }, "sign": "debit" },
    { "id": "accounts_payable", "name": "应付账款", "group": "current_liability", "codes": { "*": ["2202"] }, "sign": "credit" },
    { "id": "retained", "name": "未分配利润", "group": "equity", "codes": { "*": ["4103", "4104", "6"] }, "sign": "credit" }
  ]
}
```

- 顶层是 `version`（`1`）、`lines`（这两项必填）和可选的 `first_level`、`unclassified`，其他键无效。
- 文件不超过 64 KiB，UTF-8；有任何问题时进程启动失败（`U8CO_MGMT_BS_LINES_FILE: <原因>`）。修改后须重启 API。

`lines`：1 到 80 项，每项恰好 `{id, name, group, codes, sign}`。

| 字段 | 规则 |
| --- | --- |
| `id` | `[a-z][a-z0-9_]`（不超过 40 个字符），不重复，不能用合计行和未归类行的 `id` |
| `group` | 上表五类之一；不是字符串或不是这五类即无效 |
| `sign` | 资产类为 `debit`，负债和所有者权益类为 `credit`，与 `group` 不符即无效 |
| `codes` | 规则同利润表行定义 |

- 合计行的 `id`：`current_assets`、`noncurrent_assets`、`total_assets`、`current_liabilities`、`noncurrent_liabilities`、`total_liabilities`、`total_equity`、`total_liabilities_equity`。
- 未归类行的 `id`：`unclassified_assets`、`unclassified_liabilities`、`unclassified_equity`。
- `first_level`：一级科目编码长度，含义同利润表行定义。
- `unclassified`：键是科目编码首位（一位数字），值为 `asset`、`liability`、`equity`（其他资产 / 负债 / 权益）或 `common`（按期末余额方向归资产或负债）。
- `unclassified` 缺省为 `{"1": "asset", "2": "liability", "3": "common", "4": "equity", "5": "asset"}`；写了就整个替换缺省值，没列出的首位不归类。
- 例如一级科目 3 开头为权益、4 开头为成本的科目表写 `{"1": "asset", "2": "liability", "3": "equity", "4": "asset"}`。

必须有的行（类别须正确，比率按它们取数）；公司没有这类科目时该行的前缀列表写 `[]`（按 0 列示）：

| 类 | `id` |
| --- | --- |
| 流动资产 | `cash`、`notes_receivable`、`accounts_receivable`、`prepayments`、`other_receivables`、`inventory` |
| 流动负债 | `notes_payable`、`accounts_payable`、`advances_from_customers` |
| 所有者权益 | `retained` |

- 科目按前缀匹配。同一账套（含 `"*"`）里不同行的前缀不能互为前缀，一个科目只落在一行。
- 合计行按 `group` 相加，不在文件里。
- 取数粒度：某账套的前缀都不超过 `first_level` 时只读一级科目，有更长前缀时只读末级科目。

### 调用统计

`U8CO_STATS_DB` 指向一个 SQLite 库文件后，API 服务按小时汇总每个接口的调用次数、错误和耗时（内容和接口见 [调用统计](ref/system/stats.md)）。

- 库用 WAL 模式，同一目录下还会生成 `-wal`、`-shm` 文件，运行用户（镜像里是 uid 10001）须能写整个目录。服务不创建目录。
- 容器根文件系统只读时挂一个数据卷。先在宿主机建目录并改属主（`mkdir -p data && chown 10001 data`），再设置：

```yaml
    environment:
      U8CO_STATS_DB: /data/stats.db
    volumes:
      - ./data:/data
```

- 库放在本地磁盘上，不要放网络文件系统；一个库只给一个 API 进程写。
- 库无法打开或无法写入时请求照常处理，健康检查 `stats.state` 为 `degraded`，`/healthz` 的 `stats` 同样为 `degraded`。启动时不因此失败。
- 修好后下一次落库自动补写内存里暂存的数据。
- 备份用 `sqlite3` 的 `.backup`，或停服务后复制库文件。删掉库文件只丢统计历史。
- 信任项要查询统计时另设 `stats: true`（[授权键](authentication.md#授权键)）。不支持该键的版本会启动失败：先升级服务，再改信任文件；回退版本前先删掉它。

**本机查看**

在装 API 服务的计算机上查看谁在调用、用了哪些接口、最近哪些调用失败。命令只读统计库和审计文件，不走 HTTP，不要令牌。

```bash
u8co-api stats callers --days 7 --json
u8co-api stats usage --caller app-a
u8co-api stats recent --limit 20
docker compose exec u8co-api u8co-api stats callers
```

Windows 服务方式经宿主程序执行：`u8co-api-service.exe --root <目录> --run stats callers`。

| 命令 | 内容 |
| --- | --- |
| `callers` | 每个调用方：类别（`key` 调用方密钥、`oidc` 信任项、`other`）、调用、写入、失败次数、最后调用时间、用得最多的接口、账套；密钥另给每个编号的最后使用时间。没有通过认证的调用 `name` 为 `null` |
| `usage` | 每个接口的调用、失败次数、平均和 p95 耗时、最后调用时间 |
| `recent` | 状态 400 及以上的调用：时间、调用方、接口、账套、操作员、错误码和固定说明。不含单据内容；需要 `U8CO_AUDIT_DIR` |

- `--days N`（缺省 7）、`--caller <名称>`；`recent` 另有 `--limit N`（缺省 50）。时间为 UTC，`callers`、`usage` 按小时汇总。
- 没启用统计时 `callers`、`usage` 返回 `stats_not_configured`，没启用按日审计时 `recent` 返回 `audit_not_configured`。Windows 安装脚本和 Linux 的 `setup`（新部署）缺省两项都启用；已有部署在 `.env` 里写 `U8CO_STATS_DB`、`U8CO_AUDIT_DIR`（容器部署为 `/data/stats.db`、`/data/audit`）后重建容器或重启服务。
- 退出码：0 成功，1 失败，2 用法不正确。

### 监控指标 {#metrics}

API 服务和事件服务各有一个 `GET /metrics`，输出 Prometheus 文本格式（0.0.4）。没有配置项，不依赖 `U8CO_STATS_DB`。计数只在进程内存里，重启后归零。

| 指标 | 类型 | 标签 | 内容 |
| --- | --- | --- | --- |
| `u8co_api_requests_total` | counter | `route`、`caller`、`outcome` | 请求数 |
| `u8co_api_request_duration_seconds` | histogram | `route` | 耗时（秒），档位与调用统计相同 |
| `u8co_api_requests_in_progress` | gauge | 无 | 处理中的请求数 |
| `u8co_api_bridge_up` | gauge | `bridge` | 缺省桥（`default`）后台探测正常为 1，否则为 0 |
| `u8co_api_build_info` | gauge | `version` | 恒为 1 |
| `u8co_events_published_total` | counter | 无 | 已发布的事件数 |
| `u8co_events_publish_failures_total` | counter | 无 | 发布失败次数 |
| `u8co_events_outbox_events` | gauge | 无 | 出箱里配置里各账套还没发出的事件数 |
| `u8co_events_outbox_blocked` | gauge | 无 | 发布卡住为 1，判定同[健康检查](events.md#健康检查)里的发布线程和出箱首条 |
| `u8co_events_poll_age_seconds` | gauge | `account`、`type` | 距上次成功轮询的秒数；还没成功过的类型没有样本 |

- `route` 是路由模板（单据主键等保持 `{名}`），匹配不到路由的记 `unmatched`。
- `caller` 是信任项或调用方密钥的 `name`；没有通过认证为空。
- `outcome` 是 `ok`，或调用方收到的[错误码](guide/errors.md)；清单之外的码记 `other`。
- `/healthz`、`/metrics` 本身不计数。
- `u8co_api_bridge_up` 取 `/healthz` 用的后台探测结果，抓取时不访问桥。第一次探测完成之前、CO 未启用或未配置时没有样本；分流桥没有后台探测，不出样本，用 `/v1/co/health` 查看。

**API 服务的读取权限**与 `/v1/co/stats/usage` 相同：信任项或调用方密钥设了 `stats`，并有读或写权限（[专项权限](authentication.md#授权键)）。抓取不占限流名额，审计照常记一行。认证方式是 `Authorization: Bearer <令牌或密钥>`，对应 Prometheus 的 `authorization` 或 `oauth2`。

用调用方密钥时，单独建一把只给监控用的密钥。它同时有读权限，账套只给必需的：

```bash
u8co-api keys create --name app-a --accounts 801 --read --stats
```

```yaml
scrape_configs:
  - job_name: u8co-api
    scheme: https            # 没启用 HTTPS 时为 http
    static_configs:
      - targets: ["u8co.example.com:8080"]
    authorization:           # type 缺省即 Bearer
      credentials_file: /etc/prometheus/u8co.key
  - job_name: u8co-events
    static_configs:
      - targets: ["127.0.0.1:8090"]
```

用 OIDC 时把 `authorization` 换成客户端凭据；取到的令牌须命中一条设了 `stats: true` 的信任项，并带读或写的声明或 scope：

```yaml
    oauth2:
      client_id: app-a
      client_secret_file: /etc/prometheus/u8co.secret
      token_url: https://idp.example.com/oauth/token
      scopes: ["u8co_read"]
```

事件服务的 `/metrics` 在 `health.listen` 上，访问规则与 `/status` 相同：没有认证，缺省只监听本机。改成对外地址时 `/status` 一并对外，须用防火墙限定来源。

告警示例（失败率含请求本身被拒的 4xx，阈值按实际调用调整）：

```yaml
groups:
  - name: u8co
    rules:
      - alert: U8coFailureRate
        expr: sum(rate(u8co_api_requests_total{outcome!="ok"}[5m])) / sum(rate(u8co_api_requests_total[5m])) > 0.05
        for: 10m
      - alert: U8coBridgeDown
        expr: u8co_api_bridge_up == 0
        for: 3m
```

### 账套名称查询 {#api-accounts}

按当前 API 服务的环境变量（含分流桥配置）向 U8 连接服务查询 `U8CO_ACCOUNTS` 中各账套的名称。只读，不登录 U8，不输出密钥，单次请求超时 10 秒。

```bash
u8co-api accounts --json
docker compose exec u8co-api u8co-api accounts
```

Windows 服务方式经宿主程序执行：`u8co-api-service.exe --root <目录> --run accounts --json`。

- 带 `--json` 时输出一行纯 ASCII JSON：`{"ok":true,"accounts":[{"acc":"801","name":"示例账套A"}]}`，按账套号排序；失败时输出 `{"ok":false,"error":{"code":…,"message":…}}`。
- 不带 `--json` 时每行输出一个账套（`801 示例账套A`）。
- 退出码：0 成功，1 失败，2 用法错误。

### 调用方认证 {#caller-keys}

`U8CO_KEYS_FILE`（调用方密钥）、`U8CO_TRUST_FILE` 和 `U8CO_OIDC_*`（OIDC）的文件格式、命令和规则见 [调用方认证](authentication.md)。

### 配置备份和还原 {#config-backup}

换服务器或重装时用。备份是一个口令保护的文件（`*.u8co-backup`），里面有共享密钥、调用方密钥、证书私钥和各项设置；不含日志、调用统计、事件推送服务的状态库、兼容基线和程序文件。口令至少 10 个字符，丢失后无法还原。

| | 命令 | 内容 |
| --- | --- | --- |
| Windows | `backup-config.ps1 -Out <文件> -PasswordFile <文件>`、`restore-config.ps1 -In <文件> -PasswordFile <文件>`（从标准输入读口令写 `-PasswordFile:-`） | 桥：`config.json`、`secret.hex`、`sql.json`、账套维护密钥、写入策略。API：`config\`、`keys\` 目录和 `api.env` 引用的文件，API 防火墙规则的来源名单。事件推送服务：`config\` 目录和 `config.json` 引用的文件 |
| Linux | `u8co-api backup --dir <目录> --out <文件> --password-file <文件或->`、`u8co-api restore --dir <目录> --in <文件> --password-file <文件或->` | `setup` 生成的部署目录的 `.env`、`compose.yml`、`secrets/`、`keys/`、`config/`、`events/` |

- 先检查再还原：`-Inspect` / `--inspect` 列出备份时间、计算机、版本、文件，以及与本机不同的机器相关值，不作任何修改。
- 备份仅可在同一种系统上还原：Windows 备份还原至 Windows，Linux 备份还原至 Linux，且部署方式（容器或直接部署）相同。
- 还原后即恢复为备份时的配置：备份中不含的配置文件将被删除（先在还原前备份中保留），多余的设置和防火墙来源名单亦会移除。统计库、日志等运行数据保持不变。
- Linux 上目录中存在配置文件而 `.env` 缺失或为空时，还原在改动前拒绝（现有配置无法先行备份）：须找回 `.env`，或将这些文件移至其他目录后再还原。备份中无调用方密钥文件而设置引用它时，还原为空名单。
- Linux 仅识别 `setup` 管理的部署目录：引用配置文件的设置（含分流桥路由和事件服务配置中引用的文件）须指向该目录的 `secrets/`、`keys/`、`config/`、`events/`，两份密钥位于标准位置 `secrets/bridge.secret`、`keys/u8co-keys.json`。指向其他位置时备份和还原均拒绝，并列出相关设置。引用的文件或 `.env`、`compose.yml` 缺失、为符号链接或无法读取时备份失败。
- 机器相关的值：桥的 `u8Server`、`u8Home`、`listenPrefix`；API 的 `U8CO_BRIDGE_URL` 和监听地址、端口；Windows 事件推送服务的 `bridge.base_url` 和 `health.listen`。缺省按备份还原，`-KeepMachineSettings` / `--keep-machine-settings` 保留本机配置。Linux 上另列出因分流桥文件不同而改变桥地址的账套，分流桥文件始终按备份还原。
- Windows 要求本机已安装同版本或更高版本的服务；`-Part Bridge|Api|Events` 仅还原指定部分。还原后检查各份配置、启动原处于运行状态的服务并执行健康检查，任一步失败则全部恢复；恢复文件、防火墙规则和启动服务各自进行，失败项在错误中列出。分流文件引用的密钥一并备份；更换运行目录或原位于 `config\`、`keys\` 之外的，还原后改指新位置。
- Windows 事件推送服务的状态库（已处理进度、未送达事件）不备份，还原时保留本机文件。更换服务器时状态库为空：从还原后的状态开始推送，此前的变化和未送达事件不再发送；如需将现有数据重新发送，见[状态库丢失](events.md#状态库丢失)。
- Windows 上还原后，本机某个服务的共享密钥与本机桥不一致时（如还原了更换密钥前的备份），脚本在 `warnings` 中写明待执行的 `rotate-secret.ps1` 命令（含该套安装的运行目录和服务名），不自动更换。
- 第二套安装须使用 `-EventsRoot` 指定事件推送服务的运行目录（未安装时写 `none`）：省略时，仅当桥和 API 服务均位于缺省目录时方处理缺省目录的事件推送服务。
- Linux 还原后执行一次 `setup --check`；已有部署上的镜像版本保持不变。`--keep-machine-settings` 保留的桥地址同时写入 `events/config.json`。还原后 `docker compose up -d --force-recreate`。
- 还原前现有配置使用同一口令备份至运行目录（或部署目录）的 `backup/`。
- 还原后的限制宽于当前配置时，逐项列出（`[放宽]`），并要求附加 `-ConfirmWidening` / `--confirm-widening`，否则不作任何修改。放宽指：调用方密钥或信任项变为可用、权限增多或恢复旧密钥，账套增加或由只读变为可写，只读例外或环境变量定义的信任项变更（含移除账套声明等变量），写入策略放宽或停用，监听地址改为非本机地址（`U8CO_API_HOST` 未设置时按缺省 `0.0.0.0`），`U8CO_ENABLED` 由停用变为启用，停用 HTTPS，防火墙放行地址增加，桥的账套维护接口启用（已启用时：可覆盖和删除的账套、允许调用的地址增加，受保护的账套减少），第二级写入启用，测试账套增加，权限自检启用，可查询其他操作员权限的操作员增加，事件推送地址新增或变更，`compose.yml` 变更。`-Inspect` / `--inspect` 仅列出，无需确认；空部署目录上还原无可比较的限制。
- 密钥、口令、私钥等私密文件按只给服务账户读的权限写回（证书和私钥在同一个文件里时按私钥）；信任配置和写入策略归服务账户；现有文件权限更严时保留。
- 全部文件内容合计至多 1 MiB。

## 3. 写入控制与账套开放

本服务直接修改 U8 的业务数据，开发和验证都在测试账套上进行。要让调用方写某个账套，先在与它同版本、同选项的测试账套上按拟定配置预演，再逐个账套开放。

本节说明各道闸门、写入策略文件，以及预演和开放的检查清单。

### 闸门

一笔写入依次通过下列各层，任一层拒绝即不写入：

| 层 | 配置位置 | 作用 | 拒绝时 | 修改后 |
| --- | --- | --- | --- | --- |
| API 账套白名单 | `U8CO_ACCOUNTS`、信任项的 `accounts`、令牌的账套声明 | 哪些账套能被调用 | 403 `account_not_allowed` | `U8CO_ACCOUNTS` 改后重启 API；信任项自动重载；令牌声明换令牌生效 |
| API 只读账套 | `U8CO_READONLY_ACCOUNTS` | 名单中的账套一律不能写（含预演） | 403 `account_read_only` | 重启 API |
| API 只读例外 | `U8CO_READONLY_EXCEPTIONS` | 只读账套上按账套、操作员或调用系统放行 `open` 里逐个写明的操作（旧写法同样有效），见「只读例外」 | 不匹配时仍 403 `account_read_only` | 重启 API |
| API 读写权限 | 信任项的 `write_claim`、`write_scope`、`write_role` 与令牌内容，或调用方密钥的 `write` | 哪个调用方能写 | 403 `forbidden`，不访问桥 | 信任项、密钥文件自动重载；令牌内容换令牌生效 |
| API 写入策略 | `U8CO_WRITE_POLICY_FILE` | 按账套、单据类型、操作放行；冻结、时段、操作员、行数和金额上限 | 见「写入策略」的判定顺序 | 自动重载 |
| 桥账套白名单 | `allowedAccounts` | 该桥登录哪些账套 | 403 `account_not_allowed` | 重启桥 |
| 桥只读账套 | `readOnlyAccounts` | 名单中的账套一律不能写（含预演） | 403 `account_read_only`（解密口令、登录 U8 之前；出队后登录前再查一次） | 重启桥 |
| 桥只读例外 | `readOnlyExceptions` | 同上 | 同 API 只读例外 | 重启桥 |
| 写入分级 | `enableReplicatedWrites`、`testAccounts` | 第二级写入默认关闭；开启后也只对测试账套开放。只读例外的 `open` 写明的操作除外 | 403 `feature_disabled` / `test_account_only` | 重启桥 |
| 桥写入策略 | `writePolicyFile` 指向的文件 | 同 API，另加写入限额和许可点数保护 | 见「写入策略」的判定顺序 | 自动重载 |
| 桥功能权限检查 | `writePermission` | 操作员是否具备该项操作的 U8 功能权限，见[写入前的功能权限检查](#write-permission) | 403 `no_permission`（`enforce`） | 重启桥 |
| U8 权限 | U8 系统管理 | 操作员的功能权限、数据权限、字段权限 | 桥或 U8 拒绝（403 `no_permission`、409 `u8_rejected`） | 立即生效（读路由的权限快照缓存 60 秒） |

API 和桥配置同一份策略。API 一侧在调桥之前即拒绝，省一次往返、不占桥的队列。桥一侧是最后一道，直接调桥的客户端（`co/client`）也无法绕过。

只配置 API 一侧时，限额和许可保护不生效。

### 只读账套

只需读取的账套（例如只开放查询和经营管理报表的账套）在两侧都列为只读：桥 `readOnlyAccounts`，API `U8CO_READONLY_ACCOUNTS`。

- 写闸门登记的每条写路由返回 403 `account_read_only`：单据新增、修改、删除、审核、关闭、生单、锁定，审批流操作，总账凭证、档案、应收应付、票据、期初、结账、存货核算的写入，专用审核路由。
- 预演（`rollback`、`validate`、`plan` 各模式）和带幂等键的重发同样被拒绝，只读例外写明的操作除外（见「只读例外」）。
- 需要查询以前的结果时用读路由 `idempotency/get`。
- 独立于写入策略和写入分级：策略放行全部、账套在 `testAccounts` 里都不能解除只读。
- 桥的检查位于 `allowedAccounts` 之后、解密口令和登录 U8 之前，出队后登录前再检查一次。
- 审计行 `policy` 记 `account_read_only`；健康检查、`meta` 和 `--check-config` 列出名单。
- 开放只读账套的顺序：先把账套加入 `readOnlyAccounts`（和 `U8CO_READONLY_ACCOUNTS`），再加入 `allowedAccounts`（和 `U8CO_ACCOUNTS`）。

### 只读例外

只读账套上的写路由一律 403 `account_read_only`。只读例外按账套、调用身份和**操作编号**逐个放行写入，账套仍留在只读名单里；缺省一个都不开放。

API 环境变量 `U8CO_READONLY_EXCEPTIONS` 与桥 `config.json` 的 `readOnlyExceptions` 使用同一份 JSON 数组：

```json
[
  {"accounts": ["801"], "operators": ["op001", "op002"], "open": ["vouchers/create:sale_order", "vouchers/verify#verify:sale_order", "vouchers/verify#unverify:sale_order"]},
  {"accounts": ["801", "802"], "callers": ["app-a"], "open": ["vouchers/generate:dispatch<-sale_order", "vouchers/generate:sale_out<-sale_return", "archives/create:inventory"]},
  {"accounts": ["802"], "operators": ["op009"], "type": "archives", "op": "customer_fields"}
]
```

| 键 | 说明 |
| --- | --- |
| `accounts` | 账套，必须同时在只读名单里 |
| `operators` | 按操作员放行，与 `callers` 恰好写一个，非空。只忽略 ASCII 字母大小写，非 ASCII 字符逐字比较，不去首尾空白；不能含双引号、反斜杠或控制字符 |
| `callers` | 按调用系统放行：API 信任项的 `name`（字母开头，字母、数字、`_`、`-`，1 到 63 个字符，逐字比较，不能重复，不能是 `sha256`）。任何规则都可以用 |
| `open` | 操作编号的非空列表，逐个写明，没有通配。不能和 `type`、`op`、`voucher`、`archives` 写在同一项 |
| `type`、`op`、`voucher`、`archives` | 旧写法，见下表。长期有效，不必改写；新的开放用 `open` |

**操作编号**是 `<路由>[#<action>][:<类型>][<-<来源>]`，路由是 `/v1/co/` 之后的部分：

| 部分 | 何时出现 | 例 |
| --- | --- | --- |
| `#<action>` | 路由收 `action` 时（`notes/process` 取 `op`） | `vouchers/verify#arap_verify:sale_invoice`、`vouchers/close#open:purchase_order` |
| `:<类型>` | 请求体写明单据类型、档案、应收应付侧或模块时，取值见下 | `archives/create:customer`、`arap/writeoff:ar_receipt`、`arap/writeoff/cancel:AR`、`periods/close#close:gl`、`arap/process/voucher:HXAR` |
| `<-<来源>` | 只有 `vouchers/generate`；请求省略 `source_type` 时是该类型的缺省来源，编号里总要写出 | `vouchers/generate:purchase_in<-arrival` |
| `+<后缀>` | 见下 | `arap/voucher:ar_bill+mixed` |

- 核销的 `:<类型>` 取 `receipt.type`；处理制单和取消处理取批次号开头的字母。
- `+mixed`：一次请求含多种单据类型的制单、取消制单，每种类型各一个。
- `+allocations`、`+components`：生产订单修改带替代料、子件增删改；生产订单新增带子件用 `vouchers/create:production_order+components`。修改替代料用 `+allocations`，同时修改行字段或表头备注时还需 `vouchers/update:production_order`。子件增删改用 `+components`，须单独提交。
- `+through`：逐月结账。

**可开放范围。** 全部编号在写入操作目录 `co/bridge/res/write-operations.json`。可写入 `open` 的仅限：

- 由 U8 自己的组件完成（`by` 为 `u8`）且有真实执行的回归用例（`cases` 不为空）的操作。
- 标了 `kept` 的操作（`type` / `op` 写法可开放的受控 SQL 等）。

目录中不存在的编号、受控 SQL 写入（`by` 为 `sql`）及无用例的操作写入配置时，桥和 API 均**无法启动**，并输出对应编号与原因。标有 `switch` 的操作依赖桥的同名开关：开关为 `false` 时该操作改由受控 SQL 写入，写入 `open` 将导致桥无法启动。

**怎样判定。** 一个请求执行的全部操作都要有规则命中，少一个就整笔 403。各个操作可以由不同的规则命中（一个按操作员、一个按调用系统也可以）。除主操作外还要算上：

| 请求 | 另需放行 |
| --- | --- |
| 销售出库单修改带 `dispatch` | `vouchers/change:dispatch` |
| 销售出库单修改带 `reverify: true` | `vouchers/verify#unverify:sale_out` 和 `#verify:sale_out` |
| 销售出库单修改带 `unverify: true` | `vouchers/verify#unverify:sale_out` |
| 参照限额领料单生成材料出库单 | `vouchers/verify#verify:limit_issue`（上一轮未结束时一并结束） |
| 删除限额领料单 | `vouchers/delete:material_out`（它生成的材料出库单一起删除） |
| `arap/voucher/delete` 带 `with_arap_unverify: true` | 该发票类型的 `vouchers/verify#arap_unverify` |
| `arap/voucher` 带 `with_arap_verify: true` | 该发票类型的 `vouchers/verify#arap_verify`，且必须是预演（`dry_run: true`） |

- 组合写入 `transactions`：每一步的操作。
- `intercompany/generate_buyer` 按买方账套上的 `vouchers/generate:<类型><-purchase_order` 判定。
- 旧版审核路由 `sale-orders/verify`、`dispatches/verify` 按 `vouchers/verify` 判定。
- 类型、`action`、来源无法识别，或请求体格式不正确时，不命中任何规则。
- 预演和带幂等键的重发同样判定。

编号按路由和类型开放，不分字段：

- `vouchers/update:dispatch` 包含该路由允许的全部修改（含[改单号](ref/sales/sale-invoice.md#update-code)）。
- `archives/customer_fields` 包含[白名单](ref/archives/partners.md#customer-fields)内的全部列。

**旧写法（`type` / `op`）。** 每项一个 `op`；`voucher` 一项写一个，`archives` 是列表。加载时换成右列的编号，与直接写 `open` 的判定相同；表外的组合启动失败。

| `type` | `op` | `voucher` / `archives` 可取 | 编号 |
| --- | --- | --- | --- |
| `archives` | `customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company` | 不写 | `archives/<op>` |
| `archives` | `create` | `district_class`、`customer`、`inventory` | `archives/create:<档案>` |
| `archives` | `delete` | `district_class` | `archives/delete:district_class` |
| `vouchers` | `head_fix`、`so_defines`、`tax_fix` | 依次是 `dispatch`、`sale_order`、`sale_invoice`，可省 | `vouchers/<op>:<类型>` |
| `vouchers` | `create` | `sale_order`、`other_out`、`purchase_order`、`ar_bill` | `vouchers/create:<类型>` |
| `vouchers` | `update` | `sale_order`、`dispatch`、`sale_out`、`sale_invoice`、`purchase_in` | `vouchers/update:<类型>` |
| `vouchers` | `close` | `sale_order` | `vouchers/close#close:sale_order` |
| `vouchers` | `verify` | `sale_order`、`dispatch`、`sale_invoice`、`sale_out`、`other_out`、`purchase_order`、`purchase_in`、`purchase_invoice`、`ar_bill` | `vouchers/verify#verify:<类型>` 和 `#unverify:<类型>`；不含应收应付审核 |
| `vouchers` | `arap_verify`、`arap_unverify` | `sale_invoice`、`purchase_invoice` | `vouchers/verify#<op>:<类型>` |
| `vouchers` | `generate` | `dispatch`、`sale_invoice`、`sale_out`、`purchase_in`、`purchase_invoice` | 来源依次固定为 `sale_order`、`dispatch`、`dispatch`、`purchase_order`、`purchase_in` |
| `vouchers` | `generate_return` | `sale_out` | `vouchers/generate:sale_out<-sale_return` |
| `vouchers` | `delete` | `sale_order`、`dispatch`、`sale_out`、`sale_invoice`、`purchase_order`、`purchase_in`、`purchase_invoice`、`ar_bill` | `vouchers/delete:<类型>` |
| `vouchers` | `change` | `sale_order`、`dispatch`、`purchase_order` | `vouchers/change:<类型>` |
| `workflow` | `approve`、`disagree` | `qm_incoming_check`、`qm_product_check`、`qm_incoming_reject`、`qm_product_reject` | `workflow/<op>:<类型>` |
| `arap` | `writeoff` | `ar_receipt`、`ap_payment` | `arap/writeoff:<类型>` |
| `arap` | `voucher` | `sale_invoice`、`ar_receipt`、`purchase_invoice`、`ap_payment`、`ar_bill` | `arap/voucher:<类型>`；`sale_invoice` 另含 `+mixed`，`ar_bill` 只有 `+mixed`（只能与销售发票合并制单） |
| `arap` | `writeoff_cancel` | `ar_receipt` | `arap/writeoff/cancel:AR` |
| `arap` | `voucher_redo` | `sale_invoice` | `arap/voucher/redo:sale_invoice` |
| `arap` | `voucher_delete` | `sale_invoice`、`purchase_invoice`、`ar_bill` | `arap/voucher/delete:<类型>`；`+mixed` 同 `voucher` |

**第二级写入。** 可开放的操作里有一些平时只对测试账套开放（如总账结转、凭证整理、总账选项、总账结账、应收应付期初单据、库存期初）。在非测试账套上，只有 `open` 逐个写明了该操作才放行，这时不看 `enableReplicatedWrites` 和 `testAccounts`；旧写法不会打开它们。

**命中之后。**

- 写入策略（若已配置）照常判定，要另外放行对应的（`type`，`op`），见「写入策略」的操作词与分类。
- 策略按 (`type`, `op`) 判定，不分生单来源、档案种类（固定资产卡片的 `type` 是 `fa_card`），也不区分复核与应收应付审核。
- 跨月检查、写入限额、单据自身的状态检查照常进行。
- 操作员用自己的口令登录 U8，受 U8 功能权限和数据权限约束。开放前后用 [`perm/check_operations`](ref/system/perm.md#check-operations) 核对功能权限；它不影响放行判断。
- 存货新增由桥检查「存货档案编辑」`AS009`。
- 审计字段 `read_only_exception` 为 true；`read_only_match` 记主操作由哪种规则命中：`operator` 或 `caller`，两种都命中时记 `operator`。
- `read_only_match` 与 `outcome` 独立：成功时 `outcome` 也是 `read_only_exception`，桥返回错误或策略拒绝时是错误码。
- 健康检查 `api_read_only_exceptions` 列出 API 的摘要，`read_only_exceptions` 透传桥的摘要；内容与配置相同（`type` / `op` 写法列 `type`、`op`，`open` 写法列 `open`）。

**按调用系统放行（`callers`）。** 业务人员用自己的 U8 操作员经调用系统录入时，人员变动不必改只读例外。

- 命中条件是本次请求的**已验签信任项** `name` 在 `callers` 里，这时任何操作员都放行。
- 仍受该信任项自己的 `operators.allow` / `deny` 约束（在只读闸门之前判定）。
- 信任项 `name` 在信任文件和环境变量项之间必须唯一（[调用方认证](authentication.md#oidc)），否则 API 启动失败。调用方密钥按密钥的 `name` 匹配。
- API 在写路由上把它作为单独的请求体字段 `caller_trust` 发给桥，与 `caller`（幂等记录和审计用，过长时换成 `sha256:<摘要>`）互不影响。
- 两个字段都由 API 按验过签的令牌生成（请求体带这两个键 API 拒绝），整个请求体在 HMAC 签名里。
- `caller_trust` 不进幂等的业务摘要和存储键。
- 直连桥不带 `caller_trust`，一律不命中 `callers` 项；带了但不合写法 400 `bad_request`。
- 桥只能证明请求来自持共享密钥的一方，桥密钥只给 API。

**修改配置。**

- 修改配置前须先在桥所在计算机上运行 `u8co-bridge.exe --check-config --root <运行目录>`：无效时输出出错项及原因并以非 0 退出（此类配置会导致桥和 API 均无法启动）；通过后再重启服务。
- 升级顺序：先升桥，再升 API，最后改配置（先在写入策略补操作词，再写只读例外）；回滚按相反顺序。不支持 `open` 或 `callers` 的版本读到它们会启动失败。
- 撤回：去掉对应的项（或整个 `U8CO_READONLY_EXCEPTIONS` 和 `readOnlyExceptions`）并重启。

需要能撤销时成对开放：

| 写入 | 撤销方式 |
| --- | --- |
| `archives/customer_address_add` | `archives/customer_address_delete` |
| `archives/customer_invoice_company_add` | `archives/customer_invoice_company_delete` |
| 单据新增 / 生单 | 删除 |
| 审核 | 弃审 |
| 制单 | 取消制单 |
| `vouchers/head_fix`、`so_defines`、`tax_fix` | 用同一路由写回原值（`so_defines` 不能写回空值） |
| 新增错的客户 | `archives/customer_fields` 写 `end_date` 停用 |

### 第二级写入

第二级写入复现 U8 界面执行的 SQL，U8 本身没有可调用的组件来完成这些操作。路由清单和风险说明见 [已知限制](limitations.md)「写入分级」。

开放条件（含预演）：

1. 桥 `config.json` 的 `enableReplicatedWrites` 为 `true`，否则 403 `feature_disabled`（消息以「第二级写入未开启：」开头，后接路由的原文）。
2. 账套在桥的 `testAccounts` 中，否则 403 `test_account_only`。

例外：只读账套的 `open` 逐个写明了请求的全部操作时放行，两项都不看（能写进 `open` 的范围见「只读例外」）。

- 条件一般在登录 U8 之前判定，任务出队后再判一次。
- `arap/voucher/delete` 须读出凭证方能判断是否为汇兑损益、坏账或应付票据的处理凭证，在登录 U8 之后、事务中任何写入之前判定。
- 这两项只在桥上配置，API 不另设开关。健康检查和 `meta` 的 `replicated_writes` 报告开关状态，`/v1/co/health` 透传缺省桥和各分流桥的值。
- 第二级写入面向测试账套。其他账套不要加入 `testAccounts`；这类操作在其他账套上请在 U8 客户端完成。
- 写入策略与写入分级是「与」的关系：策略放行全部（`"type": "*", "ops": ["*"]`）也不能打开第二级写入。

### 写入策略

**启用。**

- 桥：`config.json` 增加 `writePolicyFile`，值为策略文件路径（相对路径按运行目录解析，必须位于运行目录之下）。增加该键须重启一次桥，之后修改策略文件不必重启。
- API：环境变量 `U8CO_WRITE_POLICY_FILE` 指向同一份 JSON。
- 两侧都不配置时没有策略，写入只受其他闸门约束。

配置后必须有一份有效的文件：启动时文件不存在、内容无效，或运行中文件被删除，所有写入（含预演）一律返回 503 `write_policy_unavailable`「写入策略不可用」；读路由不受影响。

**文件格式。** JSON，UTF-8（可带 BOM）。示例（账套号为占位）：

```json
{
  "version": 1,
  "reloadSeconds": 2,
  "comment": "写入策略示例。改动前先在测试账套上预演",
  "freeze": { "global": false, "accounts": [], "reason": "月末结账" },
  "windows": [ { "days": "1-6", "start": "08:00", "end": "20:00" } ],
  "denyDates": ["2026-12-31"],
  "license": { "maxConcurrentLogins": 4, "holdWritesWhen": ["full"] },
  "defaults": { "writesPerMinute": 10, "writesPerDay": 200, "maxLines": 200, "maxAmount": 0 },
  "unlisted": "deny",
  "accounts": {
    "801": {
      "comment": "销售订单、采购订单、付款单、质检审批",
      "operators": { "allow": [], "deny": ["op002"] },
      "quotas": { "writesPerDay": 100, "maxAmount": 500000 },
      "allow": [
        { "type": "sale_order", "ops": ["create", "update", "verify"] },
        { "type": "purchase_order", "ops": ["create", "verify"] },
        { "type": "ap_payment", "ops": ["create", "verify"] },
        { "type": "qm_incoming_check", "ops": ["workflow"] }
      ]
    },
    "802": { "comment": "业务范围确认前不放行任何写入", "allow": [] }
  }
}
```

通用规则：

- 任何一层出现不认识的键，整份文件无效。每一层对象都可以写字符串 `"comment"` 作注释。
- 键名、`type`、`ops` 区分大小写；操作员编码只忽略 ASCII 字母大小写，其他字符按原样比较。字符串去掉首尾空白，可选字符串去掉空白后为空按未写处理。
- API 一侧文件不超过 1 MiB。

**顶层键**

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `version` | 必填 | 整数 `1`（写 `1.0`、`"1"` 都无效） |
| `reloadSeconds` | 2 | 重读文件的间隔（秒），1 到 3600 |
| `freeze.global` | `false` | 冻结全部账套的写入 |
| `freeze.accounts` | `[]` | 冻结这些账套（三位数字）的写入 |
| `freeze.reason` | 无 | 冻结原因，附在错误消息后：「写入已冻结：月末结账」 |
| `windows` | 无（不限时段） | 只在这些时段内可写。见下文「时段」 |
| `denyDates` | `[]` | `yyyy-MM-dd`，这些日期全天不可写（不论是否有 `windows`） |
| `license.maxConcurrentLogins` | 0（不限） | 桥进程中同时存在的 U8 登录上限，0 到 64。只在桥上生效 |
| `license.holdWritesWhen` | `[]` | 许可状态为其中之一时暂停写入，取值 `near`、`full`、`unknown`。只在桥上生效 |
| `defaults` | 全 0 | 各账套的缺省上限，见下文「上限字段」 |
| `unlisted` | `"deny"` | `accounts` 中未列出的账套：`"deny"` 一律不放行，`"allow"` 放行全部写入（测试环境，或只用跨月检查的站点） |
| `sameMonth` | 无（不检查） | 跨月检查 `{rules: [{acc, type, op, mode}]}`，见下文「跨月检查」 |

**账套键**

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `accounts.<账套>.operators` | 无 | `{allow: [], deny: []}`：`deny` 优先；`allow` 为空表示任何操作员都可以，不为空时只有名单中的操作员可写 |
| `accounts.<账套>.quotas` | 同 `defaults` | 按键覆盖 `defaults`，未写的键沿用 `defaults` |
| `accounts.<账套>.allow` | `[]` | 放行规则 `{type, ops}`，见下文「放行规则」 |

时段（`windows`）：

- 每项 `{days, start, end}` 都必填；多个时段任一命中即可。
- `days` 为 ISO 星期（1 为星期一，7 为星期日），写成 `1-5`、`1,3,5`、`1-3,6`，不带空格，范围不能反写。
- `start`、`end` 为 `HH:MM`（00:00 到 23:59），含 `start`、不含 `end`；`end` 必须晚于 `start`（不支持跨午夜）。
- 不限时段时删除该键；写成空数组无效。

上限字段（`defaults` 和 `quotas`，0 表示不限）：

| 字段 | 范围 |
| --- | --- |
| `writesPerMinute` | 整数，0 到 100000 |
| `writesPerDay` | 整数，0 到 10000000 |
| `maxLines` | 整数，0 到 100000 |
| `maxAmount` | 可带小数，0 到 1 万亿 |

放行规则（`allow`）：

- `type` 为单据类型或路由族（见下表），或 `"*"`。
- `ops` 为非空数组，取值为下文的操作词或 `"*"`。
- 一条规则的 `type` 相同（或为 `"*"`）且 `ops` 含本次操作（或含 `"*"`）即放行。
- 列出了账套却没写 `allow`，等于不放行任何写入。

测试环境放行全部写入的写法：`{"version": 1, "unlisted": "allow"}`。只用跨月检查、其余不加限制的写法见下文「跨月检查」。

**操作词与分类。** 每个写请求先归为（`type`，`op`）再按规则匹配。`op` 是下列 40 个之一：

| 类别 | `op` |
| --- | --- |
| 通用 | `create`、`update`、`delete`、`verify`、`unverify`、`close`、`open`、`generate`、`lock`、`unlock`、`workflow`、`other` |
| 单据专用 | `head_fix`、`so_defines`、`tax_fix`、`change`、`position_clear` |
| 档案专用（客户） | `customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete` |
| 档案专用（开票单位、人员） | `customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`、`person_salesperson`、`person_operator` |
| 总账 | `copy`、`cash_flow`、`compact`、`options`、`post` |
| 应收应付 | `writeoff`、`voucher`、`process`、`writeoff_cancel`、`voucher_redo`、`voucher_delete` |
| 存货核算、固定资产 | `estimate_cost`、`fa_change` |

| 路由 | `type` | `op` |
| --- | --- | --- |
| `vouchers/create`、`update`、`delete`、`generate` | 请求体的 `type` | 同路由名 |
| `vouchers/verify` | 请求体的 `type` | `action`：`verify`、`arap_verify` → `verify`；`unverify`、`arap_unverify` → `unverify` |
| `vouchers/close` | 请求体的 `type` | `close` / `open` |
| `vouchers/lock` | 请求体的 `type` | `lock` / `unlock` |
| `vouchers/position_clear` | 请求体的 `type` | `position_clear`（单列：放行 `update`、`delete` 不连带放行取消货位） |
| `vouchers/change` | 请求体的 `type` | `change`（单列：放行 `update` 不连带放行变更） |
| `vouchers/head_fix`、`so_defines`、`tax_fix` | 请求体的 `type` | 同路由名（单列：放行 `update` 不连带放行） |
| `workflow/*`（提交、撤回、同意、不同意、退回、弃审、重新提交） | 请求体的 `type` | `workflow` |
| `sale-orders/verify`、`dispatches/verify`（专用审核路由） | `sale_order`、`dispatch` | `verify` / `unverify` |
| `gl/vouchers/create`、`update`、`delete`、`verify`、`unverify`、`post` | `gl` | 同路由名 |
| `gl/vouchers/reverse` | `gl` | `create` |
| `gl/vouchers/copy` | `gl` | `copy`（单列：放行 `create` 不连带放行复制） |
| `gl/vouchers/cash_flow` | `gl` | `cash_flow`（单列：放行 `create`、`update` 不连带放行现金流量录入） |
| `gl/transfer/pnl`、`gl/transfer/custom`、`gl/transfer/fx` | `gl` | `voucher` |
| `gl/vouchers/compact` | `gl` | `compact`（单列：放行 `delete` 不连带放行凭证整理，虽然 U8 两者同一功能号 `GL0202`） |
| `gl/options` | `gl` | `options` |
| `gl/vouchers/void`、`unvoid`、`sign`、`unsign`、`unpost` | `gl` | `other` |
| `archives/customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete` | `archives` | 同路由名（单列：放行 `update` 不连带放行） |
| `archives/customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company` | `archives` | 同路由名（单列：放行 `update` 不连带放行） |
| `archives/person_salesperson` | `archives` | `person_salesperson`（单列） |
| `archives/person_operator` | `archives` | `person_operator`（单列：放行 `update`、`person_salesperson` 不连带放行） |
| `archives/create`、`update`、`delete` | `archives` | 同路由名；请求体 `archive` 是 `fa_card` 时类型为 `fa_card`（放行 `archives` 不连带放行卡片的新增、修改、撤销） |
| `arap/writeoff`、`arap/writeoff/auto` | `arap` | `writeoff` |
| `arap/voucher`、`arap/process/voucher` | `arap` | `voucher` |
| `arap/merge`、`transfer`、`red_offset`、`exchange_gain`、`bad_debt` | `arap` | `process` |
| `arap/writeoff/cancel` | `arap` | `writeoff_cancel` |
| `arap/voucher/redo` | `arap` | `voucher_redo` |
| `arap/voucher/delete` | `arap` | `voucher_delete`（带 `with_arap_unverify: true` 时另需放行 `(<type>, unverify)`） |
| `arap/process/cancel`、`arap/exchange_gain/cancel` | `arap` | `other` |
| `notes/create`、`notes/delete`、`notes/process` | `notes` | `create` / `delete` / `process` |
| `openings/post` | `openings` | `post`；`unpost` → `other` |
| `openings/arap` | `openings` | `create`、`delete`、`verify`、`unverify` |
| `periods/close` | `periods` | `close`；`reopen` → `open` |
| `ia/post` | `ia` | `post`；`unpost` → `other` |
| `ia/period_end` | `ia` | `run` → `close`；`cancel` → `open` |
| `ia/voucher` | `ia` | `voucher` |
| `ia/voucher/delete` | `ia` | `other` |
| `ia/estimate_cost` | `ia` | `estimate_cost` |
| `fa/changes/create` | `fa_card` | `fa_change` |
| `intercompany/generate_buyer`（只在 API） | 买方单据类型 | `generate`（按买方账套的 `vouchers/generate` 判定） |
| `transactions`（组合写入） | 各步骤各自分类 | 各步骤各自分类，逐步判定 |

- 取消核销、凭证重做、取消制单各有独立的 `op`（`writeoff_cancel`、`voucher_redo`、`voucher_delete`）：放行 `writeoff`、`voucher`、`other` 都不连带放行它们，须逐个写明（`ops: ["*"]` 包含）。
- `arap/voucher/delete` 带 `with_arap_unverify: true` 时另须放行对应发票类型（`sale_invoice` 或 `purchase_invoice`）的 `unverify`。
- 参照限额领料单生成材料出库单另须放行 `limit_issue` 的 `verify`，删除限额领料单另须放行 `material_out` 的 `delete`。
- 其余取消（取消处理、取消汇兑损益、取消记账、存货核算取消制单等）一律为 `other`：放行 `process`、`post`、`voucher` 不连带放行对应的取消。
- `action` 写错或缺少时也记为 `other`，因此这类请求可能在 `action` 校验之前先被策略 403（规则未放行 `other` 时）。
- `type` 按请求体中的原样比较。
- 含通配（`"type": "*"` 或 `"ops": ["*"]`）的规则覆盖面大。两者同时使用即放行该账套全部第一级写入（包括采购手工结算、货位调整单、到货单关闭打开等），开通前逐项确认。

#### 跨月检查（sameMonth）

U8 的应收、存货期间按审核、记账时的登录日期取：登录日期与单据日期不在同一个月时，审核会把单据记进别的期间。`sameMonth` 让接口按规则拒绝或提示这类写入。未配置时不检查。

```json
"sameMonth": {
  "rules": [
    { "acc": "*",   "type": "dispatch",     "op": "*",      "mode": "block" },
    { "acc": "801", "type": "sale_invoice", "op": "verify", "mode": "warn" }
  ]
}
```

| 键 | 说明 |
| --- | --- |
| `rules` | 必填，数组（可以为空）。每行四个键都必填，另可写 `comment` |
| `acc` | `"*"` 或三位账套号 |
| `type` | 有单据日期的类型，见下文。不能写 `"*"` |
| `op` | `"*"` 或上文的操作词 |
| `mode` | `off`（不检查）、`warn`（照常执行，桥的审计行 `policy` 记 `cross_month_warn`，另记审计事件 `cross_month_warn`）、`block`（409 `cross_month`） |

`type` 可取值：

- 销售与库存：`sale_order`、`dispatch`、`sale_return`、`sale_invoice`、`sale_out`、`purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`transfer`。
- 应收：`ar_receipt`、`ar_bill`、`ar_refund`。
- 应付一侧：`purchase_invoice`、`ap_payment`、`ap_bill`、`ap_refund`。

取哪一行：

- 只看 `type` 相同的行，最具体的一行生效：写了账套号的优先于 `"*"`，其次写了操作的优先于 `"*"`。没有匹配的行按 `off`。
- 同一 (`acc`, `type`, `op`) 写两行，整份文件无效（与其他错误一样保留上一份有效策略）。

日期怎样取：

- 登录日期是请求的 `date`（缺省为 `U8CO_TIMEZONE` 的今天），即桥登录 U8 用的日期。
- 单据日期取请求体 `head` 里的表头日期，键名不区分大小写，去首尾空白后取 `yyyy-MM-dd`。表头日期字段见下表。
- 没给或为空时 U8 用登录日期，不检查。
- 给了但不是日期（如 `2026/11/30`）且该行不是 `off` 时 400 `bad_request`，`field` 为 `head.<键>`。
- 新增、生单只看 `head`。其余操作（修改、删除、审核、弃审、应收审核 `arap_verify`、关闭、变更、表头修正、税额修正、取消货位、锁定等）由桥在登录后按单据主键读表头里存的日期。
- 请求体另带新日期（修改、变更）时，两个日期均须与登录日期同月，将单据改至其他月份同样拦截；确需跨月修改时，由管理员临时将该行改为 `warn` 或 `off`。

| 单据 | 表头日期字段 |
| --- | --- |
| `transfer` | `dTVDate` |
| 收付款单、应收应付单 | `dVouchDate` |
| 采购发票 | `dPBVDate` |
| 其他 | `dDate` |

特定操作：

- 制单 `arap/voucher` 按来源单据的 `type`（如 `sale_invoice`、`ar_receipt`）和 `op` `voucher` 取规则，合并制单逐张检查。
- 凭证重做 `arap/voucher/redo` 按凭证引用的来源单据类型（全部 8 类 AR/AP 单据）取规则，`op` 为 `voucher_redo`。
- 凭证重做的 `repair`（补完上次中断的重做）同样按凭证引用的发票检查：发票与此刻不同月、规则为 `block` 时，须用发票所在月份的登录日期重发。
- 删除限额领料单时，连带删除的每张材料出库单按 `material_out` 的 `delete` 检查日期。
- 不检查：`arap/process/voucher`（处理制单，没有来源单据）、`ia/voucher`（存货核算制单）、核销（`arap/writeoff*`，不是单据类型）。
- 制单带 `with_arap_verify` 时先做的应收审核只在预演里模拟，按制单这一次（`op` `voucher`）判断，不另按 `verify` 判断。

判定位置与返回：

- 桥在登录之后、执行之前判定（所有写路由都经过，含预演）。
- API 在调桥之前只看请求体 `head` 的日期（不同月且为 `block` 时 409，不是日期时 400），读不到已有单据存的日期。
- 带 `Idempotency-Key` 的请求 API 不提前判断，交给桥在幂等重放之后判断：丢了响应的重试（例如第二天不带 `date` 重发）照样拿到原结果，不会被 409 挡下后另写一张。
- 拒绝时 409 `cross_month`「登录日期与单据日期不在同一个月」，`detail` 为 `{type, op, doc_date, login_date}`（`yyyy-MM-dd`）。预演同样拒绝。
- 一次涉及多张单据时是第一张不同月的单据，另带 `id`。

只用跨月检查、不加其他限制的最小文件（没有冻结、时段、放行规则、限额、许可保护）：

```json
{
  "version": 1,
  "unlisted": "allow",
  "sameMonth": { "rules": [ { "acc": "*", "type": "dispatch", "op": "*", "mode": "block" } ] }
}
```

- 这样的文件除跨月检查外不改变任何写入的结果。
- 和其他策略文件一样，配置后文件缺失或无效时写入全部拒绝。
- 桥仍按账套记写入次数（`write-quota.json`），只是不限额。

#### 判定顺序与错误码

API 在调桥之前、桥在解密口令之前（登录前）各判定一次；桥在任务出队后按当时的策略再判定一次，排队期间生效的冻结、时段变化在此拦截。以最先不通过的一步为准：

| 步 | 条件 | HTTP | 错误码 | 消息 |
| --- | --- | --- | --- | --- |
| 1 | 没有可用策略（文件不存在、首次加载即无效） | 503 | `write_policy_unavailable` | 写入策略不可用 |
| 2 | `freeze.global`，或账套在 `freeze.accounts` 中 | 503 | `write_frozen` | 写入已冻结（有原因时「写入已冻结：<原因>」） |
| 3 | 今天在 `denyDates` 中，或此刻不在任何 `windows` 时段内 | 503 | `write_window` | 当前时段不允许写入 |
| 4 | 账套未列出且 `unlisted` 不是 `allow`，或列出的账套没有规则匹配 | 403 | `write_not_allowed` | 该账套不允许此写入（`detail` 带 `type`、`op`） |
| 5 | 列出的账套的操作员名单不通过 | 403 | `operator_not_allowed` | 该操作员不能在此账套写入 |
| 6 | `lines` 行数超过 `maxLines` | 400 | `write_limit` | 行数超过上限（`field=lines`，`detail` 带 `max`、`actual`） |
| 6 | 金额或汇率无法识别 | 400 | `write_limit` | 金额或汇率无法识别，按超过上限处理 |
| 6 | 金额超过 `maxAmount` | 400 | `write_limit` | 金额超过上限（`detail` 带 `max`、`actual`） |
| 7 | 许可状态在 `holdWritesWhen` 中（只在桥上） | 503 | `u8_license_full` | U8 许可点数已满（full），接口暂停写入，请稍后重试（`near`、`unknown` 时为「紧张」） |
| 8 | 账套写入限额已满（只在桥上） | 429 | `write_quota` | 已超过账套写入限额（`detail.retry_after_seconds`） |
| 9 | 新的 U8 登录达到 `maxConcurrentLogins`（只在桥上，读写都计） | 503 | `u8_license_hold` | 接口登录已达上限，请稍后重试 |
| 10 | `sameMonth` 为 `block`，且登录日期与单据日期不在同一个月（桥在登录之后；API 只看 `head` 日期、不带幂等键时） | 409 | `cross_month` | 登录日期与单据日期不在同一个月（`detail` 带 `type`、`op`、`doc_date`、`login_date`） |

适用范围：

- 预演（`dry_run`）同样经过第 1–7 步；第 8 步对预演只检查不计数（已满时同样 429）。
- 第 4、5 步：未列出、按 `unlisted: "allow"` 放行的账套不查操作员名单。
- 带幂等键的重放同样经过第 1–6 步；被拒绝时不登记该键。

第 6 步的行数：

- 只对 `create`、`update`、`generate` 计，按请求体 `lines` 数组的元素个数。
- 不带 `lines` 的整单生单不受限，`gl/vouchers/reverse`、`gl/vouchers/copy` 也不带行。

第 6 步的金额：

- 只对 `ar_receipt`、`ap_payment`、`ar_refund`、`ap_refund` 的 `create`、`update` 计。
- 取本次请求各行合计的绝对值：每行取本币 `iamt`，没有时取原币 `iamt_f` × 表头 `iexchrate`（未给汇率按 1）。
- 没有一行带金额（例如只改表头）时不检查。数字按写入时相同的规则解析（允许指数写法，如 `6e6`）。
- 上限只按本次请求中的行计，不含单据上未改动的行。
- 不覆盖：`notes/create`（生成收款单）、坏账收回（`arap/bad_debt` 生成收款单）、期初单据 `openings/arap`、全部参照生单。

配置了 `maxAmount` 时，下列情况一律按超限返回 400：

- 金额或汇率无法解析、类型不正确，或超出数值范围。
- 同一字段有只差大小写的两个键。
- 修改时某行只给 `iamt_f` 而未给 `iamt`（外币修改须连同本币一起给）。

重试与幂等键：

| 错误 | API 的 `Retry-After` |
| --- | --- |
| `write_policy_unavailable`、`u8_license_hold` | 30 秒 |
| `write_frozen`、`write_window` | 300 秒 |
| `write_quota` | 取桥给出的秒数，没有时 60 秒 |

- 503 和 429 可以重试。桥本身不发 `Retry-After` 头，只在 `detail.retry_after_seconds` 中给出。
- 403、400、409 `cross_month` 不要原样重试（`cross_month` 换成单据所在月份的登录日期，或调整策略）。
- 这些错误都保证没有写入，不占幂等键，同一个 `Idempotency-Key` 可以再次使用。
- 桥在登录后拒绝的 `cross_month` 也会放掉幂等台账里本请求占的键。

#### 重载

桥每隔 `reloadSeconds`（尚无有效策略时每 2 秒）读取一次文件，按内容的 SHA-256 判断是否变化（不看修改时间和长度）：

| 文件情况 | 结果 | 审计事件 | `state` |
| --- | --- | --- | --- |
| 内容有效 | 整份换为新策略 | `write_policy_loaded` | `ok` |
| 内容无效 | 保留上一份有效策略；启动时即无效则写入全部拒绝 | `write_policy_invalid`（带原因） | `invalid` |
| 文件被删除 | 写入全部拒绝 | `write_policy_missing` | `missing` |
| 读取出错（权限、占用） | 状态不变，下一轮再读 | 无 | 启动时即无法读取显示 `missing` |

- API 没有后台线程：判定或健康检查时距上次读取已过 `reloadSeconds` 即重读，规则相同，日志写入 `u8co.api`。
- 修改文件时先写临时文件再改名替换，不要在原文件上就地编辑。

#### 修改策略 {#policy-edit}

三种方式，格式和判定相同：直接改文件（按上文「重载」生效）；Windows 上用 `set-policy.ps1`（桥和 API 一起改）；Docker / Linux 上用 `u8co-api policy`。命令会先校验，再列出与现有策略的差异，放宽项要逐个确认。

**Windows**（以管理员身份运行，管理工具调用同一脚本）：

```powershell
.\set-policy.ps1 -Policy .\write-policy.json                        # 应用一份策略；从标准输入读写 -Policy:-
.\set-policy.ps1 -Policy .\write-policy.json -Confirm 801.add.sale_order.verify
.\set-policy.ps1 -Freeze all -Reason "月末结账"                      # 或 -Freeze 801,802
.\set-policy.ps1 -Unfreeze
.\set-policy.ps1 -Undo                                              # 换回上一版
```

用 `powershell.exe -File` 调用脚本并从标准输入给出内容时，参数写成 `-Policy:-`、`-PasswordFile:-`，中间不留空格：Windows PowerShell 5.1 不接受单独的 `-`。

- 同一台计算机上同时安装了桥和 API 时，两份文件内容相同（API 位于其 `config\write-policy.json`）；仅安装其一时仅修改已安装的服务。
- 原未启用策略时，脚本先写出策略文件，再写入 `writePolicyFile` / `U8CO_WRITE_POLICY_FILE` 并重启一次服务；后续修改无需重启。
- `-Policy` 的相对路径按执行脚本时的目录解析。
- `-Freeze` 在未启用策略时亦可使用：创建最小策略 `{"version": 1, "unlisted": "allow"}` 并附加冻结段，除冻结外不改变任何写入。
- 任一步失败时双方均恢复原状，仅恢复本次写入的内容：一侧在写入后又被其他会话修改时，保留该侧当前内容并在错误中说明。查看差异后、写入前策略被其他会话修改时，不写入，错误码 `conflict`；事先查看过的，使用 `-Expect <show --json 的 revision>` 从查看时起校验，桥和 API 服务均已安装时依次写两个，以逗号分隔。加 `-Json` 时结果带 `sides`、`changed`、`activated`、`differences`。

**Docker / Linux**：文件取环境变量 `U8CO_WRITE_POLICY_FILE`。要用命令修改时，挂载可写的目录（不要只挂载单个文件），容器内的运行账户要能写。

```bash
u8co-api policy show
u8co-api policy check < write-policy.json
u8co-api policy set --confirm 801.add.sale_order.verify < write-policy.json
u8co-api policy freeze 801,802 --reason "月末结账"
u8co-api policy unfreeze
u8co-api policy undo
```

每条命令可加 `--json`。没设 `U8CO_WRITE_POLICY_FILE` 时只能 `show`、`check`、`draft`，以及用 `--file <路径>` 指定策略文件的 `check` 和 `set`：文件已存在时与它比较，放宽项同样要确认；不存在时新建，再设置环境变量指向它（首次启用）。只改 Docker 一侧时桥上的文件不会变。

**差异和确认。** 每项差异有编号、是否放宽和一句说明。下列情况算放宽，写入时要在 `-Confirm` / `--confirm` 里写出编号：解除冻结、可写时间变多、去掉禁写日期、上限变大或取消、未列出账套由 `deny` 改 `allow`、新增放行的类型或操作、原来不能写的操作员变为能写、跨月检查由拒绝改为提示或不检查、登录上限或许可暂停条件放松。现有文件缺失或无效时写入本来全部拒绝，换成任何有效内容记一项放宽 `policy.unavailable`（全局冻结的内容也算：之后解除冻结只列出冻结这一项）。解除冻结命令视为已确认解除项。

**上一版。** 写入采用原子替换，沿用原访问权限，上一版保留为 `<文件>.prev`，仅支持回退一步；回退同样按放宽项确认。`.prev` 仅保存有效内容：现有文件缺失或无效时应用新策略，原 `.prev` 保持不变。现有文件缺失或无效时不能冻结、解除冻结或生成草稿（写入已全部拒绝），须先回退或应用一份有效策略。

**同时修改。** 应用、冻结、解除和回退先读完输入，再在 `<文件>.lock` 上加锁、重读现有文件、比较并替换；另一个命令占着锁超过 10 秒返回 `locked`。`set` 可带 `--expect`（桥的 `--write-policy set` 相同）：值是核对时那份文件原始字节的 SHA-256（十六进制，`show --json` 的 `revision`），没有文件时是 `none`；写入前现有文件与它不符时不写，返回 `conflict`。

**结果和退出码**（两侧相同）：`set` 成功时带 `changed`、`differences`、`file`、`activated`、`restart_required`。失败是 `{"ok": false, "code", "message"}`。退出码 0 成功；1 意外错误、命令行写法错误（`internal`、`usage`）或 `--expect` 不符（`conflict`）；2 执行了但结果为否；3 无权读写（`access_denied`）。

**桥的命令**（脚本和管理工具使用）：`show` 给出状态（`off` / `on` / `invalid`）、冻结、时段、缺省上限，以及按账套的放行内容（带中文名称）、操作员、限额、当天已写次数、是否只读，另给 `catalog`（单据类型和操作的中文名称，`types[].ops` 是该类型实际有的操作）；`check`、`set` 从标准输入读整份文档；`draft` 只生成改过冻结段的文档，不写文件。单独用 `set` 首次启用时写到 `<root>\write-policy.json` 并在 `config.json` 加 `writePolicyFile`，返回 `restart_required`。改动记审计事件 `write_policy_changed`。

#### 时区

桥按 Windows 本机时间判断 `windows`、`denyDates`；API 按 `U8CO_TIMEZONE`。两侧须指同一时区。

#### 限额（只在桥上）

按账套计已提交的写入：非预演，且结果为 2xx 或 504 `outcome_unknown`（可能已写入 U8，从严计入）。出队时先占一个名额，结束时成功的转为已提交、其余退回；在途写入也计入上限，同一账套并行写入不会超额。

- 每分钟：滑动 60 秒窗口，只在内存中，重启清零。
- 每天：按桥的本地日历日，保存在审计目录下的 `write-quota.json`（`{"date": "yyyy-MM-dd", "counts": {"801": 12}}`），重启后当天继续累计。
- 未配置审计目录时不落盘。文件损坏时从零开始并记 `write_quota_load_failed`。
- 429 的 `retry_after_seconds`：日限额到本地午夜；分钟限额到窗口中最早一笔满 60 秒（至少 1 秒）；名额全被在途写入占用时 5 秒。
- 幂等重放不入队，不计数。

#### 许可保护（只在桥上）

`holdWritesWhen`：桥的许可状态（`ok` / `near` / `full` / `unknown`，同健康检查的 `license`）在列表中时暂停写入，503 `u8_license_full`。

- 出队时对所有写入判定一次（含复用缓存登录的），新登录时对写路由再判定一次；读路由不受影响。
- 写了 `unknown` 时，桥尚未采到许可数据即会暂停全部写入。

`maxConcurrentLogins`：本进程同时存在的 U8 登录（含 `loginReuse` 保留的闲置登录）达到上限时，新登录（读写都计）返回 503 `u8_license_hold`。

- 到达上限时桥先关闭本线程闲置的缓存登录再判定一次；仍不够时让所有线程在下一次空闲清理时关闭闲置登录，本次请求仍返回 503。
- 复用缓存中的登录不算新登录；同一请求内的嵌套登录（库存期初按启用日期另登录一次）不另计。
- U8 许可按「工作站 × 子系统」计点，同一台机器多次登录不多占点；该上限保护的是本机进程和 `UA_TaskLog` 登记，不是许可总数。
- `--check-config` 在该值小于 2 时警告（读写并发时会频繁 503）；开启 `loginReuse` 而上限不大于 `staWorkers` 时警告（各写线程缓存的闲置登录会占满名额）。

### 按账套串行写入

`serializeWrites` 的取值见第 1 节「写闸门」。`"account"` 在多个账套同时日常读写时可缩短排队。

- `"account"` 只串行同一账套的写入。
- `UFSystem` 中所有账套共用的部分在不同账套之间不串行：审批流终审后的孤儿任务清理（`UA_Task` / `UA_TaskLog`）、审批流和许可的任务登记。
- 并行写入可能让 U8 组件中的写线程一起卡住，因此缺省为全局串行。
- 跨账套并行须先在测试账套上验证（含两个账套同时做审批流终审），再开启。

### 审计和健康检查

桥的审计行：

| 字段 | 内容 |
| --- | --- |
| `caller` | API 送来的调用方标识 `<信任项名>:<客户端>`，过长或含控制字符时换成哈希。只读例外的 `callers` 项不看它，看单独发来的 `caller_trust` |
| `op` | 分类后的操作，读路由为空 |
| `policy` | 策略第 1–6 步的结果：`allow` 或拒绝的错误码 |
| `perm_missing` | `writePermission` 为 `log` 时操作员缺的功能编码，不缺时没有这个字段 |

`policy` 的其他取值：只读账套为 `account_read_only`；未配置策略为空；跨月检查拒绝时为 `cross_month`，`warn` 放行时为 `cross_month_warn`。限额、许可的拒绝记在 `outcome` 和消息中，`policy` 仍为 `allow`。

API 的审计行包含 `type`（单据类型或路由族）、`op`、`outcome`（桥成功为 `ok`，否则为桥或 API 策略的错误码）。

健康检查的 `write_policy`：

- 未配置时为 `{"state": "off"}`。
- 配置后为 `{state, version, loaded_at, freeze: {global, accounts}, window_open}`。
- `state` 为 `ok` / `invalid` / `missing`；`loaded_at` 为 UTC；`window_open` 已计入 `denyDates`。
- 策略里有 `sameMonth` 时另有 `same_month: {hash, rules}`。`rules` 是文件里的各行，不含 `comment`。
- `hash` 是解析后的 `sameMonth` 段按键排序、无空白的规范 JSON 的 SHA-256 十六进制。同一份文件桥与 API 算出的值相同，可用来核对两侧和调用方的配置是否一致。
- API 的 `/v1/co/health` 透传缺省桥（顶层）和各分流桥（`routes[].write_policy`）的值，另给出 API 自身的 `api_write_policy`。

`--check-config` 打印策略文件的路径和状态（未配置 / 文件不存在 / 有效：版本、冻结、此刻是否可写 / 无效：原因），以及 `serializeWrites`、`enableReplicatedWrites`、`testAccounts`、`readOnlyAccounts` 的取值。

监控建议，下列情况应告警：

- 健康检查 `write_policy.state` 不是 `ok`。
- `window_open` 在工作时间为 `false`，或 `freeze` 非预期。
- `replicated_writes` 在面向非测试账套的桥上为 `true`。
- 审计中出现 `write_policy_invalid`、`write_policy_missing`、`outcome_unknown`、`write_quota`。

### 预演检查清单

在与目标环境同版本 U8、同样账套选项的测试账套上，按拟定配置完整执行一遍。多账套并行写入时，在同等数量的测试账套上预演。

- [ ] 预演使用独立的桥实例：`allowedAccounts` 只有预演用的测试账套，`enableReplicatedWrites` 为 `false`、`testAccounts` 为空（第二级写入必须返回 403）。
- [ ] `writePolicyFile` 指向策略草案：`unlisted: "deny"`；每个账套的 `allow` 只列实际需要的写入（未确认的账套写 `"allow": []`）。
- [ ] 策略草案的 `windows`、`denyDates`、`defaults`、`quotas`、`maxAmount` 按拟定值。
- [ ] API 的 `U8CO_WRITE_POLICY_FILE` 指向同一份内容，`U8CO_TIMEZONE` 与桥所在机器一致；`U8CO_ACCOUNTS` 只有预演用的测试账套，不含待开放的账套。
- [ ] `loginReuse`、`serializeWrites`、`license.maxConcurrentLogins`、`holdWritesWhen` 按拟定值；`--check-config` 没有警告。
- [ ] 调用方的实际业务流程用预演（`dry_run`）走一遍，确认每一步都被放行、未列出的写入返回 403；第二级写入返回 403 `feature_disabled`。
- [ ] 冻结演练：写 `freeze.accounts`，确认写入返回 503 `write_frozen`、读路由正常、在途写入照常完成；解冻后恢复。
- [ ] 无效文件演练：写入带未知键的文件，确认 `state` 变为 `invalid`、旧策略照常生效、审计有 `write_policy_invalid`；改回后 `state` 回到 `ok`。
- [ ] 限额演练：将 `writesPerMinute` 调小，确认 429 带 `Retry-After`，同一幂等键等待后重发可成功。
- [ ] 审计：写入行有 `caller`、`operator`、`acc`、`type`、`op`、`policy`、`outcome`；监控能收到上一节的告警。
- [ ] 若开启 `serializeWrites: "account"`，在多个测试账套上并行写入（含审批流终审），确认没有卡住、没有孤儿任务残留。
- [ ] 预演结束后，测试账套的策略恢复为测试用配置，或按需保留。

### 开放检查清单

每次只开放一个账套，确认稳定后再开放下一个。

- [ ] 预演检查清单全部通过，使用的是同一份策略草案。
- [ ] 策略中该账套的 `allow` 已由业务负责人确认；首批只放行最常用、最容易核对的写入（例如订单新增、审核），不使用 `"*"`。
- [ ] 调用方使用的 U8 操作员只有所需的功能权限、数据权限和字段权限，不使用账套主管；需要时用 `operators.allow` 限定操作员。
- [ ] 待开放的账套不在任何桥的 `testAccounts` 中，该桥的 `enableReplicatedWrites` 为 `false`。
- [ ] 只读账套已列入 `readOnlyAccounts` 和 `U8CO_READONLY_ACCOUNTS`。
- [ ] 若用只读例外做窄开放：`U8CO_READONLY_EXCEPTIONS` 与桥 `readOnlyExceptions` 内容相同；撤回为去掉该配置并重启。
- [ ] 桥：`allowedAccounts` 加入该账套（重启桥），`writePolicyFile` 已配置且健康检查 `write_policy.state` 为 `ok`。
- [ ] API：`U8CO_ACCOUNTS`、令牌的账套声明、信任项的 `accounts`、按账套分流的桥配置（如有）加入该账套，API 的策略文件同步。
- [ ] 先将该账套写入 `freeze.accounts`，确认读路由和健康检查正常，再在约定时间解冻。
- [ ] 指定冻结的负责人和操作步骤（修改策略文件的 `freeze`，不必重启）；月末结账、盘点等时段提前写入 `denyDates` 或 `freeze`。
- [ ] 监控和告警指向桥和 API。
- [ ] 开放后设观察窗口，到期冻结写入，逐行核对审计：每个 `outcome_unknown` 都要有结论，检查 `write_not_allowed` 中是否有应放行而未放行的写入。
- [ ] 稳定运行后再按业务需要逐步扩大 `allow`，每次扩大同样先在测试账套上预演。

## 4. Python 客户端

没有缺省的桥地址。各项设置按下列顺序取第一个有值的（模块 `co/client/u8co_settings.py`）：

| 设置 | 来源（按优先级） |
| --- | --- |
| 桥地址 | `--base-url`，然后环境变量 `U8CO_BASE_URL`，然后客户端配置文件的 `base_url` |
| 共享密钥 | 环境变量 `U8CO_SECRET`，然后 `U8CO_SECRET_FILE` 指向的文件，然后客户端配置文件的 `secret_file`。不接受命令行参数 |
| 口令 | 只在终端提示时输入，没有 `--password` |

客户端配置文件缺省为 `~/.config/u8co/client.json`，可用环境变量 `U8CO_CLIENT_CONFIG` 更换位置：

```json
{"base_url": "http://192.0.2.10:18089/u8co", "secret_file": "~/.config/u8co/bridge-secret.hex"}
```

密钥文件不能给属组和其他用户任何权限（`0600` 或 `0400`），内容为一行 64 位小写十六进制。

调用统计命令（`stats usage`、`stats candidates`）和权限自检命令（`perm-check`）调的是 API 服务而不是桥，不需要上面几项：

| 设置 | 来源（按优先级） |
| --- | --- |
| API 地址 | `--api-url`，然后环境变量 `U8CO_API_URL`。除本机回环地址外必须是 https |
| 访问令牌 | `--token-file`，然后 `U8CO_API_TOKEN_FILE` 指向的文件（权限要求同密钥文件），然后环境变量 `U8CO_API_TOKEN`。不接受命令行参数。内容是 OIDC 访问令牌或 `u8co_` 开头的调用方密钥 |

令牌须带读或写权限，并来自设置了相应开关的信任项：调用统计命令要 `stats: true`，`perm-check` 要 `perm_evaluate: true`。

## 5. 本地 MCP 服务 `mcp.json`

`mcp/` 中的 `u8co-mcp` 运行在使用者本机，由 AI 客户端（Claude Code、Claude Desktop、Cursor 等）以子进程启动，经 HTTPS 调用 API 服务（`/v1/co/*`）。安装和各客户端的接入见 [MCP](mcp.md)。

配置文件缺省为 `~/.config/u8co/mcp.json`，可用环境变量 `U8CO_MCP_CONFIG` 更换位置，样例在 `mcp/mcp.example.json`。配置文件中不存放任何密钥，仅填写密钥文件路径；切勿将真实配置提交到仓库。

```json
{"base_url": "https://u8co.example.com",
 "token": {"type": "client_credentials", "token_url": "https://auth.example.com/oauth/token",
           "client_id": "mcp-client", "client_secret_file": "~/.config/u8co/mcp-client-secret", "scope": "openid"},
 "u8": {"acc": "801", "year": "2026", "operator": "op001", "password_file": "~/.config/u8co/mcp-u8-password"},
 "read_only": false, "timeout_s": 90, "long_timeout_s": 1000, "ca_file": null}
```

**服务与超时**

| 键 | 说明 |
| --- | --- |
| `base_url` | 必填。API 服务的地址，不带 `/v1/co`。见下文「地址规则」 |
| `token` | 必填。Bearer 令牌的来源，见下文「令牌来源」 |
| `read_only` | 缺省 `false`。`true` 时不提供写工具 `u8_write`，调用也被拒绝。只读场景建议同时使用只读令牌 |
| `timeout_s` | 调用 API 的超时秒数，1 到 600，缺省 90（须大于桥的 75 秒）。`reports/uap/run` 不低于 180 秒 |
| `long_timeout_s` | 长时操作调用 API 的超时秒数。见下文「长时操作超时」 |
| `ca_file` | 可选，自签证书时的 CA 文件（PEM）。TLS 证书校验始终开启 |
| `timezone` | 可选，缺省登录日期按哪个时区取今天，写法同 `U8CO_TIMEZONE`；不写时用本机时区。IANA 时区名需要 tzdata（Windows 上的 Python 须安装 `tzdata` 包） |
| `allow_insecure_http` | 缺省 `false`。见下文「地址规则」 |
| `http` | 可选，HTTP 方式的监听设置。见下文「HTTP 方式」 |
| `person_proxy` | 可选，身份绑定服务。仅 `token.type` 为 `incoming` 时可配（其他方式配置了启动失败）；配置了 `mgmt` 时必填 |
| `mgmt` | 可选，经营管理查询（`u8_mgmt_*` 工具）。见下文「经营管理（`mgmt`）」 |

地址规则：

- `base_url` 必须是 `https://`，只有本机回环地址（`localhost`、`127.0.0.1`）可以用 `http://`；不能带用户名、口令、查询串。
- `allow_insecure_http: true` 时 `base_url` 可以使用非回环地址的 `http://`（例如 HTTP 方式与 API 同在一个容器网络：`http://u8co-api:8080`）。
- 它只能与 `token.type: incoming` 一起使用，其他令牌类型设置后启动失败；只放宽 `base_url`，`token_url` 仍须 `https://`。

长时操作超时（`long_timeout_s`）：

- 适用于 `ia/post`、`ia/period_end`、`module` 为 `ia` 的 `openings/post`，以及 `module` 为 `ia` 或 `through` 为 `true` 的 `periods/close`。
- 不小于 `timeout_s`、不大于 7300；不写时取 1000 与 `timeout_s` 中的较大者。
- 桥对这几条路由等 `iaCommandSeconds` + 60 秒（缺省 960，最多 7260），API 的 `U8CO_BRIDGE_LONG_TIMEOUT` 也须相应放长。

**缺省 U8 身份（`u8`）**

| 键 | 说明 |
| --- | --- |
| `u8.acc`、`u8.operator` | 必填（`token.type` 为 `incoming` 时整个 `u8` 段可以省略）。三位账套号和 U8 操作员编码，注入到每个请求体中 |
| `u8.year` | 可选，四位账套库年度；省略时由 API 按登录日期取 |
| `u8.password_file` | U8 操作员口令文件。也可改用环境变量 `U8CO_MCP_PASSWORD`（优先；只用于 `u8` 段，`identities` 各项必须写口令文件） |
| `u8.name` | 可选，缺省身份的名称，缺省 `default`。规则见「`identities`」 |
| `u8.label` | 可选，身份说明，不超过 32 个字符、不含控制字符，列在工具参数 `as` 的说明里 |
| `u8.read_only` | 可选，缺省 `false`。`true` 时缺省身份不能调写路由（调用返回 `read_only`） |

**令牌来源（`token`）**

| `token.type` | 键 | 行为 |
| --- | --- | --- |
| `client_credentials` | `token_url`、`client_id`、`client_secret_file`（必填），`scope`（可选） | 向身份提供方的令牌端点用 client credentials 换取令牌，缓存到过期前 60 秒；API 回 401 时丢弃缓存重取一次。`token_url` 的地址规则同 `base_url` |
| `file` | `path` | 每次调用重新读取该文件。内容是调用方密钥，或由外部工具刷新的 OIDC 令牌 |
| `env` | `name` | 每次调用读取该环境变量 |
| `incoming` | 无 | 只用于 HTTP 方式：每个 HTTP 请求的 `Authorization: Bearer` 令牌原样转给 API。本服务不持有客户端密钥，不缓存、不刷新令牌 |

**其他身份（`identities`）**

可选，1 到 15 项（连同 `u8` 最多 16 个）。须同时有 `u8`（缺省身份）；`token.type` 为 `incoming` 时不能配置。

| `identities` 各项的键 | 说明 |
| --- | --- |
| `name` | 必填。身份名称，`^[a-z][a-z0-9_-]{0,31}$`，在 `u8` 和全部 `identities` 中不能重复；工具参数 `as` 取这个值 |
| `label` | 可选，说明，规则同 `u8.label` |
| `acc`、`operator` | 必填。三位账套号和 U8 操作员编码 |
| `year` | 可选，四位账套库年度，规则同 `u8.year` |
| `password_file` | 必填。该操作员的口令文件 |
| `read_only` | 可选，缺省 `false`。`true` 时该身份不能调写路由 |

- 不认识的键、名称重复、两个身份的账套、操作员、年度都相同，均启动失败（错误里只有键路径，没有密钥内容）。
- 工具选身份的方式、只读和审计见 [MCP](mcp.md)「多个 U8 身份」。
- 建议 API 信任项的 `operators.allow` 只写配置的这些操作员（[授权键](authentication.md#授权键)）。

**经营管理（`mgmt`）**

| `mgmt` 的键 | 缺省 | 说明 |
| --- | --- | --- |
| `accounts` | 必填 | 1 到 32 项，各账套的只读登录 `{acc, operator, password_file}`，账套不能重复，每个账套的口令放在各自的口令文件中 |
| `claim` | `u8co_mgmt` | 令牌中表示经营管理权限的声明名，须与 API 信任项的 `mgmt_claim` 一致（API 一侧没有缺省值，须显式配置同一名称） |
| `scope` | 无 | 表示经营管理权限的 scope 值，须与 API 信任项的 `mgmt_scope` 一致。字母或下划线开头，只含字母、数字和 `_.:/-` |
| `accounts_claim` | `u8co_accs` | 令牌中列出可用账套的声明名。见下文 |
| `enabled` | `true` | 是否启用经营管理工具 |

`accounts_claim`：

- 须与 API 信任项的 `accounts_claim` 一致；信任项没配 `accounts_claim` 时写空串 `""`，表示不看。
- 以上两条和下面的「工具何时列出」针对 JWT。令牌是 API 服务的调用方密钥（`u8co_` 开头）时见下文「调用方密钥」。
- 工具未给 `accounts` 时只取配置中声明里有的账套；令牌没有该声明，或声明值不是数组、字符串时一个也不取。
- 没有可取的账套时工具报 `bad_arguments`，不发出请求。

工具何时列出：`enabled` 为 `true`，且当前令牌（JWT）载荷中 `claim` 声明为 `true`，或配置了 `scope` 而令牌的 `scope` / `scp` 含该值。本服务只解码载荷、不验签，API 仍按信任配置校验。

调用方密钥：密钥里看不出权限和账套，由 API 判断。

- `enabled` 为 `true` 且没有配 `person_proxy` 时列出经营管理工具；`claim`、`scope`、`accounts_claim` 不起作用。
- 配了 `person_proxy` 时不列出：身份绑定服务按令牌的 `sub` 找人，不能用密钥。
- 工具未给 `accounts` 时取 `mgmt.accounts` 的全部账套。密钥没有经营管理权限，或不含其中某个账套时，API 返回 403；只查部分账套时用 `accounts` 指明。

`incoming` 方式的限制：

- `mgmt.accounts` 各项只写 `{acc}`，写了 `operator` 或 `password_file` 即启动失败。
- 不允许 `u8.password_file` 和环境变量 `U8CO_MCP_PASSWORD`。
- `person_proxy` 写在顶层；写在 `mgmt` 里启动报错「mgmt.person_proxy 已移到顶层 person_proxy」。

**密钥、日期与权限**

- 密钥文件（客户端密钥、令牌文件、U8 口令文件）必须是普通文件，不给属组和其他用户任何权限（`chmod 600`），内容去掉首尾空白后不能为空，否则启动或调用时报错（错误中只有路径）。路径中的 `~` 会展开。
- 登录日期 `date` 缺省取 `timezone` 时区的今天，没写 `timezone` 时取本机今天。
- 工具的 `body` 中不能出现 `acc`、`operator`、`password`、`password_enc`（工具报错），账套和操作员只能来自配置；`year`、`date` 可以覆盖。
- 给 MCP 单独一把调用方密钥，或在身份提供方单独登记一个客户端（例如 `mcp-client`），只授予需要的读写权限和账套（[调用方认证](authentication.md)），并在 U8 中给它使用的操作员最小的功能和数据权限。

### HTTP 方式（多人共用）

`u8co-mcp --http`（或配置 `http.enabled: true`）以 MCP Streamable HTTP 方式监听 `http.path`，供 AI 平台按用户接入。

样例 `mcp/mcp.http.example.json`，容器镜像和 Compose 示例见 `mcp/Dockerfile`、`mcp/compose.example.yml`。

启动条件：

- `token.type` 必须是 `incoming`，否则不启动（退出码 2），以免共享的机器令牌暴露在网络上；`incoming` 也只能用于 HTTP 方式。
- 必须配置 `read_only: true`，否则不启动（退出码 2）。

工具与身份：

- 没有 `person_proxy.accounts` 时只提供 `u8_guide` 和 `u8_mgmt_*`；配置后另提供 `u8_describe`、`u8_read`、`u8_resolve`、`u8_report_uap`，各带 `acc` 参数。
- `u8_write`、`u8_idempotency_get` 不提供，不能配置 `identities`，`u8` 段可以省略。
- 工具列表、经营管理门控（`mgmt.claim` / `mgmt.scope`）和缺省账套（`mgmt.accounts_claim`）按本次请求的令牌计算。
- 令牌 `sub` 是 UUID 时调用 API 另带 `http.user_header` 头（只记审计）。
- 经营管理查询和通用读取都不保存共用的 U8 登录，每次调用经顶层 `person_proxy`（部署方自行运行的身份绑定服务）以调用者本人绑定的 U8 操作员执行。
- 协议、连接限制、令牌校验和身份绑定服务的接口见 [MCP](mcp.md)「托管（HTTP 方式，多人共用）」「身份绑定服务」。

| `http` 的键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | `true` 时不加 `--http` 也以 HTTP 方式运行 |
| `host` | `127.0.0.1` | 监听地址，命令行 `--host` 覆盖 |
| `port` | `8095` | 监听端口，命令行 `--port` 覆盖 |
| `path` | `/mcp` | 路径 |
| `user_header` | `X-U8co-User` | 与 API 的 `U8CO_USER_HEADER` 一致 |
| `allowed_origins` | 空 | 为空时带 `Origin` 头的请求一律 403；浏览器直连时列出允许的来源，如 `https://chat.example.com` |

| `person_proxy` 的键 | 说明 |
| --- | --- |
| `url` | 必填。身份绑定服务的地址，原样使用。规则同 `base_url`（`allow_insecure_http` 也放宽它，例如同一容器网络中的 `http://binding:8000/v1/bindings/as-person`） |
| `token_file` | 必填。本服务调用身份绑定服务的服务令牌文件（权限要求同其他密钥文件），每次调用重新读取，可在线轮换 |
| `timeout_s` | 可选，1 到 600 秒，缺省同顶层 `timeout_s` |
| `accounts` | 可选，通用读取工具可查的账套，1 到 32 个不重复的三位账套号；不写则不提供通用读取工具。只有一个账套时工具的 `acc` 可省略，多个时必填（`u8_describe` 总可省略，只有查字段才要） |

在 API 的信任配置中为这类用户令牌单独设一项（`mgmt_claim`、`accounts_claim`），不要给机器客户端加 `mgmt_claim`。

## 6. 事件服务

事件服务（`events/`）的配置是一个 JSON 文件，各键见 [单据事件](events.md)。环境变量只覆盖路径，不覆盖行为开关。

发布目标由 `publisher.kind` 决定：`redis`（缺省，Redis Streams）、`http`（[HTTP 推送](events.md#7-http-推送)，用 `push` 节，不需要 Redis）、`stdout`（开发调试）。

| 变量 | 覆盖 | 说明 |
| --- | --- | --- |
| `U8CO_EVENTS_CONFIG` | 配置文件路径 | 命令行 `--config` 优先；缺省 `/etc/u8co-events/config.json`（Windows：`%ProgramData%\U8Co\events\config\config.json`） |
| `U8CO_EVENTS_STATE` | `state_path` | SQLite 状态库路径 |
| `U8CO_EVENTS_SECRET_FILE` | `bridge.secret_file` | 桥的共享密钥文件 |
| `U8CO_EVENTS_REDIS_PASSWORD_FILE` | `redis.password_file` | Redis 口令文件，只用于 `publisher.kind=redis` |

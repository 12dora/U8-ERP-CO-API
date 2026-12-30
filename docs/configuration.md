# 配置参考

U8 连接服务（桥）的应用服务器、账套白名单和来源 IP 须在 `config.json` 中填写。未填写时服务可启动，请求被拒绝。缺省值偏安全：

- 白名单为空即拒绝全部请求，无缺省桥地址。
- 密钥和口令仅从文件或环境变量读取，不接受命令行参数。

本文为配置项参考手册。各写入的风险分级见[已知限制](limitations.md)「写入分级」。

| 节 | 内容 |
| --- | --- |
| 1 | U8 连接服务（桥）的运行目录、`config.json`、安装脚本、密钥与命令行 |
| 2 | API 服务的环境变量与站点文件 |
| 3 | 写入控制与账套开放 |
| 4 | Python 客户端 |
| 5 | 本地 MCP 服务 |
| 6 | 事件服务的环境变量 |

## 1. U8 连接服务（桥）

U8 连接服务运行于 Windows 平台（U8 应用服务器）。

### 运行目录

程序、配置、密钥和日志均位于同一运行目录（下文写作 `<root>`）：

| 文件 | 内容 |
| --- | --- |
| `<root>\bin\u8co-bridge.exe`、`u8co-bridge.exe.config` | 程序和 CLR 配置 |
| `<root>\config.json` | 服务配置 |
| `<root>\secret.hex` | 连接密钥，一行 64 位小写十六进制 |
| `<root>\sql.json` | 可选，专用 SQL 登录 |
| `<root>\logs\u8co-yyyyMMdd.log` | 审计日志（缺省位置），超期按 `auditLogRetentionDays` 清理 |
| `<root>\logs\write-quota.json` | 写入策略的日限额计数 |
| `<root>\compat\baseline.json`、`state.json` | 兼容性自检的基线与状态文件 |
| `<root>\unhandled.log` | 未处理异常与程序集解析诊断 |
| `<root>\startup-error.txt` | 启动失败原因 |

`<root>` 缺省为 `%ProgramData%\U8Co\u8co`，由命令行 `--root`（安装脚本 `-Root`）指定，须满足：

- 带盘符的绝对路径，至少位于盘符下两级，不含引号。
- `<root>` 的 ACL 仅授予 SYSTEM 和 Administrators。
- 各级上级目录均不可为重解析点，所有者须为 SYSTEM、Administrators 或 TrustedInstaller。
- 除上述三者与 CREATOR OWNER 外，无账户具备删除、改名、改权限或改所有者权限（允许新建）。
- `secret.hex`、`sql.json` 若授予其他 SID 读取、改权限或取所有权，服务拒绝启动。

上级目录不符合要求时安装脚本停止、服务拒绝启动，处理方式见[手动安装](manual-install.md#安装)。

### 最小 config.json

首次安装时，`co/bridge/install.ps1` 写入如下最小配置（地址为文档保留段；`999` 为 U8 演示账套号，部署时替换为测试账套）：

```json
{
  "listenPrefix": "http://+:18089/u8co/",
  "u8Server": "198.51.100.10",
  "allowedAccounts": ["999"],
  "allowedClients": ["192.0.2.20"],
  "u8Home": "C:\\U8SOFT",
  "mobilePush": false,
  "writePermission": "enforce"
}
```

配置加载规则：

- 仅在服务启动时读取，修改后须重启服务（`writePolicyFile` 指向的策略文件除外，见第 3 节）。
- 不在清单中的键一律拒绝，不论取值。
- 已知键类型或范围不正确则启动失败。
- 未填写的键使用缺省值。
- 升级时先升级二进制，再写入新键；回滚至不支持某键的版本前须先删除该键。
- 完整样例见 `co/bridge/config.example.json`。执行 `--check-config` 可查看实际生效值与警告；白名单为空或 `u8Home` 不存在时服务可启动，同时给出警告。

### 安装脚本参数

`co/bridge/install.ps1`（64 位 Windows PowerShell 5.1 或 PowerShell 7，管理员权限）：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `-Root` | `%ProgramData%\U8Co\u8co` | 运行目录 |
| `-ServiceName` | `u8co` | 服务名与同名防火墙规则（分组 `U8Co`），显示名「U8 CO Bridge (服务名)」。同名服务已存在时，其可执行文件须为 `<root>\bin\u8co-bridge.exe`，否则停止 |
| `-U8Server` | 无 | 首次安装必填，写入 `u8Server` |
| `-AllowedClients` | 无 | 首次安装必填，写入 `allowedClients` 与防火墙远程地址，逗号或空白分隔 |
| `-AllowedAccounts` | 空 | 写入 `allowedAccounts`。留空时服务可启动但拒绝所有账套，脚本给出警告 |
| `-TestAccounts` | 空 | 写入 `testAccounts`，逗号或空白分隔，每项三位数字 |
| `-Port` | 18089 | 与 `-ListenHost` 组成 `listenPrefix` |
| `-ListenHost` | `+` | 同上 |
| `-MobilePush` | 不给 | 开关参数。指定时新配置写 `"mobilePush": true`，否则 `false` |
| `-EnableReplicatedWrites` | 不给 | 开关参数。指定时新配置写 `"enableReplicatedWrites": true`，否则不写该键 |
| `-U8Home` | `C:\U8SOFT` | 写入 `u8Home`。已有 `config.json` 时以其中值为准，传入不一致值则停止 |
| `-ValidateOnly` | 不给 | 开关参数。仅核对参数与本机环境，不作修改，不写日志 |
| `-Json` | 不给 | 开关参数。标准输出末行为一行 JSON，格式见第 2 节「脚本输出」 |

- 脚本将服务的失败动作（SCM 进程恢复设置）设为「60 秒后重启、60 秒后重启、无操作」，重置周期 1 天（`sc failure <服务名> reset= 86400 actions= restart/60000/restart/60000//`），供异常退出与「登录状态不是 0 自愈」第二步恢复进程。
- 除 `-Root`、`-ServiceName`、`-U8Home` 外，其余参数仅在 `config.json` 不存在时生效；文件已存在时不覆盖，并逐项提示未生效参数。
- 新建 `config.json` 默认写入 `"writePermission": "enforce"`；已有配置不修改。
- `allowedClients` 为空或仅含回环地址时不创建防火墙规则。
- 脚本拒绝写入 `u8Home` 之下；U8 安装于非系统盘时，整盘均拒绝写入。

`uninstall.ps1`：

- `-Root`、`-ServiceName` 须与安装时一致；`-U8Home` 以 `config.json` 中值为准。
- `-Port` 仅在无 `config.json` 时用于删除 urlacl；未指定则不删除并给出警告。
- 仅删除可执行文件为 `<root>\bin\u8co-bridge.exe` 的同名服务与分组为 `U8Co` 的同名防火墙规则。

### config.json 键一览

以下列出全部顶层配置键。对象键 `uapReports`、`accountOps` 的子键见文末对应专题。

**站点、白名单与审计**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `listenPrefix` | 是 | 安装脚本写 `http://+:18089/u8co/` | 监听前缀，格式 `http://<主机>:<端口>/u8co/`。仅支持 `http`、路径固定 `/u8co/`；主机支持 `+`、`*`、主机名、IPv4、`[IPv6]`；端口 1–65535 |
| `u8Server` | 是 | 无 | U8 应用服务器计算机名或 IP。1–255 字符，不含空白、控制字符、引号及 `;<>&\|` |
| `allowedAccounts` | 否 | `[]` | 允许登录的三位账套号列表。为空时拒绝全部账套（403 `account_not_allowed`） |
| `allowedClients` | 否 | `[]` | 允许调用的来源 IP 列表。逐字匹配单个规范地址，不支持网段与主机名。为空时拒绝全部来源 |
| `u8Home` | 否 | `C:\U8SOFT` | U8 安装目录（带盘符绝对路径，不可为盘符根，不可与 `<root>` 相同或互相包含）。桥仅从中读取 .NET 程序集与 `EAI\XML\RsXml`，从不写入 |
| `auditLog` | 否 | `<root>\logs` | 审计目录，须位于 `<root>` 之下。安装脚本不写该键 |
| `auditLogRetentionDays` | 否 | 30 | 审计日志保留天数（0–3650，0 不清理）。见下文「审计日志保留与压缩」 |
| `auditLogCompressAfterDays` | 否 | 0 | 审计日志压缩天数（0–3650，0 不压缩）。见下文「审计日志保留与压缩」 |

**写入控制、只读与权限**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `writePermission` | 否 | `off` | 写入前功能权限检查：`off`、`log`、`enforce`（安装脚本新建配置写 `enforce`）。见[写入前的功能权限检查](#write-permission) |
| `readOnlyAccounts` | 否 | `[]` | 只读账套（三位数字），拒绝写入（只读例外除外）。见第 3 节「只读账套」 |
| `readOnlyExceptions` | 否 | `[]` | 只读账套的例外写入，账套须同在 `readOnlyAccounts` 内，修改后须重启。见第 3 节「只读例外」 |
| `writePolicyFile` | 否 | 无 | 写入策略文件路径（相对 `<root>`，须位于 `<root>` 之下）。启用、格式与 503 行为见第 3 节「写入策略」；`license.maxConcurrentLogins` 过小时 `--check-config` 给出警告 |
| `enableReplicatedWrites` | 否 | `false` | 第二级写入总开关（`true` / `false`）。开放条件、403 错误码与例外见第 3 节「第二级写入」 |
| `testAccounts` | 否 | `[]` | 测试账套（三位数字），禁止列入正式账套。须同在 `allowedAccounts` 内；非空而 `enableReplicatedWrites` 为 `false` 时 `--check-config` 给出警告。见第 3 节「第二级写入」 |
| `allowMixedReturnInvoices` | 否 | `false` | 是否允许蓝字销售发票并入已开票退货行及红字销售发票多来源 `sources`（`true` / `false`），须与 API `U8CO_ALLOW_MIXED_RETURN_INVOICES=1` 配合。`meta` 以 `sale_invoice_mixed_return`、`sale_invoice_red_sources` 报告。见[销售发票](ref/sales/sale-invoice.md#generate) |
| `permEvaluateOperators` | 否 | `[]` | 允许调用 `perm/evaluate` 的 U8 操作员编码。见下文「权限评估与自检」 |
| `permCheckOperations` | 否 | `false` | 是否开放 `perm/check_operations`（`true` / `false`）。见下文「权限评估与自检」 |
| `taxInvoiceNoFields` | 否 | `{}` | 各账套的数电 / 金税发票号列。见下文「销售发票数电号列」 |
| `parity` | 否 | `{}`（全部 `enforce`） | 销售单据写后一致性校验的按账套设置。见下文「写后一致性校验」 |
| `parityProfile` | 否 | `{}`（关闭） | 按账套配置的单据画像目录。见下文「单据画像」 |

**线程、队列、超时与总账服务**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `staWorkers` | 否 | 4 | 写线程数，1–8 |
| `readWorkers` | 否 | 4 | 读线程数，1–16 |
| `queueCap` | 否 | 32 | 写队列、读队列各自上限，1–256 |
| `authCacheSeconds` | 否 | 600 | 登录缓存秒数，0–3600（0 关闭） |
| `permCacheSeconds` | 否 | 60 | 权限快照缓存秒数，0–3600（0 不缓存），修改后须重启；健康检查字段 `perm_cache_s` |
| `serializeWrites` | 否 | `true` | 写闸门：`true`、`false` 或 `"account"`。见下文「写闸门」 |
| `maxLines` | 否 | 500 | 单据表体行数上限，1–2000。见下文「单据行数上限」 |
| `iaCommandSeconds` | 否 | 900 | 长时操作时间预算（秒），300–7200。见下文「长时操作」 |
| `composeMaxSteps` | 否 | 10 | 组合写入（`transactions`）单次最多步骤数，1–20（超出返回 400）；见 `meta` 的 `features.compose` |
| `composeMaxMs` | 否 | 20000 | 组合写入步骤间总耗时上限（毫秒），1000–30000（超出回滚并返回 503 `compose_time_cap`） |
| `composeSelfBlockMs` | 否 | 3000 | 组合写入自阻塞检测等待阈值（毫秒），1000–20000。见下文「组合写入自阻塞」 |
| `u8AppServiceUrl` | 否 | `http://localhost:11525/u8api/fag/` | 本机 U8 应用服务地址。见下文「本机 U8 应用服务」 |
| `u8AppServiceSeconds` | 否 | 60 | 单次调用本机 U8 应用服务超时（秒），10–60 |
| `glStateViaService` | 否 | `true` | 总账凭证状态操作是否经本机 U8 应用服务。见下文「本机 U8 应用服务」 |
| `glSaveViaService` | 否 | `true` | 已停用，填写不生效（保留读取以兼容既有配置；所有凭证均经本机 U8 应用服务保存） |
| `glCloseViaService` | 否 | `true` | 总账月末结账、取消结账是否经本机 U8 应用服务 |
| `templateCache` | 否 | `true` | 空白单据模板缓存开关（`true` / `false`）。见下文「空白模板缓存」 |
| `mobilePush` | 否 | `false` | 经本服务审批时是否推送 U8 移动审批（`true` / `false`）。见下文「移动审批推送」 |

**登录复用与自愈**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `loginReuse` | 否 | `false` | 登录复用开关（`true` / `false`）。见下文「登录复用」 |
| `loginReuseOffHours` | 否 | 无 | 登录复用停用时段，如 `{"days": "1-6", "start": "08:00", "end": "20:00"}`。见下文「登录复用」 |
| `wedgedLoginRecycle` | 否 | 2 | 「登录状态不是 0」自愈：连续判为卡住几次后更换固定写线程，0–10（0 关闭）。见下文「登录状态不是 0 自愈」 |
| `wedgedLoginRestart` | 否 | 见下文 | 更换线程后仍卡住时是否重启进程（`true` / `false`）；控制台模式不重启。缺省策略见下文「登录状态不是 0 自愈」 |

**许可点数与审批流孤儿任务**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `licenseRetries` | 否 | 2 | 许可饱和或登录状态非 0 时的重试次数，0–5（0 不重试）。见下文「许可点数」 |
| `licenseSampleMinutes` | 否 | 5 | 许可采样间隔（分钟），0–60（0 关闭采样，不为此登录 U8） |
| `licenseLimits` | 否 | 无 | 无法读取 U8 许可总数时的备用总数。键为两位大写子系统号，值 1–9999，如 `{"SA":99,"PU":99}` |
| `licenseWarnFree` | 否 | 1 | 子系统已用工作站数 ≥ 总数减此值时判为 `near`，0–50 |
| `licenseServer` | 否 | 空 | 加密服务器（许可服务器）计算机名或 IP。见下文「许可点数」 |
| `licenseLeases` | 否 | 见说明 | 是否读取加密服务器实时点数（`true` / `false`）。`--check-config` 打印「此版本不含点数租约读取」时，填写 `true` 仍仅使用 `UA_TaskLog`。见下文「许可点数」 |
| `cleanOrphanTasks` | 否 | `false` | 审批流操作后清理 U8 质量管理终审在本机留下的孤儿任务行（`true` / `false`）。见下文「审批流孤儿任务」 |

**幂等台账与兼容性自检**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `idemLedger` | 否 | `U8CoLedger` | 幂等台账库名（与账套库同实例，字母开头，仅含字母、数字、下划线，至多 64 字符；空串关闭）。见[幂等台账](#idem-ledger) |
| `idemLedgerKeepDays` | 否 | 180 | 幂等台账行保留天数，90–3650 |
| `compatIntervalMinutes` | 否 | 60 | 兼容性自检服务器侧探测间隔（分钟），0–1440（0 表示仅启动时运行）。见下文「兼容性自检」 |
| `compatDailyDb` | 否 | `true` | 各账套库每日首次业务登录后是否后台探测库结构（`true` / `false`）。`false` 时仅 `compat/check` 探测库结构 |
| `compatPatchVendors` | 否 | `["用友", "yonyou", "ufida"]` | 补丁比较的发行者或显示名关键字（不区分大小写，至多 20 项，每项 1–64 字符，不重复；`[]` 关闭补丁比较） |

### secret.hex

32 字节随机数，64 位小写十六进制，单行。

- 文件不存在时由安装脚本原子生成；已有文件不覆盖。
- API 服务与 Python 客户端使用同一连接密钥（协议见[架构](architecture.md)）。
- 更换密钥须两端同步更换，并重启服务。

### sql.json（可选） {#sql-json}

缺省情况下，服务沿用 U8 登录对象返回的数据库连接串（`UfDbName`）。需限定直接 SQL 的数据库权限时，通过管理工具「服务器连接」页配置，或按以下步骤操作：

1. 生成授权脚本，由 DBA 填入密码后在 SQL Server 上执行：`u8co-bridge.exe --database script --user u8co_sql --root <目录>`。
2. 从标准输入传入登录名与密码（数据库地址非 `u8Server` 的 1433 端口时另传 `server`），核对通过后保存：`u8co-bridge.exe --database set --root <目录>`。
3. 重启服务。退回缺省连接执行 `--database clear` 并重启。

文件内容：

```json
{"user": "u8co_sql", "password": "密码里不能有分号", "server": "192.0.2.10,14330"}
```

- `user`：SQL Server 登录名，1–128 字符，首尾无空白，不以引号开头，不含分号、反斜杠和控制字符，不可为 `sa`。`password` 不含分号。含未知键则启动失败。
- `server`：可选，格式为 `地址`、`地址,端口` 或 `地址\实例`，不含分号、空白和引号，至多 255 字符；省略时使用 `u8Server`。回退至不支持该键的旧版本前须先删除。
- 带 U8 登录的请求沿用登录串中的服务器和库名，仅替换凭据；`server` 用于无 U8 登录时的连接与 `--database`。
- 文件仅授予 SYSTEM 和 Administrators 读取权限。

**所需权限。** 每行仅在其条件成立时必需。无 `readOnlyExceptions` 例外的只读账套仅需账套库「总是」部分；启用 `uapReports`、`idemLedger`、`cleanOrphanTasks` 或许可采样时，对应行仍须授予。「必需」为「否」时，缺少不影响 `--database test` 通过，仅对应功能受限。

「第二级写入的测试账套」指 `enableReplicatedWrites` 为 `true` 时 `testAccounts` 中的账套（其中的只读账套须另有放行例外）。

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

- 可写账套权限为已知最小范围，不保证覆盖全部 U8 组件内部访问；启用前须在测试账套验证。
- SQL Server 每次重启均重建 `tempdb`，其授权随之失效，须重新执行脚本或设为启动过程。
- 变更账套名单、只读名单、例外、`testAccounts`、`enableReplicatedWrites`、上表相关配置键，或 U8 新建年度库后，须重新生成并执行脚本。
- 授权脚本执行前校验各库用户：登录已映射其他用户名、或同名用户属于其他有效登录时中止且不作修改；孤立同名用户自动重新映射；任一步报错即停止。
- 账套维护（`accounts/*`）要求 `sysadmin`，不使用专用登录，切勿向专用登录授予 `sysadmin`。

### u8co-bridge.exe.config

CLR 在启动时读取 exe 同目录下的本文件，请勿删改（原因见[架构](architecture.md)「程序集解析和崩溃防护」）：

- `supportedRuntime` 设为 `v4.0`（不写 sku）：缺少 .NET Framework 4.8 时由程序自行提示。服务启动与 `--check-config` 校验 4.8，`--probe-host` 等管理命令不受限。
- `runtime` 启用 `legacyUnhandledExceptionPolicy enabled="1"`。

### 命令行

| 参数 | 作用 |
| --- | --- |
| （无） | 作为 Windows 服务运行 |
| `--console` | 前台运行，Ctrl+C 退出。仍需 urlacl、配置与密钥 |
| `--check-config [--json]` | 核对配置与密钥，0 通过，1 失败。`--json` 输出一行 ASCII JSON：`{"ok":true,"warnings":[…]}` 或 `{"ok":false,"code":"config_invalid","message":…}` |
| `--check-signatures [--strict]` | 核对本机 U8 组件运行时类型库签名，无需运行目录与配置。`--strict` 遇不匹配以退出码 2 结束 |
| `--check-compat [--strict]` | 前台单轮服务器侧兼容性探测，输出与 `compat/status` 同形 JSON，不写文件。须指定 `--root`；`--strict` 在非 `ok` 时返回 2 |
| `--compat-accept [--note <备注>]` | 执行服务器侧探测并连同 `state.json` 库快照写入新 `baseline.json`，记审计 `compat_accepted`。须指定 `--root`；备注至多 200 字；探测失败返回 1 |
| `--selftest` | 校验密钥派生、口令解密、签名测试向量及内部自检；不连 U8、不读 `secret.hex` |
| `--dump-meta [--out <文件>]` | 输出 `meta` 静态部分为 JSON（不连 U8 与库）；缺字段表时 `complete: false`，退出码仍为 0 |
| `--probe-host` | 安装前探测本机，见下文「管理命令」 |
| `--login-check --acc <账套> --year <年度> --operator <操作员> [--date <日期>]` | 执行单次 U8 登录测试，口令从标准输入读取 |
| `--set-access` | 修改账套名单、只读名单、来源地址与 `writePermission`，JSON 从标准输入读取 |
| `--diagnose --out <文件.zip>` | 生成脱敏诊断包 |
| `--compat-report --out <文件.json>` | 生成可公开提交的版本兼容报告 |
| `--errors --last <条数>` | 输出最近失败请求（至多 500 条）与启动错误 |
| `--peers` | 输出最近 24 小时各来源地址的连接状态 |
| `--accounts` | 查看已缓存的账套名称清单 |
| `--write-policy show\|check\|set\|draft` | 查看、校验与修改写入策略，见第 3 节「修改策略」 |
| `--database show\|test\|set\|clear\|script` | 查看、核对、切换专用 SQL 登录及生成授权脚本 |
| `--app-server show\|test\|set` | 查看、测试与修改 `config.json` 中的 `u8Server` |
| `--json` | 仅用于 `--check-config` 与上述管理命令，标准输出一行 ASCII JSON |
| `--root <目录>` | 运行目录 |
| `--service-name <名字>` | 服务名，缺省 `u8co`（字母或数字开头，仅含字母、数字、`.`、`_`、`-`，至多 64 字符） |
| `--u8-home <目录>` | U8 安装目录（缺省 `C:\U8SOFT`），仅适用于 `--selftest`、`--check-signatures`、`--check-compat`、`--compat-accept`、`--dump-meta`、`--probe-host`、`--compat-report` |

#### 管理命令

供安装程序与管理工具调用，标准输入按 UTF-8 读取。退出码：0 成功；1 命令行或意外错误；2 执行完成但结果为否（JSON 含 `code`）；3 缺少管理员权限或无权读写。`--login-check`、`--set-access`、`--diagnose`、`--accounts`、`--write-policy`、`--database`、`--app-server` 须以管理员身份运行；除 `--probe-host`、`--compat-report` 外均须指定 `--root`。

- `--probe-host`：无需配置与运行目录，未装 .NET Framework 4.8 亦可运行。输出 `windows`、`os64`、`dotnet`、`powershell`、`u8_home`、`u8_version`、`u8_server`、`u8_app_service`、`license_server`、`u8_products`、`signatures`、`port`、`existing`（注册表不可读时另含 `u8_registration`、`u8_install_records`），每项含 `state`（`ok`/`warn`/`fail`）与中文 `text`。另输出 `signature_problems`（至多 50 项）与 `api_service`（本机能否运行 API 服务，需 64 位 Windows 6.3 及以上）。`u8_app_service` 检查 `U8FAGHttpPool` 服务（未运行为 `warn`）；`u8_version` 取 `Login.BO.dll` 文件版本或补丁名（18.0 为 `ok`，其余为 `warn`）。未传 `--u8-home` 时取登录组件登记目录，其次 `C:\U8SOFT`；建议端口从 18089 起取首个空闲端口。
- `--login-check`：按 `/u8co/v1/login-check` 规则校验并登录（不复用），记审计（`ip` 为 `local`）。控制台交互运行时提示输入口令且不回显。
- `--set-access`：标准输入 `{"accounts":[],"read_only_accounts":[],"clients":[],"make_writable":[],"write_permission":"log"}`（键均可省）。原只读改可写的账套须列于 `make_writable`，否则返回 `confirm_writable`。原子替换 `config.json` 并记审计 `access_changed`；不修改防火墙、不重启服务。
- `--database`（不登录 U8、不重启服务，密码不入输出与审计）：
  - `show`：输出 `mode`（`u8`/`dedicated`）、`user`、`server`、`server_source`（`u8`/`file`）、`accounts`、`revision`（SHA-256 或 `none`）。
  - `test`：标准输入 `{"user":"…","password":"…","server":"…"}`（为空时核对现有 `sql.json`），按「[sql.json](#sql-json)」权限表逐库验证（单库超时 10 秒），启用 `idemLedger` 且表存在时同时核对主键排序规则。输出 `databases` 数组；不通过时退出码 2，`error` / `code` 为 `login_refused`、`server_unreachable`、`database_unreachable`、`right_missing` 或 `ledger_schema`。
  - `set`：核对通过后写入 `sql.json`（仅 `server` 异于 `u8Server` 时写入该键）。`--force` 允许缺权限或部分库不可达时保存，登录被拒、服务器不可达或台账表须迁移时拒绝。支持 `--expect <revision>`（冲突返回 `conflict`，退出码 1），成功记 `database_login_changed`。
  - `clear`：删除 `sql.json`（支持 `--expect`），记 `database_login_changed`。
  - `script [--user <登录名>]`：输出可重复执行的建登录、建用户、授权及台账建库脚本（`script`、`file_name`）。
- `--app-server`（不影响运行中服务，密码不入输出与审计）：
  - `show`：输出 `server`、`revision`、`database_server_follows`。
  - `test`：标准输入 `{"server":"…","acc":"…","year":"…","operator":"…","password":"…","date":"…"}`，执行真实 U8 登录（超时 30 秒）及 `SELECT 1`（连接与查询各 10 秒）。返回 `server`、`database_ok`、`message`（成功含 `operator`、`operator_name`）；失败退出码 2，含 `error`/`code`。
  - `set`：测试通过后仅替换顶层 `u8Server`（保留其余文本、BOM 与 ACL），记 `app_server_changed`；支持 `--expect <revision>`，成功返回 `changed`、`restart_required`、`database_server_follows`、`revision`。
- `--diagnose`：打包主机探测、脱敏 `config.json`、配置检查、签名报告、兼容性探测、健康检查、`startup-error.txt`、`unhandled.log` 及最近 7 个审计日志（每个至多末 20000 行，仅留白名单字段），清单在 `files.txt`。不含 `secret.hex`、`account-ops.hex`、`sql.json` 与 `compat/`。
- `--errors`：输出审计中 `outcome` 非 `ok` 的最近记录（至多 500 条，不含消息与单据主键）及 `startup-error.txt`。
- `--peers`：只读解析最近 24 小时（至多 32 MB）审计日志，列出 `allowedClients` 与至多 20 个名单外带签名来源的 `address`、`allowed`、`last_contact`、`last_accepted`、`last_probe`、`client`、`problem`（UTC，`accounts/*` 不计入）。无需管理员权限，须能读配置与审计目录。
- `--accounts`：只读运行目录缓存文件 `account-names.json`（不连库、不登录）。`--json` 输出 `{"ok":true,"accounts":[{"acc":"801","name":"…"}]}`；纯文本为空时输出「暂无账套名称，U8 连接服务登录 U8 后自动读取」。
- `--compat-report`：生成[版本兼容性](compatibility.md#report) JSON（UTF-8 带 BOM，≤ 60 KB，`--out` 以 `.json` 结尾）。可带 `--root`（须管理员权限，写入 `compat_sections`）、`--api-version`、`--manager-version`。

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

### 专题说明

#### 审计日志保留与压缩

仅处理 `auditLog` 顶层普通文件（目录或其上级为重解析点时不处理），当日及未来日期文件不删不压。

- 执行时机：启动 60 秒后一次，之后每 6 小时一次；同轮先压缩，再按保留天数删除。
- 保留（`auditLogRetentionDays`）：清理超期 `u8co-yyyyMMdd.log` 与 `.log.gz`（不区分大小写）。
- 压缩（`auditLogCompressAfterDays`）：早于 N 天的 `.log` 压为同名 `.log.gz`，解压校验长度与 SHA-256 一致后替换；已有异内容 `.log.gz` 时两者均保留并记 `audit_log_compress_conflict`。
- 回滚至不支持压缩的版本后，既有 `.log.gz` 须手工清理。

#### 权限评估与自检

- `permEvaluateOperators`：允许调用 `perm/evaluate`（见[权限快照与评估](ref/system/perm.md)）的操作员编码（1–20 字符，不含空白、单引号、分号，不区分大小写）。为空时全部拒绝（账套主管亦不例外），名单外返回 403 `no_permission`；`perm/snapshot` 不受影响。
- `permCheckOperations`：开放 `perm/check_operations`（见[写入操作的权限自检](ref/system/perm.md#check-operations)），无需操作员口令。为 `false` 时返回 403 `feature_disabled`；使用 `perm-check` 或每日巡检 `perm_check` 前须开启。

#### 写入前的功能权限检查 {#write-permission}

`writePermission` 在登录之后、调用 U8 组件之前检查操作员功能权限：

| 取值 | 行为 |
| --- | --- |
| `off` | 不检查（未写该键时等同 `off`）；桥自带检查的接口照常检查 |
| `log` | 不拒绝；所缺功能编码记入审计日志 `perm_missing` |
| `enforce` | 缺权限返回 403 `no_permission`（含权限名称与编码）；预演与组合写入同样检查，拒绝时不写幂等台账 |

- 仅接受上述三值，修改后重启服务（亦可用 `set-access.ps1 -WritePermission` 或管理工具「账套与访问」页修改）。
- 账套主管不受限；每次写入实时读取授权，U8 中调整权限后立即生效。
- 所需权限与 [`perm/check_operations`](ref/system/perm.md#check-operations) 共用登记；未登记项（`undeclared`）不拦截。按子类型分开授权的操作具备其一完整权限即通过。

既有系统切换至 `enforce` 前，建议先设为 `log` 运行一段时间，在桥服务器以管理员身份汇总缺失权限：

```powershell
Get-Content "$env:ProgramData\U8Co\u8co\logs\u8co-*.log" -Encoding UTF8 | Where-Object { $_ -match '"perm_missing"' } | ConvertFrom-Json | Group-Object acc, operator, route, type, action, { $_.perm_missing -join ',' } -NoElement | Sort-Object Count -Descending | Format-Table Count, Name -AutoSize -Wrap
```

每组依次为账套、操作员、路由、单据类型、动作、所缺编码（`|` 表示任一即可，`unread` 表示未能读取授权）。在 U8 系统管理中补齐授权后改为 `enforce`。

#### 销售发票数电号列

`taxInvoiceNoFields` 按账套配置 `SaleBillVouch` 表头数电 / 金税发票号列：

- 对象，键为三位账套号（须在 `allowedAccounts` 中），值限于 `cDefine1`–`3`、`cDefine8`–`14`、`cTaxBillCode`（不区分大小写）。键或列名非法时启动失败。
- 配置后，`vouchers/search`（`sale_invoice`）的 `code_like` 同时匹配 `cSBVCode` 与该列；操作员无权查看该列或未配置时仅匹配 `cSBVCode`，`tax_invoice_no` 为 `null`。

```json
{
  "allowedAccounts": ["801", "802"],
  "taxInvoiceNoFields": { "801": "cDefine14", "802": "cTaxBillCode" }
}
```

#### 写后一致性校验

保存销售订单、发货单、退货单、销售发票后、提交事务前，按账套当前 U8 设置与来源单据校验一致性。

`parity` 键为三位账套号（须在 `allowedAccounts` 中）或 `"*"`（全局缺省），值为 `{"mode": …, "skipRules": ["P01", …]}`（两键均可省，缺省 `enforce`、`[]`）：

| `mode` | 行为 |
| --- | --- |
| `enforce`（缺省） | 不符即回滚，返回 409 `parity_violation`，`detail.violations` 逐条列出 |
| `warn` | 照常保存，差异写入响应 `parity_warnings` |
| `off` | 跳过写后校验 |

- 预演（`dry_run`）同样执行；只读路由 `vouchers/parity` 不受此开关影响。
- 可跳过规则为 `P01`–`P05`、`P07`。含未知键、无效模式、未知规则或非白名单账套时启动失败；修改后须重启生效。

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

`parityProfile` 按账套指定存放画像文件的目录，未配置时关闭：

- 键为三位账套号（须在 `allowedAccounts` 中），值为 `<root>` 之下的目录（相对路径按 `<root>` 解析）。
- 目录内放置 `meta/parity_profile` 或客户端 `parity-profile build` 生成的 `dispatch_from_order.json`、`invoice_from_dispatch.json`。
- 启动时严格校验：目录缺失、无画像文件、JSON 无效或列分类与 `counts` 不符时启动失败。
- 分类规则、受保护列清单、画像告警（`profile_*`）及 `parity-profile diff` 用法见[元数据与单据画像](ref/system/meta.md#parity-profile)。

```json
{
  "allowedAccounts": ["801", "802"],
  "parityProfile": {
    "801": "profiles/801",
    "802": "profiles/802"
  }
}
```

#### 单据行数上限

`maxLines` 为桥解析单据行数的硬上限（区别于写入策略按账套收紧的 `defaults.maxLines`）。`meta` 报告各类型实际生效上限，`features.max_lines` 报告本值。

以下类型受 U8 限制保留固定上限：

| 对象 | 上限 |
| --- | --- |
| 采购手工结算 | U8 选项 `PU.iSettleLoadRowCount`（出厂 400，最多 2000） |
| 生产订单新增与修改 | 50 |
| 产成品入库、采购入库参照合并检验的检验单 | 每张检验单 20 |
| 检验单参照报检单 | 普通检验 1 行；合并检验 `source_ids` 每张 2–20 条不重复报检行 |
| 总账手工凭证分录 | 2–200 |
| 应收应付制单与处理制单凭证分录 | 1000 |
| 多来源生单 `sources` 来源张数 | 1–200（合计行数随 `maxLines`） |

超过 200 行的单据：桥 HTTP 等待仍为 75 秒；任务开始要求剩余时间按 (行数 − 200) × 30 ms 增加（上限 70 秒，保留 5 秒排队预算）；不可参与组合写入（`transactions` 返回 400 `not_composable`）。API 的 `U8CO_MAX_LINES` 与本值不一致时启动记警告。

#### 组合写入自阻塞

组合写入步骤耗时、组合自身 SQL 会话空闲以及本桥另一会话被其阻塞三者均超过 `composeSelfBlockMs` 时，后台检测线程中止阻塞会话并回滚事务，返回 409 `compose_self_block`（`rolled_back: true`）。

- 桥 SQL 登录须具备 `VIEW SERVER STATE` 与 `ALTER ANY CONNECTION` 权限。
- 缺权限或持续查询失败时记审计 `compose_self_block_unavailable` 后停用；中止失败记 `compose_self_block_kill_failed` 后继续。

#### 长时操作

`iaCommandSeconds` 适用于 `ia/post`、`ia/period_end`、`module=ia` 的 `openings/post` 以及含存货核算结账/取消结账的 `periods/close`（`module=ia` 或 `through=true`）：

- 单脚本超时取本值与「剩余预算减 120 秒回滚预留」中的较小者；剩余不足 30 秒不再执行新脚本（409，已回滚）；脚本超时返回 503 `ia_timeout`（已回滚）。
- 桥 HTTP 等待为本值加 60 秒（缺省 960 秒），排队容忍度仍为 45 秒；回滚超等待时间返回 504 `outcome_unknown`（未写入）。

卡死检测时限：平时 3 分钟；脚本执行期为脚本超时 × 2 + 120 秒；脚本结束后（提交/回读/回滚）为已执行总时长 + 120 秒（至少 3 分钟）。

调大本值时须同步调大各调用方长时超时（须大于桥 HTTP 等待）：

| 调用方 | 设置 | 缺省 |
| --- | --- | --- |
| API | `U8CO_BRIDGE_LONG_TIMEOUT` | 1000 秒 |
| Python 客户端 | `U8CoClient` 的 `long_timeout` | 1000 秒 |
| MCP | `long_timeout_s` | 1000 秒 |

#### 本机 U8 应用服务

`u8AppServiceUrl` 指向本机 `U8FAGHttpPool` 服务（仅允许 `http://localhost` 或 `http://127.0.0.1`，其余地址拒绝启动；端口对应 `HttpListenPort`）。`--probe-host` 检查项 `u8_app_service` 核对该服务状态（未运行为 `warn`）。

`u8AppServiceSeconds` 为单次调用超时（受本请求剩余 HTTP 等待减 10 秒约束，至少 5 秒）。超时后桥回读定性，未确认返回 504 `outcome_unknown`；月末结账检查超时返回 502 `u8_service_error`（未结账）。

以下开关仅接受 `true` / `false`，修改后重启生效：

| 开关 | 控制范围 | `true` 时调用 | `false` 时 |
| --- | --- | --- | --- |
| `glStateViaService` | 凭证作废、取消作废、审核、弃审、签字、取消签字、删除 | `voucher/CancelVoucher`、`RestoreVoucher`、`VoucherAudit`、`CancelVoucherAudit`、`CashierSign`、`CancelCashierSign`、`DeleteVoucher` | 桥按 U8 界面 SQL 写入（差异见[U8 说明](u8-notes.md)第 10 节） |
| `glCloseViaService` | `periods/close` 总账步骤 | `balance/MonthCheck` 与 `balance/MonthSettle`（不在桥事务内） | 仅改 `GL_mend.bflag`，不做对账检查，不改 `bflag_GLGZ`，与其他模块同事务 |

- `glSaveViaService` 已停用，所有凭证保存（新增、修改、复制、红冲、转账、应收应付/存货核算制单与重做）均经 `voucher/SaveVoucher`。预演在保存前停止的路由返回 `detail.stopped_before` 为 `U8FAGHttpPool voucher/SaveVoucher`；其余在准备事务回滚点结束。
- 预演（`dry_run`）下状态操作与结账均按 `false` 路径执行。月末结账详情见[结账与取消结账](ref/period/close.md#gl-step)。

#### 写闸门

`serializeWrites` 控制经 U8 组件的写入在单据锁之外是否持闸门键（读路由不受影响；排队超 75 秒按原样返回；见[架构](architecture.md)「写闸门」）：

- `true`（缺省）：全局键 `u8:write`，整个服务同一时刻仅执行一笔写入。
- `"account"`：按账套键 `u8:write:<账套>`，不同账套并行（限制见第 3 节「按账套串行写入」）。
- `false`：仅按单据锁排程。

#### 空白模板缓存

`templateCache` 控制新建采购订单、调拨单、采购入库、材料出库、产成品入库时的空白模板缓存。使用前自动校验表结构与组件变更，最长保留 30 分钟，重启清空；需排除缓存影响时设为 `false` 并重启。见[架构](architecture.md)「空白模板缓存」。

#### 移动审批推送

`mobilePush` 缺省 `false`，不加载 `YonYou.U8.MA.*` 程序集。设为 `true` 并重启后，从 `<u8Home>\U8AuditWebSite\bin` 与 `bin\Query` 加载程序集并推送移动审批；目录缺失时启动及 `--check-config` 给出警告。`meta` 以 `features.mobile_push` 报告实际值。见[架构](architecture.md)「程序集解析和崩溃防护」。

#### 登录复用

配置键 `loginReuse`、`loginReuseOffHours`。开启后，写线程保留已用 U8 登录对象供同账套、年度、操作员、口令、子系统、登录日期的后续请求复用（读线程不保留；QM、AR、AP 子系统不复用；出现错误或未结束事务不保留）。启用前须在测试账套验证。

- 容量与有效期：每写线程至多 16 个，闲置 60 秒作废，最长存活 600 秒；复用前核对登录状态为 0 且操作员姓名可读。
- 许可与冲突：保留期间占用本机该子系统 1 个许可点数；每操作员在本机仅保留 1 个复用登录，按操作员固定写线程执行。外部以同一操作员登录仍会冲突。
- 停用时段（`loginReuseOffHours`）：`days` 为 ISO 星期（1–7，如 `1-5`、`1,3,5`），`start`/`end` 为 `HH:MM`（含 `start` 不含 `end`，不支持跨午夜），按本机时间实时判定，格式无效则启动失败。
- 观测：健康检查输出 `login_reuse`、`login_reuse_active`、`logins_opened`、`logins_reused`、`logins_closed`、`pinning`、`worker_queued`。见[架构](architecture.md)「登录复用」。

#### 登录状态不是 0 自愈

配置键 `wedgedLoginRecycle`、`wedgedLoginRestart`。用于复位登录组件错误状态仍连续返回 422 `login_failed`「登录状态不是 0」的情形（判定与实现见[架构](architecture.md)「登录状态不是 0 自愈」）：

1. 同一操作员连续 `wedgedLoginRecycle` 次（缺省 2，间隔 ≤ 10 分钟，登录成功清零）判为卡住时，更换其固定写线程；当前请求仍返回 422。
2. 更换后 30 分钟内再次卡住且 `wedgedLoginRestart` 启用时，健康检查转 503，排队请求返回 503 `stopping`，待在途任务完成（至多 75 秒）后退出，由服务失败动作（SCM 进程恢复设置）拉起。

重启限制：

- `wedgedLoginRestart` 省略或为 `true` 时，仅当以服务运行且服务失败动作开头至少两条为重启（或全部为重启）时生效；控制台模式不重启；两次自愈重启间隔 ≥ 30 分钟。
- 失败动作含非重启项时，按重置周期内 `<root>\bridge-failfast.log` 记录计数，始终保留一次重启额度供进程异常退出使用（`install.ps1` 缺省设置下每 24 小时至多自愈重启 1 次）。外部以同操作员登录造成的冲突无法区分，须在 U8 侧排查。

观测：健康检查输出 `wedged_logins`（`active`、`count_24h`、`last_at`、`recycles_24h`、`restarts_24h`）；`--check-config` 打印两键取值、服务失败动作及可用重启次数。审计事件：

| 事件 | 内容 |
| --- | --- |
| `login_wedged` | `operator`、`worker`、`strikes`、`action`（`counted` / `recycle` / `restart` / `restart_rate_limited` / `restart_scm_reserve` / `restart_off`） |
| `worker_recycled` | 写线程已更换 |
| `login_probe` | 更换后试登录结果：`action`（`ok` 或 `failed:<错误码>`）、`previous_alive` |
| `restart_requested` | 请求重启进程 |

#### 许可点数

配置键 `license*`。U8 许可按「工作站 × 子系统」计点，桥所在计算机每子系统占 1 点。

- 重试与错误：`licenseRetries` 固定间隔 3 秒、8 秒（写 3–5 亦仅重试 2 次），总耗时上限 20 秒。仍饱和或状态非 0 返回 503 `u8_license_full`（不占幂等键），记审计 `license_full`；后续首次成功记 `license_ok`。
- 采样（`licenseSampleMinutes > 0`）：后台经 U8 许可客户端库读取加密服务器实时点数（产品包与总数每小时更新）；失败时回落至统计 `UFSYSTEM..UA_TaskLog` 工作站数（总数每 6 小时读取，不可读时用 `licenseLimits`；`UA_TaskLog` 统计偏少见[已知限制](limitations.md)）。
- `licenseServer`：仅含字母、数字与 `.` `-` `:`（≤ 80 字符）；留空时读取 `<u8Home>\AppServer\UFSoft.U8.Framework.Login.BO.config` 的 `U8.AA.AppServerConfig.RightServerName`。
- `licenseLeases`：设为 `false` 时停用许可客户端库，仅用 `UA_TaskLog`（`license_source: "tasklog"`）。不含租约读取实现的版本写 `true` 亦仅用 `UA_TaskLog`，`--check-config` 提示「此版本不含点数租约读取」。
- 健康检查字段：`license`（`ok` / `near` / `full` / `unknown`，15 分钟内饱和为 `full`，租约超 3 个采样周期未更新回落 `tasklog`）、`license_detail`、`license_source`、`license_packs`。状态变化记 `license_near`、`license_state`、`license_source`；配 `sql.json` 时缺 `UA_TaskLog` 读权限记 `license_sample_error`。

#### 审批流孤儿任务

`cleanOrphanTasks` 为 `true` 时，每次审批流操作（含 U8 拒绝）后，删除本机 `cStation`、`cSub_Id='QM'`、调用前快照中不存在、登录时间落于调用窗口内且无其他子系统行的孤儿任务行（`ua_Task_Common` 有记录时须属本次操作员与账套，否则记 `orphan_tasks_skipped`）。

- 开启后审批流操作串行排队，最多等 60 秒且不超请求期限减 30 秒，超时返回 503 `busy_timeout`。
- 控制台同窗口同操作员的 QM 登录无法区分（见[U8 说明](u8-notes.md)）。配置 `sql.json` 时须具备 `UFSYSTEM..UA_TaskLog` 与 `ua_Task_Common` 读写权限，否则记 `orphan_tasks_failed`。

#### 幂等台账 {#idem-ledger}

配置键 `idemLedger`、`idemLedgerKeepDays`。带幂等键的写请求在台账库 `dbo.co_idem_mark` 记一行（不向 `UFDATA_*` / `UFSystem` 建对象），供 `idempotency/status`（见[幂等记录查询](ref/system/idempotency.md#status)）判定是否已执行；过期行自动分批清理。

- 建库与权限：未配 `sql.json` 时由桥首次使用自动建库建表（需 `CREATE DATABASE` 与读写建表权限）；配置 `sql.json` 时须由 DBA 先执行 `--database script` 生成的脚本（见[sql.json](#sql-json)）。
- 排序规则：主键三列须为 `Latin1_General_BIN2`；既有表不符时按台账不可用处理，迁移步骤见[台账排序规则迁移](ref/system/idempotency.md#ledger-migration)。
- 不可用行为（缺库、无法连接、缺权限或结构不符）：带幂等键写请求返回 503 `ledger_unavailable`（未执行）；`idempotency/status` 返回 `indeterminate`（`reason: ledger_unavailable`）；不带幂等键写请求与读请求不受影响；审计记 `idem_ledger_unavailable` / `idem_status_ledger_unavailable`；修复后下一请求自动恢复，无需重启。
- 关闭：设为 `"idemLedger": ""` 并重启，重复请求仍按本地记录文件处理（见[写入](guide/writes.md#idempotency)），`idempotency/status` 一律返回 `indeterminate`。

#### 兼容性自检

配置键 `compatIntervalMinutes`、`compatDailyDb`、`compatPatchVendors`（见上表）。U8 打补丁或升级后，对比当前环境与已接受基线并报告差异，仅告警不拦截读写。

- 文件路径：`<root>\compat\baseline.json`（已接受基线，仅 `--compat-accept` 写入）与 `<root>\compat\state.json`（最近成功清单与自动记录）。文件缺失、损坏或读写失败不影响启动；无法读写时无已知差异的范围报告 `unknown`。
- 状态与健康检查：健康检查输出 `compat`（按 `pending`、`drift`、`unknown`、`no_baseline`、`ok` 顺序取首项）、`compat_changes`、`compat_checked_at`；`meta` 的 `features.compat` 含 `summary`。明细经 `compat/status`（不登录）或 `compat/check`（当场探测本账套库，限账套主管）查询。
- 探测细则（服务器侧各节、账套库探测、顺带探测、存储容错与审计事件）见[兼容性自检](ref/system/compat.md#probes)。

U8 打补丁或升级后的处理步骤：

1. 通过健康检查 `compat` 或 `compat/status`、`--check-compat` 查看差异。
2. 在测试账套通道运行回归与对账（`python -m co.e2e.reconcile --lane <通道名>=<通道配置> --all`，见 [co/e2e/README.md](../co/e2e/README.md)），修复全部 `fail` / `error`。
3. 验收通过后在每台桥服务器执行 `u8co-bridge.exe --compat-accept --root <root> --note "<补丁说明>"`。接受基线取 `state.json` 中各库最近成功快照（未读全项沿用上次或原基线并列于 `kept`，无可用项列于 `unread`）；服务 1 分钟内加载新基线；COM 签名不匹配或缺失须修复组件方可恢复 `ok`。

#### 通用报表（uapReports）

`reports/uap/*`（见[通用报表](ref/reports/uap.md)）的开关与护栏对象，省略时接口关闭：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | 开放通用报表接口 |
| `ratePerMinute` | 6 | 每调用方每账套每分钟运行次数上限（1–120，缓存命中与翻页不计） |
| `timeBudgetSeconds` | 60 | 单次运行时间预算（5–70 秒）；`run` 等待时间为预算加 75 秒 |
| `cacheMinutes` | 10 | 结果缓存分钟数（1–60） |
| `scarcePacks` | `["HK"]` | 稀缺产品包：其子系统登录用完即注销、不复用（无租约时 HK 按成本管理 CA） |
| `readonlyVerifiedFamilies` | 四个已验证报表组件 | 只读账套允许运行的报表组件 ClassName |
| `debugWhere` | `false` | `run` 响应是否返回 U8 生成的查询条件 |

桥创建的结果表名记录于 `<root>\uap\tables.txt`，进程重启后首次运行时自动清理遗留的 `tempdb..u8co_uap_*`。

#### 账套维护（accountOps）

测试账套复制、刷新、删除与收编（见[测试账套维护](guide/accounts.md)）配置对象，缺省关闭，非法配置拒绝启动。

基本项（`enabled: true` 时，`targets`、`dataRoot`、`backupRoot`、`secretFile`、`namePrefix` 必填）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | 启用 `/u8co/v1/accounts/*`；关闭或省略返回 403 `feature_disabled` |
| `targets` | 空 | 允许维护的三位目标账套范围或列表（如 `"801-803"`、`"802,803"`、`["801-803"]`），不得覆盖非测试正式账套 |
| `protect` | `[]` | 受保护账套数组，落入 `targets` 亦拒绝（403 `account_protected`）；`readOnlyAccounts` 及非测试账套自动受保护 |
| `dataRoot` | 空 | 新建测试账套数据库根目录（单库 `<dataRoot>\ZT<账套>\<年度>`），不可与 `u8Home`、`<root>` 或 `backupRoot` 重叠 |
| `backupRoot` | 空 | 临时 `COPY_ONLY` 与 `UFSystem` 备份目录，不可与 `u8Home`、`<root>` 或 `dataRoot` 重叠 |
| `secretFile` | 空 | 专用 HMAC 密钥文件（位于 `<root>` 之下，64 位小写十六进制，ACL 同 `secret.hex`），不回退普通连接密钥；API 侧对应 `U8CO_ACCOUNT_OPS_SECRET_FILE` |
| `allowedClients` | 沿用桥 `allowedClients` | 仅放行 `/u8co/v1/accounts/*` 的来源 IP 列表 |

账套名称与权限复制：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `namePrefix` | 空 | 测试账套名称必须携带的前缀（如 `【测试】`），长度须小于账套名称上限 |
| `nameTemplate` | `{prefix}{target} {sourceName}` | 默认名称模板，须以 `{prefix}` 开头，支持 `{prefix}`、`{target}`、`{source}`、`{sourceName}`，超长按列长截断 |
| `maxNameLength` | `0` | 额外收紧账套名称上限。缺省 `0`（不另收紧，实际取 `UA_Account.cAcc_Name` 列长）；填写时 10–120，与列长取较小值 |
| `keepOperators` | `[]` | 刷新时保留目标账套原有 `UA_HoldAuth` 行的操作员 / 角色编码 |
| `excludeOperators` | `[]` | 复制 `UA_HoldAuth` 时排除的操作员编码，不可与 `keepOperators` 重叠 |
| `referenceAccount` | 空 | 三位参考测试账套号；`copy` 传入 `keep_operators` 时从中合并对应 `UA_HoldAuth` 行 |
| `dbOwners` | `{}` | 按目标账套号指定还原后数据库属主 SQL 登录名（如 `{"802": "DOMAIN\\u8co-lane"}`） |
| `accPath` | `dataRoot\` | 写入 `UA_Account.cAcc_Path` 的父目录路径 |
| `systemBackup` | `false` | `true` 时复制/刷新前对 `UFSystem` 做 `COPY_ONLY` 备份留档（回退须用 `accounts/cleanup` 或 `accounts/delete`，勿直接还原 `UFSystem`） |

测试通道检测（可选）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `laneRoot` | 运行目录上级 | 检测测试通道会话标记文件的根目录 |
| `laneRoots` | `{}` | 按账套号覆写测试通道目录（优先于 `laneRoot` + `laneDirPattern`） |
| `laneDirPattern` | `u8co-e2e-{acc}` | 通道目录名模板（须含 `{acc}`） |
| `laneSessionFile` | `session.json` | 通道会话标记文件名 |
| `laneSnapshotMarker` | `_u8co_e2e` | 通道快照库名特征子串（缺省取自 `res/account-copy.json`） |

预检、超时与重试（可选）：

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `minDataDriveFreeGb` | `15` | 数据盘最小可用空间（GB），且不少于来源库估算体积 + 1 GB |
| `minBackupDriveFreeGb` | `5` | 备份盘最小可用空间（GB） |
| `shortTimeoutSeconds` | `30` | 元数据与预检 SQL 超时（5–600 秒） |
| `txnTimeoutSeconds` | `120` | `UFSystem` 事务单句超时（10–1800 秒） |
| `backupTimeoutSeconds` | `1800` | `BACKUP` / `RESTORE` / `DROP DATABASE` 超时（60–14400 秒） |
| `lockTimeoutMs` | `5000` | `UFSystem` 事务 `SET LOCK_TIMEOUT`（1000–60000 毫秒） |
| `holdAuthBatchSize` | `2000` | `UA_HoldAuth` 分批删插行数（100–4000） |
| `txnRetries` | `3` | `UFSystem` 事务锁超时（1222）或死锁（1205）重试次数（0–10） |
| `txnRetryDelayMs` | `1000` | 事务重试线性退避基数（100–30000 毫秒） |

系统表清单内嵌于 `co/bridge/res/account-copy.json`，启动与 `--check-config` 自动校验。数据库操作复用桥经 U8 登录获取的连接（默认库切为 `master`，需 `sysadmin`）；重启后尚无任何 U8 登录或配置了非 `sysadmin` 的 `sql.json` 时返回 503 `unavailable`。

## 2. API 服务

全部配置从环境变量读取，样例见 `api/.env.example`。连接密钥仅从文件读取。

格式不正确或越界的变量使进程拒绝启动（包括 `U8CO_STATS_FLUSH_SECONDS`、`U8CO_STATS_RETENTION_DAYS`）。下列情况例外：进程正常启动，`/v1/co/*` 返回 503 `unavailable`，`/healthz` 报告 `"configured": false`：

- 桥地址或连接密钥缺失、无效。
- `U8CO_BRIDGE_TIMEOUT`、`U8CO_BRIDGE_LONG_TIMEOUT`、`U8CO_CONCURRENCY`、`U8CO_CALLER_CONCURRENCY`、`U8CO_RPM` 非整数或超出范围。

### 环境变量

**必填与桥连接**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_BRIDGE_URL` | 必填 | 桥的前缀，如 `http://192.0.2.10:18089/u8co`。仅接受 `http` / `https`，路径须为 `/u8co` |
| `U8CO_BRIDGE_SECRET_FILE` | 必填 | 连接密钥文件（64 位小写十六进制），权限见下文 |
| `U8CO_ACCOUNTS` | 空 | 允许的账套号，逗号分隔的三位数字。为空时所有业务调用返回 403 `account_not_allowed` |
| `U8CO_API_HOST`、`U8CO_API_PORT` | `0.0.0.0`、`8080` | `u8co-api` 监听地址与端口。仅本机访问时设 `127.0.0.1`；对外须启用 [HTTPS](#https) 或使用反向代理 |
| `U8CO_BRIDGE_TIMEOUT` | 90 | 读桥超时（秒），下限 80（桥自身最多等 75 秒）。`reports/uap/run` 的读桥时限取本值与 150 秒中的较大者，不必将本变量调至 150 |
| `U8CO_BRIDGE_LONG_TIMEOUT` | 1000 | 长时操作（`ia/post`、`ia/period_end`、`openings/post` `module=ia`、`periods/close` `module=ia` 或 `through=true`）读桥超时（秒），须大于桥 `iaCommandSeconds` + 60 秒且不小于 `U8CO_BRIDGE_TIMEOUT`；反向代理须同步放长 |
| `U8CO_SHUTDOWN_GRACE` | 100 | 停机等待在途请求的秒数（仅 `u8co-api` 启动生效，非正整数按 100 并告警）；须不小于长时操作超时并与容器 `stop_grace_period` 匹配 |
| `U8CO_ACCOUNT_OPS_SECRET_FILE` | 无 | 可选，测试账套维护（`/v1/co/accounts/*`）专用签名密钥文件，须与桥 `accountOps.secretFile` 一致；未配置时返回 503 `unavailable`，不回退主密钥 |
| `U8CO_BRIDGE_ROUTES_FILE` | 无 | 可选，按账套分流的桥配置（JSON），无效时启动失败，见[按账套分流的桥](#按账套分流的桥) |

密钥文件权限：POSIX 上普通文件对属组或其他用户开放任何权限（非 0400 / 0600）时拒绝使用并按未配置处理；`/run/secrets/` 豁免检查。Windows 见下文。

<a id="windows-acl"></a>

Windows 上的文件权限：服务检查文件的 NTFS DACL，规则同桥 `secret.hex`。

- 适用文件：桥连接密钥（含分流桥与账套维护）、TLS 私钥与口令文件、事件推送服务的密钥与凭证文件。
- 读权限仅可授予 `SYSTEM`、`Administrators` 与服务账户；授予其他账户（含 `Users`、个人管理员账户）或仅授予「更改权限」「取得所有权」均视为过宽。文件所有者应为 `Administrators`、`SYSTEM` 或服务账户。
- 离线检查 Windows 服务配置时，由服务程序自动传入 `U8CO_SERVICE_SID`（格式 `S-1-5-80-…`）标识服务账户。管理员在控制台直接运行 `u8co-api` 时，仅授予服务账户的文件会被拒绝。
- 调用方密钥文件（`U8CO_KEYS_FILE`）仅含散列，按写权限判断：其他账户具备写、删除或改权限时拒绝。
- 收紧示例：`icacls <文件> /inheritance:r /grant:r *S-1-5-18:(F) *S-1-5-32-544:(F) "NT SERVICE\u8co-api:(R)"`。

**写入控制与限流**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_READONLY_ACCOUNTS` | 空 | 可选，只读账套（须为 `U8CO_ACCOUNTS` 子集，否则启动失败），写路由（含预演、幂等重试）一律 403 `account_read_only`，见[只读账套](#只读账套) |
| `U8CO_READONLY_EXCEPTIONS` | 空 | 可选，只读例外（JSON 数组），账套须为只读账套子集，无效时启动失败，见[只读例外](#只读例外) |
| `U8CO_WRITE_POLICY_FILE` | 无 | 可选，写入策略文件（上限 1 MiB，按 `reloadSeconds` 自动重读），见[写入策略](#写入策略) |
| `U8CO_ENABLED` | `1` | 设为 `0` 时 `/v1/co/*` 返回 404，用作总开关 |
| `U8CO_ALLOW_MIXED_RETURN_INVOICES` | `0` | 对应桥 `allowMixedReturnInvoices`：取 `1` / `true` / `yes` / `on`（不区分大小写）为真，与 `U8CO_OIDC_ALLOW_INSECURE_HTTP` 相同，放行蓝字销售发票负数量与 `sale_return` 多来源 `sources` |
| `U8CO_MAX_LINES` | `500` | API 预检单据行数上限（1 到 2000，须与桥 `maxLines` 一致），无效时启动失败 |
| `U8CO_RPM` | 30 | 每个调用方每分钟请求上限（按信任项 `name` + 客户端 `azp`/`client_id`/`sub` 区分，调用方密钥按 `name`；健康检查不计） |
| `U8CO_CONCURRENCY` | 8 | 全体同时在途请求上限 |
| `U8CO_CALLER_CONCURRENCY` | 4 | 每个调用方同时在途请求上限 |

**认证、审计与统计**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_KEYS_FILE` | 无 | 调用方密钥文件，见 [调用方认证](authentication.md#caller-keys)。设置后缺失或无效时启动失败 |
| `U8CO_TRUST_FILE` | `/config/u8co-trust.json`（Windows：`%ProgramData%\U8Co\api\config\u8co-trust.json`） | 信任配置文件，见 [调用方认证](authentication.md#oidc)。缺省路径不存在时跳过；显式设置而不存在时启动失败；改动自动生效 |
| `U8CO_OIDC_*` | 无 | 单发行者简写，见下文 |
| `U8CO_JWT_LEEWAY` | 60 | 校验 `exp` / `nbf` 的时钟偏差（秒），0 到 300 |
| `U8CO_USER_HEADER` | `X-U8co-User` | 可选终端用户标识头（UUID），仅对 `on_behalf_header: true` 的信任项生效，仅记审计、不参与授权 |
| `U8CO_AUDIT_LOG` | `stdout` | 审计输出：`stdout`、`stderr`、`off` 或绝对路径 |
| `U8CO_AUDIT_DIR` | 空（不写） | 按日审计目录（绝对路径，自动建目录 0750 / 文件 0640，容器需挂卷且 uid 10001 可写）。按 `U8CO_TIMEZONE` 本地日追加 `audit-YYYY-MM-DD.jsonl`，换日及启动时压缩旧文件并清理超期 `.jsonl.gz`；写入失败不中断请求 |
| `U8CO_AUDIT_RETENTION_DAYS` | 180 | 按日审计压缩文件保留天数，1 到 3660，无效时启动失败 |
| `U8CO_STATS_DB` | 无（停用） | 调用统计 SQLite 绝对路径；空或 `off` 停用，相对路径启动失败，目录不可写时降级。见[调用统计](#调用统计) |
| `U8CO_STATS_FLUSH_SECONDS` | 30 | 统计落库间隔（秒），1 到 3600，越界时启动失败 |
| `U8CO_STATS_RETENTION_DAYS` | 400 | 统计保留天数，1 到 3660，越界时启动失败 |

单发行者简写：同时设置 `U8CO_OIDC_ISSUER` 与 `U8CO_OIDC_AUDIENCE` 即增加一条信任项并与信任文件合并，其余同名键为：`U8CO_OIDC_JWKS_URL`、`U8CO_OIDC_NAME`（缺省 `default`）、`U8CO_OIDC_ALGORITHMS`、`U8CO_OIDC_WRITE_CLAIM`、`U8CO_OIDC_READ_CLAIM`、`U8CO_OIDC_WRITE_SCOPE`、`U8CO_OIDC_READ_SCOPE`、`U8CO_OIDC_ACCOUNTS_CLAIM`、`U8CO_OIDC_MGMT_CLAIM`、`U8CO_OIDC_MGMT_SCOPE`、`U8CO_OIDC_WRITE_ROLE`、`U8CO_OIDC_READ_ROLE`、`U8CO_OIDC_MGMT_ROLE`、`U8CO_OIDC_ROLES_CLAIM`、`U8CO_OIDC_ALLOW_INSECURE_HTTP`（`1` / `true` / `yes` / `on` 为真）。

**其他**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TIMEZONE` | `+08:00` | U8 服务器所在时区（固定偏移 `+HH:MM` / `-HH:MM` 或 IANA 时区名，忽略容器 `TZ`）。用于缺省登录日期与 API 写入策略时段，无效时启动失败 |
| `U8CO_IC_MAP_FILE` | 无 | 可选，公司间对照文件，见[公司间对照](#公司间对照) |
| `U8CO_MGMT_LINES_FILE` | 无 | 可选，经营管理利润表行定义，见[利润表与资产负债表行定义](#利润表与资产负债表行定义) |
| `U8CO_MGMT_BS_LINES_FILE` | 无 | 可选，经营管理资产负债表行定义，见[利润表与资产负债表行定义](#利润表与资产负债表行定义) |
| `U8CO_DOCS_URL` | 无 | 可选，文档站点根地址（绝对 `http` / `https` 地址）。设置后 `/v1/openapi.json` 的文档链接转为绝对地址（离线导出仍为相对地址），无效时启动失败 |

桥路径 `/u8co`、密钥派生标签（`u8co/v1/mac`、`u8co/v1/enc`）与签名请求头（`X-U8co-Ts`、`X-U8co-Nonce`、`X-U8co-Sig`）属于协议固定约定，非配置项，见[架构](architecture.md)。

<a id="https"></a>

### HTTPS

Linux 部署使用 `u8co open` 启用 HTTPS，见[允许其他计算机访问](linux.md#open)。手动配置或 Windows 服务使用以下环境变量：

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TLS_CERT_FILE` | 空（HTTP） | PEM 证书文件，服务器证书在前，后可附中间证书 |
| `U8CO_TLS_KEY_FILE` | 空 | PEM 私钥文件，权限要求同连接密钥文件 |
| `U8CO_TLS_KEY_PASSWORD_FILE` | 空 | 可选，私钥口令文件（UTF-8，忽略末尾换行），权限要求同连接密钥文件 |

- 证书与私钥须同时设置。文件不可读、权限过宽、密钥不匹配或证书已过期时进程启动失败。
- 设置证书后，该监听端口仅提供 HTTPS。更换证书后须重启服务。
- 证书距到期不足 30 天时 `/healthz` 返回 `tls_cert: "expiring"` 与 `tls_cert_expires_at`；运行中过期时为 `expired`。`python -m u8co_api.healthcheck` 检测到证书配置时自动改用 HTTPS 探测且不校验证书。
- 转换 PFX 证书：`u8co-api tls import-pfx server.pfx --cert server.crt --key server.key --password-file pfx.pass`（`--password-file -` 从标准输入读口令，禁止命令行传口令；输出未加密私钥，POSIX 权限 0600，Windows 上用 `--read-account "NT SERVICE\u8co-api"` 授读权限）。

### Windows 服务方式

`api/windows/` 脚本将 API 服务安装为 Windows 服务（64 位 Windows Server 2012 R2 / Windows 8.1 及以上，PowerShell 5.1 / 7，管理员权限，可重复执行）。安装步骤见[手动安装](manual-install.md#api-windows)。

离线包自带 Python 与依赖，安装时不访问网络。版本锁定见 `api/windows/payload.lock.json`。

运行目录 `<root>` 缺省为 `%ProgramData%\U8Co\api`，除下表外仅 `SYSTEM` 与 `Administrators` 可访问；服务以虚拟账户 `NT SERVICE\<服务名>` 运行：

| 目录 | 内容 | 服务账户权限 |
| --- | --- | --- |
| `app\` | 宿主程序 `u8co-api-service.exe`、自带 Python、依赖与许可文件 | 读取和执行 |
| `config\` | `api.env`、`bridge-secret.hex`、`u8co-trust.json`、HTTPS 证书与私钥 | 读取 |
| `keys\` | 调用方密钥文件 `caller-keys.json` | 读取 |
| `data\` | 调用统计 `stats.db` | 修改 |
| `logs\` | 服务日志 `service-yyyyMMdd.log`、按日审计 `audit\` | 修改 |

`api.env` 为唯一配置来源（UTF-8，每行 `名称=值`，`#` 注释，值不加引号；修改后须重启服务）：

- 接受本节全部环境变量，另接受 `HTTP_PROXY`、`HTTPS_PROXY`、`NO_PROXY`、`SSL_CERT_FILE`、`SSL_CERT_DIR`。
- 系统环境中的 `U8CO_*` 与 `PYTHON*` 不生效。
- `U8CO_SERVICE_LOG_DAYS`（缺省 30，1 到 3660）仅由宿主程序使用，控制服务日志保留天数。

宿主程序 `u8co-api-service.exe`：

| 命令 | 作用 | 退出码 |
| --- | --- | --- |
| `--root <目录> [--service-name <服务名>] --check-config [--json] [--skip-tls]` | 按服务启动规则核对 `api.env`、端口与文件权限（`--skip-tls` 跳过 `U8CO_TLS_*`；`--json` 格式同桥） | 0；3 不通过 |
| `--root <目录> --health` | 请求运行中服务的 `/healthz` 并输出应答 | 0；1 |
| `--root <目录> --get-settings` | 以一行 JSON 输出全部设置 | 0；3 |
| `--root <目录> [--service-name <服务名>] --set-settings` | 从标准输入读取 JSON 对象（`null` 表示删除），校验通过后写入并保留注释 | 0；3 |
| `--root <目录> --run <参数...>` | 在 `api.env` 环境下执行 `u8co-api <参数...>` | 该命令退出码 |
| `--root <目录> --console [--stop-event <名称>]` | 前台运行，由 Ctrl+C 或指定事件停止 | 0；5 自退；6 超时强杀 |
| `--version` / `--selftest` | 输出版本 / 执行自检 | 0；3 / 1 |

另有退出码 2（参数错误）与 4（Python 启动失败）。停止服务时等待在途请求最多 `U8CO_SHUTDOWN_GRACE` + 10 秒后强制终止。进程异常退出时按服务失败动作 60 秒后重启，每日最多两次。

`install-api.ps1` 主要参数：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `-Root`、`-ServiceName`、`-Port` | 见上、`u8co-api`、18090 | 同机安装第二套时三项均须不同 |
| `-Payload` | `api\windows\out\payload` | 离线包目录（逐文件核对 SHA-256） |
| `-BridgeRoot` | `%ProgramData%\U8Co\u8co` | 本机桥运行目录 |
| `-BridgeUrl`、`-BridgeSecretFile` | 取自本机桥 | 桥位于其他计算机时必填；`-BridgeSecretFile:-` 从标准输入读一行 |
| `-AllowedAccounts`、`-ReadOnlyAccounts` | 取自本机桥 | 写入 `U8CO_ACCOUNTS`、`U8CO_READONLY_ACCOUNTS` |
| `-ListenAddress` | `127.0.0.1` | `0.0.0.0` 须同时提供 HTTPS 证书 |
| `-AllowedClients` | 无 | 防火墙放行来源 IP；无证书时拒绝；重跑未指定时保留现规则 |
| `-TlsCertFile`、`-TlsKeyFile`、`-TlsKeyPasswordFile` | 无 | PEM 证书与私钥，复制至 `config\` |
| `-TlsPfx`、`-TlsPfxPasswordFile` | 无 | PFX 证书，自动转 PEM；`-TlsPfxPasswordFile:-` 从标准输入读口令 |
| `-KeyName`、`-KeyAccounts`、`-KeyPermissions` | 无、无、`read` | 尚未配置调用方密钥时创建首个密钥 |
| `-U8Home` | 取自本机桥 | 脚本拒绝写入的 U8 目录 |
| `-ValidateOnly`、`-BridgeLater` | 否 | 仅校验不改动；`-BridgeLater` 仅配合 `-ValidateOnly`，跳过尚未安装的本机桥 |

- `api.env` 已存在时不覆盖，仅提示未生效参数；证书参数每次均生效。任一步失败时自动回滚。
- 其他脚本：`uninstall-api.ps1`（删除服务、防火墙规则与 `app\`，保留数据）、`rotate-secret.ps1`（轮换共享密钥，支持 `-Target Bridge|Api|Events`）、`set-access.ps1`（同步修改账套、来源名单、`WritePermission` 与监听范围，未指定项不变，`none` 清空）、`set-policy.ps1`（应用/冻结/回退写入策略）。各脚本 `-Root` / `-BridgeRoot` / `-EventsRoot` 传 `none` 表示本机未装该侧。
- 脚本加 `-Json` 时最后一行输出纯 ASCII JSON；退出码 0 成功、1 失败、3 服务已安装但未创建调用方密钥。组策略限制脚本执行策略或修改「作为服务登录」时，须由管理员放行脚本并保留 `NT SERVICE\ALL SERVICES`。

## 3. 写入控制与账套开放

本服务直接修改 U8 业务数据。开放写入前，须在与目标账套同版本、同选项的测试账套上按拟定配置预演，再逐账套开放。

### 闸门

每笔写入依次经过以下各层，任一层拒绝即不写入：

| 层 | 配置位置 | 作用 | 拒绝时 | 生效方式 |
| --- | --- | --- | --- | --- |
| API 账套白名单 | `U8CO_ACCOUNTS`、信任项 `accounts`、令牌账套声明 | 限定可调用账套 | 403 `account_not_allowed` | 环境变量重启生效；信任项自动重载；令牌换发后生效 |
| API 只读账套 | `U8CO_READONLY_ACCOUNTS` | 禁止名单中账套的一切写入（含预演） | 403 `account_read_only` | 重启 API |
| API 只读例外 | `U8CO_READONLY_EXCEPTIONS` | 在只读账套上按账套、操作员或调用系统放行指定操作 | 403 `account_read_only` | 重启 API |
| API 读写权限 | 信任项写权限配置或调用方密钥 `write`（见[调用方认证](authentication.md)） | 限定可写调用方 | 403 `forbidden`（不访问桥） | 信任项、密钥文件自动重载；令牌换发后生效 |
| API 写入策略 | `U8CO_WRITE_POLICY_FILE` | 冻结、时段、放行规则、操作员、行数与金额上限 | 见[判定顺序与错误码](#判定顺序与错误码) | 自动重载 |
| 桥账套白名单 | `allowedAccounts` | 限定桥可登录账套 | 403 `account_not_allowed` | 重启桥 |
| 桥只读账套 | `readOnlyAccounts` | 禁止名单中账套的一切写入（登录前与出队后各查一次） | 403 `account_read_only` | 重启桥 |
| 桥只读例外 | `readOnlyExceptions` | 同 API 只读例外 | 403 `account_read_only` | 重启桥 |
| 写入分级 | `enableReplicatedWrites`、`testAccounts` | 第二级写入缺省关闭，开启后仅限测试账套（`open` 显式写明的操作除外） | 403 `feature_disabled` / `test_account_only` | 重启桥 |
| 桥写入策略 | `writePolicyFile` | 同 API，另加写入限额与许可点数保护 | 见[判定顺序与错误码](#判定顺序与错误码) | 自动重载 |
| 桥功能权限检查 | `writePermission` | 检查操作员 U8 功能权限，见[写入前的功能权限检查](#write-permission) | 403 `no_permission`（`enforce`） | 重启桥 |
| U8 权限 | U8 系统管理 | 操作员功能、数据与字段权限 | 403 `no_permission` / 409 `u8_rejected` | 立即生效（读权限快照缓存 60 秒） |

API 与桥应配置同一份策略：API 提前拒绝可省去跨机往返；桥是最终防线，直接调桥的客户端亦无法绕过。仅配置 API 时，限额与许可保护不生效。

### 只读账套

仅需读取的账套应在两侧同时列为只读：桥 `readOnlyAccounts` 与 API `U8CO_READONLY_ACCOUNTS`。

- 全部写路由（含预演 `rollback` / `validate` / `plan`、带幂等键的重发及 `intercompany/generate_buyer` 买方）返回 403 `account_read_only`（不带 `Retry-After`）；读路由与经营管理查询不受影响。查询历史结果请使用读路由 `idempotency/get`。
- 独立于写入策略与写入分级：策略放行全部或账套位于 `testAccounts` 均不能解除只读。
- 开放顺序：先加入 `readOnlyAccounts` 与 `U8CO_READONLY_ACCOUNTS`，再加入 `allowedAccounts` 与 `U8CO_ACCOUNTS`。
- `/v1/co/health` 报告 `api_read_only_accounts` 与桥侧 `read_only_accounts`；审计行 `policy` 记 `account_read_only`。

### 只读例外

只读例外按账套、调用身份与**操作编号**逐项放行只读账套上的写入，账套仍保留在只读名单中。API `U8CO_READONLY_EXCEPTIONS` 与桥 `readOnlyExceptions` 共用同一份 JSON 数组：

```json
[
  {"accounts": ["801"], "operators": ["op001", "op002"], "open": ["vouchers/create:sale_order", "vouchers/verify#verify:sale_order", "vouchers/verify#unverify:sale_order"]},
  {"accounts": ["801", "802"], "callers": ["app-a"], "open": ["vouchers/generate:dispatch<-sale_order", "vouchers/generate:sale_out<-sale_return", "archives/create:inventory"]},
  {"accounts": ["802"], "operators": ["op009"], "type": "archives", "op": "customer_fields"}
]
```

| 键 | 说明 |
| --- | --- |
| `accounts` | 账套列表，须为只读名单子集 |
| `operators` | 按操作员放行，与 `callers` 二选一，非空。仅忽略 ASCII 大小写，不去首尾空白，禁止双引号、反斜杠与控制字符 |
| `callers` | 按调用方放行：已验签信任项或调用方密钥的 `name`（字母开头，1 到 63 个字符 `[A-Za-z0-9_-]`，不可为 `sha256`） |
| `open` | 操作编号非空列表，无通配；不可与旧写法键（`type`、`op`、`voucher`、`archives`）同项混用 |

**操作编号**格式为 `<路由>[#<action>][:<类型>][<-<来源>][+<后缀>]`（路由为 `/v1/co/` 之后部分）：

- `#<action>`：路由接收 `action` 时（`notes/process` 取 `op`），如 `vouchers/verify#arap_verify:sale_invoice`。
- `:<类型>`：单据类型、档案、应收应付侧或模块，如 `archives/create:customer`、`arap/writeoff:ar_receipt`、`arap/writeoff/cancel:AR`、`periods/close#close:gl`、`arap/process/voucher:HXAR`（核销取 `receipt.type`，处理制单取批次号首字母）。
- `<-<来源>`：仅用于 `vouchers/generate`，省略 `source_type` 时仍须写出缺省来源，如 `vouchers/generate:purchase_in<-arrival`。
- `+<后缀>`：`+mixed`（多类型合并制单/取消制单，每种类型各列一项）、`+allocations`（生产订单修改替代料，兼改行/备注另需 `vouchers/update:production_order`）、`+components`（生产订单子件增删改或新增带子件）、`+through`（逐月结账）。

**可开放范围：** 全部编号登记于 `co/bridge/res/write-operations.json`。仅允许开放 U8 组件完成（`by: u8`）且有真实回归用例（`cases` 非空）的操作，以及标 `kept` 的操作。无效编号、受控 SQL 写入（`by: sql`）、无用例操作或桥关闭对应 `switch` 开关的操作均会导致桥和 API **无法启动**。第二级写入中允许写进 `open` 的操作，经 `open` 逐项写明后在非测试账套上放行，不再检查 `enableReplicatedWrites` 与 `testAccounts`（旧写法不会放开它们）。

**判定与联动：** 单笔请求执行的全部操作均须命中规则（可由不同规则分别命中），少一项即整体 403。预演、幂等重发、`transactions` 组合写入每一步、`intercompany/generate_buyer`（按买方 `vouchers/generate:<类型><-purchase_order`）及旧审核路由同样判定。编号按路由与类型开放、不分字段（如 `vouchers/update:dispatch` 含改单号，`archives/customer_fields` 含全部白名单列）。连带操作须一并放行：

| 请求 | 另须放行 |
| --- | --- |
| 销售出库单修改带 `dispatch` / `unverify: true` / `reverify: true` | `vouchers/change:dispatch` / `vouchers/verify#unverify:sale_out` / 另加 `#verify:sale_out` |
| 参照限额领料单生单 / 删除限额领料单 | `vouchers/verify#verify:limit_issue` / `vouchers/delete:material_out` |
| `arap/voucher/delete` 带 `with_arap_unverify: true` | 对应发票类型的 `vouchers/verify#arap_unverify` |
| `arap/voucher` 带 `with_arap_verify: true`（仅预演） | 对应发票类型的 `vouchers/verify#arap_verify` |

**命中之后与 `callers`：**

- 仍须通过写入策略（按 `(type, op)` 判定）、跨月检查、限额与 U8 权限（存货新增由桥查 `AS009`）。可用 [`perm/check_operations`](ref/system/perm.md#check-operations) 核对操作员权限。
- `callers` 命中已验签信任项或密钥 `name` 时放行任意操作员，但仍受信任项 `operators.allow` / `deny` 约束；信任项 `name` 在信任文件与环境变量间须唯一。API 在写路由上经签名请求体字段 `caller_trust` 传给桥（不参与幂等键，请求体自带则拒绝；直连桥不带 `caller_trust` 不命中 `callers`）。
- 审计记 `read_only_exception: true`、`read_only_match: "operator"|"caller"`；健康检查列出 `api_read_only_exceptions` 与 `read_only_exceptions`。
- 修改配置前须在桥上运行 `u8co-bridge.exe --check-config --root <目录>`；升级顺序为先桥、再 API、最后改配置，回滚相反；撤回即移除配置并重启。需可撤销时成对开放（新增/生单配删除、审核配弃审、制单配取消制单、地址/开票单位增配删、`head_fix`/`so_defines`/`tax_fix` 可写回原值、错建客户用 `customer_fields` 设 `end_date`）。

**旧写法（`type` / `op`）对照表：** 旧写法长期有效，加载时转为右列编号，表外组合启动失败；新开放请使用 `open`。

| `type` | `op` | `voucher` / `archives` | 对应编号 |
| --- | --- | --- | --- |
| `archives` | `customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company` | 不写 | `archives/<op>` |
| `archives` | `create` / `delete` | `district_class`、`customer`、`inventory`（`delete` 仅 `district_class`） | `archives/<op>:<档案>` |
| `vouchers` | `head_fix`、`so_defines`、`tax_fix` | 依次 `dispatch`、`sale_order`、`sale_invoice`（可省） | `vouchers/<op>:<类型>` |
| `vouchers` | `create` | `sale_order`、`other_out`、`purchase_order`、`ar_bill` | `vouchers/create:<类型>` |
| `vouchers` | `update` | `sale_order`、`dispatch`、`sale_out`、`sale_invoice`、`purchase_in` | `vouchers/update:<类型>` |
| `vouchers` | `close` / `change` | `close`：`sale_order`；`change`：`sale_order`、`dispatch`、`purchase_order` | `vouchers/close#close:sale_order` / `vouchers/change:<类型>` |
| `vouchers` | `verify` | `sale_order`、`dispatch`、`sale_invoice`、`sale_out`、`other_out`、`purchase_order`、`purchase_in`、`purchase_invoice`、`ar_bill` | `vouchers/verify#verify:<类型>` 与 `#unverify:<类型>`（不含应收应付审核） |
| `vouchers` | `arap_verify`、`arap_unverify` | `sale_invoice`、`purchase_invoice` | `vouchers/verify#<op>:<类型>` |
| `vouchers` | `generate` / `generate_return` | `dispatch`、`sale_invoice`、`sale_out`、`purchase_in`、`purchase_invoice` / `sale_out` | 来源依次固定 `sale_order`、`dispatch`、`dispatch`、`purchase_order`、`purchase_in` / `sale_out<-sale_return` |
| `vouchers` | `delete` | `sale_order`、`dispatch`、`sale_out`、`sale_invoice`、`purchase_order`、`purchase_in`、`purchase_invoice`、`ar_bill` | `vouchers/delete:<类型>` |
| `workflow` | `approve`、`disagree` | `qm_incoming_check`、`qm_product_check`、`qm_incoming_reject`、`qm_product_reject` | `workflow/<op>:<类型>` |
| `arap` | `writeoff` / `writeoff_cancel` | `ar_receipt`、`ap_payment` / `ar_receipt` | `arap/writeoff:<类型>` / `arap/writeoff/cancel:AR` |
| `arap` | `voucher` / `voucher_delete` / `voucher_redo` | `sale_invoice`、`ar_receipt`、`purchase_invoice`、`ap_payment`、`ar_bill`（`voucher_delete` 无收付款，`voucher_redo` 仅 `sale_invoice`） | `arap/voucher[:/delete:/redo]:<类型>`（`sale_invoice` 含 `+mixed`，`ar_bill` 仅 `+mixed`） |

### 第二级写入

第二级写入复现 U8 界面 SQL，路由清单与风险见[已知限制](limitations.md)。开放条件（含预演，仅在桥上配置）：

1. `enableReplicatedWrites: true`，否则 403 `feature_disabled`。
2. 账套位于桥 `testAccounts`，否则 403 `test_account_only`。

例外：只读账套 `open` 逐项写明请求全部操作时不受以上两项约束。

- 通常在登录 U8 前与出队后各判定一次；`arap/voucher/delete` 须在登录后、事务写入前读取凭证判定。
- 禁止列入正式账套。策略放行全部（`"type": "*", "ops": ["*"]`）不能打开第二级写入。健康检查与 `meta` 的 `replicated_writes` 报告开关状态。

### 写入策略

**启用：** 桥在 `config.json` 配置 `writePolicyFile`（相对路径按运行目录解析且须位于其下，首次启用须重启桥），API 配置 `U8CO_WRITE_POLICY_FILE` 指向同一份 JSON（UTF-8，可带 BOM，API 侧上限 1 MiB）。两侧均未配置时无策略；配置后文件缺失或无效时所有写入（含预演）返回 503 `write_policy_unavailable`，读路由不受影响。

```json
{
  "version": 1,
  "reloadSeconds": 2,
  "comment": "写入策略示例。改动前先在测试账套预演",
  "freeze": { "global": false, "accounts": [], "reason": "月末结账" },
  "windows": [ { "days": "1-6", "start": "08:00", "end": "20:00" } ],
  "denyDates": ["2026-12-31"],
  "license": { "maxConcurrentLogins": 4, "holdWritesWhen": ["full"] },
  "defaults": { "writesPerMinute": 10, "writesPerDay": 200, "maxLines": 200, "maxAmount": 0 },
  "unlisted": "deny",
  "accounts": {
    "801": {
      "operators": { "allow": [], "deny": ["op002"] },
      "quotas": { "writesPerDay": 100, "maxAmount": 500000 },
      "allow": [
        { "type": "sale_order", "ops": ["create", "update", "verify"] },
        { "type": "purchase_order", "ops": ["create", "verify"] }
      ]
    },
    "802": { "allow": [] }
  }
}
```

任意层级出现未知键整份文件无效；每层均可写 `"comment"`。键名、`type`、`ops` 区分大小写；操作员编码忽略 ASCII 大小写。

**顶层键与账套键**

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `version` | 必填 | 整数 `1` |
| `reloadSeconds` | 2 | 重读间隔（秒），1 到 3600 |
| `freeze` | 关闭 | `{global, accounts, reason}`：冻结全部或指定三位账套号，原因附于错误消息后 |
| `windows` | 不限 | `[{days, start, end}]`：ISO 星期（`1-5`、`1,3,5` 等，无空格）与 `HH:MM`（含 `start` 不含 `end`，不跨午夜）；不可为空数组 |
| `denyDates` | `[]` | `yyyy-MM-dd` 全天禁写日期 |
| `license` | 不限 | 仅桥生效：`maxConcurrentLogins`（0 到 64）、`holdWritesWhen`（`near`、`full`、`unknown` 子集） |
| `defaults` | 全 0 | 缺省上限（0 不限）：`writesPerMinute`（0–100000）、`writesPerDay`（0–10000000）、`maxLines`（0–100000）、`maxAmount`（0–1 万亿） |
| `unlisted` | `"deny"` | 未列入 `accounts` 的账套：`"deny"` 拒绝，`"allow"` 放行全部（测试或仅跨月检查） |
| `sameMonth` | 不检查 | `{rules: [{acc, type, op, mode}]}`，见[跨月检查](#same-month) |
| `accounts.<账套>.operators` | 无 | `{allow: [], deny: []}`：`deny` 优先；`allow` 为空不限 |
| `accounts.<账套>.quotas` | 同 `defaults` | 按键覆盖 `defaults` |
| `accounts.<账套>.allow` | `[]` | `[{type, ops}]`：`type` 为单据类型、路由族或 `"*"`，`ops` 为操作词数组或 `["*"]`。列出账套但未写 `allow` 等同不放行 |

测试环境放行全部：`{"version": 1, "unlisted": "allow"}`。

**操作词与分类：** `op` 共 40 个：通用（`create`、`update`、`delete`、`verify`、`unverify`、`close`、`open`、`generate`、`lock`、`unlock`、`workflow`、`other`）、单据专用（`head_fix`、`so_defines`、`tax_fix`、`change`、`position_clear`）、档案专用（`customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`、`person_salesperson`、`person_operator`）、总账（`copy`、`cash_flow`、`compact`、`options`、`post`）、应收应付（`writeoff`、`voucher`、`process`、`writeoff_cancel`、`voucher_redo`、`voucher_delete`）、存货与固定资产（`estimate_cost`、`fa_change`）。

| 路由 | `type` | `op` |
| --- | --- | --- |
| `vouchers/create`、`update`、`delete`、`generate`、`head_fix`、`so_defines`、`tax_fix`、`change`、`position_clear` | 请求体 `type` | 同路由名（单列项不随 `update`/`delete` 连带放行） |
| `vouchers/verify`、`close`、`lock` | 请求体 `type` | `verify`/`arap_verify` → `verify`；`unverify`/`arap_unverify` → `unverify`；`close`/`open`；`lock`/`unlock` |
| `workflow/*` / 专用审核路由 `sale-orders/verify`、`dispatches/verify` | 请求体 `type` / `sale_order`、`dispatch` | `workflow` / `verify`、`unverify` |
| `gl/vouchers/create`、`update`、`delete`、`verify`、`unverify`、`post`、`copy`、`cash_flow`、`compact`、`gl/options` | `gl` | 同路由名（`reverse` → `create`；`gl/transfer/*` → `voucher`；`void`/`unvoid`/`sign`/`unsign`/`unpost` → `other`） |
| `archives/create`、`update`、`delete` 及专用档案路由 | `archives`（`archive=fa_card` 时为 `fa_card`） | 同路由名（专用路由均单列） |
| `arap/*` | `arap` | `writeoff*` → `writeoff`；`voucher`/`process/voucher` → `voucher`；`merge`/`transfer`/`red_offset`/`exchange_gain`/`bad_debt` → `process`；`writeoff/cancel`、`voucher/redo`、`voucher/delete` 各自单列；其余取消 → `other` |
| `notes/*`、`openings/*`、`periods/close`、`ia/*`、`fa/changes/create` | `notes`、`openings`、`periods`、`ia`、`fa_card` | `notes`：`create`/`delete`/`process`；`openings/post`：`post`/`other`；`openings/arap`：`create`/`delete`/`verify`/`unverify`；`periods/close`：`close`/`open`；`ia`：`post`/`other`、`close`/`open`、`voucher`/`other`、`estimate_cost`；`fa/changes/create`：`fa_change` |
| `intercompany/generate_buyer` / `transactions` | 买方类型 / 各步自分类 | `generate` / 逐步判定 |

- 取消核销、凭证重做、取消制单须单独写明；`arap/voucher/delete` 带 `with_arap_unverify: true` 另须放行对应发票 `unverify`；限额领料单生单/删除连带操作同只读例外。其余取消类与缺失/错误 `action` 均归 `other`。
- 通配 `"type": "*"` 与 `"ops": ["*"]` 同用将放行该账套全部第一级写入，启用前须逐项确认。

#### 跨月检查（sameMonth） {#same-month}

防止登录日期与单据日期跨月导致审核记入错误期间。未配置时不检查：

```json
"sameMonth": {
  "rules": [
    { "acc": "*",   "type": "dispatch",     "op": "*",      "mode": "block" },
    { "acc": "801", "type": "sale_invoice", "op": "verify", "mode": "warn" }
  ]
}
```

- 每项必填 `acc`（`"*"` 或三位账套号）、`type`（不可 `"*"`）、`op`（`"*"` 或操作词）、`mode`（`off`、`warn` 记录 `cross_month_warn`、`block` 返回 409 `cross_month`）；同一 `(acc, type, op)` 重复则文件无效。匹配优先精确账套号，其次精确操作，未命中按 `off`。
- 支持 `type`：`sale_order`、`dispatch`、`sale_return`、`sale_invoice`、`sale_out`、`purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`transfer`、`ar_receipt`、`ar_bill`、`ar_refund`、`purchase_invoice`、`ap_payment`、`ap_bill`、`ap_refund`。
- 日期来源：登录日期为请求 `date`（缺省 `U8CO_TIMEZONE` 当日）；表头日期字段为 `transfer` 取 `dTVDate`、收付款/应收应付单取 `dVouchDate`、采购发票取 `dPBVDate`、其余取 `dDate`。新增/生单取请求体 `head`（格式错误返回 400 `bad_request`）；已有单据操作由桥登录后读取表头日期，请求体含新日期时新旧日期均须同月。
- 制单 `arap/voucher`、凭证重做 `arap/voucher/redo`（含 `repair`）按来源单据类型检查；删除限额领料单连带检查 `material_out` 删除；处理制单、存货核算制单与核销不检查。
- 桥在登录后、执行前判定（含预演）；API 仅对不带幂等键的请求预检 `head` 日期（带幂等键交桥在重放后判定）。拒绝返回 409 `cross_month`，`detail` 为 `{type, op, doc_date, login_date}`（多单时带首张 `id`）。仅用跨月检查的最小配置为 `{"version": 1, "unlisted": "allow", "sameMonth": {...}}`。

#### 判定顺序与错误码

API 调桥前、桥登录前与出队后依次判定，以最先不通过者为准：

| 步 | 条件 | HTTP | 错误码 | 说明 |
| --- | --- | --- | --- | --- |
| 1 | 策略缺失或首次加载无效 | 503 | `write_policy_unavailable` | API `Retry-After: 30` |
| 2 | `freeze.global` 或账套在 `freeze.accounts` | 503 | `write_frozen` | 附 `freeze.reason`，API `Retry-After: 300` |
| 3 | 当日在 `denyDates` 或不在 `windows` | 503 | `write_window` | API `Retry-After: 300` |
| 4 | 账套未放行或无规则匹配 | 403 | `write_not_allowed` | `detail` 含 `type`、`op` |
| 5 | 操作员名单不通过（`unlisted: "allow"` 账套不查） | 403 | `operator_not_allowed` | — |
| 6 | 行数超 `maxLines`（仅 `create`/`update`/`generate` 的 `lines`）或金额超 `maxAmount`（仅收付款/退款单 `create`/`update` 合计绝对值，含无法解析/重复大小写键/外币缺本币） | 400 | `write_limit` | `detail` 含 `max`、`actual` |
| 7 | 许可状态在 `holdWritesWhen`（仅桥） | 503 | `u8_license_full` | — |
| 8 | 账套写入限额已满（仅桥；预演仅查不计） | 429 | `write_quota` | `detail.retry_after_seconds`，API `Retry-After` 默认 60 |
| 9 | 新 U8 登录达 `maxConcurrentLogins`（仅桥，读写同计） | 503 | `u8_license_hold` | API `Retry-After: 30` |
| 10 | `sameMonth` 为 `block` 且跨月 | 409 | `cross_month` | `detail` 含 `type`、`op`、`doc_date`、`login_date` |

上述拒绝均未执行写入且不占用幂等键（桥登录后拒绝的 `cross_month` 亦释放幂等键）。503 与 429 可重试；400、403、409 勿原样重试。

#### 重载

桥每隔 `reloadSeconds`（无有效策略时 2 秒）按文件 SHA-256 重读；API 在判定或健康检查距上次读取超过 `reloadSeconds` 时重读。修改策略文件应先写临时文件再原子替换。

| 文件状态 | 结果 | 审计事件 | `state` |
| --- | --- | --- | --- |
| 有效 | 切换为新策略 | `write_policy_loaded` | `ok` |
| 无效 | 保留上一份有效策略；启动即无效则拒写 | `write_policy_invalid` | `invalid` |
| 已删除 | 拒绝全部写入 | `write_policy_missing` | `missing` |
| 读取出错 | 保持现状，下轮重试 | 无 | 启动即失败时 `missing` |

#### 修改策略 {#policy-edit}

支持直接替换文件、Windows `set-policy.ps1`（同步改桥与 API）和 Linux `u8co-api policy`（或 `u8co policy`）。命令先校验并列出差异，放宽项须逐个确认。

```powershell
# Windows（管理员；标准输入传内容用 -Policy:-，勿留空格）
.\set-policy.ps1 -Policy .\write-policy.json -Confirm 801.add.sale_order.verify
.\set-policy.ps1 -Freeze all -Reason "月末结账"     # 或 -Freeze 801,802 / -Unfreeze / -Undo
```

```bash
# Linux / Docker（需挂载可写目录）
u8co-api policy show
u8co-api policy check < write-policy.json
u8co-api policy set --confirm 801.add.sale_order.verify < write-policy.json
u8co-api policy freeze 801,802 --reason "月末结账"  # unfreeze / undo
```

- 放宽项（解除冻结、扩大时段、删禁写日、放大/取消上限、`unlisted` 改 `allow`、新增放行或操作员、放宽跨月/许可、从失效恢复 `policy.unavailable`）须在 `-Confirm` / `--confirm` 写明编号；解除冻结命令自动确认解除项。
- 原子替换保留上一版有效策略至 `<文件>.prev`（支持回退一步），并发写入经 `<文件>.lock` 互斥（超 10 秒返回 `locked`）；传 `-Expect` / `--expect <revision>` 可防并发覆盖（冲突返回 `conflict`）。
- 退出码（两侧一致）：0 成功，1 内部/用法错误或 `conflict`，2 校验未通过或待确认，3 无权读写 `access_denied`。Windows 首次启用或未启用时 `-Freeze` 自动写出文件并按需重启；单改容器侧不影响桥。

#### 时区

桥按 Windows 本机时间判定 `windows` 与 `denyDates`，API 按 `U8CO_TIMEZONE`，双方须一致。

#### 限额（只在桥上）

按账套统计非预演且结果为 2xx 或 504 `outcome_unknown` 的写入（在途写入预先占位，失败退回；幂等重放不计）：

- 每分钟：内存 60 秒滑动窗口，重启清零。
- 每天：按本地日保存于审计目录 `write-quota.json`（未配置审计目录时不落盘；损坏时归零并记 `write_quota_load_failed`）。
- 429 的 `retry_after_seconds`：日限额至本地午夜，分钟限额至最早一笔满 60 秒（至少 1 秒），全为在途占位时 5 秒。

#### 许可保护（只在桥上）

- `holdWritesWhen`：桥许可状态（`ok` / `near` / `full` / `unknown`）命中列表时暂停写入（503 `u8_license_full`），读路由不受影响。
- `maxConcurrentLogins`：本进程同时存在的 U8 登录（含 `loginReuse` 缓存，不含缓存命中复用与同请求嵌套登录）达上限时新登录返回 503 `u8_license_hold`（先尝试释放闲置缓存登录）。`--check-config` 在值小于 2 或开启 `loginReuse` 时不大于 `staWorkers` 告警。

### 按账套串行写入

`serializeWrites` 取值见第 1 节「写闸门」。`"account"` 仅串行同一账套写入，可缩短多账套并发排队；`UFSystem` 公共任务（审批流孤儿清理、许可登记）不跨账套串行。启用前须在多个测试账套并行验证（含同时审批终审）。

### 审计和健康检查

- 桥审计行含 `caller`（API 传入 `<信任项名>:<客户端>`，过长换哈希）、`op`、`policy`（`allow` / 错误码 / `account_read_only` / `cross_month_warn`）、`perm_missing`（`writePermission=log` 时）。API 审计行含 `type`、`op`、`outcome`。
- 健康检查 `write_policy` 未配置时为 `{"state": "off"}`，配置后含 `state`、`version`、`loaded_at`、`freeze`、`window_open` 及（有跨月规则时）`same_month: {hash, rules}`（同一文件双侧 `hash` 一致）。`/v1/co/health` 透传缺省桥与分流桥，另给 `api_write_policy`。
- 建议告警：`write_policy.state != "ok"`、工作时段 `window_open` 为 `false`、非预期 `freeze`、正式桥 `replicated_writes` 为 `true`，以及审计出现 `write_policy_invalid`、`write_policy_missing`、`outcome_unknown`、`write_quota`。

预演与正式开放步骤见[预演检查清单](guide/writes.md#rehearsal-checklist)与[开放检查清单](guide/writes.md#rollout-checklist)。

## 4. API 可选功能

### 按账套分流的桥

同一 U8 服务器可运行多个桥实例，由 `U8CO_BRIDGE_ROUTES_FILE`（JSON，上限 64 KiB）指定账套分流；未列出账套与无账套路由（`/v1/co/health`、`/v1/co/meta`）仍走缺省桥 `U8CO_BRIDGE_URL`。

```json
{
  "routes": [
    {
      "accounts": ["998"],
      "url": "http://203.0.113.10:18100/u8co",
      "secret_file": "/run/secrets/u8co_bridge_secret_998",
      "timeout": 90
    }
  ]
}
```

| 键 | 必填 | 说明 |
| --- | --- | --- |
| `routes` | 是 | 顶层唯一键，数组 |
| `accounts` | 是 | 三位账套号非空列表，不可重复，须均为 `U8CO_ACCOUNTS` 子集 |
| `url` | 是 | 桥地址，规则同 `U8CO_BRIDGE_URL` |
| `secret_file` | 是 | 独立共享密钥文件，权限同 `U8CO_BRIDGE_SECRET_FILE`。相对路径按 `U8CO_RUNTIME_ROOT` 解析（Windows 服务自动传入），未设时按工作目录 |
| `timeout` | 否 | 读桥超时（秒，≥ 80），省略沿用 `U8CO_BRIDGE_TIMEOUT`；长时操作取本值与 `U8CO_BRIDGE_LONG_TIMEOUT` 较大者 |

- 任何配置错误（未知键、重复账套、密钥无效等）均使进程启动失败，不回退缺省桥；缺省桥未就绪时整体返回 503。
- 幂等记录按桥隔离，迁移账套前须确认无待重试写请求，切勿跨账套复用幂等键。审计 `bridge` 字段记 `default` 或 `routes[序号]`。
- `/v1/co/health` 并行探测分流桥（单桥读超时 8 秒、合计上限 10 秒），结果列于 `routes[]`，单桥故障不影响整体状态码；`/healthz` 返回 `bridge_routes` 数量以及缺省桥后台探测状态 `bridge`（每 30 秒一次）与 `bridge_checked_at`。

### 公司间对照

`U8CO_IC_MAP_FILE` 指向公司间对照 JSON 文件（UTF-8，上限 256 KiB），未配置时公司间与多账套合并接口返回 404 `ic_not_configured`，文件无效时进程启动失败，修改后须重启 API。完整格式与抵销规则见[多账套与公司间](ref/reports/group.md#ic-map)。

### 利润表与资产负债表行定义

`U8CO_MGMT_LINES_FILE`（利润表）与 `U8CO_MGMT_BS_LINES_FILE`（资产负债表）指向自定义行定义 JSON 文件（UTF-8，各上限 64 KiB），未配置时使用内置 2007 年企业会计准则一级科目。文件无效时进程启动失败，修改后须重启 API。内置科目表与自定义格式见[经营分析](ref/reports/mgmt.md#line-definitions)。

### 调用统计

配置 `U8CO_STATS_DB` 后，API 服务按小时汇总各接口调用次数、错误与耗时（接口见[调用统计](ref/system/stats.md)）。

- SQLite 采用 WAL 模式，同目录会生成 `-wal`、`-shm`；运行账户（容器 uid 10001）须具备目录写权限，须置于本地磁盘且仅由单个 API 进程写入。
- 库不可写时请求照常处理，`/healthz` 的 `stats` 为 `degraded`，恢复后自动补写内存暂存数据。备份使用 `sqlite3` 的 `.backup` 或停服复制。
- 经 HTTP 查询统计须为信任项或调用方密钥授予 `stats` 权限（[授权键](authentication.md#授权键)）。

本机命令行查询（直接读取统计库与按日审计目录，无需令牌；Windows 服务经 `u8co-api-service.exe --root <目录> --run stats ...` 执行）：

```bash
u8co-api stats callers --days 7 --json
u8co-api stats usage --caller app-a
u8co-api stats recent --limit 20
```

- `callers` 列出各调用方统计与密钥最后使用时间；`usage` 列出各接口耗时与失败次数；`recent` 列出 400 及以上错误调用（需 `U8CO_AUDIT_DIR`，不含单据内容）。
- 支持 `--days N`（缺省 7）、`--caller <名称>`、`--limit N`（`recent` 缺省 50），时间均为 UTC。退出码：0 成功，1 失败，2 用法错误。

### 监控指标 {#metrics}

API 服务与事件推送服务均提供 `GET /metrics`（Prometheus 文本格式 0.0.4），无需额外配置，不依赖 `U8CO_STATS_DB`，内存计数随重启归零。

| 指标 | 类型 | 标签 | 说明 |
| --- | --- | --- | --- |
| `u8co_api_requests_total` | counter | `route`、`caller`、`outcome` | 请求数（`/healthz`、`/metrics` 不计） |
| `u8co_api_request_duration_seconds` | histogram | `route` | 请求耗时（秒） |
| `u8co_api_requests_in_progress` | gauge | 无 | 处理中请求数 |
| `u8co_api_bridge_up` | gauge | `bridge` | 缺省桥后台探测正常为 1，否则 0（分流桥无样本） |
| `u8co_api_build_info` | gauge | `version` | 恒为 1 |
| `u8co_events_published_total` / `u8co_events_publish_failures_total` | counter | 无 | 已发布事件数 / 发布失败次数 |
| `u8co_events_outbox_events` / `u8co_events_outbox_blocked` | gauge | 无 | 出箱待发事件数 / 发布阻塞标志（1 为阻塞） |
| `u8co_events_poll_age_seconds` | gauge | `account`、`type` | 距上次成功轮询秒数 |

- API `/metrics` 认证方式为 `Authorization: Bearer <令牌或密钥>`，须具备 `stats` 及读或写权限，不占限流名额，照常记审计。建议创建专用监控密钥：`u8co-api keys create --name app-a --accounts 801 --read --stats`。
- 事件推送服务 `/metrics` 位于 `health.listen`，无认证，缺省仅监听本机；对外开放时须用防火墙限制来源。

Prometheus 抓取与告警示例：

```yaml
scrape_configs:
  - job_name: u8co-api
    scheme: https            # 未启用 HTTPS 时为 http
    static_configs:
      - targets: ["u8co.example.com:8080"]
    authorization:
      credentials_file: /etc/prometheus/u8co.key
  - job_name: u8co-events
    static_configs:
      - targets: ["127.0.0.1:8090"]
```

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

按当前环境变量（含分流桥）向桥查询 `U8CO_ACCOUNTS` 各账套名称，只读、不登录 U8、不输出密钥，单次超时 10 秒：

```bash
u8co-api accounts --json
```

Windows 服务经 `u8co-api-service.exe --root <目录> --run accounts --json` 执行。`--json` 输出 `{"ok":true,"accounts":[{"acc":"801","name":"示例账套A"}]}`；退出码 0 成功、1 失败、2 用法错误。

### 调用方认证 {#caller-keys}

`U8CO_KEYS_FILE`、`U8CO_TRUST_FILE` 与 `U8CO_OIDC_*` 的文件格式、管理命令与校验规则见[调用方认证](authentication.md)。

### 配置备份和还原 {#config-backup}

用于迁移或重装。备份文件（`*.u8co-backup`，总内容上限 1 MiB）以口令（至少 10 字符，丢失无法还原）加密保护，包含密钥、私钥与全部配置，不含日志、统计库、事件状态库、兼容基线与程序文件。

| 系统 | 命令 | 备份范围 |
| --- | --- | --- |
| Windows | `backup-config.ps1 -Out <文件> -PasswordFile <文件>` / `restore-config.ps1 -In <文件> -PasswordFile <文件>`（标准输入写 `-PasswordFile:-`） | 桥配置与密钥、API `config\` / `keys\` 及防火墙来源名单、事件服务 `config\` |
| Linux | `u8co-api backup --dir <目录> --out <文件> --password-file <文件或->` / `u8co-api restore --dir <目录> --in <文件> --password-file <文件或->`（或 `u8co backup` / `restore`） | `.env`、`compose.yml`、`compose.override.yml`、`secrets/`、`keys/`、`config/`、`events/` |

- 先查后还：`-Inspect` / `--inspect` 列出备份信息与机器差异，不修改系统。跨系统或不同部署方式不可互相还原。
- 还原前自动将现有配置以同一口令备份至 `backup/`；还原后删除备份外多余配置，保留统计库与日志等运行数据。
- 机器相关设置（桥 `u8Server`/`u8Home`/`listenPrefix`、API `U8CO_BRIDGE_URL`/监听地址端口、Windows 事件服务地址）缺省按备份还原，传 `-KeepMachineSettings` / `--keep-machine-settings` 保留本机值。
- 权限放宽保护：还原后限制宽于当前配置（新增账套/密钥、只读变可写、停用 HTTPS、策略或防火墙放宽、`compose.yml` 变更等）时，须附加 `-ConfirmWidening` / `--confirm-widening` 确认。
- Windows 要求同版本或更高版本，支持 `-Part Bridge|Api|Events`（第二套安装须传 `-EventsRoot`）；还原后自动校验并重启服务，任一步失败回滚；密钥与本机桥不一致时在 `warnings` 提示 `rotate-secret.ps1`。事件状态库不备份，见[状态库丢失](events.md#状态库丢失)。
- Linux 仅接受 `setup` 管理的标准目录结构（配置文件须位于 `secrets/`、`keys/`、`config/`、`events/`，无符号链接；目录已有配置但 `.env` 缺失时拒绝）；还原后保留现镜像版本并执行 `setup --check`，之后须 `docker compose up -d --force-recreate`。私密文件按最小权限写回。

## 5. Python 客户端

无缺省桥地址，配置按以下优先级读取（`co/client/u8co_settings.py`）：

| 设置 | 来源（优先级从高到低） |
| --- | --- |
| 桥地址 | `--base-url` → `U8CO_BASE_URL` → 客户端配置文件 `base_url` |
| 连接密钥 | `U8CO_SECRET` → `U8CO_SECRET_FILE` → 客户端配置文件 `secret_file`（不接受命令行参数） |
| 口令 | 仅终端交互输入，无 `--password` |

客户端配置文件缺省 `~/.config/u8co/client.json`，由 `U8CO_CLIENT_CONFIG` 覆盖（例：`{"base_url": "http://192.0.2.10:18089/u8co", "secret_file": "~/.config/u8co/bridge-secret.hex"}`）。密钥文件权限须为 `0600` 或 `0400`，内容为 64 位小写十六进制。

调 API 服务的命令（`stats usage`、`stats candidates`、`perm-check`）使用以下设置（令牌须具备 `stats: true` 或 `perm_evaluate: true`）：

| 设置 | 来源（优先级从高到低） |
| --- | --- |
| API 地址 | `--api-url` → `U8CO_API_URL`（非本机回环须为 `https`） |
| 访问令牌 | `--token-file` → `U8CO_API_TOKEN_FILE`（权限同密钥文件）→ `U8CO_API_TOKEN`（不接受命令行参数） |

## 6. 本地 MCP 服务

配置文件缺省 `~/.config/u8co/mcp.json`（环境变量 `U8CO_MCP_CONFIG` 覆盖），缺省身份口令亦可由 `U8CO_MCP_PASSWORD` 提供。MCP 读 API 的 `reports/uap/run` 时限取 `timeout_s` 与 180 秒中的较大者；API 读桥该路由取 `U8CO_BRIDGE_TIMEOUT` 与 150 秒中的较大者；`timeout_s` 须大于桥的 75 秒。完整键说明、多身份、经营管理与 HTTP 托管配置见[MCP 服务](mcp.md#config-ref)。

## 7. 事件服务

事件推送服务（`events/`）由 JSON 文件配置，支持 `redis`、`http`（[HTTP 推送](events.md#7-http-推送)）与 `stdout` 发布目标。Linux 与容器：仅 `U8CO_EVENTS_CONFIG`、`U8CO_EVENTS_STATE`、`U8CO_EVENTS_SECRET_FILE`、`U8CO_EVENTS_REDIS_PASSWORD_FILE` 覆盖路径。Windows 服务：以 `config.json` 为准，系统环境中的 `U8CO_*` 不生效。各配置项与路径说明见[单据事件](events.md#5-配置)。

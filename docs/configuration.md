# 配置参考

所有站点相关的值都来自配置，代码里没有内置的服务器地址、账套或来源 IP。缺省值偏安全：白名单为空即拒绝全部，没有缺省的桥地址，密钥和口令只从文件或环境变量读取，不接受命令行参数。

本文是配置项的唯一权威说明：桥的 `config.json`（第 1 节）、API 服务的环境变量与站点文件（第 2 节）、写入控制与账套开放（第 3 节）、Python 客户端（第 4 节）、本地 MCP 服务（第 5 节）。各写入的风险分级见 [已知限制](limitations.md)「写入分级」。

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
| `<root>\compat\latest.json`、`baseline.json` | 兼容性自检的当前清单和已接受的基线（见下文「兼容性自检」） |
| `<root>\unhandled.log` | 未处理异常和程序集解析诊断 |
| `<root>\startup-error.txt` | 启动失败的原因 |

`<root>` 缺省为 `%ProgramData%\U8Co\u8co`，由服务的命令行参数 `--root` 指定（安装脚本的 `-Root`）。要求：

- 带盘符的绝对路径，至少在盘符下两级，不含引号。
- `<root>` 的 ACL 只给 SYSTEM 和 Administrators。
- `<root>` 的每一级上级都不能是重解析点，所有者必须是 SYSTEM、Administrators 或 TrustedInstaller，且除这三者和 CREATOR OWNER 外没有账户能删除、改名、改权限或改所有者（允许新建）。不满足时安装脚本停止、服务拒绝启动（处理方法见 [快速开始](getting-started.md)）。
- `secret.hex`、`sql.json` 被授予其他 SID 读取时，服务拒绝启动。

### config.json

只在服务启动时读取，修改后须重启服务（`writePolicyFile` 指向的策略文件除外，见第 3 节）。未知键、类型不对或超出范围的值都会导致启动失败。完整示例在 `co/bridge/config.example.json`。

因为旧版桥把未知键当作启动失败，使用新版本引入的键时：**先升级桥二进制，再写入该键；回滚到旧桥前先删除该键**（值为空对象 `{}` 也算未知键）。新版桥读不含这些键的旧配置时按缺省处理。

**站点与白名单**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `listenPrefix` | 是 | 安装脚本写 `http://+:18089/u8co/` | HttpListener 前缀，形如 `http://<主机>:<端口>/u8co/`。只支持 `http`；主机可以是 `+`、`*`、主机名、IPv4 或 `[IPv6]`；端口必须写明（1 到 65535）；路径固定为 `/u8co/` |
| `u8Server` | 是 | 无 | 传给 U8 登录的应用服务器：U8 中登记的服务器计算机名或 IP。1 到 255 个字符，不含空白、控制字符、引号和 `;<>&\|` |
| `allowedAccounts` | 否 | `[]` | 允许登录的账套号（三位数字）。为空时拒绝所有账套，请求在登录 U8 之前返回 403 `account_not_allowed` |
| `allowedClients` | 否 | `[]` | 允许调用的来源 IP，逐字比较，只写单个地址的规范写法，不支持网段和主机名。为空时拒绝所有来源 |
| `auditLog` | 否 | `<root>\logs` | 审计目录，必须位于 `<root>` 之下。安装脚本不写这个键 |
| `auditLogRetentionDays` | 否 | 30 | 审计日志保留天数，0 到 3650。0 表示不清理。服务启动时生效：启动 60 秒后清理一次，之后每 6 小时清理一次。只处理 `auditLog` 目录顶层、文件名符合 `u8co-yyyyMMdd.log` 或 `u8co-yyyyMMdd.log.gz` 的普通文件（不区分大小写），今天及以后日期的文件不删。审计目录或其上级是重解析点时不清理。`--check-config` 打印该键 |
| `auditLogCompressAfterDays` | 否 | 0 | 审计日志压缩天数，0 到 3650。0 表示不压缩。把 `auditLog` 目录顶层、文件名符合 `u8co-yyyyMMdd.log` 且早于 N 天的普通文件压成同名 `.log.gz`（gzip，解压后校验长度和 SHA-256 一致才替换）。同一天已有 `.log.gz` 且内容不同时两份都保留并记 `audit_log_compress_conflict`。与保留同一轮清理：启动 60 秒后一次，之后每 6 小时一次，先压缩再按 `auditLogRetentionDays` 删除。今天及以后日期的文件不压。审计目录或其上级是重解析点时不处理。`--check-config` 打印该键。旧版桥不清理 `.log.gz`，回滚后需手工处理 |
| `u8Home` | 否 | `C:\U8SOFT` | U8 安装目录（缺省是 U8 安装程序的缺省目录，按实际安装目录填写）。桥只从这里读取 .NET 程序集和 EAI 字段对照表（`EAI\XML\RsXml`），从不写入。必须是带盘符的绝对路径，不能是盘符根，不能与 `<root>` 相同或互相包含 |

**写入分级、只读与权限评估**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `enableReplicatedWrites` | 否 | `false` | 第二级写入（复现 U8 界面 SQL 的写入，清单见 [已知限制](limitations.md)「写入分级」）的总开关，只能写 `true` / `false`。为 `false` 时第二级写入（含预演）一律返回 403 `feature_disabled`，即使账套在 `testAccounts` 里；一般在登录 U8 之前返回，`arap/voucher/delete` 取消处理凭证时在登录后、写入前返回（见第 3 节「第二级写入」）。为 `true` 时仍只对 `testAccounts` 里的账套开放。健康检查的 `replicated_writes`、`meta` 的 `features.replicated_writes` 报告该值；`--check-config` 打印该值 |
| `allowMixedReturnInvoices` | 否 | `false` | 是否允许蓝字销售发票（`source_type=dispatch` 或省略）并入已开票退货单行，以及红字销售发票（`source_type=sale_return`）使用多来源 `sources`，只能写 `true` / `false`。为 `false` 时与旧行为完全一致：退货单走发货单路径返回 400 `bad_request`「仅支持蓝字发货单」、蓝字路径负数量在解析阶段返回 400 `bad_request`、多来源 `sale_return` 返回 400 `bad_request`「sources 只用于参照发货单生成销售发票」（纯蓝字发票与单来源红字发票不受影响）。需配合 API 环境变量 `U8CO_ALLOW_MIXED_RETURN_INVOICES=1` 一起开启。`meta` 的 `features.sale_invoice_mixed_return` 和 `features.sale_invoice_red_sources` 报告该值；`--check-config` 打印该值。见 [销售发票](ref/sales/sale-invoice.md#generate) |
| `testAccounts` | 否 | `[]` | 测试账套（三位数字）。`enableReplicatedWrites` 为 `true` 时，第二级写入只对这些账套开放，其他账套返回 403 `test_account_only`（判定时机同上）。只放测试账套，**不要放正式账套**。名单中的账套还须在 `allowedAccounts` 里，否则 `--check-config` 和启动时给出警告；名单不为空而 `enableReplicatedWrites` 不是 `true` 时同样警告（第二级写入仍全部关闭）。`--check-config` 打印该键 |
| `readOnlyAccounts` | 否 | `[]` | 只读账套（三位数字）。名单中的账套拒绝一切写入（含预演和带幂等键的重发），在解密口令、登录 U8 之前返回 403 `account_read_only`；只读例外 `readOnlyExceptions` 可放行指定的几种写入。写入策略、`testAccounts` 都不能解除。健康检查、`meta` 列出 `read_only_accounts`；`--check-config` 打印该键。详见第 3 节「只读账套」 |
| `readOnlyExceptions` | 否 | `[]` | 只读账套的例外写入，数组，每项 `{accounts, operators 或 callers, type, op}`，另有 `voucher`（`type=vouchers`、`workflow`、`arap`）或 `archives`（`archives/create`、`archives/delete`）。与 API 的 `U8CO_READONLY_EXCEPTIONS` 使用同一份内容；账套必须同时在 `readOnlyAccounts` 里。形状、可开放的组合、命中条件和启动校验见第 3 节「只读例外」。健康检查和 `meta` 列出 `read_only_exceptions`（不含口令，按调用系统的项列 `callers`）；`--check-config` 打印该键。修改后须重启桥 |
| `permEvaluateOperators` | 否 | `[]` | 允许调用 `perm/evaluate`（查询其他操作员的有效权限）的 U8 操作员编码，每项 1 到 20 个字符，不含空白、单引号、分号，不区分大小写。为空时一个都不放行，账套主管也不例外；名单外的调用操作员在登录 U8 之前返回 403 `no_permission`。`perm/snapshot`（查询本人权限）不受影响。建议只配置专门的系统后台身份，不需要时留空。`--check-config` 打印该键。见 [权限快照与评估](ref/system/perm.md) |
| `taxInvoiceNoFields` | 否 | `{}` | 各账套把数电 / 金税发票号存在销售发票（`sale_invoice`）表头的哪一列，由部署方配置。对象，键是三位账套号（必须同时在 `allowedAccounts` 里），值是 `SaleBillVouch` 表头文本列名，只认 `cDefine1`–`3`、`cDefine8`–`14`、`cTaxBillCode`（大小写不敏感，写入时用规范大小写）。未配置或该账套没有键时，`vouchers/search` 的 `code_like` 仍只匹配 U8 单号，列表 / 搜索行的 `tax_invoice_no` 为 `null`。列名不在白名单、账套不在 `allowedAccounts`、键不是三位数字或值不是字符串时服务不启动。`--check-config` 打印该键。见下文「销售发票数电号列」 |
| `parity` | 否 | `{}`（全部 `enforce`） | 销售单据写后一致性校验的按账套逃生阀。对象，键是三位账套号（须在 `allowedAccounts` 里）或 `"*"`（全局缺省），值是 `{"mode": "enforce" \| "warn" \| "off", "skipRules": ["P01", …]}`（两键均可省，缺省 `enforce`、空数组）。`enforce` 在提交前不符即回滚并返回 409 `parity_violation`；`warn` 照常保存并在响应的 `parity_warnings` 里返回违规列表（不写入字符串数组 `warnings`）；`off` 跳过写后校验。只读路由 `vouchers/parity` 不受此开关影响。未知键、无效模式、未知规则号或账套不在白名单时服务不启动。`--check-config` 打印该键。见下文「写后一致性校验」 |
| `parityProfile` | 否 | `{}`（关闭） | 单据画像目录，按账套配置。对象，键是三位账套号（须在 `allowedAccounts` 里），值是位于 `<root>` 之下的目录路径（相对路径按 `<root>` 解析），目录内放置 `meta/parity_profile` 生成的 `dispatch_from_order.json`、`invoice_from_dispatch.json`。启用后，参照生单跳过画像标为 `own`（手工几乎从不照搬）的非保护列，并在写后和 `vouchers/parity` 中把违背画像或视图新增列记为告警（绝不回滚或 409）。目录不存在、目录无画像文件或 JSON 格式无效时服务启动失败。`--check-config` 打印该键。见下文「单据画像」 |
| `writePolicyFile` | 否 | 无 | 写入策略文件的路径，相对路径按 `<root>` 解析，必须位于 `<root>` 之下。不配置时不启用写入策略；配置后必须指向一份有效策略，文件不存在或无效时所有写入（含预演）返回 503 `write_policy_unavailable`，读路由不受影响。策略文件改动不必重启（按内容哈希每 `reloadSeconds` 秒重读），增加或修改这个键须重启。格式见第 3 节「写入策略」。健康检查多出 `write_policy`；`--check-config` 打印路径和状态，并在 `license.maxConcurrentLogins` 小于 2、或开启 `loginReuse` 而该值不大于 `staWorkers` 时警告 |

**线程、队列与超时**

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `staWorkers` | 否 | 4 | 写线程数，1 到 8 |
| `readWorkers` | 否 | 4 | 读线程数，1 到 16 |
| `queueCap` | 否 | 32 | 写队列、读队列各自的上限，1 到 256 |
| `authCacheSeconds` | 否 | 600 | 登录缓存有效秒数，0 到 3600，0 关闭 |
| `permCacheSeconds` | 否 | 60 | 权限快照缓存有效秒数，0 到 3600，改后需重启桥。0 不缓存：每个读请求都重新读取操作员权限，用于测试中改了 U8 权限、须立即生效的场合。当前值见健康检查 `perm_cache_s` 和 `--check-config` |
| `iaCommandSeconds` | 否 | 900 | 长时操作的请求级时间预算（秒），300 到 7200，从任务开始执行时起算。适用于 `ia/post`、`ia/period_end`，以及 `periods/close` 中有数据月份的存货核算结账、取消结账。说明见下文「长时操作」 |
| `maxLines` | 否 | 500 | 单据解析行数上限，1 到 2000，是行上限的唯一真源（注意区分写入策略里的 `defaults.maxLines`：前者是桥解析硬上限，后者是按账套 / 规则收紧的策略上限）。全部常规单据族（销售、采购、库存、关闭、应收应付、BOM、质量、生产订单参照生单及预演明细，以及 `arap/voucher` 的 `income_accounts` / `line_digests`）均统一跟随 `maxLines`；仅少数受 U8 自身限制的类型保留固定上限：采购手工结算 400（U8 选项 `PU.iSettleLoadRowCount`）、生产订单新增与修改 50、产成品入库参照产品检验单合并检验 20、检验单参照报检单 1、总账手工凭证分录 2–200（应收应付制单与处理制单经 `U8PzInsert` 实测上限提高至 1000），多来源销售发票 `sources` 来源张数 1–200（合计行数随 `maxLines`）。`meta` 按各类型实际生效上限上报。超过 200 行的单据写入保持 75 秒 HTTP 等待不变（始终小于 API 最低 80 秒超时）、仅按 `(lines - 200) × 30 ms` 提高起跑余量（上限 70 秒，保留 5 秒排队预算），并在组合写入 `/transactions` 中以 400 `not_composable`「超过 200 行的单据不能参与组合写入」拒绝。API 的 `U8CO_MAX_LINES` 与桥 `maxLines` 不一致时，API 启动时记一条警告；客户端不做通用行数上限拦截，交给桥判定。当前值经 `meta` 的 `features.max_lines` 公开，`--check-config` 打印该值 |
| `composeMaxSteps` | 否 | 10 | 组合写入（`transactions`）单次请求允许的最多步骤数，1 到 20；超出返回 400。当前值经 `meta` 的 `features.compose.max_steps` 公开，`--check-config` 打印该值 |
| `composeMaxMs` | 否 | 20000 | 组合写入（`transactions`）步骤间检查的总耗时上限（毫秒），1000 到 30000（不大于写任务剩余启动预算 30 秒）；步骤间超出即回滚并返回 503 `compose_time_cap`。当前值经 `meta` 的 `features.compose.max_ms` 公开，`--check-config` 打印该值 |
| `composeSelfBlockMs` | 否 | 3000 | 组合写入自阻塞看门狗的等待阈值（毫秒），1000 到 20000。桥 SQL 登录需具备 `VIEW SERVER STATE`（事务哨兵与会话查询）及 `ALTER ANY CONNECTION`（中止阻塞会话）。后台独立长连接 SQL 会话约每秒检查：仅当当前步骤单调耗时超过该阈值、组合自身 SQL 会话无运行中请求且已空闲超过该阈值（正在执行 SQL 的健康慢步骤绝不中止），且本机本桥进程（`host_process_id` 与 `host_name` 均匹配，排除 `u8co-*` 内部连接）有会话被本组合 SPID 阻塞超过该阈值，并在 `KILL` 前复核 `login_time`、空闲状态与目标阻塞关系后才动作（每轮至多中止一个会话）——无其他桥读写或后台 SQL 任务并发运行时中止该被阻塞会话，有其他任务运行时只中止组合自身会话（由 SQL Server 回滚，绝不碰其他请求或别机 U8 客户端会话），两种处置在事务未失守时均返回 409 `compose_self_block`（`rolled_back: true`）。无法启动、缺权限、首次查询失败或后续连续查询失败时记一条 `compose_self_block_unavailable` 审计事件后停用（权限检查与首次探活查询在组合启动时即于后台线程执行，不占 STA），后续单次偶发查询失败重连重试；`KILL` 失败时记 `compose_self_block_kill_failed` 后继续。当前值经 `meta` 的 `features.compose.self_block_ms` 公开，`--check-config` 打印该值 |
| `u8AppServiceUrl` | 否 | `http://localhost:11525/u8api/fag/` | 本机 U8 应用服务（Windows 服务 U8FAGHttpPool，U8 新界面总账的 Web API）的地址。用到它的有：汇兑损益结转（`gl/transfer/fx`）和期间损益结转（`gl/transfer/pnl`）保存凭证，总账凭证新增、修改、复制（`glSaveViaService`），总账凭证状态操作（`glStateViaService`），`periods/close` 的总账步骤（`glCloseViaService`）。只许 `http://localhost` 或 `http://127.0.0.1`（含端口和路径，末尾的 `/` 可省），其他地址服务不启动。端口是 U8FAGHttpPool 配置里的 `HttpListenPort` |
| `u8AppServiceSeconds` | 否 | 60 | 单次调用本机 U8 应用服务的超时（秒），10 到 60，连接、发送、接收共用这一个时限；实际还按本请求剩余的 HTTP 等待（75 秒，`periods/close` 的 `through` 见下文「长时操作」）减去 10 秒回读预留收紧，至少 5 秒。超时后桥回读定性：结转按外部业务号查到完整凭证、状态操作和结账 / 取消结账回读到目标状态才算成功，否则 504 `outcome_unknown`；月末结账检查超时返回 502 `u8_service_error`（未结账） |
| `glStateViaService` | 否 | `true` | 总账凭证的作废、取消作废、审核、取消审核、出纳签字、取消签字、删除（`gl/vouchers/void` 等）是否经本机 U8 应用服务执行，只能写 `true` / `false`，写成其他值服务不启动。`true`：桥做完自己的检查后调用 U8FAGHttpPool 的 `voucher/CancelVoucher`、`RestoreVoucher`、`VoucherAudit`、`CancelVoucherAudit`、`CashierSign`、`CancelCashierSign`、`DeleteVoucher`（地址和超时同 `u8AppServiceUrl`、`u8AppServiceSeconds`），U8 自己写库并提交。`false`：退回桥自己按 U8 界面 SQL 写入的旧做法，供 U8 应用服务异常时运维回退，改后重启桥生效，不需要重新部署。两种做法的门槛和响应相同，预演（`dry_run`）不论开关都走旧做法、事务里写完回滚，差异见 [U8 说明](u8-notes.md)第 10 节 |
| `glSaveViaService` | 否 | `true` | 总账凭证的新增、修改、复制（`gl/vouchers/create`、`update`、`copy`）是否经本机 U8 应用服务保存，只能写 `true` / `false`，写成其他值服务不启动。`true`：桥做完自己的检查后调用 U8FAGHttpPool 的 `voucher/SaveVoucher`（地址和超时同 `u8AppServiceUrl`、`u8AppServiceSeconds`，实际超时按本请求剩余等待减 10 秒收紧），U8 自己写库、补现金流量的凭证类别、生成凭证线索号并提交。`false`：退回 EAI 凭证导入 `U8PzInsert` 加桥补写现金流量凭证类别的旧做法，供 U8 应用服务异常时运维回退，改后重启桥生效，不需要重新部署。两种做法的门槛和响应相同，预演（`dry_run`）都在保存之前停下（`stopped_before` 分别是 `U8FAGHttpPool voucher/SaveVoucher` 和 `U8PzInsert.Transact`），差异见 [U8 说明](u8-notes.md)第 10 节。红字冲销、自定义转账不受此开关影响 |
| `glCloseViaService` | 否 | `true` | 总账月末结账、取消结账（`periods/close` 的总账步骤）是否经本机 U8 应用服务执行，只能写 `true` / `false`，写成其他值服务不启动。`true`：桥做完自己的检查后调用 U8FAGHttpPool 的 `balance/MonthCheck`（只在结账时，只按结账条件 `GLMonthCheck` 放行）和 `balance/MonthSettle`（地址和超时同 `u8AppServiceUrl`、`u8AppServiceSeconds`，实际超时按本请求剩余等待减 10 秒收紧），U8 自己写库并提交，不在桥的事务里。`false`：退回只改 `GL_mend.bflag`（不做 U8 的对账检查，不改 `bflag_GLGZ`）、与其他模块同一事务的旧做法，供 U8 应用服务异常或月末结账检查超过超时时运维回退，改后重启桥生效，不需要重新部署。预演不论开关都走旧做法。见 [结账与取消结账](ref/period/close.md#gl-step) |
| `serializeWrites` | 否 | `true` | 写闸门。经 U8 组件的写入（单据新增、修改、删除、审核、关闭、生单、锁定，审批流操作，总账凭证写入，档案写入）在单据锁之外再持闸门键：`true` 为全局键 `u8:write`，同一时刻只执行一笔写入；`"account"` 为按账套的键 `u8:write:<账套>`，同一账套一次一笔、不同账套并行（限制见第 3 节「按账套串行写入」）；`false` 只按单据锁排程。读路由不受影响。开启后写入在桥上排队，超过 75 秒排队期限按原样返回。只能写 `true`、`false` 或 `"account"`；`--check-config` 打印该值。见 [架构](architecture.md)「写闸门」 |
| `templateCache` | 否 | `true` | 空白模板缓存开关，只能写 `true` / `false`。见下文「空白模板缓存」 |
| `mobilePush` | 否 | `false` | 经本服务审批时是否推送 U8 移动审批（友空间），只能写 `true` / `false`。见下文「移动审批推送」 |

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
| `licenseRetries` | 否 | 2 | U8 回「加密点数已饱和」或登录状态不是 0 时的登录重试次数，0 到 5，0 不重试。等待表固定为 3 秒、8 秒，写 3 到 5 也只重试 2 次。连同各次登录本身总共不超过 20 秒（下一次等待加上次登录用时会超出时不再重试）。任何一次见过饱和、最后一次仍是这两种暂时性失败时，返回 503 `u8_license_full` |
| `licenseSampleMinutes` | 否 | 5 | 许可采样间隔（分钟），0 到 60，0 关闭采样。采样不为此登录 U8 |
| `licenseLimits` | 否 | 无 | 读不到 U8 许可总数时的备用总数。对象，键是两位大写字母的子系统号，值 1 到 9999，如 `{"SA":99,"PU":99}` |
| `licenseWarnFree` | 否 | 1 | 某子系统登记的工作站数 ≥ 总数减此数时视为「接近用满」（`near`），0 到 50 |
| `licenseServer` | 否 | 空 | 加密服务器（许可服务器）的计算机名或 IP，只含字母、数字和 `.` `-` `:`，不超过 80 个字符。留空时读取 `<u8Home>\AppServer\UFSoft.U8.Framework.Login.BO.config` 中 `U8.AA.AppServerConfig.RightServerName` 的值（即 U8 自身使用的地址），一般不必配置 |
| `licenseLeases` | 否 | 编译含读取实现时 `true`，否则 `false` | 是否经 U8 自带的本机许可客户端库读取加密服务器的点数使用情况。`false` 时桥从不调用该库，许可采样只用 `UA_TaskLog` 统计（`license_source` 为 `tasklog`）；该库出现卡住、访问冲突等异常时用它关闭。只能写 `true` / `false`。此版本不含点数租约读取时只用 `UA_TaskLog`：写 `true` 也一样，`--check-config` 显示「此版本不含点数租约读取」，许可总数只取 `licenseLimits` |
| `cleanOrphanTasks` | 否 | `false` | 审批流操作后清理 U8 质量管理终审在本机留下的孤儿任务行，只能写 `true` / `false`。见下文「审批流孤儿任务」 |

最小示例（地址用文档保留段；`999` 是 U8 的演示账套号，换成你的测试账套）：

```json
{
  "listenPrefix": "http://+:18089/u8co/",
  "u8Server": "198.51.100.10",
  "allowedAccounts": ["999"],
  "allowedClients": ["192.0.2.20"]
}
```

白名单为空或 `u8Home` 不存在时服务仍能启动，但 `--check-config` 和启动时给出警告。

**销售发票数电号列（`taxInvoiceNoFields`）。** 数电 / 金税发票号存在哪一列因账套而异，由部署方在这份映射里配置，不是 U8 固定列。`vouchers/search` 在 `type` 为 `sale_invoice` 且该账套有配置时，`code_like` 同时匹配 U8 单号（`cSBVCode`）和配置列（同一模式两个参数）；操作员被拒绝查看该列时只匹配 U8 单号，行上 `tax_invoice_no` 为 `null`。其他单据类型不变。

示例（账套号是占位）：

```json
{
  "allowedAccounts": ["801", "802"],
  "taxInvoiceNoFields": { "801": "cDefine14", "802": "cTaxBillCode" }
}
```

**写后一致性校验（`parity`）。** 桥在保存销售订单、发货单、退货单、销售发票后、提交事务前，按账套当前 U8 设置（收付款协议、银行档案、销售选项等）和来源单据执行一致性校验。缺省为 `enforce`：命中规则时回滚事务并返回 409 `parity_violation`（`detail.violations` 列出每条违规项）；`warn` 照常保存并把违规项返回在响应的 `parity_warnings`（对象数组，独立于字符串数组 `warnings`）；预演（`dry_run`）同样执行。某个账套需要临时放宽时，在 `parity` 中配置 `mode` 或 `skipRules`（可选规则号 `P01`–`P05`、`P07`），修改后重启桥生效。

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

**单据画像（`parityProfile`）。** 按账套指向存放 `<route>.json`（由 `meta/parity_profile` 或客户端 `parity-profile build` 生成）的目录。启动时严格校验每个目录和 JSON 文件（每列的分类必须与 `counts` 按下面的规则算出的一致，否则拒绝启动）；不配置则功能关闭。每列分四类：`copy`（非双空样本 ≥ 30 且 `SAME ≥ 99%`，手工照搬）、`own`（`SAME ≤ 1%`，手工几乎从不照搬）、`mixed`（其余，照搬与不照搬都有）、`unknown`（样本 < 30）。启用后：参照生单（发货单 ← 订单、蓝字销售发票 ← 发货单）的 `CopyInto` 只跳过 `own` 列；`mixed` 列照旧照搬、不告警。受保护的列永不跳过：一致性规则 P01–P07 和 `SaleCredit` / `SaleBank` / `SaleOutLink` / `SaleTaxFlag` 读写的列、表头的键与标识列、`Scale` / `BodyCheck` 依赖的数量金额列、自定义项族（`cdefine*`、`cbdefine*`、`chdefine*`）。画像文件的 `skipped` 列出生效后会停止照搬的列，`parity-profile diff` 会显示它和与旧画像的差别，确认画像的人据此核对。写后和 `vouchers/parity` 核对画像并输出 `profile_copy`（`copy` 列与来源不同）、`profile_own`（非保护的 `own` 列与来源相同）、`profile_new_column` 告警，画像检查出错时只输出 `profile_error`；写响应进 `parity_warnings`，`vouchers/parity` 进 `items[].warnings`，绝不阻断写入也不影响一致性规则（P0x）的结果。写入的画像检查在提交之后执行，不占用写事务；预演不做画像检查（预演会回滚，事务内不跑额外查询）。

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

**长时操作。** `iaCommandSeconds` 控制存货核算脚本：每个脚本的命令超时取「本值」与「预算剩余减 120 秒回滚预留」中的较小者，剩余不足 30 秒时不再开始新的脚本（409，已回滚）；超时返回 503 `ia_timeout`（已回滚，可重试）。这几类请求（`periods/close` 为 `module` 是 `ia` 或 `through` 为 `true` 时）桥的 HTTP 等待为本值加 60 秒（缺省 960 秒），排队容忍度仍是 45 秒；卡死检测平时为 3 分钟，脚本执行期间放宽到脚本超时的两倍再加 120 秒，脚本结束后（提交、回读或回滚）按已执行脚本总时长加 120 秒（至少 3 分钟）。回滚超过 HTTP 等待时调用方收到 504 `outcome_unknown`，实际没有写入。调用方对这几条路由的超时必须大于该等待：API 用 `U8CO_BRIDGE_LONG_TIMEOUT`（缺省 1000 秒），Python 客户端用 `U8CoClient` 的 `long_timeout`（缺省 1000 秒），MCP 用 `long_timeout_s`；调大本值时一并调整。

**空白模板缓存（`templateCache`）。** 新建采购订单、调拨单、采购入库、材料出库、产成品入库时，桥把 `where 1=2` 取得的纯 schema 空白 DOM 缓存在内存中，每次使用前核对表结构指纹和 ADO/MSXML 组件指纹，最长 30 分钟，重启即清空。U8 打补丁、改视图后不必手动清缓存；需要完全排除缓存影响时写 `"templateCache": false` 并重启服务。见 [架构](architecture.md)「空白模板缓存」。

**移动审批推送（`mobilePush`）。** 缺省 `false`：桥不加载审批引擎的 `YonYou.U8.MA.*` 程序集，经本服务审批的单据不会出现在 U8 移动审批中。写 `true` 并重启服务后，桥从 `<u8Home>\U8AuditWebSite\bin` 和 `<u8Home>\U8AuditWebSite\bin\Query` 加载这些程序集，审批引擎照常推送；此时 `u8Home` 下没有 `U8AuditWebSite\bin` 会在 `--check-config` 和启动时给出警告。`meta` 的 `features.mobile_push` 报告实际生效值。见 [架构](architecture.md)「程序集解析和崩溃防护」。

**登录复用（`loginReuse`、`loginReuseOffHours`）。**

- 开启后，每个写线程（读线程不保留）把用过的 U8 登录对象留在本线程，同一账套、年度、操作员、口令、子系统、登录日期的下一笔请求直接复用，不再新建 `clsLogin`、不再登录。
- 每个写线程最多保留 16 个；闲置 60 秒作废（线程空闲时也按时关闭）；从真正登录起最长使用 600 秒，到期重新登录（口令修改、操作员停用最迟此时生效）。复用前确认登录状态仍为 0、操作员姓名可读，否则关闭重登。
- 请求出现任何错误、请求连接上仍有未结束的事务时，本次登录不保留；登录子系统为质量管理（QM）、应收（AR）、应付（AP）的请求一律不复用，用完即关。
- 许可影响：保留的登录在作废前一直占用本机该子系统的 1 个许可点数，`UA_TaskLog` 中的登记行也一直存在；许可紧张时人工用户可能因此无法登录。
- 同一操作员不能在同一台机器上同时保持两个登录（第二个回「登录状态不是 0」），因此不论是否开启复用，桥都把需要登录的请求按操作员固定在一个写线程上：同一操作员的请求逐笔执行，复用的登录只留在这个线程上。排队期限、错误码和代价见 [架构](architecture.md)「按操作员固定写线程」。U8 客户端或另一台机器上的程序以同一操作员登录时仍会冲突。
- 每个操作员在本机只留一个复用登录：该写线程要为同一操作员换账套、子系统或登录日期登录时，先关掉旧的闲置登录（计入 `logins_closed`）。同一操作员在几个账套之间交替请求时每次都要重新登录，复用主要对同一账套的连续请求有效。
- 用途是减少登录次数、缩短每笔请求的登录耗时。先在测试账套上对比核对，再在其他账套开启。
- 健康检查多出 `login_reuse`、`login_reuse_active`（此刻是否真的在复用）、`logins_opened`、`logins_reused`、`logins_closed`、`pinning`、`worker_queued`。
- `loginReuseOffHours` 设置停用时段：`loginReuse` 开启时，时段内不复用登录，每笔请求照旧新建登录、用完即关；时段外照常复用。`days` 是 ISO 星期（1 为星期一，7 为星期日），写成 `1-5`、`1,3,5` 或 `1-3,6`；`start`、`end` 为 `HH:MM`，含 `start`、不含 `end`，`end` 必须晚于 `start`（不支持跨午夜）；按桥所在机器的本地时间计算。进入时段时，写线程已保留的登录在该线程下一次取用或空闲清理（约 0.5 秒）时全部关闭，最迟到原有效期。每次取用、放回都按当时时间判断，不必重启。缺少或写 `null` 表示不设时段；`loginReuse` 为 `false` 时该键不起作用。写错（不是对象、未知字段、星期或时刻不合法、`end` 不晚于 `start`）时服务不启动。`--check-config` 打印如「开（工作时间 周一至周六 08:00–20:00 关闭）」的取值。
- 见 [架构](architecture.md)「登录复用」。

**登录状态不是 0 自愈（`wedgedLoginRecycle`、`wedgedLoginRestart`）。**

- 现象：许可点数饱和过一阵之后，桥里某个操作员的每次登录都回 422 `login_failed`「登录状态不是 0」，而桥并没有这个操作员的登录；重启桥服务即恢复。成因推测和实现见 [架构](architecture.md)「登录状态不是 0 自愈」。
- 判定：写线程上一次登录（`licenseRetries` 重试用完之后）最终回「登录状态不是 0」，且此刻桥没有这个操作员的任何登录（正在使用的和复用缓存里的都算）、也没有它的另一个正在进行的登录时，记一次「卡住」。桥自己持有该操作员登录时的冲突不算。同一操作员相邻两次相隔不超过 10 分钟才连续计数；该操作员任何一次登录成功即清零。
- 第一步：连续 `wedgedLoginRecycle` 次（缺省 2）后，换掉该操作员固定的写线程：在该线程上关掉它缓存的全部登录、释放本套间里已无引用的 COM 对象，在同一序号上起一条新的 STA 线程，旧线程退出。排给这个线程的任务由新线程接着执行，排队期限不变；触发这一步的请求照常返回 422 `login_failed`（可重试）。新线程等旧线程退出（最多 5 秒）后，先用这次请求的参数登录一次（成功即关），结果写审计事件 `login_probe`，并照样计入判定；恢复在审计里表现为 `worker_recycled` 之后 `login_probe` 的 `action` 为 `ok`。
- 第二步：换线程后 30 分钟内该操作员又判为卡住（新线程的那次登录或之后的请求），且第二步开着时，桥请求重启进程：健康检查立即变为 503，不再接新任务、排队中的返回 503 `stopping`，等其他线程手上的任务做完（最多 75 秒）后退出，由服务的失败动作拉起（与看门狗相同）。SCM 的失败计数只在距上一次失败满重置周期（`dwResetPeriod`）都没有再失败时才清零，第 N 次失败用第 N 条动作（超出条数用最后一条），桥自己导致的每一次进程结束（自愈重启、看门狗卡死、终止进程的未处理异常）都算。桥把这些结束的时刻记在 `<root>\bridge-failfast.log`（以服务运行时才记，跨进程有效），从现在往前找相邻间隔都小于重置周期的那串记录作为 SCM 此刻计数的估计；只有「这串的长度 + 本次 ≤ 开头连续「重启」的条数 K − 1」时才重启，始终留一次重启给真正的卡死。服务的失败动作若全部为「重启」（至少一条），SCM 重复最后一条、失败多少次都会拉起，这时不按这串的长度封顶，只受下面的 30 分钟间隔限制；有「无操作」等非重启条目时照上面的规则留一次。现装的失败动作（K = 2、重置 24 小时）下，自愈重启至多一次，并且只在此前 24 小时内桥没有结束过进程时才会发生；另外距桥上一次结束进程不到 30 分钟也不重启。不重启时照常返回 422，健康检查 `wedged_logins.active` 保持 `true`。手工停止、外部结束进程等不经桥的进程结束不在文件里，估计会偏少。停止服务时：只有本桥在 `OnStop` 返回前自己向 SCM 报已停止成功、随即结束进程时才不记，其余桥自己结束进程（含 `OnStop` 返回后、报已停止失败、未处理异常崩溃）一律记（宁可多记，不可少记）。多记只让第二步在重置周期内偏保守，少记却可能用掉留给看门狗的那次重启、之后服务没人拉起。
- `wedgedLoginRestart` 不写或写 `true`：以服务运行、并且查得到服务的失败动作、开头至少两条是「重启」或全部是「重启」时才会真正执行（第一条不是重启时进程退出后没人拉起；只有一条重启、后面还有非重启条目时要留给真正的卡死）；写 `false` 关闭第二步。控制台模式（`--console`）一律不重启，写 `true` 也不会退出。`install.ps1` 设的失败动作是「60 秒后重启、60 秒后重启、无操作」，一天重置（`sc failure <服务名> reset= 86400 actions= restart/60000/restart/60000//`）：失败之间间隔都不到重置周期（一天）的一串失败里，第三次起服务不再拉起，这是防止反复崩溃的闸，上面的计数规则就是为了不碰到它。
- 另一个程序或另一台机器以同一操作员登录造成的冲突，从桥里分不出来，同样会走这两步；按上面的计数规则，在现装的失败动作（有非重启条目，留一次给看门狗）下，持续的外部冲突在一个重置周期内至多让桥重启一次，之后照常返回 422；失败动作全部为重启时不按次数封顶，持续的外部冲突会让桥反复重启，每两次之间至少隔 30 分钟。这类冲突要在 U8 一侧排查。
- 审计事件：`login_wedged`（`operator`、`worker` 写线程序号、`strikes` 连续次数、`action`：`counted` / `recycle` / `restart` / `restart_rate_limited` / `restart_scm_reserve` / `restart_off`）、`worker_recycled`、`login_probe`（`action` 为 `ok` 或 `failed:<错误码>`，`previous_alive` 为旧线程等 5 秒后是否仍未退出，不含口令）、`restart_requested`。健康检查多出 `wedged_logins`：`{"active", "count_24h", "last_at", "recycles_24h", "restarts_24h"}`，不含操作员；`count_24h`、`recycles_24h` 从本进程启动起算，`restarts_24h` 是上面文件里近 24 小时的自愈重启次数（不含看门狗）。
- `--check-config` 打印两个键的取值，以及 `--service-name`（缺省 `u8co`；`install.ps1` 传入 `-ServiceName`）那个服务的失败动作：开头几条是重启、重置周期，第二步最多可用的次数；全部为重启时写「全部为重启，第二步不按失败次数封顶（仍间隔 30 分钟）」。

**许可点数（`license*`）。**

- U8 许可按「工作站 × 子系统」占点：桥所在机器每个子系统只占 1 点，但点数被其他工作站用满时登录会失败。桥按 `licenseRetries` 重试，仍失败返回 503 `u8_license_full`（不占幂等键，可稍后重发），并在审计日志写 `license_full` 事件；该子系统之后第一次登录成功时写 `license_ok`。
- `licenseSampleMinutes` 不为 0 时，后台每隔该分钟数经 U8 自带的本机许可客户端库向加密服务器（`licenseServer`）读取实时点数使用情况，按产品包计算已用和总数（许可总数和产品包每小时读一次），与 U8「许可管理」一致。读不到或超时则本轮回落 `UA_TaskLog`。`licenseLeases` 为 `false` 时不读租约。
- 读不到租约（库不在、服务器不通、回复不对、产品包为空、超时）时回落为按子系统统计 `UFSYSTEM..UA_TaskLog` 中登记的工作站数，许可总数每 6 小时经 U8 客户端库读取一次（在单独的 AppDomain 中读、最多等 20 秒，读完卸载；读不到时保留上一次的总数，从未读到时用 `licenseLimits`）。回落后尚无人登录时，第一次登录后约 15 秒即采样。`UA_TaskLog` 统计会少算，见 [已知限制](limitations.md)。
- 健康检查 `GET /u8co/v1/health` 多出：`license`（`ok` / `near` / `full` / `unknown`；`full` 指 15 分钟内见过饱和，`unknown` 指从未采样也未见过饱和，或从租约回落后尚未采到 `UA_TaskLog`；只看桥用到的子系统 SA、AS、PU、ST、QM、AR、AP、GL、MO、BO 和 `licenseLimits` 的键）、`license_detail`（按子系统的 `used`、`limit`、`full_24h`，只有数字）、`license_source`（`leases` / `tasklog`）、`license_packs`（全部产品包的数字）。HTTP 状态仍为 200。租约数字超过 3 个采样间隔未更新时不再采用，按 `tasklog` 显示。
- 审计事件：总体状态变化写 `license_near` 或 `license_state`，数字来源变化写 `license_source`（带回落原因，不含地址和身份信息）。
- 配置了 `sql.json` 时，专用登录须能读 `UFSYSTEM..UA_TaskLog`，否则采样失败（只影响采样，写 `license_sample_error`）。
- `--check-config` 打印这些键（`licenseServer` 为空时打印从应用服务器配置读到的地址）。

**审批流孤儿任务（`cleanOrphanTasks`）。**

- 开启后，每次调到 U8 的审批流操作（提交、撤销提交、同意、不同意、退回、弃审、重新提交，含 U8 拒绝）之后，删除 U8 质量管理终审在本机留下的 QM 孤儿任务行（`UA_TaskLog` / `ua_Task_Common`）。
- 只删除同时满足以下条件的行：本机 `cStation`、`cSub_Id` 为 `QM`、调用前快照中没有、登录时间在调用前与 U8 返回后两次数据库时间之间；`ua_Task_Common` 有该任务的行时，操作员和账套还必须属于本次请求（否则不删并审计 `orphan_tasks_skipped`，原因 `foreign_owner`）；同一任务还有其他子系统的行时不删。
- 开启后桥的审批流操作串行执行：后到的在调用 U8 之前排队，最多等 60 秒且不超过请求期限减 30 秒，等不到返回 503 `busy_timeout`（未调用 U8，可重发）。
- 服务器控制台上同一时间窗口内、同一操作员和账套的 QM 登录无法区分，见 [U8 行为说明](u8-notes.md)。
- 这是对 `UFSystem` 的写操作：配置了 `sql.json` 时专用登录须能读写 `UFSYSTEM..UA_TaskLog` 和 `UFSYSTEM..ua_Task_Common`，否则每次审批流操作都写 `orphan_tasks_failed`。`--check-config` 打印该值。

#### 兼容性自检

配置键 `compatIntervalMinutes`、`compatDailyDb`、`compatPatchVendors`。

服务商给 U8 打补丁或升级后，桥自己发现「现在跑的 U8 与验收时的不一样」并列出差在哪里。只告警，从不拦截读写。每个部署自己建基线，代码里没有任何站点的清单。

| 键 | 必填 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `compatIntervalMinutes` | 否 | 60 | 服务器侧探测的间隔（分钟），0 到 1440。服务启动时总跑一轮；0 表示只在启动时跑 |
| `compatDailyDb` | 否 | `true` | 每个账套库每天第一次业务登录之后，在后台顺带探测一次库结构（不另外登录、不占许可点数；与 `authCacheSeconds` 无关）。`false` 时只有 `compat/check` 探测库结构 |
| `compatPatchVendors` | 否 | `["用友", "yonyou", "ufida"]` | 「已装补丁」一节只收发行者或显示名含其中之一（不区分大小写）的条目。至多 20 项，每项 1 到 64 个字符，不能重复。写 `[]` 关掉这一节 |

三个键 `--check-config` 都打印。检查的内容：

- 服务器侧（不登录 U8、不创建 COM 对象、不写注册表；启动时和每隔 `compatIntervalMinutes` 跑一轮，单轮超过 120 秒记 `unknown`；超时那一轮的探测线程还没结束时，下一轮直接记 `unknown`（「上一轮仍未结束」））：
  - `signatures`：COM 签名自检（同 `--check-signatures`）逐行的状态。签名自检本身报不匹配或缺失时，这一节即使没有基线也是 `drift`。
  - `components`：签名表里每个 ProgID 登记的服务器文件：路径、文件版本、大小、修改时间、SHA-256。.NET 组件的登记里没有 `CodeBase`（按程序集名加载）时，这一项记 `unresolved` 和原因，另记程序集名。
  - `assemblies`：桥从 `u8Home` 加载的 .NET 程序集和本机 DLL（总账记账、许可、生产订单生单用到的），按桥加载时的目录顺序取第一个。本机 DLL 已经加载进桥进程的，取实际加载的那个文件。
  - `eai`：`<u8Home>\EAI\XML\RsXml` 下档案读写用到的报文字段表。
  - `patches`：Windows「卸载程序」（64 位与 32 位两个视图）里匹配 `compatPatchVendors` 的条目：显示名、版本、安装日期。不记 GUID 和安装路径。
- 账套库（用调用方已有的数据库连接，只跑 `SELECT`；当前库和 `UFSystem` 各一份）：桥的 SQL 里引用到、在库里真实存在的表、视图、存储过程和函数，表和视图记每列的位置（第几列，列序变了也算差异）、类型、长度、精度、小数位、可空、标识列、计算列，过程和函数记参数和定义文本的 SHA-256（加密的记 `encrypted`）。连接的登录没有 `VIEW DEFINITION` 权限（例如权限收得很紧的 `sql.json` 专用登录）或访问不了 `UFSystem` 时，该库记 `unknown` 和原因。桥自己 `DROP TABLE` 后重建的工作表（如存货核算期末处理的工作表）不监控，U8 也会用自己的表结构重建它们。引用清单由 `scripts/gen-compat-refs.py` 从桥的源码生成，编进程序。

文件在 `<root>\compat\` 下（UTF-8，不含口令和连接串；先写临时文件再替换）：

| 文件 | 内容 |
| --- | --- |
| `latest.json` | 当前清单：服务器侧各节，以及见过的每个账套库最近一次的快照（键为库名，如 `UFDATA_801_2024`，另记登录的账套号和年度、探测时间；`UFSystem` 是全服务器的，账套号和年度为 `null`）。某一范围这次探测失败时记失败的时间和原因，最近一次成功的清单另存一份，差异仍按它算 |
| `baseline.json` | 已接受的基线：同样的清单，另有 `accepted_at`、`note`、`bridge_version`。只由 `--compat-accept` 写，从不自动更新 |

服务启动时读两份文件，文件缺失或损坏都不影响启动。两份文件都要求 `format` 为 1、有 `sections`，时间（含文件的 `mtime_utc`）都是 UTC 的 `yyyy-MM-ddTHH:mm:ssZ`，`absolute` 是布尔，基线另要有 `accepted_at` 且 `sections` 不为空；除 `UFSystem` 外，没有账套号的账套库条目一律丢掉。形状不对或丢了条目时写一次审计事件 `compat_store_error`，`compat` 为 `unknown`：基线的问题到换成正确的基线为止，`latest.json` 的问题到下一轮服务器侧探测成功并写回为止。内容是空对象 `{}` 的文件按不存在处理（同样写审计）。服务每分钟看一次 `baseline.json` 的修改时间，换了就按已有的清单重新比较，不重新探测。

状态：每一节、每个账套库为 `ok`（与基线相同）、`drift`（有差异）、`new`（基线里没有，或基线里这个库的账套号不同）或 `unknown`（探测失败或还没跑）。总体 `compat` 依次取：`pending`（本进程还没有跑完一轮服务器侧探测）、`unknown`（服务器侧探测失败、某一节整体失败、`compat` 下的文件损坏，或兼容性自检的后台线程没能启动——桥照常启动）、`drift`（任一处 `drift`）、`no_baseline`（还没有基线）、`ok`。基线里没有的账套库是 `new`，不算 `drift`。

健康检查多出 `compat`（上面的总体状态）、`compat_changes`（与基线不同的条目总数）、`compat_checked_at`（最近一次服务器侧探测的 UTC 时间，还没有为 `null`）；`meta` 的 `features.compat` 只有 `summary`。明细用 `compat/status`（不登录）或 `compat/check`（现在探测本账套库，限账套主管），见 [兼容性自检](ref/system/compat.md)。审计事件：`compat_check`（每轮服务器侧探测：总体状态、各节状态与条数、耗时）、`compat_drift`（总体状态变成 `drift` 时，至多 20 条差异键）、`compat_db`（每次账套库探测：库名、状态、对象数、差异数、耗时）、`compat_accepted`（接受基线：各范围条数、备注）。事件里只有 ProgID、文件名、库名和对象名，没有完整路径和连接串。

顺带探测在写线程每次真正登录（不是复用已有登录）之后排队，与 `authCacheSeconds` 无关：该库今天还没探测、也不在队列里才入队，队列至多 8 个，满了丢弃，排队超过 10 分钟的在入队和取出时丢掉；后台线程每处理 2 个任务就看一次计时。派出时认领这个库（与 `compat/check` 共用，同一个库同一时刻只有一次探测），每个库、`UFSystem` 每个进程每天至多探测一次。探测在后台线程用这个连接串自开一条连接（连接超时和命令超时都按剩余预算给），做完即关；连接串只交给打开连接这一步，队列在停止时连同连接串一起清空。连接串里取不到库名、探测又失败时，不留任何记录。探测超时时，被放弃的线程里正在进行的 ADO 或 COM 调用要等驱动或组件自己返回才结束；这期间同一范围的下一轮记 `unknown`，别的库的任务不派出，也不算当天已探测。

U8 打补丁或升级之后：

1. 告警：健康检查 `compat` 变成 `drift`（或审计出现 `compat_drift`），用 `compat/status` 或 `--check-compat` 看差在哪里。
2. 在测试账套的桥上跑回归（与验收时同一套用例），不通过的先修正桥或请服务商处理。
3. 在与正式账套同源的测试账套通道上跑对账：`python -m co.e2e.reconcile --lane <通道名>=<通道配置> --all`（每条通道一个 `--lane`），用 U8 自己的报表组件核对报表路由的行数和合计，并核对报表组件只写临时表（[co/e2e/README.md](../co/e2e/README.md)「对账」）。结论为 `fail` 或 `error` 的先查明并修正，再接受基线。
4. 回归和对账通过后，在每台桥的服务器上执行 `u8co-bridge.exe --compat-accept --root <root> --note "<补丁说明>"`。账套库的快照取 `latest.json` 里各库最近一次成功的那份（要把某个账套库纳入基线，先让它被探测一次：当天有过业务登录，或调一次 `compat/check`）。快照记着探测时用的引用清单版本；升级桥后清单变了（改过桥的 SQL），各账套库在下一次业务登录时重探（当天探测过也重探），差异按新清单列出，接受基线前先等它们重探完。服务一分钟内读到新基线，与基线的差异随之清零。签名自检本身报的不匹配或缺失不是基线差异，接受后 `signatures` 仍为 `drift`（命令会提示），要修好桥或组件之后才回到 `ok`。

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

桥建的结果表名记在 `<root>\uap\tables.txt`（只有表名）：进程重启后第一次运行时删除上次留下的表；只删桥自己建的 `tempdb..u8co_uap_*`。

#### 账套维护（accountOps）

测试账套复制、刷新、删除与收编（[测试账套维护](guide/accounts.md)）的配置对象。缺省关闭，启动时与 `--check-config` 一并校验并打印配置摘要；配置非法时服务拒绝启动。

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `enabled` | `false` | 启用 `/u8co/v1/accounts/*` 维护路由；为 `false` 或省略时一律 403 `feature_disabled` |
| `targets` | 空 | 允许作为维护目标的 3 位账套号范围或列表（如 `"801-803"`、`"802,803"` 或 `["801-803"]`）；`enabled: true` 时必填，且不得覆盖 `allowedAccounts` 中非 `testAccounts` 且未列入 `protect`/`readOnlyAccounts` 的正式账套 |
| `protect` | `[]` | 受保护账套号数组，即使落在 `targets` 内也永不作为维护目标（403 `account_protected`）；`readOnlyAccounts` 及非测试业务账套同样自动受保护 |
| `dataRoot` | 空 | 新建测试账套数据库文件的根目录（如 `D:\U8Lanes`，单库落在 `<dataRoot>\ZT<账套>\<年度>`）；`enabled: true` 时必填，禁止与 `u8Home`、运行目录或 `backupRoot` 重叠 |
| `backupRoot` | 空 | 临时 `COPY_ONLY` 备份与可选 `UFSystem` 备份目录；`enabled: true` 时必填，禁止与 `u8Home`、运行目录或 `dataRoot` 重叠 |
| `keepOperators` | `[]` | 刷新测试账套时在目标账套保留原有 `UA_HoldAuth` 权限行的操作员 / 角色编码数组 |
| `excludeOperators` | `[]` | 从来源复制 `UA_HoldAuth` 时排除的操作员编码数组（如仅限生产使用的集成账号），不得与 `keepOperators` 重叠 |
| `systemBackup` | `false` | `true` 时在复制 / 刷新前先对 `UFSystem` 做一次 `COPY_ONLY` 备份留档；**该备份不是常规回退手段**（恢复旧 `UFSystem` 会回退正式账套的 `UA_Identity` 单据计数器），回退须用针对目标账套的 `accounts/cleanup` 或 `accounts/delete` |
| `secretFile` | 空 | `enabled: true` 时必填，位于运行目录之下的账套维护专用 HMAC 密钥文件（64 位小写十六进制，ACL 同 `secret.hex`）；`/u8co/v1/accounts/*` 只认该独立密钥，绝不回退普通桥密钥，API 侧配 `U8CO_ACCOUNT_OPS_SECRET_FILE` 对应 |
| `allowedClients` | 沿用桥 `allowedClients` | 可选，仅放行 `/u8co/v1/accounts/*` 的来源 IP 列表（例如只放行 `u8co-api` 所在主机） |
| `accPath` | `dataRoot\` | 可选，写入 `UA_Account.cAcc_Path` 的父目录路径（默认与 U8 习惯一致，为 `dataRoot` 加尾反斜杠） |
| `namePrefix` | 空 | 测试账套名称必须携带的前缀（如部署配置填 `【测试】` 等醒目标识，防操作员误选）；`enabled: true` 时必填，长度须小于账套名称上限 |
| `nameTemplate` | `{prefix}{target} {sourceName}` | 可选，默认名称模板（须以 `{prefix}` 开头，支持 `{prefix}`、`{target}`、`{source}`、`{sourceName}`），自动截断至 `UA_Account.cAcc_Name` 目录列长度 |
| `maxNameLength` | `40`（目录列长度） | 可选，额外收紧账套名称上限（10–120，实际生效取与 `UA_Account.cAcc_Name` 目录列长度的较小值） |
| `referenceAccount` | 空 | 可选，3 位参考测试账套号；`copy` 传入 `keep_operators` 时从该账套合并对应操作员的 `UA_HoldAuth` 行 |
| `dbOwners` | `{}` | 可选，按目标账套号映射还原后的数据库属主 SQL 登录名（如 `{"802": "DOMAIN\\u8co-lane"}`） |
| `laneRoot` | 运行目录上级 | 可选，检测测试通道会话标记文件的根目录（同时检查桥主机本地文件与 SQL 主机 `xp_fileexist`） |
| `laneRoots` | `{}` | 可选，按账套号覆写测试通道目录（优先于 `laneRoot` + `laneDirPattern`） |
| `laneSnapshotMarker` | `_u8co_e2e` | 可选，识别通道快照库名的特征子串（默认取内嵌数据文件 `res/account-copy.json`） |
| `laneDirPattern` | `u8co-e2e-{acc}` | 可选，通道目录名模板（须含 `{acc}`） |
| `laneSessionFile` | `session.json` | 可选，通道会话标记文件名 |
| `minDataDriveFreeGb` | `15` | 可选，数据盘预检最小可用空间（GB，同时不少于来源库估算体积 + 1 GB） |
| `minBackupDriveFreeGb` | `5` | 可选，备份盘预检最小可用空间（GB） |
| `shortTimeoutSeconds` | `30` | 可选，元数据与预检 SQL 超时（秒，5–600） |
| `txnTimeoutSeconds` | `120` | 可选，`UFSystem` 事务内单句超时（秒，10–1800） |
| `backupTimeoutSeconds` | `1800` | 可选，`BACKUP` / `RESTORE` / `DROP DATABASE` 超时（秒，60–14400） |
| `lockTimeoutMs` | `5000` | 可选，`UFSystem` 事务的 `SET LOCK_TIMEOUT`（毫秒，1000–60000） |
| `holdAuthBatchSize` | `2000` | 可选，`UA_HoldAuth` 行锁分批删插大小（100–4000，严格低于 5,000 锁升级阈值） |
| `txnRetries` | `3` | 可选，`UFSystem` 事务遇锁超时（1222）或死锁（1205）的回滚重试次数（0–10） |
| `txnRetryDelayMs` | `1000` | 可选，事务重试的线性退避基数（毫秒，100–30000） |

U8 系统表清单（6 张核心表、删除顺序、6 张运行期清理表、`UA_Account_sub` 排除 `PP` 规则与库/文件命名模式）统一保存在随桥嵌入的版本化数据文件 `co/bridge/res/account-copy.json`，启动与 `--check-config` 时自动校验。API 服务侧可通过环境变量 `U8CO_ACCOUNT_OPS_SECRET_FILE`（权限 `0400`/`0600`）配置与 `accountOps.secretFile` 对应的专用维护签名密钥。

数据库连接与权限说明（无需单独配置维护连接文件）：

- **连接来源**：与 U8 系统管理（`Admin.exe`）一致，账套维护直接复用桥通过 U8 登录组件拿到的数据库连接（`AccConnStore`，优先级与 `meta/settings_fingerprint` 相同：可选 `sql.json` → 相关账套最近登录 → 进程内任一已登录账套），并将默认库切换为 `master`（SQL 内显式写 `UFSystem` 与目标库名）。连接串仅存内存，绝不写日志、审计或响应。
- **桥重启后的前置条件**：若未配置 `sql.json` 且桥重启后尚未发生过任何 U8 登录，账套维护接口返回 503 `unavailable` 并附提示「需先有一次 U8 登录」。
- **权限核对与自动跳过低权限 `sql.json`**：账套维护需要执行 `BACKUP DATABASE`、`RESTORE DATABASE`、`CREATE DATABASE` / `DROP DATABASE`、`xp_create_subdir` 与 `UFSystem` 跨库注册，桥在受理请求前同步探测候选种子的 `IS_SRVROLEMEMBER('sysadmin') = 1`；若 `sql.json` 指向低权限登录，会自动跳过它并沿用后续具备 `sysadmin` 的 U8 登录连接，全部候选都不满足时直接同步返回 503 `unavailable`。

### secret.hex

32 字节随机数，64 位小写十六进制，一行。安装脚本在文件不存在时生成（先写入 `<root>` 中的临时文件，再改名）；已有文件不改内容。API 服务和 Python 客户端使用同一份密钥（协议见 [架构](architecture.md)）。更换密钥须两端同时更换，并重启桥。

### sql.json（可选）

缺省情况下，桥使用 U8 登录对象给出的数据库连接串（`UfDbName`），与 U8 客户端完全相同；U8 自己的连接通常是数据库的特权登录。需要让桥的直接 SQL 使用专用登录时，写 `sql.json`：

```json
{"user": "u8co_sql", "password": "口令里不能有分号"}
```

- `user` 不能是 `sa`，用户名和口令都不能含分号。未知键导致启动失败。
- 桥沿用登录对象连接串中的服务器和库名，只把凭据换成这里的。
- 业务组件审核时会跨库访问 `UFSystem`，权限过低的登录可能使 U8 内部失败。先在测试账套上验证。
- 安装脚本不创建该文件；文件已存在时，安装脚本把权限收紧为 SYSTEM 和 Administrators。

### u8co-bridge.exe.config

CLR 在进程启动时读取 exe 旁的这份文件（不是 `config.json`）：`supportedRuntime` 为 `v4.0`，sku `.NETFramework,Version=v4.8`；`runtime` 中 `legacyUnhandledExceptionPolicy enabled="1"`。不要删改这一项，原因见 [架构](architecture.md)「程序集解析和崩溃防护」。

### 命令行

| 参数 | 作用 |
| --- | --- |
| （无） | 作为 Windows 服务运行 |
| `--console` | 在控制台前台运行，Ctrl+C 退出。仍需 urlacl、配置和密钥 |
| `--check-config` | 加载配置和密钥并执行全部检查，0 成功，1 失败 |
| `--check-signatures [--strict]` | 核对本机 U8 业务组件的运行时类型库签名（方法名、参数个数、按引用方式），不需要运行目录和配置。加 `--strict` 时有不匹配即以退出码 2 结束 |
| `--check-compat [--strict]` | 兼容性自检：在前台跑一轮服务器侧探测（不探测账套库），只与 `<root>\compat\baseline.json` 的服务器侧各节比较（两份文件的账套库部分不读、不校验），打印与 `compat/status` 相同形状的 JSON（纯 ASCII），不写文件。必须给 `--root`。加 `--strict` 时总体状态不是 `ok` 即以退出码 2 结束 |
| `--compat-accept [--note <备注>]` | 跑一轮服务器侧探测，连同 `latest.json` 里的账套库快照写成新的 `baseline.json`，打印各范围条数并写审计 `compat_accepted`。必须给 `--root`。备注至多 200 字。服务器侧探测失败时拒绝，退出码 1 |
| `--selftest` | 核对密钥派生、口令解密和签名的测试向量，并运行桥内部各模块的自检；不连 U8、不读 `secret.hex` |
| `--root <目录>` | 运行目录 |
| `--service-name <名字>` | 服务名，缺省 `u8co`。只含字母、数字、`.`、`_`、`-`，以字母或数字开头，最长 64 |
| `--u8-home <目录>` | 只用于 `--selftest`、`--check-signatures`、`--check-compat`、`--compat-accept`：U8 安装目录（缺省 `C:\U8SOFT`）。服务和 `--check-config` 用 `config.json` 的 `u8Home`；两个兼容性自检命令不给时按 `<root>\config.json` 的 `u8Home`、`compatPatchVendors` |

用法：`u8co-bridge.exe [--console|--selftest|--check-config|--check-signatures [--strict]|--check-compat [--strict]|--compat-accept [--note <备注>]] [--root <目录>] [--service-name <名字>] [--u8-home <目录>]`。

### 安装脚本参数

`co/bridge/install.ps1`（64 位 PowerShell 7，管理员）：

| 参数 | 缺省 | 说明 |
| --- | --- | --- |
| `-Root` | `%ProgramData%\U8Co\u8co` | 运行目录 |
| `-ServiceName` | `u8co` | 服务名。防火墙规则同名（分组 `U8Co`），显示名「U8 CO Bridge (服务名)」。同名服务已存在时，其可执行文件必须是 `<root>\bin\u8co-bridge.exe`，否则脚本停止 |
| `-U8Server` | 无 | 首次安装必填，写入 `u8Server` |
| `-AllowedClients` | 无 | 首次安装必填，写入 `allowedClients`，同时作为防火墙规则的远程地址。逗号或空白分隔 |
| `-AllowedAccounts` | 空 | 写入 `allowedAccounts`。不给时为空名单，服务能启动但拒绝所有账套（脚本会警告） |
| `-TestAccounts` | 空 | 写入 `testAccounts`，逗号或空白分隔，每项三位数字。不给时为空名单。第二级写入另需 `-EnableReplicatedWrites`（或在 `config.json` 中设置 `enableReplicatedWrites`） |
| `-Port` | 18089 | 与 `-ListenHost` 组成 `listenPrefix` |
| `-ListenHost` | `+` | 同上 |
| `-MobilePush` | 不给 | 开关参数。给出时在新 `config.json` 中写 `"mobilePush": true`，否则写 `false` |
| `-EnableReplicatedWrites` | 不给 | 开关参数。给出时在新 `config.json` 中写 `"enableReplicatedWrites": true`（第二级写入总开关，仍只对 `testAccounts` 开放）；不给时不写这个键，等同 `false` |
| `-U8Home` | `C:\U8SOFT` | 写入 `u8Home`，按实际安装目录填写。脚本拒绝在该目录（以及它所在的非系统盘）写文件。已有 `config.json` 时以其中的 `u8Home` 为准，给出不一致的值时脚本停止 |

- 脚本把服务的失败动作设为「60 秒后重启、60 秒后重启、无操作」，一天后重置计数（`sc failure <服务名> reset= 86400 actions= restart/60000/restart/60000//`）；看门狗和「登录状态不是 0 自愈」的第二步都靠前两条重新拉起服务。
- 除 `-Root`、`-ServiceName`、`-U8Home` 外，这些参数只在 `config.json` 尚不存在时生效。已有 `config.json` 时脚本不覆盖，并逐个提示未生效的参数；修改配置请直接编辑 `config.json` 后重跑脚本。
- `allowedClients` 为空时脚本不建防火墙规则，端口不开放。
- 脚本（经 `co/SafePath.ps1`）拒绝写 `u8Home` 之下的路径；U8 装在非系统盘上时，整块盘都拒绝写入。
- `uninstall.ps1` 的 `-Root`、`-ServiceName` 须与安装时相同；`-Port` 只在运行目录里没有 `config.json` 时用来拼出要删除的 urlacl；`-U8Home` 同样以 `config.json` 的 `u8Home` 为准。卸载只删除可执行文件为 `<root>\bin\u8co-bridge.exe` 的同名服务和分组为 `U8Co` 的同名防火墙规则。

## 2. API 服务

全部配置从环境变量读取，样例在 `api/.env.example`。共享密钥只从文件读取。格式不对的变量使进程启动失败；例外是桥地址、密钥缺失或不合法，以及 `U8CO_BRIDGE_TIMEOUT`、`U8CO_BRIDGE_LONG_TIMEOUT`、`U8CO_CONCURRENCY`、`U8CO_CALLER_CONCURRENCY`、`U8CO_RPM` 不是整数（按 0 处理）或超出范围：这些情况进程照常启动，`/v1/co/*` 返回 503 `unavailable`，`/healthz` 报告 `"configured": false`。

### 环境变量

**桥与超时**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_BRIDGE_URL` | 无，必须设置 | 桥的前缀，例如 `http://192.0.2.10:18089/u8co`。只收 `http` / `https`，路径必须是 `/u8co` |
| `U8CO_BRIDGE_SECRET_FILE` | 无，必须设置 | 共享密钥文件，内容为 64 位小写十六进制。普通文件对属组或其他用户有任何权限（不是 0400 / 0600 这类）时拒绝使用，记一条警告并按未配置处理；`/run/secrets/` 下（docker secrets）不查权限 |
| `U8CO_ACCOUNT_OPS_SECRET_FILE` | 无 | 可选，测试账套维护（`/v1/co/accounts/*`）专用桥签名密钥文件，格式与权限要求同 `U8CO_BRIDGE_SECRET_FILE`，须与桥的 `accountOps.secretFile` 一致。未配置时所有 `/v1/co/accounts/*` 请求直接返回 503 `unavailable`（提示「未配置 U8CO_ACCOUNT_OPS_SECRET_FILE」），不回退 `U8CO_BRIDGE_SECRET_FILE` |
| `U8CO_BRIDGE_TIMEOUT` | 90 | 读桥的超时（秒），至少 80（桥自身最多等 75 秒）。`reports/uap/run` 的读桥超时不低于 150 秒 |
| `U8CO_BRIDGE_LONG_TIMEOUT` | 1000 | 长时操作读桥的超时（秒）：`ia/post`、`ia/period_end`，以及 `module` 为 `ia` 或 `through` 为 `true` 的 `periods/close`。桥对它们等 `iaCommandSeconds` + 60 秒（缺省 960），本值须比之更大。不写时取 1000 与 `U8CO_BRIDGE_TIMEOUT` 中的较大者；写了就不能小于 `U8CO_BRIDGE_TIMEOUT`，否则按未配置处理。API 前的反向代理对这几条路径的读超时也须放长 |
| `U8CO_BRIDGE_ROUTES_FILE` | 无 | 可选，按账套分流的桥配置文件（JSON）。文件有任何问题时进程启动失败。见下文「按账套分流的桥」 |
| `U8CO_SHUTDOWN_GRACE` | 100 | 停机时等待在途请求的秒数（uvicorn 的 `timeout_graceful_shutdown`；只在用 `u8co-api` 命令启动时生效）。要让在途的长时操作完成，设为不小于 `U8CO_BRIDGE_LONG_TIMEOUT`，并同步调整容器的停止宽限（compose 的 `stop_grace_period`）。不是正整数时按 100 并记警告 |

**账套与写入控制**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_ACCOUNTS` | 空 | 允许的账套，逗号分隔的三位数字。为空时所有业务调用返回 403 `account_not_allowed` |
| `U8CO_READONLY_ACCOUNTS` | 空 | 可选，只开放读取的账套，写法同 `U8CO_ACCOUNTS`，每个都必须同时在 `U8CO_ACCOUNTS` 中（否则启动失败）。这些账套的写路由（含 `dry_run` 预演、带 `Idempotency-Key` 的重试、`intercompany/generate_buyer` 的买方）一律返回 403 `account_read_only`，在调桥和写入策略之前判定，不重放幂等结果，不带 `Retry-After`；读路由、经营管理查询不受影响。与桥的 `readOnlyAccounts` 相互独立，建议两侧同时配置。`/v1/co/health` 的 `api_read_only_accounts` 列出本值（未配置时省略），`read_only_accounts` 是桥报告的列表。见第 3 节「只读账套」 |
| `U8CO_READONLY_EXCEPTIONS` | 空 | 可选，只读例外（JSON 数组，`type` 为 `archives`、`vouchers`、`workflow` 或 `arap`），与桥的 `readOnlyExceptions` 使用同一份内容；账套必须是 `U8CO_READONLY_ACCOUNTS` 的子集，内容不合规则时进程启动失败。在写入策略之前判定。`/v1/co/health` 的 `api_read_only_exceptions` 列出本服务摘要（未配置时省略），`read_only_exceptions` 透传桥的摘要。撤回：去掉本变量并重启。见第 3 节「只读例外」 |
| `U8CO_WRITE_POLICY_FILE` | 无 | 可选，写入策略文件，与桥的 `writePolicyFile` 使用同一份 JSON（第 3 节）。API 在调桥之前按它判定冻结、时段、放行规则、操作员、行数和金额上限（限额和许可保护只在桥上）。设置后文件不存在或无效时所有写入返回 503 `write_policy_unavailable`；无效的新内容不替换上一份有效内容。文件不超过 1 MiB，判定或健康检查时距上次读取超过 `reloadSeconds` 即按内容哈希重读，不必重启。时段按 `U8CO_TIMEZONE` |
| `U8CO_ENABLED` | `1` | 设为 `0` 时 `/v1/co/*` 返回 404，用作总开关 |
| `U8CO_ALLOW_MIXED_RETURN_INVOICES` | `0` | 对应桥 `allowMixedReturnInvoices`，设为 `1` / `true` 后 API 才在蓝字销售发票路径放行负数量、在 `sale_return` 路径放行多来源 `sources`；缺省关闭，与旧校验及错误完全一致 |
| `U8CO_MAX_LINES` | `500` | API 预检镜像的单据行数上限（1 到 2000，须与桥 `maxLines` 一致）。未设置时缺省 `500`；设为非整数或超出 1–2000 时 API 启动失败 |

**限流**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_RPM` | 30 | 每个调用方每分钟的大约次数。调用方按「信任项 `name` + 客户端」区分，客户端依次取令牌的 `azp`、`client_id`、`sub`。健康检查不计入 |
| `U8CO_CONCURRENCY` | 8 | 全体同时在途请求的上限 |
| `U8CO_CALLER_CONCURRENCY` | 4 | 每个调用方（同上）同时在途请求的上限 |

**认证与审计**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TRUST_FILE` | `/config/u8co-trust.json` | 信任配置文件，见下文「OIDC 信任配置」。使用缺省路径而文件不存在时跳过；显式设置但文件不存在时启动失败 |
| `U8CO_OIDC_ISSUER`、`U8CO_OIDC_AUDIENCE`、`U8CO_OIDC_JWKS_URL`、`U8CO_OIDC_NAME`（缺省 `default`）、`U8CO_OIDC_ALGORITHMS`、`U8CO_OIDC_WRITE_CLAIM`、`U8CO_OIDC_READ_CLAIM`、`U8CO_OIDC_WRITE_SCOPE`、`U8CO_OIDC_READ_SCOPE`、`U8CO_OIDC_ACCOUNTS_CLAIM`、`U8CO_OIDC_MGMT_CLAIM`、`U8CO_OIDC_MGMT_SCOPE`、`U8CO_OIDC_ALLOW_INSECURE_HTTP` | 无 | 单发行者的简写：设置了 `ISSUER` 和 `AUDIENCE` 即相当于多一条信任项，与信任文件中的项合并。其余变量对应信任项的同名键（`ALLOW_INSECURE_HTTP` 取 `1` / `true` / `yes` / `on` 为真） |
| `U8CO_JWT_LEEWAY` | 60 | 校验 `exp` / `nbf` 的时钟偏差（秒），0 到 300 |
| `U8CO_USER_HEADER` | `X-U8co-User` | 可选的终端用户标识头（UUID），只记审计，不参与授权。只对信任项设置了 `on_behalf_header: true` 的调用方生效；其余令牌有 `sub` 时审计的终端用户就是 `sub`，该头被忽略 |
| `U8CO_AUDIT_LOG` | `stdout` | 审计输出：`stdout`、`stderr`、`off`，或一个绝对路径 |
| `U8CO_AUDIT_DIR` | 空（不写） | 审计按日文件的目录（绝对路径）。设置后每条审计行另追加到 `audit-YYYY-MM-DD.jsonl`（日期取 `U8CO_TIMEZONE` 的本地日），与 `U8CO_AUDIT_LOG` 互不影响；目录不存在时创建（0750，文件 0640）。换日和启动时把更早的 `.jsonl` 压成 `.jsonl.gz`，并删除文件名日期早于保留天数的 `audit-*.jsonl.gz`，其它文件不动。写入失败不影响请求，向标准错误报告（每分钟最多一条）；容器内的目录须挂卷并让 uid 10001 可写 |
| `U8CO_AUDIT_RETENTION_DAYS` | 180 | `U8CO_AUDIT_DIR` 下压缩文件的保留天数，1 到 3660；不是整数或越界时启动失败 |

**调用统计**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_STATS_DB` | 无（停用） | 调用统计的 SQLite 库文件，绝对路径；不设或写 `off` 时停用。相对路径使进程启动失败；目录不可写只使统计降级。见下文「调用统计」 |
| `U8CO_STATS_FLUSH_SECONDS` | 30 | 落库间隔（秒），1 到 3600 |
| `U8CO_STATS_RETENTION_DAYS` | 400 | 保留天数，1 到 3660，更早的数据每天清理 |

**其他**

| 变量 | 缺省 | 说明 |
| --- | --- | --- |
| `U8CO_TIMEZONE` | `+08:00` | 固定时区偏移（U8 服务器所在时区），格式 `+HH:MM` / `-HH:MM`。用于计算缺省登录日期 `date`；API 侧写入策略的时段和禁写日期也按它判断，不看容器的 `TZ` |
| `U8CO_IC_MAP_FILE` | 无 | 可选，公司间对照文件，见下文「公司间对照」。不设置时公司间接口和多账套合并返回 404 `ic_not_configured`；文件有任何问题时进程启动失败 |
| `U8CO_MGMT_LINES_FILE` | 无 | 可选，经营管理利润表的行定义，见下文「利润表行定义」。不设置时使用内置的通用定义；文件有任何问题时进程启动失败 |
| `U8CO_MGMT_BS_LINES_FILE` | 无 | 可选，经营管理资产负债表的行定义，见下文「资产负债表行定义」。不设置时使用内置的通用定义；文件有任何问题时进程启动失败 |
| `U8CO_DOCS_URL` | 无 | 可选，文档站点根地址（绝对的 `http` / `https` 地址，例如 `https://docs.example.com/u8co/`）。设置后 `/v1/openapi.json` 的文档链接（整份文档和各操作的 `externalDocs`、说明末行的「文档：」、按类型请求体分支的链接）换成以它开头的绝对地址；不设置时是相对站点根的地址。离线导出（`openapi_export`）始终是相对地址。不是 `http` / `https` 地址时进程启动失败 |
| `U8CO_API_HOST`、`U8CO_API_PORT` | `0.0.0.0`、`8080` | `u8co-api` 启动命令的监听地址 |

以下属于桥协议，不是配置：桥的路径 `/u8co`，密钥派生标签 `u8co/v1/mac`、`u8co/v1/enc`，请求头 `X-U8co-Ts`、`X-U8co-Nonce`、`X-U8co-Sig`（见 [架构](architecture.md)）。

### 按账套分流的桥

同一台 U8 服务器上可以安装多个桥实例（各自的服务名、端口、`config.json` 和 `secret.hex`），例如按账套分开。`U8CO_BRIDGE_ROUTES_FILE` 指定哪些账套走哪个桥；未列出的账套和不带账套的调用（`/v1/co/health`、`/v1/co/meta`）走缺省桥 `U8CO_BRIDGE_URL`。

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
| `secret_file` | 是 | 该桥的共享密钥文件，格式和权限要求同 `U8CO_BRIDGE_SECRET_FILE` |
| `timeout` | 否 | 读桥的超时（秒），不小于 80；不写时沿用 `U8CO_BRIDGE_TIMEOUT`。长时操作的超时取 `U8CO_BRIDGE_LONG_TIMEOUT` 与本值中的较大者 |

- 校验是严格的：有不认识的键、缺必填键、账套号格式不对或重复、地址不合法、密钥文件读不到、内容不对或权限过宽、`timeout` 不合法时，进程启动失败，错误信息指出路由序号（`routes[序号]`，从 0 起），不含密钥内容。不会悄悄退回缺省桥。文件不超过 64 KiB。
- 分流不放宽授权：路由中的每个账套必须同时在 `U8CO_ACCOUNTS` 中（否则启动失败）；令牌配置了账套声明时声明中也须有该账套；分流桥自己的 `allowedAccounts` 同样须包含它。
- 缺省桥未配置好（`/healthz` 的 `configured` 为 `false`）时整个 `/v1/co/*` 返回 503，分流桥也不使用。
- 每个桥使用独立的共享密钥，不要多个桥共用一个密钥文件。密钥文件属主设为运行用户、权限 0600 或 0400，或挂载为 docker secrets。分流文件本身不含密钥，但也不应让其他用户可写。
- 幂等记录按桥隔离：`Idempotency-Key` 重放和 `idempotency/get` 都落到服务该账套的桥。把账套从一个桥迁到另一个桥后，旧记录查不到，带同一个键重试会被当作新请求再执行一次；迁移前先确认没有待重试的写请求。不同桥上的两个账套使用同一个键不会被识别为重复，调用方不要跨账套复用幂等键。
- `/v1/co/meta` 不带账套，总是读缺省桥，反映缺省桥那个版本的能力；分流桥版本不同时，以 `/v1/co/health` 的 `routes[].version` 为准。
- 审计行的 `bridge` 字段记录服务该次调用的桥：`default` 或 `routes[序号]`；未访问桥的请求为 `null`。
- `/v1/co/health` 顶层只描述缺省桥；配置了分流时多一个 `routes` 数组，每个分流桥一项：`route`、`accounts`、`ok`，可用时带 `version`、`write_policy`、`replicated_writes`，不可用时带错误码 `error`。分流桥与缺省桥并行探测，每个读取超时 8 秒（建连 5 秒），合计最多 10 秒，超时记 `ok: false`、`error: "unavailable"`；某个分流桥不可用不影响整体状态码。无需令牌的 `/healthz` 另有 `bridge_routes`（分流桥个数，不列账套号）；已配置时还有 `bridge`（`pending`、`ok`、`unhealthy`、`unreachable`）和 `bridge_checked_at`：缺省桥的可达性，后台线程每 30 秒探测一次，请求本身不访问桥。

### 公司间对照

`U8CO_IC_MAP_FILE` 指向一份 JSON，说明哪些账套属于同一组公司、各公司在对方账套中的客户 / 供应商编码、哪些存货和科目是「同一个」，以及合并时的抵销规则。公司间对账、多账套汇总和合并、经营管理查询的合并都依赖它（见 [多账套与公司间](ref/reports/group.md)、[经营管理查询](ref/reports/mgmt.md)）。文件含站点的往来单位编码和科目，应放在仓库之外，不要提交。示例（账套和编码均为占位）：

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
| `inventory` | 可选，`[{id, codes, match}]`：`codes` 是各账套中「同一存货」的编码；`match` 为 `code`（缺省，对账时同存货、同数量按日期窗口配对）或 `qty_date`（只认数量和同一日期）。`id` 不能重复，同一账套的同一编码只能出现一次 |
| `gl` | 可选，`[{logical, codes}]`：逻辑科目（`[a-z0-9_]`，1 到 40 个字符）在各账套的科目编码（1 到 20 位数字）。按编码精确匹配，不按前缀 |
| `elim` | 可选，合并抵销规则。`{"rule": "ar_ap", "pairs": [{ar, ap}]}`：`ar`、`ap` 各为 `[账套, 逻辑科目, 往来单位编码]`，逻辑科目须在 `gl` 中有该账套的编码，往来单位编码须与 `as_customer` / `as_vendor` 一致，用于 `reports/consolidation` 的往来抵销。`{"rule": "rev_cogs", seller, buyer, revenue_source, cost_source}`（全部必填）：经营管理利润表合并时从营业收入、营业成本中减去 seller 卖给 buyer 的部分；`revenue_source` 为 `sales_to_customer`（seller 按 buyer 这个客户的销售统计）或 `gl_revenue_all`（seller 的全部营业收入），`cost_source` 为 `ia_to_customer`（按客户的销售成本）或 `gl_cogs_all`（全部营业成本），按客户取数时 `as_customer[seller][buyer]` 必须存在；同一对 seller → buyer 只能有一条 |

- 校验是严格的：任何一层有不认识的键、缺必填键、编码格式不对或重复，进程都启动失败（`U8CO_IC_MAP_FILE: <原因>`）。文件不超过 256 KiB，UTF-8。不与 `U8CO_ACCOUNTS` 交叉校验：对照中有、白名单中没有的账套照样不能调用。
- 对照只说明「谁是谁」，不放宽授权：公司间和经营管理接口要求请求中的每个账套都通过账套白名单和令牌的账套声明（有一个不通过即整体 403）。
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

派生行：`gross_profit` 毛利 = 营业收入 − 营业成本；`operating_profit` 营业利润 = 毛利 + 公允价值变动收益 + 投资收益 + 其他收益 − 税金及附加 − 销售费用 − 管理费用 − 财务费用 − 资产减值损失；`total_profit` 利润总额 = 营业利润 + 营业外收入 − 营业外支出；`net_profit` 净利润 = 利润总额 − 所得税费用。

科目表与此不同的账套（例如在 6602 下级自设 660201 研发费用、660202 财务费用，或使用小企业会计准则的 5 字头科目）须在站点文件中写自己的定义：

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

- 顶层恰好是 `version`（`1`）、`lines`、`derived` 三个键，都必填。文件不超过 64 KiB，UTF-8；有任何问题时进程启动失败（`U8CO_MGMT_LINES_FILE: <原因>`）。
- `lines`：1 到 60 项，每项恰好 `{id, name, codes, sign}`。`id` 为 `[a-z][a-z0-9_]`（不超过 40 个字符）、不重复，必须有 `revenue` 和 `cogs`；`name` 1 到 40 个字符；`sign` 为 `income`（贷减借）或 `expense`（借减贷）；`codes` 的键为 `"*"`（各账套缺省）或三位账套号，值为科目前缀（1 到 20 位数字）列表，某账套写了自己的列表即整体替换 `"*"` 的列表。
- 科目按前缀匹配（`6001` 匹配 `600101`）。一个科目可以命中多行，每行都计入，因此一行可以是另一行的「其中」项。未命中任何行的损益科目列在响应的 `unmapped` 中并给出提醒。
- `derived`：0 到 60 项，`{id, name, plus, minus}`，`plus` 非空，只能引用前面已定义的行或派生行，按顺序计算。毛利率、净利率依赖 `gross_profit`、`net_profit` 这两个 `id`，缺少时这两个比率为 null。
- 桥按定义中最长的科目前缀决定取数粒度：都是 4 位时按一级科目（`prefix4`）取数，有更长前缀时按末级科目（`leaf`）取数。`prefix4` 假定一级科目为 4 位编码。
- 修改后须重启 API。

### 资产负债表行定义

经营管理资产负债表（`/v1/co/mgmt/bs`，财务比率 `mgmt/ratios` 也用它）把科目余额归入资产负债表各行。不设置 `U8CO_MGMT_BS_LINES_FILE` 时使用内置的通用定义，按 2007 年企业会计准则的一级科目前缀（资产类借减贷，负债和所有者权益类贷减借）：

| 类（`group`） | `id`：科目前缀 |
| --- | --- |
| 流动资产 `current_asset` | `cash` 货币资金：1001、1002、1012；`trading_assets` 交易性金融资产：1101；`notes_receivable` 应收票据：1121；`accounts_receivable` 应收账款：1122、1231；`prepayments` 预付款项：1123；`other_receivables` 其他应收款：1221、1131、1132；`inventory` 存货：1401–1408、1411、1421、1471、5001、5101、5201、5401、5402、5403；`other_current_assets` 其他流动资产：1901 |
| 非流动资产 `noncurrent_asset` | `held_to_maturity` 持有至到期投资：1501、1502；`available_for_sale` 可供出售金融资产：1503；`long_term_receivables` 长期应收款：1531、1532；`long_term_equity_investment` 长期股权投资：1511、1512；`investment_property` 投资性房地产：1521；`fixed_assets` 固定资产：1601、1602、1603、1606；`construction_in_progress` 在建工程：1604、1605；`biological_assets` 生产性生物资产：1621、1622；`intangible_assets` 无形资产：1701、1702、1703；`development` 开发支出：5301；`goodwill` 商誉：1711；`long_term_prepaid` 长期待摊费用：1801；`deferred_tax_assets` 递延所得税资产：1811 |
| 流动负债 `current_liability` | `short_term_loans` 短期借款：2001；`trading_liabilities` 交易性金融负债：2101；`notes_payable` 应付票据：2201；`accounts_payable` 应付账款：2202；`advances_from_customers` 预收款项：2203；`payroll_payable` 应付职工薪酬：2211；`taxes_payable` 应交税费：2221；`other_payables` 其他应付款：2241、2231、2232 |
| 非流动负债 `noncurrent_liability` | `long_term_loans` 长期借款：2501；`bonds_payable` 应付债券：2502；`long_term_payables` 长期应付款：2701、2702、2711；`provisions` 预计负债：2801；`deferred_income` 递延收益：2401；`deferred_tax_liabilities` 递延所得税负债：2901 |
| 所有者权益 `equity` | `paid_in_capital` 实收资本（或股本）：4001；`capital_reserve` 资本公积：4002；`treasury_stock` 库存股：4201（贷减借，通常为负数）；`surplus_reserve` 盈余公积：4101、4102；`retained` 未分配利润：4103、4104、6 |

备抵科目（坏账准备、累计折旧、减值准备、累计摊销）在所抵减的资产行里。`retained` 含全部损益科目（前缀 `6`），期末没有结转的本年损益也计入，结转前报表照样平衡。没有命中任何行、有余额的科目列在响应的 `unmapped`，并在 `warnings` 里列出。未归类科目按科目编码首位归入未归类行，报表照样平衡：1、5 归「其他资产（未归类）」`unclassified_assets`（非流动资产），2 归「其他负债（未归类）」`unclassified_liabilities`（流动负债），4 归「其他权益（未归类）」`unclassified_equity`，3（共同类）按自己的期末余额方向归资产或负债；其他首位的科目不计入各行，差额见 `difference`。可在行定义文件里明确归类。

科目表与此不同的账套须在站点文件中写自己的定义。文件整体替换内置定义，所以要写全所有行；下例只示意格式，账套 801 的货币资金只取 100201 一个明细科目：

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

- 顶层恰好是 `version`（`1`）、`lines` 两个键，都必填。文件不超过 64 KiB，UTF-8；有任何问题时进程启动失败（`U8CO_MGMT_BS_LINES_FILE: <原因>`）。
- `lines`：1 到 80 项，每项恰好 `{id, name, group, codes, sign}`。`id` 为 `[a-z][a-z0-9_]`（不超过 40 个字符）、不重复，不能用合计行的 `id`（`current_assets`、`noncurrent_assets`、`total_assets`、`current_liabilities`、`noncurrent_liabilities`、`total_liabilities`、`total_equity`、`total_liabilities_equity`）和未归类行的 `id`（`unclassified_assets`、`unclassified_liabilities`、`unclassified_equity`）；`group` 不是字符串或不是上表五类之一即无效；`sign` 资产类为 `debit`，负债和所有者权益类为 `credit`，与 `group` 不符即无效；`codes` 规则同利润表行定义。
- 必须有以下行且类别正确（比率按它们取数）：流动资产 `cash`、`notes_receivable`、`accounts_receivable`、`prepayments`、`other_receivables`、`inventory`，流动负债 `notes_payable`、`accounts_payable`、`advances_from_customers`，所有者权益 `retained`。
- 科目按前缀匹配。同一账套（含 `"*"`）里不同行的前缀不能互为前缀，一个科目只落在一行。合计行按 `group` 相加，不在文件里。
- 取数粒度：某账套的前缀都不超过 4 位时只读一级科目，有更长前缀时只读末级科目。
- 修改后须重启 API。

### 调用统计

`U8CO_STATS_DB` 指向一个 SQLite 库文件后，API 服务按小时汇总每个接口的调用次数、错误和耗时（内容和接口见 [调用统计](ref/system/stats.md)）。

- 库用 WAL 模式，同一目录下还会生成 `-wal`、`-shm` 文件，所以要让运行用户（镜像里是 uid 10001）能写整个目录。服务不创建目录。
- 容器根文件系统只读时挂一个数据卷。先在宿主机建目录并改属主（`mkdir -p data && chown 10001 data`），再设置：

```yaml
    environment:
      U8CO_STATS_DB: /data/stats.db
    volumes:
      - ./data:/data
```

- 库放在本地磁盘上，不要放网络文件系统；一个库只给一个 API 进程写。
- 库打不开或写不进去时请求照常处理，健康检查 `stats.state` 为 `degraded`，`/healthz` 的 `stats` 同样为 `degraded`；修好后下一次落库自动补写内存里暂存的数据。启动时不因此失败。
- 备份用 `sqlite3` 的 `.backup`，或停服务后复制库文件。删掉库文件只丢统计历史。
- 信任项要查询统计时另设 `stats: true`（见下节）。旧版本服务不认识这个键，会启动失败：先升级服务，再改信任文件；回退版本前先删掉它。

### OIDC 信任配置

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

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `name` | 必填 | 调用方名称，与令牌的客户端标识共同组成限流键，并记入审计的 `trust` 字段（也接受键名 `caller`）。信任文件各项与环境变量定义的那一项（`U8CO_OIDC_NAME`，缺省 `default`）合起来必须唯一，逐字比较、区分大小写（`app-a` 与 `APP-A` 是两项）；重名时 API 启动失败，即使发行者、受众都不同。只读例外的 `callers` 按它认调用系统 |
| `issuer` | 必填 | 令牌的 `iss`，必须是 https |
| `audience` | 必填 | 令牌的 `aud` 必须包含它 |
| `jwks_url` | 无 | 签名公钥地址，必须是 https。不写时读取 `{issuer}/.well-known/openid-configuration`，要求其中的 `issuer` 一致，再使用其 `jwks_uri`（同样必须是 https） |
| `allow_insecure_http` | `false` | 设为 JSON `true` 才允许 `jwks_url` / `jwks_uri` 使用 http。本机回环地址（`127.0.0.1`、`::1`、`localhost`）不必设置。http 上的中间人替换公钥即可伪造令牌，只在可信网络中使用 |
| `algorithms` | `["RS256"]` | 允许的签名算法，可选 RS、PS、ES 系列，不接受 HS |
| `write_claim` / `read_claim` | `u8co_write` / `u8co_read` | 写权限、只读权限的布尔声明名，值必须是 JSON `true` |
| `write_scope` / `read_scope` | 无 | 也可用 scope 授权：令牌的 `scope` 或 `scp` 含该值 |
| `mgmt_claim` / `mgmt_scope` | 无 | 经营管理查询（`/v1/co/mgmt/*`）的权限：令牌中该布尔声明为 JSON `true`，或 `scope` / `scp` 含该值。两者都不设置时，该发行者的令牌一律没有经营管理权限，写权限也不能代替（403 `mgmt_forbidden`）。`mgmt_claim` 不能与 `write_claim`、`read_claim`、`accounts_claim` 同名，`mgmt_scope` 不能与 `write_scope`、`read_scope` 相同，否则启动失败。经营管理查询能看到各账套的利润、往来、资金，只授予需要的调用方 |
| `accounts_claim` | 无 | 设置后令牌只能使用该声明中列出的账套（数组，或逗号、空格分隔的字符串；没有该声明时一个都不能用），再与 `U8CO_ACCOUNTS` 取交集。不设置时令牌不限制账套 |
| `accounts` | 无 | 可选，该信任项的静态账套上限：非空、不重复的三位数字字符串数组。实际可用账套 = `U8CO_ACCOUNTS` ∩ 令牌账套声明（配置了 `accounts_claim` 时）∩ `accounts`，令牌声明不能放宽它；单账套路由、经营管理查询和公司间多账套路由都按该结果判定（403 `account_not_allowed`）。适合为测试或机器客户端固定可用账套，防止身份提供方的映射误加其他账套 |
| `perm_evaluate` | `false` | 可选，设为 JSON `true` 才能调用 `/v1/co/perm/evaluate`（查询其他操作员的权限），令牌还须有读或写权限；令牌中的声明不能打开它。只授予专门的系统后台调用方；桥一侧另须把调用操作员列入 `permEvaluateOperators` |
| `on_behalf_header` | `false` | 可选，设为 JSON `true` 表示这是代人调用的机器调用方：审计的终端用户取 `U8CO_USER_HEADER` 头中的 UUID，令牌自身的 `sub` 另记在审计的 `sub` 字段。不设置时令牌有 `sub` 即以 `sub` 为终端用户，该头被忽略 |
| `operators` | 无 | 可选，`{"allow": [...], "deny": [...]}`（两个列表都可省略，只收这两个键），限定该调用方能用的 U8 登录操作员：编码去首尾空白、不分大小写比较；`allow` 为空或没写表示不限，`deny` 优先。登录操作员不在范围内时 403 `operator_forbidden`，不访问桥（单账套、公司间、经营管理、`perm/*`、`idempotency/get` 都判定；`perm/evaluate` 的 `subject` 不算）。与写入策略的操作员规则是两层。用于让只给后台服务用的操作员不被其他调用方使用 |
| `stats` | `false` | 可选，设为 JSON `true` 才能调用 `/v1/co/stats/*`（调用统计，见上文「调用统计」），令牌还须有读或写权限；令牌中的声明不能打开它。能看到全部调用方和账套的调用计数，只授予运维用的调用方 |
| `account_ops` | `false` | 可选，设为 JSON `true` 才能调用 `/v1/co/accounts/*`（测试账套维护，见 [测试账套维护](guide/accounts.md)），令牌还须有读或写权限；读、写、经营管理、调用统计权限均不能代替它，令牌中的声明不能打开它 |

- 令牌的 `iss` 和 `aud` 必须恰好命中一项。重复的（`issuer`、`audience`）和未知键都使启动失败。没有任何信任项时，所有 `/v1` 请求返回 401。修改信任配置后须重启服务。
- JWKS 按地址缓存：遇到未知 `kid` 才刷新，同一地址两次成功刷新至少间隔 300 秒，失败记忆 30 秒，响应上限 256 KiB。拉取发现文档和公钥时只跟随 https 到 https 的跳转，跳到 http 或其他协议、以及 http 来源的任何跳转都按拉取失败处理。
- 身份提供方已在令牌中使用其他声明名时，在信任项中修改 `write_claim` / `read_claim` 即可，不必改动身份提供方。

## 3. 写入控制与账套开放

本服务直接修改 U8 的业务数据。开发和验证都在测试账套上进行；要让调用方写某个账套，先在与它同版本、同选项的测试账套上按拟定配置预演，再逐个账套开放。本节说明涉及的各道闸门、写入策略文件，以及预演和开放的检查清单。

### 闸门

一笔写入依次通过下列各层，任一层拒绝即不写入：

| 层 | 配置位置 | 作用 | 拒绝时 | 修改后 |
| --- | --- | --- | --- | --- |
| API 账套白名单 | `U8CO_ACCOUNTS`、信任项的 `accounts`、令牌的账套声明 | 哪些账套能被调用 | 403 `account_not_allowed` | 重启 API |
| API 只读账套 | `U8CO_READONLY_ACCOUNTS` | 名单中的账套一律不能写（含预演） | 403 `account_read_only` | 重启 API |
| API 只读例外 | `U8CO_READONLY_EXCEPTIONS` | 只读账套上按账套、操作员（登记表里的单据 `create` / `update` / `close` / `verify` / `arap_verify` / `arap_unverify` / `generate` / `delete` / `change`、审批与应收应付的 `writeoff` / `voucher` / `writeoff_cancel` / `voucher_redo` / `voucher_delete` 也可按调用系统 `callers`）精确放行 `archives/customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`，`vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix`，登记表里的单据 (`op`, `voucher`)（销售订单新增、修改、关闭、审核 / 弃审，发货单修改（未审核）、审核 / 弃审，发货单参照销售订单生单，销售发票参照发货单生单、复核 / 弃复，销售发票与采购发票的应收 / 应付审核 `arap_verify` 与弃审 `arap_unverify`，销售出库单参照发货单生单、修改（未审核）、审核 / 弃审，删除未审核的销售订单、发货单、销售出库单和未复核的销售发票），四张质量单据的 `workflow/approve`、`workflow/disagree`（也可按 `callers`），收款单或付款单的手工核销 `arap/writeoff`（也可按 `callers`），应收侧的取消核销 `arap/writeoff/cancel`（`op` 为 `writeoff_cancel`，也可按 `callers`），应收凭证重做 `arap/voucher/redo`（`op` 为 `voucher_redo`，也可按 `callers`），发票取消制单 `arap/voucher/delete`（`op` 为 `voucher_delete`，也可按 `callers`），`archives/create` 的 `district_class`、`customer`，以及 `archives/delete` 的 `district_class` | 不匹配时仍 403 `account_read_only` | 重启 API |
| API 读写权限 | 令牌的写权限声明或 scope | 哪个调用方能写 | 403 `forbidden`，不访问桥 | 更换令牌 |
| API 写入策略 | `U8CO_WRITE_POLICY_FILE` | 按账套、单据类型、操作放行；冻结、时段、操作员、行数和金额上限 | 见「写入策略」的判定顺序 | 自动重载 |
| 桥账套白名单 | `allowedAccounts` | 该桥登录哪些账套 | 403 `account_not_allowed` | 重启桥 |
| 桥只读账套 | `readOnlyAccounts` | 名单中的账套一律不能写（含预演） | 403 `account_read_only`（解密口令、登录 U8 之前；出队后登录前再查一次） | 重启桥 |
| 桥只读例外 | `readOnlyExceptions` | 同上（`type` 同为 `archives`、`vouchers`、`workflow`、`arap`） | 同 API 只读例外 | 重启桥 |
| 写入分级 | `enableReplicatedWrites`、`testAccounts` | 第二级写入默认关闭；开启后也只对测试账套开放 | 403 `feature_disabled` / `test_account_only` | 重启桥 |
| 桥写入策略 | `writePolicyFile` 指向的文件 | 同 API，另加写入限额和许可点数保护 | 见「写入策略」的判定顺序 | 自动重载 |
| U8 权限 | U8 系统管理 | 操作员的功能权限、数据权限、字段权限 | U8 拒绝（如 409 `u8_rejected`） | 立即生效（读路由的权限快照缓存 60 秒） |

API 和桥配置同一份策略。API 一侧在调桥之前即拒绝，省一次往返、不占桥的队列；桥一侧是最后一道，直接调桥的客户端（`co/client`）也无法绕过。只配置 API 一侧时，限额和许可保护不生效。

### 只读账套

只需读取的账套（例如只开放查询和经营管理报表的账套）在两侧都列为只读：桥 `readOnlyAccounts`，API `U8CO_READONLY_ACCOUNTS`。

- 写闸门登记的每条写路由（单据新增、修改、删除、审核、关闭、生单、锁定，审批流操作，总账凭证、档案、应收应付、票据、期初、结账、存货核算的写入，专用审核路由）返回 403 `account_read_only`。
- 预演（`rollback`、`validate`、`plan` 各模式）和带幂等键的重发同样被拒绝（配置了只读例外 `readOnlyExceptions` / `U8CO_READONLY_EXCEPTIONS` 时，与例外完全一致的那一种写入放行，见「只读例外」）；需要查询以前的结果时用读路由 `idempotency/get`。
- 独立于写入策略和写入分级：策略放行全部、账套在 `testAccounts` 里都不能解除只读。
- 桥的检查位于 `allowedAccounts` 之后、解密口令和登录 U8 之前，出队后登录前再检查一次；审计行 `policy` 记 `account_read_only`；健康检查、`meta` 和 `--check-config` 列出名单。
- 开放只读账套的顺序：先把账套加入 `readOnlyAccounts`（和 `U8CO_READONLY_ACCOUNTS`），再加入 `allowedAccounts`（和 `U8CO_ACCOUNTS`）。

### 只读例外

只读账套上的写路由一律 403 `account_read_only`；只读例外按账套、调用身份、路由和请求体类型精确匹配，放行与某条规则完全一致的那一种写入，账套仍留在只读名单里。例外可以开放的内容：客户档案的受控修改（专管业务员，`customer_fields` 白名单里的客户列，收货地址的修改、新增和删除）、客户和地区分类的新增、地区分类的删除、已审核发货单的表头修正（`vouchers/head_fix`）、销售订单表头自定义项写入（`vouchers/so_defines`）、销售发票行税额拆分修正（`vouchers/tax_fix`），以及登记表里的单据操作（销售订单新增、修改、关闭、审核，发货单修改、审核、参照订单生成，销售发票参照发货单生成、复核，销售发票与采购发票的应收 / 应付审核与弃审，销售出库单参照发货单生成、修改、审核、删除，销售发票的删除）、四张质量单据的审批同意 / 不同意（`workflow/approve`、`workflow/disagree`）、收款单或付款单的手工核销（`arap/writeoff`）、应收应付制单（`arap/voucher`）、应收侧的取消核销（`arap/writeoff/cancel`）、应收凭证重做（`arap/voucher/redo`）、发票取消制单（`arap/voucher/delete`）。每一项是否匹配、匹配什么，见下文。

API 环境变量 `U8CO_READONLY_EXCEPTIONS` 与桥 `config.json` 的 `readOnlyExceptions` 使用同一份 JSON 数组：

```json
[
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_person"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_fields"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_address"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_address_add"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_address_delete"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_invoice_company_add"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_invoice_company_delete"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "customer_invoice_company"},
  {"accounts": ["801"], "operators": ["op009"], "type": "vouchers", "op": "head_fix"},
  {"accounts": ["801"], "operators": ["op009"], "type": "vouchers", "op": "so_defines"},
  {"accounts": ["801"], "operators": ["op009"], "type": "vouchers", "op": "tax_fix"},
  {"accounts": ["801"], "operators": ["op001", "op002"], "type": "vouchers", "op": "create", "voucher": "sale_order"},
  {"accounts": ["801"], "operators": ["op001", "op002"], "type": "vouchers", "op": "verify", "voucher": "sale_order"},
  {"accounts": ["801"], "operators": ["op001", "op002"], "type": "vouchers", "op": "generate", "voucher": "dispatch"},
  {"accounts": ["801"], "operators": ["op001", "op002"], "type": "vouchers", "op": "generate", "voucher": "sale_invoice"},
  {"accounts": ["801"], "operators": ["op001", "op002"], "type": "vouchers", "op": "verify", "voucher": "sale_invoice"},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "create", "archives": ["district_class", "customer"]},
  {"accounts": ["801"], "operators": ["op009"], "type": "archives", "op": "delete", "archives": ["district_class"]},
  {"accounts": ["801"], "callers": ["app-a"], "type": "vouchers", "op": "create", "voucher": "sale_order"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "vouchers", "op": "generate", "voucher": "dispatch"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "vouchers", "op": "update", "voucher": "sale_out"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "vouchers", "op": "verify", "voucher": "sale_out"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "workflow", "op": "approve", "voucher": "qm_incoming_check"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "workflow", "op": "disagree", "voucher": "qm_incoming_check"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "arap", "op": "writeoff", "voucher": "ar_receipt"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "vouchers", "op": "arap_verify", "voucher": "sale_invoice"},
  {"accounts": ["801"], "callers": ["app-a"], "type": "arap", "op": "voucher", "voucher": "sale_invoice"}
]
```

- 命中条件：账套在该项的 `accounts` 里，操作员在 `operators` 里（只忽略 ASCII 字母大小写，非 ASCII 字符逐字比较，`opß` 与 `opss` 不同；不去首尾空白；`operators` 不能含双引号、反斜杠或控制字符），路由恰好是 `archives/<op>`（`type=archives`，写入分类 `type=archives`、`op` 同名）或 `vouchers/head_fix`（`type=vouchers`，写入分类 `(dispatch, head_fix)`，规则键 `write:voucher:dispatch:head_fix`）、`vouchers/so_defines`（`type=vouchers`，写入分类 `(sale_order, so_defines)`，规则键 `write:voucher:sale_order:so_defines`，请求体 `type` 须是 `sale_order`）、`vouchers/tax_fix`（`type=vouchers`，写入分类 `(sale_invoice, tax_fix)`，请求体 `type` 须是 `sale_invoice`），或登记表里其它单据 `op` 的路径（一般是 `vouchers/<op>`，`arap_verify` 是 `vouchers/verify`；请求体 `type` 须等于该项 `voucher`，见下表），或 `workflow/approve`、`workflow/disagree`（`type=workflow`，请求体 `type` 须等于该项 `voucher`，写入分类 `(<voucher>, workflow)`，见下文），或 `arap/writeoff`、`arap/voucher`（`type=arap`，写入分类 `(arap, <op>)`，核销看请求体 `receipt.type`、制单看请求体 `type`，须等于该项 `voucher`，见下文）。`op=create`、`op=delete` 的路由是 `archives/create`、`archives/delete`，另须请求体的 `archive` 在该项 `archives` 里。
- `type=vouchers` 的登记表（API `readonly_voucher_ops.VOUCHER_OPS` 与桥 `ReadOnlyVoucherOps.Rows` 同一份）。一项只开放一对 (`op`, `voucher`)；要开几对就写几项，同一项不能列多个单据类型：

  | `op` | 路径 | `voucher` 可取 | 放行的写入分类 `(type, op)` | 另外的条件 |
  | --- | --- | --- | --- | --- |
  | `head_fix` | `vouchers/head_fix` | `dispatch`（可省） | `(dispatch, head_fix)` | — |
  | `so_defines` | `vouchers/so_defines` | `sale_order`（可省） | `(sale_order, so_defines)` | — |
  | `tax_fix` | `vouchers/tax_fix` | `sale_invoice`（可省） | `(sale_invoice, tax_fix)` | 只能写 `operators`；不连带放行 `update`、`verify` |
  | `create` | `vouchers/create` | `sale_order`、`other_out` | `(<voucher>, create)` | 预演同样放行；`other_out` 是无来源（来源库存）的其他出库单，新单未审核；每个单据类型各写一项，互不连带 |
  | `update` | `vouchers/update` | `sale_order`、`dispatch`、`sale_out` | `(<voucher>, update)` | 预演同样放行；桥另查只改未审核、无下游、不在审批中的单据（销售出库单另查未记账、没有开票）；放行按 (`op`, 单据类型)、不按字段、不按来源，因此已配置的 `dispatch` 修改例外同时覆盖单价 / 税率 / 折扣修改、表头扩展自定义项与带价新增行（`op=add`），`sale_out` 修改例外同时覆盖表头 / 表体扩展自定义项 `chdefineN` / `cbdefineN` 以及库存选项 `ST.bCanModifySaleoutWh` 开启时的换仓库 `cwhcode`；每个单据类型各写一项，互不连带；与 `change` 互不连带 |
  | `close` | `vouchers/close` | `sale_order` | `(sale_order, close)` | 只有 `action=close`；`open`（打开）不放行 |
  | `verify` | `vouchers/verify` | `sale_order`、`dispatch`、`sale_invoice`、`sale_out`、`other_out` | `(<voucher>, verify)`、`(<voucher>, unverify)` | 审核与弃审同开；每个单据类型各写一项（`sale_out`、`other_out` 的审核与新增、修改互不连带）；`action` 只能是 `verify` / `unverify`，销售发票的应收审核 `arap_verify` / `arap_unverify`（写入分类同记 verify）不放行，`sale_invoice` 这一项只开放复核、弃复 |
  | `arap_verify` | `vouchers/verify` | `sale_invoice`、`purchase_invoice` | `(<voucher>, verify)` | 发票应收 / 应付审核：`action` 只能是 `arap_verify`；弃审 `arap_unverify`、复核 `verify` / `unverify` 不放行；与 `verify`、`arap_unverify` 项互不连带 |
  | `arap_unverify` | `vouchers/verify` | `sale_invoice`、`purchase_invoice` | `(<voucher>, unverify)` | 发票应收 / 应付弃审：`action` 只能是 `arap_unverify`；审核 `arap_verify`、复核 `verify` / `unverify`、删除不放行；与 `arap_verify`、`verify`、`delete` 项互不连带 |
  | `generate` | `vouchers/generate` | `dispatch`、`sale_invoice`、`sale_out` | `(<voucher>, generate)` | 来源按单据类型：`dispatch` 的 `source_type` 省略或为 `sale_order`，`sale_invoice` 的省略或为 `dispatch`（单张 `id` + `lines` 或多张 `sources` 都算），`sale_out` 的省略或为 `dispatch`（新单未审核），参照退货单（含红字销售出库）、红冲蓝字发票不放行；其它来源不放行，显式 `null` 是 400（不等同于省略）；各项互不连带 |
  | `generate_return` | `vouchers/generate` | `sale_out` | `(sale_out, generate)` | 销售出库单参照退货单生成红字出库（新单未审核）：`source_type` 必须写 `sale_return`，省略（即参照发货单）或其它来源不放行；与 `generate` 项互不连带（`generate` + `sale_out` 仍不放行参照退货单） |
  | `delete` | `vouchers/delete` | `sale_order`、`dispatch`、`sale_out`、`sale_invoice` | `(<voucher>, delete)` | 预演（`dry_run`）同样放行（随事务回滚）；桥另查只删未审核、无下游单据、不在审批中的单据（销售订单另须未关闭；发货单只删蓝字；销售出库单只删未审核、来源为发货单或库存的，有发票行指向它时 409，不查审批流状态、交给 U8，红字出库同样放行；销售发票只删未复核、应收未审核、不在审批流的，蓝字已被红冲、复核后又弃复而已复核开票数量没有退回时 409，红字发票照删除路由的规则），否则照常 409；每个单据类型各写一项，互不连带（`sale_out`、`sale_invoice` 的删除与它的修改、审核、复核、应收弃审也互不连带：撤回已复核的发票须另配 `verify` + `sale_invoice` 先弃复，应收已审核的发票另配 `arap_unverify` + `sale_invoice` 先弃审，已制单的另配 `arap` 的 `voucher_delete`）；采购单据等其它单据的删除不放行 |
  | `change` | `vouchers/change` | `sale_order`、`dispatch`、`purchase_order` | `(<voucher>, change)` | 已审核单据变更；每个单据类型各写一项；与 `update` 互不连带 |

  请求体 `type` 必须与 `voucher` 完全相同（区分大小写）。`create` + `sale_order` 不放行发货单等其它单据的新增（含预演），也不放行 `vouchers/delete`（要删除须另配 `delete` 项）、`vouchers/lock`、专用审核路由 `sale-orders/verify`、`dispatches/verify` 或任何其它路径。`verify` + `dispatch` 是登记表里的合法一对，但只在配置里列出时才开放。`generate` + `sale_invoice` 不放行发货单生单，`generate` + `dispatch` 也不放行销售发票生单。`delete` + `sale_order` 不放行发货单删除，反之亦然，`delete` + `dispatch` 也不放行销售出库单删除，`delete` + `sale_invoice` 不放行其它单据的删除；删除项不放行新增、关闭、锁定、复核等其它路由。
- `type=workflow`（API `readonly_workflow_ops` 与桥 `ReadOnlyWorkflowOps` 同一份）：`op` 只收 `approve`（同意）、`disagree`（不同意），`voucher` 必填，只收 `qm_incoming_check`、`qm_product_check`、`qm_incoming_reject`、`qm_product_reject`，一项一对。路径必须恰好是 `workflow/<op>`，请求体 `type` 须与 `voucher` 完全相同，写入分类 `(<voucher>, workflow)`。`submit`、`withdraw`、`return`、`abandon`、`resubmit` 不能开放（写了启动失败），`approve` 与 `disagree` 互不连带。只有当前审批人能操作由 U8 自己保证，可配 `operators` 或 `callers`。
- `type=arap`（API `readonly_arap_ops` 与桥 `ReadOnlyArapOps` 同一份）：`op` 只收 `writeoff`（手工核销）、`voucher`（制单）、`writeoff_cancel`（应收侧取消核销）、`voucher_redo`（应收凭证重做）、`voucher_delete`（发票取消制单），`voucher` 必填，一项一对：

  | `op` | 路径 | `voucher` 可取 | 放行的写入分类 | 比较的请求体字段 |
  | --- | --- | --- | --- | --- |
  | `writeoff` | `arap/writeoff` | `ar_receipt`（收款单，应收侧）、`ap_payment`（付款单，应付侧） | `(arap, writeoff)` | `receipt.type` |
  | `voucher` | `arap/voucher` | `sale_invoice`、`ar_receipt`、`purchase_invoice`、`ap_payment` | `(arap, voucher)` | `type`；合并制单另要求 `ids` 每一项的 `type` 相同；带 `with_arap_verify: true`（只用于发票预演，预演事务里先调 U8 审核组件）时，还必须带 `dry_run: true`，且同一个请求（账套、操作员、已验签调用系统）对该单据类型单独发 `vouchers/verify` `action=arap_verify` 也会被某条 `type=vouchers`、`op=arap_verify` 项放行（两项一个按 `operators`、一个按 `callers` 也可以），两项都命中才放行，审计 `read_only_match` 记制单那项的种类；`with_arap_verify` 不是布尔不放行 |
  | `writeoff_cancel` | `arap/writeoff/cancel` | `ar_receipt`（应收侧） | `(arap, writeoff_cancel)` | `flag`，只认 `AR`；`AP`（付款核销的取消）、缺 `flag` 都不放行 |
  | `voucher_redo` | `arap/voucher/redo` | `sale_invoice` | `(arap, voucher_redo)` | `flag` 只认 `AR`，`type` 须等于 `voucher`；同一项同样放行带 `rebuild: true` 的原号整张重建（按当前制单规则重拼、不沿用原收入科目 / 摘要 / 附单据数并允许合并原逐行拆分的往来行，写入范围比仅改摘要 / 收入科目的普通重做更宽） |
  | `voucher_delete` | `arap/voucher/delete` | `sale_invoice`、`purchase_invoice` | `(arap, voucher_delete)` | `flag` 须与 `voucher` 同侧（`sale_invoice` → `AR`，`purchase_invoice` → `AP`），`type` 须等于 `voucher`；带 `with_arap_unverify: true` 时（正式与预演均适用）另须同一请求命中对应单据类型的 `type=vouchers`、`op=arap_unverify` 例外（两条规则均可按 `operators` 或 `callers`，审计 `read_only_match` 记取消制单那项）；`with_arap_unverify` 不是布尔不放行 |

  比较区分大小写；可以只开一侧、一种单据。自动核销 `arap/writeoff/auto`（写入分类同为 `(arap, writeoff)`，按路径挡住）、取消处理 `arap/process/cancel`、处理制单和其它 `arap/*` 路由不能开放（`op` 写别的启动失败）；`writeoff`、`voucher`、`writeoff_cancel`、`voucher_redo`、`voucher_delete` 五者互不连带、各自独立。取消核销只开放应收侧：`voucher` 只能写 `ar_receipt`，请求体 `flag` 为 `AP` 的取消仍 403，要开放付款核销的取消须改代码（目前不提供）。预演（`dry_run`）同样放行，带 `Idempotency-Key` 的重发同样判定。可配 `operators` 或 `callers`。
- `type` 只收 `archives`、`vouchers`、`workflow`、`arap`。`type=archives` 的 `op` 只收 `customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`、`create`、`delete`；`type=vouchers` 的 (`op`, `voucher`) 只收上表里的组合，路径必须恰好是上表的路径；`create`、`update`、`close`、`verify`、`arap_verify`、`arap_unverify`、`generate`、`generate_return`、`delete`、`change` 必须写 `voucher`，`head_fix`、`so_defines`、`tax_fix` 可省（写了须是表里那一种）；各项互不连带，要用哪个就配哪个。`voucher` 只用于 `type=vouchers`、`workflow`、`arap`。`archives` 只用于 `create`、`delete`，且这两项必须写：非空列表，每个档案种类须在代码里该 `op` 的可开放集合内：`create` 收 `district_class`、`customer`，`delete` 只收 `district_class`（地区分类走官方 EAI 组件，新增后可以删掉；客户 EAI 新增是 INSERT，不经清银行账号的 `diffedit`，但客户不开放删除，`delete` 列 `customer` 启动失败）；其它 `op`（含 `vouchers`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`）带 `archives` 启动失败。其它 `type`、未知键、账套不在只读名单里，API 启动失败。
- `customer_fields` 的例外按路由放行、不按键区分：同一项放行请求 `fields` 里白名单内的全部键（键表见 [客户字段](ref/archives/partners.md#customer-fields)），不能只开放其中几个键；需要限制时在调用方一侧限制。
- 回滚：`customer_address_add` 用 `customer_address_delete` 回滚（两个 `op` 要成对开放）；`customer_invoice_company_add` 用 `customer_invoice_company_delete` 回滚（同样成对开放），`customer_invoice_company`（设默认）对原默认行再调用一次；`create` 的 `customer` 没有删除可开，新增错的客户用 `customer_fields` 写 `end_date` 停用（`customer_fields` 要另开一项）；`vouchers/head_fix` 用把 `fields` 与 `expect` 对调的同一路由回滚（不需要另开）；`vouchers/so_defines` 同样用同一路由回滚（`fields` 写回原值、`expect` 换成刚写入的值；原值为空时该列无法写回空，本路由只写入、不清空，只能在 U8 里清）；`vouchers/tax_fix` 用同一路由回滚（`imoney` 写回原值、`expect.imoney` 换成刚写入的值）；发票的应收 / 应付弃审与取消制单可按需开放 `vouchers/arap_unverify` 与 `arap/voucher_delete`（或组合 `with_arap_unverify: true` 在同一事务内一步撤销）。
- 命中后仍走写入策略（若已配置）；预演（`dry_run`）也必须是同一路由、同一单据类型。写入策略要另外放行对应的 `(type, op)`：例如上表的销售订单新增、修改、关闭、审核、弃审和发货单生单，账套的 `allow` 需要 `{"type": "sale_order", "ops": ["create", "update", "close", "verify", "unverify"]}`、`{"type": "dispatch", "ops": ["generate"]}` 与销售发票的 `{"type": "sale_invoice", "ops": ["generate", "verify", "unverify"]}`（只列实际开放的那几个）；开放删除时销售订单、发货单的 `ops` 另加 `delete`；开放审批时加 `{"type": "qm_incoming_check", "ops": ["workflow"]}`（写入策略的 `workflow` 覆盖全部七个审批流操作，只读例外只放 approve / disagree）；开放手工核销时加 `{"type": "arap", "ops": ["writeoff"]}`（写入策略的 `writeoff` 同时覆盖自动核销，只读例外只放 `arap/writeoff`）；开放制单时加 `{"type": "arap", "ops": ["voucher"]}`（写入策略的 `voucher` 同时覆盖处理制单，只读例外只放 `arap/voucher`）；开放发票取消制单时加 `{"type": "arap", "ops": ["voucher_delete"]}`（带 `with_arap_unverify: true` 时另需放行 `(<type>, unverify)`）；开放税额拆分修正时加 `{"type": "sale_invoice", "ops": ["tax_fix"]}`；开放应收 / 应付审核或弃审时对应发票的 `ops` 加 `verify` / `unverify`。注意写入策略按 `(type, op)` 判定，`arap_verify` 同记 `verify`、`arap_unverify` 同记 `unverify`：只读例外的 `verify` 项挡住了应收审核与弃审（要另开 `arap_verify` / `arap_unverify` 项），可写账套上的写入策略不区分复核与应收审核。不匹配的写入（`archives/update`——包括客户，EAI 客户修改会清空开户银行与银行账号——、其它档案的新增和删除、客户删除、其它操作员、其它账套、不匹配的带键重发）仍 403 `account_read_only`。开放客户新增时写入策略的 `ops` 只加 `create`，不要加 `update`。
- 命中时审计字段 `read_only_exception` 为 true，`read_only_match` 记命中的是 `operator` 还是 `caller`（与 `outcome` 独立：成功时 `outcome` 也是 `read_only_exception`，桥返回错误或策略拒绝时 `outcome` 是错误码）。健康检查 `api_read_only_exceptions` 列出本服务摘要，`read_only_exceptions` 透传桥的摘要。
- 撤回：去掉 `U8CO_READONLY_EXCEPTIONS`（以及桥的 `readOnlyExceptions`）并重启，只读闸门恢复为「一律不能写」。
- 启动校验：`readOnlyExceptions` 里有一项不合规则（登记表之外的 `op`、该 `op` 下没有登记的 `voucher`、键写错等），桥整份配置无效、**服务起不来**（API 同样启动失败）。改配置前先在桥的机器上运行 `u8co-bridge.exe --check-config --root <运行目录>`：配置有效时打印各键（含 `read_only_exceptions` 摘要），无效时打印出错的项和原因并以非 0 退出；通过后再重启服务。新版本登记的组合（如 `other_out`、`generate_return`）要先升级桥和 API，再写配置。

**按调用系统放行（`callers`）。** 调用系统让各业务人员用自己的 U8 操作员（个人口令，受 U8 自己的功能权限和数据权限约束）录入单据时，人员变动不应每次都改只读例外：单据项、审批项（`type=workflow`）和应收应付项（`type=arap`）可以用 `callers`（API 信任项的 `name`，如 `app-a`）代替 `operators`。

| 键 | 说明 |
| --- | --- |
| `operators` | 按操作员放行。与 `callers` 恰好写一个，非空 |
| `callers` | 按调用系统放行：信任项 `name` 的数组（字母开头，字母、数字、`_`、`-`，1 到 63 个字符，逐字比较、区分大小写，不能重复，不能是 `sha256`）。只能用于 `type=vouchers` 且 `op` 是 `create`、`update`、`close`、`verify`、`arap_verify`、`arap_unverify`、`generate`、`generate_return`、`delete`、`change`（登记表里单据类型不固定的行，`voucher` 照样必填），`type=workflow` 的 `approve`、`disagree`，或 `type=arap` 的 `writeoff`、`voucher`、`writeoff_cancel`、`voucher_redo`、`voucher_delete`；档案项、`head_fix`、`so_defines`、`tax_fix` 只能写 `operators` |

- 两个键都写、都不写、`callers` 为空或用在不允许的项上，API 和桥都启动失败（不会悄悄放宽）。
- 命中：账套在 `accounts` 里、本次请求的**已验签信任项** `name` 在 `callers` 里，路由、请求体 `type`、`action`、生单来源（`type=arap` 为请求体 `receipt.type` 或 `type`）的规则与按操作员的项完全相同（上表）。这时任何操作员都放行该对；操作员仍用自己的口令登录 U8、受 U8 权限约束，也仍受该信任项自己的 `operators.allow` / `deny` 约束（在只读闸门之前判定），写入策略照常判定。谁能写由调用系统的权限和个人 U8 账号决定，不由 U8 CO 的配置决定。
- 信任项 `name` 在信任文件和环境变量项之间必须唯一（见上文「OIDC 信任配置」的 `name`），否则 API 启动失败：同名的另一个信任项不会继承 `callers` 放行。
- API 和桥比较的是同一个值：验过签的令牌所属信任项的 `name`。API 在写路由上把它作为单独的请求体字段 `caller_trust` 发给桥（1 到 63 个字符，写法同信任项 `name`），与 `caller`（「信任项:客户端[:sub]」，幂等记录和审计 `caller` 用，超过 200 字符或含控制字符时换成 `sha256:<摘要>`）互不影响：客户端标识或 `sub` 再长，`caller_trust` 也不变，两边结论一致。两个字段都由 API 按验过签的令牌生成（请求体带这两个键 API 照旧拒绝），整个请求体在 HMAC 签名里（`X-U8co-Sig` 覆盖请求体的 SHA-256），没有共享密钥改不了。`caller_trust` 不进幂等的业务摘要和存储键。桥上不带 `caller_trust`（直连桥、旧版 API）一律不命中 `callers` 项；带了但不合写法 400 `bad_request`。注意：桥只能证明请求来自持共享密钥的一方，桥密钥只给 API。
- 同一请求同时命中按操作员和按调用系统的项时记 `operator`。审计 `read_only_match`：API 审计行为 `operator` / `caller` / `null`，桥审计行命中时写 `operator` / `caller`。健康检查摘要按调用系统的项列 `callers`、不列 `operators`。
- 升级与回滚顺序：旧版桥和 API 遇到未知键 `callers` 启动失败，旧版桥也不认 `caller_trust`（新版 API 的每个写请求会 400「含未知字段」）。因此**先升桥，再升 API，最后改配置（先在写入策略补新操作词，再写只读例外项）**；回滚按相反顺序（先删配置，再回退 API，最后回退桥）。`type=workflow`、`type=arap` 项同理：旧版不认这个 `type`，启动失败，桥与 API 都升级后再写；`tax_fix`、`arap_verify`、`arap_unverify` 和 `type=arap` 的 `voucher`、`writeoff_cancel`、`voucher_redo`、`voucher_delete` 也一样，旧版不认，先升级桥与 API 再写配置。

### 第二级写入

第二级写入复现 U8 界面执行的 SQL（已在测试账套上与 U8 界面执行的 SQL 实测核对），U8 本身没有可调用的组件来完成这些操作。路由清单和风险说明见 [已知限制](limitations.md)「写入分级」。开放条件（含预演；一般在登录 U8 之前判定，任务出队后再判一次。`arap/voucher/delete` 要读出凭证才知道是不是汇兑损益、坏账、应付票据的处理凭证，这一步在登录 U8 之后、事务里任何写入之前判定）：

1. 桥 `config.json` 的 `enableReplicatedWrites` 为 `true`，否则 403 `feature_disabled`（消息以「第二级写入未开启：」开头，后接路由的原文）。
2. 账套在桥的 `testAccounts` 中，否则 403 `test_account_only`。

这两项只在桥上配置，API 不另设开关。健康检查和 `meta` 的 `replicated_writes` 报告开关状态，`/v1/co/health` 透传缺省桥和各分流桥的值。

第二级写入面向测试账套。其他账套不要加入 `testAccounts`；这类操作在其他账套上请在 U8 客户端完成。写入策略与写入分级是「与」的关系：策略放行全部（`"type": "*", "ops": ["*"]`）也不能打开第二级写入。

### 写入策略

**启用。**

- 桥：`config.json` 增加 `writePolicyFile`，值为策略文件路径（相对路径按运行目录解析，必须位于运行目录之下）。增加该键须重启一次桥，之后修改策略文件不必重启。
- API：环境变量 `U8CO_WRITE_POLICY_FILE` 指向同一份 JSON。
- 两侧都不配置时没有策略，写入只受其他闸门约束。

配置后必须有一份有效的文件：启动时文件不存在、内容无效，或运行中文件被删除，所有写入（含预演）一律返回 503 `write_policy_unavailable`「写入策略不可用」；读路由不受影响。这是有意的「失效即拒写」。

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
- 键名、`type`、`ops` 区分大小写；操作员编码不区分。字符串去掉首尾空白，可选字符串去掉空白后为空按未写处理。
- API 一侧文件不超过 1 MiB。

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `version` | 必填 | 整数 `1`（写 `1.0`、`"1"` 都无效） |
| `reloadSeconds` | 2 | 重读文件的间隔（秒），1 到 3600 |
| `freeze.global` | `false` | 冻结全部账套的写入 |
| `freeze.accounts` | `[]` | 冻结这些账套（三位数字）的写入 |
| `freeze.reason` | 无 | 冻结原因，附在错误消息后：「写入已冻结：月末结账」 |
| `windows` | 无（不限时段） | 只在这些时段内可写。每项 `{days, start, end}` 都必填：`days` 为 ISO 星期（1 为星期一，7 为星期日），写成 `1-5`、`1,3,5`、`1-3,6`，不带空格，范围不能反写；`start`、`end` 为 `HH:MM`（00:00 到 23:59），含 `start`、不含 `end`，`end` 必须晚于 `start`（不支持跨午夜）；多个时段任一命中即可。不限时段时删除该键，写成空数组无效 |
| `denyDates` | `[]` | `yyyy-MM-dd`，这些日期全天不可写（不论是否有 `windows`） |
| `license.maxConcurrentLogins` | 0（不限） | 桥进程中同时存在的 U8 登录上限，0 到 64。只在桥上生效 |
| `license.holdWritesWhen` | `[]` | 许可状态为其中之一时暂停写入，取值 `near`、`full`、`unknown`。只在桥上生效 |
| `defaults` | 全 0 | 各账套的缺省上限：`writesPerMinute`（0 到 100000）、`writesPerDay`（0 到 10000000）、`maxLines`（0 到 100000）为整数，`maxAmount` 可带小数（0 到 1 万亿）。0 表示不限 |
| `unlisted` | `"deny"` | `accounts` 中未列出的账套：`"deny"` 一律不放行，`"allow"` 放行全部写入（测试环境，或只用跨月检查的站点，见下文「跨月检查」） |
| `accounts.<账套>.operators` | 无 | `{allow: [], deny: []}`：`deny` 优先；`allow` 为空表示任何操作员都可以，不为空时只有名单中的操作员可写 |
| `accounts.<账套>.quotas` | 同 `defaults` | 按键覆盖 `defaults`，未写的键沿用 `defaults` |
| `accounts.<账套>.allow` | `[]` | 放行规则 `{type, ops}`。`type` 为单据类型或路由族（见下表），或 `"*"`；`ops` 为非空数组，取值为下文的操作词或 `"*"`。一条规则的 `type` 相同（或为 `"*"`）且 `ops` 含本次操作（或含 `"*"`）即放行。列出了账套却没写 `allow`，等于不放行任何写入 |
| `sameMonth` | 无（不检查） | 跨月检查 `{rules: [{acc, type, op, mode}]}`，见下文「跨月检查」 |

测试环境放行全部写入的写法：`{"version": 1, "unlisted": "allow"}`。只用跨月检查、其余不加限制的写法见下文「跨月检查」。

**操作词与分类。** 每个写请求先归为（`type`，`op`）再按规则匹配。`op` 只有：`create`、`update`、`delete`、`verify`、`unverify`、`close`、`open`、`generate`、`lock`、`unlock`、`workflow`、`writeoff`、`voucher`、`post`、`process`、`other`、`copy`、`person_operator`、`position_clear`、`change`、`cash_flow`、`compact`、`options`、`estimate_cost`、`writeoff_cancel`、`voucher_redo`、`voucher_delete`。

| 路由 | `type` | `op` |
| --- | --- | --- |
| `vouchers/create`、`update`、`delete`、`generate` | 请求体的 `type` | 同路由名 |
| `vouchers/verify` | 请求体的 `type` | `action`：`verify`、`arap_verify` → `verify`；`unverify`、`arap_unverify` → `unverify` |
| `vouchers/close` | 请求体的 `type` | `close` / `open` |
| `vouchers/lock` | 请求体的 `type` | `lock` / `unlock` |
| `vouchers/position_clear` | 请求体的 `type` | `position_clear`（单列：放行 `update`、`delete` 不连带放行取消货位） |
| `vouchers/change` | 请求体的 `type` | `change`（单列：放行 `update` 不连带放行变更） |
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
| `archives/person_operator` | `archives` | `person_operator`（单列：放行 `update` 不连带放行人员对应操作员） |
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

- 取消核销（`arap/writeoff/cancel`）是独立的 `writeoff_cancel`：放行 `writeoff`、`other` 都不连带放行它，要开放须单独写 `writeoff_cancel`（`ops: ["*"]` 照旧包含）。升级后，原先靠 `other` 放行取消核销的账套策略不再放行它，须补一条 `{"type": "arap", "ops": ["writeoff_cancel"]}`。
- 应收凭证重做（`arap/voucher/redo`）是独立的 `voucher_redo`：放行 `voucher` 不连带放行它，要开放须单独写 `voucher_redo`（`ops: ["*"]` 照旧包含）。
- 取消制单（`arap/voucher/delete`）是独立的 `voucher_delete`：放行 `voucher`、`other` 都不连带放行它，要开放须单独写 `voucher_delete`（`ops: ["*"]` 照旧包含）。升级后，原先靠 `other` 放行取消制单的账套策略不再放行它，须补一条 `{"type": "arap", "ops": ["voucher_delete"]}`。请求带 `with_arap_unverify: true` 时另须同时放行对应发票类型的 `unverify`（`sale_invoice` 或 `purchase_invoice`）。
- 其余取消（取消处理、取消汇兑损益、取消记账、存货核算取消制单等）一律为 `other`：放行 `process`、`post`、`voucher` 不连带放行对应的取消。
- `action` 写错或缺少时也记为 `other`，因此这类请求可能在 `action` 校验之前先被策略 403（规则未放行 `other` 时）。
- `type` 按请求体中的原样比较。
- 规则中含通配（`"type": "*"` 或 `"ops": ["*"]`）的账套，会放行该账套全部第一级写入（包括采购手工结算、货位调整单、到货单关闭打开等），开通前逐项确认。

**跨月检查（sameMonth）。** U8 的应收、存货期间按审核、记账时的登录日期取：登录日期与单据日期不在同一个月时，审核会把单据记进别的期间。`sameMonth` 让接口按规则拒绝或提示这类写入。不写这一段时不检查，与以前完全相同。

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
| `type` | 有单据日期的类型：`sale_order`、`dispatch`、`sale_return`、`sale_invoice`、`sale_out`、`purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`transfer`、`ar_receipt`、`ar_bill`、`ar_refund`，以及应付一侧的 `purchase_invoice`、`ap_payment`、`ap_bill`、`ap_refund`。不能写 `"*"` |
| `op` | `"*"` 或上文的操作词 |
| `mode` | `off`（不检查）、`warn`（照常执行，桥的审计行 `policy` 记 `cross_month_warn`，另记审计事件 `cross_month_warn`）、`block`（409 `cross_month`） |

- 取哪一行：只看 `type` 相同的行，最具体的一行生效：写了账套号的优先于 `"*"`，其次写了操作的优先于 `"*"`。没有匹配的行按 `off`。同一 (`acc`, `type`, `op`) 写两行，整份文件无效（与其他错误一样保留上一份有效策略）。
- 登录日期是请求的 `date`（缺省为 `U8CO_TIMEZONE` 的今天），即桥登录 U8 用的日期。
- 单据日期：请求体 `head` 里的表头日期（`dDate`；`transfer` 为 `dTVDate`；收付款单、应收应付单为 `dVouchDate`；采购发票为 `dPBVDate`；键名不区分大小写，去首尾空白后取 `yyyy-MM-dd`）。没给或为空时 U8 用登录日期，不检查；给了但不是日期（如 `2026/11/30`）且该行不是 `off` 时 400 `bad_request`，`field` 为 `head.<键>`。新增、生单只看 `head`；其余操作（修改、删除、审核、弃审、应收审核 `arap_verify`、关闭、变更、表头修正、税额修正、取消货位、锁定等）由桥在登录后按单据主键读表头里存的日期，请求体另带了新日期（修改、变更）时两个日期都要与登录日期同月，把单据改到别的月同样拦下；确需改月份时由管理员临时把该行改为 `warn` 或 `off`。
- 制单 `arap/voucher` 按来源单据的 `type`（如 `sale_invoice`、`ar_receipt`）和 `op` `voucher` 取规则，合并制单逐张检查；凭证重做 `arap/voucher/redo` 按凭证引用的来源单据类型（全部 8 类 AR/AP 单据），`op` 为 `voucher_redo`。核销（`arap/writeoff*`）不是单据类型，不检查。
- 判定位置：桥在登录之后、执行之前（所有写路由都经过，含预演）；API 在调桥之前只看请求体 `head` 的日期（不同月且为 `block` 时 409，不是日期时 400），已有单据存的日期 API 读不到。带 `Idempotency-Key` 的请求 API 不提前判断，交给桥在幂等重放之后判断：丢了响应的重试（例如第二天不带 `date` 重发）照样拿到原结果，不会被 409 挡下后另写一张。
- 不检查的写入：`arap/process/voucher`（处理制单，没有来源单据）、`ia/voucher`（存货核算制单）、核销；制单带 `with_arap_verify` 时先做的应收审核只在预演里模拟，按制单这一次（`op` `voucher`）判断，不另按 `verify` 判断。
- 凭证重做的 `repair`（补完上次中断的重做）同样按凭证引用的发票检查：发票与此刻不同月、规则为 `block` 时，须用发票所在月份的登录日期重发。
- 拒绝时 409 `cross_month`「登录日期与单据日期不在同一个月」，`detail` 为 `{type, op, doc_date, login_date}`（`yyyy-MM-dd`）；一次涉及多张单据时是第一张不同月的单据，另带 `id`。预演同样拒绝。

只用跨月检查、不加其他限制的最小文件（没有冻结、时段、放行规则、限额、许可保护）：

```json
{
  "version": 1,
  "unlisted": "allow",
  "sameMonth": { "rules": [ { "acc": "*", "type": "dispatch", "op": "*", "mode": "block" } ] }
}
```

这样的文件除跨月检查外不改变任何写入的结果。和其他策略文件一样，配置后文件缺失或无效时写入全部拒绝；桥仍按账套记写入次数（`write-quota.json`），只是不限额。

**判定顺序与错误码。** API 在调桥之前、桥在解密口令之前（登录前）各判定一次；桥在任务出队后按当时的策略再判定一次，排队期间生效的冻结、时段变化在此拦截。以最先不通过的一步为准：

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

- 预演（`dry_run`）同样经过第 1–7 步；第 8 步对预演只检查不计数（已满时同样 429）。
- 第 4、5 步：未列出、按 `unlisted: "allow"` 放行的账套不查操作员名单。
- 第 6 步的行数只对 `create`、`update`、`generate` 计，按请求体 `lines` 数组的元素个数：不带 `lines` 的整单生单不受限，`gl/vouchers/reverse`、`gl/vouchers/copy` 也不带行。
- 第 6 步的金额只对 `ar_receipt`、`ap_payment`、`ar_refund`、`ap_refund` 的 `create`、`update` 计：本次请求各行合计（每行取本币 `iamt`，没有时取原币 `iamt_f` × 表头 `iexchrate`，未给汇率按 1），取绝对值比较；没有一行带金额（例如只改表头）时不检查。数字按写入时相同的规则解析（允许指数写法，如 `6e6`）。配置了 `maxAmount` 时以下情况一律按超限 400：金额或汇率无法解析、类型不对；同一字段有只差大小写的两个键；超出数值范围；修改时某行只给 `iamt_f` 而未给 `iamt`（外币修改须连同本币一起给）。
- 金额上限不覆盖：`notes/create`（生成收款单）、坏账收回（`arap/bad_debt` 生成收款单）、期初单据 `openings/arap`、全部参照生单。上限只按本次请求中的行计，不含单据上未改动的行。
- 503 和 429 可以重试（API 的 `Retry-After`：`write_policy_unavailable`、`u8_license_hold` 30 秒，`write_frozen`、`write_window` 300 秒，`write_quota` 取桥给出的秒数，没有时 60 秒；桥本身不发 `Retry-After` 头，只在 `detail.retry_after_seconds` 中给出）；403、400、409 `cross_month` 不要原样重试（`cross_month` 换成单据所在月份的登录日期，或调整策略）。这些错误都保证没有写入，不占幂等键（桥在登录后拒绝的 `cross_month` 也放掉幂等台账里本请求占的键），同一个 `Idempotency-Key` 可以再次使用。
- 带幂等键的重放同样经过第 1–6 步；被拒绝时不登记该键。

**重载。** 桥每隔 `reloadSeconds`（尚无有效策略时每 2 秒）读取一次文件，按内容的 SHA-256 判断是否变化（不看修改时间和长度）：

- 内容有效：整份换为新策略，审计事件 `write_policy_loaded`，健康检查 `state` 为 `ok`。
- 内容无效：保留上一份有效策略继续判定，审计事件 `write_policy_invalid`（带原因），`state` 为 `invalid`。启动时即无效则没有可用策略，写入全部拒绝。
- 文件被删除：不再有可用策略，写入全部拒绝，审计事件 `write_policy_missing`，`state` 为 `missing`。
- 读取出错（权限、占用）：状态不变，下一轮再读。启动时文件存在但无法读取，`state` 显示 `missing`。

API 没有后台线程：判定或健康检查时距上次读取已过 `reloadSeconds` 即重读，规则相同，日志写入 `u8co.api`。修改文件时先写临时文件再改名替换，不要在原文件上就地编辑。

**时区。** 桥按 Windows 本机时间判断 `windows`、`denyDates`；API 按 `U8CO_TIMEZONE`。两侧须指同一时区。

**限额（只在桥上）。** 按账套计已提交的写入：非预演，且结果为 2xx 或 504 `outcome_unknown`（可能已写入 U8，从严计入）。出队时先占一个名额，结束时成功的转为已提交、其余退回；在途写入也计入上限，同一账套并行写入不会超额。

- 每分钟：滑动 60 秒窗口，只在内存中，重启清零。
- 每天：按桥的本地日历日，保存在审计目录下的 `write-quota.json`（`{"date": "yyyy-MM-dd", "counts": {"801": 12}}`，临时文件加改名写入），重启后当天继续累计；未配置审计目录时不落盘。文件损坏时从零开始并记 `write_quota_load_failed`。
- 429 的 `retry_after_seconds`：日限额到本地午夜；分钟限额到窗口中最早一笔满 60 秒（至少 1 秒）；名额全被在途写入占用时 5 秒。
- 幂等重放不入队，不计数。

**许可保护（只在桥上）。**

- `holdWritesWhen`：桥的许可状态（`ok` / `near` / `full` / `unknown`，同健康检查的 `license`）在列表中时暂停写入，503 `u8_license_full`。出队时对所有写入判定一次（含复用缓存登录的），新登录时对写路由再判定一次；读路由不受影响。写了 `unknown` 时，桥尚未采到许可数据即会暂停全部写入。
- `maxConcurrentLogins`：本进程同时存在的 U8 登录（含 `loginReuse` 保留的闲置登录）达到上限时，新登录（读写都计）返回 503 `u8_license_hold`。到达上限时桥先关闭本线程闲置的缓存登录再判定一次；仍不够时让所有线程在下一次空闲清理时关闭此前放回的闲置登录，本次请求仍返回 503。复用缓存中的登录不算新登录；同一请求内的嵌套登录（库存期初按启用日期另登录一次）不另计。U8 许可按「工作站 × 子系统」计点，同一台机器多次登录不多占点；该上限保护的是本机进程和 `UA_TaskLog` 登记，不是许可总数。
- `--check-config` 在 `maxConcurrentLogins` 小于 2，或开启 `loginReuse` 而上限不大于 `staWorkers` 时给出警告：前者在读写并发时会频繁 503，后者各写线程缓存的闲置登录会占满名额。

### 按账套串行写入

`serializeWrites`：

- `true`（缺省）：全局写闸门 `u8:write`，整个桥一次一笔写入。
- `"account"`：闸门按账套 `u8:write:<账套>`，同一账套一次一笔，不同账套并行。多个账套同时日常读写时可用它缩短排队。
- `false`：只按单据锁排程。

`"account"` 只串行同一账套的写入。`UFSystem` 中由所有账套共用的部分在不同账套之间不串行：审批流终审后的孤儿任务清理（`UA_Task` / `UA_TaskLog`）、审批流和许可的任务登记。同一账套上并行写入曾观察到 U8 组件中的写线程一起卡住，因此缺省仍为全局串行。跨账套并行须先在测试账套上实测（含两个账套同时做审批流终审），再开启。

### 审计和健康检查

- 桥的审计行包含 `caller`（API 送来的调用方标识 `<信任项名>:<客户端>`，过长或含控制字符时换成哈希；只读例外的 `callers` 项不看它，看单独发来的 `caller_trust`）、`op`（分类后的操作，读路由为空）、`policy`（策略第 1–6 步的结果：`allow` 或拒绝的错误码；只读账套为 `account_read_only`；未配置策略为空；跨月检查拒绝时为 `cross_month`，`warn` 放行时为 `cross_month_warn`）。限额、许可的拒绝记在 `outcome` 和消息中，`policy` 仍为 `allow`。
- API 的审计行包含 `type`（单据类型或路由族）、`op`、`outcome`（桥成功为 `ok`，否则为桥或 API 策略的错误码）。
- 健康检查的 `write_policy`：未配置时 `{"state": "off"}`；配置后 `{state, version, loaded_at, freeze: {global, accounts}, window_open}`，策略里有 `sameMonth` 时另有 `same_month: {hash, rules}`（`hash` 是解析后的 `sameMonth` 段按键排序、无空白的规范 JSON 的 SHA-256 十六进制，桥与 API 对同一份文件算出的值相同，可用来核对两侧和调用方的配置是否一致；`rules` 是文件里的各行，不含 `comment`），`state` 为 `ok` / `invalid` / `missing`，`loaded_at` 为 UTC，`window_open` 已计入 `denyDates`。API 的 `/v1/co/health` 透传缺省桥（顶层）和各分流桥（`routes[].write_policy`）的值，另给出 API 自身的 `api_write_policy`。
- `--check-config` 打印策略文件的路径和状态（未配置 / 文件不存在 / 有效：版本、冻结、此刻是否可写 / 无效：原因）、`serializeWrites`、`enableReplicatedWrites`、`testAccounts`、`readOnlyAccounts` 的取值。

监控建议：健康检查 `write_policy.state` 不是 `ok`、`window_open` 在工作时间为 `false`、`freeze` 非预期、`replicated_writes` 在面向非测试账套的桥上为 `true`，或审计中出现 `write_policy_invalid`、`write_policy_missing`、`outcome_unknown`、`write_quota`，都应告警。

### 预演检查清单

在与目标环境同版本 U8、同样账套选项的测试账套上，按拟定配置完整执行一遍。多账套并行写入时，在同等数量的测试账套上预演。

- [ ] 预演使用独立的桥实例：`allowedAccounts` 只有预演用的测试账套，`enableReplicatedWrites` 为 `false`、`testAccounts` 为空（第二级写入必须返回 403）。
- [ ] `writePolicyFile` 指向策略草案：`unlisted: "deny"`；每个账套的 `allow` 只列实际需要的写入（未确认的账套写 `"allow": []`）；`windows`、`denyDates`、`defaults`、`quotas`、`maxAmount` 按拟定值。
- [ ] API 的 `U8CO_WRITE_POLICY_FILE` 指向同一份内容，`U8CO_TIMEZONE` 与桥所在机器一致；`U8CO_ACCOUNTS` 只有预演用的测试账套，不含待开放的账套。
- [ ] `loginReuse`、`serializeWrites`、`license.maxConcurrentLogins`、`holdWritesWhen` 按拟定值；`--check-config` 没有警告。
- [ ] 调用方的实际业务流程用预演（`dry_run`）走一遍，确认每一步都被放行、未列出的写入返回 403；第二级写入返回 403 `feature_disabled`。
- [ ] 冻结演练：写 `freeze.accounts`，确认写入返回 503 `write_frozen`、读路由正常、在途写入照常完成；解冻后恢复。
- [ ] 无效文件演练：写入带未知键的文件，确认 `state` 变为 `invalid`、旧策略照常生效、审计有 `write_policy_invalid`；改回后 `state` 回到 `ok`。
- [ ] 限额演练：把 `writesPerMinute` 调小，确认 429 带 `Retry-After`，同一幂等键等待后重发能成功。
- [ ] 审计：写入行有 `caller`、`operator`、`acc`、`type`、`op`、`policy`、`outcome`；监控能收到上一节的告警。
- [ ] 若开启 `serializeWrites: "account"`，在多个测试账套上并行写入（含审批流终审），确认没有卡住、没有孤儿任务残留。
- [ ] 预演结束后，测试账套的策略恢复为测试用配置，或按需保留。

### 开放检查清单

每次只开放一个账套，确认稳定后再开放下一个。

- [ ] 预演检查清单全部通过，使用的是同一份策略草案。
- [ ] 策略中该账套的 `allow` 已由业务负责人确认；首批只放行最常用、最容易核对的写入（例如订单新增、审核），不使用 `"*"`。
- [ ] 调用方使用的 U8 操作员只有所需的功能权限、数据权限和字段权限，不使用账套主管；需要时用 `operators.allow` 限定操作员。
- [ ] 待开放的账套不在任何桥的 `testAccounts` 中，该桥的 `enableReplicatedWrites` 为 `false`。
- [ ] 只读账套已列入 `readOnlyAccounts` 和 `U8CO_READONLY_ACCOUNTS`。若用只读例外做窄开放：`U8CO_READONLY_EXCEPTIONS` 与桥 `readOnlyExceptions` 内容相同；撤回为去掉该配置并重启。
- [ ] 桥：`allowedAccounts` 加入该账套（重启桥），`writePolicyFile` 已配置且健康检查 `write_policy.state` 为 `ok`；API：`U8CO_ACCOUNTS`、令牌的账套声明、信任项的 `accounts`、按账套分流的桥配置（如有）加入该账套，API 的策略文件同步。
- [ ] 先把该账套写入 `freeze.accounts`，确认读路由和健康检查正常，再在约定时间解冻。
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

调用统计命令（`stats usage`、`stats candidates`）调的是 API 服务而不是桥，不需要上面几项：

| 设置 | 来源（按优先级） |
| --- | --- |
| API 地址 | `--api-url`，然后环境变量 `U8CO_API_URL`。除本机回环地址外必须是 https |
| 访问令牌 | `--token-file`，然后 `U8CO_API_TOKEN_FILE` 指向的文件（权限要求同密钥文件），然后环境变量 `U8CO_API_TOKEN`。不接受命令行参数 |

令牌须来自信任项设置了 `stats: true` 的调用方，且带读或写权限。

## 5. 本地 MCP 服务 `mcp.json`

`mcp/` 中的 `u8co-mcp` 运行在使用者自己的电脑上，由 AI 客户端（Claude Code、Claude Desktop、Cursor 等）以子进程启动，经 HTTPS 调用 API 服务（`/v1/co/*`）。安装和各客户端的接入见 [MCP](mcp.md)。

配置文件缺省为 `~/.config/u8co/mcp.json`，可用环境变量 `U8CO_MCP_CONFIG` 更换位置，样例在 `mcp/mcp.example.json`。配置文件中不放任何密钥，只写密钥文件的路径；不要把真实配置提交到仓库。

```json
{"base_url": "https://u8co.example.com",
 "token": {"type": "client_credentials", "token_url": "https://auth.example.com/oauth/token",
           "client_id": "mcp-client", "client_secret_file": "~/.config/u8co/mcp-client-secret", "scope": "openid"},
 "u8": {"acc": "801", "year": "2026", "operator": "op001", "password_file": "~/.config/u8co/mcp-u8-password"},
 "read_only": false, "timeout_s": 90, "long_timeout_s": 1000, "ca_file": null}
```

| 键 | 说明 |
| --- | --- |
| `base_url` | 必填。API 服务的地址，不带 `/v1/co`。必须是 `https://`，只有本机回环地址（`localhost`、`127.0.0.1`）可以用 `http://`；不能带用户名、口令、查询串 |
| `token` | 必填。Bearer 令牌的来源，`type` 见下表 |
| `u8.acc`、`u8.operator` | 必填（`token.type` 为 `incoming` 时整个 `u8` 段可以省略）。三位账套号和 U8 操作员编码，注入到每个请求体中 |
| `u8.year` | 可选，四位账套库年度；省略时由 API 按登录日期取 |
| `u8.password_file` | U8 操作员口令文件。也可改用环境变量 `U8CO_MCP_PASSWORD`（优先；只用于 `u8` 段，`identities` 各项必须写口令文件） |
| `u8.name` | 可选，缺省身份的名称，缺省 `default`。规则见「`identities`」 |
| `u8.label` | 可选，身份说明，不超过 32 个字符、不含控制字符，列在工具参数 `as` 的说明里 |
| `u8.read_only` | 可选，缺省 `false`。`true` 时缺省身份不能调写路由（调用返回 `read_only`） |
| `identities` | 可选，其余 U8 身份，1 到 15 项（连同 `u8` 最多 16 个），须同时有 `u8`（缺省身份），`token.type` 为 `incoming` 时不能配置。见下表 |
| `read_only` | 缺省 `false`。`true` 时不提供写工具 `u8_write`，调用也被拒绝。只读场景建议同时使用只读令牌 |
| `timeout_s` | 调用 API 的超时秒数，1 到 600，缺省 90（须大于桥的 75 秒）。`reports/uap/run` 不低于 180 秒 |
| `long_timeout_s` | 长时操作调用 API 的超时秒数（`ia/post`、`ia/period_end`，以及 `module` 为 `ia` 或 `through` 为 `true` 的 `periods/close`）。不小于 `timeout_s`、不大于 7300；不写时取 1000 与 `timeout_s` 中的较大者。桥对这几条路由等 `iaCommandSeconds` + 60 秒（缺省 960，最多 7260），API 的 `U8CO_BRIDGE_LONG_TIMEOUT` 也须相应放长 |
| `ca_file` | 可选，自签证书时的 CA 文件（PEM）。TLS 证书校验始终开启 |
| `allow_insecure_http` | 缺省 `false`。`true` 时 `base_url` 可以使用非回环地址的 `http://`（例如 HTTP 方式与 API 同在一个容器网络：`http://u8co-api:8080`）。只能与 `token.type: incoming` 一起使用，其他令牌类型设置后启动失败；只放宽 `base_url`，`token_url` 仍须 `https://` |
| `http` | 可选，HTTP 方式（见下文）。`enabled`（缺省 `false`，`true` 时不加 `--http` 也以 HTTP 方式运行）、`host`（缺省 `127.0.0.1`）、`port`（缺省 `8095`）、`path`（缺省 `/mcp`）、`user_header`（缺省 `X-U8co-User`，与 API 的 `U8CO_USER_HEADER` 一致）、`allowed_origins`（缺省空：带 `Origin` 头的请求一律 403；浏览器直连时列出允许的来源，如 `https://chat.example.com`）。命令行 `--host`、`--port` 覆盖这里的值 |
| `person_proxy` | 可选，仅 `token.type` 为 `incoming` 时可配（其余方式配置了启动失败）：身份绑定服务，见下文「HTTP 方式」；配置了 `mgmt` 时必填 |
| `mgmt` | 可选，经营管理查询（`u8_mgmt_*` 工具）。`accounts`（必填，1 到 12 项）：各账套的只读登录 `{acc, operator, password_file}`，账套不能重复，每个账套的口令放在各自的口令文件中；`claim`：令牌中表示经营管理权限的声明名，缺省 `u8co_mgmt`，须与 API 信任项的 `mgmt_claim` 一致（API 一侧没有缺省值，须显式配置同一名称）；`scope`：可选，表示经营管理权限的 scope 值，须与 API 信任项的 `mgmt_scope` 一致（字母或下划线开头，只含字母、数字和 `_.:/-`）；`accounts_claim`：令牌中列出可用账套的声明名，缺省 `u8co_accs`，须与 API 信任项的 `accounts_claim` 一致，工具未给 `accounts` 时只取配置中声明里有的账套（令牌没有该声明时取全部，交由 API 判断；都不在声明中时工具报 `bad_arguments`），写空串 `""` 表示不看；`enabled`：缺省 `true`。只有 `enabled` 为 `true`，且当前令牌（JWT）载荷中该声明为 `true` 或配置了 `scope` 而令牌的 `scope` / `scp` 含该值时，才列出这些工具；本服务只解码载荷、不验签，API 仍按信任配置校验。`mgmt.person_proxy` 已移到顶层 `person_proxy`，仍写在 `mgmt` 里启动报错「mgmt.person_proxy 已移到顶层 person_proxy」；`incoming` 方式下 `accounts` 各项只写 `{acc}`，写了 `operator` 或 `password_file` 即启动失败；`u8.password_file` 和环境变量 `U8CO_MCP_PASSWORD` 在 `incoming` 方式下同样不允许 |

| `token.type` | 键 | 行为 |
| --- | --- | --- |
| `client_credentials` | `token_url`、`client_id`、`client_secret_file`（必填），`scope`（可选） | 向身份提供方的令牌端点用 client credentials 换取令牌，缓存到过期前 60 秒；API 回 401 时丢弃缓存重取一次。`token_url` 的地址规则同 `base_url` |
| `file` | `path` | 每次调用重新读取该文件（由外部工具负责刷新令牌） |
| `env` | `name` | 每次调用读取该环境变量 |
| `incoming` | 无 | 只用于 HTTP 方式：每个 HTTP 请求的 `Authorization: Bearer` 令牌原样转给 API。本服务不持有客户端密钥，不缓存、不刷新令牌 |

| `identities` 各项的键 | 说明 |
| --- | --- |
| `name` | 必填。身份名称，`^[a-z][a-z0-9_-]{0,31}$`，在 `u8` 和全部 `identities` 中不能重复；工具参数 `as` 取这个值 |
| `label` | 可选，说明，规则同 `u8.label` |
| `acc`、`operator` | 必填。三位账套号和 U8 操作员编码 |
| `year` | 可选，四位账套库年度，规则同 `u8.year` |
| `password_file` | 必填。该操作员的口令文件 |
| `read_only` | 可选，缺省 `false`。`true` 时该身份不能调写路由 |

不认识的键、名称重复、两个身份的账套、操作员、年度都相同，均启动失败（错误里只有键路径，没有密钥内容）。工具选身份的方式、只读和审计见 [MCP](mcp.md)「多个 U8 身份」；建议 API 信任项的 `operators.allow` 只写配置的这些操作员（第 2 节「OIDC 信任配置」）。

- 密钥文件（客户端密钥、令牌文件、U8 口令文件）必须是普通文件，不给属组和其他用户任何权限（`chmod 600`），内容去掉首尾空白后不能为空，否则启动或调用时报错（错误中只有路径，没有内容）。路径中的 `~` 会展开。
- 登录日期 `date` 缺省取本机今天。工具的 `body` 中不能出现 `acc`、`operator`、`password`、`password_enc`（工具报错），账套和操作员只能来自配置；`year`、`date` 可以覆盖。
- 在身份提供方为 MCP 单独登记一个客户端（例如 `mcp-client`），只授予需要的读写权限和账套（见第 2 节「OIDC 信任配置」），并在 U8 中给它使用的操作员最小的功能和数据权限。

### HTTP 方式（多人共用）

`u8co-mcp --http`（或配置 `http.enabled: true`）以 MCP Streamable HTTP 方式监听 `http.path`，供 AI 平台按用户接入。样例 `mcp/mcp.http.example.json`，容器镜像和 Compose 示例见 `mcp/Dockerfile`、`mcp/compose.example.yml`。

- `token.type` 必须是 `incoming`，否则不启动（退出码 2），以免共享的机器令牌暴露在网络上；反过来 `incoming` 也只能用于 HTTP 方式。
- 必须配置 `read_only: true`，否则不启动（退出码 2）。
- 工具：没有 `person_proxy.accounts` 时只提供 `u8_guide` 和 `u8_mgmt_*`；配置后另提供 `u8_describe`、`u8_read`、`u8_resolve`、`u8_report_uap`，各带 `acc` 参数。`u8_write`、`u8_idempotency_get` 不提供，不能配置 `identities`，`u8` 段可以省略。
- 工具列表、经营管理门控（`mgmt.claim` / `mgmt.scope`）和缺省账套（`mgmt.accounts_claim`）按本次请求的令牌计算；令牌 `sub` 是 UUID 时调用 API 另带 `http.user_header` 头（只记审计）。
- 经营管理查询和通用读取都不保存共用的 U8 登录，每次调用经顶层 `person_proxy`（部署方自行运行的身份绑定服务）以调用者本人绑定的 U8 操作员执行。
- 协议、连接限制、令牌校验和身份绑定服务的接口见 [MCP](mcp.md)「托管（HTTP 方式，多人共用）」「身份绑定服务」。

| `person_proxy` 的键 | 说明 |
| --- | --- |
| `url` | 必填。身份绑定服务的地址，原样使用。规则同 `base_url`（`allow_insecure_http` 也放宽它，例如同一容器网络中的 `http://binding:8000/v1/bindings/as-person`） |
| `token_file` | 必填。本服务调用身份绑定服务的服务令牌文件（权限要求同其他密钥文件），每次调用重新读取，可在线轮换 |
| `timeout_s` | 可选，1 到 600 秒，缺省同顶层 `timeout_s` |
| `accounts` | 可选，通用读取工具可查的账套，1 到 12 个不重复的三位账套号；不写则不提供通用读取工具。只有一个账套时工具的 `acc` 可省略，多个时必填（`u8_describe` 总可省略，只有查字段才要） |

在 API 的信任配置中为这类用户令牌单独设一项（`mgmt_claim`、`accounts_claim`），不要给机器客户端加 `mgmt_claim`。

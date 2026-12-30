# 变更日志

本文件的格式遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

- 第一个带版本号发布的版本是 0.2.0。「开发阶段」各节是发布前的内部里程碑，没有对应的发布包。
- 0.x 版本之间不保证旧写法继续可用。每一项不兼容的改动都写在本文件里，升级前先看目标版本的「升级须知」和「不兼容的改动」。

## [Unreleased]

## [0.9.0] - 2026-12-30

本版本将 Linux 部署改为使用授权码：U8 应用服务器生成授权码，Linux 主机运行 `install.sh` 后按提示输入。在线安装和离线安装步骤相同；使用离线安装包时，Linux 主机无需访问外网。

### 升级须知

- U8 应用服务器和 Linux 主机使用同一版本的安装程序。0.8.0 的安装脚本不接受授权码。
- 已有的 Linux 部署执行 `u8co upgrade`，或使用新版本的离线安装包执行 `sudo sh install.sh`。设置和密钥保持不变，无需授权码。

### 新增

- 授权码：包含 U8 应用服务器的地址和一次性密钥，在 Linux 主机上只需输入这一项。输入有误时立即提示，不发送请求。
- 授权码过期、已使用或输入有误时，安装脚本显示原因并等待输入新的授权码，无需重新安装。
- 管理工具「连接 Linux 主机」可随时重新生成授权码，包括等待期间和授权码已使用但连接尚未成功时。`pair-connection.ps1` 在授权码过期后按 Enter 键生成新的授权码。
- `u8co connect [授权码]`：连接密钥或服务器地址更改后重新连接，其他设置不变。
- 来源地址与填写的 Linux 主机地址不一致时，提示 U8 应用服务器识别到的地址。

### 不兼容的改动

- `install.sh` 和 `u8co-api setup` 的 `--pair`、`--pair-code`、`--pair-code-file` 由 `--auth-code`、`--auth-code-file` 取代。
- `pair-connection.ps1` 不再生成安装命令：删除参数 `-ReleaseUrl` 和 JSON 字段 `command`，`code` 字段的内容改为授权码。

### 变更

- 安装脚本先导入或下载镜像，再要求输入授权码，下载时间不占用授权码的有效期。
- 生成授权码期间，管理工具的「连接 Linux 主机」对话框不能关闭，避免 U8 连接服务停留在停止状态。

## [0.8.0] - 2026-12-30

本版本简化 Linux 部署：在 U8 应用服务器上填写 Linux 主机的 IP 地址，得到一条安装命令，在 Linux 主机上执行即可完成部署。

### 升级须知

- 已有的 Linux 部署可以改用新的管理命令：在 Linux 主机上执行新版本的 `install.sh --dir <部署目录>`。设置和密钥保持不变，此后使用 `u8co upgrade` 升级。
- 对 `compose.yml` 所做的本机修改请移到同目录的 `compose.override.yml`。

### 新增

- 配对安装：管理工具「账套与访问」页的「连接 Linux 主机」，或命令 `api\windows\pair-connection.ps1`，生成带一次性配对码的安装命令。配对码 10 分钟内有效，仅限填写的 IP 地址使用。管理工具随后显示连接测试结果；`-TestOnly` 仅检查网络和服务。
- Linux 安装脚本 `install.sh`：取得连接设置、启动服务并测试连接，不提问。支持离线镜像包；升级后服务未能正常启动时，自动恢复原版本。
- Linux 管理命令 `u8co`：查看状态、检查连接、更改设置、允许其他计算机访问（HTTPS）、管理密钥、备份、恢复和升级。
- `u8co-api setup` 新增 `--pair`、`--pair-code`、`--key-file`、`--json`，以及 HTTPS 证书选项 `--tls-cert`、`--tls-key`、`--tls-pfx`、`--tls-self-signed`、`--no-tls`。
- 配置备份和恢复包含 `compose.override.yml`。
- 发货单参照销售订单生单（含多来源）与发货单修改（`op:update` / `op:add`）支持按行指定销售单位 `cunitid`，自动推导换算率并重算件数，保存后同一事务回读核对。
- 已审核发货单变更（`vouchers/change` `type=dispatch`）支持按行指定销售单位 `cunitid`：无下游单据时同步更新发货行与订单行累计发货件数，已有出库单或销售发票时保留 U8 的 409 拒绝。

### 变更

- 在已有部署上重新导入连接文件或重新配对时，仅更新地址和连接密钥，保留本机的账套和只读设置。更改账套使用 `--accounts`、`--readonly-accounts`。
- 安装程序：仅安装 U8 连接服务时，允许访问的计算机可以留空，在配对时添加。
- 部署、配置和运维文档重新整理：常用步骤在前，删除重复内容，更正与程序不一致的说明。「用脚本安装」改名为「手动安装」。

## [0.7.0] - 2026-12-28

本版本不再使用任何另行检查 OpenAPI / EAI 许可的用友组件。这些组件在账套未购买许可时仅有 3 个月演示期，到期后全部调用返回 409「调用OpenAPI组件检查返回错误：OpenAPI演示器到期」。

### 升级须知

- 凭证写入须 U8 连接服务所在计算机上的 Windows 服务 U8FAGHttpPool 处于运行状态。升级前请在 Windows 服务中确认；未启动时返回 502 `u8_service_error`，未保存。
- 配置 `glSaveViaService` 已停用，填写后不生效；原配置文件无需修改。
- 固定资产卡片新增与撤销、设备台账、汇率和供应商联系人的新增改为直接写库：只读账套的例外放行（`readOnlyExceptions`）不再接受这些操作。

### 新增

- 管理工具「服务器连接」页（原「数据库连接」）可更改 U8 应用服务器。保存前以操作员实际登录，并核对账套数据库已连通。对应命令为 `u8co-bridge.exe --app-server show|test|set`。
- 环境检查新增 `u8_app_service`：安装程序、管理工具「诊断」页和兼容报告显示 U8FAGHttpPool 是否运行。

### 修复

- 应收应付制单、凭证重做、处理制单、存货核算制单、红字冲销和自定义转账改经本机 U8 应用服务的 `voucher/SaveVoucher` 保存，与 U8 客户端相同，不再使用凭证导入组件 `U8PzInsert.clsPZInsert`。
- 汇率、供应商联系人、设备台账、固定资产卡片的新增（固定资产含撤销本期新增）不再经 EAI 分发器 `U8Distribute.iDistribute`，改为单事务写入；库存期初结存单新增改用 U8 库存组件。
- 生产订单和物料清单的新增、审核、弃审、删除改用 U8 客户端的生产制造组件，不再经 U8 API 框架，也不再依赖生产制造服务 `U8MPool`。
- 红字冲销和复制凭证保留原币金额 0，不再按汇率折算。
- 端到端工具部署连接服务时，等待审计日志落盘后再核对，不再误报「应答健康检查的不是本通道的桥」；核对失败时先停止新程序，再恢复上一份。

### 变更

- 凭证写入按外部业务号回读确认保存结果，不再按最大凭证号推断。凭证重做在保存后中断时，重新预演后以新的 `expect` 和幂等键提交即可补完。
- 新增凭证的日期晚于服务器当天时返回 409 `u8_rejected`，预演结果相同：U8 应用服务不保存这样的凭证。
- 汇率、供应商联系人、设备台账、固定资产卡片和库存期初结存单新增的预演由 `validate` 改为 `rollback`；库存期初结存单多行新增任一行失败时整笔回滚。凭证预演的 `stopped_before` 为 `U8FAGHttpPool voucher/SaveVoucher`。
- 固定资产卡片带期初减值准备（`impairment` 大于 0）时返回 409，请在 U8 客户端录入。
- 生产订单和物料清单不再返回 503 `u8_unavailable`（生产制造服务未运行）。

## [0.6.1] - 2026-12-27

### 修复

- 总账凭证新增、复制在 U8 超时或未返回凭证号时，不再可能将同一制单人内容相同的另一张凭证认作本次的结果。桥在保存前取得外部业务号，保存后仅按该号回读；凭证已保存而 U8 仍返回业务错误时返回 504 `outcome_unknown`，不再依据错误文字判断。
- 一次登录被 U8 拒绝（口令错误、会计年度不存在、许可点数饱和）后，同一写线程上接下来的登录误报 422「登录状态不是 0」，每次等待约 12 秒，直到更换写线程；复用中的登录也会被关闭重开。桥现在在登录前和登录失败后复位登录组件的错误状态。

## [0.6.0] - 2026-12-27

### 新增

- 一张发货单参照多张销售订单：`vouchers/generate` 的 `type=dispatch` 可用 `sources` 代替 `id` 和 `lines`。各张订单的客户、币种、汇率、税率、部门、付款与收货条件等须相同，否则 409，`detail.fields` 列出不同的字段；业务员可以不同，表头取第一张。操作员须能读取每张来源订单。桥审计日志的 `source_ids` 记全部来源。`meta` 的 `features.dispatch_multi_source` 报告是否支持。见[多张销售订单](docs/ref/sales/dispatch.md#generate-sources)。
- 错误体的 `detail.reason` 新增稳定的原因代码：`by_line_unsupported`、`zero_total`、`period_closed`、`year_missing`、`archive_missing`、`document_missing`、`document_unreadable`、`route_missing`、`no_connection`；收货地址和发货单表头与 `expect` 不符时返回 `detail.current`。取值和处理方法见[错误码](docs/guide/errors.md#reasons)。HTTP 状态、错误码和提示文字不变。

### 修复

- 合并制单、凭证重做、凭证复制、分步结账和幂等重放在补充说明时丢失 `detail`。
- 事件服务只在桥明确返回单据或档案不存在时，把空扫描中的单据视为删除；接口不存在、单据改属其他类型或暂时无法读取时不再可能误发 `deleted`。

### 变更

- 桥和接口不再按提示文字判断结果：存货核算月末结账按结账标志、质量单据按数据库记录、唯一键冲突和缺表按 SQL Server 错误号判断；无法确认时返回 504 `outcome_unknown`。U8 只提供文字的少数情形集中登记。

## [0.5.0] - 2026-12-27

### 新增

- Windows 客户端在账套号旁显示账套名称，包括「账套与访问」「写入控制」「事件推送」页和相关对话框。名称由 U8 连接服务登录 U8 后自动读取；尚未读取时仅显示账套号。
- `u8co-bridge.exe --accounts` 和 `u8co-api accounts` 命令输出账套号与名称，见[配置参考](docs/configuration.md)。
- 文档新增 [Windows 客户端](docs/guide/manager.md)介绍，README 和文档站点首页提供入口。

### 变更

- 启用新的 Logo。Windows 客户端、安装程序和文档站点按 Logo 重新配色。
- 统一界面、安装程序、脚本、接口返回信息和文档的用语。接口路径、字段、错误码、退出码和配置项不变；按错误信息文字判断的程序应改用错误码。
- Windows 客户端的按钮名称不再带省略号。
- 文档中的客户端截图统一取自同时安装三个服务的示例环境。

## [0.4.0] - 2026-12-26

### 升级须知

- 无人值守安装时，已有的 U8 连接服务不允许本机访问，又首次在本机加装 API 服务或事件推送服务，须加 `ALLOWLOCAL=1`，否则退出码 7。0.3.1 及更早的版本加装 API 服务时直接修改名单。

### 新增

- Windows 上可以安装事件推送服务。安装程序新增组件「事件推送服务」（缺省不选），可以单独安装，也可以用「添加组件」加到已有的安装；脚本为 `install-events.ps1`、`set-events.ps1`、`uninstall-events.ps1`。更换连接密钥、备份和恢复包含它。见 [Windows 部署](docs/windows.md)。
- 管理工具「事件推送」页：推送状态、未送达的事件、推送地址、测试事件、签名密钥、账套和操作员。
- 兼容报告：`u8co-bridge.exe --compat-report` 或管理工具「诊断」→「兼容报告」生成不含业务数据和名称的 JSON 文件，可附到公开仓库的兼容性议题。见[版本兼容性](docs/compatibility.md)。
- 编码代理技能 `skills/u8co-api/`（Claude Code 插件市场安装，另有 Cursor 规则、Python 和 C# 示例），见[用编码代理对接](docs/guide/agents.md)。
- `u8co-events check` 增加 `--json`；事件服务的 `/healthz` 和 `status` 增加 `outbox_head`，给出排在最前、还没送达的事件。

### 变更

- 含事件推送服务的备份不能用 0.3.1 及更早的版本还原。
- 事件服务只发布配置里现有账套的事件；移除账套后，没送达的事件留在状态库并在 `warnings` 里写明，加回账套后接着发布。`outbox_size` 和指标只算配置里的账套。
- 事件服务先监听状态地址再开始轮询，端口被占用时不启动；`u8co-events check` 不再建立或升级状态库。
- `u8co-events push-test` 在请求已发出而没有收到应答时退出码为 7，写明「结果未知」；原来与未送达一样是 1。
- API 服务的更新、更换密钥和还原都按 `U8CO_BRIDGE_SECRET_FILE` 找共享密钥文件，没有写这一项时在停止服务之前拒绝；更换密钥时先收紧密钥文件的权限。
- 卸载 API 服务时，服务没能删除就把程序放回原处；离线包的版本信息在停止服务之前核对。
- 还原前的核对里，推送地址只显示到主机和端口；还原后某个服务的共享密钥与本机桥不同时，给出警告和处理命令。
- 管理工具更换密钥、备份、恢复、保存设置时，不再在 10 分钟时中途结束脚本。
- 管理工具更换密钥、恢复配置和修改推送设置后，显示涉及的服务和提醒；新增启动参数 `--installation <服务名>`。
- 安装程序在安装前核对各服务的目录和端口互不冲突；卸载只删除这一套安装装过的服务的文件。

## [0.3.1] - 2026-12-26

### 修复

- 管理工具在 Windows PowerShell 5.1 上不能备份和恢复配置、保存写入策略、导入 PFX 证书，提示「脚本没有返回结果」。0.3.0 受影响。

## [0.3.0] - 2026-12-26

### 升级须知

- 升级顺序：先桥，后 API，再事件服务。回滚前删除新增的配置：`sql.json` 的 `server`，事件服务的 `push` 节和 `publisher.kind=http`（0.2.0 不认，启动失败）。
- 新生成的 `compose.yml` 需要 Docker Compose 2.20.2 或更高版本，Redis 改用 profile `events-redis`。已有的 `compose.yml` 不改写，照常可用；在 0.2.0 的部署上再次运行 `setup` 时，`.env` 的 `COMPOSE_PROFILES` 会补上 `events-redis`。
- 使用专用 SQL 登录时，用 `--database test` 或管理工具核对权限。`tempdb` 的授权在 SQL Server 重启后消失，须再执行一次授权脚本。

### 新增

- 事件服务可以用 HTTP 推送：按 Standard Webhooks 签名，每个事件一次 `POST`，应答 2xx 即送达，不需要 Redis；`u8co-events push-test` 发送测试事件。`u8co-api setup --events-push-url` 生成配置，`--check`、备份和还原同步支持。见[单据事件](docs/events.md)。
- API 服务和事件服务提供 `GET /metrics`（Prometheus 文本格式）：请求数、失败、耗时、桥状态、事件发布与积压、轮询延迟。API 的读取权限同 `/v1/co/stats/usage`。
- 管理工具「开始使用」：测试 U8 登录、读取最近一张单据、复制可直接运行的调用示例（PowerShell、curl、C#）。安装完成后自动打开，也可从概览页打开。
- 管理工具「数据库连接」：查看当前连接，改用专用 SQL 账号或恢复为 U8 连接，核对权限，生成授权脚本。桥的对应命令是 `--database show|test|set|clear|script`。
- `sql.json` 新增可选键 `server`：数据库不在 U8 应用服务器上或端口不是 1433 时填写。
- 安装前识别 U8 版本，不是 V18.0 或识别不出时提示，不阻止安装；列出与接口程序不匹配的 U8 组件和受影响的功能。
- 安装程序没有找到 U8 时，可以指定安装目录并立即检查。
- 管理工具识别命令行不带 `--root` 的 U8 连接服务；诊断页可以打开日志文件夹。
- 文档：[大量查询与只读副本](docs/heavy-reads.md)。

### 变更

- 采购入库参照来料检验单、来料不良品处理单时，带到货行的生产日期、失效日期和保质期；行上可给 `dmadedate`、`dvdate`、`imassdate`、`cmassunit`，保质期缺省取存货档案。

### 修复

- `meta` 和字段文档漏列了材料出库参照生产订单、领料申请单时可填的替代料、自由项和批次日期。
- 同一行既有序列号又有货位的库存单据不能删除；撤回和删除限额领料单同样。
- 红字销售出库、采购手工结算等待锁之后复查权限时，用的是等待之前读到的授权；现在重新读取。

## [0.2.0] - 2026-12-26

### 升级须知

**升级顺序**：先桥，后 API，最后改配置。回滚时先删除本版新增的配置键和只读例外项（旧版不认，启动失败），再回退 API，最后回退桥。改配置前先运行 `--check-config`。

升级时需要处理：

- 兼容性自检的基线格式已升级：桥升级后运行一次 `compat/check`，再用 `--compat-accept` 接受基线；此前 `compat` 为 `no_baseline`。
- 新路由按各自的操作词放行，需要时在[写入策略](docs/guide/writes.md#policy)里补 `change`、`position_clear`、`tax_fix`、`voucher_redo`、`copy`、`cash_flow`、`compact`、`options`、`estimate_cost`、`fa_change` 等。
- 幂等台账库 `idemLedger`（缺省 `U8CoLedger`）首次使用时建立；`sql.json` 的专用登录没有建库权限时由 DBA 先建，见[幂等台账](docs/configuration.md#idem-ledger)。`idempotency/status` 只用于台账启用后首次发出的写请求。
- API 信任项没配 `accounts_claim` 时，MCP 配置要设 `mgmt.accounts_claim` 为 `""`，否则经营管理工具不带 `accounts` 的调用报 `bad_arguments`。
- 总账凭证写入、状态操作和月末结账改经本机 U8 应用服务（U8FAGHttpPool）；需要退回时设 `glSaveViaService`、`glStateViaService`、`glCloseViaService` 为 `false`。
- 桥要求 .NET Framework 4.8，启动和 `--check-config` 时检查，缺少时给出提示并停止。
- 已有系统建议启用 `writePermission`：先设 `log`，查看审计日志的 `perm_missing` 并补齐授权，再改为 `enforce`。回滚到旧版前先删除这个键。
- 私密文件的权限检查收紧：Windows 上能改文件权限或取得所有权的账户按能读处理，桥的 `secret.hex`、`sql.json` 同样适用；Linux 上调用方密钥文件的属主须是运行用户或 root。升级前运行 `--check-config`。
- 已有部署目录要使用 `u8co-api setup`、`backup`、`restore` 时，引用的文件须在标准位置，见 [Linux 部署](docs/linux.md#3-部署目录)；日常运行不受影响。
- `api/compose.example.yml` 缺省使用已发布的镜像，需设 `U8CO_IMAGE_OWNER`；策略等可选文件改为挂载 `config/` 目录。原有的 compose 文件不必修改；要在容器内修改写入策略时，`config/` 须可写且归服务账户。

### 不兼容的改动

- 写入策略补操作词：取消制单改记 `voucher_delete`，取消核销改记 `writeoff_cancel`；原靠 `other` 放行的，升桥后即 403 `write_not_allowed`（放行 `"*"` 的不受影响）。
- `mgmt.person_proxy` 移到顶层 `person_proxy`，不改则启动失败。
- 销售单据的写入后一致性校验缺省 `enforce`；只想观察时配 `parity` 的 `warn`。
- 单据关闭 / 打开统一校验 U8 功能权限（缺少时 403 `no_permission`），升级前核对调用账号的授权：
  - 销售订单 `SA03010102`（关闭）/ `SA03010119`（打开），采购订单 `PU0304` / `PU0330`。
  - 到货单两者共用 `PU04200103`，请购单 `PU04100104` / `PU04100122`。
- 只读例外按单据类型放行、不按字段区分：已开放 `dispatch`、`sale_out`、`sale_invoice` 修改的账套，放行范围包含改价、税率、加行、换仓库、改单号等，升级前核对。
- 桥审计日志缺省只保留 30 天（`auditLogRetentionDays`，0 为不清理）。
- 调用 `u8co-api` 时带无法识别的参数，打印用法并以退出码 2 结束，不再启动服务。
- 设置 `U8CO_KEYS_FILE` 后，`u8co-api` 不再采信 `X-Forwarded-For`、`X-Forwarded-Proto`，访问日志记录直接连接的地址。没有设置时不变。
- 写入策略的操作员编码只忽略 ASCII 字母的大小写，非 ASCII 字母区分大小写。
- 库存单据和销售订单写入在提交后回读出错（原为 500、503），或 U8 中途自行结束事务时，一律返回 504 `outcome_unknown`，须先核对，不要直接重试。
- 账套没有采购启用日期时，采购发票写入返回 409 `state_mismatch`。
- 项目的额外栏目超出可精确保存的精度时返回 400，见[其他档案](docs/ref/archives/other.md)。
- `perm/check_operations` 对按子类型分开授权的操作（专用发票、普通发票等），一种子类型的权限齐全即不再列为缺少；删除人员档案要求 `AS020B`。
- MCP 服务的版本号由 0.3.0 改为 0.2.0，与产品版本一致；接口不变。
- 其余响应和校验的变化见「变更」和「移除」。

### 新增

#### 安装、管理与认证

- Windows 安装程序：安装 U8 连接服务（桥）、API 服务和管理工具，安装前检查环境，账套缺省只读；支持更新、修复、无人值守安装、第二套安装和卸载时保留设置。见 [Windows 安装与运维](docs/windows.md)。
- Windows 管理工具「U8 接口管理工具」：服务启停、调用方密钥、统一登录、账套与访问范围、HTTPS 证书、写入控制、调用记录、诊断、配置备份与恢复；概览列出每台计算机的 API 服务与 U8 连接服务的连接状态和处理办法。见[管理工具](docs/guide/manager.md)。
- 调用方密钥：API 服务签发的 Bearer 密钥（`U8CO_KEYS_FILE`、命令 `u8co-api keys`），不需要身份提供方，可与 OIDC 同时使用；可限定权限、账套、操作员、来源地址和到期时间。见[调用方认证](docs/authentication.md#caller-keys)。
- 命令 `u8co-api oidc` 管理信任项、检查身份提供方、试验令牌并给出常见身份提供方的填法；信任配置文件改动后不必重启；信任项支持按角色授权和 `disabled`。见 [OIDC](docs/authentication.md#oidc)。
- API 服务和单据事件服务可以在 Windows 上直接运行；API 服务可作为 Windows 服务安装，自带 Python，安装时不联网，支持 Windows Server 2012 R2 / Windows 8.1 及以上。
- API 服务支持直接使用 HTTPS（`U8CO_TLS_*`、命令 `u8co-api tls import-pfx`）。见 [HTTPS](docs/configuration.md#https)。
- `u8co-api setup` 从桥导出的连接文件（可用口令保护）或桥地址加密钥生成 Docker Compose 部署目录并核对连通（`--check` 逐个核对缺省桥和分流桥）；发布附离线镜像包，镜像支持 amd64 和 arm64。见 [Linux 部署](docs/linux.md)。
- 写入策略管理：`u8co-bridge.exe --write-policy`、`set-policy.ps1`、`u8co-api policy`，支持暂停、恢复和撤销上一次修改；放宽的内容须逐项确认，`--expect` 防止覆盖别人刚做的修改。见[修改策略](docs/configuration.md#policy-edit)。
- 配置备份与还原：Windows 的 `backup-config.ps1`、`restore-config.ps1`，Linux 的 `u8co-api backup`、`restore`，保存为口令保护的单个文件；只能在同一种系统上还原，还原会放宽的限制须确认。见[配置备份](docs/configuration.md#config-backup)。
- `u8co-api stats` 在本机查看调用方、接口用量和最近失败的调用。
- 桥的管理命令 `--probe-host`、`--login-check`、`--set-access`、`--diagnose`、`--errors`、`--peers`（各来源计算机的连接状态），可加 `--json`；`--check-config` 支持 `--json`。
- 发布包由公开源码构建，附 `SHA256SUMS`、SBOM、来源证明和第三方组件声明。

#### 接口与协议

- 原子组合写入 `POST /v1/co/transactions`：多个写路由在同一事务里按序执行，步骤间用 `$ref` 引用，任一步失败整笔回滚。见[组合写入](docs/guide/writes.md#compose)。
- 组合预演可含 `arap/voucher`（正式组合不支持），用于预览未落库单据的凭证；响应带 `warnings`。见[预览未落库单据的凭证](docs/ref/arap/voucher.md#preview-compose)。
- 幂等台账与 `POST idempotency/status`：核对带幂等键的写请求是否执行过；答 `not_executed` 时封存该键，之后带它的写请求 409 `key_fenced`。见[幂等记录查询](docs/ref/system/idempotency.md#status)。
- 写入策略新增 `sameMonth`：登录日期与单据日期不同月时告警，或拒绝（409 `cross_month`）。
- 兼容性自检：`compat/status`、`compat/check`，桥定期比对 U8 组件、补丁和账套库结构，只告警；基线用 `--compat-accept` 接受。见[兼容性自检](docs/ref/system/compat.md)。
- `GET /healthz` 在配置了桥时带 `bridge`、`bridge_checked_at`，区分连不上（`unreachable`）、桥异常（`unhealthy`）和桥拒绝本服务的请求（`refused`：来源地址、连接密钥或时间不符）；`/v1/co/health` 及其 `routes` 以 `bridge` 给出同样的状态；另有 `version`，以及按配置给出的 `caller_keys`、`oidc_trust`、`tls_cert`；桥的健康检查带产品版本号 `release`。见[存活检查](docs/ref/system/health.md#healthz)。
- 审批待办（`workflow/state`、`workflow/tasks`、质量单据的 `wf.pending`）带 `node_name`、`mobile`。
- 账套清单 `meta/accounts`：只列调用方可用的账套，带名称、年度和期间；`meta/fields` 可返回自定义项设置和取值。
- 序列号查询 `stock/serials`（当前状态）和 `stock/serial_history`（经过的单据）。见[序列号查询](docs/ref/stock/serials.md)。

#### 销售

- 销售报价单 `sale_quote`：读写、审核，并可参照生成销售订单。见[销售报价单](docs/ref/sales/sale-quote.md)。
- 已审核单据变更 `vouchers/change`：发货单、销售订单、采购订单、蓝字到货单；发货单另收 `reason`。
- `vouchers/so_defines` 连带新增 `cascade_mode: "all_or_nothing"`（409 `cascade_incomplete` / `cascade_mismatch`）和预演快照 `cascade_snapshot`（409 `cascade_changed`）。
- `vouchers/create` 支持无来源退货单 `sale_return`；`vouchers/generate` 的 `sale_return` 支持 `source_type=sale_order`。
- 发货单、退货单、销售发票的修改和发货单变更支持改价、税率、折扣、收付款协议、增数量和同来源新增行；参照退货单的红字发票可修改。
- 蓝字发票可并入需开票的退货发货行，红字发票可参照多张退货单；两端配置开启（`allowMixedReturnInvoices`、`U8CO_ALLOW_MIXED_RETURN_INVOICES`，缺省关闭）。
- 生单参数：发票可指定汇率 `iexchrate`、行价税合计 `isum`、表头 `chdefineN`；发货单支持单价 / 税率 / 折扣覆写和表体 `cbdefineN`。
- 发货单修改与变更收表头 `chdefine1`–`99`；发货单变更在有下游时可改部门、业务员。
- 未审核蓝字销售发票可改单号 `csbvcode`；未审核发货单可改单号 `cdlcode`。见[销售发票](docs/ref/sales/sale-invoice.md)、[发货单](docs/ref/sales/dispatch.md)。
- 销售发票税额拆分修正 `vouchers/tax_fix`：改行的无税金额和税额，价税合计不变；单据所在月份销售管理已结账 409 `period_closed`。
- 单据画像 `meta/parity_profile` 与账套配置 `parityProfile`：生单时不照搬画像判定的列，偏离只提示 `parity_warnings`。
- 账套设置指纹 `GET meta/settings_fingerprint`（明细分页需信任项 `stats: true`）。见[元数据](docs/ref/system/meta.md)。
- 先开票红字销售发票：`vouchers/create` 收 `head.red`。
- 红冲蓝字发票收价税合计 `isum` 和扩展自定义项。
- 退货申请单可整单或按行关闭、打开，修改时可加行、删行。

#### 采购与库存

- 领料申请单 `material_app`：读写、审核、按生产订单子件生成，并可参照生成材料出库单。见[领料申请单](docs/ref/stock/material-app.md)。
- 组装单 `assembly`、拆卸单 `disassembly`、到货拒收单 `arrival_reject`：读写与审核。见[组装单](docs/ref/stock/assembly.md)、[到货拒收单](docs/ref/purchase/arrival-reject.md)。
- 序列号：出入库单据读取带 `serials`；新增、生单（含多来源）、红字和修改时行可带 `serials`，修改时给保存后的全部序列号，`[]` 为清空。见[序列号](docs/guide/vouchers.md#serials)。
- `vouchers/create` 支持无来源采购退货单 `purchase_return`；红字采购发票可修改。
- 到货单、采购退货单、采购发票和有来源的蓝字采购入库单，未审核时可改单价、税率、数量和增删行；生单行可覆盖单价和税率。
- `purchase_in` 可参照来料不良品处理单生成（`source_type=qm_incoming_reject`，行须一次全部入库）。
- 销售出库单参照发货单按行生单：行上可指定出库仓库 `cwhcode`（随库存选项）和部分数量，请求以外的行缺库存不影响；可出数量以发货数量为上限，`allow_over_dispatch: true` 时按库存选项和存货的超额上限。见[销售出库单](docs/ref/stock/sale-out.md)。
- 销售出库单生单收 `ccode`（沿用旧单号）、`code_to_head`（单号写入表头 `chdefineN`），表头可覆写日期、备注、自定义项，并自动复制表体扩展自定义项。
- 红字销售出库可参照退货单生成（`vouchers/generate`，`source_type=sale_return`）。
- 销售出库单（来源为发货单）未审核时可改日期、加数量、单号 `ccode`、表头 `chdefineN`、表体 `cbdefineN`；按库存选项可换仓库。
- 销售出库单修改可在同一事务里带改发货单（`dispatch`）、`reverify` / `unverify`。见[同一事务改发货单](docs/ref/stock/sale-out.md#update-joint)。
- 未审核销售出库单已有下游发票时，仍可只改表头自定义项。
- 组合写入支持按行生成销售出库（`lines`）,`meta.features.compose` 该项带 `with_lines: true`。
- 已有行可改或清空货位（`cposition`）；盘点单、期初结存单（仅测试账套）、货位调整单可修改；`stock_opening` 支持列表和查询。
- 无来源材料出库单、产成品入库单、无来源红字采购入库单未审核时可修改；部分库存单据的行可原位换存货。
- 取消货位 `vouchers/position_clear`。
- `vouchers/verify` 的 `qm_incoming_inspect` 支持 `unverify`（之后接口不能再审核）。
- 不良品处理单 `qm_incoming_reject`、`qm_product_reject` 可修改表头和处理行。
- 来料、产品检验单在审批中可修改（需「审批中修改单据」权限且流程允许）。
- 来料、产品合并检验：`vouchers/generate` 用 `source_ids` 指定 2 到 20 条报检行，`merge_rules` 只能给一个编码，缺省 `["0"]`。
- 生产订单参照销售订单生成（ATO）；修改时可增删改子件 `components` 和整组替换替代料 `allocations`。
- 生产订单读取带子件替代料，带替代料的订单可修改；物料清单读写带 `substitutes`、`locators`（带这两项的清单可修改），明细行可写 `optional`、`mutex_rule`。
- 生产订单支持新增标准和非标准订单，可指定子件 `components`、物料清单版本、来源订单、生产批号、自由项和自定义项。新增后可通过修改接口的 `allocations` 设置子件替代料。见[生产订单](docs/ref/production/production-order.md)。
- 生产订单修改可改开工和完工日期、订单类别、部门、仓库，可清空文本；已审核、已领料、已报检、已入库的订单按 U8 的规则允许修改。
- 一张单据参照多张来源（`vouchers/generate` 的 `sources`）：采购入库、到货单、采购订单、采购发票、材料出库、产成品入库。见[多张来源](docs/guide/vouchers.md#generate-sources)。
- 采购订单可参照请购单生成；采购发票可直接参照采购订单，也可无来源新增（蓝字、红字）。
- 采购发票参照采购入库单时，`sources` 可将红字入库行以负数量并入蓝字发票；全部来源为红字时数量填正数。直接参照采购订单开红字发票用 `head.red=true`。
- 到货单、采购入库单、采购发票修改时，可新增本单尚未引用的来源单据的行。
- 材料出库、产成品入库支持红字；材料出库支持无来源退料、替代料出库，参照生产订单的可增加数量。
- 其他入库、其他出库支持红字（负数量）；出入库单表体可填项目 `citem_class`、`citemcode`。
- 采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单的一行可用 `positions` 分到多个货位（新增、修改、生单）。
- 盘点单 `stock_check` 支持审核、弃审，响应 `generated` 列出生成的其他出入库单；账面数量可按货位取。
- 调拨单、调拨申请单、形态转换单、组装单、拆卸单、盘点单的行可填货位，调拨单行可填保质期；这些单据生成的其他出入库单可单独审核、弃审和指定货位。
- 合并检验的检验单可按合并明细生成不良品处理单，`merge_sources` 带不良数量和待处理数量。
- 不合格品记录单 `scrap_record`、不合格品处理单 `scrap_disposal`：读写、审核和预演。见[不合格品单](docs/ref/stock/scrap.md)。
- 供应商存货调价单 `vendor_price_adjust`：读写、审核；价格已存在时须带 `overwrite: true`。见[供应商存货调价单](docs/ref/purchase/vendor-price-adjust.md)。
- 采购发票支持运费发票（`cpbvbilltype=03`）：扣税类别可选应税内含或应税外加，行可只填价税合计；应付审核、制单、核销、转账、并账、红票对冲、汇兑损益和票据背书同样支持。
- 采购入库可参照合并检验的来料检验单，按合并明细逐行、部分数量、分多张生成；`sources` 另收多张采购退货单或来料不良品处理单。
- 参照采购退货单的红字入库单、外币入库单、参照来料不良品处理单的入库单可修改。
- 到货单、采购退货单、到货拒收单支持浮动换算率和自由项；采购退货单、到货拒收单可参照多张来源。
- 请购单行支持外币和按销售订单行的需求跟踪（`sodid`）；参照请购单生成采购订单带入表头自定义项，采购选项「订单参照请购生单重新取价」打开时由 U8 取价。
- 产成品入库可无来源新增（蓝字、红字）；参照生产订单、产品检验单的产成品入库和参照生产订单的材料出库，修改时可新增来源行。
- 参照生产订单的材料出库可补料（表头 `biscomplement`）；替代料可用自由项指明。
- 生产订单新增可给计划数量、提前期、行供应类型、工厂和子件批号；修改可改表头和表体各类型自定义项、子件批号、自由项和辅计量，未审核的订单可增删订单行。
- 替代物料清单：新增、读取、列表、修改、审核、弃审、删除，按 `ident_code` 区分；母件、子件、替代料可带自由项。
- 保质期存货：无来源材料出库、销售出库、指定批号生单、红字采购入库、货位调整和换存货均可使用；出库日期按结存带出，有多组日期时用 `dmadedate`、`dvdate` 指明。
- 限额领料单 `limit_issue`：新增、读取、列表、修改计划、删除、结束本轮（审核）、关闭与打开；材料出库单可参照它分轮领料和退料，可按字段分单（`split_by`），删除刚生成的出库单即撤回该轮。见[限额领料单](docs/ref/stock/limit-issue.md)。
- 采购手工结算支持外币发票，币种、汇率不限；结算单只记本币金额，`amount` 为本币无税金额。见[采购结算](docs/ref/purchase/purchase-settle.md#create)。
- 参照采购订单、到货单生成采购入库时，行可给生产日期、失效日期、保质期和单位。
- 请购单支持按销售订单号跟踪（`sotype=5`）。

#### 应收应付

- 凭证重做 `arap/voucher/redo`：8 类应收应付单据的凭证按原号重做，可改摘要、收入 / 对方科目；`rebuild` 整张重拼，`repair` 补完中断。见[凭证重做](docs/ref/arap/voucher.md#voucher-redo)。
- 凭证重做响应的 `bills[].digest` 返回各单据现在的整张摘要（含预演和拒绝时的只读视图），无法确定时为 `null`。
- 凭证重做认分录归属时同时比较来源单据类型和单号，专票、普票同号合并制单也能分清；红字单据沿用不了的按行摘要列进 `reset_digest_lines`；税金分录列在借贷另一方或为红字时，没给 `digest` 也保留原摘要。
- `arap/voucher` 新增 `no`（手工编号账套指定空号）、`income_accounts`（改写收入 / 对方科目）、`line_digests`（按行摘要）、`opposite_accounts`（对方分录换方向）。
- `arap/voucher` 预演可带 `with_arap_verify`，预览未审核发票的凭证。见[预览](docs/ref/arap/voucher.md#preview)。
- 制单支持外币、红字、正负混行销售发票、同侧混合类型合并，以及开启合并选项时经 U8 引擎合并。见[合并制单](docs/ref/arap/voucher.md#merge)。
- 核销制单 `9P`（账套须开启 `bHXNeedZd`）；现结发票 `XJ` 制单仅测试账套。
- 外币坏账发生与直接转销法的坏账制单（经 U8 制单引擎）；可取消 U8 客户端做的无审核行坏账收回；直接转销法的坏账计提 409。
- `arap/voucher/delete` 新增 `type`、`ids`、`sources` 和 `with_arap_unverify`（同一事务弃审发票）。见[取消制单](docs/ref/arap/voucher.md#voucher-delete)。
- 未审核且无往来明细的收付款单、应收应付单可改往来单位、币种、汇率；应收应付单行可用外币。
- 退款单可参与手工、自动核销及取消；开启核销规则 `iHxRule` 的账套按规则核销。见[核销](docs/ref/arap/writeoff.md)。
- 核销发票项可给 `line_id` 按行落账（账套核销方式为按行）;`reports/options` 带 `writeoff_by_line`。

#### 总账与期末

- 汇兑损益结转 `gl/transfer/fx`、凭证整理 `gl/vouchers/compact`、总账选项修改 `gl/options`（仅测试账套）。
- 现金流量录入 `gl/vouchers/cash_flow`（整张替换或清空）。
- 复制凭证 `gl/vouchers/copy`。
- `gl/vouchers/update` 支持修改未审核未记账的应收、应付来源凭证，按 U8 行锁限制。
- `gl/vouchers/reverse` 支持部分冲销 `entries` 和多次冲销 `allow_repeat`；期间损益、汇兑损益、自定义转账支持 `allow_repeat`。
- 存货核算支持移动平均、先进先出、月初回冲、出库成本按绝对值算法的记账、期末处理和月末结账（经 U8 组件；反向操作仍 409）。
- 存货核算记账与恢复记账处理出入库调整单。
- 暂估成本录入 `ia/estimate_cost`、存货核算制单 `ia/voucher` 与取消 `ia/voucher/delete`（仅测试账套）。
- 固定资产变动单 `fa/changes/create`：类型 1、2、4–11（没有撤销；3、12、13 仍 409）。

#### 档案

- 客户档案受控写入扩展：联系、银行、结算发运、分类、信用、出口、许可证 / GSP、主要供应商、自定义项等键。见[客户字段](docs/ref/archives/partners.md#customer-fields)。
- 客户开票单位 `archives/customer_invoice_company_add` / `_delete` / 设默认；`pay_agreement`、`customer_invoice_company` 可读取。
- 收付款协议 `pay_agreement`、费用项目 `expense_item` 可新增、修改、删除；自定义项档案、客户存货对照可修改。
- 存货档案可写 `Inventory_Sub` 扩展属性；写不进时 502 `u8_fields_ignored`（存货已保存）。
- 固定资产卡片 `archives/update` `fa_card` 可改名称、规格型号、存放地点、保管人等非价值字段。
- `archives/person_salesperson`（设 / 取消业务员）、`archives/person_operator`（人员对应操作员）。
- 档案列表：银行账户行带 `account_name`、`bank_code`、`default`，科目行带 `leaf`。
- 批次档案 `batch_property` 可读取，文本属性可修改。
- 供应商存货对照 `vendor_inventory`：编码为 `<供应商>:<存货>:<供应类型>`。
- 项目分类 `project_category`；项目可写大类的额外栏目。
- 发运方式 `shipping_choice`、付款条件 `pay_condition` 可增改删；单据类型与收发类别对照、存货货位对照可增删；仓库存货对照只读。

#### 报表

- 只读路由 `meta/view`、`vouchers/view`：按 U8 显示模板给出模板结构和单据字段。见[按显示模板读取](docs/guide/vouchers.md#view)。
- 总账与资金：`reports/bank_diary`、`cash_diary`、`funds_daily`、`cash_flow_detail`、`cash_flow_vouchers`。
- 存货与成本：`reports/stock_forecast`、`ia_journal`、`ia_ledger`、`ia_en_summary`、`cost_finished`、`cost_wip`、`ca_inputs`。
- 业务：`reports/sales_margin`、`sales_otif`、`dispatch_match`、`mo_lines`、`arap_pending_vouchers`、`options`。
- 生产：`reports/mo_allocations`（缺省查子件明细；`include_stock=true` 时另查现存量、在途和缺料，`only_short=true`、`stock_wh` 须配合它）、`reports/material_check`（按物料清单检查一组产品的缺料）；`mo_lines` 新增 `mo_class`、`wh`。
- 采购：`reports/purchase_price_history`、`inspection_pending`、`unbilled_receipts`、`purchase_receipts_daily`；`order_execution` 新增 `inv_code`，不与 `ids` 同用。
- 库存：`stock/current` 支持 `changed_since` 增量读取；货位流水 `stock/position_moves`。见[货位流水](docs/ref/stock/position-moves.md)。
- `reports/position_stock` 的货位前缀放宽为 1 到 40 个非控制字符，`%`、`_` 按字面匹配。
- 单据列表和查询可按存货、来源单据筛选，生产订单另可按部门、仓库；单据追溯新增到货拒收、采购结算、调拨、领料申请、形态转换、组装、拆卸、盘点及相关其他出入库单；货位调整单可作为查询起点，没有上下游关联。
- 单据读取：出入库单带货位 `positions`、凭证号、行版本；生产订单带计划日期；质量单据带扩展自定义项；采购订单行带累计接收、合格、到货数量。
- 通用报表 `reports/uap/catalog`、`describe`、`run`：运行 U8 自己的报表组件（配置 `uapReports`，缺省关闭）。
- 经营管理 `mgmt/bs`、`mgmt/ratios`、`mgmt/ops`；`mgmt/pnl`、`mgmt/sales` 支持对比期间 `compare`，`mgmt/sales` 带 `concentration`。
- 调用统计：`U8CO_STATS_DB`，`GET stats/usage`、`stats/candidates`（需信任项 `stats: true`）。见[调用统计](docs/ref/system/stats.md)。
- `reports/price_list` 可按币种 `currency` 筛选；供应商价格另返回贸易术语、来源单号和自由项。

#### 权限与配置

- 写入前检查操作员的 U8 功能权限（桥配置 `writePermission`：`off`、`log`、`enforce`）：缺少时 403 `no_permission`，写明权限名称和编码；`log` 只把缺的编码记入审计字段 `perm_missing`。U8 的销售、采购、应收应付等组件自己不检查功能权限。新安装缺省 `enforce`，已有安装没有这个键等于 `off`。见[功能权限检查](docs/configuration.md#write-permission)。
- 只读例外按操作编号开放：`readOnlyExceptions` / `U8CO_READONLY_EXCEPTIONS` 的 `open`；旧写法仍有效，`callers` 可用于任何规则。见[只读账套](docs/guide/writes.md#read-only)。
- 旧写法另支持采购、库存、发票、应收单的多种操作，以及 `op` `arap_verify`、`arap_unverify`、`voucher`、`voucher_delete`、`voucher_redo`、`writeoff`、`writeoff_cancel`、`generate_return`、`tax_fix`。
- 只读例外另支持 `type=workflow` 的 `approve`、`disagree`（四张质量单据），以及客户开票单位三项档案操作。
- 旧写法新增的例外项须两端升级后再写入；`archives/create` 的例外另可列 `inventory`。
- 写入权限自检 `perm/check_operations`、命令 `perm-check`（桥 `permCheckOperations`，缺省关闭；需 `perm_evaluate`）；每日监视可配 `perm_check`。
- 测试账套维护 `/v1/co/accounts/*`（复制、刷新、收编、删除、清理；桥 `accountOps` 缺省关闭，需独立密钥和信任项 `account_ops`）。见[测试账套维护](docs/guide/accounts.md)。
- 单据行数上限可配：桥 `maxLines`（缺省 500，最大 2000）、API `U8CO_MAX_LINES`。
- 生产订单新增时指定子件使用独立操作编号 `vouchers/create:production_order+components`。
- 桥配置 `composeMaxSteps`、`composeMaxMs`、`composeSelfBlockMs`、`permCacheSeconds`、`u8AppServiceUrl`、`u8AppServiceSeconds`、`auditLogCompressAfterDays`。
- API 审计：非 2xx 行带 `reason`；`U8CO_AUDIT_DIR` 按日另写并压缩归档，保留 `U8CO_AUDIT_RETENTION_DAYS`（缺省 180）天。
- 资产负债表行定义可用 `U8CO_MGMT_BS_LINES_FILE` 覆盖，支持 `unclassified`、`first_level`。

#### 客户端 / MCP / 事件

- MCP 支持多个 U8 身份（`identities`，工具参数 `as`）；托管方式经身份绑定服务提供读取工具（`person_proxy.accounts`）。见[MCP](docs/mcp.md)。
- MCP 新增 `u8_mgmt_bs`、`u8_mgmt_ratios`、`u8_mgmt_ops`、`u8_report_uap`，以及经营、财务、运营分析提示模板。
- `U8CO_TIMEZONE` 接受 IANA 时区名；events、MCP 新增配置 `timezone`；events 凭证文件 `year` 可省略（开启 `account`、`exchange_rate` 档案时必填）。
- 事件服务新增 `accounts[].restored_by_tests`（测试账套还原只记警告）；档案清单含 `pay_agreement`。
- 事件服务新增 `stock` 数据源（现存量变化，缺省不开）；`changed_since` 和事件能发现只改子件或计划日期的生产订单。
- 事件服务可在 `accounts[].archives` 显式启用批次档案 `batch_property`，缺省不开。
- Python 客户端新增 `generate_from_sources`、`stock_position_moves`，`generate_merged_check` 支持来料检验。命令行新增 `stock-moves`，`stock` 支持 `--changed-since`，`search` 支持来源筛选，`report-order-exec` 支持 `--inv-code`。

#### 工具与文档

- 多通道回归支持续跑 `co.e2e.multi --resume <合并报告目录>`：沿用上次仍有效的结果，只重跑失败和受改动影响的用例，合成一份可用于发布的报告。见 `co/e2e/README.md`。
- 端到端回归套件、COM 探针和账套脚本随仓库发布，含受控发布 `co.e2e.release` 和对账 `co.e2e.reconcile`。见[测试](docs/testing.md)。
- 桥 `--dump-meta` 离线导出元数据；接口文档改为按模块编排的文档站，见[接口文档](docs/ref/)。
- 质量门禁新增 SQL 检查：语法、对象与列是否存在、危险写法。
- 测试强制登记桥依赖的数据库对象、COM 组件、程序集和 EAI 文件。
- 开发环境：`./dev.sh run`（Windows 为 `dev.ps1`）启动 API 和模拟桥，不需要 U8；`dev.ps1 bridge up|status|logs|down` 把修改过的桥装成独立的测试实例。见[开发](docs/development.md)。
- 文档新增 [Windows 安装与运维](docs/windows.md)、[Linux 部署](docs/linux.md)、[调用方认证](docs/authentication.md)、[用脚本安装](docs/manual-install.md)、[Python 客户端](docs/client.md)和 [CO 接口与集成方式](docs/overview.md)。
- 新增 issue 与拉取请求模板。

### 变更

#### 接口与协议

- 提交后回读不一致由 409 `state_mismatch` 改为 504 `outcome_unknown`：先核对，不要直接重试；4xx 都发生在提交之前。
- U8 登记任务时随机编号重复（`UA_TaskLog` 主键冲突）由 409 `u8_rejected` 改为可重试的 503 `busy_timeout`（单据路由和已回滚的组合写入）；单据没有写入。
- 预演返回的单据映像 `docs` 按读取权限处理：无权读取的只给 `type`、`id`、`state: "no_permission"`，字段权限同样遮蔽。
- OpenAPI 说明改短；单据和档案的请求体按类型拆成 `oneOf`，用 `x-u8co-closed`、`x-u8co-required` 标注。按规格生成客户端的需重新生成。
- 会计期间不是自然月的账套，总账、核算、往来、固定资产等写入 409 `state_mismatch`；查询和其他单据不受影响。
- 按除法折算的外币，采购、总账、应收应付等写入 409 `state_mismatch`。
- 放开 U8 本身不做的拒绝：总账凭证可填红字金额，存货编码可长 60，项目额外栏目、检验员等只按 U8 的要求限制。
- 兼容性自检只比较两边都监控的条目：升级桥新增的监控项、新年度库和新账套自动记录（响应新增 `recorded`），不再误报；新增视图定义、触发器和依赖对象的监控，文件修改时间和列序不再算差异。
- 兼容性自检的 `summary` 只按调用方可见的账套给出；`patches` 列出全部已装程序，只比较匹配厂商的。
- 各类单据新增后按 U8 返回的主键认定新单，认不出时回滚，返回 409 `u8_rejected`。
- API 审计行新增 `code`（错误码）；调用方密钥被拒时另有 `auth_reason`、`auth_key`。桥的审计行新增 `auth`、`skew`、`client`。
- API 服务对桥的健康检查带签名；较早版本的桥照常工作，此时只能判断能否连通。

#### 销售

- 销售订单、发货单、发票保存后按 U8 设置校验立账、出库关联、开户银行等，不符 409 `parity_violation`；只读路由 `vouchers/parity` 供巡检。见[一致性校验](docs/guide/vouchers.md#parity)。
- 销售订单新增按 U8 单据配置补缺省值和联动列；调用方给的值不覆盖。
- 销售单据行按账套选项写「报价含税」`bsaleprice`，含税时金额按含税单价计算。
- 发货单、销售发票参照生单按收付款协议设置立账字段；协议不是纯天数条款时 409 `state_mismatch`。
- 参照发货单开票会关联销售出库单并累计已开票数量；已关联的出库单不能删改（409），须先删除或撤回发票。
- 发货单、退货单、发票修改日期时，所在月份销售管理已结账 409 `period_closed`。
- 销售出库单生单改为单一事务：任一步失败整笔回滚；意外内部错误返回 500 `internal`；`dry_run` 预览修整后的最终单据。
- `dispatch`、`arrival` 只含蓝字单据；读取同表另一类型 400，`detail.reason=type_mismatch`。事件服务对扫描中消失的单据逐张确认（最多 `empty_scan_confirm_max` 张），确认已改属别的类型的不发 `deleted`。
- 红冲、先开票的销售发票未复核时可修改。
- 参照退货申请单生成的退货行可改数量、删行。
- 退货申请的可申请数量计入已关闭的申请行，与 U8 一致。

#### 采购与库存

- 生产订单子件增删改（`components`）和替代料替换（`allocations`）不再限于测试账套，按写入策略和只读例外开放。
- 采购单据和出入库单的读取改为查 U8 单据视图，不再占用写线程和单据锁；这些类型 `vouchers/load_many` 一次可读 20 张，响应不变。
- 到货单、采购发票生单时，备注和自定义项不给则从来源单据复制，与 U8 客户端一致；给空串即留空。
- 产品报检数量按 U8 选项「产品报检控制方式」判断；产成品入库超过来源剩余时，`ST.bOverMPIn` 打开由 U8 判断。
- 盘点单的调整入库、调整出库数量（`iAdInQuantity` / `iAdOutQuantity`）不再写成盈亏数量；旧版本新增的未审核盘点单须删除后重新新增才能审核。
- 请求行里同一字段以不同大小写给两次（新增、生单、修改）时返回 400。数量超过 6 位小数的处理见[金额与计量](docs/guide/vouchers.md#amounts)。
- 生产订单修改改用 U8 生产订单卡片同一套保存，子件原行保留、数量按比例重算，中途失败整张回滚；改已审核的行另须「变更」权限。
- 单价小数位、采购缺省税率、缺省模板按账套设置取值；销售出库按 6 位小数比较数量。
- `vouchers/close` 支持发货单、退货单、报价单、采购退货单、领料申请单、调拨申请单，请购单支持按行。
- 销售订单、到货单、报价单、采购退货单、领料申请单、调拨申请单未审核也可关闭（受审批流控制时 409 `workflow_enabled`）。
- 存货新增须有功能权限 `AS009`，否则 403 `no_permission`。
- 持有 `PU0301` 可读采购订单。
- 应税劳务存货的采购发票行写费用标志 `bExBill=1`，与 U8 客户端一致。
- 参照来料检验单的采购入库带入检验单的自由项。
- 带自由项、辅计量或分段损耗的物料清单可修改；分段损耗本身只能在 U8 客户端维护。
- 修改物料清单前核对是否已被别处改过，改过时返回 409。
- 参照来源的出入库单修改数量超过 6 位小数时取整到 6 位，再计算金额和货位。
- 到货单、退货单的数量上限按账套小数位舍入后的回写数量核对。
- 采购手工结算新增和删除时核对入库单供应商的数据权限；超过未结算数量 0.000001 即拒绝。

#### 应收应付

- `arap/writeoff` 发票项不带 `line_id` 即按整张核销；响应 `items` 每张单据一项、`remaining` 为整张余额、另带 `lines`，多行落账时无 `line_id`。
- 非按行核销账套上，按行项须是按行先后的前缀（否则 409）；同一发票整张项与按行项混用 400。
- `arap/writeoff/auto` 不指定 `receipt` 时，同时把退款单与红字发票、红字应收应付单配对核销；只核蓝字时须指定 `receipt`。
- 销售发票制单在单内总是合并，不再受 `bYPzKMHB` 控制。
- `ids` 含销售发票和应收单且走 U8 制单引擎时 409，须分别制单。
- 制单和取消制单的 `id` 只收 JSON 整数。

#### 总账与期末

- 总账凭证新增、修改、复制及作废、审核、签字、删除改由 U8 应用服务执行；U8 的拒绝返回 409 `u8_rejected`，服务不可用 502 `u8_service_error`。
- 总账月末结账先跑 U8 结账检查，不通过 409;U8 自行提交，失败时 `detail.done` / `detail.pending` 列出各部分。
- `gl/transfer/pnl` 由 U8 组件生成分录，支持本年利润带辅助核算；当月结转时凭证日期取登录日期。见[期间损益](docs/ref/gl/transfer.md#pnl)。
- 生成凭证未给 `sign` 时按账套的凭证类别取值，有多个可选时 409 并列出。
- 恢复记账拒绝已制单的记账行；取消期末处理只删期末处理生成的调整单。
- 存货核算期末处理、月末结账拒绝未记账的出入库调整单和未做结算成本处理的已结算入库单。

#### 档案

- `archives/customer_fields` 的 `before`、`after`、`detail.current` 只含请求的键。
- 物料清单母件只要求「允许做物料清单母件」。
- 批次档案修改只写请求给出的属性。

#### 报表

- `reports/close_check` 未制单按单据张数计，`samples` 为单号。
- `reports/cash_flow` 的 `unassigned` 按科目的「现金科目」「银行科目」属性统计。
- 经营管理与公司间一次最多 32 个账套（MCP 同）；合并利润表 `ic_customers` 上限 200。
- `vouchers/view`、`meta/view` 的默认自定义项标题改用账套设置的名称。

#### 权限与配置

- 取消制单、取消核销各有写入分类 `voucher_delete`、`writeoff_cancel`（见「不兼容的改动」）。
- 单据关闭 / 打开缺功能权限一律 403 `no_permission`。
- 账套主管和功能授权按请求年度及其年度库启用年度判断。
- 按分类授权的存货、客户、供应商数据权限按分类匹配。
- 记录级数据权限同时看账套开关和所属模块的权限选项，与 U8 客户端一致。见[数据权限](docs/guide/permissions.md#data-permission)。
- 只读例外 `vouchers/update:production_order` 包含增删订单行。
- 兼容性自检的 `compat\latest.json` 改为 `state.json`，旧文件可删除。
- 产品版本号统一取自仓库根的 `VERSION`，桥、API、事件和 MCP 服务一致。
- 安装脚本支持 Windows PowerShell 5.1，可加 `-Json` 输出结果、`-ValidateOnly` 只检查参数；防火墙规则不再包含回环地址，来源只有回环地址时不开放端口。
- 卸载桥时没有 `config.json` 且没有给 `-Port`，不再删除缺省端口的 urlacl。
- 停用、删除或修改 OIDC 信任项后，它的公钥缓存作废。

#### 客户端 / MCP / 事件

- MCP 服务接受协议版本 `2025-11-25`。
- MCP 经营管理工具没给 `accounts` 时，令牌没有账套声明或声明值类型不对即没有缺省账套（与 API 一致）。

### 修复

#### 接口与协议

- 档案已保存但 U8 未写入部分列（502 `u8_fields_ignored`）时，API 响应带 `detail.fields` 列出这些列。
- `lock_timeout`、`deadlock`（账套维护的数据库锁超时、死锁，已回滚）的响应标为可重试。
- 带终审插件的审批节点不同意被 U8 拒绝时，提示改用退回。
- 生产订单与物料清单的 U8 调用在本机串行，避免并发时报单据不存在或挂起；等不到锁 503 `busy_timeout`。
- 列表、搜索、追溯、一致性校验和预演按 U8 字段权限遮蔽，与单据读取一致；无权查看的列不能用作筛选、排序条件（403 `no_permission`）。

#### 销售

- 修改、变更销售订单行的存货时，存货名称与「存货核算」项目按新存货档案写入。
- 退货单按收付款协议立账；红字发票、红冲发票同蓝字规则。
- 本单位开户银行缺省取第一个未停用的银行。
- 红字退货行关联对应的红字销售出库行，不再误扣原蓝字出库行的已开票数量。
- 发货单、销售发票生单不再因单号被占用而返回别的单据。
- 桥生成的销售单据建单时间带时分秒。
- 可写字段名单对齐 U8 表列：`cscode` 改为 `csccode`（另见「移除」），`meta/fields` 只列本账套写得成的字段。
- 订单、发货单、发票的数值列超出列类型时 400（原为 500）；扩展自定义项的数值写法按列类型归一。
- 删除发货单、蓝字发票时连带删除扩展自定义项行。
- 销售单据的剩余数量统一按 6 位小数比较；红字销售发票保存后核对发票类型。
- 参照退货申请单时，挂同一发货行的多个申请行可一次生成一张退货单。

#### 采购与库存

- 库存展望 `reports/stock_forecast`：采购订单未到货扣减直接入库，未入库的采购退货冲减到货未入库，不再重复计入在途。
- 盘点单改批号、货位或自由项时清零原有的调整数量。
- 按行取消货位时，同一单据其他多货位行的货位不再被一起取消。
- 到货单来源的采购入库单新增其他订单的行后，表头订单号清空。
- 红字其他出入库拒绝负单价；来源单据生成的其他出入库单不能直接删除，只改货位时不重算数量和金额。
- 读取调拨单带调出货位记录。
- 单据读取后再次核对数据权限；生单来源不可读时，预演只返回新单据的 `type`、`id` 和 `state`。
- 合并检验的件数舍入不再出现负数；报检单手工改号时，数量被拒绝不再占用单号。
- 不良品处理单核对检验单表头仓库的权限和审批完成状态；产品合并检验的来源行关闭状态按生产订单行判断。
- 红字材料出库、红字产成品入库在列表和查询中标为红字。
- 修改采购订单时保留行上的浮动换算率。
- 替代料出库在提交前核对新子件行和原子件需用量，不符时整笔回滚。
- 定长编号规则下，自动编号取不到的单号改单号时不再回 409 `code_unissued`；无前缀规则照常检查。
- `stock_shortage` 消息改报现存、可用、预计可用数量。
- 质量单据的权限核对和保存后回读不再截断行数。
- 参照采购订单、到货单、检验单的入库带来源行的辅计量单位和换算率，此前取存货的缺省值。
- 到货、退货、拒收的累计数量按账套小数位逐行核对，不再误拒小数位较多的数量。
- 库存单据写序列号、多货位时按行号和来源行对应明细行。
- 来源单据弃审时锁住并重新核对审核生成的其他出入库单。
- 期初结存单缺保质期和单位时取存货档案的值。

#### 应收应付

- `arap/voucher/redo`：往来分录分在多个科目的单据可以重做。
- `arap/voucher/redo`：明细与分录金额核对不符的，以及现金或银行结算的收付款单、退款单，在写入前拒绝（409）。
- 发票制单的凭证带数量；凭证行和往来明细的列与 U8 制单一致，回写明细项目和摘要。
- 重复制单能识别 U8 客户端修改过的凭证；调用凭证导入前确认没有未结束的事务。
- 多行发票核销、红票对冲不再报余额不符 409。
- 取消红票对冲后红字应收单、应付单表头余额正确。
- 外币销售发票应收审核能取到往来科目。
- 只读账套上，两项例外都命中时可预演 `with_arap_verify`。
- 收付款单的原币、余额和行金额纳入字段权限的金额遮蔽。

#### 总账与期末

- 现金流量项目被引用时不能删除。
- 总账分录和现金流量的另一方可填 0。

#### 档案与报表

- 合并利润表、合并销售的内部销售抵销在金额相抵为零时不再遗漏。
- 删除客户存货对照时，同一客户、存货有多条对照的返回 409，不再一起删掉。

### 移除

- 销售订单表头不再接受 `cshipaddress`；其他入库单、其他出库单表头不再接受 `citemcode`。
- `docs/api-reference.md` 和 Scalar 接口页面；改用 [`docs/ref/`](docs/ref/) 与 [`docs/guide/`](docs/guide/)。

## 开发阶段二（2026-11-15）

升级顺序：先桥，后 API。新增的只读例外项、`taxInvoiceNoFields` 等配置键只有新版桥认得，两端升级完成后再写入；回滚到开发阶段一之前先删除这些配置。

### 新增

- **销售订单表头自定义项写入** `vouchers/so_defines`：写任意销售订单（含已审核、已有下游单据的订单）表头的 `cdefine1`–`cdefine16` 文本列，由调用方给出列、值和判定「空」的附加标记。`fields` 为 1 到 16 项；`expect` 必填，键与 `fields` 完全一致，给出调用方看到的当前值，NULL、空白和 `empty_values`（0 到 8 项）中的值都算空，其余去首尾空白后逐字比较，不符 409 `state_mismatch`（`detail.current`）；订单被他人锁定同码（`detail.reason=locked`）。目标值已全部落库时 `changed:false`。列须是订单表上的文本列，值不超过自定义项档案长度和列宽，否则 400 `bad_request`；行版本乐观锁，写后回读。`cascade: true` 在同一事务里把这些列写到下游发货单 / 退货单、销售出库单和销售发票表头：每张单据的全部来源订单在该列上都是目标值才改，否则跳过（`mixed_sources`、`locked`、`unchanged`）；下游列缺失、不是文本或太窄时 400、什么都不写；超过 200 张 409 `too_many_downstream`。响应带 `cascade` 清单，支持 `dry_run`。写入分类 `(sale_order, so_defines)`，写入策略的操作词表新增 `so_defines`（放行 `vouchers/update` 不连带放行）。客户端 `voucher_so_defines`，命令行 `voucher-so-defines`，MCP 路由目录同步。
- **一张销售发票参照多张发货单**：`vouchers/generate` 的 `sale_invoice`（参照发货单）可用 `sources: [{id, lines}, ...]` 代替 `id` + `lines`（1 到 200 张、合计 1 到 200 行，与 `id`、`lines` 互斥）。各张须蓝字、非期初、已审核、未关闭，且同客户、业务类型、币种、汇率、表头税率；行数量不超过剩余可开票数量。表头取第一张发货单，每行记自己的发货单号，每张来源都加单据锁；响应另有 `source_ids`。客户端 `generate_invoice_from_dispatches`。
- **销售订单、发货单、销售发票的可写标注列**：以下列在保存前按 `INFORMATION_SCHEMA` 列目录核对存在、类型和长度（列须在账套里存在，否则 400 `bad_request`），保存后逐项回读，与请求不同回滚并返回 409 `u8_rejected`，只回读本次请求给出的列。
  - 销售订单表头：`cgatheringplan`、`caddcode`、`cdefine1`–`cdefine16`；表体：`cunitid`、`inum`、`cwhcode`、`cbdefine1`–`99`（`SO_SODetails_extradefine`）。
  - 发货单（参照订单生成）表头：`caddcode`、`cdefine1`–`cdefine16`、表头扩展自定义项 `chdefine1`–`99`（`DispatchList_extradefine`）。
  - 销售发票（蓝字，参照发货单生成）表体：表体扩展自定义项 `cbdefine1`–`99`（`SaleBillVouchs_extradefine`）；红字发票不收表体标注。
  - 纯标注列和扩展自定义项不经 U8 组件，由桥在 `Save` 之后、提交之前的同一事务里写入；档案类字段（收付款协议、收货地址、仓库、计量单位）按档案校验；数量、件数、换算率保存后核对原样落库且满足 数量 = 件数 × 换算率。`vouchers/load` 与预演 `docs` 另带扩展自定义项列；`float` / `real` 类型的扩展自定义项按 6 位小数的十进制文本给出。`meta/fields` 的可写名单随之增加。
- **只读例外**：
  - `type=vouchers` 的项新增 `voucher`（单据类型）：可开放的 (`op`, `voucher`) 由 API 与桥同一张登记表决定，包括销售订单的 `create`、`update`、`close`、`verify`，发货单的 `verify`、`generate`（来源订单），销售发票的 `generate`（来源发货单，单张或 `sources`）、`verify`（只放行复核、弃复）；各项互不连带。
  - 单据项可用 `callers`（API 信任项 `name` 数组）代替 `operators`：验过签的令牌所属信任项命中时放行，不必随人员变动改配置。API 在写路由上以请求体字段 `caller_trust` 把它发给桥（含在 HMAC 签名内），桥不带该字段不命中。信任项 `name` 在信任文件和环境变量项之间必须唯一。审计增加 `read_only_match`，健康检查摘要列出 `callers`。
  - `type=vouchers` 的 `op` 增加 `head_fix`、`so_defines`，`type=archives` 的 `op` 增加 `customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`create`、`delete`；`create` 可列 `district_class`、`customer`，`delete` 只能列 `district_class`。
- **客户档案受控写入**（均走受控 SQL，事务内加锁、`expect` 核对、写后回读，响应带 `before` / `after`）：
  - `archives/customer_fields`：`name`、`abbrname`、`tax_no`、`district`（须为 `DistrictClass` 末级）、`end_date`、`sa_protocol`（须为 `AA_Agreement` 中存在且未停用的编码）；简称撞唯一索引 409 `abbrname_taken`。
  - `archives/customer_person`：专管业务员，按规则同步分管部门和 `Customer_Auth`。
  - `archives/customer_address`、`customer_address_add`、`customer_address_delete`：收货地址的修改、新增、删除，编码被引用 409 `address_in_use`。
  - 409 `state_mismatch` 的 `detail.current` 给出结构化当前值（Python 客户端 `U8CoStateMismatch.current`）。客户端 `arc_customer_fields`、`arc_customer_person`、`arc_customer_address*`，命令行 `arc-customer-*`；`arc_update` 接受 `idempotency_key`。
- **已审核发货单表头修正** `vouchers/head_fix`：只改发货单表头的 `caddcode`、`cPersonCode`，并按规则同步只由这张发货单供货的销售出库单、销售发票；响应的 `undo` 记录实际写入的行，带 `undo` 反向调用可恰好还原。支持 `dry_run`；写入分类 `(dispatch, head_fix)`；客户端 `voucher_head_fix`，命令行 `voucher-head-fix`。
- **发票号检索**：配置 `taxInvoiceNoFields`（账套 → `SaleBillVouch` 表头文本列）后，销售发票 `vouchers/search` 的 `code_like` 同时匹配该列；销售发票、应收应付单可按 `settled` 筛选，列表行另有 `tax_invoice_no`、`amount`、`open_amount`、`settled`。账龄分析与经营管理往来账期每项另有 `max_overdue_days`、`oldest_overdue_date`。
- **排序**：`vouchers/search`、`reports/order_execution` 新增 `order`（`asc` 缺省，`desc` 最新在前，keyset 游标）；旧桥回「未知字段」时 API 去掉 `order` 重试一次并以 `order_applied: false` 提示。
- **报表**：
  - 质量：`reports/qm_indicators`、`reports/qm_pass_rate`。
  - 生产：`reports/production_daily`、`reports/mo_progress`、`reports/mo_consumption`。
  - 库存：`reports/stock_age`；`reports/stock_summary` 新增 `include_amount`。
  - 采购：`reports/purchase_analysis`、`reports/arrival_otif`。
  - 销售：`reports/open_orders`、`reports/sales_price_history`、`reports/customer_churn`。
  - 收付款与现金流：`reports/receipts_payments`、`reports/notes_due`、`reports/cash_flow`。
  - 账务核对：`reports/close_check`、`reports/ia_anomalies`、`reports/cost_unit`。
  - 字段权限（`AA_ColumnAuth`）同样作用于这些报表和相应的单据读取：被拒绝的金额字段连同同行其他金额置 `null`，响应带 `masked_fields`；会遮蔽金额时不再按金额排序、截断。
- **经营管理与库存**：
  - 经营管理（`mgmt/*`）、公司间对账与合并试算一次最多 8 个账套。
  - `mgmt/sales` 新增 `group_by: inventory_class`（`class_grade`、`inv_class`）和关联方标注（`ic_customers`、`ic_account`、`ic_totals`）。
  - `mgmt/cash_stock` 新增 `sections`、`class_grade`、`inv_class`；产量按存货分类。
  - `stock/current` 每行新增 `inv_unit`，并接受 `nonzero`。

### 变更

- 桥按操作员编码把需要登录的请求固定到一个写线程，同一操作员的请求逐笔执行，不再因同时登录回 422「登录状态不是 0」。代价是同一操作员并发请求排队；读路由和 `login-check` 排队超过 75 秒、写路由超过 45 秒回 503 `busy_timeout`（可重试）。健康检查新增 `pinning`、`worker_queued`。
- 桥「登录状态不是 0」自愈：同一操作员连续 `wedgedLoginRecycle`（缺省 2，0 关闭）次卡住后换掉其固定写线程；换线程后仍卡住时可请求重启进程（`wedgedLoginRestart`，只在以服务运行且失败动作允许时生效）。桥自己结束进程一律记入 `<root>\bridge-failfast.log`。新增审计事件 `login_wedged`、`worker_recycled`、`login_probe`、`restart_requested`，健康检查新增 `wedged_logins`。
- `mgmt/sales`、`mgmt/arap`、`mgmt/overview` 不再依赖总账水位：`mgmt/meta` 因功能权限不足读不到的账套照样出报表，某一部分无权限时只缺这一部分（`missing`、`missing_reasons`、`missing_sides`）。
- 经营管理和公司间汇总在全部账套都因功能权限不足失败时回 403 `no_permission`（原为 503 `unavailable`）。
- 只读例外的操作员比较统一为只忽略 ASCII 字母大小写；API 的 `vouchers/generate` 对显式 `"source_type": null` 回 400 `bad_request`，与桥一致。
- 有字段权限对象的单据，`vouchers/load` 的 `state.settled` 与金额组一起遮蔽。

### 修复

- 销售订单修改：数量重算不再冲掉本次请求给出的价格，只改数量时含税单价不再逐次漂移。
- `customer_fields` 改简称撞唯一索引时由 500 改为 409 `abbrname_taken`；API 错误体的 `field` 在 409 上同样转出。
- 只读例外的放行判断要求规则的 `op` 是该 `type` 可开放的 op，绕过配置加载直接构造的规则不放行 `archives/update`。
- 桥 `reports/mgmt/sales` 在 `group_by` 含 `period` 且起止期间相同时不再生成只有 `ELSE` 的 `CASE`。
- 桥停止服务时自己结束进程的记账规则：只有 `OnStop` 返回前向 SCM 报已停止成功才不记，其余一律记。

## 开发阶段一（2026-10-04）

### 新增

- **桥**（`co/bridge`）：U8 应用服务器上的 32 位 Windows 服务。每个请求以调用方提供的 U8 操作员登录，调用 U8 业务组件或执行只读查询，提交后在新连接上回读确认。HMAC 签名请求、口令逐次 AES 加密、来源 IP 白名单、账套白名单；写线程池与只读 SQL 线程池、按单据加锁、写闸门、登录缓存与登录复用、看门狗；审计日志；签名自检（`--check-signatures`）；许可点数采样与保护。
- **API 服务**（`api/u8co_api`）：FastAPI 发布 `/v1/co/*` 和 OpenAPI 3.1。OIDC 令牌离线校验，读、写、经营管理、权限评估四类权限，账套白名单与令牌账套声明，限流，按账套分流到多个桥，审计。
- **单据**：销售、采购、库存、生产、质量和应收应付单据的读取、新增、修改、删除、审核、关闭、锁定和参照生单；质量单据审批流；采购结算（含手工结算）。
- **总账与应收应付**：总账凭证读取、列表、新增、修改、作废、审核、出纳签字、删除、记账、红字冲销；应收应付核销、取消核销、自动核销、制单、取消制单；票据登记与处理。
- **基础档案、列表与报表**：基础档案读取、列表、新增、修改、删除；单据与票据列表（筛选、只取主键、按 rowversion 增量同步）；现存量；科目余额、辅助核算余额、往来余额与账龄、库存台账、收发存汇总、期初余额、固定资产等只读报表；账套体检 `reports/account_readiness`。
- **经营管理与公司间**：多个账套的利润表、销售毛利、往来账期、资金与存货、关键指标（可合并）；公司间对账、多账套汇总、合并试算和买方生单。需要单独的经营管理权限。
- **按人员的权限**：读取可绑定到 U8 操作员，继承其功能权限、记录权限和字段权限；被遮蔽的字段返回 `null` 并列在 `masked_fields`；`perm/snapshot`、`perm/evaluate` 查询有效权限。
- **只读账套**：桥 `readOnlyAccounts` 与 API `U8CO_READONLY_ACCOUNTS` 中的账套只开放读取，写路由 403 `account_read_only`。
- **写入策略**：桥 `writePolicyFile` 与 API `U8CO_WRITE_POLICY_FILE`，按账套 × 单据类型 × 操作放行；冻结、时段、操作员、行数和金额上限、写入限额、许可点数保护；热加载，策略失效即拒写。
- **复现写入（第二级写入）**：月末结账、存货核算记账与期末处理、期初记账与期初单据、库存期初结存单、坏账、汇兑损益、应付票据、总账取消记账、期间损益结转与自定义转账。按 U8 界面执行的 SQL 写入，已在测试账套上实测核对。**缺省关闭**：桥 `enableReplicatedWrites`（缺省 `false`）未开启时 403 `feature_disabled`；开启后仍只对 `testAccounts` 中的账套开放，其他账套 403 `test_account_only`。健康检查报告 `replicated_writes`。
- **面向程序与代理**：全部写路由支持预演（`dry_run`）和幂等键（`Idempotency-Key`、`idempotency/get`）；结构化错误（`retryable`、`field`、`hint`）；名称解析 `archives/resolve`；字段元数据 `meta` 与字段标签 `meta/fields`；单据查询 `vouchers/search`；批量读取 `vouchers/load_many`、`archives/get_many`；响应裁剪 `fields`、`compact`。
- **客户端与命令行**（`co/client`）：直接调用桥的 Python 库和 CLI。
- **MCP 服务**（`mcp/`）：本地 stdio MCP 服务 `u8co-mcp`（仅用 Python 标准库），可接入 Claude Code、Claude Desktop、Cursor；只读模式；经营管理查询工具；多人共用的 HTTP 方式。
- **单据事件**（`events/`）：轮询单据、票据、应收应付处理、总账凭证和基础档案的变化，写入 Redis Streams；断电不丢、至少一次投递、按 `event_id` 去重。

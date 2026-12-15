---
title: 测试账套维护
summary: 复制、刷新、删除、清理与收编测试账套的维护类接口，以及五层纵深结构性生产保护机制。
---

测试账套维护接口（`/v1/co/accounts/*`）属于独立的**维护类**（既不是业务读，也不是业务写）：不传 U8 操作员口令，不经过业务账套白名单（`U8CO_ACCOUNTS`）与写入策略，而是由 API 鉴权后转发给桥；桥与 U8 系统管理（`Admin.exe`）一致，复用 U8 登录组件给出的数据库连接（`AccConnStore`，切至 `master` 库，仅存内存不落盘/不写审计）执行 SQL Server 备份、还原与 `UFSystem` 注册。命令行 `accounts *` 一律通过 `u8co-api`（Bearer 令牌 + `account_ops: true`）调用，绝不直连桥。

> **前置条件（桥重启后）**：若未配置 `sql.json`，桥重启后在首次发生任意一次 U8 登录之前尚无可用数据库连接，此时调用任意 `accounts/*` 接口或命令行 `accounts *` 会返回 **503 `unavailable`**（提示「需先有一次 U8 登录」）。桥在受理请求前会同步探测候选种子是否具备 `sysadmin` 角色（`IS_SRVROLEMEMBER`）：若 `sql.json` 权限不足会自动跳过并改用具备 `sysadmin` 的 U8 登录连接；无可用 `sysadmin` 连接时直接同步返回 **503 `unavailable`**（不会先返回 200 任务再在后台失败）。

## 五层纵深结构性生产保护 {#protection}

以下五层保护共同构成纵深防线（其中第 1、3 层分别覆盖 API/桥正式账套拦截与配置目标范围，第 2 层的 `adopt` 额外受 `msdb.restorehistory` 独立还原历史约束），协同阻止误操作正式账套：

1. **生产与只读账套永不为目标**：API 侧直接拒绝 `U8CO_READONLY_ACCOUNTS` 中的只读账套作为 `target`（403 `account_protected`），不因测试通道同时列在 `U8CO_ACCOUNTS` 而拦截；桥侧同时拒绝 `readOnlyAccounts` 以及位于 `allowedAccounts` 且不在 `testAccounts` 中的生产业务账套（并在启动时拒绝 `accountOps.targets` 与其重叠）。它们只允许作为 `copy` / `refresh` 的来源（`source`），且只通过 `BACKUP DATABASE ... WITH COPY_ONLY` 和 `SELECT` 只读访问，绝不修改来源库或来源的 `UA_Identity`。
2. **桥自有标记表与独立来源证明**：桥在新建或收编的测试账套 `UFDATA` 库内写入 `dbo.u8co_test_account`（含 `target_acc`、`source_acc`、`created_at`、`updated_at`、`created_by`、`version`、`provenance_kind`、`provenance_detail`）。`refresh` 只接受携带有效标记且 `target_acc` 与目标账套号一致的账套（否则 403 `account_not_marked`）；`copy` 只允许目标账套号在 `UFSystem` 全部核心表、运行期表与 `sys.databases` 中完全不存在（否则 409 `account_exists`）；`adopt` 必须由 `msdb.dbo.restorehistory` 证明目标 `UFDATA` 最近一次完整还原来自**另一个不同数据库**的备份且与请求 `source` 一致，否则一律 409 `adopt_unverified`，并先写入带来源证明的标记表再执行 `UFSystem` 改名（改名失败则撤回标记）。
3. **显式配置范围与受保护名单**：`config.json` 中 `accountOps` 缺省关闭（403 `feature_disabled`）；启用后必须配置专用 `secretFile`、`namePrefix`、`targets`、`dataRoot`、`backupRoot`，目标账套必须落在 `targets`（如 `"801-803"`）之内且不在 `protect` 列表中。`dataRoot`、`backupRoot` 禁止与 `u8Home` 或运行目录重叠；复制与刷新前通过 `xp_fixeddrives` 校验数据盘与备份盘可用空间（不足时 409 `insufficient_disk`）。
4. **`UFSystem` 词法语法守卫、事务级应用锁与同批 `@@ROWCOUNT` 校验**：
   - **词法与语法守卫**：所有 `UFSystem` 写入语句均由共享词法器 `SqlLexer` 切分（正确处理方括号 `]]` 与双引号 `""` 转义标识符，拒绝注释与多语句）并由 `AccountSqlGuard` 严格按单语句文法校验：只允许单条 `DELETE [TOP (n)] FROM UFSystem.dbo.[表] [WITH (ROWLOCK)] WHERE [账套列] = N'<target>'`、`INSERT INTO UFSystem.dbo.[表] [WITH (ROWLOCK)] (...) VALUES/SELECT (..., N'<target>', ...)`（`INSERT…SELECT` 尾部严格限定同表 `WHERE [账套列] = N'<source>'` 或 `#u8co_*` 分批临时表），以及收编改名专用的 `UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = @accName WHERE [cAcc_Id] = N'<target>'`；禁止任何多语句、别名、第二条 DML、`OR`、`UNION`、表锁提示与注释。
   - **强制测试账套名前缀与提交前回读校验**：`accountOps.enabled: true` 时必须配置 `accountOps.namePrefix`（缺省模板 `{prefix}{target} {sourceName}`，按 `UA_Account.cAcc_Name` 目录列长度 40 字符截断）。`copy` 传入的自定义 `name` 若未以 `namePrefix` 开头立即返回 400；`copy` / `refresh` / `adopt` 在 `UFSystem` 事务内写入目标账套名后、提交前回读 `UA_Account.cAcc_Name`，若未以 `namePrefix` 开头或与预期不符则立即 `ROLLBACK` 并返回 409 `name_prefix_mismatch`。`adopt` 会将已有测试通道账套按模板统一更名，确保前缀位于名称开头；`list` 展示当前账套名。
   - **同批 `@@ROWCOUNT` 校验与防锁升级**：不扫描或锁住非目标行，仅对小型核心表加 `ROWLOCK, UPDLOCK`，对 `UA_HoldAuth` 及运行期表不做全量 `UPDLOCK` 扫描以避免 `>= 5000` 行表级锁升级。事务开始时在 `master` 上获取的事务级排他应用锁（`sp_getapplock`，`LockOwner='Transaction'`）**仅用于串行化桥自身的维护事务**，并不与 U8（`Admin.exe`、登录写入 `UA_Task`/`UA_Message` 等）互斥；非目标行的安全由「每条 DML 均经守卫强制字面量过滤目标账套」保证，而目标行若在维护期间被 U8 并发改动，则由逐句同批 `@@ROWCOUNT` 校验（每条 DML 包装为 `SET NOCOUNT ON; <单条已校验 DML>; SELECT CAST(@@ROWCOUNT AS bigint);`，不受触发器影响）与提交前最终计数复核立即发现并 `ROLLBACK`（fail-closed，返回 409 `rowcount_mismatch`）。`UA_HoldAuth`、`UA_Log`（登录日志，外键引用账套，单个测试账套可达数万行）与超出批大小的运行期表均按 `< 5000` 行分批 `WITH (ROWLOCK)` 删除，并设硬性批数上限 `ceil(expected / batchSize) + 1`；配合短 `LOCK_TIMEOUT`（缺省 `5000` ms）及 `1222`/`1205` 自动回滚重试（`txnRetries`）。
   - **无 `REPLACE` 还原**：所有 `RESTORE` 均先读 `RESTORE FILELISTONLY`、校验文件路径不与 `sys.master_files` 冲突，再带 `MOVE` 且不带 `REPLACE` 执行；来源库名直接取 `UA_AccountDatabase.cDatabase` 登记值。
5. **强制独立密钥、API 维护权限、持久化并发锁与通道拦截**：API 仅放行信任项显式配置 `account_ops: true` 且令牌有读或写权限的调用方；API 侧须配置 `U8CO_ACCOUNT_OPS_SECRET_FILE`（未配置直接返回 503 `unavailable`，不回退普通桥密钥），桥启用 `accountOps` 时亦**必须**配置对应独立 `accountOps.secretFile`，可选配 `accountOps.allowedClients`；命令行一律走 API，不直连桥。并发锁同时持久化到 `<root>\account-jobs\active.lock` 与 SQL Server 会话级 `sp_getapplock`（409 `job_busy`）；预检及删库前再次检测通道快照、独占态与会话标记文件（同时检查桥主机本地路径与 SQL 主机 `xp_fileexist`，409 `lane_busy`），若删库失败自动尝试恢复 `MULTI_USER`。每步均写审计日志，用户侧不暴露原始 SQL 或异常堆栈。

> **关于 `systemBackup`**：`accountOps.systemBackup: true` 会在操作前对 `UFSystem` 做一次 `COPY_ONLY` 备份留档，但**不要用恢复 `UFSystem` 备份作为回退手段**——恢复旧的 `UFSystem` 会回退期间正式账套推进的 `UA_Identity` 计数器，导致生产单据主键冲突。失败或中断后的清理应使用 `accounts/cleanup`（仅限失败/中断的 `copy` 任务）或 `accounts/delete`。

## 预演、异步任务、失败恢复与清理 {#async-and-dry-run}

- `copy`、`refresh`、`delete`、`cleanup` 均支持查询参数 `?dry_run=true`：同步执行全部前置检查与完整的 `UFSystem` 事务（含同批 `@@ROWCOUNT` 校验）随后回滚，不执行备份/还原/删库，返回 `rowcount_ok: true` 与拟操作的库、文件、磁盘检查与行计数计划（API 对同步预演自动放宽读超时至至少 300 秒，客户端与命令行同步预演读超时自动放大至高于 API 超时避免提前断连占锁）。正式执行无需先跑预演。
- 正式执行（省略 `dry_run` 或 `dry_run=false`）立即返回 `job_id`（格式如 `copy_802_20261215120000_abcd1234`）与 `status: "running"`，后台线程继续运行，客户端断开不影响任务进度；桥停止时会短暂等待（最多 20 秒），若在 `RESTORE` 阶段被迫中止，重启后任务标为 `interrupted`，此时若 SQL Server 存在半还原数据库需人工核查并清理后再试。
- **创建证明与安全清理（仅限 `copy`）**：`copy` 任务仅在单库 `RESTORE` 成功后记录 `database_id`、`create_date` 与 `restore_history_id` 创建证明，`ufsystem_registered` 仅在事务提交成功后置位；若 `copy` 在尝试提交 `UFSystem` 事务前失败并触发自动清理，会核对创建证明后删库并标记 `cleaned_by: "auto"`，一旦事务已尝试提交或已登记提交则跳过自动删库，绝不留下无库注册。`accounts/cleanup`（或无标记时的 `accounts/delete`）**只认未清理的失败/中断 `copy` 任务记录且严格核对数据库创建证明**，绝不仅凭库名删库；若 `msdb` 还原历史已被例行清理但 `database_id` 与 `create_date` 均匹配，仍放行清理并在结果中以 `msdb_restore_history_missing` 如实回报。已成功、已清理的任务，或目标已存在更新成功任务/其他任务标记时一律 409 拒绝。
- **刷新失败恢复**：若 `accounts/refresh` 在删库或还原之后失败，可能导致目标库与 `UFSystem`（尤其是 `UA_Identity`）不一致；`accounts/cleanup` 不接受 `refresh` 任务，请重新执行 `accounts/refresh`，或先 `accounts/delete` 再 `accounts/copy`。
- **临时备份清理**：任务结束或失败时仅删除本任务在 `accountOps.backupRoot` 下生成的临时 `.bak` 文件；桥通过当前 SQL 连接查询 `SERVERPROPERTY('ComputerNamePhysicalNetBIOS')` 与本机名比对判断是否同机（不依赖连接地址写法），远端 SQL 主机时如实回报 `remote_sql_left` 而不误报已删。

## 新建测试账套后的通道收尾 {#post-copy-lane}

`copy` 还原出的目标库默认归属于当前 U8 数据库登录（通常为 `sa`）。若要在 `co/e2e` 测试通道上使用，需按通道约定：

- 在桥配置 `accountOps.dbOwners`（按账套号映射通道 SQL 登录，如 `{"802": "DOMAIN\\u8co-lane"}`）自动执行 `ALTER AUTHORIZATION`，或在复制后手工授权；
- 将新通道登录加入 `scripts/lane/install-release-proc.sql` 并重新安装 `master.dbo.u8co_release_db` 授权（`refresh` 会自动保留目标库原有非 `sa` 属主）。

## 复制新建测试账套 {#copy}

从来源账套复制新建一个带标记的测试账套。

```op
POST accounts/copy
```

```json 请求
{"source": "801", "target": "802", "name": "【测试】802 示例公司"}
```

```json 响应
{"ok": true, "action": "copy", "source": "801", "target": "802", "job_id": "copy_802_20261215120000_abcd1234", "status": "running"}
```

如需在新建时从桥配置的来源账套（`accountOps.referenceAccount`）合并特定操作员权限，可传 `keep_operators`（未配置 `referenceAccount` 时传非空 `keep_operators` 会返回 400）。

命令行（经 API）：`accounts copy --api-url https://u8co.example.com --token-file <令牌文件> --source 801 --target 802 [--name 【测试】802 示例公司] [--dry-run] [--wait]`。

## 刷新测试账套 {#refresh}

按目标账套标记中记录的来源重新备份还原并刷新目标账套，同时保留 `accountOps.keepOperators` 与请求 `keep_operators` 在目标账套上的 `UA_HoldAuth` 权限行。

```op
POST accounts/refresh
```

```json 请求
{"target": "802", "keep_operators": ["op001"]}
```

```json 响应
{"ok": true, "action": "refresh", "target": "802", "job_id": "refresh_802_20261215120000_abcd1234", "status": "running"}
```

命令行（经 API）：`accounts refresh --api-url https://u8co.example.com --token-file <令牌文件> --target 802 [--keep-operator op001] [--dry-run] [--wait]`。

## 删除测试账套 {#delete}

删除带标记测试账套在 `UFSystem` 中的目标行注册与对应的两个数据库；若目标因维护任务中途失败尚未写入标记，可按该目标最近一次失败或中断任务登记的产物定向清理。

```op
POST accounts/delete
```

```json 请求
{"target": "802"}
```

```json 响应
{"ok": true, "action": "delete", "target": "802", "job_id": "delete_802_20261215120000_abcd1234", "status": "running"}
```

命令行（经 API）：`accounts delete --api-url https://u8co.example.com --token-file <令牌文件> --target 802 [--dry-run] [--wait]`。

## 清理失败维护任务残留 {#cleanup}

按失败或中断的账套维护任务 id 精确清理该任务记录已创建的残留产物（数据库、临时备份文件与 `UFSystem` 目标行注册），即使未及写入标记也可安全回收，未记录的产物绝不删除。

```op
POST accounts/cleanup
```

```json 请求
{"job_id": "copy_802_20261215120000_abcd1234"}
```

```json 响应
{"ok": true, "action": "cleanup", "target": "802", "source_job_id": "copy_802_20261215120000_abcd1234", "job_id": "cleanup_802_20261215120500_ef012345", "status": "running"}
```

命令行（经 API）：`accounts cleanup --api-url https://u8co.example.com --token-file <令牌文件> --job-id copy_802_20261215120000_abcd1234 [--dry-run] [--wait]`。

## 收编已有测试账套 {#adopt}

为此前经 U8 系统管理等其他途径建立的测试账套一次性写入桥标记表（`dbo.u8co_test_account`），之后方可刷新或删除。`confirm` 必须与 `target` 完全一致，且 `msdb.dbo.restorehistory` 必须证明目标库最近一次完整还原来自不同来源库且与 `source` 匹配，收编时会在 `UFSystem` 事务内按 `nameTemplate` 将目标账套更名为以 `accountOps.namePrefix` 开头的名称并在提交前校验，证明详情写入标记表；否则返回 409 `adopt_unverified`。

```op
POST accounts/adopt
```

```json 请求
{"target": "802", "source": "801", "confirm": "802"}
```

```json 响应
{"ok": true, "target": "802", "source": "801", "name": "【测试】802 示例公司", "data_db": "UFDATA_802_2024", "meta_db": "UFMeta_802", "marker_table": "UFDATA_802_2024.dbo.u8co_test_account", "adopted_at": "2026-12-15T00:00:00Z", "provenance": {"kind": "adopt_restore_history", "restore_history_id": 1001, "source_database": "UFDATA_801_2024"}}
```

命令行（经 API）：`accounts adopt --api-url https://u8co.example.com --token-file <令牌文件> --target 802 --source 801 --confirm 802`。

## 列出已标记测试账套 {#list}

列出当前携带有效桥标记的测试账套信息与磁盘容量。

```op
GET accounts/list
```

```http 请求
GET /v1/co/accounts/list
```

```json 响应
{"ok": true, "items": [{"number": "802", "name": "【测试】802 示例公司", "source": "801", "begin_year": 2024, "copied_at": "2026-12-15T00:00:00Z", "updated_at": "2026-12-15T00:00:00Z", "created_by": "tool:tool-a", "provenance_kind": "copy", "data_db": "UFDATA_802_2024", "meta_db": "UFMeta_802", "size_mb": 512}]}
```

命令行（经 API）：`accounts list --api-url https://u8co.example.com --token-file <令牌文件>`。

## 查询任务状态 {#job}

查询异步账套维护任务的执行状态、各步骤耗时、登记产物、计划、结果、错误或重启中断后的清理信息。

```op
GET accounts/jobs/{id}
```

```http 请求
GET /v1/co/accounts/jobs/copy_802_20261215120000_abcd1234
```

```json 响应
{"ok": true, "id": "copy_802_20261215120000_abcd1234", "action": "copy", "status": "succeeded", "source": "801", "target": "802", "created_at": "2026-12-15T00:00:00Z", "updated_at": "2026-12-15T00:01:00Z", "finished_at": "2026-12-15T00:01:00Z", "last_completed_step": "cleanup_temp_backups", "steps": [{"name": "preflight", "status": "succeeded", "duration_ms": 120}], "artifacts": {"backup_files": [], "databases": ["UFDATA_802_2024", "UFMeta_802"], "ufsystem_registered": true, "marker_written": true}}
```

命令行（经 API）：`accounts job --api-url https://u8co.example.com --token-file <令牌文件> --id copy_802_20261215120000_abcd1234`。

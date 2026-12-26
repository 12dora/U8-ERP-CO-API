---
title: 测试账套维护
summary: 复制、刷新、删除、清理与收编测试账套的维护类接口，以及五层纵深结构性生产保护机制。
---

测试账套维护接口（`/v1/co/accounts/*`）属于独立的**维护类**，既不是业务读，也不是业务写：

- 不传 U8 操作员口令，不经过业务账套白名单（`U8CO_ACCOUNTS`）与写入策略；由 API 鉴权后转发给桥。
- 桥与 U8 系统管理（`Admin.exe`）一致，复用 U8 登录组件给出的数据库连接执行 SQL Server 备份、还原与 `UFSystem` 注册。该连接仅存内存，不落盘、不写审计。
- 命令行 `accounts *` 一律通过 `u8co-api` 调用（Bearer 令牌 + `account_ops: true`），不直连桥。

> **前置条件**：未配置 `sql.json` 时，桥重启后须先发生一次任意 U8 登录，才有可用的数据库连接。此前调用 `accounts/*` 返回 **503 `unavailable`**（提示「需先有一次 U8 登录」）。
>
> 维护连接须具备 `sysadmin` 角色。`sql.json` 权限不足时改用具备 `sysadmin` 的 U8 登录连接；两者都没有时直接返回 **503 `unavailable`**，不创建任务。

## 五层纵深结构性生产保护 {#protection}

五层保护共同阻止误操作正式账套：

1. **生产与只读账套永不为目标。**
   - API 拒绝以 `U8CO_READONLY_ACCOUNTS` 中的账套作为 `target`（403 `account_protected`），即使它同时列在 `U8CO_ACCOUNTS`。
   - 桥拒绝 `readOnlyAccounts`，以及在 `allowedAccounts` 且不在 `testAccounts` 中的业务账套；`accountOps.targets` 与它们重叠时桥不启动。
   - 这些账套只能作为 `copy` / `refresh` 的来源（`source`），只经 `BACKUP DATABASE ... WITH COPY_ONLY` 和 `SELECT` 只读访问，来源库和来源的 `UA_Identity` 不被修改。
2. **桥自有标记表与独立来源证明。**
   - 桥在新建或收编的测试账套 `UFDATA` 库内写标记表 `dbo.u8co_test_account`（含 `target_acc`、`source_acc`、`created_at`、`updated_at`、`created_by`、`version`、`provenance_kind`、`provenance_detail`）。
   - `refresh` 只接受带有效标记且 `target_acc` 与目标账套号一致的账套，否则 403 `account_not_marked`。
   - `copy` 要求目标账套号在 `UFSystem` 全部核心表、运行期表与 `sys.databases` 中都不存在，否则 409 `account_exists`。
   - `adopt` 要求有独立的还原历史证明，否则 409 `adopt_unverified`，见[收编](#adopt)。
3. **显式配置范围与受保护名单。**
   - `config.json` 的 `accountOps` 缺省关闭（403 `feature_disabled`）。
   - 启用后必须配置专用 `secretFile`、`namePrefix`、`targets`、`dataRoot`、`backupRoot`。
   - 目标账套必须在 `targets`（如 `"801-803"`）之内且不在 `protect` 列表中。
   - `dataRoot`、`backupRoot` 不得与 `u8Home` 或运行目录重叠。
   - 复制与刷新前检查数据盘与备份盘可用空间，不足时 409 `insufficient_disk`。
4. **`UFSystem` 写入守卫与校验。**
   - 只允许单条、按目标账套号过滤的 `DELETE`、`INSERT` 和收编改名用的 `UPDATE`；多语句、别名、`OR`、`UNION`、表锁提示与注释一律拒绝。
   - 每条 DML 随即核对 `@@ROWCOUNT`，提交前再核对最终计数。维护期间目标行被 U8 并发改动时回滚，409 `rowcount_mismatch`。
   - 账套名前缀：`accountOps.enabled: true` 时必须配置 `accountOps.namePrefix`（缺省模板 `{prefix}{target} {sourceName}`，按 `UA_Account.cAcc_Name` 列长度 40 字符截断）。
   - `copy` 的自定义 `name` 不以 `namePrefix` 开头时 400。
   - `copy` / `refresh` / `adopt` 提交前回读账套名，不以 `namePrefix` 开头或与预期不符时回滚，409 `name_prefix_mismatch`。
   - 还原前读 `RESTORE FILELISTONLY` 校验文件路径不冲突，带 `MOVE`、不带 `REPLACE` 执行。
5. **独立密钥、API 维护权限、并发锁与通道拦截。**
   - API 只放行信任项配置了 `account_ops: true` 且令牌有读或写权限的调用方。
   - API 须配置 `U8CO_ACCOUNT_OPS_SECRET_FILE`（未配置返回 503 `unavailable`，不回退普通桥密钥）。
   - 桥启用 `accountOps` 时必须配置对应的独立 `accountOps.secretFile`，可选 `accountOps.allowedClients`。
   - 同时只允许一个维护任务，并发时 409 `job_busy`。
   - 目标账套被测试通道占用时 409 `lane_busy`（预检和删库前各检查一次）；删库失败时尝试恢复 `MULTI_USER`。
   - 每步写审计日志，响应不暴露原始 SQL 或异常堆栈。

<details markdown="1"><summary>U8 实现</summary>

- `UFSystem` 写入语句由词法器 `SqlLexer` 切分，`AccountSqlGuard` 按单语句文法校验。允许的形式：
  - `DELETE [TOP (n)] FROM UFSystem.dbo.[表] [WITH (ROWLOCK)] WHERE [账套列] = N'<target>'`。
  - `INSERT INTO UFSystem.dbo.[表] ... VALUES/SELECT`，写入值为 `N'<target>'`；`INSERT…SELECT` 的来源限定同表 `WHERE [账套列] = N'<source>'` 或 `#u8co_*` 分批临时表。
  - `UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = @accName WHERE [cAcc_Id] = N'<target>'`。
- 小型核心表加 `ROWLOCK, UPDLOCK`；`UA_HoldAuth`、`UA_Log` 与超出批大小的运行期表按少于 5000 行分批删除，避免表级锁升级。
- 事务级应用锁（`master` 上的 `sp_getapplock`）只串行化桥自身的维护事务，不与 U8 互斥。
- 短 `LOCK_TIMEOUT`（缺省 5000 ms），`1222` / `1205` 回滚后重试（`txnRetries`）。
- 并发锁持久化在 `<root>\account-jobs\active.lock` 与 SQL Server 会话级 `sp_getapplock`。

</details>

> **关于 `systemBackup`**：`accountOps.systemBackup: true` 在操作前对 `UFSystem` 做一次 `COPY_ONLY` 备份留档。**不要用恢复 `UFSystem` 备份作为回退手段**：它会回退期间正式账套推进的 `UA_Identity` 计数器，导致生产单据主键冲突。失败或中断后用 `accounts/cleanup`（仅限失败、中断的 `copy` 任务）或 `accounts/delete` 清理。

## 预演、异步任务、失败恢复与清理 {#async-and-dry-run}

- **预演**：`copy`、`refresh`、`delete`、`cleanup` 支持查询参数 `?dry_run=true`。
  - 同步执行全部前置检查与完整的 `UFSystem` 事务后回滚，不执行备份、还原、删库。
  - 返回 `rowcount_ok: true` 与拟操作的库、文件、磁盘检查和行数计划。
  - API 对同步预演的读超时放宽到至少 300 秒，客户端与命令行的读超时高于 API。
  - 正式执行前不要求先预演。
- **正式执行**（省略 `dry_run` 或 `dry_run=false`）：立即返回 `job_id`（如 `copy_802_20261215120000_abcd1234`）与 `status: "running"`。
  - 任务在后台运行，客户端断开不影响进度。
  - 桥停止时最多等待 20 秒。`RESTORE` 阶段被中止时，重启后任务标为 `interrupted`；SQL Server 上若有半还原的数据库，须人工核查清理后再试。
- **`copy` 失败的自动清理**：
  - `copy` 在单库 `RESTORE` 成功后记录创建证明（`database_id`、`create_date`、`restore_history_id`），事务提交成功后才置 `ufsystem_registered`。
  - 提交 `UFSystem` 事务之前失败：核对创建证明后自动删库，标记 `cleaned_by: "auto"`。
  - 已尝试提交或已登记提交：不自动删库。
- **手动清理**：`accounts/cleanup`（或无标记时的 `accounts/delete`）只处理未清理的失败、中断 `copy` 任务，并核对数据库创建证明，不会只凭库名删库。
  - `msdb` 还原历史已被清理但 `database_id` 与 `create_date` 匹配时仍清理，结果中带 `msdb_restore_history_missing`。
  - 任务已成功或已清理，或目标已有更新的成功任务、其他任务的标记时 409。
- **刷新失败恢复**：`accounts/refresh` 在删库或还原之后失败，可能使目标库与 `UFSystem`（尤其是 `UA_Identity`）不一致。`accounts/cleanup` 不接受 `refresh` 任务；重新执行 `accounts/refresh`，或先 `accounts/delete` 再 `accounts/copy`。
- **临时备份清理**：任务结束或失败时只删除本任务在 `accountOps.backupRoot` 下生成的 `.bak`。SQL Server 在另一台主机时不删，结果中带 `remote_sql_left`。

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

按目标账套标记中记录的来源重新备份、还原，刷新目标账套。

保留 `accountOps.keepOperators` 与请求 `keep_operators` 在目标账套上的 `UA_HoldAuth` 权限行。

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

删除带标记测试账套在 `UFSystem` 中的目标行注册与对应的两个数据库。

目标因维护任务中途失败、尚未写入标记时，按该目标最近一次失败或中断任务登记的产物清理。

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

按任务 id 清理失败或中断的账套维护任务留下的产物：数据库、临时备份文件与 `UFSystem` 目标行注册。

- 未及写入标记的产物也能清理。
- 任务没有记录的产物不删除。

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

为经 U8 系统管理等其他途径建立的测试账套写入桥标记表（`dbo.u8co_test_account`），之后才能刷新或删除。条件：

- `confirm` 与 `target` 完全一致。
- `msdb.dbo.restorehistory` 证明目标 `UFDATA` 最近一次完整还原来自另一个数据库的备份，且与 `source` 一致；否则 409 `adopt_unverified`。

执行时：

- 先写入带来源证明的标记表，再在 `UFSystem` 事务内按 `nameTemplate` 将账套名修改为以 `accountOps.namePrefix` 开头，提交前校验。
- 改名失败时撤回标记。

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

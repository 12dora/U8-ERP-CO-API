---
title: 错误码
summary: 错误体结构、全部错误码、桥与 API 的差异、重试规则。
---

程序只按 `code`、`retryable`、`field` 判断，不要按 `message` 或 `hint` 的文字判断。

## 错误体 {#shape}

API 的错误体（桥的形状见[下文](#bridge-vs-api)）：

```json
{"error": {"code": "bad_request", "message": "请求参数无效：lines.0.cinvcode", "retryable": false,
           "field": "lines.0.cinvcode", "hint": "…"}}
```

| 键 | 在哪 | 说明 |
| --- | --- | --- |
| `code` | 总有 | 错误码，见[错误码表](#codes) |
| `message` | 总有 | 中文说明。U8 拒绝时带回 U8 的文本：API 转出前去掉控制字符、截到 300 字符，403、409 里 5 个及以上的编码清单折成「首项 等 N 项」。500 对调用方只写「内部错误」，细节只进桥的审计日志 |
| `retryable` | 仅 API，总有 | 布尔。`true` 表示请求没有执行，按 `Retry-After` 稍后重发；其余一律 `false`，`outcome_unknown` 也是 `false`，见[重试](#retry) |
| `field` | 可定位具体字段时 | 出错字段在请求体中的路径。桥在 401 以外的 4xx 上均可能返回；API 在 400、409 及 403 `operator_forbidden` 上转出（409 如 `abbrname_taken` 的 `fields.abbrname`） |
| `hint` | 可能省略 | 简短的中文处理建议。桥返回时优先使用桥的文本（最长 300 字符），否则 API 按错误码补充缺省值。401 和 500 不返回 |
| `detail` | 可能省略 | 结构化补充（JSON 对象），由各路由自行定义键。API 仅在 4xx（401 除外）、504 `outcome_unknown`、503 `unavailable` 和 502 `u8_fields_ignored` 上返回 |
| `step`、`path`、`rolled_back`、`warnings` | 仅[组合写入](writes.md#compose) | 出错步骤的下标和路由、是否已回滚、预演提醒码 |

`field` 的写法：点号分隔，键名写法同调用方发来的（桥自己生成的路径用小写），数组下标从 0 开始，例如 `lines`、`head.ccuscode`、`lines.2.iquantity`（不知道下标时 `lines.iquantity`）、`fields.ccusname`（档案）、`items.0.archive`。只含字母、数字、`_`、`.`、`-`，最长 200。

`detail` 的例子：

- 存货核算记账 409：`uncosted`（`[{wh, inv, batch}]`，最多 20 项）和 `uncosted_total`。
- 发货单参照多张销售订单、表头字段不同的 409：`reason=source_mismatch`、`fields`（不同的字段名）。
- 新增、生单回读类型不符的 504 `outcome_unknown`：`reason=type_mismatch`、`id`。

API 转出桥给的 `detail` 时：

- 403 和 504 `outcome_unknown` 只保留标量值（字符串同 `message` 截断）；503 `unavailable` 仅保留已知的 `detail.reason`（当前为 `no_connection`）。
- 不是对象、为空或序列化后超过 32 KiB 时丢掉；`cascade_incomplete` 的上限是 64 KiB。
- 桥的整个错误响应超过 64 KiB 时返回 502 `bad_response`。

API 自身请求校验失败时：

- 仍返回 400 `bad_request`，`message` 为「请求参数无效：<field>」；无法定位时为「请求参数无效」。
- `field` 取校验器报告的首个错误位置（去掉开头的 `body`）；查询参数 `fields`、`compact` 出错时分别为 `fields` / `compact`。

## 原因码（`detail.reason`） {#reasons}

部分错误除 `code` 外，在 `detail.reason` 提供稳定的细分原因码。调用方按 `code`、`detail.reason` 和 `detail.current` 分支处理，不解析 `message` 文本。

| `detail.reason` | 对应 `code` | 含义 | 调用方处理 |
| --- | --- | --- | --- |
| `by_line_unsupported` | `state_mismatch` | 当前账套核销方式不支持按行核销 | 改按整张核销或按行序依次分摊金额后重试 |
| `zero_total` | `state_mismatch` | 待制单单据无剩余分录，或借贷绝对发生额合计为 0，无需制单 | 视为无需生成凭证，跳过制单流程 |
| `period_closed` | `state_mismatch` | 所涉会计期间或模块月份已结账 | 核对目标期间，改用未结账期间或取消结账后重试 |
| `year_missing` | `login_failed` | 账套中不存在登录日期对应的会计年度 | 核对登录日期，或先在 U8 中建立对应年度账套 |
| `archive_missing` | `not_found` | 请求查询或引用的基础档案不存在 | 核对档案编码，或先新增对应档案后重试 |
| `route_missing` | `not_found` | 请求路径未在桥中登记 | 核对接口路径及桥版本，升级桥后重试 |
| `document_missing` | `not_found` | 请求查询的单据、凭证或票据不存在 | 核对类型与标识，确认目标单据是否已删除 |
| `document_unreadable` | `not_found` | 该主键的记录仍存在，但不属于请求的类型，或 U8 组件、视图未返回单据 | 不可作为删除证据；请核对单据类型和数据 |
| `no_connection` | `unavailable` | 目标账套尚无可用数据库连接 | 先执行一次该账套登录，或配置 `sql.json` 后重试 |

下列接口在 `expect` 字段值比对不符并拒绝（`state_mismatch`）时，于 `detail.current` 返回当前值字典（调用方据此核对并刷新本地数据）：客户专管业务员、客户字段、客户收货地址、客户开票单位、人员业务员、销售订单自定义项、发货单表头修正、固定资产卡片修改、暂估成本录入。人员操作员对应接口不支持 `expect`，但在人员或操作员对应关系冲突（`state_mismatch`）时，同样于 `detail.current` 返回当前对应值（`person` 或 `user`，空串表示无对应）。基于哈希的并发校验不返回 `detail.current`（例如 `arap/voucher/redo` 的 `expect.rows_hash` 不符时返回 `detail.reason=stale` 与 `detail.rows_hash`）。

## 错误码表 {#codes}

桥与 API 合并的清单。「重试」列：是 = `retryable` 为 `true`，请求没有执行；否 = 要先修改请求或核对结果。

### 请求与认证

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 400 | `bad_request` | 字段不合法。API 模型校验失败时 `message` 为「请求参数无效」 | 否 |
| 400 | `return_not_billable` | 参照发货单（混开蓝字发票）或参照退货单（红字发票）时使用了未开票退货单（`bneedbill=0`），其数量已在原蓝字发货行扣减（`fretqtywkp`） | 否 |
| 400 | `quantity_sign_mismatch` | 销售发票行 `quantity` 符号与来源发货单 / 退货单方向不符（蓝字正数、红字负数） | 否 |
| 400 | `red_only_not_allowed` | 蓝字销售发票（`source_type=dispatch` 或省略）没有蓝字发货行；纯红字请改用 `source_type=sale_return` | 否 |
| 400 | `net_not_positive` | 混开蓝字销售发票的净数量或净价税合计不大于 0 | 否 |
| 400 | `not_composable` | [组合写入](writes.md#compose)的某一步不支持组合，`message` 写明原因 | 否 |
| 400 | `compose_ref` | 组合写入的 `$ref` 写法错误、引用不到值或出现在分类字段 | 否 |
| 400 | `ic_group_mismatch` | 请求里的账套不在同一公司组（仅 API） | 否 |
| 400 | `idempotency_required` | `intercompany/generate_buyer` 正式生成没带 `Idempotency-Key`（`field=dry_run`，仅 API） | 否 |
| 401 | `unauthorized` | API：缺少或无效的访问令牌，带 `WWW-Authenticate: Bearer`。桥：签名、时间、随机数或来源 IP 无效，不指明具体原因 | 否 |
| 403 | `forbidden` | 令牌没有所需权限（仅 API） | 否 |
| 403 | `mgmt_forbidden` | 令牌没有经营管理权限（仅 API） | 否 |
| 403 | `operator_forbidden` | 登录操作员不在信任项 `operators` 允许的范围内，不访问桥；带 `field: "operator"`（仅 API） | 否 |
| 403 | `account_not_allowed` | 账套不在白名单（API 的 `U8CO_ACCOUNTS`、令牌的账套声明，桥的 `allowedAccounts`） | 否 |
| 422 | `login_failed` | U8 登录失败，`message` 是 U8 的原文 | 否 |

### 写入开关与策略

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 403 | `account_read_only` | 账套在只读名单里，写路由（含预演和幂等重放）一律拒绝，登录 U8 之前判定；命中只读例外的除外，见 [写入](writes.md#read-only) | 否 |
| 403 | `feature_disabled` | 默认关闭的写入没有打开（桥的 `enableReplicatedWrites` 未开启，即使账套在 `testAccounts` 里），登录 U8 之前或写入前拒绝，见 [写入](writes.md#enable-writes)；或 `perm/check_operations` 没有在桥开启 `permCheckOperations` | 否 |
| 403 | `test_account_only` | 默认关闭的写入的账套不在 `testAccounts` 里（含预演），登录 U8 之前拒绝 | 否 |
| 403 | `write_not_allowed` | 写入策略没有放行这个账套的这类写入，`detail` 带 `type`、`op` | 否 |
| 403 | `operator_not_allowed` | 写入策略不允许这个操作员在此账套写入 | 否 |
| 400 | `write_limit` | 写入策略的行数（`field=lines`）或金额上限，`detail` 带 `max`、`actual` | 否 |
| 503 | `write_policy_unavailable` | 没有可用的策略（失效即拒写） | 是 |
| 503 | `write_frozen` | 写入已冻结，消息带原因 | 是 |
| 503 | `write_window` | 不在允许写入的时段 | 是 |
| 429 | `write_quota` | 账套写入限额已满（仅桥），`detail.retry_after_seconds` 是建议等待的秒数 | 是 |
| 503 | `u8_license_hold` | 写入策略的 `license.maxConcurrentLogins`：本进程的 U8 登录已达上限，没有登录、没有执行（仅桥） | 是 |
| 409 | `cross_month` | 写入策略的跨月检查（`sameMonth`）：登录日期与单据日期不在同一个月。没有执行、不占幂等键，`detail` 带 `type`、`op`、`doc_date`、`login_date`（多张单据时另有 `id`） | 否 |
| 400 | `bad_request` | 跨月检查生效时 `head` 里的单据日期不是 `yyyy-MM-dd`，`field` 为 `head.<键>` | 否 |

`cross_month` 的处理：改用单据所在月份的登录日期，或请管理员调整策略。

配置了 `U8CO_WRITE_POLICY_FILE` 时，API 在调桥之前按同样的规则拒绝，码和消息与桥相同：

- `write_quota`、`u8_license_hold` 只在桥上判定。
- `cross_month` 在 API 只对不带幂等键的请求、按请求体 `head` 的日期判定；已有单据的日期由桥判定。

### 权限与资源

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 403 | `no_permission` | 写操作：操作员没有对应的 U8 功能权限（桥的 [`writePermission`](../configuration.md#write-permission) 为 `enforce` 时包括全部已登记的写入，消息写明权限名称和编码），或记录不在数据权限内。读路由：没有该功能权限，或单张单据、档案不在数据权限内，见 [U8 权限](permissions.md) | 否 |
| 404 | `not_found` | 单据或档案不存在。API 上另表示 `U8CO_ENABLED=0` 关闭了 CO 路由 | 否 |
| 404 | `report_not_found` | 通用报表没有这张报表 | 否 |
| 404 | `stats_not_configured` | 没有启用调用统计（仅 API） | 否 |
| 404 | `ic_not_configured` | 没有配置公司间对照（`U8CO_IC_MAP_FILE`），公司间接口和多账套合并不可用（仅 API） | 否 |

### 业务状态

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 409 | `state_mismatch` | 调用前已是目标状态、不满足门槛，或提交后回读对不上。`customer_fields`、`customer_person` 的 `expect` 不符另带 `detail.current` | 否 |
| 409 | `too_many_downstream` | `vouchers/so_defines` 连带的下游超过单据 200 张、表体 5000 行或来源订单 200 个，未写入 | 否 |
| 409 | `cascade_incomplete` | `cascade_mode: "all_or_nothing"` 下有下游单据会被跳过（`locked` / `mixed_sources`），整笔回滚；`detail.blocked` 列出 `{type, id, code, reason}` | 否 |
| 409 | `cascade_mismatch` | `all_or_nothing` 下下游单据请求列的现值既不是订单 `expect` 也不是目标值，整笔回滚；`detail.mismatches` 列出 `{type, id, code, column, current, expected}` | 否 |
| 409 | `cascade_changed` | 传了 `cascade_snapshot` 或 `related_versions`：单据集合与预演快照不符，或关联订单不存在、`ufts` 不符。预演与正式写入一致，整笔回滚，`detail` 带明细 | 否 |
| 409 | `abbrname_taken` | `customer_fields` 改的简称已被其他客户使用 | 否 |
| 409 | `name_taken` | `customer_fields` 改的名称已被其他客户使用（账套开启客户名称唯一时） | 否 |
| 409 | `u8_rejected` | U8 返回了拒绝文本，`message` 是原文 | 否 |
| 409 | `parity_violation` | 销售单据保存后未通过 U8 一致性校验，事务已回滚，`detail.violations` 列出逐项差异（`rule`、`column`、`row`、`expected`、`actual`） | 否 |
| 409 | `workflow_enabled` | 单据走审批流，不能直接审核 | 否 |
| 409 | `workflow_unknown` | 查不到审批流配置，按失败处理 | 否 |
| 409 | `workflow_disabled`、`already_submitted`、`not_submitted`、`not_current_approver` | 审批流状态不符 | 否 |
| 409 | `stock_shortage` | 库存不足；U8 审核时的消息逐个存货列出现存、可用和预计可用数量（预计可用为负即短缺数量） | 否 |
| 409 | `code_taken` | 指定的单号已被同表其他单据使用（改单号，或生单指定 `ccode` / `cdlcode` / `csbvcode`；销售发票只比同一发票类型，另比应收明细），`field` 为该字段 | 否 |
| 409 | `code_auto_only` | 改单号或生单指定单号：该单据的编号规则为完全自动编号，不能指定单号 | 否 |
| 409 | `code_unissued` | 改单号或生单指定单号：流水号尚未被编号规则使用（大于编号历史中已取最大值），修改后可能与自动编号重号 | 否 |
| 409 | `period_closed` | 涉及日期所在月份已结账：库存（取消货位、改出库日期）、销售管理（销售单据改日期、`vouchers/tax_fix`）、总账（修改现金流量） | 否 |
| 409 | `over_dispatch` | 销售出库单加数量后超过发货数量，而账套的库存选项不允许超发货单出库 | 否 |
| 409 | `idempotency_mismatch` | 同一个幂等键已用于内容不同的请求 | 否 |
| 409 | `key_fenced` | 这个幂等键已经 `idempotency/status` 核对为未执行并封存，换新键再写 | 否 |
| 403 | `account_protected` | 账套维护目标属于只读账套、受保护名单或不在 `accountOps.targets` 允许范围内 | 否 |
| 403 | `account_not_marked` | 刷新或删除目标账套未携带有效的桥标记表（`dbo.u8co_test_account`） | 否 |
| 409 | `account_exists` | `accounts/copy` 的目标账套在 `UFSystem`（含运行期表）或 `sys.databases` 中仍有残留或已存在 | 否 |
| 409 | `lane_busy` | 目标账套存在未关闭的测试通道快照、独占访问或会话标记 | 否 |
| 409 | `job_busy` | 桥上或数据库侧已有账套维护任务正在执行（全局单并发） | 否 |
| 409 | `rowcount_mismatch` | 账套维护时影响行数与预期不符，或维护期间目标账套被并发写入（如有人登录该账套），已回滚 | 否 |
| 409 | `name_prefix_mismatch` | 账套维护提交前回读账套名，不以 `accountOps.namePrefix` 开头或与预期不符，已回滚 | 否 |
| 409 | `adopt_unverified` | `accounts/adopt` 无法从 `msdb.dbo.restorehistory` 证明目标库还原自与 `source` 匹配的另一数据库 | 否 |
| 409 | `insufficient_disk` | 数据盘或备份盘剩余空间低于配置阈值或估算需求 | 否 |
| 503 | `lock_timeout`、`deadlock` | 仅账套维护任务的 `error_code`：`UFSystem` 维护事务等待锁超时或发生死锁，已回滚 | 是 |
| 503 | `sql_timeout` | 仅账套维护任务的 `error_code`：数据库命令执行超时 | 否 |
| 502 | `sql_error` | 仅账套维护任务的 `error_code`：数据库执行失败（任务的错误信息带错误号） | 否 |
| 502 | `backup_restore_failed` | 仅账套维护任务的 `error_code`：数据库备份或还原失败（检查目录权限与磁盘空间） | 否 |
| 409 | `ic_party_unmapped`、`ic_inventory_unmapped`、`ic_no_open_po` | 公司间接口：对照里缺往来单位编码、缺买方存货编码（`detail.codes`），或没有能覆盖的公司间采购订单（仅 API） | 否 |
| 422 | `ic_too_many_rows` | 公司间接口：某个账套的数据超过翻页上限，缩小日期或条件（仅 API） | 否 |
| 502 | `u8_service_error` | 总账凭证或转账经本机 U8 应用服务保存时，服务无法连接、登录失效或报错，未保存 | 否 |
| 502 | `u8_fields_ignored` | 档案已保存，但 U8 没有写入调用方给的某些列，`message` 列出这些列，`detail.fields` = `{列名: {sent, stored}}`（请求值、库里的值）。不要重发新增 | 否 |
| 409 | `compose_lock` | 组合写入中带引用的步骤访问了没有预先锁定的单据，已回滚 | 否 |
| 409 | `compose_self_block` | 组合写入的某一步被本事务阻塞（超过 `composeSelfBlockMs`），已回滚；拆成单独调用 | 否 |
| 409 | `not_audited` | `vouchers/head_fix`：发货单未审核，改用 `vouchers/update` | 否 |
| 409 | `person_empty` | `vouchers/head_fix`：发货单当前业务员为空，不能改业务员 | 否 |
| 409 | `person_invalid` | `vouchers/head_fix`：业务员不存在，或在发货日期之前已失效 | 否 |
| 409 | `person_department_mismatch` | `vouchers/head_fix`：业务员不属于发货单部门 | 否 |
| 409 | `address_not_found` | `vouchers/head_fix`：该客户没有这个收货地址 | 否 |
| 409 | `not_reversible` | `vouchers/head_fix`：原值本身写不回去，改后无法回滚 | 否 |
| 409 | `undo_foreign` | `vouchers/head_fix`：`undo` 列出的行不属于这张发货单或其发票 | 否 |
| 409 | `too_many` | `vouchers/head_fix`：下游单据或要改的行超过上限 | 否 |
| 409 | `expect_mismatch` | `vouchers/tax_fix`：发票行与 `expect` 不符 | 否 |
| 404 | `address_not_found` | 客户收货地址接口：收货地址不存在 | 否 |
| 409 | `address_code_taken` | 收货地址编码已存在（内容不同） | 否 |
| 409 | `address_name_taken` | 收货地址名称已被该客户的其他地址使用 | 否 |
| 409 | `address_is_default` | 默认收货地址不能删除 | 否 |
| 409 | `address_in_use` | 收货地址已被单据引用 | 否 |
| 404 | `invoice_company_not_found` | 客户没有这个开票单位 | 否 |
| 409 | `invoice_company_invalid` | 开票单位不是已有的客户档案 | 否 |
| 409 | `invoice_company_taken` | 开票单位已存在（内容不同） | 否 |
| 409 | `invoice_company_is_default` | 默认开票单位不能删除，先设置其他默认 | 否 |
| 409 | `head_corp_invoice_company` | 改所属总公司后，开票单位既不是本客户也不是新总公司 | 否 |
| 409 | `home_branch_off` | 国内分公司标志为 0 时不能填分公司地址、电话 | 否 |
| 409 | `dept_required` | `archives/person_salesperson`：设为业务员必须有业务部门，给出 `dept` | 否 |
| 409 | `dept_invalid` | `archives/person_salesperson`：部门不存在或不是末级 | 否 |

`lock_timeout`、`deadlock`、`sql_timeout`、`sql_error`、`backup_restore_failed` 只出现在账套维护任务的 `error_code` 和步骤记录里（[测试账套维护](accounts.md#async-and-dry-run)）。同步预演遇到这类数据库错误返回 500 `internal`。

### 通用报表

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 400 | `missing_filter` | 缺少必填过滤项。使用 `reports/uap/describe` 查看必填过滤项 | 否 |
| 400 | `bad_filter` | 过滤项或取值无效。使用 `reports/uap/describe` 查看过滤项和可选值 | 否 |
| 400 | `cursor_expired` | 翻页用的结果已过期，不带 `after` 重新运行 | 否 |
| 400 | `cursor_mismatch` | 翻页时 `report`、`view`、`filters` 须与第一页一致，否则从第一页重新查询 | 否 |
| 403 | `report_not_verified` | 只读账套上只开放已验证不写账套库的报表组件 | 否 |
| 422 | `report_not_runnable` | 该报表不能通过接口运行：没有视图、没有可调用的报表组件、报表组件未注册，或数据源不是临时表 | 否 |
| 502 | `report_failed` | 报表组件执行失败、被取消，或报表的过滤定义、字段权限读取失败 | 否 |
| 504 | `report_timeout` | 报表运行超出时间预算，缩小过滤范围（日期、存货、客户等）后重试 | 否 |

### 繁忙、限流与不可用

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 429 | `busy` | 桥的写队列或读队列已满；入队本身失败时同一个码以 503 返回。都没有执行 | 是 |
| 429 | `rate_limited` | 本服务的频率或在途上限，与桥的 `busy` 不是一回事；桥对通用报表也有限频，同样返回它 | 是 |
| 503 | `busy_timeout` | 排队超 75 秒（写入排队超 45 秒即放弃）、孤儿清理锁或 U8 生产制造服务锁超时、U8 登记任务时编号重复，或 `compat/check` 探测超 60 秒。都没有执行 | 是 |
| 503 | `stopping` | 服务正在停止 | 是 |
| 503 | `compose_time_cap` | 组合写入总耗时达到 `composeMaxMs`，已回滚，没有写入 | 是 |
| 503 | `u8_license_full` | U8 许可点数已满（「加密点数已饱和」），桥已自动有限重试，`message` 写明子系统。请求未执行；写入策略 `holdWritesWhen` 暂停写入时亦返回此码 | 是 |
| 503 | `ia_timeout` | 存货核算脚本超过 `iaCommandSeconds`：在提交之前超时，事务已回滚，没有写入 | 是 |
| 503 | `store_unavailable` | 幂等记录读写失败，请求没有执行 | 是 |
| 503 | `ledger_unavailable` | 幂等台账库不可用（见[配置](../configuration.md#idem-ledger)）：执行前拒绝，或写台账失败已回滚，没有写入 | 是 |
| 503 | `unavailable` | API：桥未配置、无法连接，或桥拒绝了 API 的签名（双方密钥不一致）；统计库无法读取。不计入调用方的每分钟次数 | 是 |
| 503 | `com_unavailable` | COM 组件未注册、创建失败，或所需程序集加载失败 | 否 |
| 503 | `u8_unavailable` | U8 自身的服务或文件不可用（例如生产制造服务未运行、EAI 对照文件无法读取） | 否 |
| 503 | `unhealthy` | 桥自身报告不健康（仅健康检查返回；经 API 时原样返回） | 否 |

### 结果未知与内部错误

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 504 | `outcome_unknown` | 桥等待超时（普通请求 75 秒）时任务仍在执行，或 U8 提交后回读失败；API 上另指请求已送出但未收到结果，或桥返回了无法解析的成功响应（含超过 8 MiB）。结果未知 | 否，先核对 |
| 500 | `internal` | 桥内部错误 | 否 |
| 501 | `not_simulated` | 只由[模拟桥](../development.md#simbridge)返回：它不支持这个路由、单据类型或字段 | 否 |
| 502 | `internal` | API 上桥返回了 500 | 否 |
| 502 | `bad_response` | 桥的错误响应不是可解析的 JSON、超过 64 KiB，或发生了重定向 | 否 |

## 桥与 API 的差异 {#bridge-vs-api}

| 项 | 桥 | API |
| --- | --- | --- |
| 错误体 | `{"ok":false,"code","message"}`，另可带 `field`、`hint`、`detail` | `{"error":{"code","message","retryable"}}`，另可带 `field`、`hint`、`detail` |
| `retryable` | 没有 | 总有 |
| 状态码 | 见上表 | 原样透传桥的错误码，HTTP 状态按上表；桥的 500 映射为 API 的 502 `internal` |
| 请求校验 | 带具体中文 `message` | 先以自身模型校验，`message` 为「请求参数无效：<字段>」，不访问桥 |
| 仅此层的码 | `unhealthy`、`write_quota`、`u8_license_hold` | `forbidden`、`mgmt_forbidden`、`operator_forbidden`、`bad_response`、`ic_*`、`idempotency_required`、`stats_not_configured`、`unavailable` |
| `Retry-After` | 不发 | 见[重试](#retry) |

其余码（`state_mismatch`、`u8_rejected`、`login_failed`、`feature_disabled`、`test_account_only`、`busy`、`busy_timeout`、`stopping`、`com_unavailable`、`u8_unavailable`、审批相关码等）两层的状态相同。`u8_fields_ignored`、`u8_license_full`、`ia_timeout` 原样带上桥的码、`message`（和 `detail`）。

## 重试 {#retry}

| 情况 | 能否重试 |
| --- | --- |
| 无法连接桥（API 503 `unavailable`、客户端 `connect_failed`） | 可以，请求未送出 |
| 429 `busy` / `rate_limited`，503 `busy_timeout` / `stopping` | 可以，稍后再试；`rate_limited` 按 `Retry-After` |
| 503 `compose_time_cap` | 可以，按 `Retry-After` 稍后再试；事务已回滚 |
| 账套维护任务的 `lock_timeout` / `deadlock` | 可以稍后重新提交任务；事务已回滚 |
| 503 `u8_license_full` | 可以，按 `Retry-After` 稍后再试；桥已自动重试，切勿立即连发。请求未执行，带幂等键的请求可使用原键重发 |
| 503 `write_policy_unavailable` / `write_frozen` / `write_window` / `u8_license_hold`，429 `write_quota` | 可以，按 `Retry-After` 稍后再试；写入没有执行，带幂等键的可以用同一个键重发 |
| 403 `write_not_allowed` / `operator_not_allowed` / `account_read_only` / `feature_disabled` / `test_account_only`，400 `write_limit` | 不要原样重发（要改请求或配置），不占幂等键 |
| 503 `ia_timeout` | 可以，按 `Retry-After` 稍后再试（同样的数据多半还会超时，先调大桥的 `iaCommandSeconds`）。事务已回滚，带幂等键的可以用同一个键重发 |
| 504 `outcome_unknown` | 不要盲目重试。写操作可能已经生效：带了幂等键的先用 [`idempotency/get`](../ref/system/idempotency.md) 查第一次的结果，再用 `load`、`list`、`gl/vouchers/load`、`archives/get` 核对，再决定 |
| 409 `state_mismatch`（销售报价单审核、弃审回读对不上） | 不要重发，事务已经提交 |
| 502 `internal`（桥 500） | 不要重发，写入可能已落库，要人工核对 |
| 带幂等键的写请求 | 可以用同一个键重发：已保存响应的按原状态码和响应体重放（中断或记录缺少有效响应时 504），结果未知的仍要先核对；4xx 不占用键，修正后可用同一个键。见[写入](writes.md#idempotency) |

`Retry-After`（秒）：

| code | 秒数 |
| --- | --- |
| `u8_license_full`、`ia_timeout` | 60 |
| `busy`、`busy_timeout`、`stopping`、`compose_time_cap` | 5 |
| `write_policy_unavailable`、`u8_license_hold` | 30 |
| `write_frozen`、`write_window` | 300 |
| `write_quota` | 桥的 `detail.retry_after_seconds`，没有时 60 |
| `rate_limited`（本服务） | 频率窗口空出的秒数（至少 1）；并发超限为 5 |
| `rate_limited`（桥的通用报表限频） | 桥的 `detail.retry_after_seconds`，没有时 10 |

桥在 `detail.retry_after_seconds` 里给了等待秒数时（`write_quota`、`rate_limited`、`u8_license_full`）取它，要求是 1 到 86400 的整数，否则用上表的缺省。

其余错误不带；桥本身不发这个头。

桥在 75 秒时返回结果。API 读桥超时须大于该值（缺省 90 秒），以确保调用方优先收到桥的结果，而非先行断开连接。

<details markdown="1"><summary>缺省 hint（API 按码补缺省的提示）</summary>

表在 `api/u8co_api/errors.py`；表里没有的码没有缺省提示。桥给了 `hint` 就用桥的。

| code | hint |
| --- | --- |
| `busy`、`busy_timeout`、`stopping` | 稍后重试（见 Retry-After） |
| `u8_license_full` | U8 许可点数已满，60 秒后重试 |
| `ia_timeout` | 已回滚，没有写入：稍后重试，或让管理员调大桥的 iaCommandSeconds |
| `rate_limited` | 降低调用频率，按 Retry-After 重试 |
| `outcome_unknown` | 写入可能已生效：先用 load/list（或 idempotency/get）核对，不要直接重试 |
| `idempotency_mismatch` | 同一个 Idempotency-Key 只能用于同样的请求内容 |
| `login_failed` | 检查账套、年度、操作员和口令 |
| `account_not_allowed` | 这个账套不在允许范围内，换一个账套 |
| `test_account_only` | 结账、核算、期初、坏账、票据、汇兑等第二级写入只对 CO 桥 testAccounts 里的测试账套开放 |
| `feature_disabled` | 第二级写入默认关闭：桥设 enableReplicatedWrites 并配置 testAccounts |
| `no_permission`、`forbidden` | 当前操作员（令牌）没有这项权限 |
| `state_mismatch` | 先 load 看单据当前状态 |
| `cascade_incomplete` | 已回滚，未写入：按 detail.blocked 处理被锁定或来源不一致的下游单据，或改用 best_effort |
| `cascade_mismatch` | 已回滚，未写入：按 detail.mismatches 核对下游单据该列当前值后再重试 |
| `parity_violation` | 已回滚，没有写入：按 detail.violations 核对来源单据与账套设置 |
| `unavailable`、`store_unavailable` | 稍后重试 |
| `cross_month` | 单据日期与登录日期不同月（见 detail）：用单据所在月份的日期登录 |
| `cascade_changed` | 已回滚，未写入：订单、关联订单或下游单据在预演后发生变化，请重新 dry_run 核对后再提交 |
| `not_composable` | 该步骤不支持复合写入，请单独调用 |
| `compose_ref` | 检查步骤间 $ref 引用的步骤名与路径（只能引用前面步骤的标量结果） |
| `compose_lock` | 引用的单据不在预先持有的锁范围内，拆开调用或调整步骤顺序 |
| `compose_time_cap` | 复合写入超时已回滚，减少步骤或稍后重试 |
| `compose_self_block` | 该步骤触发自阻塞并已回滚，请拆成单独调用 |
| `key_fenced` | 这个 Idempotency-Key 已核对为未执行并封存，换新键再写 |
| `ledger_unavailable` | 幂等台账暂不可用，请求没有执行，稍后重试 |
| `not_found` | 核对类型、id 或编码（只给桥返回的 `not_found`；API 自己的 404，如路由关闭，不带提示） |
| `write_policy_unavailable` | 写入策略文件缺失或无效，所有写入暂停：请管理员检查策略文件 |
| `write_frozen` | 写入已被管理员冻结，解冻后再试 |
| `write_window` | 不在允许写入的时段：到允许的时段再试 |
| `write_not_allowed` | 写入策略没有放行这个账套的这类写入（见 detail 的 type、op），请管理员调整策略 |
| `operator_not_allowed` | 写入策略不允许这个操作员在此账套写入，换一个操作员或请管理员调整策略 |
| `write_limit` | 行数或金额超过写入策略的上限（见 detail 的 max、actual），拆成几笔再写 |
| `write_quota` | 账套写入限额已满，按 Retry-After 重试 |
| `u8_license_hold` | 接口占用的 U8 登录已达上限，稍后重试 |
| `missing_filter` | 用 reports/uap/describe 查看必填过滤项 |
| `bad_filter` | 用 reports/uap/describe 查看过滤项和可选值 |
| `cursor_mismatch` | 翻页时 report、view、filters 须与第一页一致，否则从第一页重新查询 |
| `report_not_found` | 用 reports/uap/catalog 查找报表标识或菜单编码 |
| `report_timeout` | 缩小过滤范围（日期、存货、客户等）后重试 |
| `return_not_billable` | 未开票退货单（bneedbill=0）的数量已在原蓝字发货行扣减，不能开具或并入销售发票 |
| `quantity_sign_mismatch` | 蓝字发货行传正数 quantity，已开票退货行传负数 quantity |
| `red_only_not_allowed` | 纯退货红字发票请使用 source_type=sale_return |
| `net_not_positive` | 混开蓝字销售发票的净数量和净价税合计均须大于 0 |

</details>

<details markdown="1"><summary>U8 实现</summary>

- `busy_timeout`：写入排队超过 45 秒、剩余时间不足 30 秒时不再开始（超过 200 行的单据要求更多剩余时间），同样返回它。开了 `cleanOrphanTasks` 时也可能是审批流操作等孤儿清理锁超时（没有调用 U8）。生产订单、物料清单写入等本机 U8 生产制造服务的全机锁超时时消息是「U8 生产制造服务正被其他请求占用，可以重试」。U8 组件给 `UFSYSTEM..UA_TaskLog` 取随机主键，偶尔与已有行重复：单据路由（新增、生单、修改、变更、审核、删除、关闭）和已回滚的组合写入返回它，消息是「U8 登记任务时编号重复，没有执行，请重试」，原文在审计里。一次处理几张的接口（凭证复制、存货制单、期末结转等）仍返回 409 `u8_rejected`，前面几张可能已生成，见 `detail`。
- `u8_license_full`：写入策略 `holdWritesWhen` 暂停写入时也是这个码（「…接口暂停写入，请稍后重试」）。

</details>

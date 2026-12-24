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
| `field` | 知道是哪个字段时 | 出错字段在请求体里的路径。桥在 401 以外的 4xx 上都可能带；API 在 400、409 及 403 `operator_forbidden` 上转出（409 如 `abbrname_taken` 的 `fields.abbrname`） |
| `hint` | 可能没有 | 简短的中文处理建议。桥给了就用桥的（最长 300），否则 API 按码补缺省的。401 和 500 不带 |
| `detail` | 可能没有 | 结构化补充（JSON 对象），各路由自己定义键。只在 4xx（401 除外）、502 `u8_fields_ignored` 和 504 `outcome_unknown` 上出现 |

`field` 的写法：点号分隔，键名写法同调用方发来的（桥自己生成的路径用小写），数组下标从 0 开始，例如 `lines`、`head.ccuscode`、`lines.2.iquantity`（不知道下标时 `lines.iquantity`）、`fields.ccusname`（档案）、`items.0.archive`。只含字母、数字、`_`、`.`、`-`，最长 200。

`detail` 的例子：存货核算记账 409 时的 `uncosted`（`[{wh, inv, batch}]`，最多 20 项）和 `uncosted_total`；新增、生单回读类型不符的 504 `outcome_unknown` 带 `reason=type_mismatch`、`id`。API 转出桥给的对象，403 和 504 `outcome_unknown` 只保留标量值（字符串同 `message` 截断）；不是对象、为空或序列化后超过 32 KiB 时丢掉（`cascade_incomplete` 例外，上限 64 KiB；这限制的是 `detail` 字段本身，桥错误响应整体仍受 64 KiB 上限约束，超出按 502 `bad_response` 处理）。

API 自己的请求校验失败时：

- 仍是 400 `bad_request`，`message` 为「请求参数无效：<field>」；取不到位置时为「请求参数无效」。
- `field` 取校验器报的第一个错误位置（去掉开头的 `body`）；查询参数 `fields`、`compact` 出错时就是 `fields` / `compact`。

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
| 400 | `ic_group_mismatch` | 请求里的账套不在同一公司组（仅 API） | 否 |
| 400 | `idempotency_required` | `intercompany/generate_buyer` 正式生成没带 `Idempotency-Key`（`field=dry_run`，仅 API） | 否 |
| 401 | `unauthorized` | API：缺少或无效的访问令牌，带 `WWW-Authenticate: Bearer`。桥：签名、时间、随机数或来源 IP 不对，不说明是哪一项 | 否 |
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
| 409 | `cross_month` | 写入策略的跨月检查（`sameMonth`）：登录日期与单据日期不在同一个月，没有执行、不占幂等键；`detail` 带 `type`、`op`、`doc_date`、`login_date`（多张单据时另有 `id`）。改用单据所在月份的登录日期，或请管理员调整策略 | 否 |
| 400 | `bad_request` | 跨月检查生效时 `head` 里的单据日期不是 `yyyy-MM-dd`，`field` 为 `head.<键>` | 否 |

配置了 `U8CO_WRITE_POLICY_FILE` 时，API 在调桥之前按同样的规则拒绝，码和消息与桥相同（不含 `write_quota`、`u8_license_hold`，只在桥上；`cross_month` 在 API 只看请求体 `head` 的日期、且不带幂等键时，已有单据由桥判定）。

### 权限与资源

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 403 | `no_permission` | 写操作：操作员没有对应的 U8 功能权限（总账、档案写入、生产订单关闭和打开等），或记录不在数据权限内。读路由：没有该功能权限，或单张单据、档案不在数据权限内，见 [U8 权限](permissions.md) | 否 |
| 404 | `not_found` | 单据或档案不存在。API 上另表示 `U8CO_ENABLED=0` 关闭了 CO 路由 | 否 |
| 404 | `report_not_found` | 通用报表没有这张报表 | 否 |
| 404 | `stats_not_configured` | 没有启用调用统计（仅 API） | 否 |
| 404 | `ic_not_configured` | 没有配置公司间对照（`U8CO_IC_MAP_FILE`），公司间接口和多账套合并不可用（仅 API） | 否 |

### 业务状态

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 409 | `state_mismatch` | 调用前已是目标状态，不满足门槛，或提交后回读对不上。客户专用写入 `customer_fields`、`customer_person` 的 `expect` 不符另带 `detail.current` | 否 |
| 409 | `too_many_downstream` | `vouchers/so_defines` 连带下游超过单据张数（200）、表体行数（5000）或来源订单数（200）上限，未写入 | 否 |
| 409 | `cascade_incomplete` | `vouchers/so_defines` 使用 `cascade_mode: "all_or_nothing"` 时存在将被跳过（`locked` / `mixed_sources`）的下游单据，整笔已回滚、`detail.blocked` 列出阻塞单据 `{type, id, code, reason}` | 否 |
| 409 | `cascade_mismatch` | `vouchers/so_defines` 使用 `cascade_mode: "all_or_nothing"` 时下游单据请求列的当前值既不等于订单 `expect` 也不等于目标值，整笔已回滚、`detail.mismatches` 列出不符项 `{type, id, code, column, current, expected}` | 否 |
| 409 | `cascade_changed` | `vouchers/so_defines` 使用 `cascade_mode: "all_or_nothing"` 并传入 `cascade_snapshot` 或 `related_versions` 时，已加锁的订单 / 下游单据集合与预演快照不符，或任一关联销售订单不存在 / `ufts` 不符（`dry_run` 与正式写入一致），整笔已回滚、`detail` 带不符明细 | 否 |
| 409 | `abbrname_taken` | `customer_fields` 改的简称已被其他客户使用 | 否 |
| 409 | `name_taken` | `customer_fields` 改的名称已被其他客户使用（账套开启客户名称唯一时） | 否 |
| 409 | `u8_rejected` | U8 返回了拒绝文本，`message` 是原文 | 否 |
| 409 | `parity_violation` | 销售单据保存后未通过 U8 一致性校验，事务已回滚，`detail.violations` 列出逐项差异（`rule`、`column`、`row`、`expected`、`actual`） | 否 |
| 409 | `workflow_enabled` | 单据走审批流，不能直接审核 | 否 |
| 409 | `workflow_unknown` | 查不到审批流配置，按失败处理 | 否 |
| 409 | `workflow_disabled`、`already_submitted`、`not_submitted`、`not_current_approver` | 审批流状态不符 | 否 |
| 409 | `stock_shortage` | 库存不足；U8 审核时报的消息逐个存货列出现存、可用和预计可用数量（预计可用为负即短缺数量） | 否 |
| 409 | `code_taken` | 改单号，或参照发货单生成销售出库单时指定单号（销售出库单 `ccode`、发货单 `cdlcode`、销售发票 `csbvcode`）：单号已被同表的其他单据使用（销售发票只比同一发票类型，另比应收往来明细），`field` 为该字段 | 否 |
| 409 | `code_auto_only` | 改单号或生单指定单号：该单据的编号规则为完全自动编号，不能指定单号 | 否 |
| 409 | `code_unissued` | 改单号或生单指定单号：单号的流水号还没有被编号规则用过（大于编号历史里已取到的），改成它以后可能与自动编号重号 | 否 |
| 409 | `period_closed` | 单据日期所在期间库存已结账，不能取消货位；销售出库单改到的出库日期所在月份库存已结账；销售单据改日期或销售发票税额拆分修正（`vouchers/tax_fix`）涉及日期所在月份销售管理已结账；凭证所在月份总账已结账，不能修改现金流量 | 否 |
| 409 | `over_dispatch` | 销售出库单加数量后超过发货数量，而账套的库存选项不允许超发货单出库 | 否 |
| 409 | `idempotency_mismatch` | 同一个幂等键已用于内容不同的请求 | 否 |
| 409 | `key_fenced` | 这个幂等键已经 `idempotency/status` 核对为未执行并封存，换新键再写 | 否 |
| 403 | `account_protected` | 账套维护目标属于只读账套、受保护名单或不在 `accountOps.targets` 允许范围内 | 否 |
| 403 | `account_not_marked` | 刷新或删除目标账套未携带有效的桥标记表（`dbo.u8co_test_account`） | 否 |
| 409 | `account_exists` | `accounts/copy` 的目标账套在 `UFSystem`（含运行期表）或 `sys.databases` 中仍有残留或已存在 | 否 |
| 409 | `lane_busy` | 目标账套存在未关闭的测试通道快照、独占访问或会话标记 | 否 |
| 409 | `job_busy` | 桥上或数据库侧已有账套维护任务正在执行（全局单并发） | 否 |
| 409 | `rowcount_mismatch` | `UFSystem` 事务内 `DELETE` / `INSERT` 影响行数或终态目标行数与预期不符，或维护期间目标账套被并发写入引用行（如有人登录该测试账套，外键冲突），已自动回滚 | 否 |
| 409 | `name_prefix_mismatch` | `UFSystem` 事务提交前回读目标 `UA_Account.cAcc_Name` 未以 `accountOps.namePrefix` 开头或与预期不符，已自动回滚 | 否 |
| 409 | `adopt_unverified` | `accounts/adopt` 无法从 `msdb.dbo.restorehistory` 证明目标库还原自与 `source` 匹配的另一数据库 | 否 |
| 409 | `insufficient_disk` | 数据盘或备份盘剩余空间低于配置阈值或估算需求 | 否 |
| 503 | `lock_timeout`、`deadlock` | `UFSystem` 维护事务等待锁超时或发生死锁，已回滚（含 `Retry-After`） | 是 |
| 409 | `ic_party_unmapped`、`ic_inventory_unmapped`、`ic_no_open_po` | 公司间接口：对照里缺往来单位编码、缺买方存货编码（`detail.codes`），或没有能覆盖的公司间采购订单（仅 API） | 否 |
| 422 | `ic_too_many_rows` | 公司间接口：某个账套的数据超过翻页上限，缩小日期或条件（仅 API） | 否 |
| 502 | `u8_service_error` | 总账凭证或转账经本机 U8 应用服务保存时，服务连不上、登录失效或出错，未保存 | 否 |
| 502 | `u8_fields_ignored` | 档案已保存，但 U8 没有写入调用方给的某些列，`detail.fields` 列出这些列。不要重发新增 | 否 |

### 通用报表

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 400 | `missing_filter` | 缺少必填过滤项。用 `reports/uap/describe` 查看必填过滤项 | 否 |
| 400 | `bad_filter` | 过滤项或取值不对。用 `reports/uap/describe` 查看过滤项和可选值 | 否 |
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
| 503 | `busy_timeout` | 排队超 75 秒（写入排队超 45 秒即放弃）、孤儿清理锁或 U8 生产制造服务锁超时，或 `compat/check` 探测超 60 秒。都没有执行 | 是 |
| 503 | `stopping` | 服务正在停止 | 是 |
| 503 | `u8_license_full` | U8 许可点数已满（「加密点数已饱和」），桥已自己有限重试过，`message` 写明子系统。请求没有执行；写入策略 `holdWritesWhen` 暂停写入时也是这个码 | 是 |
| 503 | `ia_timeout` | 存货核算脚本超过 `iaCommandSeconds`：在提交之前超时，事务已回滚，没有写入 | 是 |
| 503 | `store_unavailable` | 幂等记录读写失败，请求没有执行 | 是 |
| 503 | `ledger_unavailable` | 幂等台账库不可用（见[配置](../configuration.md#idem-ledger)）：执行前拒绝，或写台账失败已回滚，没有写入 | 是 |
| 503 | `unavailable` | API：桥没有配置、连不上、健康检查失败，或桥拒绝了 API 的签名（两边密钥不一致）；统计库读不出。不计入调用方的每分钟次数 | 是 |
| 503 | `com_unavailable` | COM 组件没有注册、创建失败，或所需程序集加载失败 | 否 |
| 503 | `u8_unavailable` | U8 自己的服务或文件不可用（例如生产制造服务没在运行、EAI 对照文件读不到） | 否 |
| 503 | `unhealthy` | 桥的健康检查失败（仅桥，API 上是 `unavailable`） | 否 |

### 结果未知与内部错误

| HTTP | code | 含义 | 重试 |
| --- | --- | --- | --- |
| 504 | `outcome_unknown` | 75 秒时任务已经在执行，或 U8 自己提交后回读失败；API 上另指请求已送出但没有收到结果，或桥返回了无法解析的成功响应（含超过 8 MiB）。结果未知 | 否，先核对 |
| 500 | `internal` | 桥内部错误 | 否 |
| 502 | `internal` | API 上桥返回了 500 | 否 |
| 502 | `bad_response` | 桥的错误响应不是可解析的 JSON、超过 64 KiB，或发生了重定向 | 否 |

## 桥与 API 的差异 {#bridge-vs-api}

| 项 | 桥 | API |
| --- | --- | --- |
| 错误体 | `{"ok":false,"code","message"}`，另可带 `field`、`hint`、`detail` | `{"error":{"code","message","retryable"}}`，另可带 `field`、`hint`、`detail` |
| `retryable` | 没有 | 总有 |
| 状态码 | 见上表 | 把桥的错误码原样带上，HTTP 状态按上表；桥的 500 是 API 的 502 `internal` |
| 请求校验 | 带具体中文 `message` | 先用自己的模型校验，`message` 为「请求参数无效：<字段>」，不访问桥 |
| 仅此层的码 | `com_unavailable`、`u8_unavailable`、`unhealthy`、`write_quota`、`u8_license_hold` | `forbidden`、`mgmt_forbidden`、`operator_forbidden`、`bad_response`、`ic_*`、`idempotency_required`、`stats_not_configured`、`unavailable` |
| `Retry-After` | 不发 | 见[重试](#retry) |

其余码（`state_mismatch`、`u8_rejected`、`login_failed`、`feature_disabled`、`test_account_only`、`busy`、`busy_timeout`、`stopping`、`com_unavailable`、`u8_unavailable`、审批相关码等）两层的状态相同。`u8_fields_ignored`、`u8_license_full`、`ia_timeout` 原样带上桥的码、`message`（和 `detail`）。

## 重试 {#retry}

| 情况 | 能否重试 |
| --- | --- |
| 连不上桥（API 503 `unavailable`、客户端 `connect_failed`） | 可以，请求没有送出 |
| 429 `busy` / `rate_limited`，503 `busy_timeout` / `stopping` | 可以，稍后再试；`rate_limited` 按 `Retry-After` |
| 503 `u8_license_full` | 可以，按 `Retry-After` 稍后再试；桥已自己重试过，不要立刻连发。请求没有执行，带幂等键的可以用同一个键重发 |
| 503 `write_policy_unavailable` / `write_frozen` / `write_window` / `u8_license_hold`，429 `write_quota` | 可以，按 `Retry-After` 稍后再试；写入没有执行，带幂等键的可以用同一个键重发 |
| 403 `write_not_allowed` / `operator_not_allowed` / `account_read_only` / `feature_disabled` / `test_account_only`，400 `write_limit` | 不要原样重发（要改请求或配置），不占幂等键 |
| 503 `ia_timeout` | 可以，按 `Retry-After` 稍后再试（同样的数据多半还会超时，先调大桥的 `iaCommandSeconds`）。事务已回滚，带幂等键的可以用同一个键重发 |
| 504 `outcome_unknown` | 不要盲目重试。写操作可能已经生效：带了幂等键的先用 [`idempotency/get`](../ref/system/idempotency.md) 查第一次的结果，再用 `load`、`list`、`gl/vouchers/load`、`archives/get` 核对，再决定 |
| 409 `state_mismatch`（审核回读对不上） | 不要重发，事务已经提交 |
| 502 `internal`（桥 500） | 不要重发，写入可能已落库，要人工核对 |
| 带幂等键的写请求（全部写路由） | 可以用同一个键重发：成功的原样重放，不会重复执行；结果未知的原样重放 504，仍要先核对；4xx 不占用键，修正后可用同一个键。见 [写入](writes.md#idempotency) |

`Retry-After`（秒）：

| code | 秒数 |
| --- | --- |
| `u8_license_full`、`ia_timeout` | 60 |
| `busy`、`busy_timeout`、`stopping` | 5 |
| `write_policy_unavailable`、`u8_license_hold` | 30 |
| `write_frozen`、`write_window` | 300 |
| `write_quota` | 桥的 `detail.retry_after_seconds`，没有时 60 |
| `rate_limited`（本服务） | 频率窗口空出的秒数（至少 1）；并发超限为 5 |
| `rate_limited`（桥的通用报表限频） | 桥的 `detail.retry_after_seconds`，没有时 10 |

桥在 `detail.retry_after_seconds` 里给了等待秒数时（`write_quota`、`rate_limited`、`u8_license_full`）取它，要求是 1 到 86400 的整数，否则用上表的缺省。

其余错误不带；桥本身不发这个头。

桥在 75 秒时给出结果。API 读桥的超时要大于这个值（缺省 90 秒），这样调用方先看到桥的结果，而不是自己先断开。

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

- `busy_timeout`：写入排队超过 45 秒、剩余时间不足 30 秒时不再开始，同样返回它。开了 `cleanOrphanTasks` 时也可能是审批流操作等孤儿清理锁超时（没有调用 U8）。生产订单、物料清单写入等本机 U8 生产制造服务的全机锁超时时消息是「U8 生产制造服务正被其他请求占用，可以重试」。
- `u8_license_full`：写入策略 `holdWritesWhen` 暂停写入时也是这个码（「…接口暂停写入，请稍后重试」）。

</details>

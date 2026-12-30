# 单据事件

`events/`（`u8co-events`，Python 3.12 及以上）为独立服务：定时轮询 U8 连接服务（桥）的只读列表，对比上一轮状态，将变更写入事件并发布至 Redis Streams，或通过 HTTP 逐条推送至接收地址（[§7](#7-http-推送)，无需 Redis）。下游系统订阅事件流或接收推送即可获知 U8 单据变化，无需自行轮询，亦无需在 U8 中安装插件。

支持的数据源（`accounts[].sources`，缺省仅启用 `vouchers`）：

| 数据源 | 事件 `type` | 读取的桥路由 | 说明 |
| --- | --- | --- | --- |
| `vouchers` | 全部单据类型（`accounts[].types`，缺省为 `co/client/u8co_kinds.py` 的 `KIND_NAMES`） | `vouchers/list` | 新增、修改、审核、关闭、审批流、删除 |
| `notes` | `ar_note`、`ap_note` | `vouchers/list`、`notes/get` | 应收 / 应付票据，规则同单据，见 §2「票据」 |
| `arap_process` | `ar_process`、`ap_process` | `arap/process/list` | 应收应付处理批次（核销、转账、并账、红票对冲、汇兑损益、票据处理等）的处理、取消、制单 |
| `gl` | `gl_voucher` | `gl/vouchers/digest` | 总账凭证的新增、修改、审核、出纳签字、记账、作废、删除 |
| `archives` | `archive:<档案>` | `archives/list` | 基础档案的新增、修改、停用、启用、删除 |
| `stock` | `current_stock` | `stock/current` | 现存量行的新增、数量变化、删除，见 §2「现存量」 |

所有数据源共用同一发布目标（Redis 发布时写入同一事件流 `<stream_prefix><账套>`），以 `type` 区分；投递语义（§1）、出箱与健康检查均相同。

```
U8 连接服务只读路由 --HTTP，签名--> u8co-events --XADD--> Redis Streams（u8co:events:<账套>）--XREADGROUP--> 下游系统
                                        |    \--HTTP POST，签名--> 接收地址（publisher.kind=http）
                                        +-- SQLite 状态库（水位、快照、出箱）
```

事件服务仅执行只读查询：常规轮询仅调用上表的列表 / 摘要路由（均经 U8 连接服务的只读 SQL 线程池，不登录 U8 业务组件）。仅在删除扫描或水位倒退后整轮读取为空时，逐条确认（单据调用 `vouchers/load`，需登录 U8；票据调用 `notes/get`、档案调用 `archives/get`、总账凭证调用 `gl/vouchers/load`，均仅执行 SQL；见 §2「删除」），不修改任何数据。

## 1. 投递语义

- **至少一次。** 同一事件可能重复送达（服务在发出后、确认前断电或重启时会重发）。消费方**须按 `event_id` 去重**。
- **断电不丢。** 事件与水位、快照在同一 SQLite 事务中写入出箱（WAL 模式、`synchronous=FULL`，提交即落盘），随后发送；对方确认（Redis 落盘，或 HTTP 接收方应答 `2xx`）后方从出箱删除。任一时刻断电，重启后未确认事件继续重发，未轮询部分自已提交水位继续。
- **`event_id` 确定。** 为 `sha256("账套|type|id|kind|ufts")` 的十六进制字符串（`workflow` 亦然，`kind` 为 `workflow`）；删除事件为 `sha256("账套|type|id|deleted|最后一次可见的 ufts")`。同一次变更无论重发或重启多少次，`event_id` 保持一致。
- **顺序。** 仅保证同一单据（同一账套、`type`、`id`）的事件按发生顺序进入同一事件流（HTTP 推送时按发生顺序发送）。不同单据或不同 `type` 之间无全局顺序。
- **延迟。** 约为轮询间隔（缺省 30 秒）加一次列表调用。删除依赖定期全量扫描（缺省 30 分钟），`deleted` 最多延迟一个扫描周期。

## 2. 事件

### 种类

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现此前未记录的 `id` |
| `modified` | `ufts` 变更，且审核、关闭状态均未变更 |
| `verified` / `unverified` | 审核状态 0→1 / 1→0 |
| `closed` / `opened` | 关闭状态 0→1 / 1→0 |
| `workflow` | 仅质量单据（`qm_incoming_check`、`qm_product_check`、`qm_incoming_reject`、`qm_product_reject`）：审批状态 `wf_state` 或当前审核人 `current_auditor` 变更 |
| `deleted` | 全量扫描中消失（见下文「删除」） |

单轮轮询中同一单据同时发生审核、关闭或审批流变更时，分别生成对应事件（例如终审通过同时生成 `verified` 与 `workflow`，弃审生成 `unverified` 与 `workflow`），不再另发 `modified`。

### 审批流

质量单据启用 U8 审批流时，审批可能在 U8 客户端、U8 移动端或经 `workflow/*` 接口完成。上层应用订阅 `workflow` 事件获知审批状态或审核人变更后，按 `type` 与 `id` 调用 `workflow/state` 获取待办人（`pending`）以创建或撤销待办（见[审批流](ref/quality/workflow.md#integration)）。

| 字段 | 内容 |
| --- | --- |
| `wf_state` | 表头 `iVerifyStateNew`：`0` 未提交、`1` 审批中、`2` 通过、`-1` 不通过；数据库中为 NULL 时为 `null` |
| `current_auditor` | 表头 `cCurrentAuditor`，当前审核人姓名（U8 原值），无审核人时为 `null` |

以上两字段仅出现在质量单据事件的 `prev` / `curr` 中（含所有 `kind`），其他单据类型不含此两键。常见变化：提交 `0→1` 且出现审核人；中间节点同意后审核人变更、`wf_state` 仍为 `1`；终审通过 `1→2`（同时 `verified`）；不同意结束 `1→-1`；撤销提交或退回提交人回到 `0`。同一轮次内往返变更仅可见最终状态。

示例（提交后，省略与他类相同的 `event_id`、`account`、`ufts`、`detected_at`）：

```json
{
  "kind": "workflow",
  "type": "qm_product_check",
  "id": 1000123,
  "code": "QC-0001",
  "prev": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null, "wf_state": 0, "current_auditor": null},
  "curr": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null, "wf_state": 1, "current_auditor": "审批人乙"}
}
```

U8 连接服务返回的列表行不含此两键时（桥版本早于事件服务），不比对、不生成 `workflow`；应先升级 U8 连接服务，再升级事件服务。

### 字段

HTTP 推送的请求正文即下述 `payload`，请求头见 [§7](#7-http-推送)。Redis 发布时写入事件流 `<stream_prefix><账套>`（缺省 `u8co:events:999`），消息字段如下：

| 字段 | 内容 |
| --- | --- |
| `event_id` | 去重键，64 位十六进制 |
| `account`、`type`、`kind`、`id` | 账套号、单据类型、种类、单据主表 ID（十进制字符串） |
| `payload` | 完整事件 JSON（UTF-8，键排序、无空格） |

`payload` 示例：

```json
{
  "event_id": "3f9a…",
  "account": "999",
  "type": "sale_order",
  "id": 1000123,
  "code": "SO-0001",
  "kind": "verified",
  "ufts": "123456789",
  "detected_at": "2026-09-28T01:02:03Z",
  "prev": {"verified": false, "closed": false, "red": false, "verifier": null, "closer": null},
  "curr": {"verified": true, "closed": false, "red": false, "verifier": "张三", "closer": null}
}
```

- `ufts`：单据的 rowversion（表头与表体取较大值；生产订单另含计划日期、子件用料的行版本），十进制字符串。
- `detected_at`：事件服务发现变更的 UTC 时间，非 U8 操作时间。
- `created` 的 `prev` 为 `null`；`deleted` 的 `curr` 为 `null`，`code`、`ufts` 取最后一次记录值。
- 事件仅含状态摘要，获取完整单据须按 `type` + `id` 调用 `vouchers/load`（或 API 对应路由）。

### 删除

rowversion 无法感知删除。服务每隔 `delete_scan_minutes` 使用 `keys_only` 整轮扫描各类单据主键，快照存在而扫描缺失的即发送 `deleted`。扫描中途任一页失败时，本轮作废，不发删除事件，待下一轮重扫。

**空扫描须逐张确认。** 未扫到任何单据而快照非空时，可能已全部删除，亦可能属账套或权限异常。服务按快照中的 `id` 逐张调用 `vouchers/load` 确认（上限 `empty_scan_confirm_max`，缺省 50）：

- 每张均收到明确的缺失证明（HTTP 404，错误体 JSON 显式含 `"code": "not_found"`，且 `detail.reason` 命中对应路由允许列表：`vouchers/load`、`notes/get`、`gl/vouchers/load` 仅认 `document_missing`，`archives/get` 认 `archive_missing` 或 `document_missing`；仅旧版桥响应不含 `detail.reason` 时，退回排除消息文本「未知路径」的兼容规则），或「离开类型范围」（见下）：视为已不在该类型下，缺失者发送 `deleted`，改属者不发；清除快照，INFO 日志记录「主键扫描为空，逐张确认都已不存在」。
- 读到首张仍存在的单据，或返回其他错误（403、503、无法连接、未带 `code` 的 404、`detail.reason` 为 `route_missing` / `document_unreadable` / `null` 或其他未列入允许列表的值、旧版桥「未知路径」404 等）：立即中止，视为列表或权限异常，本轮作废，`scan_error` 注明「至少 1 张（id=…）仍能读取」或读取错误，不发删除事件。
- 快照数量超过 `empty_scan_confirm_max`，或该项设为 0：不确认，本轮作废。
- 确认途中收到停止信号：立即中止，本轮作废，不记错误。

**离开类型范围不是删除。** 部分类型共用同一数据表，按业务类型、收付方向或红蓝字区分：例如 `dispatch` / `sale_return`、`arrival` / `purchase_return`、`shape_change` / `assembly` / `disassembly`、`scrap_record` / `scrap_disposal`、`ar_receipt` / `ap_payment` / `ar_refund` / `ap_refund`、`ar_bill` / `ap_bill`、质量单据以及 `ar_note` / `ap_note`。

读取同表另一类型单据时，发货单、退货单、到货单、采购退货单和到货拒收单返回 400 `bad_request`（`detail.reason` 为 `type_mismatch`，`detail.type` 为实际类型）；其余类型返回 404 `not_found`（`detail.reason` 为 `document_unreadable`），按「仍存在」处理。因此扫描缺失的单据同样逐张调用 `vouchers/load` 确认（上限 `empty_scan_confirm_max`，0 表示不确认）：

- 返回 `type_mismatch` 或 `document_unreadable`：清除本类型快照，不发 `deleted`；单据在其实际所属类型下产生事件。
- 其他结果（不存在、仍能读取、其他错误）：发送 `deleted`。

水位倒退后的整轮重读适用相同规则。

`vouchers/load` 按单据类型登录 U8 子系统，每张均占用登录与加密点数（点数说明见 `docs/u8-notes.md`「许可点数」），且占用轮询线程（单张最长 `bridge.timeout_seconds`）。仅空扫描与缺失确认时调用；确认删除后快照清空，不再重复。票据（`ar_note`、`ap_note`）规则相同，逐张确认改调 `notes/get`（仅执行 SQL，不登录 U8、不占点数）。

### 票据

`sources` 含 `notes` 时，应收票据 `ar_note`、应付票据 `ap_note`（`AP_Note`，按 `cFlag` 区分）沿用单据轮询机制：表头 `Ufts` 增量、`keys_only` 主键扫描删除。`id` 为 `Auto_ID`，`code` 为票据号 `cVouchID`。

| `kind` | 触发条件 |
| --- | --- |
| `created` / `deleted` | 登记新票据 / 票据被删除 |
| `closed` / `opened` | 余额 `iRAmount` 变为 0（结算、贴现、背书、退回完）/ 由 0 恢复（取消处理） |
| `modified` | 表头 `Ufts` 变更且余额是否为 0 未变（修改票据、部分处理回写余额等） |

- 票据无审核，`verified` 恒为 `false`，不产生 `verified` / `unverified`；`prev` / `curr` 结构同单据。
- 票据处理（托收 9A、退回 9C、贴现 9D、背书 9E）在启用 `arap_process` 时同时生成 `ar_process` / `ap_process` 批次事件，按需订阅。
- 获取票据详情须按 `type` + `id` 调用 `notes/get`（`vouchers/load` 不接受票据类型）。
- 操作员数据权限按往来单位、部门、业务员过滤；不可见票据无事件，权限收窄后原可见票据在主键扫描中视为 `deleted`。

### 基础档案

`sources` 含 `archives` 时，`accounts[].archives` 中的每种档案对应类型 `archive:<档案>`（如 `archive:customer`），读取 `archives/list`（仅执行 SQL，不登录 U8、不占点数）。`id` 恒为 `0`，`code` 为档案编码（两段主键写作 `<第一段>:<第二段>`，与 `archives/get` 一致），`ufts` 为不透明指纹。

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现新编码 |
| `modified` | 有时间戳档案：`ufts` 变更；无时间戳档案：名称或分类编码变更。停用状态均未变 |
| `disabled` / `enabled` | 停用状态 否→是 / 是→否 |
| `deleted` | 编码扫描或整表比对中消失 |

停用状态变更仅发 `disabled` / `enabled`，不另发 `modified`。`prev` / `curr` 为 `{name, class_code, disabled, end_date}`：

- `end_date`：客户、供应商、仓库、部门、存货的停用日期，人员的失效日期，固定资产卡片的处置日期（`yyyy-mm-dd`）；其他档案为 `null`。填写日期即视为停用，不论是否晚于当日。
- `disabled`：上述日期已填、操作员已停用、项目已关闭或固定资产卡片已处置（卡片处置发 `disabled`，不视作删除）。

两类档案读取方式不同：

- **有时间戳**（缺省 32 种）：每轮按水位（`MIN_ACTIVE_ROWVERSION()-1`）增量读取，指纹为 `ufts`；按 `delete_scan_minutes` 以 `keys_only` 扫编码发现删除。人员取 `hr_hi_person` 与 `Person` 较大 rowversion。另有 6 种带时间戳档案缺省关闭，须在 `archives` 中显式指定（见 §5）。
- **无时间戳**（10 种，须在 `archives` 中显式指定，见 §5）：无水位，按 `delete_scan_minutes` 整表比对（`delete_scan_minutes=0` 时不产生事件）。指纹取 `sha256(上次指纹|编码|名称|分类|停用日期|停用)` 前 16 位（新出现编码以发现时刻替代上次指纹），改回原值或删后重建的 `event_id` 均不重复。仅比对上述四项，其他字段变更不触发事件。

其他规则：

- 首次运行仅记快照不发 `created`（`backfill_events=true` 仅对状态库全新时已启用的档案生效，见「首次运行」）。
- 空扫描确认逐条调用 `archives/get`（仅执行 SQL，不占点数，规则同「删除」，仅认 `archive_missing` 或 `document_missing`）。
- 有时间戳档案任意列变更均更新 `ufts`，但事件仅含上述四项；获取全部字段须调用 `archives/get`。夜间任务重写行可能导致 `prev` 与 `curr` 相同的 `modified`，消费方应比对字段内容。
- `account`、`exchange_rate` 按会计年度存放，列表仅返回登录年度数据。启用其一时（缺省包含），操作员凭证文件须填写 `year`，否则启动失败；换年度时须先按 §6「换年度重置」清理这两类档案状态，再修改 `year`。
- 列表受操作员数据权限过滤；权限收窄后原可见记录将在扫描中视为 `deleted`。`operator`、`role` 仅账套主管可读；`fa_card` 数据量大，启用前须评估。

### 总账凭证

`sources` 含 `gl` 时增加类型 `gl_voucher`，读取 `gl/vouchers/digest`（仅执行 SQL，不登录 U8、不占点数）。`GL_accvouch` 无 rowversion，每轮（`poll_interval_seconds`）均读取扫描范围内全部凭证摘要并与快照比对，删除无需等待 `delete_scan_minutes`。

- 扫描范围：操作员凭证年度的未结账期间（`GL_mend`）加最近 `gl_closed_periods` 个已结账期间（缺省 1），不含期间 0（期初）。
- `id` 恒为 `0`；`code` 为 `<凭证类别字>-<凭证号>`（如 `记-12`）；年度、期间在 `prev` / `curr` 中；`ufts` 为链式指纹（不透明值），审核后弃审再审核的 `event_id` 仍不同。

| `kind` | 触发条件 |
| --- | --- |
| `created` / `deleted` | 扫描范围内出现新凭证 / 凭证消失 |
| `audited` / `unaudited` | 审核人空→有 / 有→空 |
| `signed` / `unsigned` | 出纳签字人空→有 / 有→空 |
| `posted` | 记账标志 0→1 |
| `voided` | 作废标志 0→1 |
| `modified` | 金额、分录数、制单人、日期等变更且上述状态未变；取消记账、取消作废亦发 `modified` |

`prev` / `curr`：`year`、`period`、`sign`、`no`、`date`、`maker`、`checker`、`cashier`、`bookkeeper`（记账人）、`posted`、`void`、`debit_total`（借方合计）、`lines`（分录数）、`digest`（内容指纹）；人名为空时为 `null`。审核与签字同轮发生时各发一条，有状态事件时不再发 `modified`。

- 水位记为 `<ident>|<年度>|<期间,...>`（曾发现还原时追加 `|<还原次数>`），`ident` 为 `IDENT_CURRENT('GL_accvouch')`，仅在库还原时倒退并记告警，同时还原次数递增混入新指纹以避免重做凭证 `event_id` 重复。
- 期间滑出扫描范围或换年度时静默移除快照，不发 `deleted`；期间重新进入范围时仅记快照，不发 `created`。
- 整轮未读到任何凭证而范围内有快照时，逐张调用 `gl/vouchers/load` 确认（规则同「删除」）。
- 不可见变化：单轮内往返修改仅见最终状态；仅原地修改分录摘要、科目而借贷合计、分录数、最大 `i_id` 及人员标志未变；数据权限外的凭证（任一行分录可见即整张可见）。

### 应收应付处理

`sources` 含 `arap_process` 时增加 `ar_process`、`ap_process`，读取 `arap/process/list`（仅执行 SQL，不登录 U8、不占点数）。一个事件对应一批处理：同一侧往来明细（`Ar_Detail` / `Ap_Detail`）中处理方式 `cProcStyle` 与处理号 `cCancelNo` 相同的行（不含单据审核行）。应收冲应付、并账、票据背书等双侧记账的处理，两类型各发一条。`id` 为该批最小 `Auto_ID`，`code` 为处理号，`ufts` 为不透明指纹。

| `kind` | 触发条件 |
| --- | --- |
| `processed` | 出现新批次（核销、转账、并账、红票对冲、汇兑损益、票据处理等）；`prev` 为 `null` |
| `cancelled` | 批次被取消（行被删除）；`curr` 为 `null`，`prev` 为最后一次记录 |
| `vouchered` / `unvouchered` | 制单（凭证号 `cPZid` 空→有或更换凭证）/ 取消制单（有→空） |
| `modified` | 金额合计或行数变更而凭证号未变（正常不出现） |

`prev` / `curr` 字段：

| 字段 | 说明 |
| --- | --- |
| `flag` | `AR` / `AP` |
| `style`、`style_name` | 处理方式代码与名称（见下）；未知代码原样输出 |
| `partners` | 往来单位编码 |
| `docs` | `[{type, id, line_id, debit_f, credit_f}]`：单据类型、单据号、行 ID、原币借贷，最多 200 行 |
| `voucher_id` | `cPZid`，未制单为 `null` |
| `gl_sign`、`gl_no` | 凭证类别字、凭证号 |
| `rows`、`min_id`、`max_id` | 总行数、最小与最大 `Auto_ID` |
| `debit_f`、`credit_f` | 原币合计，两位小数字符串 |
| `year`、`period` | 年度、期间 |

`style` 取值：9P 核销、9I 应收冲应付、9J 应付冲应收、BZ 并账、9N 红票对冲、9M 汇兑损益、9A 票据托收、9C 票据退回、9D 票据贴现、9E 票据背书、9F / 9G / 9H 坏账、9K 应收冲应收、9L 应付冲应付、XJ 现结。制单类事件不再另发 `modified`；同一处理号取消后重做（最小 `Auto_ID` 变更）发 `cancelled` + `processed`。

往来明细无 rowversion，每轮分两步读取：

- **新批次按 `Auto_ID` 增量读取。** 每轮自上次水位重读回看窗口，水位推进至 `max(0, watermark − lag)`（不后退），`lag = max(auto_id_lag, ident − watermark)`（`ident` 为 `IDENT_CURRENT`），窗口内已知批次不重发；回滚空号滑出窗口后不发事件。
- **制单、取消制单、取消处理依赖期间摘要。** 每轮按未结账期间加最近一个已结账期间比对批次摘要，有变更者按 `Auto_ID` 区间回读明细补全 `docs`、`gl_sign`、`gl_no`。更早的已结账期间滑出回看窗口后静默清除快照。指纹：新批次为最小 `Auto_ID`，后续变更记 `最小Auto_ID|凭证号|变化序号`；还原后新批次记 `最小Auto_ID#还原次数`，变更追加 `|还原次数`。

其他规则：

- 首次运行或账套还原时仅记快照，不发 `processed`（首次运行且 `backfill_events=true` 除外）；摘要缺失的快照发 `cancelled`。
- 水位格式 `<mark>|<ident>|<还原次数>|<历史界>`：`ident` 变小即判定还原，记告警且还原次数递增。若还原与重做均在两轮间完成且 `ident` 回到原值，无法识别。
- 摘要中出现早于水位的未知批次：最小 `Auto_ID` 大于历史界（晚提交在途事务）补发 `processed`；不大于历史界（如反结账重现）仅记快照。
- 增量读后、摘要前立即制单的批次，本轮发 `processed`（`voucher_id` 为 `null`），下轮补发 `vouchered`。
- 摘要整轮为空而快照待取消时，按最小 `Auto_ID` 逐批回读确认（上限 `empty_scan_confirm_max`），均不可读方发 `cancelled`，否则本轮作废。该回读与摘要权限一致，可防账套或期间错误，但无法识别操作员权限收窄。
- 操作员须具备该侧**全部**往来单位、部门、业务员的数据权限，否则批次行不全，权限收窄还会误发 `cancelled`。
- 年度取桥返回的 `fiscal_year`（无则取登记日期年份）。跨年时须同步更新凭证文件 `year` 或省略 `year`（同总账凭证）。
- 不可见变化：单轮内往返变更；仅改 `cGLSign`、`iGLno_id` 而 `cPZid` 未变；已结账更早期间的原地修改。

### 现存量

`sources` 含 `stock` 时增加 `current_stock`，读取 `stock/current`（仅执行 SQL，不登录 U8、不占点数），缺省关闭。

| `kind` | 触发条件 |
| --- | --- |
| `created` | 出现新现存量行（仓库、存货、批号、自由项组合）；`prev` 为 `null` |
| `modified` | 数量、可用量或冻结状态变更；数量减至 0 亦为 `modified`（`curr.qty` 为 0） |
| `deleted` | 现存量行消失；`curr` 为 `null` |

- `id` 为现存量行主键，`code` 为存货编码，`ufts` 为行版本。
- `prev` / `curr`：`wh_code`、`inv_code`，非空时含 `batch`、`free1`–`free10`、`vmi_ven_code`、`so_type`、`so_line`；以及 `qty`、`qty_aux`、`qty_frozen`、`qty_pending_in`、`qty_trans_in`、`qty_pending_out`、`qty_trans_out`、`qty_available`、`stopped`（数量均为字符串）。
- **合并。** 每轮仅比对最新状态，两轮间的多次变动合并，状态未变不发事件。货位收发明细见[货位流水](ref/stock/position-moves.md)。
- 删除按 `delete_scan_minutes` 整表扫描；整表为空而快照非空时记扫描错误，不发 `deleted`。
- 仅修改库存选项（影响 `qty_available`）不更新行版本，待该行下次变化时反映。水位倒退时整表重读并记告警。
- 大账套现存量行数多时，可适当增大 `poll_interval_seconds`（提高合并率）与 `delete_scan_minutes`。

### 首次运行

`backfill_events=false`（缺省）时，首次运行仅记录快照与水位，不为已有单据发 `created`，后续变更方触发事件；设为 `true` 时将已有单据全部作为 `created` 发送。

对附加数据源（`arap_process`、`archives`、`gl`、`stock`），`backfill_events` 仅对状态库全新时已启用的类型生效；状态库已有数据后新增启用的数据源或档案，首轮一律仅记快照。单据类型与票据（`vouchers`、`notes`）仍按各类型自身首轮判断。

### 部分类型的增量规则

- 来料、产品、其他报检单及其他检验单无审批流，不发 `workflow`。
- 采购结算单（`purchase_settle`）无审核，仅发新增、修改、删除；增量取表头 `psufts` 与表体 `psdufts` 较大者，存货核算回写结算成本（表体 `bAccount`）视为修改。
- 货位调整单（`position_adjust`，表 `AdjustPVouch`）、出入库调整单（`ia_adjust`，表 `JustInVouch`）、存货调价单（`inventory_price_adjust`，表 `SA_InvPriceJustMain`）、退货申请单（`sale_return_apply`，表 `SA_ReturnsApplyMain`）、销售报价单（`sale_quote`，表 `SA_QuoMain`）仅按表头 `ufts` 增量。
- 出入库调整单的 `verified` 表示表体各行均已记账；记账仅改表体而不改表头时不触发 `verified`（期末处理自动生成的调整单照常发 `created`）。
- 退款单（`ar_refund`、`ap_refund`）的事件规则同收付款单。

### 看不到的变化

- 锁定 / 解锁：列表不含锁定人字段。
- 仅变更审批流待办表（`Table_Task`）而表头 `iVerifyStateNew`、`cCurrentAuditor` 未变的动作（如多人节点中一人先办、代理人变更），不发 `workflow`。逐条待办应使用 `workflow/state` 的 `pending` 对账；会签或多审批人时切勿假设仅有一名审核人。
- 被拦截未写入数据库的操作。
- 同一轮次内往返修改（如审核后弃审）仅可见最终状态，不补发中间状态。
- 票据仅改处理记录（`AP_Note_Sub`）而表头 `Ufts` 未变时不可见，待表头再改时反映。
- 仅改表体而表头 rowversion 未变：表体带 rowversion 的类型取表头表体较大者，可见；表体无 rowversion 的类型不可见。由表体推导的状态（如生产订单审核状态）同理，上线前应在测试账套验证。
- 删除最长延迟一个 `delete_scan_minutes`；扫描失败期间不发 `deleted`。
- 下游回写不改来源单据行版本的进度，见[到货单的执行进度](#到货单的执行进度)。
- 数据权限：操作员须具备已启用数据源（`arap_process`、`archives`、`notes`、`gl`、`stock`）涉及的**全部**数据权限。权限收窄会导致原可见记录被误发为 `cancelled` / `deleted`，放开后又作为新记录发出；调整权限前须先停止服务。
- 账套库还原至较早备份时，rowversion 水位可能未回退，导致旧值单据不发 `modified`；还原后应删除状态库并以 `run --init` 重建。

### 替代物料清单

`bom` 事件仅覆盖标准 BOM，不轮询替代 BOM。

### 到货单的执行进度

到货单表体无 rowversion。报检、入库回写到货行累计数量（`fInspectQuantity`、`fValidInQuan` 等）时表头行版本不变，不产生到货单事件。镜像消费方按下游事件重读来源到货单：

- `qm_incoming_inspect` 事件：调用 `vouchers/load` 读取该报检单，响应的 `source`（`type=arrival`、`id`）即到货单。
- `purchase_in` 事件：调用 `vouchers/load` 读取该入库单，参照到货单或来料检验单的行含 `iarrsid`（到货行 `Autoid`），据此定位到货单。
- `deleted` 事件无法读取单据：消费方须在镜像中维护下游单据与到货单的关联，删除时据此重读。

### 生产订单行版本的范围

生产订单的 `ufts` 取订单头、订单行、计划日期（`mom_morder`）及子件用料（`mom_moallocate`）的最大行版本。增量读取不补发已有水位之前的变更；水位倒退时全量重读并按快照差异生成事件；补齐历史数据须按 `type` 与 `id` 重读订单。

## 3. 消费示例

本节说明 Redis Streams 消费方式，HTTP 推送接收方示例见 [§7](#7-http-推送)。

使用消费组读取，处理成功后执行 `XACK` 并按 `event_id` 去重（示例使用 Redis 键保留 7 天）。消费方重启后先从 `0` 读取本消费者未确认消息，再切至 `>` 读取新消息。

```python
import json
import redis

r = redis.Redis(host="redis", port=6379, decode_responses=True)
stream, group, me = "u8co:events:999", "erp-sync", "worker-1"
try:
    r.xgroup_create(stream, group, id="0", mkstream=True)
except redis.ResponseError as exc:
    if "BUSYGROUP" not in str(exc):
        raise

def handle(event: dict) -> None:
    print(event["kind"], event["type"], event["id"], event["code"])

start = "0"  # 先处理名下未确认消息，再读取新消息
while True:
    got = r.xreadgroup(group, me, {stream: start}, count=100, block=5000)
    if not got or not got[0][1]:
        start = ">"
        continue
    for msg_id, fields in got[0][1]:
        # 去重标记须在业务处理成功后写入；处理逻辑亦应幂等
        if not r.exists("seen:" + fields["event_id"]):
            handle(json.loads(fields["payload"]))
            r.set("seen:" + fields["event_id"], 1, ex=7 * 86400)
        r.xack(stream, group, msg_id)
```

使用 `redis-cli` 查看事件流与消费组：

```bash
redis-cli XRANGE u8co:events:999 - + COUNT 5
redis-cli XINFO GROUPS u8co:events:999
```

**事件流裁剪仅删除所有消费组均已确认的事件。** `XADD` 不带 `MAXLEN`。每个事件流最多每分钟检查一次，长度超过 `redis.maxlen`（缺省 100 万条）时：

- 存在消费组：取各消费组仍需保留的最小 ID（有待确认取其最小，否则取 `last-delivered-id`）中的最小值，以 `XTRIM MINID ~` 仅裁剪早于该 ID 的消息。未读或未确认消息均不删除。裁剪后仍超长时，`/status` 的 `warnings` 与日志均输出告警。
- 无任何消费组：按 `MAXLEN ~ maxlen` 裁剪并记录警告日志。可靠消费须使用消费组（`XREADGROUP` + `XACK`），勿仅用 `XREAD`。

不再使用的消费组须执行 `XGROUP DESTROY` 删除，否则事件流将持续增长。Redis 内存应按最慢消费者的最大积压量预留。

## 4. 部署

### 与 API 服务同机部署（Linux）

推荐与 API 服务同机部署，通过 `u8co setup` 自动生成配置与 Compose 文件（见[Linux 部署](linux.md#events)）：

```bash
sudo u8co setup --events-push-url https://app.example.com/u8co/events --events-operator 801:op001
sudo u8co events push-test
```

使用 Redis Streams 代替 HTTP 推送时，将 `--events-push-url <地址>` 替换为 `--events`。

### Windows 服务

Windows 上使用安装程序或 `install-events.ps1` 安装为系统服务，自带 Python，无需容器亦无需安装 API 服务，步骤见[安装事件推送服务](windows.md#install-events)；使用脚本时见[手动安装](manual-install.md#events-windows)。

- 运行目录缺省为 `%ProgramData%\U8Co\events`，配置文件固定为 `<运行目录>\config\config.json`（路径须为带盘符的绝对路径）。
- 安装缺省启用 HTTP 推送；改用 Redis 时按 §5 编辑 `config.json` 后重启服务。
- 宿主程序 `u8co-events-service.exe` 命令与退出码见 §6「命令与退出码」。

### 单独使用 Docker Compose

仅部署事件服务时，使用 `events/compose.example.yml`：

```bash
cd events
cp compose.example.yml compose.yml
mkdir -p secrets config
printf '%s' '<64 位小写十六进制>' > secrets/bridge.secret
cat > secrets/operator-999.json <<'JSON'
{"acc": "999", "operator": "<只读操作员>", "password": "<口令>"}
JSON
sudo chown 10001 secrets/* && sudo chmod 0600 secrets/*
cp config.example.json config/config.json     # 按实际环境修改
docker compose up -d
docker compose exec u8co-events u8co-events status
```

- 容器以 uid 10001、只读根文件系统运行，状态库位于命名卷 `events-state`（`/var/lib/u8co-events`）。**该卷须持久保存**：卷丢失后，出箱中未确认的事件与水位之后的变化均无法恢复；Redis 发布时若状态库为空而 Redis 已有事件流，服务拒绝启动（退出码 4），见[状态库丢失](#状态库丢失)。
- 镜像名由环境变量 `U8CO_IMAGE_OWNER` 与标签组成，见 `events/compose.example.yml` 的 `image:` 行；`U8CO_IMAGE_OWNER` 为发布仓库的 GitHub 所有者（小写，与 Linux 部署相同）。从源码构建时按样例注释改用 `build:`，构建上下文为仓库根目录（须包含 `co/client`，排除规则见 `events/Dockerfile.dockerignore`），执行 `docker compose up -d --build`。
- 本机 IP 须加入 U8 连接服务的 `allowedClients`；操作员使用仅具查询权限的 U8 账号即可。
- 使用独立 Redis 时须按 §5「Redis 持久化要求」配置；HTTP 推送无需 Redis，容器须能访问接收地址（[§7](#7-http-推送)）。

### 从源码运行

```bash
cd events
uv sync --frozen
export PYTHONPATH=..                                   # 确保可导入 co.client
export U8CO_EVENTS_CONFIG=/etc/u8co-events/config.json
uv run u8co-events check                               # 检查配置、密钥权限、状态库与发布目标
uv run u8co-events run
```

从源码运行时亦可使用 `python -m u8co_events <命令>`。

## 5. 配置

配置文件为 JSON 格式，出现未知键时启动失败。路径按顺序取 `--config`、环境变量 `U8CO_EVENTS_CONFIG`，缺省 `/etc/u8co-events/config.json`（Windows：`%ProgramData%\U8Co\events\config\config.json`）。样例见 `events/config.example.json`。

表中 `0600` / `0400` 为 Linux 权限要求；Windows 上按 NTFS ACL 校验，见[配置参考](configuration.md#windows-acl)。

| 键 | 缺省 | 说明 |
| --- | --- | --- |
| `bridge.base_url` | 必填 | U8 连接服务地址，形如 `http://192.0.2.10:18089/u8co`：`http` 或 `https`，端口可省，主机支持 IPv6 字面量（`[2001:db8::10]`），路径须为 `/u8co`，不得含账号口令、查询串或片段 |
| `bridge.secret_file` | 必填 | 连接密钥文件，权限须为 0600 或 0400 |
| `bridge.timeout_seconds` | 60 | 单次调用 U8 连接服务超时，5–600 秒 |
| `accounts[].acc` | 必填 | 3 位数字账套号 |
| `accounts[].operator_file` | 必填 | 操作员凭证 JSON（见下文），权限须为 0600 |
| `accounts[].sources` | `["vouchers"]` | 启用的数据源：`vouchers`、`arap_process`、`archives`、`gl`、`notes`、`stock`。各类型在 `status` 中各占一行 |
| `accounts[].types` | 全部单据类型 | 轮询的单据类型，缺省为 `co/client/u8co_kinds.py` 的 `KIND_NAMES`（票据通过 `sources` 的 `notes` 启用）。`sources` 不含 `vouchers` 时禁止配置 `types` |
| `accounts[].archives` | 缺省 32 种有时间戳档案 | `sources` 含 `archives` 时轮询的档案名（`archives/list`）。须显式启用的档案见表后清单；`sources` 不含 `archives` 时禁止配置 |
| `accounts[].restored_by_tests` | `false` | 标记为会被测试还原的测试账套：水位倒退仅记警告，不报不健康 |
| `publisher.kind` | `redis` | `redis`：Redis Streams；`http`：[HTTP 推送](#7-http-推送)；`stdout`：逐行输出至标准输出，仅用于开发调试 |
| `publisher.batch` | 100 | `redis` / `stdout`：1–1000，每批发布条数。`http`：固定为 1，禁止配置该键 |
| `publisher.idle_seconds` | 1.0 | 出箱空闲时的检查间隔，0.1–60 秒 |
| `state_path` | `/var/lib/u8co-events/state.sqlite3` | SQLite 状态库（Windows：`%ProgramData%\U8Co\events\data\state.sqlite3`）；Linux 目录 0700、文件 0600，Windows 须位于本机 NTFS 盘 |
| `timezone` | 本机时区 | 登录日期与缺省年度所依据的时区：`+HH:MM` / `-HH:MM` 或 IANA 时区名（含夏令时，需 tzdata）。容器缺省多为 UTC，应设为 U8 服务器所在时区 |
| `poll_interval_seconds` | 30 | 轮询间隔，5–3600 秒 |
| `page_limit` | 500 | 每页条数，1–500 |
| `delete_scan_minutes` | 30 | 删除扫描间隔，0–10080 分钟；0 表示不扫描、不产生 `deleted` |
| `empty_scan_confirm_max` | 50 | 空扫描或水位倒退整轮读取为空时的逐条确认上限，0–500；0 表示不确认，空扫描一律作废 |
| `auto_id_lag` | 500 | 应收应付处理按 `Auto_ID` 增量读取时每轮最少回看条数，50–1000000 |
| `gl_closed_periods` | 1 | 总账凭证除未结账月份外另比对的最近已结账月份数，0–12 |
| `backfill_events` | `false` | 首次运行是否为已有记录发 `created`（见 §2「首次运行」） |
| `outbox_high_water` | 100000 | 出箱积压暂停轮询阈值，1000–10000000（水位不前移，恢复后自动追平） |
| `redis.url` | `redis://redis:6379/0` | 仅用于 `publisher.kind=redis`。`redis://`、`rediss://` 或 `unix://`，不得内嵌口令（`user:口令@` 或 `?password=` 启动失败） |
| `redis.password_file` | 空 | Redis 口令文件（0600），口令仅可存放于此 |
| `redis.stream_prefix` | `u8co:events:` | 事件流名 = 前缀 + 账套号 |
| `redis.maxlen` | 1000000 | 事件流裁剪阈值，1000–100000000；仅裁剪所有消费组均已确认的消息（见 §3） |
| `redis.allow_nondurable_redis` | `false` | 跳过 Redis 持久化强制校验（见下文「Redis 持久化要求」） |
| `push.url` | 必填（`kind=http`） | 接收地址，`http` 或 `https`，可带路径和查询串；仅限 ASCII，不得含账号口令和片段。单服务仅对应一个地址，多接收方由接收侧分发或改用 Redis |
| `push.secret_file` | 必填（`kind=http`） | 签名密钥文件（0600 或 0400）。内容为 `whsec_` 前缀后接 24–64 字节密钥的标准 Base64（解码后的字节数，非字符数） |
| `push.ca_file` | 空 | 私有证书机构 PEM 文件。填写时仅信任该根证书，留空使用系统根证书 |
| `push.timeout_seconds` | 10 | HTTP 推送连接与收发超时，1–60 秒 |
| `health.listen` | `127.0.0.1:8090` | 健康检查监听地址，留空关闭 |
| `allow_reseed` | `false` | 状态库为空而 Redis 已有事件流时是否允许重新回填（见[状态库丢失](#状态库丢失)） |

`accounts[].archives` 中须显式写入方启用的档案：

- **有时间戳（须写明方开，6 种）**：`batch_property`、`shipping_choice`、`pay_condition`、`voucher_rd_style`、`warehouse_inventory`、`inventory_position`。
- **无时间戳（按删除扫描节奏整表比对，10 种）**：`voucher_sign`、`project`、`project_category`、`customer_address`、`customer_invoice_company`、`customer_bank`、`vendor_bank`、`fa_card`、`operator`、`role`（后三项数据量大或仅账套主管可读）。

环境变量仅覆盖路径，不覆盖行为开关：`U8CO_EVENTS_STATE`（`state_path`）、`U8CO_EVENTS_SECRET_FILE`（`bridge.secret_file`）、`U8CO_EVENTS_REDIS_PASSWORD_FILE`（`redis.password_file`）。Windows 服务以 `config.json` 为准，系统环境中的 `U8CO_*` 与 `PYTHON*` 均不生效。

### Redis 持久化要求

本小节仅适用于 `publisher.kind=redis`（缺省）。启动时通过 `CONFIG GET` 核对 Redis，不合格则拒绝启动（退出码 2）：

| 配置 | 要求 |
| --- | --- |
| `appendonly` | `yes` |
| `appendfsync` | `always`；Redis 7.2 及以上亦接受 `everysec`（以 `WAITAOF` 确认落盘）。`no` 一律拒绝 |
| `no-appendfsync-on-rewrite` | Redis 7.2 以下须为 `no`（避免 AOF 重写期间停止 fsync） |
| `maxmemory-policy` | 设置 `maxmemory` 时须为 `noeviction`（防止内存满时淘汰事件流） |

托管 Redis 禁用 `CONFIG` 时同样拒绝启动；确认可接受丢数据时方可设置 `redis.allow_nondurable_redis=true`（仅记警告）。启动时无法连接 Redis 退出码为 3，待 Redis 恢复后重启即可。

Redis 7.2 及以上将一批 `XADD` 与末尾 `WAITAOF 1 0 10000` 置于同一 pipeline 发送，并关闭客户端自动重试：确认本机已 fsync 方视为成功，失败由出箱整批重发。`events/compose.example.yml` 内置的 `redis:7-alpine` 已按上述参数配置并挂载命名卷。

### 操作员凭证文件

JSON 对象，权限 0600：

| 键 | 说明 |
| --- | --- |
| `acc` | 必填。账套号，与 `accounts[].acc` 一致 |
| `operator` | 必填。U8 操作员编码，1–20 个字符，不含空白、控制字符、单引号、双引号、分号、反斜杠 |
| `password` | 必填。口令 |
| `year` | 可选，4 位账套年度。省略时按 `timezone` 取当年、登录日期为当日，跨年无需修改；填写时按该年度登录，过年后登录日期为当年 12 月 31 日。启用 `account` 或 `exchange_rate` 档案时必填（见 §2） |

## 6. 运维

### 命令与退出码

Linux 与源码运行使用 `u8co-events`（与 API 同机部署时可通过 `u8co events <命令>` 调用）：

| 命令 | 作用 |
| --- | --- |
| `u8co-events run` | 启动轮询和发布，`SIGTERM` / `SIGINT` 停止（Windows 上 Ctrl+C / Ctrl+Break） |
| `u8co-events run --init` | 状态库为空而 Redis 已有事件流时允许重新回填，等效于 `allow_reseed=true` |
| `u8co-events check [--json]` | 执行启动检查（Redis 发布含持久化与状态卷校验），不轮询、不推送。`--json` 输出一行 `{"ok", "problems": [{"code", "text"}]}`，`code` 为 `config_invalid`、`redis_unavailable`、`reseed_refused` 或 `state_unavailable` |
| `u8co-events status` | 只读输出各类型水位、快照数、延迟、删除扫描、最后错误及出箱积压（JSON） |
| `u8co-events healthcheck` | 请求本机 `/healthz` 并输出响应，健康时退出码 0（容器 `HEALTHCHECK` 使用） |
| `u8co-events push-test` | HTTP 推送：发送签名测试事件（[§7](#7-http-推送)） |

`u8co-events` 退出码：0 正常；1 线程异常退出、状态库不可用、`health.listen` 监听失败或 `push-test` 未送达；2 配置错误（含 Redis 持久化不合格）；3 启动时无法连接 Redis；4 状态库为空而 Redis 已有事件流，拒绝启动；7 `push-test` 结果未知。

**Windows 宿主程序** `u8co-events-service.exe` 与 API 服务宿主共用代码与离线包，日志位于 `<root>\logs\service-yyyyMMdd.log`（保留 30 天）：

| 命令 | 作用 | 退出码 |
| --- | --- | --- |
| `--root <目录> [--service-name <服务名>] --check-config [--json]` | 执行 `check`（服务名缺省 `u8co-events`）。`--json` 形状同桥：`ok`、`warnings`，不通过时为 `ok`、`code`、`message`（与直接执行 `u8co-events check --json` 的 `problems` 数组不同） | 0；3 不通过 |
| `--root <目录> --health` | 执行 `healthcheck` | 0；1 |
| `--root <目录> [--service-name <服务名>] --run <参数...>` | 执行 `u8co-events <参数...>`，例如 `--run push-test` | 子命令退出码 |
| `--root <目录> --console [--stop-event <名字>]` | 前台运行，Ctrl+C 或指定事件停止 | 0；5 进程自行结束；6 超时强制结束 |
| `--version` | 离线包版本号 | 0；3 |
| `--selftest` | 自检 | 0；1 |

宿主另有退出码 2（参数错误）和 4（Python 启动失败）。停止服务时最多等待 `bridge.timeout_seconds` 与 `push.timeout_seconds` 较大者加 20 秒，超时强制结束；未发送事件留在状态库，下次启动继续发送。Python 自行结束时宿主按失败退出，由服务管理器的恢复设置重启。

### 健康检查

`health.listen`（缺省 `127.0.0.1:8090`，留空关闭）提供以下只读路径：

- `GET /healthz`：健康返回 200，否则 503。
- `GET /status`：始终返回 200，正文同 `/healthz`。
- `GET /metrics`：Prometheus 文本格式，指标见[监控指标](configuration.md#metrics)。

健康检查以只读模式（`mode=ro`）读取状态库，不建库、不写库，状态库不存在时返回 503。仅统计配置中启用的（账套, 类型），已移除类型的旧记录不计入。`health.listen` 监听失败时服务拒绝启动。

不健康（`problems`）判定条件：

- 轮询或发布线程退出；发布线程超过 5 分钟未成功完成一轮（如无法连接 Redis 或接收地址）。
- 出箱首条事件连续发布失败 5 次以上（注明 `event_id`）。
- 某类型超过轮询停滞时限 `max(10 分钟, 10 × poll_interval_seconds)` 未成功轮询。
- 删除扫描失败（`scan_error`），或超过 `max(轮询停滞时限, 3 × delete_scan_minutes)` 未完成扫描（`delete_scan_minutes` 为 0 时不检查扫描停滞）。
- 24 小时内发生过水位倒退（测试账套 `restored_by_tests=true` 除外）。

启动后的前 `max(10 分钟, 10 × poll_interval_seconds)` 不检查轮询与扫描停滞。`warnings` 仅作提示，不影响 200/503：事件流超 `maxlen` 但消费组未读完；测试账套被还原；已移除账套留有未发事件。

`types[].lag_seconds` 为距上次成功轮询秒数，`scan_age_seconds` 为距上次删除扫描秒数，`outbox_size` 为配置账套的待发事件数。`outbox_head` 为最早待发事件（无待发时为 `null`）：

```json
{"account": "801", "type": "sale_order", "id": 1000123, "code": "DEMO-001", "kind": "verified",
 "created_at": "2026-01-15T02:20:00Z", "failures": 8, "error": "PublishError: HTTP 推送失败：状态码 401"}
```

| 字段 | 说明 |
| --- | --- |
| `account`、`type`、`id`、`code`、`kind` | 同事件字段；无单据 ID 的附加数据源 `id` 为 0，无编号时 `code` 为实体键，可为 `null` |
| `created_at` | 发现变更时间（UTC） |
| `failures`、`error` | 连续发布失败次数与最近错误（无失败为 `0`、`null`）。`status` 命令无法读取进程内计数，恒为 `0`、`null` |

### 常见运维处理

- **积压。** `status` 中 `outbox_size` 持续增长表明无法发布至 Redis 或接收地址，查看日志中的「发布失败」。达到 `outbox_high_water` 后暂停轮询，恢复后自动追平。
- **未能送达的事件。** 出箱按序发送，首条受阻会阻塞后续事件。首条连续失败 3 次后改为单条重试，ERROR 日志记录其 `event_id`、账套、类型与单据 ID；连续失败 5 次后 `/healthz` 返回 503。日志与 `problems` 仅含状态码或错误类别，不含地址、密钥或应答正文。服务不自动跳过或丢弃事件，修复原因后自动继续。
- **移除账套。** 从 `accounts` 移除的账套停止轮询，未发事件保留在状态库并在 `warnings` 中提示条数；重新加入后继续发送。
- **单类型报错。** 查看 `status` 的 `last_error`；该类型水位不前移，不影响其他类型。删除扫描错误记在 `scan_error`，待下次扫描成功后清除。`scan_error` 提示「仍能读取」或读取出错时检查操作员权限与账套；提示「超过逐张确认上限」且确认已全删时，可临时调大 `empty_scan_confirm_max`（最大 500）。
- **水位倒退。** 桥返回水位小于已存水位，表明数据库被还原或凭证指向他库。服务全量重读并与快照重新比对发事件，随后按新水位继续；整轮为空而快照非空时执行逐条确认（每 `delete_scan_minutes` 最多一次，为 0 时每 30 分钟一次，重启重置）。`status` 记录 `watermark_reset_at` 与新旧水位，24 小时内健康检查告警。还原后 `ufts` 可能重复，需人工核对该时段；应收应付处理与总账凭证按 `ident` 识别还原并切换指纹。测试账套恢复备份后应等待一轮轮询再继续测试。
- **换年度重置。** 修改凭证文件 `year` 前，须停止服务、清理状态库中 `archive:account` 与 `archive:exchange_rate` 的记录，修改 `year` 后再启动。启动首轮按新年度重建快照，不发 `created`、`deleted`；停机期间 `archive:account` 与 `archive:exchange_rate` 的变更无事件，消费方按需重读。若仅订阅这两类档案，清理后状态库为空，按[状态库丢失](#状态库丢失)处理。

  Linux（Docker Compose，账套号按实际替换）：

  ```bash
  docker compose stop u8co-events
  docker compose run --rm -T --entrypoint python u8co-events - <<'PY'
  import sqlite3
  db = sqlite3.connect("/var/lib/u8co-events/state.sqlite3")
  with db:
      for name in ("account", "exchange_rate"):
          key = ("801", "archive:" + name)
          db.execute("DELETE FROM entity_snap WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM type_state WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM meta WHERE key = ?", ("backfill|%s|%s" % key,))
  PY
  docker compose up -d
  ```

  Windows（以管理员身份运行；订阅了这两类档案的账套，`set-events.ps1` 不接受新的 `year`，须直接修改 `config\operator-801.json`）：

  ```powershell
  Stop-Service u8co-events
  @'
  import sqlite3, sys
  db = sqlite3.connect(sys.argv[1])
  with db:
      for name in ("account", "exchange_rate"):
          key = ("801", "archive:" + name)
          db.execute("DELETE FROM entity_snap WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM type_state WHERE account = ? AND type = ?", key)
          db.execute("DELETE FROM meta WHERE key = ?", ("backfill|%s|%s" % key,))
  db.close()
  '@ | & "$env:ProgramData\U8Co\events\app\runtime\python.exe" - "$env:ProgramData\U8Co\events\data\state.sqlite3"
  notepad "$env:ProgramData\U8Co\events\config\operator-801.json"   # 修改 year 并保存
  Start-Service u8co-events
  ```

- **重建。** 需从头开始时：停止服务，删除状态库文件（含 `-wal`、`-shm`），重新启动。删除前须先通过 `status` 确认 `outbox_size` 为 0 且 `warnings` 中无已移除账套的滞留事件。
- **操作员权限。** 操作员须具备所轮询类型的查询权限，否则该类型返回 403（`last_error`）、水位不前移。部分类型所需功能 ID（满足其一即可，账套主管不受限）：

  | 类型 / 数据源 | 功能 ID |
  | --- | --- |
  | `ar_bill` / `ap_bill` | `AR21101` 或 `AR0601021` / `AP21101` 或 `AP0601021` |
  | `ar_refund` / `ap_refund` | 同收款单 `AR0601031`、`AR22101` / 同付款单 `AP0601031`、`AP22101` |
  | `qm_incoming_inspect`、`qm_product_inspect` | `QM02010101`、`QM02020101` |
  | `qm_other_inspect`、`qm_other_check` | `QM02060101` / `QM030601`；`QM02060201` / `QM030603` |
  | `purchase_settle`、`position_adjust` | `PU040305`；`ST010807` |
  | `ia_adjust` | 入库调整单 `IA1001` / `IA02040201`，或出库调整单 `IA1004` / `IA02040301` |
  | `inventory_price_adjust`、`sale_return_apply`、`sale_quote` | `SA03120202` / `SA0312020301`；`SA03250104` / `SA03250201`；`SA03000101` / `SA03000201` |
  | `archives`（货位、收发类别、本单位开户银行、行业分类） | `AS030Q`、`AS016Q`、`AS013Q`、`AS050Q` |
  | `archives`（`batch_property`） | `AS703Q`，另受存货数据权限限制 |
  | `arap_process`（`arap/process/list`） | `AR0807`、`AR060107`、`AR0503` 之一（应付同理） |
  | `stock`（`stock/current`） | `ST020107_01` |

- **版本搭配。** 先升级 U8 连接服务，再升级事件服务。状态库结构仅增量扩展，旧程序可直接读写新库（0.3.0 及更早版本除外，遇到高版本库将拒绝启动）。
- **负载。** 轮询均经 U8 连接服务只读线程池。大账套启用 `arap_process`、`gl` 前应在测试账套测量单轮耗时，必要时调大 `poll_interval_seconds`。

### 状态库丢失

- **Redis 发布。** 状态库为空而 Redis 已有对应账套的事件流时，服务拒绝启动（`run` 与 `check` 均返回退出码 4），以防静默回填丢失水位之后的变更及未发事件。确认接受损失后，执行一次 `u8co-events run --init`（或临时设 `allow_reseed=true`），回填完成后移除该设置。
- **HTTP 推送。** 无可对照的事件流，状态库为空时照常启动并自当前状态起记（`allow_reseed` 与 `--init` 无效）；丢失期间的变化与未发事件不再补发。如需重新发送现有数据，可设 `backfill_events=true`（见 §2「首次运行」），接收方按下表业务键覆盖更新（重发去重仍按 `event_id`）。状态库仍须置于持久卷。

| 数据源 | 覆盖更新键（`style`、`year`、`period`、`sign`、`no` 取自 `curr`，`curr` 为 `null` 时取 `prev`） |
| --- | --- |
| 单据、票据 | `account` + `type` + `id` |
| 应收应付处理 | `account` + `type` + `style` + `code`（处理号） |
| 基础档案 | `account` + `type` + `code` |
| 总账凭证 | `account` + `year` + `period` + `sign` + `no` |
| 现存量 | `account` + `type` + `id`（现存量行主键） |

## 7. HTTP 推送

`publisher.kind` 设为 `http` 时，事件服务以 `POST` 将事件逐条发送至接收地址，无需 Redis。请求按 [Standard Webhooks](https://www.standardwebhooks.com/)（对称签名 `v1`）签名。配置项 `push.url`、`push.secret_file`、`push.ca_file`、`push.timeout_seconds` 见 [§5 配置](#5-配置)。

- `https` 地址始终校验证书与主机名，不使用系统代理环境变量；跨主机时应使用 `https`。
- 接收方持续未应答 `2xx` 时，首条事件按 1 秒起指数退避（最长 60 秒）持续重试，后续事件须等待该条确认，不跳过、不丢弃，亦无手工跳过命令（3 次 / 5 次告警规则见 §6「未能送达的事件」）。事件逐条等待应答，积压消费速率取决于接收方响应时间。

### 生成密钥与试发

生成签名密钥（接收方使用相同值）：

```bash
python3 -c 'import base64, secrets; print("whsec_" + base64.b64encode(secrets.token_bytes(32)).decode())' > secrets/push.secret
chmod 0600 secrets/push.secret          # 容器部署时另需 chown 10001
```

检查配置并试发测试事件（`push-test` 不读写状态库，服务运行中可执行）：

```bash
u8co-events check
u8co-events push-test
```

`push-test` 退出码：0 已送达（接收方应答 `2xx`）；1 未送达（无法连接、未发完或非 `2xx`）；2 配置错误；7 结果未知（请求已发出，连接中断、超时或应答无效，接收方可能已收到）。测试事件信封格式同常规事件：`type` 为 `test`，`kind` 为 `ping`，`id` 为 `0`，`account` 为首个配置账套，`code`、`prev`、`curr` 为 `null`。

### 请求格式

| 项 | 内容 |
| --- | --- |
| 方法与地址 | `POST`，`push.url` |
| 正文 | 事件 JSON（即 §2「字段」中的 `payload`），UTF-8 |
| `Content-Type` | `application/json; charset=utf-8` |
| `User-Agent` | `u8co-events/<版本>` |
| `webhook-id` | 事件的 `event_id`，重发时不变 |
| `webhook-timestamp` | 本次发送时刻，Unix 秒 |
| `webhook-signature` | `v1,<base64(HMAC-SHA256(密钥, webhook-id + "." + webhook-timestamp + "." + 正文))>`；密钥为 `whsec_` 后部分的 Base64 解码结果 |

该请求头可含多个以空格分隔的签名，任一匹配即通过。应答 `2xx` 视为已送达并忽略正文；其他状态码（含 `1xx`）、重定向（不跟随）、超时、连接或 TLS 错误均视为失败，事件留在出箱等待重试。

### 接收方实现

1. 使用原始请求字节验签（切勿先解析再序列化），采用常数时间比较。
2. `webhook-timestamp` 与本机时间偏差超过 5 分钟时拒绝，双方时钟须保持同步。
3. **事件落盘后立即应答 `2xx`，再异步处理。** 处理缓慢或失败不得阻塞发送方，后续事件须等待该条确认。
4. 按 `webhook-id` 去重：重复送达的事件同样应答 `2xx`。

以下两个示例仅演示验签、落盘与去重；正式环境应替换为生产数据库（以 `webhook-id` 为唯一键）并置于 HTTPS 之后。

**Python**（仅使用标准库，SQLite 表作收件箱，`webhook_id` 为主键）：

```python
import base64
import hashlib
import hmac
import os
import sqlite3
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

with open(os.environ["PUSH_SECRET_FILE"], encoding="ascii") as handle:
    KEY = base64.b64decode(handle.read().strip().removeprefix("whsec_"))
DATABASE = os.environ.get("INBOX_DB", "inbox.sqlite3")
TOLERANCE_SECONDS = 300
MAX_BODY = 1024 * 1024


def verified(headers, body: bytes) -> bool:
    message_id = headers.get("webhook-id", "")
    timestamp = headers.get("webhook-timestamp", "")
    try:
        if abs(time.time() - int(timestamp)) > TOLERANCE_SECONDS:
            return False
    except ValueError:
        return False
    content = f"{message_id}.{timestamp}.".encode() + body
    expected = "v1," + base64.b64encode(hmac.new(KEY, content, hashlib.sha256).digest()).decode()
    signatures = headers.get("webhook-signature", "").split()
    return any(hmac.compare_digest(item.encode(), expected.encode()) for item in signatures)


def store(message_id: str, body: bytes) -> None:
    db = sqlite3.connect(DATABASE, timeout=5)
    try:
        with db:  # 提交后返回
            db.execute("INSERT OR IGNORE INTO inbox(webhook_id, body) VALUES (?, ?)", (message_id, body))
    finally:
        db.close()


class Receiver(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"  # 保持连接
    timeout = 120

    def do_POST(self) -> None:
        length = int(self.headers.get("Content-Length", 0))
        if not 0 < length <= MAX_BODY:
            self.close_connection = True
            return self.reply(413)
        body = self.rfile.read(length)
        if not verified(self.headers, body):
            return self.reply(401)
        store(self.headers["webhook-id"], body)
        self.reply(200)

    def log_message(self, format: str, *args: object) -> None:
        pass  # 避免缺省日志记录含令牌的请求行

    def reply(self, status: int) -> None:
        self.send_response(status)
        self.send_header("Content-Length", "0")
        self.end_headers()


if __name__ == "__main__":
    db = sqlite3.connect(DATABASE)
    db.execute("CREATE TABLE IF NOT EXISTS inbox(webhook_id TEXT PRIMARY KEY, body BLOB, done INTEGER DEFAULT 0)")
    db.close()
    ThreadingHTTPServer(("127.0.0.1", int(os.environ.get("PORT", "8080"))), Receiver).serve_forever()
```

业务处理程序另行读取 `done = 0` 的行，按 `rowid` 顺序处理后置 `done = 1`，记录须保留一段时间以识别重发。

**C#**（.NET 6 及以上，`Microsoft.NET.Sdk.Web` 模板缺省开启 `ImplicitUsings` 的 `Program.cs`；以目录作收件箱，每事件一文件）：

```csharp
using System.Security.Cryptography;
using System.Text;

var secret = File.ReadAllText(Environment.GetEnvironmentVariable("PUSH_SECRET_FILE")!).Trim();
var key = Convert.FromBase64String(secret.Substring("whsec_".Length));
var inbox = Directory.CreateDirectory("inbox").FullName;
var gate = new object();

var app = WebApplication.CreateBuilder(args).Build();

app.MapPost("/u8co-events", async (HttpRequest request) =>
{
    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    var body = buffer.ToArray();
    var id = request.Headers["webhook-id"].ToString();
    var timestamp = request.Headers["webhook-timestamp"].ToString();
    var signatures = request.Headers["webhook-signature"].ToString();
    if (!Verified(key, id, timestamp, signatures, body))
        return Results.StatusCode(401);
    Store(id, body);
    return Results.Ok();
});

app.Run();

static bool Verified(byte[] key, string id, string timestamp, string signatures, byte[] body)
{
    if (!long.TryParse(timestamp, out var sent))
        return false;
    var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sent;
    if (age > 300 || age < -300)
        return false;
    var content = Encoding.UTF8.GetBytes($"{id}.{timestamp}.").Concat(body).ToArray();
    using var hmac = new HMACSHA256(key);
    var expected = Encoding.ASCII.GetBytes("v1," + Convert.ToBase64String(hmac.ComputeHash(content)));
    return signatures.Split(' ').Any(item =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(item), expected));
}

// 业务处理程序读取 *.json，处理完成后改名为 *.done（保留一段时间以识别重发）。
void Store(string id, byte[] body)
{
    var pending = Path.Combine(inbox, id + ".json");
    lock (gate)
    {
        if (File.Exists(pending) || File.Exists(Path.Combine(inbox, id + ".done")))
            return;
        var temporary = Path.Combine(inbox, id + ".tmp");
        using (var file = File.Create(temporary))
        {
            file.Write(body, 0, body.Length);
            file.Flush(true);
        }
        File.Move(temporary, pending);
    }
}
```

---
title: 写入：幂等、预演与开关
summary: 写路由共用的幂等键、预演、默认关闭的写入、只读账套与写入策略。
---

写入会修改 U8 的业务数据，须先在测试账套上验证。一次写入依次经过以下校验：账套白名单、只读账套、令牌写权限、写入策略、默认关闭的写入开关、U8 自身的权限与校验。

- 标「写」的路由都可以带[幂等键](#idempotency)和[预演](#dry-run)。
- 预演和幂等键不能同时用。
- `sale-orders/verify`、`dispatches/verify` 两条专用审核路由不支持预演，请改用 `vouchers/verify`。
- 销售单据写入成功后，响应可能带[写后提醒](#parity-warnings) `parity_warnings`。

## 幂等键 {#idempotency}

写路由可以带幂等键：网络中断、超时之后用同一个键重发，U8 里只执行一次。

- 全部写路由都支持，含专用审核路由 `sale-orders/verify`、`dispatches/verify`。
- 读路由带幂等键是 400「该接口不支持 Idempotency-Key」。
- 预演（`dry_run: true`）和 `arap/writeoff/auto` 的计划模式不能带幂等键，400「预演不能带 Idempotency-Key」（API 和桥都查）。预演不读写幂等记录。

| 层 | 写法 |
| --- | --- |
| API | 请求头 `Idempotency-Key`，仅可出现一次。API 将其转为桥请求体的 `idempotency_key`，并附加 `caller` = `<信任项名>:<客户端>`（令牌有 `sub` 且与客户端不同时追加 `:<sub>`；超过 200 字符或含控制字符时替换为 `sha256:<摘要>`） |
| 桥 | 请求体字段 `idempotency_key`，可选 `caller`（1 到 200 个字符，不含控制字符），都在签名的请求体里。API 在写路由上另带 `caller_trust`（信任项 `name`，只给只读例外的 `callers` 项用），它不参与幂等的摘要和存储键 |
| 客户端 | `client.keyed(键)` 返回带键的副本；`create_voucher`、`generate_voucher`、`gl_create`、`arc_create` 另有 `idempotency_key` 参数；命令行全部写命令都有 `--idempotency-key`（见 [Python 客户端](../client.md)） |

键是 1 到 128 个可见 ASCII 字符（`!` 到 `~`，不含空格）。不带键时没有幂等记录。

**记录的定位**是 `caller` + 账套 + 路由 + 键：不同调用方、账套、路由用同一个键互不影响。直接调桥不带 `caller` 时一律记为 `direct`，这些调用方共用一个命名空间；多个直接调用方并存时各自带不同的 `caller`，或给键加前缀。

**内容摘要**：对请求体（含 `year`、`operator`）按键排序得到规范 JSON，取 SHA-256。

- 不参与比较的字段：`password_enc`、`date`、`idempotency_key`、`caller`。
- 口令每次加密的结果不同；`date` 只决定登录上下文（API 缺省填当天，过零点重发仍算同一请求）。
- 单据自己的日期在 `head` 里，参与比较。

同一个键再次到达时：

| 情况 | 桥的响应 |
| --- | --- |
| 内容摘要不同 | 409 `idempotency_mismatch`，不执行 |
| 第一次已成功 | 校验本次登录后原样返回第一次的 HTTP 状态和响应体，不再调用业务组件 |
| 第一次结果未知（500、504 `outcome_unknown`、除下一行以外的 503，或服务在执行中中断） | 同样校验登录后按原状态码和响应体返回（中断或记录缺少有效响应时 504），不再调用 U8。先用 `load`、`list`、`gl/vouchers/load`、`archives/get` 核对 |
| 第一次以 4xx 结束，或以「保证未执行」的 503 结束（见下） | 不占用键，记录删除；修正后可用同一个键重发，照常执行 |
| 第一次还在执行（同一进程） | 等第一次的结果，最多 75 秒：成功或结果未知则校验登录后同样返回；第一次没占用键则本次接着执行；仍在执行则 504 `outcome_unknown`。不会同时发起第二次 U8 调用 |

要点：

- 不占用键的结果：
  - 全部 4xx，如字段不合法、单据不存在、`state_mismatch`、`workflow_enabled`、`u8_rejected`、登录失败、无权限、`busy`。
  - 503 `busy_timeout`、`stopping`、`u8_license_full`、`u8_license_hold`、`ia_timeout`、`ledger_unavailable`、`compose_time_cap`。
  - 写入策略的 503 `write_policy_unavailable`、`write_frozen`、`write_window` 和 429 `write_quota`。
  - 组合写入明确返回 `rolled_back: true` 的失败，状态码是 504 时也一样。
- 4xx 不保留键，但不能据此认定 U8 没有写入：销售报价单审核回读不符、存货核算组件执行中报错等可能已有提交。先核对单据和 `detail.counts`，再决定是否重发。
- 其余 5xx（含 `com_unavailable`）按结果未知保存。
- **重放不绕过登录**：返回存下的响应之前，桥用本次的账套、年度、操作员、口令和登录日期确认能登录 U8（登录缓存命中即通过，否则在写线程池上做一次只登录的任务，同 `login-check`）。口令错误照常 422 `login_failed`。
- 非新建类写入重放时同样原样返回第一次的响应：例如审核成功后用同一个键重发，得到第一次的 200，而不是 409「已审核」。
- 桥直接返回的重放响应带头 `Idempotent-Replayed: true`；API 不转发这个头，响应体与第一次相同。第一次超过 75 秒仍在执行时先回 504，任务结束后桥记下真实结果，之后的重发拿到真实结果。
- 保存期从第一次请求算起：成功 24 小时，结果未知 72 小时；过期后同一个键视为新请求。自动重试的窗口要在 24 小时以内。
- 只读账套上的写请求连同重放一律 403 `account_read_only`。
- 幂等键不代替单据锁：不同的键新建同一类单据时照常按 `new:<类型>` 排队。
- 审计：`detail` 带「幂等键 <键>」；重放请求的 `outcome` 是 `idempotent_replay`；重放前的登录校验是一条 `action` 为 `idempotent_login` 的审计行。

收到 504 `outcome_unknown` 或连接中断后，用 [幂等记录查询](../ref/system/idempotency.md) 取第一次的结果，再决定是否重发。重试规则见 [错误码](errors.md#retry)。

## 预演 {#dry-run}

写路由的请求体可携带 `dry_run: true`：桥照常登录、检查、加锁，至写库步骤前中止，不写入并返回预期结果。省略或 `false` 为正常写入（API 仅在 `true` 时将该键转发至桥）。用于在正式写入前核对字段、编码和金额，尤其适用于 AI 代理。

### 模式 {#dry-run-modes}

| 模式 | 实现方式 | 覆盖程度 |
| --- | --- | --- |
| `rollback` | 桥在事务内实际调用 U8 业务组件或执行 SQL，在同一连接上读取事务内的新增或修改后单据，随后回滚 | 高：U8 的校验、编号、金额计算均已执行，返回的 `docs` 即为 U8 将保存的结果 |
| `validate` | U8 组件或本机 U8 应用服务自行提交、桥的事务无法控制（凭证保存、档案导入、生产制造与物料清单组件、审批服务等）。桥执行调用前的全部检查，停在调用之前 | 中：桥的检查已通过，但 U8 保存时的校验（必输项、结构完整性等）未执行，正式写入时仍可能被拒绝 |
| `plan` | 只出配对计划。仅 `arap/writeoff/auto` | 响应带 `mode: "plan"` |

### 各路由的模式 {#dry-run-routes}

| 路由 | `rollback` | `validate` |
| --- | --- | --- |
| `vouchers/create`、`update`、`delete`、`verify`、`close`、`lock`、`generate` | 除 `validate` 清单以外的全部单据类型和操作，包括：生产订单的关闭、打开；报检单（`qm_*_inspect`）的生单；期初结存单（`stock_opening`）的新增、修改、删除、审核、弃审；供应商退款、客户退款、无来源销售出库、采购手工结算、红冲蓝字发票、参照退货申请单生成退货单 | 见表后的「`validate` 清单」 |
| `gl/vouchers/*` | `void`、`unvoid`、`verify`、`unverify`、`sign`、`unsign`、`delete`（不调用 U8 应用服务，事务里按 SQL 写出预览后回滚）、`unpost`、`cash_flow` | `create`、`update`、`post`、`reverse`、`copy`、`compact` |
| `gl/transfer/pnl` | — | 全部：U8 组件生成完停在 U8 应用服务保存之前，分录在 `detail.transfer`（收入、费用各一张） |
| `gl/transfer/custom` | — | 全部：停在 U8 应用服务保存之前，分录在 `detail.transfer` |
| `gl/transfer/fx` | — | 全部：U8 组件算完停在 U8 应用服务保存之前，分录在 `detail.transfer` |
| `gl/options` | — | 全部 |
| `archives/create`、`update`、`delete` | 项目、项目分类（`project`、`project_category`）、客户和供应商银行账户（`customer_bank`、`vendor_bank`）、收付款协议（`pay_agreement`）、汇率（`exchange_rate`）、供应商联系人（`vendor_contact`）：新增、修改、删除。<br>固定资产卡片（`fa_card`）：新增、修改、删除。<br>设备台账（`equipment`）：新增。<br>币种、凭证类别（`currency`、`voucher_sign`）：修改、删除。<br>自定义项（`user_define`）：修改。<br>客户、供应商存货对照（`customer_inventory`、`vendor_inventory`）：修改、删除。 | 不在左列的组合，见下面的「档案的 `validate` 清单」 |
| `archives/customer_*` 专用路由（清单见下） | — | 全部（SQL，不走 EAI） |
| `vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix` | — | 全部（SQL，不走单据修改） |
| `vouchers/position_clear` | 全部（采购入库、其他入出库、产成品入库、材料出库、销售出库） | — |
| `vouchers/change` | 全部（发货单、销售订单、采购订单、蓝字到货单） | — |
| `archives/person_salesperson` | — | 全部：停在人员档案 EAI 修改之前，响应带 `archive`、`code`、`salesperson`、`changed` |
| `archives/person_operator` | 全部：真实写入并回读，提交前回滚 | — |
| `workflow/*` 写操作 | — | `submit`、`withdraw`、`approve`、`disagree`、`return`、`abandon`、`resubmit` |
| `arap/*` | `writeoff`、`writeoff/cancel`、`voucher/delete`、`transfer`、`merge`、`red_offset`、`process/cancel`、`bad_debt`、`exchange_gain`、`exchange_gain/cancel` | `voucher`、`process/voucher`：算完分录后停在 U8 应用服务保存之前，计划的凭证在 `detail` 里；`voucher/redo`：检查、重拼、前后对比后停在 U8 应用服务保存之前，响应同正式重做（见 [凭证重做](../ref/arap/voucher.md#voucher-redo)） |
| `notes/create`、`notes/delete`、`notes/process` | 全部 | — |
| `openings/post` | `post`、`unpost` | — |
| `openings/arap` | `create`、`delete`、`verify`、`unverify` | — |
| `periods/close` | `close`、`reopen`（含 `through`；预演不调用 U8 应用服务，总账也只在事务里改标志后回滚） | 涉及 U8 存货核算月结组件时（回滚后返回，不调用组件） |
| `ia/post`、`ia/period_end` | `post`、`unpost`；`run`、`cancel`（走事务脚本时） | 走 U8 存货核算组件时（只做预检） |
| `ia/voucher`、`ia/voucher/delete` | `ia/voucher/delete` | `ia/voucher`：拼好分录、取到外部业务号后停在 U8 应用服务保存之前，计划在 `detail.vouchers` |
| `ia/estimate_cost` | 全部：事务里实际写入、回读，提交前回滚 | — |
| `fa/changes/create` | — | 全部：核对卡片、期间和变动内容后停在 U8 组件之前，`detail.fa_change` 带卡片、变动类型、期间、日期、变动前版本（有工作量信息时另带 `work_total`、`work_unit`、`work_done`） |
| `arap/writeoff/auto` | — | —（`plan`） |

档案的 `validate` 清单：

- `archives/create`、`update`、`delete` 中走 EAI 的档案（含原因码 `reason`）。
- 币种、凭证类别的新增。
- 客户联系人（`customer_contact`）。

`archives/customer_*` 专用路由是指 `archives/` 下的 `customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`。

`vouchers/*` 的 `validate` 清单：

| 单据 | 操作 |
| --- | --- |
| 生产订单 `production_order` | 新增、修改、删除、审核、弃审、参照销售订单生单 |
| 物料清单 `bom` | 全部写操作 |
| 退货申请单 `sale_return_apply` | 新增、修改、删除、审核、弃审（关闭、打开为 `rollback`） |
| 报检单 `qm_incoming_inspect`、`qm_product_inspect` | 删除（含删除前的弃审）、弃审 |
| 其他报检单 `qm_other_inspect` | 新增、修改、审核、弃审、删除 |
| 检验单 `qm_incoming_check`、`qm_product_check` | 生单、修改、删除 |
| 其他检验单 `qm_other_check` | 生单、修改、审核、弃审、删除 |
| 不良品处理单 `qm_incoming_reject`、`qm_product_reject` | 生单、修改、审核、弃审、删除 |

- `intercompany/generate_buyer`（仅 API）缺省就是预演，模式同买方的 `vouchers/generate`。
- 权威的表在桥里，经 [`meta`](../ref/system/meta.md) 公开：单据看 `kinds[].dry_run`，其余看 `dry_run_routes`。
- 表里没有的组合在登录之前拒绝，400「该操作不支持预演」。
- `sale-orders/verify`、`dispatches/verify` 经 API 是 400「请求参数无效：dry_run」（`field` 为 `dry_run`），不到桥；直接调桥是 400「旧路由不支持预演，请用 vouchers/verify」。

### 响应 {#dry-run-response}

预演成功是 HTTP 200，桥和 API 的形状相同：

```json
{
  "ok": true,
  "dry_run": true,
  "mode": "rollback",
  "route": "vouchers/create",
  "type": "sale_order",
  "action": "create",
  "docs": [
    {"type": "sale_order", "id": 1000004, "code": "0000000004", "state": "exists",
     "head": {"ccuscode": "C900001", "ddate": "2026-09-29", "cstcode": "01"},
     "lines": [{"autoid": 9000000101, "cinvcode": "I0001", "iquantity": 5.0, "itaxunitprice": 11.3, "isum": 56.5}],
     "lines_total": 1}
  ],
  "warnings": ["number_may_skip", "locks_held"],
  "message": "预演完成，已回滚，未写入"
}
```

| 字段 | 说明 |
| --- | --- |
| `dry_run`、`mode` | 恒为 `true`；`rollback` 或 `validate` |
| `route`、`type`、`action` | 预演的路由（不带前缀）、单据类型、操作 |
| `docs` | 受影响单据在事务里的样子，最多 10 张：先是请求的 `type` / `id` 那张（生单时是**来源单据**），之后是新单据和其他受影响单据。见下 |
| `detail` | 各路由的补充和提醒，见[下表](#dry-run-detail)；没有内容时不出现 |
| `warnings` | 字符串数组，取值见下 |
| `parity_warnings` | 对象数组，见[写后提醒](#parity-warnings) |
| `message` | 中文说明，程序不要按文字判断，取值见下 |

`warnings` 的取值：

- `number_may_skip`：`rollback` 的新增、生单。U8 在预演中取过的单号可能不退回，正式写入时号码可能跳一个。
- `validate_only`：`validate` 模式，U8 保存时的校验未执行。
- `locks_held`：`rollback` 总有，预演期间持有与正式写入相同的锁。

`message` 的取值：

| 情况 | `message` |
| --- | --- |
| `rollback` | 「预演完成，已回滚，未写入」 |
| 停在组件之前的 `validate` | 「预演完成：仅执行提交前校验，未调用 U8 组件，未写入」 |
| 在桥事务里算完再停的 `validate`（如 `arap/voucher`） | 「预演完成（校验模式），已回滚，未写入」 |
| 没有改动 | 「预演完成：没有需要写入的改动」 |

`docs` 的每一项：

- `state` 为 `exists`（新建、修改、审核后的状态）、`deleted`（事务内已删除，不含 `head`、`lines`）或 `no_permission`（操作员无权读取该单据，仅含 `type`、`id`、`state`）。
- `head`、`lines` 是表头表、表体表的整行（`SELECT *`）：
  - 列名小写，去掉空值和二进制列（`ufts` 等）。
  - 数字是 JSON 数字；日期时间为 0 点时写成 `yyyy-MM-dd`，否则 `yyyy-MM-ddTHH:mm:ss`；字符串去掉右侧空格。
  - 写法与 `vouchers/load`（U8 行集、值为字符串）不同。
- 每张的行数上限随桥 `maxLines` 配置（缺省 500），`lines_total` 是实际行数。全部映像超过约 4 MiB 时去掉各单的 `lines`（保留 `lines_total`），`detail.truncated` 为 `true`。
- 每份映像按同类型 `vouchers/load` 的读取规则处理（账套主管不受限）：
  - 操作员没有该单据类型的读取功能权限，或单据不在其数据权限内：只给 `type`、`id` 和 `state: "no_permission"`。
  - 参照生单的来源单据、修改时新增行参照的来源单据若存在无权读取的单据，新单据或本单的映像亦仅返回 `type`、`id` 和 `state: "no_permission"`；正式写入不因此拒绝。采购入库单修改时新增行参照的来源单据无权读取时，批号和生产、失效日期核对的报错不带来源行的存货编码和批号，改写为「来源行的存货」，状态码、`code`、`field` 不变。
  - 能读的按字段权限遮蔽：被遮的字段为 `null`，映像上另有 `masked_fields`。

`docs` 与模式的关系：

- `validate` 模式不产生新单据：新增的 `docs` 是空数组；生单的 `docs` 可能带来源单据、对已有单据的操作可能带该单据，都是当前已提交的样子（`state: "exists"`）。
- `rollback` 模式下没有需要写入的改动（如锁定一张已由本人锁定的销售订单）：`detail.no_change` 为 `true`，`docs` 是单据当前的样子。

预演中途失败是正常的错误响应，与正式写入时相同（例如 409 `u8_rejected` 带 U8 原文、400 带 `field`），事务照常回滚。

### detail 的键 {#dry-run-detail}

| 键 | 出现在 | 含义 |
| --- | --- | --- |
| `stopped_before` | `validate`（在调用前直接停止的路由） | 停在了哪个组件或服务调用之前，如凭证保存、总账记账、生产制造与物料清单组件、质量检验或审批服务的入口（具体名称与不带该键的预演见页末「U8 实现」） |
| `gl` | 总账作废、审核、签字、删除等；`arap/voucher/delete` | 操作后（事务里）的凭证：`op`、`iyear`、`iperiod`、`csign`、`ino_id`、`lines`、`state` |
| `voucher` | 总账 `create` / `update` / `copy`；`arap/voucher` | 将要保存的凭证：`op`、`iyear`、`iperiod`、`csign`、`ino_id`（修改时）、`date`、`maker`、`attachments`、`lines`、`lines_total` |
| `post` | 总账 `post` | `iyear`、`iperiod`、`poster`、`vouchers`（`[{csign, ino_id}]`）、`first_posting_checks: "not_run"`（年度首张凭证的期初对账只有正式写入才执行） |
| `transfer` | `gl/transfer/*` | 将要生成的结转分录 |
| `archive` | 档案写入 | `archive`、`code`、`op`；`rollback` 另有 `after`（事务里写后的记录）或删除时的 `deleted: true` |
| `writeoff`、`writeoff_cancel` | `arap/writeoff`、`arap/writeoff/cancel` | 与正式写入成功的响应同形（去掉 `ok`） |
| `opening` | `openings/post` | 与正式写入成功的响应同形（去掉 `ok`）：`module`、`action`、`posted`（操作后的状态）、`opening_year`、`start_date`；存货核算另有 `counts` |
| `periods` | `periods/close` | 会结账（取消结账）的期间 `[{module, fiscal_year, period}]`，按执行顺序；`through` 时可能是空数组；库存那几项带 `stock_rows` |
| `stock_rows` | `periods/close`（单个库存） | 库存快照会写入（取消结账：会删掉）的行数 `{account, accounts, v, vs, check}` |
| `counts` | `ia/post`、`ia/period_end` | 存货核算脚本在事务里算出的诊断计数，同正式写入成功的 `counts` |
| `vouchers`、`skipped` | `ia/voucher` | 将要生成的凭证（同正式写入响应的 `vouchers`，没有 `no`、`num`；分录带 `bill_type`、`bill_code`）和按月份选时跳过的单据；另有 `sign`、`voucher_date` |
| `ia_counts` | `periods/close`（存货核算有数据的月份） | 存货核算月末结账（取消结账）脚本的诊断计数 |
| `workflow` | 审批流写操作 | `action`、`code`（单号）、`state_before`（调用前的审批状态） |
| `input` | 生产订单、物料清单、检验单、不良品处理单生单的 `validate` | 桥规范化后的输入。不良品处理单的 `head`、`lines` 由检验单带出：操作员不能读取该检验单时没有这两项，能读取时按检验单的字段权限遮蔽 |
| `unverify_first` | 质量单据删除 | `true`：已审核的报检单，正式写入时先弃审再删（两步都由 U8 提交） |
| `no_change` | 任意 | 没有需要写入的改动 |
| `truncated` | 任意 | 映像太大，去掉了 `lines` |
| `new_id_unknown` | 库存单据新增 | 新单据的主键没取到，`docs` 里没有这张新单 |
| `generated_unknown` | 库存单据审核 | 连带生成的单据没读出来，不在 `docs` 里 |
| `preview_error` | 档案写入 | 事务里写后的档案记录没读出来，`archive` 里没有 `after` |
| `docs_unavailable` | `validate`、`no_change` | 已有单据的当前映像读不出来，`docs` 为空 |

最后几项提醒键（`truncated` 起）出现时预演仍然成功（没有写入），只是 `docs` 不完整，应一并告知确认的人。

### 规则 {#dry-run-rules}

- **不提交。** `rollback` 模式在提交点检查本连接上的事务还在；U8 组件已自行提交时返回 504 `outcome_unknown`「预演时 U8 组件已自行提交，写入可能已生效，请核对」，审计记 `dry_run_self_commit`。
- 处理函数开了事务却既没走到提交点、也没停在组件之前就返回时，504 `outcome_unknown`「预演未到达提交点，无法确认未写入，请核对」，审计记 `dry_run_no_commit`。两者都按正式写入的 504 先核对。
- **主映像读不出。** 提交点读 `docs` 失败时回滚，返回 500 `internal`（经 API 是 502「内部错误」），审计记 `dry_run_preview_failed`。没有写入，可以重发。
- 附加信息读不出不算失败（见 `generated_unknown`、`preview_error`）。
- **锁、写闸门、登录与正式写入相同。**
  - 预演按单据加锁、进全局写闸门（`serializeWrites`），同样可能 429 `busy` / 503 `busy_timeout`；预演期间别的写入要等它。
  - 用调用方的操作员登录 U8、占许可点数，功能权限、数据权限照常检查。
- **写入分级同样适用。**
  - [默认关闭的写入](#enable-writes)的预演同样要求开关打开（否则 403 `feature_disabled`）且账套在 `testAccounts` 里（否则 403 `test_account_only`）。
  - 只读账套上的预演同样 403 `account_read_only`。
- **不能带幂等键。**
- **审计。**
  - 桥的审计行 `outcome` 为 `dry_run`（失败时是错误码），另有 `dry_run` 字段（`rollback` / `validate`）。
  - API 的审计行有布尔字段 `dry_run`（预演为 `true`，含失败的预演）；`action`、`status` 与正式写入相同。
- **不产生事件。** 事件服务只看已提交的数据。
- 读路由收到 `dry_run` 是 400（未知字段）。

预演与正式写入分属两个事务，其间单据可能被他人修改，以正式写入的响应为准；`validate` 模式只说明桥的检查通过了。

## 默认关闭的写入 {#enable-writes}

接口页上标「默认关闭」的写入，没有可调用的 U8 组件，或改的是跨模块的期初、结账状态。桥执行的是与 U8 界面相同的 SQL，所以叫复现写入（replicated writes）。

桥在登录 U8 之前（含预演）依次检查：

1. 桥配置 `enableReplicatedWrites` 为 `true`（缺省 `false`），否则 403 `feature_disabled`，`message` 为「第二级写入未开启：」加该路由的原文。
2. 账套在桥配置的 `testAccounts` 里，否则 403 `test_account_only`。

只读账套的例外以 `open` 逐个写明了请求的操作时除外，见[只读账套](#read-only)。

要点：

- 这两项只在桥上配置，API 不另设开关。配置方法见 [配置参考](../configuration.md)。
- [健康检查](../ref/system/health.md) 的 `replicated_writes` 显示开关状态。
- 只用于测试账套；正式账套请在 U8 客户端操作，风险见 [已知限制](../limitations.md)。
- 与写入策略是「与」的关系：策略放行全部也不能打开这类写入。
- 例外：`arap/voucher/delete` 要读出凭证才知道它是否属于这一类，在登录之后、事务里任何写入之前检查，见 [已知限制](../limitations.md)。

属于这一类的写入：

| 范围 | 路由 |
| --- | --- |
| 整条路由 | 见下面的「整条路由」清单 |
| 部分操作 | 见下面的「部分操作」清单 |

整条路由：

- 期初与结账：`openings/post`、`openings/arap`、`periods/close`。
- 存货核算：`ia/post`、`ia/period_end`、`ia/voucher`、`ia/voucher/delete`、`ia/estimate_cost`。
- 应收应付：`arap/exchange_gain`、`arap/exchange_gain/cancel`、`arap/bad_debt`。
- 总账：`gl/vouchers/unpost`、`gl/vouchers/compact`、`gl/transfer/pnl`、`gl/transfer/custom`、`gl/transfer/fx`、`gl/options`。

部分操作：

- 应付票据：`notes/create`、`notes/delete`（生成付款单）、`notes/process`（结算、退回）。
- `arap/process/cancel`：取消坏账、应付票据处理。
- `arap/process/voucher`：给汇兑损益、坏账、应付票据处理制单。核销 `9P` 经 U8 制单引擎，属常规写入，不在此列。
- `arap/voucher`：现结发票（`XJ`）制单。
- `arap/voucher/delete`：删汇兑损益、坏账、应付票据处理和现结发票（`XJ`）生成的凭证。
- `stock_opening`（库存期初结存单）的新增、修改、审核、删除。

采购手工结算是常规写入，不在此列。

## 只读账套 {#read-only}

只需读取的账套在桥和 API 两侧都列为只读：桥 `readOnlyAccounts`，API `U8CO_READONLY_ACCOUNTS`。

- 名单中账套的全部写路由（含预演和带幂等键的重发）403 `account_read_only`；读路由不受限。
- 检查在登录 U8 之前，独立于写入策略和默认关闭的写入开关：策略放行全部、账套在 `testAccounts` 里，都不能解除只读。
- 只读账套上需要查询以前的结果时，用读路由 `idempotency/get`。

**只读例外**逐个放行写入，账套仍留在只读名单里。

- 匹配条件：账套、调用身份和操作编号。调用身份是操作员（`operators`），或已验签令牌的信任项 `name`（`callers`）。
- API 使用 `U8CO_READONLY_EXCEPTIONS`，桥使用 `readOnlyExceptions`，双方配置须一致：

```json
[{"accounts": ["801"], "callers": ["app-a"], "open": ["vouchers/create:sale_order", "vouchers/generate:dispatch<-sale_order"]}]
```

- 操作编号是 `<路由>[#<action>][:<类型>][<-<来源>]`。
  - 能开放的只有两类：由 U8 组件完成且有真实回归用例的操作，以及操作目录标为 `kept` 的操作。写了别的编号，桥和 API 都起不来并说明原因。
  - 编号写法、`type` / `op` / `voucher` / `archives` 写法和配置校验见[配置参考](../configuration.md)「只读例外」。
- 一个请求执行的全部操作都要放行，否则整笔 403 `account_read_only`。包括：
  - 连带的写入（如销售出库单修改带 `dispatch`、`reverify`，取消制单带 `with_arap_unverify`）。
  - 合并制单的每种单据类型。
  - 组合写入的每一步。
- 制单带 `with_arap_verify: true` 只在预演时放行，并另需该类型的 `vouchers/verify#arap_verify`。
- 审核与弃审、关闭与打开、不同的生单来源、新增与删除是不同的操作，互不连带。
- 编号不分字段：放行 `vouchers/update:<类型>` 就放行该类型允许的全部修改。
- 默认关闭的写入里能写进 `open` 的，由 `open` 写明后在该账套上放行，不要求开关和测试账套名单；`type` / `op` 写法不会打开它们。
- 只读例外放行的写入，之后仍要过写入策略和 U8 权限。

## 写入策略 {#policy}

配置了写入策略（API `U8CO_WRITE_POLICY_FILE`，桥 `writePolicyFile`）时，写路由在登录 U8 之前还要过策略。

- 按账套、单据类型、操作放行。
- 另有冻结、时段、操作员、行数和金额上限，以及桥上的写入限额和许可点数保护。
- 配置和判定顺序见 [配置参考](../configuration.md)。

| HTTP | code | 含义 |
| --- | --- | --- |
| 503 | `write_policy_unavailable` | 没有可用的策略（失效即拒写） |
| 503 | `write_frozen` | 写入已冻结，消息带原因 |
| 503 | `write_window` | 不在可写时段 |
| 403 | `write_not_allowed` | 策略没有放行这个账套的这类写入，`detail` 带 `type`、`op` |
| 403 | `operator_not_allowed` | 策略不允许这个操作员在此账套写入 |
| 400 | `write_limit` | 行数（`field=lines`）或金额超过上限，`detail` 带 `max`、`actual` |
| 429 | `write_quota` | 账套写入限额已满（仅桥），`detail.retry_after_seconds` 是建议等待秒数 |
| 503 | `u8_license_hold` | 本进程的 U8 登录已达上限（仅桥） |
| 409 | `cross_month` | 策略的跨月检查（`sameMonth`）：登录日期与单据日期不在同一个月，`detail` 带 `type`、`op`、`doc_date`、`login_date`（判定位置见下） |

这些写入都没有执行，重试规则见 [错误码](errors.md#retry)。[健康检查](../ref/system/health.md) 的 `write_policy` 显示策略状态。

`cross_month` 的判定：

- 桥在登录之后、执行之前判定。
- API 只按请求体 `head` 的日期提前拒绝（不带幂等键时）；`head` 日期不是 `yyyy-MM-dd` 时 400。

## 写后提醒 parity_warnings {#parity-warnings}

销售订单（`sale_order`）、发货单（`dispatch`）、退货单（`sale_return`）、销售发票（`sale_invoice`）保存时，桥核对单据内容。`parity_warnings` 是响应里的提醒列表：**带它的响应是成功响应，单据已经保存**（预演则照常没有写入）。

| 来源 | 出现条件 | `rule` |
| --- | --- | --- |
| [写后一致性校验](vouchers.md#parity) | 桥配置 `parity` 中该账套为 `warn` 模式，且有规则不符 | `P01`–`P05`、`P07` |
| 单据画像 | 桥配置了该账套的 `parityProfile`，发货单或销售发票与画像不符 | `profile_copy`、`profile_own`、`profile_new_column`；画像检查本身出错时为 `profile_error` |

- 每项是 `{rule, column, row, expected, actual}`，`row` 为 `"head"` 或明细行主键。
- 没有提醒时不返回该键。它是对象数组，与字符串数组 `warnings` 分开。
- 预演带一致性校验的提醒，不做画像检查。
- 修改类请求只校验 `P01`，不做画像检查。
- 组合写入的提醒在对应步骤的 `result` 里。
- 默认的 `enforce` 模式不给提醒：规则不符时整笔回滚，返回 409 [`parity_violation`](errors.md)。

收到后：

- 不要重发写请求。
- 按 `expected`、`actual` 核对单据和来源单据；需要更正时在 U8 客户端处理或另行修改单据。
- `profile_error` 仅表明画像检查未完成。

配置见[配置参考](../configuration.md)的「写后一致性校验」「单据画像」。

## 组合写入（原子事务） {#compose}

```op
POST transactions
```

桥路由 `POST /u8co/v1/transactions`（API 对应 `POST /v1/co/transactions`）允许将多步已登记的写路由置于同一数据库事务中顺序执行：全部成功则一次提交，任一步失败则整笔回滚。各写路由仍可单独调用。

### 请求与步骤引用 {#compose-request}

公共信封字段只在顶层提供一次：`acc`、`year`、`operator`、`date`、可选的 `dry_run`、`idempotency_key`、`caller`（桥侧另含由 API 加密注入的 `password_enc`）。

步骤数组 `steps` 至少 1 步，不超过 `composeMaxSteps`（缺省 10，上限 20）：

```json
{
  "acc": "801",
  "year": "2026",
  "operator": "op001",
  "date": "2026-12-14",
  "dry_run": false,
  "steps": [
    { "path": "vouchers/create", "as": "so", "body": { "type": "sale_order", "head": {}, "lines": [] } },
    { "path": "vouchers/verify", "body": { "type": "sale_order", "action": "verify", "id": { "$ref": "so.id" } } }
  ]
}
```

- `path`：写路由短路径（不带 `/u8co/v1/` 或 `/v1/co/` 前缀），不能为 `transactions`（禁止嵌套）。测试账套探针步骤 `compose/probe` 与 `compose/fail` 仅在桥侧可用，API 不对外开放。
- `body`：该步骤自身的请求体，不可包含信封字段（`acc`、`year`、`operator`、`date`、`password`、`password_enc`、`idempotency_key`、`caller`、`caller_trust`）或 `dry_run`，否则返回 400。
- `as`：可选步骤名，匹配 `[a-z][a-z0-9_]{0,31}` 且在同一请求内唯一。
- **引用 `{"$ref": "<as>.<path>"}`**：执行该步之前，从前面名为 `<as>` 的步骤响应体中取值替换（与该步单独调用时的响应相同）。
  - 路径用点分字段、数组下标 `[n]` 和元素选择器 `[field=value]`，例如 `disp.lines[source_line_id=101].line_id`。
  - 选择器选中数组中第一个标量字段 `field` 等于 `value` 的元素；`value` 是双引号字符串或纯数字。
  - 前向引用、未知步骤名、字段缺失、下标越界、选择器无匹配、目标不是标量（`null`、对象、数组）：400 `compose_ref` 并回滚。
  - 分类字段禁止 `$ref`（解析期 400）：
    - `type`、`action`、`flag`、`kind`、`source_type`、`archive`、`module`、`side`、`op`。
    - `with_arap_unverify`、`with_arap_verify`、`reverify`、`unverify`、`receipt.type`、`ids[].type`。
    - 顶层 `lines` / `dispatch` / `allow_over_dispatch`。

### 响应与错误 {#compose-response}

- **成功（HTTP 200）**：`{"ok": true, "steps": [{"path": "...", "as": "...", "result": { ...单路由原样响应... }}, ...]}`。
  - 仅当 `dry_run: true` 时附加 `"dry_run": "rollback"` 和 `warnings`（`locks_held`；有新增、生单步骤占用了单号时另有 `number_may_skip`）。
- **失败**：保留失败步骤（或组合校验）的 HTTP 状态码、`code` 和 `message`，附加 `step`（0 起下标）和 `path`。
  - 确认已回滚时带 `"rolled_back": true`：没有写入，幂等键与配额已释放。**它优先于错误码**，步骤自身报 504 `outcome_unknown` 时也一样。
  - 事务已断开、嵌套层级异常或回滚失败：504 `outcome_unknown`，不带 `rolled_back`。
  - 预演失败前可能已占用单号时带 `"warnings": ["number_may_skip"]`（已完成或失败的步骤是新增、生单；应收单预览单号核对过没有占号时不带）。

| HTTP | code | 含义 |
| --- | --- | --- |
| 400 | `bad_request` | 请求或步骤结构非法、超步数上限、步数超过账套/API 每分钟限额、步骤体含信封/预演字段、嵌套 `transactions` 或传入不支持的 `fields`/`compact` 查询参数 |
| 400 | `not_composable` | 步骤未登记、属于排除项、属长时操作、库存单据同组合先写后改、同组合重复独立编号新增同类库存单据，或预演模式不支持组合回滚，消息给出具体原因 |
| 400 | `compose_ref` | `$ref` 语法错误、前向/未知引用、路径缺失、下标越界、选择器无匹配、目标非标量或出现在分类字段 |
| 409 | `compose_lock` | 带引用的步骤在运行期访问了既未预先锁定又非本组合前面步骤新建的已有单据（已回滚） |
| 409 | `compose_self_block` | 当前步骤耗时、组合自身 SQL 会话空闲与同机同进程会话被本事务阻塞均超过 `composeSelfBlockMs`，看门狗已中止该连接或组合自身会话并整笔回滚，需拆成单独调用 |
| 503 | `compose_time_cap` | 步骤间总耗时达到 `composeMaxMs`（缺省 20000 毫秒，上限 30000），已回滚，不占用幂等键 |
| 504 | `outcome_unknown` | 事务开启后某步执行完或提交前 `@@TRANCOUNT` 不为 1（归零或 ≥ 2）、`transaction_id` 变化、触及自提交或回滚失败，不继续后续步骤，幂等台账记 `claimed`（`indeterminate`） |

### 闸门、登记表、预演与幂等 {#compose-gates}

- **闸门**：每一步各自通过只读账套 / 只读例外、写入策略、跨月检查（`sameMonth`）、功能与数据权限和单据校验，任一步被拒即整笔拒绝或回滚。无引用步骤的写入策略在任务开始时统一复核一次，运行中（不超过 30 秒）新开启的冻结不中断已开始的组合。
- **单据锁与配额**：
  - 入队时一次取得全部步骤的单据锁和全局写闸门；带引用的步骤运行时只能用已持有或本组合新建的单据，否则 409 `compose_lock`。
  - 写入限额和 API 频率限制按步骤数计；步骤数超过账套限额或 API 每分钟上限时返回 400。
- **可组合的路由**：清单见 `meta` 的 `features.compose`（`{max_steps, max_ms, self_block_ms, routes}`）。只支持能在桥的单个事务内完成的路由和类型，下列返回 400 `not_composable`：
  - 超过 200 行的单据步骤（多来源按各来源行数合计，按行关闭按 `line_ids` 个数），即使 `maxLines` 更大；
  - U8 自行提交的组件（EAI、生产制造与物料清单组件、质量组件、审批流、总账应用服务等）；总账凭证状态操作仅在 `glStateViaService=false` 时可组合；
  - 多段事务：制单（预演除外）、凭证重做、月末结账；
  - 长时操作 `ia/post`、`ia/period_end`，`openings/post` 的 `module=ia`；
  - `gl/vouchers/cash_flow`、专用审核路由、`arap/writeoff/auto`。
- **库存单据**：
  - 不支持在同一组合里对前面步骤新建或写过的库存单据再执行 `vouchers/update`（含销售出库复合修改），也不支持多次自动编号新增同一种库存单据；参照生成销售出库单不受后一条限制，一个组合里可以有几步。组合失败时单据全部回滚，已取的单号不退，会留断号。
  - 销售出库生单（蓝字、红字，整单或带 `lines`）可以组合，「生单 → 审核」可行；日期、备注、仓库、批号、货位在生单时一并给出。
  - `meta` 里该项的 `with_lines: true` 表示按行也可组合；`when: sale_out_no_lines` 只是声明，不影响校验。
- **删除后按旧单号重新生成**：销售出库单的弃审 → `delete` → `generate` → `verify` 可以放在同一组合。
  - 旧单号写在生成步骤的 `head.ccode`，日期、备注、自定义项也在这一步给出；要同时写进表头扩展自定义项时用 `code_to_head`。
  - 见[指定单号](../ref/stock/sale-out.md#generate-code)。
- **自阻塞**：步骤里 U8 组件另开的连接读取本组合已加锁的行时，会被本事务阻塞。
  - 阻塞超过 `composeSelfBlockMs`（缺省 3000 毫秒）时桥中止并整笔回滚，返回 409 `compose_self_block`，改为单独调用。
  - 该值是自阻塞检测阈值：组合连接正在执行 SQL，或没有本机本桥进程的会话被本组合阻塞时，看门狗不中止。
- **预演**：`dry_run` 只写在顶层，不能带幂等键。
  - 每一步须是 `rollback` 模式，或是 `vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix`、`arap/voucher`。
  - `arap/voucher` 在组合里只能预演，计划凭证在 `detail.voucher`，见[预览未落库单据的凭证](../ref/arap/voucher.md#preview-compose)。
  - 全部步骤执行完后统一回滚，响应带 `"dry_run": "rollback"`。
- **幂等**：幂等键只在组合顶层记一次；503 `compose_time_cap`、409 `compose_self_block` 和确认已回滚的 504 不占用键。提交时台账不可用或键已封存则整笔回滚，返回台账的 503 / 409。
- **运维要求**：
  - 桥的 SQL 登录需要 `VIEW SERVER STATE`（读事务标识和会话视图）和 `ALTER ANY CONNECTION`（看门狗中止会话）。
  - 看门狗无法启动或缺权限时停用，审计事件 `compose_self_block_unavailable`，组合照常执行。

## 预演检查清单 {#rehearsal-checklist}

在与目标环境同版本 U8、相同账套选项的测试账套上，按拟定配置完整预演。多账套并行写入时，在同等数量的测试账套上预演。

- [ ] 使用独立桥实例：`allowedAccounts` 仅含预演测试账套，`enableReplicatedWrites` 为 `false`，`testAccounts` 为空（第二级写入须返回 403）。
- [ ] `writePolicyFile` 指向策略草案：`unlisted: "deny"`；各账套 `allow` 仅列实际需要的写入（未确认账套写 `"allow": []`）。
- [ ] 策略草案的 `windows`、`denyDates`、`defaults`、`quotas`、`maxAmount` 按拟定值配置。
- [ ] API 的 `U8CO_WRITE_POLICY_FILE` 指向同一份策略，`U8CO_TIMEZONE` 与桥一致；`U8CO_ACCOUNTS` 仅含预演测试账套。
- [ ] `loginReuse`、`serializeWrites`、`license.maxConcurrentLogins`、`holdWritesWhen` 按拟定值配置；`--check-config` 无警告。
- [ ] 调用方业务流程以预演（`dry_run`）执行一遍，确认所需写入放行、未列出写入返回 403、第二级写入返回 403 `feature_disabled`。
- [ ] 冻结演练：配置 `freeze.accounts`，确认写入返回 503 `write_frozen`、读路由正常、在途写入完成；解冻后恢复。
- [ ] 无效文件演练：写入含未知键的策略文件，确认 `state` 变为 `invalid`、原策略继续生效、审计记录 `write_policy_invalid`；恢复后 `state` 回到 `ok`。
- [ ] 限额演练：调低 `writesPerMinute`，确认 429 带 `Retry-After`，等待后使用同一幂等键重发成功。
- [ ] 审计核对：写入行含 `caller`、`operator`、`acc`、`type`、`op`、`policy`、`outcome`；监控告警触发正常。
- [ ] 启用 `serializeWrites: "account"` 时，在多个测试账套上并行写入（含审批流终审），确认无阻塞、无孤儿任务残留。
- [ ] 预演完成后，测试账套策略恢复为测试配置或按需保留。

## 开放检查清单 {#rollout-checklist}

每次仅开放一个账套，稳定后再开放下一个。

- [ ] 预演检查清单全部通过，使用同一份策略草案。
- [ ] 该账套的 `allow` 已由业务负责人确认；首批仅放行最常用、易核对的写入，不使用 `"*"`。
- [ ] 调用方使用的 U8 操作员仅具备所需功能、数据与字段权限，不使用账套主管；必要时通过 `operators.allow` 限定操作员。
- [ ] 待开放账套不在任何桥的 `testAccounts` 中，该桥的 `enableReplicatedWrites` 为 `false`。
- [ ] 只读账套已列入 `readOnlyAccounts` 与 `U8CO_READONLY_ACCOUNTS`。
- [ ] 使用只读例外窄开放时，`U8CO_READONLY_EXCEPTIONS` 与桥 `readOnlyExceptions` 内容一致；撤回时移除配置并重启。
- [ ] 桥：`allowedAccounts` 加入该账套并重启，`writePolicyFile` 已配置且健康检查 `write_policy.state` 为 `ok`。
- [ ] API：`U8CO_ACCOUNTS`、令牌账套声明、信任项 `accounts`、分流桥配置（如有）加入该账套，策略文件同步。
- [ ] 先将该账套列入 `freeze.accounts`，确认读路由与健康检查正常，再于约定时间解冻。
- [ ] 明确冻结负责人与操作步骤（修改策略 `freeze`，无需重启）；月末结账、盘点等时段提前写入 `denyDates` 或 `freeze`。
- [ ] 监控与告警覆盖桥和 API。
- [ ] 开放后设置观察窗口，到期冻结写入并逐行核对审计：每条 `outcome_unknown` 均须有结论，排查 `write_not_allowed` 中是否存在漏放行项。
- [ ] 稳定运行后按需逐步扩大 `allow`，每次扩大前先在测试账套预演。

<details markdown="1"><summary>U8 实现</summary>

- 预演的权威模式表在桥的 `DryRunModes`。
- `rollback` 模式在提交点检查本连接上的事务还在（`@@TRANCOUNT` ≥ 1）。
- `detail.stopped_before` 的取值举例：
  - `U8FAGHttpPool voucher/SaveVoucher`（`gl/vouchers/create`、`update`、`copy`，`gl/transfer/*`，以及走 U8 制单引擎路径的 `arap/voucher`、`arap/process/voucher`）。
  - `GlPostTx.VouchPostAll`、`U8 BFMomProcess_HMOSaveWithDocNoPara`、`UFQMCo.VoucherOperate(add)`、`AuditServiceProxy`。
  - 经准备事务提交点回滚结束的 `validate` 预演（`gl/vouchers/reverse`、非引擎路径的 `arap/voucher` / `arap/process/voucher`、`ia/voucher`）以及返回专用正文的预演（如 `arap/voucher/redo`）不带 `stopped_before`。

- 组合事务：开启后建临时表使连接进入 SQL 事务并记录 `transaction_id`。每步提交点、每步结束和最终提交前核对 `@@TRANCOUNT` 为 1 且标识不变；不符时停止后续步骤、回滚残留事务，台账记 `claimed`，返回 504 `outcome_unknown`。
- 自阻塞看门狗：独立连接约每秒检测。当前步骤超过 `composeSelfBlockMs`、组合会话空闲超过该值、且本机本桥进程有会话被本组合阻塞超过该值时动作：进程内没有其他任务时中止被阻塞的会话，否则只中止组合自身的会话。
- 中止前桥再次核对组合会话的登录时间和空闲状态、目标会话所属主机和进程及两者的阻塞关系，条件不再成立时不中止。
- `meta` 的 `features.compose.routes` 中 `arap/voucher` 的 `when` 为 `dry_run`、`active` 为 `false`。`active` 表示能否正式写入，该步骤仍可用于组合预演。
- 可组合路由清单的唯一属主是 `ComposeRegistry`。
- 审计记一条 `op="compose"` 的桥审计行，附 `steps: [{path, type, op, status, ms}]`；超过 75 秒后工作线程最终结束时仍补记。

</details>

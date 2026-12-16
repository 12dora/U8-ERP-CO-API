---
title: 写入：幂等、预演与开关
summary: 写路由共用的幂等键、预演、默认关闭的写入、只读账套与写入策略。
---

写入会修改 U8 的业务数据，先在测试账套上验证。一次写入依次过这几道关：账套白名单、只读账套、令牌写权限、写入策略、默认关闭的写入开关、U8 自己的权限与校验。

- 标「写」的路由都可以带[幂等键](#idempotency)和[预演](#dry-run)。
- 预演和幂等键不能同时用。
- `sale-orders/verify`、`dispatches/verify` 两条专用审核路由不支持预演，请改用 `vouchers/verify`。

## 幂等键 {#idempotency}

写路由可以带幂等键：网络中断、超时之后用同一个键重发，U8 里只执行一次。

- 全部写路由都支持，含专用审核路由 `sale-orders/verify`、`dispatches/verify`。
- 读路由带幂等键是 400「该接口不支持 Idempotency-Key」。
- 预演（`dry_run: true`）和 `arap/writeoff/auto` 的计划模式不能带幂等键，400「预演不能带 Idempotency-Key」（API 和桥都查）。预演不读写幂等记录。

| 层 | 写法 |
| --- | --- |
| API | 请求头 `Idempotency-Key`，只能出现一次。API 把它转成桥请求体的 `idempotency_key`，并加上 `caller` = `<信任项名>:<客户端>`（令牌有 `sub` 且与客户端不同时再加 `:<sub>`；超过 200 字符或含控制字符时换成 `sha256:<摘要>`） |
| 桥 | 请求体字段 `idempotency_key`，可选 `caller`（1 到 200 个字符，不含控制字符），都在签名的请求体里。API 在写路由上另带 `caller_trust`（信任项 `name`，只给只读例外的 `callers` 项用），它不参与幂等的摘要和存储键 |
| 客户端 | `client.keyed(键)` 返回带键的副本；`create_voucher`、`generate_voucher`、`gl_create`、`arc_create` 另有 `idempotency_key` 参数；命令行全部写命令都有 `--idempotency-key`（见 [部署](../getting-started.md)） |

键是 1 到 128 个可见 ASCII 字符（`!` 到 `~`，不含空格）。不带键时没有幂等记录。

**记录的定位**是 `caller` + 账套 + 路由 + 键：不同调用方、账套、路由用同一个键互不影响。直接调桥不带 `caller` 时一律记为 `direct`，这些调用方共用一个命名空间；多个直接调用方并存时各自带不同的 `caller`，或给键加前缀。

**内容摘要**是除 `password_enc`、`date`、`idempotency_key`、`caller` 以外的整个请求体（含 `year`、`operator`）按键排序的规范 JSON 的 SHA-256。口令每次加密都不同，登录日期只决定登录上下文（API 缺省填当天，过零点重发也算同一请求），所以都不参与比较；单据自己的日期在 `head` 里，照常参与。

同一个键再次到达时：

| 情况 | 桥的响应 |
| --- | --- |
| 内容摘要不同 | 409 `idempotency_mismatch`，不执行 |
| 第一次已成功 | 校验本次登录后原样返回第一次的 HTTP 状态和响应体，不再调用业务组件 |
| 第一次结果未知（500、504 `outcome_unknown`、除下一行以外的 503，或服务在执行中中断） | 同样校验登录后原样返回，不再调用 U8。先用 `load`、`list`、`gl/vouchers/load`、`archives/get` 核对 |
| 第一次以 4xx 结束（字段不合法、单据不存在、`state_mismatch`、`workflow_enabled`、`u8_rejected`、登录失败、无权限、`busy` 等），或 503 `busy_timeout`、`stopping`、`u8_license_full`、`u8_license_hold`、`ia_timeout`，以及写入策略拒绝的码（503 `write_policy_unavailable`、`write_frozen`、`write_window`，429 `write_quota`） | 不占用键，记录删除；修正后可用同一个键重发，照常执行 |
| 第一次还在执行（同一进程） | 等第一次的结果，最多 75 秒：成功或结果未知则校验登录后同样返回；第一次没占用键则本次接着执行；仍在执行则 504 `outcome_unknown`。不会同时发起第二次 U8 调用 |

要点：

- 4xx 都发生在 U8 提交之前（提交之后的错误一律是 504 `outcome_unknown` 或 500），所以不保存。5xx 只有保证未执行的码（`busy`、`busy_timeout`、`stopping`、`u8_license_full`、`u8_license_hold`、`ia_timeout`、`write_policy_unavailable`、`write_frozen`、`write_window`）删除记录，其余 5xx（含 `com_unavailable`）按结果未知保存。
- **重放不绕过登录**：返回存下的响应之前，桥用本次的账套、年度、操作员、口令和登录日期确认能登录 U8（登录缓存命中即通过，否则在写线程池上做一次只登录的任务，同 `login-check`）。口令错误照常 422 `login_failed`。
- 非新建类写入重放时同样原样返回第一次的响应：例如审核成功后用同一个键重发，得到第一次的 200，而不是 409「已审核」。
- 桥直接返回的重放响应带头 `Idempotent-Replayed: true`；API 不转发这个头，响应体与第一次相同。第一次超过 75 秒仍在执行时先回 504，任务结束后桥记下真实结果，之后的重发拿到真实结果。
- 保存期从第一次请求算起：成功 24 小时，结果未知 72 小时；过期后同一个键视为新请求。自动重试的窗口要在 24 小时以内。
- 只读账套上的写请求连同重放一律 403 `account_read_only`。
- 幂等键不代替单据锁：不同的键新建同一类单据时照常按 `new:<类型>` 排队。
- 审计：`detail` 带「幂等键 <键>」；重放请求的 `outcome` 是 `idempotent_replay`；重放前的登录校验是一条 `action` 为 `idempotent_login` 的审计行。

收到 504 `outcome_unknown` 或连接中断后，用 [幂等记录查询](../ref/system/idempotency.md) 取第一次的结果，再决定是否重发。重试规则见 [错误码](errors.md#retry)。

## 预演 {#dry-run}

写路由的请求体可以带 `dry_run: true`：桥照常登录、检查、加锁，走到写库那一步为止，不写入，返回「如果真做会是什么结果」。不带或 `false` 是正常写入（API 只在 `true` 时才把这个键转给桥）。用于在真正写入前核对字段、编码和金额，尤其适合 AI 代理。

### 模式 {#dry-run-modes}

| 模式 | 做法 | 能说明什么 |
| --- | --- | --- |
| `rollback` | 桥在自己的事务里真的调用 U8 业务组件或执行 SQL，在同一连接上读出事务里的新单据（或改后的单据），然后回滚 | 高：U8 自己的校验、编号、金额计算都跑过了，返回的 `docs` 就是 U8 会存下的样子 |
| `validate` | U8 组件自己提交、桥的事务管不住（凭证导入、档案导入、U8 API 框架、审批服务等）。桥把调用组件之前的全部检查照做，停在调用之前 | 中：桥的检查都过了，但 U8 组件保存时自己的检查（必输项、结构完整性等）没有跑，真做时仍可能被拒绝 |
| `plan` | 只出配对计划。仅 `arap/writeoff/auto` | 响应带 `mode: "plan"` |

### 各路由的模式 {#dry-run-routes}

| 路由 | `rollback` | `validate` |
| --- | --- | --- |
| `vouchers/create`、`update`、`delete`、`verify`、`close`、`lock`、`generate` | 除 `validate` 清单以外的全部单据类型和操作，包括：生产订单的关闭、打开；报检单（`qm_*_inspect`）的生单；期初结存单（`stock_opening`）的删除、审核、弃审；供应商退款、客户退款、无来源销售出库、采购手工结算、红冲蓝字发票、参照退货申请单生成退货单 | 见表后的「`validate` 清单」 |
| `gl/vouchers/*` | `void`、`unvoid`、`verify`、`unverify`、`sign`、`unsign`、`delete`（不调用 U8 应用服务，事务里按 SQL 写出预览后回滚）、`unpost`、`cash_flow` | `create`、`update`、`post`、`reverse`、`copy`、`compact` |
| `gl/transfer/pnl` | — | 全部：U8 组件生成完停在 U8 应用服务保存之前，分录在 `detail.transfer`（收入、费用各一张） |
| `gl/transfer/custom` | — | 全部：停在凭证导入之前，分录在 `detail.transfer` |
| `gl/transfer/fx` | — | 全部：U8 组件算完停在 U8 应用服务保存之前，分录在 `detail.transfer` |
| `gl/options` | — | 全部 |
| `archives/create`、`update`、`delete` | 项目（`project`）、客户和供应商银行账户（`customer_bank`、`vendor_bank`）、收付款协议（`pay_agreement`）：新增、修改、删除。<br>币种、凭证类别、汇率、供应商联系人（`currency`、`voucher_sign`、`exchange_rate`、`vendor_contact`）：修改、删除。<br>客户存货对照、固定资产卡片、自定义项（`customer_inventory`、`fa_card`、`user_define`）：修改 | 其余走 EAI 的档案（含原因码 `reason`）。<br>币种、凭证类别、汇率、供应商联系人：新增。<br>客户联系人（`customer_contact`） |
| `archives/customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company` | — | 全部（SQL，不走 EAI） |
| `vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix` | — | 全部（SQL，不走单据修改） |
| `vouchers/position_clear` | 全部（采购入库、其他入出库、产成品入库、材料出库、销售出库） | — |
| `vouchers/change` | 全部（发货单、销售订单、采购订单） | — |
| `archives/person_salesperson` | — | 全部：停在人员档案 EAI 修改之前，响应带 `archive`、`code`、`salesperson`、`changed` |
| `archives/person_operator` | 全部：真实写入并回读，提交前回滚 | — |
| `workflow/*` 写操作 | — | `submit`、`withdraw`、`approve`、`disagree`、`return`、`abandon`、`resubmit` |
| `arap/*` | `writeoff`、`writeoff/cancel`、`voucher/delete`、`transfer`、`merge`、`red_offset`、`process/cancel`、`bad_debt`、`exchange_gain`、`exchange_gain/cancel` | `voucher`、`process/voucher`：桥算完分录、停在凭证导入之前，计划的凭证在 `detail` 里；`voucher/redo`：检查、重拼、前后对比后停在凭证导入之前，响应同正式重做（见 [凭证重做](../ref/arap/voucher.md#voucher-redo)） |
| `notes/create`、`notes/delete`、`notes/process` | 全部 | — |
| `openings/post` | `post`、`unpost` | — |
| `openings/arap` | `create`、`delete`、`verify`、`unverify` | — |
| `periods/close` | `close`、`reopen`（含 `through`；预演不调用 U8 应用服务，总账也只在事务里改标志后回滚） | — |
| `ia/post`、`ia/period_end` | `post`、`unpost`；`run`、`cancel` | — |
| `ia/voucher`、`ia/voucher/delete` | `ia/voucher/delete` | `ia/voucher`：拼好分录、取到外部业务号后停在凭证导入之前，计划在 `detail.vouchers` |
| `ia/estimate_cost` | 全部：事务里真写、回读，提交前回滚 | — |
| `fa/changes/create` | — | 全部：核对卡片、期间和变动内容后停在 U8 组件之前，`detail.fa_change` 带卡片、变动类型、期间、日期、变动前版本（有工作量信息时另带 `work_total`、`work_unit`、`work_done`） |
| `arap/writeoff/auto` | — | —（`plan`） |

`vouchers/*` 的 `validate` 清单：

| 单据 | 操作 |
| --- | --- |
| 期初结存单 `stock_opening` | 新增（EAI 导入） |
| 生产订单 `production_order` | 新增、修改、删除、审核、弃审、参照销售订单生单 |
| 物料清单 `bom` | 全部写操作 |
| 退货申请单 `sale_return_apply` | 新增、修改、删除、审核、弃审 |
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
  "message": "预演完成，已回滚，没有写入"
}
```

| 字段 | 说明 |
| --- | --- |
| `dry_run`、`mode` | 恒为 `true`；`rollback` 或 `validate` |
| `route`、`type`、`action` | 预演的路由（不带前缀）、单据类型、操作 |
| `docs` | 受影响单据在事务里的样子，最多 10 张：先是请求的 `type` / `id` 那张（生单时是**来源单据**），之后是新单据和其他受影响单据。见下 |
| `detail` | 各路由的补充和提醒，见[下表](#dry-run-detail)；没有内容时不出现 |
| `warnings` | `number_may_skip`：`rollback` 的新增、生单，U8 在预演中取过的单号可能不退回，真做时号码可能跳一个。`validate_only`：`validate` 模式，U8 保存时自己的检查没有跑。`locks_held`：`rollback` 总有，预演期间持有与真写相同的锁 |
| `message` | 中文说明，程序不要按文字判断。`rollback`「预演完成，已回滚，没有写入」；停在组件之前的 `validate`「预演完成：只做了提交前的校验，没有调用 U8 组件，没有写入」；在桥事务里算完再停的 `validate`（如 `arap/voucher`）「预演完成（校验模式），已回滚，没有写入」；没有改动「预演完成：没有需要写入的改动」 |

`docs` 的每一项：

- `state` 是 `exists`（新建、修改、审核后的样子）、`deleted`（事务里已删，没有 `head`、`lines`）或 `no_permission`（操作员读不了这张单据，只有 `type`、`id`、`state`）。
- `head`、`lines` 是表头表、表体表的整行（`SELECT *`），列名小写，去掉空值和二进制列（`ufts` 等）。数字是 JSON 数字，日期时间为 0 点时写成 `yyyy-MM-dd`、否则 `yyyy-MM-ddTHH:mm:ss`，字符串去掉右侧空格。这与 `vouchers/load`（U8 行集、值为字符串）的写法不同。
- 每张最多 200 行，`lines_total` 是实际行数。全部映像超过约 4 MiB 时去掉各单的 `lines`（保留 `lines_total`），`detail.truncated` 为 `true`。
- 每份映像先按同类型 `vouchers/load` 的读取规则处理：操作员没有该单据类型的读取功能权限、或该单据不在其数据权限内时，只给 `type`、`id` 和 `state: "no_permission"`；能读的按字段权限遮蔽（被遮的字段为 `null`，映像上另有 `masked_fields`）；账套主管不受限。

`validate` 模式不产生新单据，新增、生单的 `docs` 是空数组；对已有单据的操作 `docs` 可能带上它当前已提交的样子（`state: "exists"`）。`rollback` 模式下没有需要写入的改动（例如再锁定一张已由本人锁定的销售订单）时，`detail.no_change` 为 `true`，`docs` 是单据当前的样子。

预演中途失败是正常的错误响应，与真做时相同（例如 409 `u8_rejected` 带 U8 原文、400 带 `field`），事务照常回滚。

### detail 的键 {#dry-run-detail}

| 键 | 出现在 | 含义 |
| --- | --- | --- |
| `stopped_before` | `validate` | 停在了哪个组件调用之前，如凭证导入、总账记账、U8 API 框架、质量检验或审批服务的入口（具体名称见页末「U8 实现」） |
| `gl` | 总账作废、审核、签字、删除等；`arap/voucher/delete` | 操作后（事务里）的凭证：`op`、`iyear`、`iperiod`、`csign`、`ino_id`、`lines`、`state` |
| `voucher` | 总账 `create` / `update` / `copy`；`arap/voucher` | 将要保存的凭证：`op`、`iyear`、`iperiod`、`csign`、`ino_id`（修改时）、`date`、`maker`、`attachments`、`lines`、`lines_total` |
| `post` | 总账 `post` | `iyear`、`iperiod`、`poster`、`vouchers`（`[{csign, ino_id}]`）、`first_posting_checks: "not_run"`（年度首张凭证的期初对账只有真做才执行） |
| `transfer` | `gl/transfer/*` | 将要生成的结转分录 |
| `archive` | 档案写入 | `archive`、`code`、`op`；`rollback` 另有 `after`（事务里写后的记录）或删除时的 `deleted: true` |
| `writeoff`、`writeoff_cancel` | `arap/writeoff`、`arap/writeoff/cancel` | 与真做成功的响应同形（去掉 `ok`） |
| `opening` | `openings/post` | 与真做成功的响应同形（去掉 `ok`）：`module`、`action`、`posted`（操作后的状态）、`opening_year`、`start_date`；存货核算另有 `counts` |
| `periods` | `periods/close` | 会结账（取消结账）的期间 `[{module, fiscal_year, period}]`，按执行顺序；`through` 时可能是空数组；库存那几项带 `stock_rows` |
| `stock_rows` | `periods/close`（单个库存） | 库存快照会写入（取消结账：会删掉）的行数 `{account, accounts, v, vs, check}` |
| `counts` | `ia/post`、`ia/period_end` | 存货核算脚本在事务里算出的诊断计数，同真做成功的 `counts` |
| `vouchers`、`skipped` | `ia/voucher` | 将要生成的凭证（同真做响应的 `vouchers`，没有 `no`、`num`；分录带 `bill_type`、`bill_code`）和按月份选时跳过的单据；另有 `sign`、`voucher_date` |
| `ia_counts` | `periods/close`（存货核算有数据的月份） | 存货核算月末结账（取消结账）脚本的诊断计数 |
| `workflow` | 审批流写操作 | `action`、`code`（单号）、`state_before`（调用前的审批状态） |
| `input` | 生产订单、物料清单、检验单生单的 `validate` | 桥规范化后的输入 |
| `unverify_first` | 质量单据删除 | `true`：已审核的报检单，真做时先弃审再删（两步都由 U8 提交） |
| `no_change` | 任意 | 没有需要写入的改动 |
| `truncated` | 任意 | 映像太大，去掉了 `lines` |
| `new_id_unknown` | 库存单据新增 | 新单据的主键没取到，`docs` 里没有这张新单 |
| `generated_unknown` | 库存单据审核 | 连带生成的单据没读出来，不在 `docs` 里 |
| `preview_error` | 档案写入 | 事务里写后的档案记录没读出来，`archive` 里没有 `after` |
| `docs_unavailable` | `validate`、`no_change` | 已有单据的当前映像读不出来，`docs` 为空 |

最后几项提醒键（`truncated` 起）出现时预演仍然成功（没有写入），只是 `docs` 不完整，应一并告知确认的人。

### 规则 {#dry-run-rules}

- **从不提交。** `rollback` 模式在提交点检查本连接上的事务还在；U8 组件已自行提交时返回 504 `outcome_unknown`「预演时 U8 组件已自行提交，写入可能已生效，请核对」，审计记 `dry_run_self_commit`。
- 处理函数开了事务却既没走到提交点、也没停在组件之前就返回时，504 `outcome_unknown`「预演没有走到提交点，无法确认没有写入，请核对」，审计记 `dry_run_no_commit`。两者都按真写的 504 先核对。
- **主映像读不出。** 提交点读 `docs` 失败时回滚，返回 500 `internal`（经 API 是 502「内部错误」），审计记 `dry_run_preview_failed`；没有写入，可以重发。附加信息读不出不算失败（见 `generated_unknown`、`preview_error`）。
- **锁、写闸门、登录与真写相同。** 预演按单据加锁、进全局写闸门（`serializeWrites`），同样可能 429 `busy` / 503 `busy_timeout`，期间别的写入要等它；用调用方的操作员登录 U8、占许可点数，功能权限、数据权限照常检查。
- **写入分级同样适用。** [默认关闭的写入](#enable-writes)的预演同样要求开关打开（否则 403 `feature_disabled`）且账套在 `testAccounts` 里（否则 403 `test_account_only`）；只读账套上的预演同样 403 `account_read_only`。
- **不能带幂等键。**
- **审计。** 桥的审计行 `outcome` 为 `dry_run`（失败时是错误码），另有 `dry_run` 字段（`rollback` / `validate`）。API 的审计行有布尔字段 `dry_run`（预演，包括失败的预演，为 `true`）；`action`、`status` 与真写相同。
- **不产生事件。** 事件服务只看已提交的数据。
- 读路由收到 `dry_run` 是 400（未知字段）。

预演与真做之间单据可能被他人修改，预演通过不保证真做成功；`validate` 模式只说明桥的检查通过了。

## 默认关闭的写入 {#enable-writes}

接口页上标「默认关闭」的写入，没有可调用的 U8 组件，或改的是跨模块的期初、结账状态。桥执行的是与 U8 界面相同的 SQL（已在测试账套上与 U8 界面执行的 SQL 实测核对），所以叫复现写入（replicated writes）。

桥在登录 U8 之前（含预演）依次检查：

1. 桥配置 `enableReplicatedWrites` 为 `true`（缺省 `false`），否则 403 `feature_disabled`，`message` 为「第二级写入未开启：」加该路由的原文。
2. 账套在桥配置的 `testAccounts` 里，否则 403 `test_account_only`。

要点：

- 这两项只在桥上配置，API 不另设开关。配置方法见 [配置参考](../configuration.md)。
- [健康检查](../ref/system/health.md) 的 `replicated_writes` 显示开关状态。
- 只用于测试账套；正式账套请在 U8 客户端操作，风险见 [已知限制](../limitations.md)。
- 与写入策略是「与」的关系：策略放行全部也不能打开这类写入。
- 例外：`arap/voucher/delete` 要读出凭证才知道它是否属于这一类，在登录之后、事务里任何写入之前检查，见 [已知限制](../limitations.md)。

属于这一类的写入：

| 范围 | 路由 |
| --- | --- |
| 整条路由 | `openings/post`、`openings/arap`、`periods/close`、`ia/post`、`ia/period_end`、`ia/voucher`、`ia/voucher/delete`、`ia/estimate_cost`、`arap/exchange_gain`、`arap/exchange_gain/cancel`、`arap/bad_debt`、`gl/vouchers/unpost`、`gl/transfer/pnl`、`gl/transfer/custom`、`gl/transfer/fx`、`gl/vouchers/compact`、`gl/options` |
| 部分操作 | 应付票据：`notes/create`、`notes/delete`（生成付款单）、`notes/process`（结算、退回）。<br>`arap/process/cancel` 取消坏账、应付票据处理，`arap/process/voucher` 给汇兑损益、坏账、应付票据处理制单（核销 `9P` 经 U8 制单引擎升为第一级写入，不在此列）。<br>`arap/voucher` 现结发票（`XJ`）制单。<br>`arap/voucher/delete` 删汇兑损益、坏账、应付票据处理和现结发票（`XJ`）生成的凭证。<br>`stock_opening`（库存期初结存单）的新增、修改、审核、删除。<br>`production_order`（生产订单）的修改只有带 `allocations`（替代料）或 `components`（子件增删改）的部分，不带的修改是常规写入 |

采购手工结算是常规写入，不在此列。

## 只读账套 {#read-only}

只需读取的账套在桥和 API 两侧都列为只读：桥 `readOnlyAccounts`，API `U8CO_READONLY_ACCOUNTS`。

- 名单中账套的全部写路由（含预演和带幂等键的重发）403 `account_read_only`；读路由不受限。
- 检查在登录 U8 之前，独立于写入策略和默认关闭的写入开关：策略放行全部、账套在 `testAccounts` 里，都不能解除只读。
- 只读账套上需要查询以前的结果时，用读路由 `idempotency/get`。

**只读例外**按账套、调用身份（操作员，或已验签令牌的信任项 `name` 在 `callers` 里）、路由和请求体类型精确放行某一种写入，账套仍留在只读名单里。API 用 `U8CO_READONLY_EXCEPTIONS`，桥用 `readOnlyExceptions`，配置格式和启动校验见 [配置参考](../configuration.md)。可以开放的内容：

| 路由 | 请求体条件 |
| --- | --- |
| 档案 `archives/<op>`：`customer_person`、`customer_fields`、`customer_address`、`customer_address_add`、`customer_address_delete`、`customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company`、`create`、`delete` | 只能按操作员，不能按调用系统。`create`、`delete` 另须请求体 `archive` 在该项的 `archives` 里：`create` 只收 `district_class`、`customer`，`delete` 只收 `district_class` |
| `vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix` | 请求体 `type` 须是 `dispatch`、`sale_order`、`sale_invoice`；只能按操作员，不能按调用系统 |
| 单据 `vouchers/<op>`：`create`、`update`、`close`、`verify`、`arap_verify`、`arap_unverify`、`generate`、`delete`、`change` | 请求体 `type` 须等于该项的 `voucher` |
| `workflow/approve`、`workflow/disagree` | `type=workflow`，请求体 `type` 须等于该项的 `voucher`，只限四张质量单据 |
| `arap/writeoff`（手工核销） | `type=arap`，请求体 `receipt.type` 须等于该项的 `voucher`：`ar_receipt` 或 `ap_payment` |
| `arap/voucher`（制单） | `type=arap`，请求体 `type` 及合并制单 `ids` 各项的 `type` 须等于该项的 `voucher` |
| `arap/writeoff/cancel`（取消核销，`op=writeoff_cancel`） | `type=arap`，只开放应收侧：`voucher` 只能是 `ar_receipt`，请求体 `flag` 须是 `AR`（`AP` 或缺 `flag` 仍 403）；不连带放行核销 |
| `arap/voucher/redo`（应收凭证重做，`op=voucher_redo`） | `type=arap`，`voucher` 只能是 `sale_invoice`，请求体 `flag` 须是 `AR`、`type` 须等于它；制单例外不连带放行重做 |
| `arap/voucher/delete`（发票取消制单，`op=voucher_delete`） | `type=arap`，`voucher` 为 `sale_invoice` 或 `purchase_invoice`，请求体 `flag` 须与 `voucher` 同侧（`AR` / `AP`）、`type` 须等于它；带 `with_arap_unverify: true` 时另须命中对应类型的 `vouchers/arap_unverify` 例外 |

登记表之外的组合写进配置，桥和 API 都起不来；改配置前先跑 `u8co-bridge.exe --check-config`（见[配置](../configuration.md)「只读例外」）。

单据项登记的 (操作, 单据类型)：

| 操作 | 可开放的单据类型 | 限制 |
| --- | --- | --- |
| `head_fix` | 发货单 | |
| `so_defines` | 销售订单 | |
| `create` | 销售订单、其他出库单 | 其他出库单只是无来源（来源库存）新增，新单未审核 |
| `close` | 销售订单 | 只开放关闭，不含打开 |
| `tax_fix` | 销售发票 | |
| `update` | 销售订单、发货单、销售出库单 | 只改未审核的，含预演。发货单、来源发货单的销售出库单含表头扩展自定义项和改单号，发货单含新增行。例外按单据类型开放整条修改，不分字段 |
| `verify` | 销售订单、发货单、销售发票、销售出库单、其他出库单 | 发票只是复核，不含应收审核 |
| `arap_verify` | 销售发票、采购发票 | 应收 / 应付审核。路径 `vouchers/verify`，只认 `action=arap_verify` |
| `arap_unverify` | 销售发票、采购发票 | 应收 / 应付弃审。路径 `vouchers/verify`，只认 `action=arap_unverify`；与 `arap_verify`、`verify`、`delete` 互不连带 |
| `generate` | 发货单参照销售订单、销售发票参照发货单、销售出库单参照发货单 | `source_type` 省略或 `dispatch`；参照退货单的红字出库不在内 |
| `generate_return` | 销售出库单参照退货单（红字出库） | 路径 `vouchers/generate`，`source_type` 必须是 `sale_return`；与 `generate` 互不连带 |
| `delete` | 销售订单、发货单、销售出库单、销售发票 | 只删未审核的，含预演。销售出库单另须来源为发货单或库存、没有开票；销售发票另须未复核、应收未审核，不连带放行弃复（另配 `verify`）、应收弃审（另配 `arap_unverify`）或取消制单（另配 `arap` 的 `voucher_delete`） |
| `change` | 销售订单、发货单、采购订单 | 已审核单据变更；与 `update` 互不连带 |

- 不匹配的写入仍 403 `account_read_only`。
- 只读例外放行的写入，之后仍要过写入策略。

## 写入策略 {#policy}

配置了写入策略（API `U8CO_WRITE_POLICY_FILE`，桥 `writePolicyFile`）时，写路由在登录 U8 之前还要过策略：按账套、单据类型、操作放行，另有冻结、时段、操作员、行数和金额上限，以及桥上的写入限额和许可点数保护。配置和判定顺序见 [配置参考](../configuration.md)。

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
| 409 | `cross_month` | 策略的跨月检查（`sameMonth`）：登录日期与单据日期不在同一个月，`detail` 带 `type`、`op`、`doc_date`、`login_date`。桥在登录之后、执行之前判定，API 只按请求体 `head` 的日期提前拒绝（不带幂等键时）；`head` 日期不是 `yyyy-MM-dd` 时 400 |

这些写入都没有执行，重试规则见 [错误码](errors.md#retry)。[健康检查](../ref/system/health.md) 的 `write_policy` 显示策略状态。

## 组合写入（原子事务） {#compose}

```op
POST transactions
```

桥路由 `POST /u8co/v1/transactions`（API 对应 `POST /v1/co/transactions`）允许把多步已登记的写路由放进同一个数据库事务里顺序执行：全部成功则一次提交，任一步失败则整笔回滚。所有既有写路由保持独立可调、行为完全不变，组合写入只是额外的可选入口。

### 请求与步骤引用 {#compose-request}

公共信封（`acc`、`year`、`operator`、`date`、可选 `dry_run`、`idempotency_key`、`caller`；桥侧另含由 API 加密注入的 `password_enc`）只在顶层提供一次，步骤数组 `steps` 至少 1 步、不超过 `composeMaxSteps`（缺省 10，上限 20）：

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
- `body`：该步骤自己的请求体，不能再包含信封字段（`acc`、`year`、`operator`、`date`、`password`、`password_enc`、`idempotency_key`、`caller`、`caller_trust`）或 `dry_run`，否则 400。
- `as`：可选步骤名，匹配 `[a-z][a-z0-9_]{0,31}` 且在同一请求内唯一。
- **引用 `{"$ref": "<as>.<path>"}`**：在执行该步之前，按点分路径、数组下标 `[n]` 和数组元素选择器 `[field=value]` 从前面命名为 `<as>` 的步骤响应体中取值替换（与该步单独调用时的响应 JSON 相同）。选择器 `[field=value]` 选中数组中第一个标量字段 `field` 字符串值等于 `value` 的元素（`value` 可为双引号字符串 `"..."` 或纯数字，例如 `disp.lines[source_line_id=101].line_id`），无匹配时返回 400 `compose_ref`。前向引用、未知步骤名、字段缺失、下标越界或目标不是标量（`null`、对象、数组）均返回 400 `compose_ref` 并回滚。分类字段（`type`、`action`、`flag`、`kind`、`source_type`、`archive`、`module`、`side`、`op`、`with_arap_unverify`、`with_arap_verify`、`reverify`、`unverify`、`receipt.type`、`ids[].type` 以及顶层 `lines`/`dispatch`）禁止使用 `$ref`，解析期直接 400。

### 响应与错误 {#compose-response}

- **成功（HTTP 200）**：`{"ok": true, "steps": [{"path": "...", "as": "...", "result": { ...单路由原样响应... }}, ...]}`；仅当 `dry_run: true` 时附加 `"dry_run": "rollback"`。
- **失败**：保留失败步骤（或组合校验）的 HTTP 状态码、`code` 和 `message`，附加 `step`（0 起下标）、`path`，事务确认已回滚时带 `"rolled_back": true`；**`rolled_back: true` 优先于错误码**（即使步骤自身报 504 `outcome_unknown`，只要外层组合事务完好并确认已回滚即带 `"rolled_back": true`，表示未写入且幂等键与配额均已释放）；事务已断开、嵌套层级异常或回滚失败返回 504 `outcome_unknown`（不带 `rolled_back`）。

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

- **闸门取与（AND）与子系统登录**：每一步都各自通过只读账套/只读例外、写入策略（入队前与入队后）、跨月检查（`sameMonth`）、功能权限与数据权限、单据一致性和业务校验；任一步被拒即整笔拒绝或回滚。注：无引用步骤的入队后写入策略复核在任务进入工作线程时统一执行一次，组合运行中（≤30 秒）新开启的冻结不中断已开始执行的步骤。若某步所需 U8 子系统与当前会话不同，桥在保持同一数据库连接与事务的前提下为该步临时切换对应子系统的 U8 登录并在该步结束后恢复（同时擦除临时会话令牌）。
- **事务完整性与自阻塞保护**：外层开启事务后立即执行建临时表语句强制进入 SQL 事务（要求 `@@TRANCOUNT=1`）并记录 `transaction_id` 哨兵（桥 SQL 登录需具备 `VIEW SERVER STATE` 以读取 `sys.dm_tran_current_transaction` 及看门狗会话视图）；每步提交点、每步结束后及最终提交前均核对 `@@TRANCOUNT=1` 与 `transaction_id`，任何归零、残留嵌套事务（`@@TRANCOUNT ≥ 2`）或标识变化立即停止后续步骤、先安静回滚可能残留的事务再记台账 `claimed`（不宣称 `rolled_back`，不记 `nonatomic`）并返回 504 `outcome_unknown`（且事务失守始终优先于看门狗自杀自身会话分支）。组合运行期间后台以独立长连接 SQL 会话约每秒检测：仅当当前步骤单调耗时超过 `composeSelfBlockMs`（缺省 3000 毫秒）、组合自身 SQL 会话无运行中请求且已空闲超过该阈值（正在执行 SQL 的健康慢步骤绝不中止）、且本机本桥进程（`host_process_id` 与 `host_name` 均匹配，排除 `u8co-*` 内部连接）有会话被本组合 SPID 阻塞超过该阈值，并在 `KILL` 前复核组合 `login_time`、空闲状态与目标阻塞关系后才动作（每轮至多中止一个会话）——若此刻进程内无其他读写或后台 SQL 任务运行，则中止该被阻塞会话（即步骤内 U8 组件另开的连接）；否则只中止组合自身会话（由 SQL Server 回滚本组合，绝不碰其他请求的会话）。两种处置在事务未失守时均返回 409 `compose_self_block`（`rolled_back: true`，释键退配额）。注意：看门狗无法区分「U8 组件在自有未阻塞连接上正常慢查询」与「自阻塞」，两者均以 `composeSelfBlockMs` 为上限。看门狗在组合启动时即于后台线程完成 `VIEW SERVER STATE` / `ALTER ANY CONNECTION` 权限检查与首次探活查询（不占 STA 线程），无法启动、缺权限、首次查询失败或后续连续查询失败时记一条 `compose_self_block_unavailable` 审计事件后停用，后续单次偶发查询失败重连重试，组合照常执行。
- **单据锁与配额**：入队时一次性取得全部无引用步骤与带引用步骤静态锁键（由 `DocLocks` 统一推导）的并集加上全局写闸门键，避免死锁；带引用步骤在运行期核对所需单据锁是否已持有或属于本事务前序新建单据。写入限额（桥 `WriteQuota`）与 API 频率限制均按步骤数 N 计 N 次（API 在全部校验与闸门通过后才补扣；N 超过账套限额或 API 每分钟上限时直接返回不可重试的 400）；许可点数保护不变。
- **登记表与安全限制**：桥内 `ComposeRegistry` 是准入与排除清单的唯一属主，经 `meta` 的 `features.compose`（`{max_steps, max_ms, self_block_ms, routes}`）公开。仅支持在桥的请求连接单事务内完成的路由/类型；U8 自提交（EAI、U8API、UFQMCo/VO、审批流服务、总账应用服务等）、多段事务（制单/重做、月末结账、带 `lines` 的销售出库生单）、长时操作（`ia/post`、`ia/period_end` 已移入排除清单，`openings/post` 的 `module=ia` 于解析期拒绝）、`gl/vouchers/cash_flow`、旧版审核路由和 `arap/writeoff/auto` 均拒绝并说明原因；总账凭证状态操作仅在 `glStateViaService=false` 时允许。在库存组件完成事务内读取改造前，解析期与运行期主动拒绝在同一组合内对前序步骤新建或写过的库存单据执行 `vouchers/update`（含销售出库复合修改），并拒绝同一组合内多次自动编号新增同卡片库存单据；其余 U8 组件另开连接读取本组合已加锁行（如来源单据或现存量）的情形由上述自阻塞看门狗兜底回滚并返回 409 `compose_self_block`。
- **预演、幂等与审计**：`dry_run` 仅在顶层生效，要求每一步的预演模式为 `rollback` 或受控 SQL 校验集（`vouchers/head_fix`、`vouchers/so_defines`、`vouchers/tax_fix`），全部步骤在同一个外层事务里执行完后统一回滚（响应带 `"dry_run": "rollback"`），与幂等键互斥。幂等键只在组合顶层记一次（外层真正提交时随事务写入 `executed`），单步不单独记台账；提交阶段因台账不可用或已封存回滚时原样透传 503/409；503 `compose_time_cap`、409 `compose_self_block` 及确认已回滚的 504 均不占键。审计记一条 `op="compose"` 的桥审计行，附 `steps: [{path, type, op, status, ms}]`（HTTP 侧 75 秒放弃后若工作线程最终结束仍补记这一条）。

<details markdown="1"><summary>U8 实现</summary>

- 预演的权威模式表在桥的 `DryRunModes`。
- `rollback` 模式在提交点检查本连接上的事务还在（`@@TRANCOUNT` ≥ 1）。
- `detail.stopped_before` 的取值举例：`U8FAGHttpPool voucher/SaveVoucher`（总账凭证新增、修改、复制，`glSaveViaService=false` 时为 `U8PzInsert.Transact`）、`U8PzInsert.Transact`、`GlPostTx.VouchPostAll`、`U8API MOrderAdd`、`UFQMCo.VoucherOperate(add)`、`AuditServiceProxy`。

</details>

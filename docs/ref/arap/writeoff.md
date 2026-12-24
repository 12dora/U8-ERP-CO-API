---
title: 核销
summary: 收款单、付款单对发票和应收应付单手工核销、取消核销、自动核销。
---

对应 U8 应收（应付）款管理的「核销处理」。三个接口：

| 接口 | 作用 |
| --- | --- |
| [`arap/writeoff`](#writeoff) | 收（付）款单的一行，对若干张销售发票、应收单（采购发票、应付单）手工核销 |
| [`arap/writeoff/cancel`](#cancel) | 按核销号整批取消一次核销 |
| [`arap/writeoff/auto`](#auto) | 对一个往来单位按规则配对，一次核掉多行 |

发票可以整张核销，也可以按行核销（`line_id`，一行即 U8 核销界面里的一个发货单行）。整张核销的金额由 U8 按表体行先后（行主键升序）冲有余额的行；按行核销的金额落在所给的行，只在应收（应付）选项「核销方式」为按行核销的账套上可用，可先用 [`reports/options`](../reports/system.md#options) 的 `writeoff_by_line` 查。

核销得到的处理号（`cancel_no`）形如 `HXAR…` / `HXAP…`，可用 [`reports/arap_writeoffs`](../reports/arap.md) 查询，制单见 [制单](voucher.md)。

## 核销 {#writeoff}

用一张收付款单的一行核销若干张单据。

```op
POST arap/writeoff
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001},
 "items": [{"type": "sale_invoice", "id": 4001, "amount": 6.00}]}
```

```json 响应
{"ok": true, "acc": "801", "cancel_no": "HXAR0000000000001", "date": "2026-09-28",
 "receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001, "code": "0000000123", "remaining": 844.00},
 "items": [{"type": "sale_invoice", "id": 4001, "code": "0000000007", "amount": 6.00, "remaining": 2.00,
            "lines": [{"line_id": 4101, "amount": 4.00, "remaining": 0.00},
                      {"line_id": 4102, "amount": 2.00, "remaining": 2.00}]}]}
```

**请求字段**

| 字段 | 说明 |
| --- | --- |
| `receipt.type` | `ar_receipt`（收款单）、`ar_refund`（客户退款单）、`ap_payment`（付款单）或 `ap_refund`（供应商退款单）。退款单用于核销红字发票或红字应收应付单，`items[].amount` 仍填正数 |
| `receipt.id` | 收付款单主键（`iID`） |
| `receipt.line_id` | 收付款单表体行主键（`ID`）。只有一行有未核销余额时可省略，否则 400「请指定 receipt.line_id」 |
| `items` | 1 到 50 项。应收侧（`ar_receipt` / `ar_refund`）只能核销 `sale_invoice`、`ar_bill`，应付侧（`ap_payment` / `ap_refund`）只能核销 `purchase_invoice`、`ap_bill`，否则 400；同一单据行（或同一张单据的整张项）不能重复；同一张发票不能既有整张项又有按行项（400） |
| `items[].id` | 销售发票 `SBVID`、采购发票 `PBVID`、应收单 / 应付单 `Auto_ID` |
| `items[].line_id` | 可选。发票表体行主键（销售发票 `AutoID`、采购发票 `ID`，即往来明细的 `iBVid`），须属于该发票（否则 400「明细行不存在」），金额落在该行、不超过该行未核销余额。同一张发票可以给多行，各一项。省略即按整张核销。应收单、应付单按整单核销，带了 400 |
| `items[].amount` | 本次核销金额（原币），大于 0、不超过 1000000000000、最多两位小数 |
| `date` | 公共字段，登录日期即核销日期（缺省今天） |

**按行核销**

| 账套核销方式 | 按行项 |
| --- | --- |
| 按行核销（`writeoff_by_line` 为 true） | 每行的金额落在该行，行的先后不限。 |
| 其他 | 只收与按行先后分摊相同的请求：按行主键先后，前面有余额的行都核满才能核后面的行，最后一行可以只核一部分；这时按整张写入。否则 409 `state_mismatch`「该账套核销方式不支持按行核销」。 |

按行项在事务里逐行核对：每行正好减少所给的金额、其余行不动，否则回滚，409 `u8_rejected`「U8 核销后余额不符：…」。

**响应字段**

| 字段 | 说明 |
| --- | --- |
| `cancel_no` | 本次核销号 |
| `receipt` | `type`、`id`、`line_id`、`code`、`remaining`（该行核销后的余额） |
| `items` | 每张单据一项（各行合计）：`type`、`id`、`code`、`amount`、`remaining`（整张单据核销后的未核销余额） |
| `items[].lines` | 仅发票：各行实际核销的金额和核销后余额，事务里按核销前后余额算出，提交后回读核对 |
| `items[].line_id` | 金额只落在一行时的那一行（实际落账的行）；落在多行时为 `null`，经 HTTP API 时省略该键 |

应收单、应付单没有 `line_id`、`lines`。

**币种与汇率**

| 项 | 说明 |
| --- | --- |
| 收付款单的币种 | 收付款单的币种和汇率就是这次核销的币种和汇率（表头为空按本位币；本位币汇率必须是 1，外币汇率必须大于 0）。 |
| 单据币种 | 每张单据必须与收付款单同币种，否则 409 `state_mismatch`「…的币种与收付款单不一致」。 |
| 单据汇率 | 单据自己的汇率可以不同：核销一律按收付款单的汇率记，汇兑差额留给期末汇兑损益（`9M`，见 [汇兑损益](bad-debt-fx.md#exchange-gain)），本接口不做。 |

**预收 / 预付行**（`bPrePay=1`，即新增时 `iType=1` 的行）同样可以核销。

**前置检查**（以 `AR` / `AP` 登录时 U8 的核销不查日期、期间和锁，这些由接口在事务里带锁读单据后检查）：

| 检查 | 失败时 |
| --- | --- |
| 收付款单存在且类型对得上 | 404 |
| 收付款单已审核、该行未核销余额大于 0 | 409 `state_mismatch` |
| 每张单据存在 | 404 |
| 每张单据已应收（应付）审核（有原始往来明细行）、往来单位与收付款单相同 | 409 `state_mismatch` |
| 收付款单和每张单据不受审批流控制 | 409 `workflow_enabled` |
| 采购发票没有网络锁 | 409 `state_mismatch` |
| 每张单据未核销余额（各行之和）不小于该单据各项金额之和 | 409「…的核销金额超过未核销余额」；发票没有一行有余额 409「…没有未核销余额」 |
| 按行项：该行未核销余额不小于 `amount`；账套不是按行核销时须与按行先后分摊相同 | 409「…行 <行> 的核销金额超过该行未核销余额」；409「该账套核销方式不支持按行核销」 |
| `amount` 合计不超过收付款单该行的未核销余额 | 409 `state_mismatch` |
| 核销日期不早于收付款单和每张单据的日期，也不早于应收（应付）启用日期 | 409 `state_mismatch` |
| 会计期间存在且该期应收（应付）未结账 | 409；已结账「应收已结账」/「应付已结账」 |

| 项 | 说明 |
| --- | --- |
| 400 | 400 `bad_request`：字段、类型、数量、金额不合法；`line_id` 不属于该单据；同一张发票既有整张项又有按行项；没给 `receipt.line_id` 而收付款单有多行未核销余额。其余拒绝都是 409 `state_mismatch`。 |
| U8 拒绝 | U8 的核销返回错误或 false 时 409 `u8_rejected`，`message` 为 U8 原文。核销后余额不符回滚，409 `u8_rejected`「U8 核销后余额不符：销售发票 <单号> [行 <行>] 余额 <余额>」。 |
| 事务与回读 | 事务被数据库回滚（如死锁牺牲品）503 `u8_unavailable`（未写入，可以重试）。提交后回读不符或失败 504 `outcome_unknown`（已提交，先用 [`reports/arap_detail`](../reports/arap.md) 或 `vouchers/load` 核对，不要直接重投）。 |
| 权限 | 应收「手工核销」`AR050201` 或「选择收款」`AR0503`，应付 `AP050201` 或「选择付款」`AP0503`。数据权限按收付款单和每张单据表头的往来单位（必控）、部门、业务员，任一张不在权限内 403。 |
| 幂等 | 支持 [幂等键](../../guide/writes.md#idempotency)：收到 504 先用 [`idempotency/get`](../system/idempotency.md) 查；没带键时先核对再决定是否重试。 |
| 只读账套 | 只读账套上 403 `account_read_only`，可配只读例外开放，见下文「只读例外」。 |

## 取消核销 {#cancel}

按核销号整批撤销一次核销。

```op
POST arap/writeoff/cancel
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "cancel_no": "HXAR0000000000001"}
```

```json 响应
{"ok": true, "acc": "801", "cancel_no": "HXAR0000000000001", "flag": "AR",
 "receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001, "code": "0000000123", "remaining": 850.00,
             "lines": [{"line_id": 5001, "amount": 6.00, "remaining": 850.00}]},
 "items": [{"type": "sale_invoice", "id": 4001, "line_id": 4101, "code": "0000000007",
            "amount": 6.00, "remaining": 6.00}]}
```

| 项 | 说明 |
| --- | --- |
| 请求 | `flag` 是登录子系统。`cancel_no` 是 `arap/writeoff` 返回的核销号，或 U8 里核销的 `cCancelNo`：`HXAR` / `HXAP` 后接 1 到 20 位数字，前缀要与 `flag` 一致，否则 400。 |
| 响应 | 支持单张收付款单 / 退款单对发票、应收应付单的 `9P` 核销批次（同币种同汇率、同一会计期间、不含合同、非收付款单对冲）。`amount` 是加回的金额，`remaining` 是取消后的未核销余额。取消始终删除该批次 `9P` 行（实测 `bAR2Cancel` / `bAP2Cancel` 为发票回写效率开关，不是保留线索）。 |
| 外币 | 外币核销同样能取消：原币、本币分开按核销行加回，与单据自己的汇率无关。 |
| 权限 | 「其他处理 → 取消操作」应收 `AR0807`、应付 `AP0807`；数据权限同核销。 |
| 幂等 | 支持 [幂等键](../../guide/writes.md#idempotency)；收到 504 先用 `idempotency/get` 查，或用 `reports/arap_detail`（带 `include_writeoff`）查该核销号是否还在。 |
| 只读账套 | 默认 403；配置只读例外 `op=writeoff_cancel`（`voucher` 为 `ar_receipt`）后可开放，只限应收侧（`flag` 为 `AR`），付款核销的取消不能开放，见 [只读例外](#read-only)。 |

**取消条件**（接口在事务里带锁读出该核销号的往来明细后检查）：

| 检查 | 失败时 |
| --- | --- |
| 该核销号有行（超过 500 行不收） | 404「核销号不存在」；超过 500 行 409 |
| 每行都是本侧的 `9P` 行，挂在同一张收付款单 / 退款单（`48` / `49`）上，对方是该收付款单 / 退款单自身（冲减行）、销售发票 `26` / `27` 或应收单 `R0`（应付：采购发票 `01` / `02` 或应付单 `P0`）；不涉合同、同币种同汇率、同一期间 | 409，请在 U8 客户端取消 |
| 没有制单（`cPZid` 为空） | 409「核销已制单，请先删除凭证」 |
| 核销行所在期间应收（应付）未结账 | 409「应收已结账，不能取消该期间的核销」 |
| 收付款单和每张单据在本批之后没有审核登记以外的处理 | 409「单据在本次核销之后还有其他处理，请先取消后面的处理」 |
| 应收一侧：账套里没有未审核的收款单（不含现结，全账套检查） | 409，U8 同样不让取消 |
| 收付款单、每张单据都在；采购发票没有网络锁 | 409 |

后续处理指审核登记以外的处理，包括核销 `9P`、红票对冲 `9N`、汇兑损益 `9M`、票据背书 `9E`、应收冲应付 `9I`、应付冲应收 `9J`、票据托收 / 退回 / 贴现 `9A` / `9C` / `9D`、并账 `BZ` 等（与 U8 的判断一致）。

## 自动核销 {#auto}

对一个往来单位按 U8 的自动核销规则配对，一次核掉多行。

```op
POST arap/writeoff/auto
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "partner": "C900001",
 "date_to": "2026-09-28", "receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001},
 "targets": [{"type": "sale_invoice", "id": 4001}], "max_amount": 100.00}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "partner": "C900001", "date": "2026-09-28", "date_to": "2026-09-28",
 "batches": [{"cancel_no": "HXAR0000000000002",
              "receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001, "code": "0000000123", "remaining": 750.00},
              "items": [{"type": "sale_invoice", "id": 4001, "line_id": 4101, "code": "0000000007",
                         "amount": 100.00, "remaining": 0.00,
                         "lines": [{"line_id": 4101, "amount": 100.00, "remaining": 0.00}]}],
              "amount": 100.00}],
 "total": 100.00}
```

**请求字段**

| 字段 | 说明 |
| --- | --- |
| `flag` | `AR` 或 `AP`，也是登录子系统 |
| `partner` | 必填，客户（`AR`）或供应商（`AP`）编码（`cDwCode`），1 到 20 个字符。不做整个账套的自动核销 |
| `date_to` | 可选，只取单据日期不晚于它的收付款单和单据；缺省登录日期，晚于登录日期 400 |
| `receipt` | 可选，`{type, id[, line_id]}`：只用这张收付款单或退款单（这一行）。`type` 须与 `flag` 一致（`ar_receipt` / `ar_refund` 或 `ap_payment` / `ap_refund`），否则 400 |
| `targets` | 可选，1 到 200 项 `{type, id}`：只核这些单据（不分行）。类型须与 `flag` 一致，不能重复，否则 400 |
| `max_amount` | 可选，本次核销合计上限（原币累计，不分币种），大于 0、最多两位小数 |
| `dry_run` | 可选布尔，缺省 `false`。`true` 只返回计划，不写 |
| `include_prepay` | 可选布尔，缺省 `false`。`true` 时预收 / 预付（`bPrePay=1`）的收付款单行也参加配对 |

**配对规则**（支持 `iHxRule=0` 及位掩码规则 AR `1..63` / AP `1..31`）：

| 项 | 说明 |
| --- | --- |
| 收付款单一侧 | 该往来单位下已审核、币种汇率有效（本位币汇率 1，外币汇率大于 0）、不受审批流控制、单据日期不晚于 `date_to`、行余额大于 0 的收付款单 / 退款单行，按单据日期、`iID`、行 `ID` 排序。预收 / 预付行只在 `include_prepay: true` 时参加。 |
| 单据一侧 | 该往来单位下整张有未核销余额的单据（蓝字收付款单配正余额单据，退款单配负余额红字单据），类型为销售发票 `26` / `27`、应收单 `R0`（应付：采购发票 `01` / `02`、应付单 `P0`），已审核、币种汇率有效、不受审批流控制、采购发票没有网络锁、单据日期不晚于 `date_to`，按单据日期、单号排序。配对按整张余额分配。 |
| 先进先出与规则位 | 仅在同币种、同方向（蓝字 / 退款红字）且满足账套 `iHxRule` 位掩码（AR 1–63：1 部门、2 业务员、4 合同、8 订单、16 项目、32 发货单，6 个单比特已实测、组合掩码由单比特探针推断；AP 1–31：1 部门、2 业务员、4 合同、8 订单、16 项目，单比特与组合掩码 31 均已实测，AP 不含 bit 32 发货单）的候选之间按先进先出配对；多行单据在启用规则位上各行值不一致、或收付款单往来明细余额落在表头往来单位以外其他单位名下（如并账后）时，手工核销 409 拒绝，自动核销跳过该候选并在响应 `skipped` 中报告（不中止其余候选）。手工核销在 `iHxRule != 0` 时同样按该掩码键校验并在不符时 409 拒绝。单据汇率不比，按收付款单汇率核销，汇兑差额留给期末汇兑损益。 |
| 数量上限 | 一次最多 20 行收付款单、200 行单据，超出 409，请用 `receipt`、`targets` 或 `date_to` 缩小范围。 |
| 未知规则位 | 应收账套 `iHxRule` 含超出 `1..63` 的未知条件、应付账套 `iHxRule` 含超出 `1..31`（含 bit 32 及更高位，返回「应付账套核销规则 iHxRule=… 含 U8 应付不支持的条件」）的未支持条件时 409。应付选项 `bAPAutoCancelWithHxRule`（应付付款申请单自动核销未按核销规则核销）仅针对付款申请单自动核销，桥不走该流程且自动核销始终按 `iHxRule` 校验并经 `cLsCancel.Save` 写入，不因此选项拒绝。 |

**执行**

| 项 | 说明 |
| --- | --- |
| 事务 | 全部批在一个事务里。逐批先过 `arap/writeoff` 的前置检查（带锁重读，余额含前面各批的结果；同样的 404 / 409 / 403），再核销、核对。一批里同一张发票的几行合并成一个单据项。 |
| 失败 | 任一批失败整体回滚，返回 U8 原文（409 `u8_rejected`）或前置检查的错误。提交后逐批回读核销行，不符或回读失败 504 `outcome_unknown`（已提交，`message` 列出核销号，先核对，不要直接重投）。 |
| 无可配对 | 没有可配对的不是错误：200，`batches` 为空、`total` 为 0。 |

**预演**（`dry_run: true`）：候选查询和配对照做，每一批也过前置检查和数据权限（只读，不开事务），返回计划，不写入。响应 `dry_run: true`、`mode: "plan"`、`total` 和 `plan`，没有 `batches`。`plan` 每项：

```json
{"receipt": {"type": "ar_receipt", "id": 1001, "line_id": 5001, "code": "0000000123", "date": "2026-09-24", "remaining": 850.00},
 "targets": [{"type": "sale_invoice", "id": 4001, "line_id": 4101, "code": "0000000007", "date": "2026-09-24", "balance": 100.00, "amount": 100.00}],
 "amount": 100.00}
```

`remaining`、`balance` 是分配前的余额；计划 `targets[].line_id` 是第一行有余额的发票行（U8 从这一行起按行先后分摊），`balance` 是整张余额。

| 项 | 说明 |
| --- | --- |
| 取消 | 每一批的核销号可以用 [取消核销](#cancel) 逐个取消。 |
| 权限 | 「核销处理 → 自动核销」应收 `AR050202`、应付 `AP050202`，与手工核销分开（只有手工核销权限不能自动核销），没有时 403 `no_permission`；数据权限同 `arap/writeoff`。 |
| 幂等 | 执行时支持 [幂等键](../../guide/writes.md#idempotency)；`dry_run: true` 不能带（400「预演不能带 Idempotency-Key」）。收到 504 先用 `idempotency/get` 查，或用 `reports/arap_writeoffs` 按往来单位核对。 |
| 闸门 | 受全局写闸门约束（`dry_run` 也是）。 |

## 只读例外 {#read-only}

只读账套上核销和取消核销默认 403 `account_read_only`。配置只读例外后可开放，规则见 [只读账套](../../guide/writes.md#read-only) 和 [配置](../../configuration.md)。

| 接口 | 例外 |
| --- | --- |
| `arap/writeoff` | `{"type":"arap","op":"writeoff","voucher":"ar_receipt"}`（或 `ap_payment`），按 `operators` 或 `callers` |
| `arap/writeoff/cancel` | `{"type":"arap","op":"writeoff_cancel","voucher":"ar_receipt"}`，只开放应收侧，按 `operators` 或 `callers` |
| `arap/writeoff/auto` | 只能用 `open`：`arap/writeoff/auto:AR`、`arap/writeoff/auto:AP` |

- 路径必须恰好是 `arap/writeoff`，请求体 `receipt.type` 须等于 `voucher`（区分大小写）。收款单与付款单各写一项、互不连带；预演和带键重发同样判定。
- 写入策略另需放行 `{"type":"arap","ops":["writeoff"]}`。
- 取消核销只开放应收侧：请求体 `flag` 必须是 `AR`，`AP`（付款核销的取消）或缺 `flag` 仍 403；`voucher` 只能写 `ar_receipt`，写 `ap_payment` 启动失败。`writeoff_cancel` 项不连带放行核销，`writeoff` 项也不连带放行取消核销；发票取消制单另由 `voucher_delete` 开放，取消处理等其它取消路由仍不能开放。预演和带键重发同样判定。写入策略另需放行 `{"type":"arap","ops":["writeoff_cancel"]}`（取消核销有自己的写入分类，不再归入 `other`）。

<details markdown="1"><summary>U8 实现</summary>

**核销 `arap/writeoff`**

- 调用 U8 核销组件 `U8ApCancel.cLsCancel`：`Init` 后 `Save` 核销报文。登录子系统随收付款单（收款单 `AR`、付款单 `AP`），在桥的事务里执行。落行规则见 [U8 注意事项](../../u8-notes.md)「核销」；整张项一个 `vouch`（`iinvid` 0），按行项每行一个 `vouch`。
- 报文 `close` 和每个 `vouch` 都写收付款单的 `cexchname`、`iexchrate`。本币 = 原币 × 收付款单汇率四舍五入到分，`close` 按合计折算，各 `vouch` 逐个折算，尾差按 0.01 从第一个 `vouch` 起摊（每个 `vouch` 最多差 0.01）。余额核对一律按原币。
- 预收 / 预付行核销时报文带 `bprepay="1"`。U8 在这种行上核销时可能另插 `Ap_CloseBills` 行：接口核对余额时按行主键重读该行，再加上 `Save` 新插行（本收付款单上行主键大于调用前最大值的行）的余额。
- 余额口径与 U8 相同：`Ar_Detail` / `Ap_Detail` 上 `cCoVouchType`、`cCoVouchID` 是该单据，`cDwCode` 是往来单位，`iBVid` 是行，`iFlag<3`（`NULL` 不算），应收取借方减贷方，应付取贷方减借方。
- 往来单位取原始往来明细的 `cDwCode`；已应收审核指有原始往来明细行；已审核指收付款单 `cCheckMan`；该行未核销余额是 `iRAmt_f`。
- 会计期间按 `UFSYSTEM..UA_Period`（`dBegin` ≤ 日期 ≤ `dEnd`）定，不一定是自然月；结账看 `GL_mend.bflag_AR` / `bflag_AP`；启用日期看 `AccInformation` 的 `dARStartDate` / `dAPStartDate`。
- U8 写入 `Ar_Detail` / `Ap_Detail` 的 `9P` 行（同一个新核销号 `cCancelNo`，`HXAR…` / `HXAP…`；每个单据行一条，另有收付款单的冲减行），并更新收付款单行余额、发票累计核销、应收应付单余额。
- 提交前核对：收付款单该行余额减少了合计；每张单据的合计余额正好减少了它的金额且没有一行变成负数（原本为负、没动的行不算；U8 分摊出错时合计可能仍对得上，逐行检查是安全网）；本收付款单上新写的核销行只有一个核销号。提交后在新连接上回读本核销号的核销行，每张单据的合计和逐行金额、收付款单冲减合计都对得上才算成功。
- 接口不查 `Locked_by_Other`（`LockVouch` 表），见 [限制](../../limitations.md)。
- 锁键：收付款单、每张单据，另加 `arap:writeoff:AR` / `arap:writeoff:AP`（同一侧的核销串行）。
- 兼容：`items` 每张单据一项、`remaining` 为整张单据余额、`line_id` 不回显请求的行。升级顺序：先升级桥，再让调用方改发整张项（不带 `line_id`）；旧桥对多行有余额的发票回 400「请指定 line_id」。

**取消核销 `arap/writeoff/cancel`**

- U8 没有可调用的取消组件，接口执行与 U8 界面相同的 SQL（`9P` 分支，实测核对），在请求连接上的一个事务里完成，提交前核对每个余额精确回到核销前。
- 读该核销号的往来明细：条件 `cProcStyle=N'9P'`、`cCancelNo`、`cFlag`，走 U8 索引 `INDEX_Ar_Detail_HXZD` / `INDEX_Ap_Detail_HXZD`，只锁这一批。
- 没有制单指 `cPZid` 为空；没有合同指 `cContractID`；核销行的期间 `iPeriod`，年度按核销登记日期在 `UA_Period` 上所在的年度。
- Sign 行：`cProcStyle` 为 `26`、`27`、`R0`、`48`、`49`、`01`、`02`、`P0` 或等于该行单据类型（`cVouchType`，如期初 `50`）的行；本批之后指 `Auto_ID` 更大、核销号不同。
- 应收一侧未审核收款单检查同 U8 存储过程 `AR_ExistUnAuditCloseBill`。
- 写入内容和顺序同 U8：按冲减 / 对冲行加回 `Ap_CloseBills.iRAmt_f` / `iRAmt` / `iRAmt_s`（正常收付款取 `-(借+贷)`，退款单 `AR 49` / `AP 48` 取 `+(借+贷)`）；加回应收单 / 应付单 `Ap_Vouch.iRAmount_f` / `iRAmount`（红字 `cSign='F'` 取 `-(借+贷)`）；销售发票经 `#ap_SaleBillVouchHXdata` 交 `clsWrite2Bill.UpdateBillForAR` 回写；采购发票经 `#ap_PurBillVouchHXdata` 回写；收付款单各行均回到未核销时清空 `cCancelMan`、`bPrepay` 置 0；始终删除原 `9P` 行（`bAR2Cancel` / `bAP2Cancel` 为发票回写效率开关，非保留线索）。
- 提交前在同一事务里核对：核销行已删光；收付款单每行余额 = 原值 + 冲减合计；每个单据行余额（同核销的口径）= 原值 + 本批金额；应收单 / 应付单 `iRAmount_f` = 原值 + 本批金额；发票累计核销 = 原值 + 临时表合计。不符回滚、409 `u8_rejected`；回写组件抛错 409 `u8_rejected`（原文），改变了事务 504；事务被数据库回滚 503 `u8_unavailable`。提交后在新连接上确认该核销号的行已不在：读不出或仍在 504 `outcome_unknown`。
- 锁键只有 `arap:writeoff:AR` / `arap:writeoff:AP`（涉及的单据入队前不可知，所以与同一侧的全部核销、取消核销串行）。

**自动核销 `arap/writeoff/auto`**

- U8 的 `cLsCancel.AutoCancel` 无界面调用时不写入（见 [U8 注意事项](../../u8-notes.md)），所以由接口配对，每行收付款单一批，交给与 `arap/writeoff` 相同的核心：同一道前置检查、同一个 `Save` 报文（一个 `close` 下挂这一批的全部 `vouch`），同样在事务里核对。
- 收付款单一侧行余额 `iRAmt_f`。计划 `targets[].line_id` 是第一行有余额的发票行。
- 锁键只有 `arap:writeoff:AR` / `arap:writeoff:AP`（与同一侧的全部核销、取消核销串行）。

</details>

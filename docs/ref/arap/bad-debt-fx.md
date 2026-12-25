---
title: 坏账与汇兑损益
summary: 应收坏账的发生、收回、计提，以及应收（应付）汇兑损益的登记与取消。
---

本页接口默认关闭（第二级写入：复现 U8 界面执行的 SQL）。桥未开启复刻写入时 403 `feature_disabled`；开启后只对测试账套开放，其他账套 403 `test_account_only`。

两道检查在登录前做，含预演。正式账套请在 U8 客户端操作。开关见 [写入开关](../../guide/writes.md#enable-writes)。

两类处理的取消用 [`arap/process/cancel`](process.md#process-cancel)（坏账）和 [`arap/exchange_gain/cancel`](#exchange-gain-cancel)（汇兑损益），制单用 [`arap/process/voucher`](voucher.md#process-voucher)。

三者的取消、制单和 `arap/voucher/delete` 删其凭证同样受上述两道检查约束。

## 坏账 {#bad-debt}

U8 应收款管理「坏账处理」的三种操作，只做应收（登录子系统 `AR`）。

```op
POST arap/bad_debt
action: occur, recover, provision
```

<!-- params -->

| `action` | 处理 | 处理方式 | 字段 |
| --- | --- | --- | --- |
| `occur` | 坏账发生 | `9G` | `customer`（必填）、`lines`（必填，1 到 50 项）、`currency`、`digest`（缺省「坏账发生」）、`dept`、`person` |
| `recover` | 坏账收回 | `9H` | `customer`、`receipt`、`amount`（都必填）、`currency`、`digest`（缺省「坏账收回」） |
| `provision` | 计提坏账准备 | `9F` | 无（只有登录字段和 `dry_run`） |

| 项 | 说明 |
| --- | --- |
| 字段 | 某个 `action` 不收的字段给了就 400。三种处理共用 U8 的处理号 `HZAR` + 13 位数字，在事务里取号；`currency` 省略为本位币。`digest` 为空串或全空白同省略。 |
| 期间 | 处理日期就是登录日期 `date`。会计年度、期间按 U8 会计期间表定：不在任何会计期间里 409「日期 … 不在 U8 的会计期间里」，早于应收启用日期 409；该月应收已结账 409「应收 YYYY 年 M 月已结账」。 |
| 参数行 | 坏账准备参数（应收款管理 › 设置 › 坏账准备）：发生、收回更新最后一行（`autoid` 最大），该行须为登录年度；不为新年度插行，缺行时 409 |
| 计提方法 | `iJtStyle` 1、2、3。直接转销法（`iJtStyle=4`）不支持本接口（409）；已有的 `9G` / `9H` 批次仍可[制单](voucher.md#process-voucher) |
| 响应 | `acc`、`action`、`cancel_no`、`style`、`style_name`（坏账发生、坏账收回、计提坏账）、`amount`、`remain_before`、`remain_after`（坏账准备余额）、`rows` |
| `amount` | 发生、收回是原币合计，计提是本次计提（本币） |
| 发生、收回另有 | `currency`、`rate`、`digest`、`amount_native`（本币合计）；收回另有 `receipt`、`receipt_id` |
| 计提另有 | `base`、`rate`、`target`、`method_name`（应收余额百分比法、账龄分析法、销售收入百分比法） |
| 预演 | `dry_run` 为 `rollback` 模式 |
| 权限 | 发生 `AR050602`、收回 `AR050603`、计提 `AR050601`（上级「坏账处理」`AR0506` 也放行）；取消 `AR0807`，制单 `AR0508`。数据权限按客户、部门、业务员。 |
| 错误 | 公共条件的错误都是 409 `state_mismatch`，除注明外。 |

### 坏账发生 {#bad-debt-occur}

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "action": "occur", "customer": "C900001",
 "lines": [{"type": "26", "id": "0000000007", "amount": 100.50}], "digest": "坏账发生"}
```

```json 响应
{"ok": true, "acc": "801", "action": "occur", "cancel_no": "HZAR0000000000001", "style": "9G", "style_name": "坏账发生",
 "amount": 100.50, "remain_before": 500.00, "remain_after": 399.50,
 "amount_native": 100.50,
 "rows": [{"type": "26", "id": "0000000007", "doc_id": 4001, "line_id": 4101, "amount": 100.50, "amount_native": 100.50, "remaining": 0}]}
```

| 项 | 说明 |
| --- | --- |
| `lines` | 每项 `{type, id, line_id?, amount}` |
| `type`、`id` | `26` / `27` / `28` / `29`（销售发票）或 `R0` 到 `R9`（应收单，不含 `RZ`）；不收收付款单。`id` 是单据号 |
| `line_id` | 发票表体行；省略时按行主键从小到大分摊。应收单按整单，不能带 |
| `amount` | 原币，大于 0、最多两位小数、不超过该单据（行）的正余额 |
| 响应 `rows` | 每项 `type`、`id`、`doc_id`（单据主键）、`line_id`、`amount`、`amount_native`（本币）、`remaining` |
| 校验 | 同一单据行不能重复，同一单据不能既整单又按行。单据须已审核、属于 `customer`、币种与 `currency` 相同。外币各单据的汇率须相同（否则 400），坏账行用单据的汇率折本币。 |
| `dept`、`person` | `dept`（最多 12 位）须是存在的末级部门、`person` 须是存在的业务员，登记日期当天或之前已停用的也不行（都是 400，同应收单据新增）。 |
| 写入 | 一个处理号，每个单据行一行 `9G` 贷方往来明细（`cVouchType = cCoVouchType` 为原单据，`cCode` 是原单据的应收科目），冲减单据余额，坏账准备余额减去本币合计。 |

### 坏账收回 {#bad-debt-recover}

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "action": "recover", "customer": "C900001",
 "receipt": "0000000123", "amount": 113.00}
```

```json 响应
{"ok": true, "acc": "801", "action": "recover", "cancel_no": "HZAR0000000000002", "style": "9H", "style_name": "坏账收回",
 "amount": 113.00, "amount_native": 113.00, "remain_before": 399.50, "remain_after": 512.50, "rows": []}
```

| 项 | 说明 |
| --- | --- |
| `receipt` | 该客户、该币种的收款单（`48`）单号，须唯一 |
| 收款单条件 | 未审核、未核销、**只有一行**应收款（`iType=0`，多行 409）、不是票据或网银生成、不受审批流锁定；已有往来明细时 409 |
| `amount` | 须等于收款单全部余额，否则 409「坏账收回金额须等于收款单金额 X」（整张收款单一起消耗，取消时整张复原） |
| 写入（一个事务） | 用 U8 收款单审核组件审核收款单（同 [`vouchers/verify`](receipts.md#verify)，审核日期是登录日期），再写一行 `9H` 借方往来明细挂在收款单上 |
| `9H` 行 | `cVouchType = cCoVouchType = 48`，登记日期为 `date`，科目取收款单行的应收科目 `cKm`；收款单余额清零，坏账准备余额加上本币金额 |
| 核对 | `9H` 借方与审核行贷方相抵，客户应收余额不变。提交前核对这张收款单上的往来明细（`iFlag<3`）借贷合计本币、原币都为 0，否则回滚 409 `u8_rejected`，消息带合计。不另建应收单。 |
| 制单 | 制单时一并回写收款单审核行和表头凭证号，U8 的制单列表不再列出这张收款单。 |

### 计提坏账准备 {#bad-debt-provision}

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "action": "provision"}
```

```json 响应
{"ok": true, "acc": "801", "action": "provision", "cancel_no": "HZAR0000000000003", "style": "9F", "style_name": "计提坏账",
 "amount": 20.00, "remain_before": 512.50, "remain_after": 532.50,
 "base": 10000.00, "rate": 5.0, "target": 532.50, "method_name": "应收余额百分比法", "rows": []}
```

按参数行的计提方法算应计坏账准备 `target`：

| `iJtStyle` | 方法 | 基数 `base` | `target` |
| --- | --- | --- | --- |
| 1 | 应收余额百分比 | 应收往来明细借贷差（`iFlag<3`，不含合同等业务类型） | `base × nJtRate` |
| 2 | 账龄分析 | 按坏账准备参数里的各账龄区间的应收余额（账套选项按收款条件的信用天数推算时同 U8） | Σ 区间余额 × 区间比率 |
| 3 | 销售收入百分比 | `date` 所在年度 1 月 1 日到 `date` 已审核、非期初、未作废的销售发票本币价税合计（`iNatMoney`） | `base × nJtRate` |

| 项 | 说明 |
| --- | --- |
| 方法 3 | 取数区间由本接口规定，与 U8 界面结果不一致时以 U8 为准 |
| 金额 | 本次计提 = `round(target − 当前余额, 2)`，可以为负（冲回）；为 0 时 409「本次计提金额为 0」。 |
| 写入 | 只更新该年度的参数行（`dJtDate`、`iRemainAmount` 与 `iJtAmount` 各加本次计提、`cProcStyle=9F`、`cCancelNo` 为本次处理号），不写往来明细。该年度没有参数行时 409（请先在 U8 客户端设置坏账准备参数）；直接转销法（`iJtStyle=4`）计提 409。 |
| 读取 | 计提没有往来明细，在 [`arap/process/list`](process.md#process-list) 里只出现在摘要项里（每个年度参数行一项，取最近一次计提）。 |

坏账发生、收回的往来明细行（`9G` / `9H`）出现在 `arap/process/list` 的明细里。取消条件见 [取消处理](process.md#process-cancel)，制单分录见 [处理制单](voucher.md#process-voucher)。

## 汇兑损益 {#exchange-gain}

按外币余额和调整汇率计算本币差额，登记汇兑损益（U8 应收（应付）款管理，处理方式 `9M`）。调整后本币 = 外币余额 × 调整汇率。

```op
POST arap/exchange_gain
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "currency": "美元", "rate": 7.0, "partners": ["C900001"]}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "date": "2026-09-30", "fiscal_year": 2026, "period": 9,
 "currency": "美元", "rate": 7.0, "rows": 2, "total": 12.50,
 "batches": [{"cancel_no": "SYRAR0000000000001", "partner": "C900001", "type": "26", "id": "0000000007", "lines": 2, "diff": 12.50}]}
```

| 字段 | 说明 |
| --- | --- |
| `flag` | 必填，`AR` 或 `AP`，也是登录子系统 |
| `currency` | 必填，外币名称，如「美元」；本位币 409 |
| `rate` | 调整汇率，大于 0、不超过 1000000、最多 10 位小数。省略取该期外币设置里的调整汇率，没有则 409「本期没有调整汇率」 |
| `partners` | 1 到 200 个客户（供应商）编码，不能重复；省略为全部 |
| `settle_cleared` | 缺省 `true`：原币已结清只剩本币尾差的单据一并结清 |

| 项 | 说明 |
| --- | --- |
| 处理号 | 每个（往来单位、单据）一个处理号 `SYRAR…` / `SYPAP…`，写往来明细，发票累计核销经 U8 的回写组件。登记日期就是登录日期 `date`，须在本系统未结账的期间内。 |
| 响应 | `rate`（使用的调整汇率）、`rows`（写入的明细行数）、`total`（本币差额合计）、`batches`（每个处理号的 `cancel_no`、`partner`、`type`、`id`、`lines`、`diff`；`diff` 是本币差额，借正贷负）。 |
| 错误 | 409 `state_mismatch`：币种不存在或是本位币、日期不在会计期间或早于启用日期、期间已结账、批次过多。核对不符回滚 409 `u8_rejected`。预演（`dry_run`）为 `rollback` 模式。 |
| 制单 | 用 [`arap/process/voucher`](voucher.md#process-voucher)，须给 `pl_code`（汇兑损益科目，本币末级未封存科目；U8 在制单界面选，接口不代选） |
| 权限 | 汇兑损益 `AR0507` / `AP0507`；数据权限按往来单位。 |

## 取消汇兑损益 {#exchange-gain-cancel}

取消已登记、未制单的汇兑损益。

```op
POST arap/exchange_gain/cancel
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "cancel_nos": ["SYRAR0000000000001"]}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "rows": 2, "total": 12.50,
 "batches": [{"cancel_no": "SYRAR0000000000001", "partner": "C900001", "type": "26", "id": "0000000007", "lines": 2, "diff": 12.50}]}
```

| 项 | 说明 |
| --- | --- |
| 参数 | `flag` 必填；`cancel_nos` 可选，1 到 200 个处理号（`SYRAR…` 用 `AR`、`SYPAP…` 用 `AP`），不能重复。省略时取消登记日期为登录日期 `date` 的全部未制单汇兑损益；这时响应带 `by_date`（按处理号取消时省略）。 |
| 执行与响应 | 在一个事务里加回余额、删掉明细行并核对。响应：`rows`（删掉的行数）、`batches`、`total`。 |
| 错误 | 404 `not_found`：处理号不存在或该日没有汇兑损益。409 `state_mismatch`：已制单（先用 [`arap/voucher/delete`](voucher.md#voucher-delete) 删凭证）、期间已结账、之后还有其他处理。核对不符回滚 409 `u8_rejected`。预演为 `rollback` 模式。 |
| 权限 | 「取消操作」`AR0807` / `AP0807`；数据权限按往来单位。 |

<details markdown="1"><summary>U8 实现</summary>

- 坏账发生 / 收回 / 计提共用处理号 `HZAR` + 13 位数字：`Ap_CancelNo` 的 `cType=HZ`、`cFlag=AR`，在桥的事务里取号。写入在请求的事务里执行，提交前核对。
- 坏账发生冲减单据余额：应收单 `Ap_Vouch.iRAmount*`；发票经 `#ap_SaleBillVouchHXdata` 和 U8 回写组件 `UpdateBillForAR`。坏账准备余额是参数表 `Ar_BadPara` 的 `iRemainAmount`。
- 坏账收回的收款单审核用 U8 收款单审核组件；取消时用 U8 收款单弃审组件。
- 汇兑损益取消由接口按 U8 界面执行的取消 SQL 写。

</details>

---
title: 往来报表
summary: 应收应付的余额、账龄、明细、核销记录、待制单清单，以及到期票据和客户信用。
---

往来报表只读数据库，不调用 U8 组件。`arap_balance`、`arap_aging`、`arap_detail` 共用同一数据口径：应收按客户、应付按供应商，不含应收票据和现金类记录，默认控制科目应收 `1122`、应付 `2202`。

翻页、金额精度和权限规则见 [报表通用参数](overview.md)。

## 往来余额 {#arap_balance}

按客户（应收）或供应商（应付）列出截至 `as_of` 的借方、贷方累计和余额。

```op
POST reports/arap_balance
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `side`、`as_of` | 回显：`ar` / `ap`；截止日期 |
| `items[].partner`、`items[].name` | 往来单位编码、名称 |
| `items[].debit`、`items[].credit` | 截至 `as_of` 的借方、贷方累计 |
| `items[].balance` | 余额。应收 = 借 − 贷，正数是客户欠我方；应付 = 贷 − 借，正数是我方欠供应商 |
| `next` | 下一页游标，见 [翻页](overview.md#paging) |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "as_of": "2026-09-30", "limit": 2}
```

```json 响应
{"ok": true, "side": "ar", "as_of": "2026-09-30", "items": [
  {"partner": "C900001", "name": "示例客户甲", "debit": 120000.00, "credit": 80000.00, "balance": 40000.00}
 ], "next": null}
```

- 按往来单位编码排序。
- `nonzero` 缺省 true，余额为 0 的单位不列。

**权限**：功能权限应收总账表 `AR060201_01` 或应收审核 `AR050104` 任一（应付 `AP060201_01` / `AP050104`）；数据权限按客户（应付为供应商）。

## 账龄分析 {#arap_aging}

按客户、业务员或两者，把截至 `as_of` 的余额分到账龄区间。

```op
POST reports/arap_aging
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `side`、`as_of` | 回显：`ar` / `ap`；截止日期 |
| `basis`、`group_by`、`buckets` | 回显口径。`buckets[]` 为 `{key, from, to}`：第一项 `not_due`（账龄 ≤ 0），其后每个区间一项（`key` 形如 `1-30`、`31-60`），最后一项没有上限（`91+`）；项数 = 请求的区间数 + 2 |
| `default_credit_days` | 请求给了才回显 |
| `items[].partner`、`items[].name` | `group_by=partner` 或 `partner_person` 的分组键 |
| `items[].person_code`、`items[].person_name`、`items[].person_source` | `group_by=person` 或 `partner_person` 的分组键。`person_source`：`document` 全部取自单据，`customer` / `vendor` 全部取自档案，`mixed` 两者都有。业务员为空的一组三项都是 null |
| `items[].balance` | 余额 = `aging` 合计 − `prepaid` |
| `items[].aging` | 与 `buckets` 一一对应的金额 |
| `items[].prepaid` | 未核销的预收或预付，正数 |
| `items[].overdue` | 仅 `basis=due`：`aging` 中除 `not_due` 外的合计 |
| `items[].max_overdue_days` | 最长逾期天数，无逾期未核销项时为 null |
| `items[].oldest_overdue_date` | 最长逾期那笔的起算日 `yyyy-MM-dd`：`basis=due` 为到期日，`basis=document` 为单据日期 |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "as_of": "2026-09-30",
 "basis": "due", "buckets": [30, 60, 90], "default_credit_days": 30}
```

```json 响应
{"ok": true, "side": "ar", "as_of": "2026-09-30", "basis": "due", "group_by": "partner", "default_credit_days": 30,
 "buckets": [{"key": "not_due", "from": null, "to": 0}, {"key": "1-30", "from": 1, "to": 30},
             {"key": "31-60", "from": 31, "to": 60}, {"key": "61-90", "from": 61, "to": 90},
             {"key": "91+", "from": 91, "to": null}],
 "items": [{"partner": "C900001", "name": "示例客户甲", "balance": 40000.00,
            "aging": [10000.00, 16000.00, 7000.00, 4000.00, 3000.00], "prepaid": 0.00, "overdue": 30000.00,
            "max_overdue_days": 120, "oldest_overdue_date": "2026-06-02"}],
 "next": null}
```

| 规则 | 说明 |
| --- | --- |
| 到期日（`basis=due`） | 取明细行的收款（付款）日期 |
| 到期日的推算 | 没有收款日期时：信用期不为 0 的取信用起算日（没有则单据日期）加信用期，不加 `default_credit_days`；信用期为 0 或空的取起算日加 `default_credit_days`，该值为 0 与不给相同 |
| 无信用期的客户（供应商） | 信用期为 0 且未填收款日期时，到期日落在单据日期，`overdue` 等于全部余额。此时用 `default_credit_days`（如 30）按统一账期算逾期 |
| 业务员 | 取原单据明细上的业务员（只看原单自己的行，核销行不用）；原单没有时取客户（供应商）档案的专管业务员；都没有时归入业务员为空的一组。未核销的收付款单本身就是原单，按自己的业务员归组 |
| 最长逾期 | 只算核销后净余额仍大于 0 的原单，按往来单位、原单类型、原单号合计，同号不同类型分开；不给单据号。若有 `others` / `totals`，这两项取成员最大值及该成员的 `oldest_overdue_date` |

- 排序按分组键，业务员为空的一组在最前。`after` 只能用同一 `group_by` 的上一页 `next`，混用 400。
- 账龄天数 = `as_of` − 起算日期。应收先把核销分摊回原单据再算账龄，应付按明细行算。坏账收回等处理行与其他行一样计入余额和账龄。
- 逾期是毛额：`overdue` 只合计单据逾期的部分，未核销收付款不冲抵，单列在 `prepaid`。一个单位可能 `overdue` 大于 0 而 `balance` 小于等于 0。
- 按业务员分组时，单据有业务员而收付款单没有的单位会拆成两行（业务员一行正的逾期，空业务员一行负的余额）。
- 不带 `overdue_only` 时各分组方式的 `balance`、`prepaid` 合计相同。`nonzero` 去掉余额和预收付都为 0 的行（区间内可能正负相抵），所以各区间和 `overdue` 的合计在不同分组下可能略有出入。
- 以下情形未在 U8 V18.0 上与客户端账龄表逐项核对：坏账收回行、下述业务员权限选项关闭时。

**权限**（功能权限，任一）：

| 报表 | 应收 | 应付 |
| --- | --- | --- |
| 账龄分析 | `AR060301` | `AP060301` |
| UAP 报表视图「查询:应收账龄分析」（应付同理） | `AR[__]bdfd5d21-763b-4d7b-a6ae-eb3abb026f91_001_01` | `AP[__]5d20e375-da98-4d59-a5a5-345d9123f2d0_002_01` |

**数据权限（客户、供应商）**：按明细的往来单位过滤，不看应收 / 应付选项的「启用客户（供应商）权限」开关，只要该对象受控就过滤。

**数据权限（业务员）**：仅在应收 / 应付选项「是否启用业务员权限」打开且人员受控时，按解析后的业务员过滤；没有业务员的单据放行。打开后按往来单位分组的金额也只含有权限的业务员的单据。选项关闭时 U8 账龄表可能比本报表多出行，不会少。

## 往来明细账 {#arap_detail}

按往来单位列出期初、区间内逐张单据的借贷发生额和滚动余额。

```op
POST reports/arap_detail
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `side`、`basis`、`date_from`、`date_to` | 回显查询条件 |
| `partners[].partner`、`partners[].name` | 往来单位 |
| `partners[].opening` | `date_from` 之前的余额 |
| `partners[].debit`、`partners[].credit` | 区间借贷合计 |
| `partners[].closing` | 期末余额，等于同一 `as_of`、同一科目条件下 `arap_balance` 的 `balance` |
| `items[].partner` | 往来单位编码 |
| `items[].date` | 口径日期 |
| `items[].reg_date`、`items[].doc_date` | 登记日期；单据日期（组内最早） |
| `items[].doc_type`、`items[].doc_type_name` | 单据类型代码及名称。应收 `26`/`27` 销售专用 / 普通发票、`R0` 应收单；应付 `01`/`02`/`03` 采购专用 / 普通 / 运费发票、`P0` 应付单；两边 `48` 收款单、`49` 付款单；其他为 null |
| `items[].doc_code` | 单号 |
| `items[].proc_style` | 处理方式 |
| `items[].co_doc_type`、`items[].co_doc_code` | 对方单据类型、单号 |
| `items[].digest` | 摘要 |
| `items[].account` | 科目。多个科目时为 null |
| `items[].dept`、`items[].person` | 部门、业务员 |
| `items[].debit`、`items[].credit` | 本行借方、贷方 |
| `items[].balance` | 滚动余额，方向同 `arap_balance` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "partner": "C900001",
 "date_from": "2026-09-01", "date_to": "2026-09-30"}
```

```json 响应
{"ok": true, "side": "ar", "basis": "register", "date_from": "2026-09-01", "date_to": "2026-09-30",
 "partners": [{"partner": "C900001", "name": "示例客户甲", "opening": 40000.00, "debit": 10000.00, "credit": 0.00, "closing": 50000.00}],
 "items": [{"partner": "C900001", "date": "2026-09-12", "reg_date": "2026-09-12", "doc_date": "2026-09-12",
            "doc_type": "26", "doc_type_name": "销售专用发票", "doc_code": "0000000123", "proc_style": null,
            "co_doc_type": null, "co_doc_code": null, "digest": "销售", "account": "1122", "dept": "D901",
            "person": "op001", "debit": 10000.00, "credit": 0.00, "balance": 50000.00}],
 "next": null}
```

- `partners` 按编码排序，每页都给全部单位；区间及之前都没有记录的单位不列。
- `items` 按往来单位、口径日期、登记顺序排序。一行是同一天、同一单据、同一处理方式、同一对方单据的明细合计（发票多行合成一行）。
- 滚动余额每个单位从 `opening` 起算，翻页后由服务按游标重算前面的发生额继续滚动。
- 不列核销行时，相邻两行的余额差可能不等于后一行的借贷。游标到本页最后一行之间被隐去的核销行多于 20000 行时 400，请缩小范围或设 `include_writeoff` 为 true。
- `basis` 只收 `register`，其他值 400。

**权限**：功能权限应收明细账 `AR060202_01`、对账单 `AR060203_01`、总账表 `AR060201_01` 任一（应付同理）；数据权限按客户（供应商），期初、合计和明细一致，没有权限的单位不出现。

## 核销记录 {#arap_writeoffs}

按核销号列出应收或应付的核销批次，用于查核销号、核对一次核销冲了哪些单据行，以及预判能否取消。

```op
POST reports/arap_writeoffs
flag: AR, AP
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `flag` | 回显 |
| `items[].cancel_no` | 核销号 |
| `items[].flag` | `AR` / `AP` |
| `items[].date` | 登记日期（核销日期） |
| `items[].year`、`items[].period` | 年度、期间。年度是登记日期所在的会计年度，与取消核销判断结账时用的一致 |
| `items[].partner`、`items[].currency`、`items[].operator` | 往来单位编码、币种名称、核销人 |
| `items[].receipt.type` | `ar_receipt` / `ap_payment`；应收一侧的付款单为 `ar_refund`，应付一侧的收款单为 `ap_refund` |
| `items[].receipt.vouch_type` | `48` / `49` |
| `items[].receipt.id`、`items[].receipt.code` | 收付款单 id（找不到为 null）、单号 |
| `items[].receipt.line_ids`、`items[].receipt.line_id` | 涉及的行 id 列表；只涉及一行时 `line_id` 为该行，否则 null |
| `items[].targets[].type` | `sale_invoice`、`ar_bill`、`purchase_invoice`、`ap_bill`；对方是另一张收付款单时 `ar_receipt` / `ap_payment` / `ar_refund` / `ap_refund`；其余为 null |
| `items[].targets[].vouch_type`、`id`、`line_id`、`code`、`amount` | 被核销单据的类型代码原值、id（找不到为 null）、行 id（应收应付单整单核销为 null）、单号、金额 |
| `items[].amount` | `targets` 的 `amount` 合计 |
| `items[].gl_voucher` | 是否已制单 |
| `items[].voucher` | 已制单时 `{id, sign, no, date}`，否则 null |
| `items[].cancellable` | 能否用 `arap/writeoff/cancel` 取消 |
| `items[].reason` | 不能取消时的原因，即取消核销会返回的原因；否则 null |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "partner": "C900001", "date_from": "2026-09-01", "limit": 20}
```

```json 响应
{"ok": true, "flag": "AR", "items": [
  {"cancel_no": "HXAR0000000001", "flag": "AR", "date": "2026-09-20", "year": 2026, "period": 9, "partner": "C900001",
   "currency": "人民币", "operator": "示例操作员",
   "receipt": {"type": "ar_receipt", "vouch_type": "48", "id": 1000123, "code": "0000000123", "line_ids": [5001], "line_id": 5001},
   "targets": [{"type": "sale_invoice", "vouch_type": "26", "id": 2000456, "line_id": 7001, "code": "0000000456", "amount": 10000.00}],
   "amount": 10000.00, "gl_voucher": false, "voucher": null, "cancellable": true, "reason": null}
 ], "next": null}
```

- 包括本服务 [`arap/writeoff`](../arap/writeoff.md) 和 U8 客户端做的核销。按登记日期降序、核销号降序。
- 找不到的收付款单或单据不报 404，结果为空。
- 金额是原币、两位小数：应收取被核销单据一侧的贷方减借方，应付取借方减贷方，与取消核销加回的金额相同。
- `cancellable` 与 `arap/writeoff/cancel` 用同一套判断，顺序和消息相同：
  - 超过 500 行、不是单张收付款单对单据的核销、已制单、涉及合同；
  - 币种或汇率不一致、跨期间、收付款单或单据不存在、采购发票被网络锁定；
  - 期间已结账、之后存在其他处理、应收侧账套有未审核的收款单。
- 判断不加锁，是查询时刻的快照；取消时服务在事务里带锁重查。

**权限**：功能权限应收核销明细表 `AR060107`、手工核销 `AR050201`、选择收款 `AR0503`、取消操作 `AR0807` 任一（应付 `AP060107`、`AP050201`、`AP0503`、`AP0807`）；数据权限按客户或供应商，越权的批次不列。

## 待制单清单 {#arap_pending_vouchers}

列出应收或应付已审核登记、还没有生成凭证的单据和处理批次，每行直接给出制单接口的入参。

```op
POST reports/arap_pending_vouchers
flag: AR, AP
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `flag`、`date_from`、`date_to` | 回显 |
| `counts` | 整个筛选范围内各类别的行数，只含请求的类别，与翻页无关 |
| `items[].class` | `bill`、`process`、`writeoff` |
| `items[].vouch_type`、`items[].proc_style` | 单据行给单据类型，批次行给处理类型，另一个为 null |
| `items[].kind`、`items[].id` | 单据行：`arap/voucher` 的 `type` 和 `id`。不支持制单的单据类型和批次行为 null |
| `items[].cancel_no` | 批次行的处理号，放进 `arap/process/voucher` 的 `cancel_nos`；单据行为 null |
| `items[].code` | 单号或处理号 |
| `items[].partner` | 往来单位编码；涉及多个时为 null |
| `items[].reg_date`、`items[].period` | 登记日期、期间（计提坏账为计提月份） |
| `items[].amount` | 本币，两位小数。取法见下 |
| `items[].voucherable` | 能否用本服务制单 |
| `items[].route` | 能时为 [`arap/voucher`](../arap/voucher.md) 或 [`arap/process/voucher`](../arap/process.md)，不能时 null |
| `items[].reason` | 不能制单的原因，能时 null |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "date_from": "2026-09-01", "date_to": "2026-09-30", "kind": "bill"}
```

```json 响应
{"ok": true, "flag": "AR", "date_from": "2026-09-01", "date_to": "2026-09-30", "counts": {"bill": 1},
 "items": [{"class": "bill", "vouch_type": "26", "proc_style": null, "kind": "sale_invoice", "id": 2000456,
            "cancel_no": null, "code": "0000000456", "partner": "C900001", "reg_date": "2026-09-12", "period": 9,
            "amount": 10000.00, "voucherable": true, "route": "arap/voucher", "reason": null}],
 "next": null}
```

**单据类型对应**（只列审核登记、期间大于 0 的单据）：

| 侧 | 单据类型代码 → `kind` |
| --- | --- |
| 应收 | 销售发票 `26` / `27` → `sale_invoice`；应收单 `R0` → `ar_bill`；收款单 `48` → `ar_receipt`；退款 `49` → `ar_refund` |
| 应付 | 采购发票 `01` / `02` / `03` → `purchase_invoice`；应付单 `P0` → `ap_bill`；付款单 `49` → `ap_payment`；退款 `48` → `ap_refund` |

**`amount` 的取法**：

- 单据按自身方向记：红字为负，收付款单、退款单按单据金额记正数。
- 批次取借方、贷方两列正数合计中较大的一个（全为负数时取负数合计）。
- 汇兑损益批次是往来余额调整额（应收借减贷、应付贷减借）；计提坏账是计提额。

**不能制单的情况**：

- 单据范围：
  - 单据类型、处理类型或处理号不在两个制单接口范围内；
  - 账套关闭核销制单选项（`bHXNeedZd`）时的核销批次；
  - 只对测试账套开放的处理（汇兑损益、坏账处理、应付票据）。
- 单据状态：
  - 缺少有效汇率的外币单据；汇兑损益、核销（`9P`）、坏账（`9G`）以外的外币处理批次；
  - 非测试账套上的现结发票；已用于坏账收回的收款单；部分行已制单。
- 期间与数据：
  - 登记期间应收（应付）已结账；
  - 计提坏账金额为 0 或参数行异常；
  - 票据处理记录缺失或不完整（含有贴现利息、没有银行科目）等。

判断与制单接口读单据时的检查一致，只读不加锁，是查询时刻的快照。

- 单据按未制单明细中最早的登记日期归入区间，`reg_date`、`amount` 按整张单据的未制单明细计算，同一单据不会在两个不重叠的区间重复出现。
- 按登记日期、类别（单据、处理、核销）、单据类型与单号（批次是批次号与处理类型）升序。
- 处理批次按处理号前缀归应收或应付一侧：应收冲应付在 `flag=AR`，应付冲应收在 `flag=AP`。
- `partner` 过滤时，整张单据（整批）里有该单位就列出，金额仍是整张的；此时不列计提坏账。
- `voucherable` 不检查制单日期：`voucher_date`（缺省单据日期或最晚的处理日期）须在登录年度内，该期间总账和应收（应付）未结账。
- 分录的科目、辅助核算、现金流量项目、凭证类别和重复凭证检查在制单时进行；汇兑损益制单另需 `pl_code`。

**权限**：功能权限应收生成凭证列表查询 `AR0402`（应付 `AP0402`）；数据权限按客户或供应商，部门、业务员有值时一并检查，整张单据（整批）在本侧往来明细上的行都有权限才列出和计数。

## 到期票据 {#notes_due}

列出到期日落在一段日期内的应收票据或应付票据，用于看哪天有多少票据到期。

```op
POST reports/notes_due
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `side`、`expire_from`、`expire_to`、`open_only` | 回显 |
| `as_of` | 登录日期 |
| `items[].code` | 票据号 |
| `items[].note_type` | 结算方式名称，如银行承兑；期初票据为 null |
| `items[].partner_code`、`items[].partner_name` | 往来单位。多数应收票据没有编码，只有票据上的单位名称：此时 `partner_code` 为 null，`partner_name` 取票据上的名称 |
| `items[].sign_date`、`items[].expire_date` | 签发日期、到期日期 |
| `items[].amount`、`items[].remainder` | 本币金额、未处理余额 |
| `items[].status` | `open`、`discounted`、`endorsed`、`returned`、`settled` |
| `items[].days_to_due` | 到期日 − 登录日期，已过期为负 |
| `count`、`truncated` | 返回行数；超过 `limit` 时 `truncated` 为 true |
| `totals` | `{count, amount, remainder}`，覆盖全部符合条件的票据，不受 `limit` 影响 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "expire_from": "2026-10-01", "expire_to": "2026-10-31"}
```

```json 响应
{"ok": true, "side": "ar", "expire_from": "2026-10-01", "expire_to": "2026-10-31", "open_only": true, "as_of": "2026-09-27",
 "items": [{"code": "0000000123", "note_type": "银行承兑", "partner_code": "C900001", "partner_name": "示例客户甲",
            "sign_date": "2026-04-01", "expire_date": "2026-10-01", "amount": 50000.00, "remainder": 50000.00,
            "status": "open", "days_to_due": 4}],
 "count": 1, "truncated": false, "totals": {"count": 1, "amount": 50000.00, "remainder": 50000.00}}
```

- 按到期日、票据号排序。
- `status`：余额不为 0 是 `open`（部分背书、贴现后还有余额的也是）。余额为 0 时按最近一次处理定：贴现 `discounted`、背书 `endorsed`、退回 `returned`，其余（结算或没有处理记录）`settled`。
- 往来单位编码为空的票据不会匹配 `partner` 过滤。
- 票据没有审核状态，期初票据照列。

**权限**：功能权限应收 `AR212013`、`AR2231` 任一（`side=ap` 为 `AP212013`、`AP2231`）；数据权限按往来单位（可空）。

## 客户信用 {#customer_credit}

列出客户的信用额度、信用期限、信用等级和各项信用占用。

```op
POST reports/customer_credit
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `credit_control` | 销售选项「是否有客户信用额度控制」 |
| `check_point` | 信用检查点：`save`（保存）/ `verify`（审核） |
| `balance_table` | 是否按「信用余额控制用余额表」口径 |
| `ar_enabled` | 应收款管理是否已启用 |
| `formula` | 额度检查公式各项是否打开：`order`、`dispatch`、`invoice`、`ar`、`expense`、`contract`、`export_order`、`export_consignment`、`export_invoice` |
| `unsupported` | 公式里打开、但本报表不计算的项（合同结算单和出口单据） |
| `items[].code`、`items[].name` | 客户编码、名称 |
| `items[].controlled` | 是否受信用额度控制 |
| `items[].credit_line`、`items[].credit_days`、`items[].credit_days_controlled`、`items[].credit_grade` | 信用额度、信用期限天数、期限是否受控、信用等级 |
| `items[].credit_company` | 信用单位 |
| `items[].order`、`dispatch`、`invoice`、`ar`、`expense` | 五项占用，见下表（本币价税合计） |
| `items[].used` | 公式里打开的项之和，`ar` 另要求应收已启用 |
| `items[].available` | 受控客户为 `credit_line − used`，否则 null |
| `next` | 下一页游标 |

| 占用项 | 内容 |
| --- | --- |
| `order` | 未执行完的销售订单：未关闭行按未发货数量（直运销售按未开票）折算，数量为 0 的行按金额 |
| `dispatch` | 未开票的发货单：需开票、未结算完的行扣掉已开票和退货 |
| `invoice` | 销售已开、应收未审核的销售发票（扣现结） |
| `ar` | 应收账款余额 |
| `expense` | 代垫费用单 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "customer": ["C900001"]}
```

```json 响应
{"ok": true, "credit_control": true, "check_point": "save", "balance_table": true, "ar_enabled": true,
 "formula": {"order": true, "dispatch": true, "invoice": true, "ar": true, "expense": false, "contract": false,
             "export_order": false, "export_consignment": false, "export_invoice": false},
 "unsupported": [],
 "items": [{"code": "C900001", "name": "示例客户甲", "controlled": true, "credit_line": 200000.00, "credit_days": 30,
            "credit_days_controlled": false, "credit_grade": "A", "credit_company": "C900001",
            "order": 30000.00, "dispatch": 10000.00, "invoice": 0.00, "ar": 40000.00, "expense": 0.00,
            "used": 80000.00, "available": 120000.00}],
 "next": null}
```

- 信用检查点为「保存」时各项都含未审核单据；为「审核」时只含已审核的，订单和发货单改用 U8 的已审核累计列。
- 订单一项按「信用余额控制用余额表」打开时的口径；关闭时的 U8 算法未覆盖。
- U8 的信用检查按信用单位合并同一 `credit_company` 下全部客户的占用；本报表按客户逐个列出，需要时自行相加。
- 本报表是实时口径。经 `vouchers/create` 保存销售订单时的信用检查（超额 409「信用检查不通过」）依赖信用余额表：
  - 余额表未重算时，U8 只拿本单金额与额度比较，不计已有的未开票发货单，两者结果会不一致。
- 未在 U8 V18.0 上与客户端「信用余额表」逐项核对。

**权限**：功能权限信用余额表 `SA040410_01`；数据权限按客户。

<details markdown="1"><summary>U8 实现</summary>

**arap_balance、arap_detail、arap_aging**：数据源为应收明细 `Ar_Detail` / 应付明细 `Ap_Detail`，日期口径为登记日期；桥登录子系统按 `side` 取 AR 或 AP。

**arap_aging**

- 到期日取明细行的收款（付款）日期 `dGatheringDate`。没有时：
  - 信用期 `iCreditPeriod` 不为 0：信用起算日 `dCreditStart`（没有取单据日期）加信用期。
  - 信用期为 0 或空：起算日加 `default_credit_days`。
- 业务员取原单据明细上的 `cPerson`，原单没有时取客户档案专管业务员 `cCusPPerson`（供应商 `cVenPPerson`）。
- 业务员权限开关为 `AccInformation.PersonAuthCtrl`。
- 坏账收回行的处理方式 `cProcStyle=9H`。

**arap_detail**

- 核销行 `cProcStyle=9P`。
- `doc_type` 取 `cVouchType`。
- 登录子系统按 `side` 为 AR 或 AP。

**arap_writeoffs**

- 核销号为 `Ar_Detail` / `Ap_Detail` 的 `cCancelNo`，`cProcStyle=9P`，前缀 `HXAR` / `HXAP`。
- 收付款单 id 为 `Ap_CloseBill.iID`，行 id 取自自身冲减行的 `iCoClosesID`（`Ap_CloseBills.ID`）。
- 过滤字段对应：`partner` → `cDwCode`；`receipt_code` → `cVouchID`；`target_code` → `cCoVouchID`（不含收付款单自身的冲减行）；日期 → `dRegDate`；期间 → `iPeriod`。
- 年度在 `UFSYSTEM..UA_Period` 上按登记日期查，找不到取日期的年份。
- `target.id` 为 `SBVID`、`PBVID` 或 `Ap_Vouch.Auto_ID`；`targets[].line_id` 为发票行 `iBVid`；`vouch_type` 为 `cCoVouchType` 原值。
- 核销人 `cOperator`（U8 里是姓名）。凭证取自 `cPZid`、`cGLSign`、`iGLno_id`、`dPZDate`。
- 应收金额取 `iCAmount_f`，应付取 `iDAmount_f`。
- 登录子系统按 `flag` 为 AR 或 AP。


**arap_pending_vouchers**

- 未制单按往来明细 `cPZid` 为空（NULL）认定。
- 数据权限取 `cDwCode`、部门、业务员。
- 登录子系统按 `flag` 为 AR 或 AP。

**notes_due**

- 来源是票据表 `AP_Note`（`cFlag` 分 AR / AP），金额取本币列 `iAmount_Local`、`iRAmount_Local`。
- 状态取最近一次处理记录（`AP_Note_Sub`，按处理日期、主键取最后一条）：贴现 `9D`、背书 `9E`、退回 `9C`、结算 `9A`。
- 往来单位编码列 `cDwCode`；登录子系统按 `side` 为 AR 或 AP。

**customer_credit**

- 口径与 U8 信用余额表一致（`Sa_saleCreReport` 及 `CreditSoForReport`、`CreditDLForReport`、`CreditBillForReport`、视图 `Ap_CreditDetail`）。
- `ar` 取应收明细 `iFlag<2`，检查点为保存时另加未审核的应收单、收款单。
- 检查点为销售选项 `bCrCheckWhen`，审核时订单和发货单用已审核累计列（`fVeriDispQty`、`fVeriBillQty` 等）；余额表选项为 `bUseBanlaceTable`；公式为 `cCrCheckFunction`。
- 档案列：`bCredit`（受控）、`iCusCreLine`（额度）、`iCusCreDate`（期限）、`bCreditDate`（期限受控）、`cCusCreGrade`（等级）。
- 余额表为 `SA_CreditSum`。
- 登录子系统 SA。

</details>

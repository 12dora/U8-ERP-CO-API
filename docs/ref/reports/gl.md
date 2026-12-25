---
title: 总账与资金报表
summary: 科目余额表、明细账、日记账、资金日报、收付款汇总、现金流量和期初余额。
---

本页报表读总账、出纳和收付款数据，只读。通用的会计期间、翻页、金额和权限规则见 [报表通用参数](overview.md)。

金额为本币，两位小数；余额按方向拆成借方、贷方两列，方向字段取 `借`、`贷`、`平`（见 [金额与余额方向](overview.md#amounts)）。缺省只含已记账凭证，作废凭证始终不计。

## 科目余额表 {#gl_balance}

按科目列出期初、本期、本年累计和期末的借贷金额。

```op
POST reports/gl_balance
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "period_from", "period_to", "include_unposted", "items", "next"}`，其中 `fiscal_year`、`period_from`、`period_to`、`include_unposted` 回显查询条件。

`items` 按科目编码排序，每项：

| 列 | 含义 |
| --- | --- |
| `code`、`name`、`grade` | 科目编码、名称、级次 |
| `leaf` | 是否末级科目 |
| `class` | 科目类型 |
| `natural_dir` | 科目性质，`借` 或 `贷` |
| `open_dir`、`open_debit`、`open_credit` | 期初方向和借贷金额 |
| `period_debit`、`period_credit` | 本期借方、贷方发生额 |
| `ytd_debit`、`ytd_credit` | 本年累计借方、贷方 |
| `close_dir`、`close_debit`、`close_credit` | 期末方向和借贷金额 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "period_from": 1, "period_to": 3, "code_prefix": "1002", "nonzero": true}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 1, "period_to": 3, "include_unposted": false, "items": [
  {"code": "1002", "name": "银行存款", "grade": 1, "leaf": false, "class": "资产", "natural_dir": "借",
   "open_dir": "借", "open_debit": 50000.00, "open_credit": 0, "period_debit": 12000.00, "period_credit": 8000.00,
   "ytd_debit": 12000.00, "ytd_credit": 8000.00, "close_dir": "借", "close_debit": 54000.00, "close_credit": 0}],
 "next": null}
```

- 期初是 `period_from` 月初，期末是 `period_to` 月末（期末 = 期初 + 本期借 − 本期贷），累计是 1 月到 `period_to`。
- 上级科目已含下级，不要跨级相加。

**权限**：功能权限 `GL030301`、`GL0305`、`GL030101` 任一；数据权限按科目，仅在总账选项「明细账查询权限控制到科目」打开时生效。

## 辅助核算余额表 {#gl_aux_balance}

按科目和辅助项（客户、供应商、部门、个人、项目）列出期初、本期、累计和期末。

```op
POST reports/gl_aux_balance
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "dim", "period_from", "period_to", "items", "next"}`，`dim` 与期间回显查询条件。`items` 按科目、项目大类、维度编码排序，每项：

| 列 | 含义 |
| --- | --- |
| `code`、`name` | 科目编码、名称 |
| `dim_code`、`dim_name` | 辅助项编码、名称 |
| `project_class` | 项目大类（仅 `dim=project`） |
| 其余列 | 期初、本期、累计、期末的借贷列，同 [`gl_balance`](#gl_balance) |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "dim": "customer", "period_from": 1, "period_to": 3, "code_prefix": "1122"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "dim": "customer", "period_from": 1, "period_to": 3, "items": [
  {"code": "1122", "name": "应收账款", "dim_code": "C900001", "dim_name": "客户甲", "project_class": null,
   "open_dir": "借", "open_debit": 1000.00, "open_credit": 0, "period_debit": 500.00, "period_credit": 200.00,
   "ytd_debit": 500.00, "ytd_credit": 200.00, "close_dir": "借", "close_debit": 1300.00, "close_credit": 0}],
 "next": null}
```

- 只含已记账凭证，没有 `include_unposted`。
- 项目的 `dim_name` 为 `null`（项目名称分散在各大类的表里）；编码已不存在时也为 `null`。

**权限**：功能权限 `GL030301`、`GL0305` 任一；数据权限按分录上的科目与各辅助项过滤。

## 科目明细账 {#gl_detail}

列出科目在期间或日期区间内的期初、逐条凭证分录和滚动余额。

```op
POST reports/gl_detail
```

<!-- params -->

**输出**：顶层字段：

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`code`、`name`、`leaf` | 年度、科目编码、名称、是否末级 |
| `include_sub`、`include_unposted` | 回显查询条件 |
| `period_from`、`period_to` | 期间；按日期查询时是日期所在月份 |
| `date_from`、`date_to` | 日期；按期间查询时为 `null` |
| `open_dir`、`open_debit`、`open_credit` | 整个区间的期初（每页相同） |
| `total_debit`、`total_credit` | 整个区间的借贷合计（每页相同） |
| `close_dir`、`close_debit`、`close_credit` | 整个区间的期末（每页相同） |
| `items`、`next` | 分录与翻页游标 |

`items` 按期间、日期、凭证类别、凭证号、分录号排序，列名同 `gl/vouchers/load` 的分录：

| 列 | 含义 |
| --- | --- |
| `period`、`date` | 期间、制单日期 |
| `sign`、`no`、`entry` | 凭证类别字、凭证号、分录号 |
| `digest` | 摘要 |
| `account`、`account_name` | 分录科目 |
| `debit`、`credit` | 借方、贷方金额 |
| `posted` | 是否已记账 |
| `dept`、`person`、`customer`、`supplier`、`item_class`、`item` | 辅助项 |
| `dir`、`balance` | 滚动余额方向和金额（绝对值），翻页后接续 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "1002", "period_from": 1, "period_to": 1, "limit": 100}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "code": "1002", "name": "银行存款", "leaf": true, "include_sub": true,
 "include_unposted": false, "period_from": 1, "period_to": 1, "date_from": null, "date_to": null,
 "open_dir": "借", "open_debit": 50000.00, "open_credit": 0, "total_debit": 12000.00, "total_credit": 0,
 "close_dir": "借", "close_debit": 62000.00, "close_credit": 0,
 "items": [{"period": 1, "date": "2026-01-05", "sign": "记", "no": 1, "entry": 1, "digest": "收货款",
   "account": "1002", "account_name": "银行存款", "debit": 12000.00, "credit": 0, "posted": true,
   "dept": null, "person": null, "customer": "C900001", "supplier": null, "item_class": null, "item": null,
   "dir": "借", "balance": 62000.00}], "next": null}
```

- 期间（`period_from`、`period_to`）与日期（`date_from`、`date_to`）二选一；用日期时两个都要给，且在同一年度。
- 期初规则同 `gl_balance`：按末级科目合计，不带辅助核算的取科目总账，带辅助核算的取辅助总账，所以辅助项条件对期初同样生效。
- 按日期查询时，起始期间里 `date_from` 之前的凭证也计入期初。
- 不带辅助项条件、按期间查询时，期初、合计、期末与同期 `gl_balance` 的该科目一致。
- 科目在该年度不存在：`404 not_found`。

**权限**：功能权限 `GL0305`；数据权限：凭证分录和辅助总账按科目与各辅助项过滤，科目总账只按科目过滤；科目只在总账选项「明细账查询权限控制到科目」打开时受控。

## 银行日记账 {#bank_diary}

列出银行科目的分录、期初、区间借贷合计、期末和逐行余额。

```op
POST reports/bank_diary
```

<!-- params -->

**输出**：顶层字段：

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`code`、`include_sub`、`include_unposted`、`cashier_signed_only`、`include_adjust` | 回显查询条件 |
| `period_from`、`period_to`、`date_from`、`date_to` | 回显期间；按日期查询时 `period_*` 是日期所在月份，按期间查询时 `date_*` 为 `null` |
| `name`、`leaf` | 科目名称、是否末级 |
| `open_dir`、`open_debit`、`open_credit` | 全部科目合计的期初 |
| `total_debit`、`total_credit`、`line_count` | 全部科目的借贷合计和分录数 |
| `close_dir`、`close_debit`、`close_credit` | 全部科目合计的期末 |
| `accounts[]` | 本次查询的末级科目（按编码），每页都给全部：`code`、`name`、`currency`、期初、借贷合计、期末、`line_count` |
| `items[]`、`next` | 分录与翻页游标 |

以上合计均为整个区间的，每页相同。`items` 按科目、期间、日期、凭证类别、凭证号、分录号排序：

| 列 | 含义 |
| --- | --- |
| `period`、`date`、`sign`、`no`、`entry` | 期间、日期、凭证类别字、凭证号、分录号 |
| `account`、`account_name`、`digest` | 科目、摘要 |
| `debit`、`credit` | 借方、贷方金额 |
| `dir`、`balance` | 本科目的滚动余额：换科目时从该科目期初起算，翻页后接续 |
| `posted` | 是否已记账 |
| `settle`、`settle_name` | 结算方式编码、名称 |
| `ticket_no`、`ticket_date` | 票据号、票据日期 |
| `contra` | 对方科目 |
| `cashier` | 出纳签字人 |
| `currency`、`debit_fc`、`credit_fc`、`rate` | 币种、外币借贷、汇率；科目未设币种时为 `null` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "1002", "date_from": "2026-01-01", "date_to": "2026-01-31"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "code": "1002", "include_sub": true, "include_unposted": false,
 "cashier_signed_only": false, "include_adjust": false, "period_from": 1, "period_to": 1,
 "date_from": "2026-01-01", "date_to": "2026-01-31", "name": "银行存款", "leaf": true,
 "open_dir": "借", "open_debit": 50000.00, "open_credit": 0, "total_debit": 12000.00, "total_credit": 0,
 "close_dir": "借", "close_debit": 62000.00, "close_credit": 0, "line_count": 1,
 "accounts": [{"code": "1002", "name": "银行存款", "currency": null, "open_dir": "借", "open_debit": 50000.00,
   "open_credit": 0, "total_debit": 12000.00, "total_credit": 0, "close_dir": "借", "close_debit": 62000.00,
   "close_credit": 0, "line_count": 1}],
 "items": [{"period": 1, "date": "2026-01-05", "sign": "记", "no": 1, "entry": 1, "account": "1002",
   "account_name": "银行存款", "digest": "收货款", "debit": 12000.00, "credit": 0, "dir": "借", "balance": 62000.00,
   "posted": true, "settle": "2", "settle_name": "转账支票", "ticket_no": "0000000123", "ticket_date": "2026-01-05",
   "contra": "1122", "cashier": "op001", "currency": null, "debit_fc": null, "credit_fc": null, "rate": null}],
 "next": null}
```

- 科目按科目档案里的银行、现金属性认定，与编码无关：`bank_diary` 查银行科目，`cash_diary` 查现金科目。
- `code` 在该年度不存在、或没有所需属性：`400 bad_request`（`field` 为 `code`）。`include_sub=false` 时 `code` 须是末级科目，否则 400。
- 只返回分录，不返回日小计、月计、累计行。
- `cashier_signed_only` 为 true 时合计和余额按列出的分录累计，期初不受影响。
- `include_adjust` 为 true 时期间大于 12 的记录计入合计和余额，期末余额会与总账余额不同。
- 期初规则同 [`gl_detail`](#gl_detail)。同一末级科目、同一区间和记账范围下（不用 `cashier_signed_only`、`include_adjust`），期初、合计、期末和分录与 `gl_detail` 一致。
- 科目受控时，以下情形返回 `403 no_permission`，科目是否存在、名称和属性都不返回：
  - 操作员对 `code` 没有权限；且
  - `include_sub` 为 true 时，对其下带该属性的末级科目也都没有权限。

**权限**：功能权限 `GL040301`；数据权限同 [`gl_detail`](#gl_detail)；字段权限不遮蔽。

## 现金日记账 {#cash_diary}

列出现金科目的分录、期初、区间借贷合计、期末和逐行余额。

```op
POST reports/cash_diary
```

<!-- params -->

参数、响应同 [`bank_diary`](#bank_diary)，只是查现金科目。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "1001", "period_from": 1, "period_to": 1, "cashier_signed_only": true}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "code": "1001", "include_sub": true, "include_unposted": false,
 "cashier_signed_only": true, "include_adjust": false, "period_from": 1, "period_to": 1,
 "date_from": null, "date_to": null, "name": "库存现金", "leaf": true,
 "open_dir": "借", "open_debit": 800.00, "open_credit": 0, "total_debit": 0, "total_credit": 200.00,
 "close_dir": "借", "close_debit": 600.00, "close_credit": 0, "line_count": 1,
 "accounts": [{"code": "1001", "name": "库存现金", "currency": null, "open_dir": "借", "open_debit": 800.00,
   "open_credit": 0, "total_debit": 0, "total_credit": 200.00, "close_dir": "借", "close_debit": 600.00,
   "close_credit": 0, "line_count": 1}],
 "items": [{"period": 1, "date": "2026-01-08", "sign": "记", "no": 3, "entry": 1, "account": "1001",
   "account_name": "库存现金", "digest": "备用金", "debit": 0, "credit": 200.00, "dir": "借", "balance": 600.00,
   "posted": true, "settle": null, "settle_name": null, "ticket_no": null, "ticket_date": null,
   "contra": "6602", "cashier": "op001", "currency": null, "debit_fc": null, "credit_fc": null, "rate": null}],
 "next": null}
```

**权限**：功能权限 `GL040101`；数据权限同 [`gl_detail`](#gl_detail)；字段权限不遮蔽。

## 资金日报 {#funds_daily}

列出一个日期各现金、银行科目的昨日余额、当日借贷发生额、余额和借贷笔数。

```op
POST reports/funds_daily
```

<!-- params -->

**输出**：`{"ok", "date", "fiscal_year", "period", "include_unposted", "kind", "grade_from", "grade_to", "activity", "count", "totals", "items"}`。`items` 按编码排序：

| 列 | 含义 |
| --- | --- |
| `code`、`name`、`grade`、`leaf` | 科目编码、名称、级次、是否末级 |
| `bank`、`cash` | 银行属性、现金属性 |
| `currency` | 币种 |
| `opening`、`debit`、`credit`、`closing` | 报表日期之前的余额、当日借方、贷方、期末余额 |
| `debit_count`、`credit_count` | 当日借方、贷方不为 0 的分录条数 |
| `opening_fc`、`debit_fc`、`credit_fc`、`closing_fc` | 设了币种的科目的外币金额，其他科目为 `null` |

`totals` 含 `opening`、`debit`、`credit`、`closing`、`debit_count`、`credit_count`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-31", "kind": "bank"}
```

```json 响应
{"ok": true, "date": "2026-01-31", "fiscal_year": 2026, "period": 1, "include_unposted": false, "kind": "bank",
 "grade_from": 1, "grade_to": 9, "activity": "moved", "count": 1,
 "totals": {"opening": 50000.00, "debit": 12000.00, "credit": 8000.00, "closing": 54000.00, "debit_count": 1, "credit_count": 1},
 "items": [{"code": "100201", "name": "银行存款-甲行", "grade": 2, "leaf": true, "bank": true, "cash": false,
   "currency": null, "opening": 50000.00, "debit": 12000.00, "credit": 8000.00, "closing": 54000.00,
   "debit_count": 1, "credit_count": 1, "opening_fc": null, "debit_fc": null, "credit_fc": null, "closing_fc": null}]}
```

- 报表日期用 `date` 传，必填，同时作为登录日期；年度和期间取自这一天。不带 `fiscal_year`，不分页。
- 余额借方为正、贷方为负；`opening` 是报表日期之前的余额，`debit`、`credit` 是当日发生额，`closing = opening + debit − credit`。
- 非末级科目由其下级末级科目汇总；`totals` 只合计末级科目，不受级次和 `activity` 影响。
- `activity=moved` 的「当日有发生」指本币、外币发生额或笔数任一不为 0；`nonzero` 另含本币或外币有余额的科目。
- 笔数分别是当日借方、贷方不为 0 的分录条数；标错凭证的分录计入金额、不计笔数，与 U8 资金日报一致。
- 结果超过 2000 行返回 `400 bad_request`，用 `grade_from`、`grade_to` 缩小级次。

**权限**：功能权限 `GL040501`；数据权限同 [`gl_detail`](#gl_detail)，受限时上级科目只汇总可查询的分录和科目；字段权限不遮蔽。

## 收付款汇总 {#receipts_payments}

按日、月、往来单位、业务员、部门、结算方式汇总收款单（应收）或付款单（应付）及其退款。

```op
POST reports/receipts_payments
```

<!-- params -->

**输出**：`{"ok", "side", "date_from", "date_to", "group_by", "include_unverified", "order", "items", "count", "truncated", "totals"}`。

- `order` 是截取 `limit` 时的排序依据：`amount`；字段权限遮蔽金额时为 `docs`（按单据数排序）。
- `items` 每项先是分组键（按 `group_by` 的顺序），再是度量：

| 列 | 含义 |
| --- | --- |
| `date`、`month` | 日（`yyyy-MM-dd`）、月（`yyyy-MM`） |
| `partner_code`、`partner_name` | 往来单位 |
| `person_code`、`person_name` | 业务员 |
| `dept_code`、`dept_name` | 部门 |
| `settle_code`、`settle_name` | 结算方式 |
| `docs` | 单据数（收付款单和退款单都计） |
| `amount` | 收款或付款合计，正数 |
| `refund_amount` | 退款合计，正数 |
| `net_amount` | `amount − refund_amount` |

`totals` 为 `{docs, amount, refund_amount, net_amount}`，没有符合条件的单据时全为 0。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "side": "ar", "date_from": "2026-01-01", "date_to": "2026-01-31", "group_by": ["partner"]}
```

```json 响应
{"ok": true, "side": "ar", "date_from": "2026-01-01", "date_to": "2026-01-31", "group_by": ["partner"],
 "include_unverified": false, "order": "amount", "count": 1, "truncated": false,
 "items": [{"partner_code": "C900001", "partner_name": "客户甲", "docs": 2, "amount": 12000.00, "refund_amount": 500.00, "net_amount": 11500.00}],
 "totals": {"docs": 2, "amount": 12000.00, "refund_amount": 500.00, "net_amount": 11500.00}}
```

- 金额取本币，日期取单据日期；期初单据不算。名称取各自档案：编码没填时编码和名称都是 `null`，档案已删时只有名称为 `null`。
- 只有退款的分组 `amount` 为 0。
- 排序：先按 `amount` 从大到小（同额按分组键）截断到 `limit`，再排输出顺序。
  - `group_by` 含 `day` 或 `month` 时按日期（按 `group_by` 里的先后），同日期按 `amount` 从大到小。
  - 否则按 `amount` 从大到小。

**权限**：

- 功能权限：收款单查询 `AR0601031`（`side=ap` 为付款单查询 `AP0601031`）。
- 数据权限：往来单位（必需）、部门（可空）、业务员（可空），加在单据表头。
- 字段权限生效。

## 现金流量统计 {#cash_flow}

按现金流量项目汇总凭证上指定的现金流量（直接法），分会计期间。

```op
POST reports/cash_flow
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "period_from", "period_to", "include_unposted", "items", "unassigned"}`。`items` 按项目编码排序，只列范围内有数据的项目：

| 列 | 含义 |
| --- | --- |
| `code`、`name` | 现金流量项目 |
| `class_code`、`class_name` | 一级分类：经营活动、投资活动、筹资活动、汇率变动、现金及现金等价物 |
| `direction` | `in` 流入类、`out` 流出类；项目不在档案里时为 `null` |
| `amount` | 各期之和 |
| `periods` | `{"1": 金额, …}`，范围内每个期间一项，无数据的期间为 0 |

`unassigned` 为 `{vouchers, amount}`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 1, "period_to": 2}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 1, "period_to": 2, "include_unposted": false,
 "items": [{"code": "01", "name": "销售商品收到的现金", "class_code": "1", "class_name": "经营活动", "direction": "in",
   "amount": 12000.00, "periods": {"1": 12000.00, "2": 0}}],
 "unassigned": {"vouchers": 0, "amount": 0}}
```

- 项目挂在对方科目分录上：流入类金额 = 贷方 − 借方，流出类 = 借方 − 贷方；项目不在档案里时按贷方 − 借方。正常收入、支出都是正数，冲销、红字和汇兑调整为负。
- 只汇总凭证上已指定的项目，不推算「现金及现金等价物净增加额」，也不按流入、流出分类小计；需要时按 `class_code`、`direction` 自行相加。
- `unassigned`：范围内现金和银行科目分录借贷净额不为 0、却没指定任何现金流量项目的凭证。
  - `vouchers` 是张数，`amount` 是每张凭证净额的绝对值之和；这些科目之间互转（净额为 0）的不计。
  - 现金和银行科目指科目档案勾选「现金科目」或「银行科目」的末级科目。
- 本报表是按凭证项目的直接汇总，不取 UFO 报表定义。数值未在 U8 V18.0 上与客户端「现金流量统计表」逐项核对。

**权限**：功能权限 `GL1302`、`GL1301` 任一；无数据权限过滤。

## 现金流量明细表 {#cash_flow_detail}

逐条列出凭证分录上指定的现金流量项目。

```op
POST reports/cash_flow_detail
```

<!-- params -->

**输出**：`{"ok", "fiscal_year", "period_from", "period_to", "include_unposted", "item", "items", "next"}`（没给 `item` 时 `item` 为 `null`）。`items` 按期间、制单日期、凭证类别、凭证号、分录号、项目排序：

| 列 | 含义 |
| --- | --- |
| `period`、`date` | 期间、制单日期 |
| `sign`、`no`、`entry` | 凭证类别字、凭证号、分录号 |
| `account`、`digest` | 分录科目、摘要 |
| `item`、`item_name` | 现金流量项目 |
| `class_code` | 一级分类编码 |
| `direction` | `in`、`out`；项目不在档案里时为 `null` |
| `debit`、`credit` | 该项目在分录上的借贷金额 |
| `amount` | 流入类 `credit − debit`，流出类 `debit − credit` |
| `posted` | 是否已记账 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 1, "period_to": 1, "item": "01"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 1, "period_to": 1, "include_unposted": false, "item": "01",
 "items": [{"period": 1, "date": "2026-01-05", "sign": "记", "no": 1, "entry": 2, "account": "1122", "digest": "收货款",
   "item": "01", "item_name": "销售商品收到的现金", "class_code": "1", "direction": "in", "debit": 0, "credit": 12000.00,
   "amount": 12000.00, "posted": true}],
 "next": null}
```

- 一行是一条分录上的一个现金流量项目指定；作废凭证不列。
- 相同的 `fiscal_year`、期间和 `include_unposted` 下，按 `item` 和 `period` 对 `amount` 求和，等于 [`cash_flow`](#cash_flow) 的 `items[].periods`。受科目数据权限限制时只含可查询科目的分录，合计可能小于 `cash_flow`。
- 未在 U8 V18.0 上与客户端「现金流量明细表」逐项核对。

**权限**：功能权限 `GL1301`；数据权限：总账选项「明细账查询权限控制到科目」打开时按分录科目过滤，关闭时不过滤；字段权限不遮蔽。

## 现金流量凭证查询 {#cash_flow_vouchers}

列出指定了现金流量项目的凭证，一张凭证一行，附各项目金额。

```op
POST reports/cash_flow_vouchers
```

<!-- params -->

请求参数同 [`cash_flow_detail`](#cash_flow_detail)；`limit` 是每页凭证张数。响应顶层字段同上，`items` 按期间、凭证类别、凭证号排序：

| 列 | 含义 |
| --- | --- |
| `period`、`sign`、`no`、`date` | 期间、凭证类别字、凭证号、制单日期 |
| `posted` | 是否已记账 |
| `digest` | 第一条分录的摘要 |
| `cash_items[]` | 按项目汇总：`item`、`item_name`、`direction`、`amount` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 1, "period_to": 1}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 1, "period_to": 1, "include_unposted": false, "item": null,
 "items": [{"period": 1, "sign": "记", "no": 1, "date": "2026-01-05", "posted": true, "digest": "收货款",
   "cash_items": [{"item": "01", "item_name": "销售商品收到的现金", "direction": "in", "amount": 12000.00}]}],
 "next": null}
```

- 指定 `item` 时只返回含该项目的凭证，`cash_items` 也只列该项目。
- `amount` 的正负规则和作废凭证处理同 `cash_flow_detail`。按项目和期间汇总全部凭证的 `cash_items`，结果与 `cash_flow` 一致（受科目数据权限限制时除外）。
- 受科目数据权限限制时，`cash_items` 只汇总可查询科目的分录，一条都没有的凭证不返回，`digest` 取可查询的第一条分录。

**权限**：功能权限 `GL0214`；数据权限同 `cash_flow_detail`；字段权限不遮蔽。

## 期初余额 {#opening_balance}

按模块列出库存、应收应付或总账的期初余额。

```op
POST reports/opening_balance
```

<!-- params -->

**输出**：公共字段：

| 列 | 含义 |
| --- | --- |
| `module` | 请求的模块 |
| `side` | `module=arap` 时的方向，其他为 `null` |
| `start_date` | 模块启用日期；未启用为 `null` |
| `opening_year` | 库存、往来是启用年度，总账是 `fiscal_year` |
| `posted` | 期初是否已记账（已记账的期初在 U8 里不能再改） |
| `items`、`next` | 数据行与翻页游标 |
| `fiscal_year`、`period`、`dim`、`trial` | 仅 `module=gl`：会计年度、取期初的期间、辅助项维度（按科目时为 `null`）、试算平衡（见下表） |

各模块的 `items`：

| 模块 | 列 |
| --- | --- |
| `stock`：库存期初单，按仓库、存货、批号汇总 | `wh_code`、`wh_name`、`inv_code`、`inv_name`、`inv_std`、`batch`（空为 `null`）、`qty`、`qty_aux`（件数）、`amount`（表体金额合计）、`lines`（表体行数）、`unverified_lines`（表头未审核的行数） |
| `arap`：期初应收单或应付单，按往来单位、科目汇总 | `partner_code`、`partner_name`、`account`、`account_name`、`debit`、`credit`、`balance_dir`、`balance_debit`、`balance_credit`、`docs`、`unverified_docs` |
| `gl`，按科目 | `code`、`name`、`grade`、`leaf`、`natural_dir`、`open_dir`、`open_debit`、`open_credit`、`pre_debit`、`pre_credit` |
| `gl`，按辅助项（`dim`） | `code`、`name`、`dim_code`、`dim_name`、`project_class`、`open_dir`、`open_debit`、`open_credit`；没有 `trial` |

`module=gl` 按科目时的补充字段：

- `pre_debit`、`pre_credit`：期初期间之前各期的借贷发生，即启用年度的「累计借方 / 贷方」。
- 响应的 `period` 给出期初期间。
- 第一页另有 `trial`：`debit`、`credit`、`difference`、`balanced`（末级科目期初借贷合计及试算平衡）。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "module": "arap", "side": "ar"}
```

```json 响应
{"ok": true, "module": "arap", "side": "ar", "start_date": "2026-01-01", "opening_year": 2026, "posted": true,
 "items": [{"partner_code": "C900001", "partner_name": "客户甲", "account": "1122", "account_name": "应收账款",
   "debit": 1000.00, "credit": 0, "balance_dir": "借", "balance_debit": 1000.00, "balance_credit": 0,
   "docs": 1, "unverified_docs": 0}],
 "next": null}
```

- 只读：期初的录入、修改不经本接口。采购、存货核算的期初记账、取消记账用 [`openings/post`](../period/openings.md)，其他模块的期初记账不支持，见 [已知限制](../../limitations.md)。
- 带了别的模块的字段 `400 bad_request`，例如 `module=stock` 带 `code_prefix`。`fiscal_year` 早于总账启用年度也是 400。
- `arap` 只含期初应收单、应付单（只有表头，金额为表头本币金额）；期初发票、期初收付款单、期初票据不在范围内。
- `gl` 的期初是期初期间那一行的期初余额：启用年度是启用月份，其余年度是 1 月。

**权限**：

- 功能权限：路由接受下列任一 id，再按 `module`（和 `side`、`dim`）要求对应的一组。
  - 库存 `ST000101` 或 `ST020107_01`
  - 应收 `AR0306` 或 `AR060201_01`
  - 应付 `AP0306` 或 `AP060201_01`
  - 总账 `GL010303`、`GL010304` 或 `GL030301`
- 数据权限：库存按仓库、存货，往来按客户或供应商，总账同 [`gl_balance`](#gl_balance)、[`gl_aux_balance`](#gl_aux_balance)。

<details markdown="1"><summary>U8 实现</summary>

**gl_balance / gl_aux_balance / gl_detail**：期初规则：起始期间的年初余额按末级科目合计，不带辅助核算的末级科目取科目总账，带辅助核算的取辅助总账。辅助核算余额的数据权限按 `GL_accass` 原始行的科目与各辅助项过滤。

**bank_diary / cash_diary**：科目属性取科目档案 `code.bbank`、`code.bcash`。`include_adjust` 的期间大于 12 的记录是 U8 在账套库里另存的行（如跨年保留的银行对账记录），不在科目总账里。

**funds_daily**：登录子系统 GL。

**receipts_payments**

- 来源是收付款单表 `Ap_CloseBill`：

| 单据 | `cFlag` | 单据类型 |
| --- | --- | --- |
| 应收收款单 | AR | 48 |
| 客户退款 | AR | 49 |
| 应付付款单 | AP | 49 |
| 供应商退款 | AP | 48 |

- 金额取本币列 `iAmount`，日期取 `dVouchDate`。
- 缺省只含已审核（`cCheckMan` 非空）、非期初（`bStartFlag` = 1 的不算）。数据权限条件加在单据表头。


**cash_flow / cash_flow_detail / cash_flow_vouchers**：来源是凭证的现金流量表 `GL_CashTable`，项目档案 `fitemss98`。登录子系统 GL。

**opening_balance**：

- `start_date` 取 `AccInformation` 的 `dSTStartDate`、`dARStartDate`、`dAPStartDate`、`dGLStartDate`。`posted` 取 `GL_mend` 在该年度第 0 期的 `bflag_ST`、`bflag_AR`、`bflag_AP`、`bflag`。
- `stock`：库存期初单（单据类型 34，`rdrecord34`、`rdrecords34`，卡片 `0319`），`amount` 为表体 `iPrice` 合计。
- `arap`：`Ap_Vouch` 上 `bStartFlag=1` 的单据，`bd_c` 为借贷方向。
- `gl`：期初是期初期间那一行的 `mb`（按 `cbegind_c` 定借贷；`GL_accsum`、`GL_accass` 没有第 0 期）。

</details>

---
title: 销售报表
summary: 在手订单、价格历史、客户变动、准时交付、销售毛利、发货开票收款勾对、价格表、订单执行和单据追溯。
---

销售报表只读数据库，不调用 U8 组件，单账套。

多数报表不翻页：

- `open_orders`、`sales_price_history` 用 `limit` 截断，`count` 是返回行数，`truncated` 为 true 表示还有没返回的行。
- `customer_churn` 每张名单各取前 `limit` 个，`counts` 是全部个数。
- `sales_otif` 的分组和逾期明细各有上限。
- `dispatch_match`、`price_list`、`order_execution` 翻页。

通用规则见 [报表通用参数](overview.md)。

金额是本币两位小数，数量是存货主计量单位、六位小数，单价六位小数。

## 在手订单 {#open_orders}

未执行完的销售订单行，按客户、存货或逐订单行汇总余量和余额。

```op
POST reports/open_orders
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `basis`、`group_by` | 回显 |
| `order` | 实际排序：`open_amount` 按余额从大到小；`code` 按编码（字段权限遮蔽金额时，客户、存货汇总改按编码排序）；`due_date` 逐订单行按预发货日期 |
| `as_of` | 登录日期，判断逾期用 |
| `items[].customer_code`、`items[].customer_name` | `group_by=customer` 的分组键 |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | `group_by=inventory` 的分组键 |
| `items[].so_code`、`items[].so_date`、`items[].customer_name`、`items[].inv_code`、`items[].inv_name`、`items[].unit`、`items[].due_date` | `group_by=order`（逐订单行）：订单号、订单日期、客户、存货、单位、预发货日期 |
| `items[].lines` | 订单行数 |
| `items[].open_qty` | 余量（所选口径） |
| `items[].open_amount` | 余额 = 每行余量 × 本币价税合计 ÷ 订单数量 |
| `items[].overdue_lines` | 预发货日期早于 `as_of` 的行数 |
| `items[].earliest_due` | 最早的预发货日期，可为 null |
| `count`、`truncated` | 返回行数；还有没返回的行时 `truncated` 为 true |
| `totals` | `{lines, open_amount, customers}`，覆盖全部符合条件的行，不受 `limit`、`group_by` 影响 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "basis": "ship", "group_by": "customer", "limit": 10}
```

```json 响应
{"ok": true, "basis": "ship", "group_by": "customer", "order": "open_amount", "as_of": "2026-09-27",
 "items": [{"customer_code": "C900001", "customer_name": "示例客户甲", "lines": 3, "open_qty": 120.000000,
            "open_amount": 36000.00, "overdue_lines": 1, "earliest_due": "2026-09-10"}],
 "count": 1, "truncated": false, "totals": {"lines": 3, "open_amount": 36000.00, "customers": 1}}
```

- 在手订单行：订单表头和订单行都没有关闭人，且所选口径的余量大于 0。订单是否审核不限（同 [`order_execution`](#order_execution)）。
- 同一张订单按不同 `basis` 看到的行不同：已发货未开票的行在 `ship` 里没有、在 `invoice` 里有。
- 按客户、存货汇总按 `open_amount` 从大到小（字段权限遮蔽金额时改按编码）；逐订单行按预发货日期从早到晚（无日期的最后），再按订单号、行号。
- 按客户汇总时计量单位混杂，`open_qty` 只作参考。

**权限**：功能权限 `SA030105_01`；数据权限：订单表头的客户、部门、业务员、销售类型，表体的存货（按行过滤，无存货权限的行不进汇总）。

## 销售价格历史 {#sales_price_history}

按销售发票表体逐行列出日期、数量、金额和折算单价，新的在前，用于看某客户或某存货的价格走势。

```op
POST reports/sales_price_history
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_from`、`date_to` | 回显 |
| `items[].date`、`items[].code` | 发票日期、发票号 |
| `items[].customer_code`、`items[].customer_name` | 客户 |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | 存货、主计量单位 |
| `items[].qty` | 数量 |
| `items[].amount`、`items[].amount_tax` | 无税金额、价税合计（本币） |
| `items[].unit_price`、`items[].unit_price_tax` | `amount ÷ qty`、`amount_tax ÷ qty`；`qty` 为 0 时为 null |
| `items[].currency` | 发票币种名称。外币发票的金额已折成本币，单价是本币单价 |
| `count`、`truncated` | 返回行数；超过 `limit` 时最旧的行被截掉，`truncated` 为 true |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "customer": ["C900001"], "date_from": "2026-01-01", "limit": 100}
```

```json 响应
{"ok": true, "date_from": "2026-01-01", "date_to": "2026-09-27",
 "items": [{"date": "2026-09-12", "code": "0000000456", "customer_code": "C900001", "customer_name": "示例客户甲",
            "inv_code": "I0001", "inv_name": "示例物料", "unit": "kg", "qty": 100.000000, "amount": 10000.00,
            "amount_tax": 11300.00, "unit_price": 100.000000, "unit_price_tax": 113.000000, "currency": "人民币"}],
 "count": 1, "truncated": false}
```

- 按发票日期、发票号、表体行倒序。
- 不含期初发票。红字发票的数量、金额是负数，照实列出，单价仍为正。
- 口径同 [`mgmt/sales`](mgmt.md#mgmt-sales) 的收入。

**权限**：功能权限 `SA031209`、`SA040401_01` 任一；数据权限：客户、存货，都必需。

## 客户变动 {#customer_churn}

按销售发票对比当前窗口和之前的基线窗口，找出新客户、流失客户和收入明显下降的客户。

```op
POST reports/customer_churn
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `new`、`lost`、`declining` | 三张名单，各取前 `limit` 个。每项列见下 |
| `new[].*`、`lost[].*`、`declining[].*`（客户） | 三张名单列相同：`customer_code`、`customer_name`、`person_name`（该客户最后一张发票上的业务员）、`first_date`、`last_date`（到 `date_to` 为止第一张、最后一张发票日期） |
| `new[].*`、`lost[].*`、`declining[].*`（收入） | `revenue_current`、`revenue_baseline`（两个窗口的无税本币收入）、`months_current`、`months_baseline`（窗口里有发票的自然月个数） |
| `order` | 名单排序：`revenue` 按下述收入或降幅从大到小；`code` 按客户编码（字段权限遮蔽金额时） |
| `counts` | `{new, lost, declining, active}`：前三项是各名单全部个数，`active` 是当前窗口有发票的客户数 |
| `windows` | 实际使用的 `{current_from, current_to, baseline_from, baseline_to}`。基线起日 = `date_from` 减 `lookback_months` 个月 |
| `lookback_months`、`decline_pct` | 回显 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-07-01", "date_to": "2026-09-30", "lookback_months": 6}
```

```json 响应
{"ok": true,
 "order": "revenue", "new": [], "declining": [],
 "lost": [{"customer_code": "C900001", "customer_name": "示例客户甲", "person_name": "示例业务员",
           "first_date": "2025-03-01", "last_date": "2026-05-20", "revenue_current": 0.00, "revenue_baseline": 120000.00,
           "months_current": 0, "months_baseline": 4}],
 "counts": {"new": 0, "lost": 1, "declining": 0, "active": 35},
 "windows": {"current_from": "2026-07-01", "current_to": "2026-09-30", "baseline_from": "2026-01-01", "baseline_to": "2026-06-30"},
 "lookback_months": 6, "decline_pct": 30}
```

- 一个客户只进一张名单，按 `new`、`lost`、`declining` 的顺序判断。
- 收入 = 已复核、非期初销售发票的无税本币金额，红字为负，与 [`mgmt/sales`](mgmt.md#mgmt-sales) 一致。
- `new`：当前窗口有发票且 `revenue_current` 大于 0，`date_from` 之前从没有过发票；按 `revenue_current` 从大到小。
- `lost`：基线窗口收入为正，当前窗口没有任何发票；按 `revenue_baseline` 从大到小。
- `declining`：两个窗口都有发票，基线收入为正，且当前月均收入 < 基线月均收入 × (100 − `decline_pct`) ÷ 100；按月均收入下降额从大到小。
- 月均 = 窗口收入 ÷ 窗口月数。窗口恰好是整月时取整数月，否则按天数 ÷ 30.4375。

窗口内有发票的客户超过 20000 个时 400，请缩短日期范围或回看月数。

**权限**：功能权限 `SA040401_01`；数据权限：客户必需，业务员可空。

## 销售订单准时交付 {#sales_otif}

已审核销售订单行按预发货日期落在窗口内，对照首次发货日统计准时、延迟、足量准时、逾期未发，并列出逾期未发货的订单行。

```op
POST reports/sales_otif
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `as_of` | 登录日期，判断逾期的日期 |
| `date_from`、`date_to`、`basis`、`group_by` | 回显；`date_to` 请求没给时为 null |
| `groups[].customer_code`、`groups[].customer_name` | `group_by=customer` 的分组键 |
| `groups[].inv_code`、`groups[].inv_name`、`groups[].unit` | `group_by=material` 的分组键 |
| `groups[]` 计数、`totals` | 七个计数，见下表。`totals` 覆盖全部订单行，不受分组上限影响，另有 `no_due_date` |
| `truncated` | 分组超过 1000 组时为 true |
| `overdue[].so_code`、`so_date`、`customer_name`、`inv_code`、`inv_name`、`unit` | 逾期未发货行的订单号、订单日期、客户、存货、单位 |
| `overdue[].qty`、`shipped_qty` | 订单数量；订单行上的累计发货（发货口径）或出库（出库口径）数量 |
| `overdue[].due_date`、`days_overdue` | 预发货日期；`as_of` − 预发货日期 |
| `overdue_total` | 逾期未发货行总数，等于 `totals.open_overdue` |

| 计数 | 内容 |
| --- | --- |
| `lines` | 订单行数 = `shipped_lines` + `open_overdue` + `not_due` |
| `shipped_lines` | 有首次发货的行（部分发货也算） |
| `on_time`、`late` | 首次发货日不晚于、晚于预发货日期；两者之和 = `shipped_lines` |
| `in_full_on_time` | 预发货日期（含）之前的累计发货数量不少于订单行数量（足量准时，OTIF 的分子） |
| `open_overdue` | 没有首次发货，预发货日期早于 `as_of` |
| `not_due` | 没有首次发货，预发货日期不早于 `as_of` |
| `no_due_date` | 只在 `totals`：预发货日期为空、订单日期在窗口内的行数，不进以上计数 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "none"}
```

```json 响应
{"ok": true, "as_of": "2026-09-27", "date_from": "2026-09-01", "date_to": "2026-09-30", "basis": "ship", "group_by": "none",
 "groups": [], "truncated": false,
 "totals": {"lines": 40, "shipped_lines": 30, "on_time": 26, "late": 4, "in_full_on_time": 22,
            "open_overdue": 3, "not_due": 7, "no_due_date": 0},
 "overdue": [{"so_code": "0000000123", "so_date": "2026-08-20", "customer_name": "示例客户甲", "inv_code": "I0001",
              "inv_name": "示例物料", "unit": "kg", "qty": 100.000000, "shipped_qty": 0.000000,
              "due_date": "2026-09-10", "days_overdue": 17}],
 "overdue_total": 3}
```

- 订单范围：已审核订单里数量大于 0 的行。已关闭（表头或订单行有关闭人）且从未发货的行视为作废，不统计；关闭但发过货的行照常统计。
- 首次发货日是符合条件的单据里最早的日期，只比日期。红字、退货行不算发货。
- `overdue[].shipped_qty` 含未审核单据，仅供参考：大于 0 说明有单据未审核。
- `groups` 按订单行数从多到少；`overdue` 按预发货日期从早到晚。
- 建议比率（调用方算）：准时率 = `on_time ÷ shipped_lines`。OTIF 有两种口径：
  - `in_full_on_time ÷ (lines − not_due)`：逾期未发的行也算进分母。
  - `in_full_on_time ÷ shipped_lines`：只看已发货的行（[`mgmt/ops`](mgmt.md#mgmt-ops) 的 `otif_pct` 用这一种）。

**权限**：功能权限 `SA030105_01`；数据权限同 `open_orders` 的对象（客户、部门、业务员、销售类型、存货），加在订单行上；没有字段遮蔽。

## 销售毛利分析 {#sales_margin}

销售发票的收入对销售出库成本，按客户、存货、部门、业务员分组算毛利；取不到成本的发票行单列，不混进毛利。

```op
POST reports/sales_margin
```

<!-- params -->

`date_to` 缺省为登录日期（`date`）。`group_by` 缺省只按客户，给 `[]` 只出合计。不翻页：`items` 按收入从大到小取前 `limit` 组，`totals` 覆盖全部分组。

**输出**

| 列 | 含义 |
| --- | --- |
| `date_from`、`date_to`、`group_by`、`include_unverified` | 实际使用的查询条件 |
| `count`、`groups`、`truncated` | `items` 的行数、全部分组数；`truncated` 为 true 表示分组多于 `limit` |
| `items[].customer_code`、`items[].customer_name` | 按客户分组时 |
| `items[].inventory_code`、`items[].inventory_name`、`items[].inventory_std`、`items[].unit` | 按存货分组时 |
| `items[].department_code`、`items[].department_name`、`items[].person_code`、`items[].person_name` | 按部门、业务员分组时 |
| `items[].lines` | 发票行数 |
| `items[].qty` | 开票数量（六位小数） |
| `items[].amount`、`items[].amount_tax` | 收入：无税、含税本币金额（两位小数） |
| `items[].costed_amount` | 取到成本的那部分收入 |
| `items[].cogs` | 成本；一组一行也没取到成本时为 null |
| `items[].gross`、`items[].gross_pct` | 毛利 = `costed_amount` − `cogs`；毛利率 = 毛利 ÷ `costed_amount` × 100（两位小数）；没有成本时为 null |
| `items[].uncosted_lines`、`items[].uncosted_amount` | 没取到成本的行数和收入；`amount` = `costed_amount` + `uncosted_amount` |
| `items[].complete` | 这一组没有未取到成本的行时为 true |
| `totals` | 全部分组的合计，字段同 `items` 的数值部分 |
| `masked_fields` | 字段权限遮掉金额时列出被遮的字段，对应值为 null |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": ["customer"], "limit": 50}
```

```json 响应
{"ok": true, "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": ["customer"], "include_unverified": false,
 "count": 1, "groups": 1, "truncated": false,
 "items": [{"customer_code": "C900001", "customer_name": "示例客户", "lines": 3, "qty": 300.0, "amount": 3000.0, "amount_tax": 3390.0,
   "costed_amount": 2000.0, "cogs": 1500.0, "gross": 500.0, "gross_pct": 25.0, "uncosted_lines": 1, "uncosted_amount": 1000.0, "complete": false}],
 "totals": {"lines": 3, "qty": 300.0, "amount": 3000.0, "amount_tax": 3390.0, "costed_amount": 2000.0, "cogs": 1500.0, "gross": 500.0,
   "gross_pct": 25.0, "uncosted_lines": 1, "uncosted_amount": 1000.0, "complete": false}}
```

- 缺省只含销售已复核的发票；`include_unverified` 为 true 时连未复核的一起算。期初发票不算，红字发票是负数、照实相加。
- 毛利只用取到成本的行算：看 `complete` 和 `uncosted_lines`，不能用 `amount` 直接减 `cogs`。
- 分组结果超过 20000 组返回 400 `bad_request`，请用 `group_by`、`customer`、`inv` 等缩小范围。
- 字段权限会遮金额时按分组键排序，不按收入排。
- 没有符合的发票行时（包括 `group_by` 为空）返回 `count`、`groups` 为 0，`items` 为空，`totals` 全为 0。
- 金额按两位小数取整；`uncosted_amount` 取取整后的 `amount` 减 `costed_amount`，两者之和恒等于 `amount`。

**口径**

- 收入：发票表体的无税本币金额（含税另给），按发票日期取，已复核、非期初。
- 成本：
  - 取数链：发票行 → 发货单行 → 该发货单行生成的销售出库单行 → 存货核算明细账的销售成本行（单据类型 32、3201，销售成本标志）。金额取明细账的出库金额，数量取出库数量。
  - 发票行成本 = 开票数量 × 该发货单行全部出库行的成本合计 ÷ 数量合计。同一发货单行开几张发票、分几次出库都按单价分摊。
- 取不到成本的发票行：没有发货单、没有出库单、出库行未记账（没有核算明细行）、出库数量合计为 0。这些行的收入计入 `amount`、`uncosted_amount`，不进毛利。
- 不用发票行自己的 `icostsum`、`icostquantity`。成本结转方式为销售发票、成本行不挂在出库单行上的账套，成本取不到。
- 与 [经营管理销售分析](mgmt.md#mgmt-sales) 的成本口径不同：它按存货核算会计期间取销售成本，本报表按发票日期取，同一区间两者一般不相等。

**权限**：

- 功能权限：`SA040504_01`，或销售发票的查询、列表权限（同经营管理销售分析）任一。
- 数据权限：客户、存货，业务员、部门可空。
- 字段权限：收入、成本分别按销售发票、销售出库单的字段权限对象遮蔽，金额一并置空。

## 发货单开票收款勾对 {#dispatch_match}

按发退货单行列出发货、开票、回款和未结数量金额，口径同 U8「发货单开票收款勾对表」。

```op
POST reports/dispatch_match
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_from`、`date_to` | 回显 |
| `items[].id`、`line_id`、`row_no`、`code`、`date` | 发退货单 id、行 id、行号、单号、发货日期 |
| `items[].return`、`verified`、`closed` | 是否退货、已审核、已关闭 |
| `items[].partner`、`partner_name`、`dept_code`、`person_code`、`sale_type`、`currency`、`wh_code`、`inv_code`、`inv_name`、`inv_std` | 单据与存货信息 |
| `items[].shipped_qty` | 发货数量 |
| `items[].shipped_amount`、`shipped_nat_amount` | 发货含税金额，原币、本币 |
| `items[].shipped_net_amount`、`shipped_nat_net_amount` | 发货无税金额，原币、本币 |
| `items[].invoiced_qty`、`invoiced_amount`、`invoiced_nat_amount` | 开票数量，开票金额（价税合计）原币、本币 |
| `items[].received_amount`、`received_nat_amount` | 回款金额，原币、本币 |
| `items[].open_invoice_qty` | 未开票数量 = 发货数量 − 开票数量。开票结清、超开时 0，退货行为负 |
| `items[].open_receipt` | 未回款金额（原币）= 未开票金额 + 发货行累计开票金额 − 发货行累计回款 |
| `totals` | 整个过滤范围（不受翻页影响）：`count`、`shipped_qty`、`shipped_nat_amount`、`invoiced_qty`、`invoiced_nat_amount`、`received_nat_amount` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "partner": "C900001", "open_only": true}
```

```json 响应
{"ok": true, "date_from": "2026-09-01", "date_to": "2026-09-30",
 "items": [{"id": 1000123, "line_id": 5001, "row_no": 1, "code": "0000000123", "date": "2026-09-12", "return": false,
            "verified": true, "closed": false, "partner": "C900001", "partner_name": "示例客户甲", "dept_code": "D901",
            "person_code": "op001", "sale_type": "01", "currency": "人民币", "wh_code": "W01", "inv_code": "I0001",
            "inv_name": "示例物料", "inv_std": "", "shipped_qty": 100.000000, "shipped_amount": 11300.00,
            "shipped_nat_amount": 11300.00, "shipped_net_amount": 10000.00, "shipped_nat_net_amount": 10000.00,
            "invoiced_qty": 60.000000, "invoiced_amount": 6780.00, "invoiced_nat_amount": 6780.00,
            "received_amount": 3000.00, "received_nat_amount": 3000.00, "open_invoice_qty": 40.000000, "open_receipt": 8300.00}],
 "totals": {"count": 1, "shipped_qty": 100.000000, "shipped_nat_amount": 11300.00, "invoiced_qty": 60.000000,
            "invoiced_nat_amount": 6780.00, "received_nat_amount": 3000.00},
 "next": null}
```

- 按发货日期、单据、行升序。
- 开票和回款按发货行的销售发票行合计，不含作废发票；开票是否复核不区分。
- 选配件的子件行、数量和含税金额都为 0 的行不列。
- 无需开票的退货行，未开票金额按原发货行含税单价计算。
- `invoice_date_from`、`invoice_date_to` 只挑选发货行；行上的开票、回款仍是该行全部发票的合计。

**权限**：功能权限 `SA040405_01`；数据权限同发货单查询（客户、部门、业务员、销售类型、存货、仓库），逐行过滤；字段权限随发货单，只遮金额（`*_amount`、`open_receipt`），此时 `open_only` 为 true 403，见 [U8 权限](../../guide/permissions.md)。

## 价格表 {#price_list}

列出客户价格表、存货价格表或供应商存货价格表。

```op
POST reports/price_list
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `kind`、`as_of` | 回显；`all_dates` 时 `as_of` 为 null |
| `items[].id`、`inv_code`、`inv_name`、`inv_std`、`currency`、`start_date`、`end_date`、`min_qty`、`tax_included`、`promotion`、`memo` | 三种价格表共有：行 id、存货、币种、生效日期、失效日期、数量下限、是否含税、促销、备注 |
| `items[].customer`、`customer_class`、`invalid`、`quote`、`discount_rate`、`price`、`min_price` | `kind=customer`：客户、客户分类、是否失效、报价、折扣率、现价、最低售价 |
| `items[].invalid`、`levels` | `kind=inventory`：是否失效；`levels[]` 为 `{level, price, tax_price}`，无税价与含税价，两者都空的级别不列 |
| `items[].vendor`、`max_qty`、`price`、`tax_price`、`tax_rate`、`supply_type`、`trade_term`、`source`、`source_code`、`cfree1` – `cfree10` | `kind=vendor`：供应商、数量上限、无税价、含税价、税率、供应类型（1 采购、2 委外、3 生产、4 进口）、贸易术语、来源、来源单号、自由项。`id` 是[供应商存货调价单](../purchase/vendor-price-adjust.md)变价、删除价格用的 `ipriceid` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "kind": "customer", "customer": "C900001", "inv": "I0001"}
```

```json 响应
{"ok": true, "kind": "customer", "as_of": "2026-09-27",
 "items": [{"id": 31, "inv_code": "I0001", "inv_name": "示例物料", "inv_std": "", "currency": "人民币",
            "start_date": "2026-01-01", "end_date": null, "min_qty": 0.0, "tax_included": true, "promotion": false,
            "memo": null, "customer": "C900001", "customer_class": "01", "invalid": false, "quote": 100.0,
            "discount_rate": 100.0, "price": 100.0, "min_price": 90.0}],
 "next": null}
```

- 缺省只列 `as_of` 当天有效的行（生效日期不晚于、失效日期为空或不早于这一天，且未标失效）。
- `all_dates` 不能和 `as_of` 一起用。
- `customer` 同时列出该客户所属客户分类的价格行。
- 按表主键排序。
- 查哪种价格表，操作员就要有对应的一组功能权限，缺了 403（如「没有客户价格表查询权限」）。

**权限**：

- 功能权限：按 `kind` 要求一组中的任一项：客户价格 `SA0312030101`、存货价格 `SA0312020101`、供应商存货价格 `PU060102` / `PU060105` / `PU060106`。
- 数据权限：`customer`、`inventory` 按销售管理的选项控制客户（可空）、存货；`vendor` 按采购管理的选项控制供应商、存货。

## 订单执行 {#order_execution}

逐行列出销售订单或采购订单的数量、金额和执行进度。

```op
POST reports/order_execution
type: sale_order, purchase_order
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `type`、`only_open` | 回显 |
| `order` | 仅请求 `order=desc` 时回显 |
| `order_applied` | 请求给了 `order` 时才有：`true` 按请求的顺序排；`false` 见下「最新在前」 |
| `items[].id`、`code`、`date` | 订单 id、订单号、订单日期 |
| `items[].partner`、`partner_name`、`currency` | 客户（销售）或供应商（采购）、币种 |
| `items[].verified`、`closed`、`open` | 是否已审核；订单或该行是否已关闭；是否未执行完 |
| `items[].line_id`、`row_no` | 订单行 id、行号 |
| `items[].inv_code`、`inv_name`、`inv_std` | 存货 |
| `items[].due_date` | 销售为预发货日期，采购为计划到货日期 |
| `items[].qty` | 订单数量 |
| `items[].amount`、`nat_amount` | 原币、本币价税合计 |
| 执行数 | 见下表 |
| `next` | 下一页游标 |

| 含义 | 销售订单 | 采购订单 |
| --- | --- | --- |
| 累计发货 / 到货 | `shipped_qty`、`shipped_amount` | `arrived_qty`、`arrived_amount` |
| 累计出库 / 入库 | `out_qty` | `in_qty` |
| 累计开票 | `invoiced_qty`、`invoiced_amount` | `invoiced_qty`、`invoiced_amount` |
| 累计退货 | `returned_qty` | `returned_qty` |
| 累计收款 / 付款（原币、本币） | `received_amount`、`received_nat_amount` | `paid_amount`、`paid_nat_amount` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "partner": "C900001", "only_open": true, "order": "desc", "limit": 50}
```

```json 响应
{"ok": true, "type": "sale_order", "only_open": true, "order": "desc", "order_applied": true,
 "items": [{"id": 1000123, "code": "0000000123", "date": "2026-09-01", "partner": "C900001", "partner_name": "示例客户甲",
            "currency": "人民币", "verified": true, "closed": false, "open": true, "line_id": 5001, "row_no": 1,
            "inv_code": "I0001", "inv_name": "示例物料", "inv_std": "", "due_date": "2026-09-30", "qty": 100.000000,
            "amount": 10000.00, "nat_amount": 10000.00, "shipped_qty": 40.000000, "shipped_amount": 4000.00,
            "out_qty": 40.000000, "invoiced_qty": 0.000000, "invoiced_amount": 0.00, "returned_qty": 0.000000,
            "received_amount": 0.00, "received_nat_amount": 0.00}],
 "next": "eyJ…"}
```

- 执行数取 U8 订单行上的累计列（由 U8 回写），服务不另外汇总下游单据；U8 没有值时为 0。发货、出库、开票是扣掉退货（红字）后的净数。
- 收付款列随发票核销回写，可能超过订单金额（如开票金额大于订单金额）；预收款按订单核销时同样回写。
- `only_open`：订单和该行都未关闭，且销售的累计发货、出库、开票（采购的累计入库、开票）至少一项的绝对值小于订单数量。未审核的订单也算。
- 采购 `in_qty` 是两路入库之和：直接参照订单入库，加经到货单（及来料检验）入库。
- `inv_code` 只列该存货的订单行，销售、采购订单都可用。
- `ids` 不能和 `code`、`date_from`、`date_to`、`partner`、`inv_code` 一起用。

**排序与游标（`order`）**

| 项 | `asc`（缺省） | `desc` |
| --- | --- | --- |
| 排序 | 订单 id、行 id 升序 | 订单日期降序，同日按订单 id、行 id 降序；同一页里一张订单的行也是行 id 从大到小；订单日期为空的排在最后 |
| `next` / `after` | `{订单 id, 行 id}` 游标 | `{订单日期, 订单 id, 行 id}` 的不透明游标，原样放回 `after`；下一页严格接在上一页最后一行之后，不重读前面的页 |
| 游标有效范围 | 只对产生它的 `order` 有效，换了 `order` 要从头读 | 同左 |
| 错误 | 游标错误 400，`field` 为 `after` | 同左；游标里的日期须在 1753-01-01 到 9999-12-31 23:59:59.997 内，否则也是 400 |
| `order_applied` | 总是 `true`（`asc` 不转给桥） | `true` 按请求排序；`false` 表示桥版本不支持 `desc`：列表是最旧在前，`next` 是 `asc` 游标，继续读时不要带 `order` |

`order` 不是 `asc` / `desc`：400，`field` 为 `order`。没给 `order` 时响应没有 `order_applied`。

**权限**：

- 功能权限：销售订单 `SA03010104` / `SA03010201` 或采购订单 `PU0310`，再按 `type` 要求对应类型。
- 数据权限同该订单类型的 [`vouchers/list`](../../guide/vouchers.md#list)：记录级条件（客户、供应商、部门、业务员、销售 / 采购类型、表体存货）加在订单表头上，整张订单要么全列要么不列。

## 单据追溯 {#doc_trace}

从一张单据出发，列出上游（来源）和下游（去向）的关联单据。

```op
POST reports/doc_trace
type: sale_order, dispatch, sale_return, sale_return_apply, sale_quote, sale_out, sale_invoice, ar_receipt, ar_refund, purchase_requisition, purchase_order, arrival, purchase_return, purchase_in, purchase_invoice, ap_payment, ap_refund, qm_incoming_inspect, qm_product_inspect, qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject, qm_other_inspect, qm_other_check, production_order, material_out, product_in, bom, arrival_reject, purchase_settle, transfer, transfer_request, material_app, other_in, other_out, shape_change, assembly, disassembly, position_adjust, stock_check, scrap_record, scrap_disposal, limit_issue
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `type`、`id`、`depth`、`direction` | 回显 |
| `nodes[]` | 第一项是起点。每项 `type`、`id`、`code`（物料清单是母件存货编码）、`date`、`state`、`level` |
| `nodes[].state` | `unverified`、`verified`、`closed`；生产订单全部行关闭为 `closed`、全部行已下达为 `verified` |
| `nodes[].level` | 起点 0，下游第 n 跳为 n，上游为 −n |
| `edges[]` | `from_type`、`from_id`、`to_type`、`to_id`（总是上游指向下游）、`lines`（关联的明细行数，收付款为核销记录数）。只列两端都在 `nodes` 里的边 |
| `omitted` | 因无数据权限而不列出的单据张数（去重后） |
| `truncated` | 节点数到 `max_nodes` 或某条边关联行超过 20000 时为 true |

**追溯链路**（上游 → 下游）

| 链路 | 关联 |
| --- | --- |
| 销售 | 销售报价单 → 销售订单 → 发货单 → 销售出库单、销售发票 → 收款单；发货单 → 退货单 → 销售出库单（红字）、销售发票（红字）。没有原发货行的退货单、没有发货行的发票直接挂订单行 |
| 退货申请 | 发货单（蓝字）→ 退货申请单 → 退货单 |
| 采购主链 | 请购单 → 采购订单 → 到货单 → 来料报检单 → 来料检验单 → 采购入库单 → 采购发票 → 付款单 |
| 采购分支 | 来料检验单 → 来料不良品处理单 → 采购入库单；到货单 → 采购退货单 → 采购入库单（红字）。没有检验单的入库挂到货单；没有到货单的入库、没有入库行的发票挂订单行 |
| 生产 | 物料清单 → 生产订单 → 材料出库单、产成品入库单、产品报检单 |
| 产品质检 | 产品报检单 → 产品检验单 → 产品不良品处理单 → 产成品入库单；产品检验单 → 产成品入库单 |
| 其他质检 | 其他报检单 → 其他检验单（两者都没有出入库来源） |
| 收付款 | 销售发票 → 收款单、采购发票 → 付款单，按核销记录关联。核销应收单 / 应付单、预收预付、红票对冲不在图里 |
| 到货拒收、结算 | 到货单 → 到货拒收单（没有原到货行时挂订单行）；采购入库单、采购发票 → 采购结算单 |
| 调拨与转换 | 调拨申请单 → 调拨单；调拨单、形态转换单、组装单、拆卸单、盘点单 → 审核生成的其他入库单、其他出库单 |
| 不合格品 | 不合格品记录单 → 审核生成的其他出库单 |
| 领料 | 生产订单 → 领料申请单 → 材料出库单；生产订单 → 限额领料单 → 材料出库单 |

节点类型共 44 种，即 `type` 的全部取值。`ar_refund`（客户退款）、`ap_refund`（供应商退款）、`position_adjust`（货位调整单）、`scrap_disposal`（不合格品处理单）只能作为起点（没有边）。采购结算单没有审核，`state` 恒为 `unverified`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "depth": 2, "direction": "down"}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "depth": 2, "direction": "down",
 "nodes": [{"type": "sale_order", "id": 1000123, "code": "0000000123", "date": "2026-09-01", "state": "verified", "level": 0},
           {"type": "dispatch", "id": 1000456, "code": "0000000456", "date": "2026-09-12", "state": "verified", "level": 1}],
 "edges": [{"from_type": "sale_order", "from_id": 1000123, "to_type": "dispatch", "to_id": 1000456, "lines": 1}],
 "omitted": 0, "truncated": false}
```

- 上游找到的单据只继续往上游找，下游同理，不会从下游单据绕回别的订单。
- 节点数到 `max_nodes` 时两个方向都停止并标 `truncated`；某条边一次查出的关联行超过 20000 时只停这个方向（也标 `truncated`）。
- 起点单据不存在 404 `not_found`，越权 403 `no_permission`。
- 其余单据按各自类型的读取规则判断，不可见的不列出、也不从它往下找，只计入 `omitted`。

**权限**：登录即可，各节点按单据类型的读取规则（同 [`vouchers/load`](../../guide/vouchers.md#load)）。

<details markdown="1"><summary>U8 实现</summary>

**登录子系统**：

- `open_orders`、`sales_price_history`、`customer_churn`、`sales_otif`、`sales_margin`、`dispatch_match` 为 SA。
- `price_list` 的 `kind=vendor` 为 PU，其余 SA。
- `order_execution` 销售订单 SA、采购订单 PU。
- `doc_trace` 同起点单据的 `vouchers/load`。

**open_orders**

- 在手行：订单表头 `cCloser` 和订单行 `cSCloser` 都为空。
- 余量列：`ship` 为 `iFHQuantity`，`out` 为 `foutquantity`，`invoice` 为 `iKPQuantity`；`open_amount` 用 `iNatSum` ÷ `iQuantity`；预发货日期 `dPreDate`。
- 数据权限列：表头 `cCusCode`、`cDepCode`、`cPersonCode`、`cSTCode`，表体 `cInvCode`。

**sales_price_history**

- 取销售发票表体，金额列 `iNatMoney`（无税）、`iNatSum`（价税合计）；复核人 `cChecker`；排除期初发票 `bFirst`。
- 数据权限列：`cCusCode`、`cInvCode`。

**customer_churn**

- 收入口径同 `mgmt/sales`：已复核（`cChecker` 非空）、非期初销售发票表体的 `iNatMoney`。
- 数据权限列：`cCusCode`（必需）、`cPersonCode`（可空）。

**sales_otif**

- 订单范围：`SO_SOMain.cVerifier` 非空；预发货日期 `SO_SODetails.dPreDate`；已关闭判断 `cCloser`、`cSCloser`。
- `basis=ship`：发货单行 `DispatchLists.iSOsID` 挂订单行，已审核（`cVerifier` 非空）、非退货（`bReturnFlag`）、非期初（`bFirst`）、数量大于 0。
- `basis=out`：销售出库单行已审核（`cHandler` 非空）、数量大于 0、来源发货单不是退货单，经 `rdrecords32.iDLsID` 挂到订单行。
- `shipped_qty` 取订单行累计列：`ship` 为 `iFHQuantity`，`out` 为 `foutquantity`。

**dispatch_match**

- 发退货单 `DLID`、行 `iDLsID`；开票、回款按发货行的销售发票行合计。
- 表头关闭人非空为已关闭。

**price_list**

- 表：
  - `kind=customer`：`SA_CusUPrice`（`iInvSCost` 报价、`iCusDisRate` 折扣率、`iInvNowCost` 现价、`fcusminprice` 最低售价）。
  - `kind=inventory`：`SA_InvUPrice`（`iUPrice1`–`10` 无税价、`ISalePrice1`–`10` 含税价）。
  - `kind=vendor`：`Ven_Inv_Price`。
- 日期过滤：生效日期不晚于、失效日期为空或不早于 `as_of`。

**order_execution**

| 含义 | 销售 U8 列 | 采购 U8 列 |
| --- | --- | --- |
| 累计发货 / 到货 | `iFHQuantity`、`iFHMoney` | `iArrQTY`、`iArrMoney` |
| 累计出库 / 入库 | `foutquantity` | `iReceivedQTY` + `freceivedqty` |
| 累计开票 | `iKPQuantity`、`iKPMoney` | `iInvQTY`、`iInvMoney` |
| 累计退货 | `fretquantity` | `fPoRetQuantity` |
| 累计收款 / 付款 | `iexchsum`、`imoneysum` | `iOriTotal`、`iTotal` |

- 采购入库：直接参照订单入库记在 `iReceivedQTY`，经到货单（及来料检验）入库记在 `freceivedqty`。
- 采购订单表头 `cState=2` 也算关闭。销售 `due_date` 为 `dPreDate`，采购为计划到货日期。
- `desc` 续读条件（游标：日期 D、订单 id H、行 id L）：`(日期 <= D AND (日期 < D OR 订单 id < H OR (订单 id = H AND 行 id < L))) OR 日期 IS NULL`。
- 游标里的日期文本是 `CONVERT(varchar(23), CONVERT(datetime, 日期), 121)`，按 datetime 全精度比较。
- keyset 翻页，不用 OFFSET。没有日期索引时每页要扫描筛选后的全部行再取前 N 行。
- 请求 `order=desc` 而桥返回 400 且 `field` 为 `order` 时，API 去掉 `order` 重试一次，响应带 `order_applied: false`。


**doc_trace 关联列**

| 链路 | 关联（括号为关联列） |
| --- | --- |
| 销售 | 销售报价单 → 销售订单（订单行 `iQuoID` = 报价单行）→ 发货单（发货行 `iSOsID`）→ 销售出库单（`iDLsID`）、销售发票（`iDLsID`）→ 收款单；发货单 → 退货单（退货行 `iCorID` = 原发货行）→ 销售出库单（红字）、销售发票（红字） |
| 退货申请 | 发货单 → 退货申请单（申请行 `iDLsID` = 发货行）→ 退货单（退货行 `irtnappid` = 申请行 `AutoID` 且 `crtnappcode` = 申请单号） |
| 采购主链 | 请购单 → 采购订单（`iAppIds`）→ 到货单（`iPOsID`）→ 来料报检单（`SOURCEAUTOID`，只认 `CSOURCE=到货单`）→ 来料检验单（`INSPECTAUTOID`）→ 采购入库单（`iCheckIdBaks`，不含参照不良品处理单的）→ 采购发票（`RdsId`）→ 付款单 |
| 采购分支 | 来料检验单 → 来料不良品处理单（`CHECKID`）→ 采购入库单（`iRejectIds`）；到货单 → 采购退货单（`iCorId`）→ 采购入库单（红字）；没有检验单的入库挂到货单（`iArrsId`） |
| 生产 | 物料清单 → 生产订单（`BomId`）→ 材料出库单（`iMPoIds` = 子件 `AllocateId`）、产成品入库单（`iMPoIds` = 订单行）、产品报检单（`SOURCEAUTOID`，只认 `CSOURCE=生产订单`） |
| 产品质检 | 产品报检单 → 产品检验单 → 产品不良品处理单（`CHECKID`）→ 产成品入库单（`iRejectIds`）；产品检验单 → 产成品入库单（`iCheckIdBaks`，不含参照不良品处理单的行） |
| 到货拒收、结算 | 到货单 → 到货拒收单（`iCorId`）；采购入库单 → 采购结算单（`iRdsID`）；采购发票 → 采购结算单（`iBsID`） |
| 调拨与转换 | 调拨申请单 → 调拨单（`iTRIds`）；生成的其他出入库单按表头 `cSource` / `cBusType` 和 `cBusCode`（来源单号）认 |
| 领料 | 生产订单 → 领料申请单（`iMPoIds` = 子件 `AllocateId`）→ 材料出库单（`iMaIDs`） |
| 其他质检 | 其他报检单 → 其他检验单（检验单 `INSPECTAUTOID` = 报检单表体 `AUTOID`） |
| 收付款 | 核销明细（`Ar_Detail` / `Ap_Detail` 中收款单 48 / 付款单 49 核销发票的行，`cProcStyle=9P`） |

</details>

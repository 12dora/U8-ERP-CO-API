---
title: 采购报表
summary: 采购金额统计、到货及时率、价格历史、待检队列、未开票入库与入库日报。
---

采购报表只读数据库，不调用 U8 组件，单账套。`inspection_pending`、`unbilled_receipts` 用 `after` / `next` 翻页，其余不翻页：超过 `limit` 或分组上限时截断。通用规则见 [报表通用参数](overview.md)。

## 采购综合统计 {#purchase_analysis}

按物料、供应商、月份汇总采购数量和金额，用于采购额排名、单价走势和同物料多供应商比价。

```op
POST reports/purchase_analysis
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `source`、`date_from`、`date_to`、`group_by` | 回显 |
| `order` | 实际排序：`amount` 按金额从大到小；`key` 按分组键（字段权限遮蔽金额时） |
| `items[].inv_code`、`inv_name`、`unit` | `group_by` 含 `material` 时的分组键 |
| `items[].vendor_code`、`vendor_name` | `group_by` 含 `vendor` 时的分组键 |
| `items[].month` | `group_by` 含 `month` 时的分组键 |
| `items[].qty` | 数量（主计量单位）。`group_by` 里没有 `material` 时单位混杂，为 null |
| `items[].amount` | 无税金额，本币 |
| `items[].amount_tax` | 价税合计；`source=receipt` 时为 null |
| `items[].docs` | 去重后的单据张数。`group_by` 含 `month` 时按月计，否则是区间内含该分组项的单据数 |
| `count`、`truncated` | 返回行数；超过 `limit` 的行不返回时 `truncated` 为 true |
| `totals` | `{amount, amount_tax, docs}`，覆盖全部明细，不受 `limit` 影响。`docs` 去重，各行相加可能大于它 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-01-01", "date_to": "2026-09-30",
 "group_by": ["material", "vendor"], "limit": 50}
```

```json 响应
{"ok": true, "source": "invoice", "date_from": "2026-01-01", "date_to": "2026-09-30", "group_by": ["material", "vendor"], "order": "amount",
 "items": [{"inv_code": "I0001", "inv_name": "示例物料", "unit": "kg", "vendor_code": "V900001", "vendor_name": "示例供应商甲",
            "qty": 5000.000000, "amount": 250000.00, "amount_tax": 282500.00, "docs": 6}],
 "count": 1, "truncated": false, "totals": {"amount": 250000.00, "amount_tax": 282500.00, "docs": 6}}
```

- 按金额从大到小排序，同额按分组键；字段权限遮蔽金额时改按分组键，不按金额截断。
- 发票口径（`source=invoice`）不含期初发票；红字发票为负，照实相加；**不按审核状态过滤**（与 [`mgmt/cash_stock`](mgmt.md#mgmt-cash-stock) 的采购取数一致）。
- 入库单口径（`source=receipt`）只含已审核、非期初的入库行；红字入库为负。
- 同一期间发票额与入库额不同是正常的（开票滞后、暂估）。只做库存没有采购发票的账套用 `source=receipt`。
- 单价由调用方用 `amount ÷ qty`、`amount_tax ÷ qty` 算；比价用 `group_by=["material","vendor"]`。

**权限**：功能权限 `PU050307_01`；数据权限：供应商（可空，没有供应商的单据放行）、存货，条件加在明细行上，列表变少照常 200；字段权限见 [U8 权限](../../guide/permissions.md)。

## 采购到货及时率 {#arrival_otif}

已审核采购订单行按计划到货日落在窗口内，统计准时、延迟、逾期未到，并列出逾期未到货的订单行。

```op
POST reports/arrival_otif
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `as_of` | 登录日期，判断逾期的日期 |
| `date_from`、`date_to`、`group_by` | 回显查询条件。未提供 `date_to` 时响应省略该字段 |
| `arrival_basis` | 固定 `arrival_or_receipt` |
| `groups[].vendor_code`、`vendor_name` | `group_by=vendor` 的分组键 |
| `groups[].inv_code`、`inv_name`、`unit` | `group_by=material` 的分组键 |
| `groups[]` 计数、`totals` | 六个计数，见下表。`totals` 覆盖全部订单行，不受分组上限影响 |
| `truncated` | 分组超过 1000 组时为 true |
| `overdue[]` | 逾期未到货行：`po_code`、`po_date`、`vendor_name`、`inv_code`、`inv_name`、`unit`、`qty`、`arrived_qty`、`planned_date`、`days_overdue`（`as_of` − 计划日） |
| `overdue_total` | 逾期未到货行总数，等于 `totals.open_overdue` |

| 计数 | 内容 |
| --- | --- |
| `lines` | 订单行数 = `arrived_lines` + `open_overdue` + `not_due` |
| `arrived_lines` | 有首次到货的行（部分到货也算） |
| `on_time`、`late` | 首次到货日不晚于、晚于计划日；两者之和 = `arrived_lines` |
| `open_overdue` | 没有首次到货，计划日早于 `as_of` |
| `not_due` | 没有首次到货，计划日不早于 `as_of` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "vendor"}
```

```json 响应
{"ok": true, "as_of": "2026-09-27", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "vendor",
 "arrival_basis": "arrival_or_receipt",
 "groups": [{"vendor_code": "V900001", "vendor_name": "示例供应商甲", "lines": 10, "arrived_lines": 8, "on_time": 6,
             "late": 2, "open_overdue": 1, "not_due": 1}],
 "truncated": false,
 "totals": {"lines": 10, "arrived_lines": 8, "on_time": 6, "late": 2, "open_overdue": 1, "not_due": 1},
 "overdue": [{"po_code": "0000000123", "po_date": "2026-08-15", "vendor_name": "示例供应商甲", "inv_code": "I0001",
              "inv_name": "示例物料", "unit": "kg", "qty": 500.000000, "arrived_qty": 0.000000,
              "planned_date": "2026-09-20", "days_overdue": 7}],
 "overdue_total": 1}
```

- 订单范围：已审核订单的行。已关闭且从未到货的行视为作废，不统计；关闭但到过货的行照常统计。
- 首次到货取已审核到货单与已审核采购入库单里最早的日期（订单行可以不开到货单直接入库）。准时与延迟只比日期。
- `overdue[].arrived_qty` 是订单行上记录的到货累计，含未审核单据，仅供参考：大于 0 说明有单据未审核。
- `groups` 按订单行数从多到少；`overdue` 按计划日从早到晚。
- 建议比率（调用方算）：准时率 = `on_time ÷ arrived_lines`；到货及时率 = `on_time ÷ (lines − not_due)`。
- 订单没有维护到货日期时计划日等于订单日期，这类行多数会记为 `late`。

**权限**：功能权限 `PU050314_01`；数据权限：供应商、存货（都必须放行），加在明细行上；没有字段遮蔽。

## 采购价格历史 {#purchase_price_history}

按采购订单、入库单或发票的表体行列出数量、金额和单价，并给出每个存货、供应商最近一次价格，用于询价、比价和核价。

```op
POST reports/purchase_price_history
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `source`、`date_from`、`date_to` | 回显；`date_to` 缺省为登录日期 |
| `items[]` | 单据行，新的在前，见下表 |
| `count`、`truncated` | `items` 的行数；超过 `limit` 时 `truncated` 为 true |
| `last[]` | 每个（存货、供应商）区间内最近一次价格，字段同 `items`，按存货、供应商编码排序。只认数量大于 0 且金额不为 0 的行。无金额查看权限时，响应省略 `last` 和 `last_truncated` |
| `last_truncated` | `last` 超过 `limit` 时为 true |

| 单据行字段 | 含义 |
| --- | --- |
| `date`、`id`、`line_id`、`code` | 单据日期、单据 id、行 id、单号 |
| `vendor_code`、`vendor_name`、`inv_code`、`inv_name`、`unit`、`qty` | 供应商、存货、主计量单位、数量 |
| `amount`、`amount_tax` | 本币无税金额、价税合计；该行没有计价时为 null |
| `unit_price`、`unit_price_tax` | 金额 ÷ 数量（六位小数）；数量为 0 或没有金额时为 null |
| `currency` | 单据币种（金额已折成本币） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "source": "invoice", "inv": ["I0001"], "date_from": "2026-01-01"}
```

```json 响应
{"ok": true, "source": "invoice", "date_from": "2026-01-01", "date_to": "2026-09-30", "count": 1, "truncated": false,
 "items": [{"date": "2026-09-01", "id": 1000123, "line_id": 5001, "code": "0000000123", "vendor_code": "S900001",
            "vendor_name": "示例供应商甲", "inv_code": "I0001", "inv_name": "示例物料", "unit": "kg", "qty": 100.000000,
            "amount": 1000.00, "unit_price": 10.000000, "amount_tax": 1130.00, "unit_price_tax": 11.300000,
            "currency": "人民币"}],
 "last": [{"date": "2026-09-01", "id": 1000123, "line_id": 5001, "code": "0000000123", "vendor_code": "S900001",
           "vendor_name": "示例供应商甲", "inv_code": "I0001", "inv_name": "示例物料", "unit": "kg", "qty": 100.000000,
           "amount": 1000.00, "unit_price": 10.000000, "amount_tax": 1130.00, "unit_price_tax": 11.300000,
           "currency": "人民币"}],
 "last_truncated": false}
```

- `inv`、`vendor` 至少给一个。
- 缺省只含已审核单据，`include_unverified` 为 true 时不限；不含期初发票和期初入库单。
- 红字单据照实列出（数量、金额为负），不进 `last`。

**权限**：功能权限按 `source`：订单 `PU0301` / `PU0310`，入库单 `ASM0101`，发票 `PU04300108` / `PU04300208`；数据权限：供应商（可空）、存货，`source=receipt` 另按仓库（同采购入库单查询，看库存管理的仓库权限选项），不在权限内的行不参与 `items`、`last`；字段权限随来源单据，见 [U8 权限](../../guide/permissions.md)。

## 待检队列 {#inspection_pending}

来料和产品检验的待办，按单据日期从早到晚，等得最久的在前。

```op
POST reports/inspection_pending
```

<!-- params -->

| `stage` | `kind=incoming` | `kind=product` | 一行是 |
| --- | --- | --- | --- |
| `declare` 待报检 | 已审核蓝字到货单的需质检行，未报满、未关闭 | 已审核、未关闭的需质检生产订单行，未报满 | 来源行 |
| `check` 待检验 | 来料报检单行，检验数量未满 | 产品报检单行，检验数量未满 | 报检单行 |
| `receipt` 待入库 | 来料检验单的合格与让步接收数量未入完，到货行未关闭 | 产品检验单同左，生产订单行仍为审核状态 | 检验单 |

**输出**

| 列 | 含义 |
| --- | --- |
| `kind`、`stage`、`as_of` | 回显；`as_of` 是登录日期 |
| `total` | 本阶段符合过滤条件的总行数 |
| `items[].id`、`line_id`、`code`、`date` | 本阶段单据的 id、行 id、单号、单据日期（生产订单行取下达日期）。`declare`、`check` 的 `id`、`line_id` 可直接作下一步生单的来源；`receipt` 两者都是检验单 id |
| `items[].vendor_code`、`vendor_name` | 供应商；产品检验为 null |
| `items[].inv_code`、`inv_name`、`unit`、`wh_code` | 存货、仓库 |
| `items[].qty`、`done_qty`、`pending_qty` | 本行应处理、已处理（已报检 / 已检验 / 已入库）、待处理数量 |
| `items[].verified` | 本阶段单据是否已审核，按审核人是否非空判断。未审核的来料、产品报检单须在 U8 客户端审核后才能生成检验单。未审核的检验单须先完成审核才能生成入库单 |
| `items[].days` | `as_of` − `date` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "kind": "incoming", "stage": "check"}
```

```json 响应
{"ok": true, "kind": "incoming", "stage": "check", "as_of": "2026-09-27", "total": 1, "next": null,
 "items": [{"id": 1000123, "line_id": 5001, "code": "0000000123", "date": "2026-09-25", "vendor_code": "S900001",
            "vendor_name": "示例供应商甲", "inv_code": "I0001", "inv_name": "示例物料", "unit": "kg", "wh_code": "01",
            "qty": 100.000000, "done_qty": 0.000000, "pending_qty": 100.000000, "verified": true, "days": 2}]}
```

- 合并检验单在 `receipt` 阶段的数量只合计还能入库的来源，没有这样的来源时不列出。
- `date_from`、`date_to` 按本阶段单据日期过滤；`vendor` 只用于来料。
- 不良品处理单待入库不在本队列。
- 游标绑定本报表和 `kind`、`stage`、`vendor`、`inv`、`date_from`、`date_to`，换了任一项返回 400；`limit` 可以换。
- `date_to` 缺省不限。

**权限**：功能权限和数据权限按阶段取对应单据的查询规则：`declare`、`check` 同报检单（来料 `QM02010101`，产品 `QM02020101`），`receipt` 同检验单（来料 `QM02010201`，产品 `QM02020201`）；数据权限：客户、供应商、部门、存货、仓库，空值处理同该单据。没有金额列。

## 未开票采购入库 {#unbilled_receipts}

列出入库数量与已开票数量不相等的采购入库行和估价合计，`basis=settle` 时改与已结算数量比较。口径与存货核算检查 [`ia_anomalies`](stock.md#ia_anomalies) 的暂估未回冲一致，另外缺省还列采购期初入库单。

```op
POST reports/unbilled_receipts
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `basis`、`date_from`、`date_to` | 回显；`date_to` 缺省为登录日期 |
| `items[].id`、`line_id`、`code`、`date` | 入库单 id、行 id、单号、入库日期 |
| `items[].vendor_code`、`vendor_name`、`wh_code`、`wh_name`、`inv_code`、`inv_name`、`unit` | 供应商、仓库、存货 |
| `items[].qty`、`billed_qty`、`settled_qty` | 入库、已开票、已结算数量 |
| `items[].residual_qty` | `qty` − 已开票数量（`basis=settle` 时减已结算数量），可为负 |
| `items[].est_amount` | 估价 = `residual_qty` × 入库单无税单价，单价为空时按 0 计算 |
| `items[].days` | `date_to` − 入库日期 |
| `items[].opening` | 是否采购期初入库单 |
| `next` | 下一页游标 |
| `totals` | `{lines, est_amount}`，覆盖全部符合条件的行 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_to": "2026-09-30", "vendor": ["S900001"]}
```

```json 响应
{"ok": true, "basis": "invoice", "date_to": "2026-09-30", "next": null,
 "items": [{"id": 1000123, "line_id": 5001, "code": "0000000123", "date": "2026-09-01", "vendor_code": "S900001",
            "vendor_name": "示例供应商甲", "wh_code": "01", "wh_name": "示例仓库", "inv_code": "I0001",
            "inv_name": "示例物料", "unit": "kg", "qty": 100.000000, "billed_qty": 40.000000,
            "settled_qty": 40.000000, "residual_qty": 60.000000, "est_amount": 600.00, "days": 29, "opening": false}],
 "totals": {"lines": 1, "est_amount": 600.00}}
```

- 只含已审核（`cHandler` 非空）、不是库存期初的入库行；红字入库的数量、估价为负。
- 采购期初入库单（`bpufirst=1`）没有审核人，`include_opening`（缺省 true）时照列；false 时不列任何期初入库单。`ia_anomalies` 不列没有审核人的期初入库单。
- 游标绑定本报表和 `basis`、`include_opening`、`vendor`、`inv`、`wh`、`date_from`、`date_to`，换了任一项返回 400；`limit` 可以换。
- 开票、结算状态是查询时的；`date_to` 之后开的发票也算已开票。

**权限**：功能权限 `PU040305` 或 `PU050307_01`；数据权限：供应商（可空）、存货、仓库（同采购入库单查询，看库存管理的仓库权限选项）；字段权限随采购入库单（遮 `est_amount`）。

## 采购入库日报 {#purchase_receipts_daily}

按日或按月，按物料、供应商或仓库汇总采购入库。

```op
POST reports/purchase_receipts_daily
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_from`、`date_to`、`group_by`、`by` | 回显 |
| `items[].date` | `yyyy-MM-dd`，按月时 `yyyy-MM` |
| `items[].inv_code`、`inv_name`、`unit` | `by=material` |
| `items[].vendor_code`、`vendor_name` | `by=vendor` |
| `items[].wh_code`、`wh_name` | `by=warehouse` |
| `items[].qty` | 数量（主计量单位）；按供应商、仓库时单位混杂，为 null |
| `items[].amount`、`docs` | 本币无税金额、入库单张数 |
| `count`、`truncated` | 返回行数；超过 `limit` 时 `truncated` 为 true |
| `days` | 窗口内有入库的日期个数 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "by": "vendor"}
```

```json 响应
{"ok": true, "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "day", "by": "vendor", "count": 1,
 "truncated": false, "days": 1,
 "items": [{"date": "2026-09-01", "vendor_code": "S900001", "vendor_name": "示例供应商甲", "qty": null,
            "amount": 1000.00, "docs": 1}]}
```

- 缺省只含已审核、非期初的入库行，`include_unverified` 为 true 时连未审核的一起算；红字入库为负，照实相加。
- 按日期、分组编码从小到大排序。

**权限**：功能权限 `PU050307_01`；数据权限：供应商（可空）、存货、仓库（同采购入库单查询，看库存管理的仓库权限选项）；字段权限随采购入库单和采购综合统计表（遮 `amount`）。

<details markdown="1"><summary>U8 实现</summary>

**purchase_analysis**

- 发票取 `PurBillVouch(s)`，不含期初发票（`bFirst=1`）；日期取开票日期 `dPBVDate`；`amount` = Σ`iMoney`，`amount_tax` = Σ`iSum`（本币列）。
- 入库单取 `RdRecord01` / `rdrecords01`，已审核（`cHandler` 非空）、非期初（`bpufirst=0`）；日期取入库日期 `dDate`；`amount` = Σ`iPrice`。
- 数据权限列：供应商 `cVenCode`、存货 `cInvCode`。

**arrival_otif**

- 订单：`PO_Pomain.cVerifier` 非空；计划到货日 `PO_Podetails.dArriveDate`；关闭判断为订单 `cState=2`、表头或行有关闭人。
- 到货单行 `PU_ArrivalVouchs.iPOsID`（数量大于 0，已审核）与采购入库单行 `rdrecords01.iPOsID`（数量大于 0，经手人非空）取最早日期。
- `overdue[].arrived_qty` 取 `iArrQTY` 与 `iReceivedQTY + freceivedqty` 中较大者。
- 数据权限列：`cVenCode`、`cInvCode`。

**purchase_price_history**

- 订单 `PO_Pomain` / `PO_Podetails`（`dPODate`、`iNatMoney`、`iNatSum`）；入库单 `RdRecord01` / `rdrecords01`（`dDate`、`iPrice`、`iSum`）；发票 `PurBillVouch(s)`（`dPBVDate`、`iMoney`、`iSum`）。

**inspection_pending**

- 待报检：到货行 `bGsp=1`、`bInspect=0`，数量 − `fInspectQuantity`；生产订单行 `QcFlag=1`、`Status=3`，`Qty` − `DeclaredQty`。
- 待检验：`QMINSPECTVOUCHERS.BFLAG=0`，`FQUANTITY` − `FSUMCHECKQTY`。
- 待入库：`QMCHECKVOUCHER` 的 `FREGQUANTITY + FCONQUANTIY − FSUMQUANTITY`，`BPUINFLAG` / `BPROINFLAG` 为 0；合并检验的数量按 `QMMergeCheckDetail` 合计还能入库的来源（`BPROINFLAG=0`、未入完、生产订单行审核状态、存货与检验单一致）。

**unbilled_receipts**

- 已开票数量 `rdrecords01.iSumBillQuantity`，已结算数量 `iSQuantity`，单价 `iUnitCost`。

**purchase_receipts_daily**

- `RdRecord01` / `rdrecords01`，日期 `dDate`，金额 `iPrice`。

</details>

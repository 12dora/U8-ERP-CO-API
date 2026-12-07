---
title: 采购报表
summary: 采购金额统计与采购订单到货及时率。
---

采购报表只读数据库，不调用 U8 组件，单账套。两张报表都不翻页：`purchase_analysis` 用 `limit` 截断，`arrival_otif` 的分组和逾期明细各有上限。通用规则见 [报表通用参数](overview.md)。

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
| `date_from`、`date_to`、`group_by` | 回显；`date_to` 请求没给时为 null |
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
- 首次到货取已审核到货单与已审核采购入库单里最早的日期。多数订单行直接入库、不开到货单，只看到货单会把几乎所有行算成未到货，所以取较早者。准时与延迟只比日期。
- `overdue[].arrived_qty` 是订单行上记录的到货累计，含未审核单据，仅供参考：大于 0 说明有单据还没审核。
- `groups` 按订单行数从多到少；`overdue` 按计划日从早到晚。
- 建议比率（调用方算）：准时率 = `on_time ÷ arrived_lines`；到货及时率 = `on_time ÷ (lines − not_due)`。部分账套的计划日等于订单日期（未维护到货日期），此时几乎所有行都是 `late`，是数据没有维护计划日。

**权限**：功能权限 `PU050314_01`；数据权限：供应商、存货（都必须放行），加在明细行上；没有字段遮蔽。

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

</details>

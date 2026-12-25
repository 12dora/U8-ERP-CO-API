---
title: 库存与存货核算报表
summary: 库存台账、收发存、货位与批次存量、库龄、库存展望，以及存货核算的流水账、明细账、发出商品和检查。
---

库存报表（`stock_ledger`、`stock_summary`、`position_stock`、`batch_stock`、`stock_age`、`stock_forecast`）读数据库中的收发记录和现存量。存货核算报表（`ia_*`）读已记账的存货核算账表。

所有报表只查数据库，不调用 U8 组件，也不写数据。公共参数、翻页和金额格式见 [报表通用参数](overview.md)。

`stock_ledger` 与 `stock_summary` 共用同一份收发记录，来源是七类单据的表头和表体：

- 采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库、库存期初。
- 调拨、盘点、形态转换在 U8 里生成其他入库或其他出库，不另算。

- 缺省只算已审核单据，此时按（仓库、存货）合计与现存量一致；`include_unverified` 为 true 时连未审核的一起算（期初也含）。
- 数量按单据原数：红字入库是负的入库，红字出库是负的出库。

库存报表的数据权限按仓库、存货过滤（同 `stock/current`）。`stock_ledger` 的存货不在授权内时返回 403。

### 存货核算账表 {#ia}

`ia_journal`、`ia_ledger`、`ia_en_summary` 只查已记账的账表数据。数量六位小数，金额为本币两位小数，单位成本六位小数，日期 `yyyy-MM-dd`。三个报表共有的字段：

| 字段 | 说明 |
| --- | --- |
| `fiscal_year` | 必填，2000 到 2099 |
| `period_from`、`period_to` | 必填，1 到 12，`period_from` 不大于 `period_to`。期间是存货核算的记账期间，单据日期可能不在该月 |
| `wh` | 仓库编码，1 到 10 个字符 |
| `after`、`limit` | 翻页，`limit` 1 到 1000，缺省 200。翻页时其他条件保持不变，见 [翻页](overview.md#paging) |

| 报表 | 数据权限 | 字段权限 |
| --- | --- | --- |
| `ia_journal` | 存货（必需）、仓库（可空） | 遮金额和单价 |
| `ia_ledger` | 没有所查存货的权限返回 403；仓库（可空），没有权限的仓库不列示，也不计入期初、合计和结存 | 同上 |
| `ia_en_summary` | 存货、仓库、客户（均必需） | 同上；金额被遮时 `nonzero` 只按数量判断 |

字段权限遮蔽时，金额和单价为 null，响应带 `masked_fields`，数量仍返回。规则见 [U8 权限](../../guide/permissions.md)。

## 库存台账 {#stock_ledger}

列出一个存货在日期区间内的每一行收发，带期初和逐行结存。

```op
POST reports/stock_ledger
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `inv`、`inv_name`、`inv_std`、`wh`、`batch` | 查询的存货（编码、名称、规格）和回显的仓库、批号条件 |
| `date_from`、`date_to`、`include_unverified` | 回显查询条件 |
| `opening` | `date_from` 之前的结存 |
| `carry` | 本页第一行之前的结存。第一页等于 `opening`，之后按游标重算 |
| `closing` | 区间期末结存，只在最后一页给出，其余页为 null |
| `items[].date` | 收发日期 |
| `items[].type` | `purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`sale_out`、`stock_opening` |
| `items[].id`、`items[].line_id` | 单据 id、表体行 id |
| `items[].code` | 单据号 |
| `items[].wh_code`、`items[].wh_name`、`items[].batch` | 仓库、批号 |
| `items[].rd_code` | 收发类别 |
| `items[].source` | 来源，如 `调拨`、`生产订单` |
| `items[].verified` | 是否已审核 |
| `items[].in_qty`、`items[].out_qty` | 入库、出库数量 |
| `items[].balance` | 本行之后的结存 |
| `next` | 下一页游标，末页省略（直连桥为 null） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "inv": "I0001", "date_from": "2026-09-01", "date_to": "2026-09-30", "wh": "W01"}
```

```json 响应
{"ok": true, "inv": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "wh": "W01", "batch": null,
 "date_from": "2026-09-01", "date_to": "2026-09-30", "include_unverified": false,
 "opening": 120.0, "carry": 120.0, "closing": 150.0,
 "items": [
  {"date": "2026-09-03", "type": "purchase_in", "id": 1000123, "line_id": 2000456, "code": "0000000123", "wh_code": "W01", "wh_name": "原料库",
   "batch": null, "rd_code": "101", "source": "采购订单", "verified": true, "in_qty": 50.0, "out_qty": 0.0, "balance": 170.0},
  {"date": "2026-09-12", "type": "material_out", "id": 1000130, "line_id": 2000471, "code": "0000000131", "wh_code": "W01", "wh_name": "原料库",
   "batch": null, "rd_code": "201", "source": "生产订单", "verified": true, "in_qty": 0.0, "out_qty": 20.0, "balance": 150.0}],
 "next": null}
```

- `date_to` 早于 `date_from` 返回 400 `bad_request`；存货不存在返回 404 `not_found`。
- 按日期、表体行 id 排序。七类表体共用一个号段，行 id 不重复。
- 不给 `wh` 时全部仓库合在一起滚动结存。

**权限**：功能权限 `ST020102_03`、`ST020102_04`（打印 / 输出）任一；数据权限按仓库、存货；字段权限不遮蔽。

## 收发存汇总表 {#stock_summary}

按存货（缺省再按仓库）汇总日期区间的期初、入库、出库、结存数量，可附存货核算金额。

```op
POST reports/stock_summary
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_from`、`date_to`、`by_wh`、`include_unverified` | 回显查询条件 |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std`、`items[].inv_class` | 存货编码、名称、规格、分类 |
| `items[].unit` | 计量单位名称 |
| `items[].wh_code`、`items[].wh_name` | 仓库；`by_wh=false` 时均为 null |
| `items[].opening`、`items[].in_qty`、`items[].out_qty`、`items[].closing` | 期初、入库、出库、结存；`closing` = 期初 + 入库 − 出库 |
| `items[].opening_amt`、`items[].in_amt`、`items[].out_amt`、`items[].closing_amt` | 存货核算金额，仅在可给金额时出现，见下 |
| `amount_basis`、`amount_reason`、`amount_note` | 只在带 `include_amount` 时出现：金额口径、不能给金额的原因、中文说明 |
| `masked_fields` | 金额被遮蔽时为 `["amount"]` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "wh": "W01", "include_amount": true}
```

```json 响应
{"ok": true, "date_from": "2026-09-01", "date_to": "2026-09-30", "by_wh": true, "include_unverified": false, "amount_basis": "month",
 "items": [{"inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "inv_class": "01", "unit": "千克",
   "wh_code": "W01", "wh_name": "原料库", "opening": 120.0, "in_qty": 50.0, "out_qty": 20.0, "closing": 150.0,
   "opening_amt": 1200.0, "in_amt": 520.0, "out_amt": 210.0, "closing_amt": 1510.0}],
 "next": null}
```

- 按存货、仓库编码排序。数量来自已审核的收发记录；`date_to` 为今天时 `closing` 等于现存量。
- 带 `include_amount` 时，只调金额、不动数量的行（如存货核算的调整单）也会被 `nonzero` 去掉。要与存货核算金额合计一致，传 `nonzero: false`。
- 金额与数量是两个口径：数量来自已审核收发记录，金额来自存货核算记账。整月已记账时两者对得上；数量以 `opening`、`in_qty`、`out_qty`、`closing` 为准。
- 没有存货核算查询权限时不返回 403：`amount_basis` 为 `month` 的响应里四项金额为 null，带 `masked_fields: ["amount"]`。

**金额口径**

整月、区间内每个月都已记账、起始月期初有数据时，`amount_basis` 为 `month`，每项给出四项金额（本币，两位小数）：

- `closing_amt` 取末月结存金额；`opening_amt` 取起始月上一个月的结存金额。
- `in_amt`、`out_amt` 是区间各月入库、出库金额之和。`opening_amt + in_amt − out_amt = closing_amt`。
- 起始月为 1 月、或存货核算年中启用而上一个月没有数据时，`opening_amt` 取同年的年初结转行，两者之间不能有别的月份。
- 存货核算里没有这个存货（仓库）的行，四项金额为 0。
- 金额只含操作员有数据权限的仓库、存货（与数量同一规则）；`by_wh=false` 时只加有权限的仓库。

不能给金额时，各项没有金额字段，响应带 `amount_basis` 和 `amount_note`。不带 `include_amount` 时响应没有 `amount_basis`、`amount_reason`、`amount_note`。

| `amount_basis` | `amount_reason` | 情形 |
| --- | --- | --- |
| `partial` | `range` | 区间不是整月（缺省的 `date_to` 是登录日期，一般不是月末） |
| `partial` | `unbooked` | 区间内有月份存货核算未记账 |
| `partial` | `no_base` | 没有期初月份的数据（起始月上一个月和年初结转行都没有） |
| `no_wh` | null | 存货核算不按仓库记账（区间内有仓库为空的行），而 `by_wh=true` 或带了 `wh`。`by_wh=false` 且不带 `wh` 时可取每个存货的金额 |

**权限**：功能权限 `ST020301_01`；数据权限按仓库、存货；字段权限：金额需存货核算查询权限 `IA3011_01`，没有时金额为 null。

## 货位存量 {#position_stock}

按货位列出存货、批次的结存数量。

```op
POST reports/position_stock
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `items[].id` | 货位存量记录主键，翻页按它排序 |
| `items[].wh_code`、`items[].wh_name` | 仓库 |
| `items[].position`、`items[].position_name` | 货位 |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std` | 存货 |
| `items[].batch` | 批号 |
| `items[].free1` 到 `items[].free10` | 自由项 |
| `items[].qty`、`items[].qty_aux` | 数量、辅计量数量 |
| `items[].made_date`、`items[].valid_until`、`items[].expires` | 生产日期、失效日期、有效期至（均为 `yyyy-MM-dd`，可为 null） |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "wh": "W01", "position": "A01", "limit": 50}
```

```json 响应
{"ok": true, "items": [{"id": 301, "wh_code": "W01", "wh_name": "原料库", "position": "A0101", "position_name": "A 区 1 排",
  "inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "batch": "B2609", "free1": null, "free2": null, "free3": null,
  "free4": null, "free5": null, "free6": null, "free7": null, "free8": null, "free9": null, "free10": null,
  "qty": 80.0, "qty_aux": null, "made_date": "2026-08-20", "valid_until": "2027-08-19", "expires": "2027-08-19"}],
 "next": null}
```

- `position` 是货位编码前缀（含下级货位）：1 到 40 个字符，不含控制字符，`%`、`_` 按字面匹配。
- 只含已指定货位的数量。入库后尚未指定货位的部分只在现存量里，所以货位合计可能小于现存量。

**权限**：功能权限 `ST020107_01`（货位存量）、`ST010812_01`（货位汇总表）任一；数据权限按仓库、存货。

## 批次存量 {#batch_stock}

按仓库、存货、批号汇总现存量，带生产日期和失效日期，用于保质期预警。

```op
POST reports/batch_stock
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `items[].wh_code`、`items[].wh_name` | 仓库 |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std` | 存货 |
| `items[].batch` | 批号 |
| `items[].qty`、`items[].qty_aux`、`items[].qty_frozen` | 现存数量、辅计量数量、冻结数量（均为数字，无值时为 0） |
| `items[].made_date`、`items[].valid_until`、`items[].expires` | 生产日期、失效日期、有效期至（均为 `yyyy-MM-dd`，可为 null）；多行合并时各取最早 |
| `items[].rows` | 合并的现存量行数 |
| `expiring_before` | 回显请求的 `expiring_before`，没给时为 null |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "expiring_before": "2026-12-31"}
```

```json 响应
{"ok": true, "expiring_before": "2026-12-31", "items": [{"wh_code": "W01", "wh_name": "原料库", "inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg",
  "batch": "B2609", "qty": 80.0, "qty_aux": 0.0, "qty_frozen": 0.0, "made_date": "2026-08-20", "valid_until": "2026-11-30",
  "expires": "2026-11-30", "rows": 1}],
 "next": null}
```

- 只取有批号的行，按（仓库、存货、批号）合并自由项不同的行；按仓库、存货、批号排序。
- 可用量等逐行口径用 `stock/current`（可按 `batch` 过滤）。

**权限**：功能权限 `ST020305_01`、`ST020107_01` 任一；数据权限按仓库、存货。

## 库龄分析 {#stock_age}

按（存货，仓库）列出现存量的库龄、呆滞和库存金额，并给出库龄分段合计、呆滞合计和总计。

```op
POST reports/stock_age
```

<!-- params -->

登录日期（`date`）作为计算日期，不分页。

**输出**

| 列 | 含义 |
| --- | --- |
| `as_of` | 计算日期（登录日期） |
| `cost_month` | 成本取自的存货核算月份 `yyyy-MM`；没有已记账月份时为 null，所有金额为 null |
| `by_wh`、`idle_days` | 回显查询条件 |
| `sort` | 实际使用的排序。没有金额权限时一律按库龄排，避免排名泄露金额高低 |
| `count`、`truncated` | 返回行数；`truncated` 为 true 表示全部行多于 `limit` |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std`、`items[].unit` | 存货 |
| `items[].wh_code`、`items[].wh_name` | 仓库；`by_wh=false` 时没有 |
| `items[].qty` | 现存量（六位小数） |
| `items[].last_in`、`items[].last_out` | 最后一次入库、出库日期，没有记录为 null |
| `items[].age_days` | 库龄天数，没有入库记录为 null |
| `items[].idle` | 是否呆滞 |
| `items[].unit_cost`、`items[].amount` | 单位成本（六位小数）、金额（本币，两位小数） |
| `buckets[].from_days`、`buckets[].to_days` | 分段起止天数（含）：第一段 `from_days` 为 0，最后一段 `to_days` 为 null |
| `buckets[].items`、`buckets[].amount` | 该段行数、金额 |
| `idle_total`、`total` | 各为 `{items, amount}`：呆滞合计、总计 |
| `uncosted_items` | `amount` 为 null 的行数；无金额权限时为 null |
| `masked_fields` | 没有金额权限时为 `["amount"]` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "idle_days": 180, "buckets": [30, 90, 180], "limit": 100}
```

```json 响应
{"ok": true, "as_of": "2026-09-30", "cost_month": "2026-09", "by_wh": true, "idle_days": 180, "sort": "amount", "count": 1, "truncated": false,
 "items": [{"inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "unit": "千克", "wh_code": "W01", "wh_name": "原料库",
   "qty": 150.0, "last_in": "2026-09-03", "last_out": "2026-09-12", "age_days": 27, "idle": false, "unit_cost": 10.066667, "amount": 1510.0}],
 "buckets": [{"from_days": 0, "to_days": 30, "items": 1, "amount": 1510.0}, {"from_days": 31, "to_days": 90, "items": 0, "amount": 0.0},
   {"from_days": 91, "to_days": 180, "items": 0, "amount": 0.0}, {"from_days": 181, "to_days": null, "items": 0, "amount": 0.0}],
 "idle_total": {"items": 0, "amount": 0.0}, "total": {"items": 1, "amount": 1510.0}, "uncosted_items": 0}
```

- `items` 按 `sort` 排序后取前 `limit` 行；`buckets`、`idle_total`、`total` 覆盖全部行。同值再按存货、仓库编码。
- 现存量行数超过 50000 返回 400 `bad_request`，请用 `wh`、`inv`、`inv_class` 缩小范围。
- 没有金额权限时 `unit_cost`、`amount` 及各合计的 `amount` 为 null，不返回 403。

**口径**

- 现存量：按存货、仓库合并批次，数量不为 0 的行。负库存照列，金额为负。
- 库龄 = 登录日期 − 最后一次已审核入库的日期。入库包括采购入库、其他入库、产成品入库、库存期初。红字不算。调拨、盘点、形态转换在 U8 里生成其他入库或出库，所以调入也刷新入库日期。
- 没有入库记录的行 `age_days` 为 null，分段归最后一段。`by_wh=false` 时取各仓里最近一次入库。
- 呆滞：最后一次已审核出库（其他出库、材料出库、销售出库，红字不算）至今不少于 `idle_days` 天。
  - 从没出过库的按最后入库日期算，刚入库的不算呆滞。
  - 入库也没有记录的算呆滞。
- 金额 = `qty` × 成本月份的结存单价。
  - 成本月份是不晚于登录月份的最近一个已记账的存货核算月份。
  - 该月（存货，仓库）数量为 0 时用该存货各仓合计的单价；仍没有则 `unit_cost`、`amount` 为 null。
- 分段、呆滞和总计的 `amount` 只加有成本的行；某组有行却一行也没有成本时，该组 `amount` 为 null。
- `by_wh=false` 时 `unit_cost` 是加权单价。

**权限**：功能权限 `ST020205_01`、`ST020204_01` 任一；数据权限按仓库、存货；字段权限：金额另需存货核算查询权限 `IA3011_01`。

## 库存展望 {#stock_forecast}

按存货（缺省再按仓库）给出现存量、截止日期的预计入库和预计出库，来源分开列出，并算出可用量。

```op
POST reports/stock_forecast
```

<!-- params -->

`date_to` 缺省为登录日期（`date`）。按存货、仓库编码排序翻页：响应的 `next` 原样放进下一页的 `after`，末页省略（直连桥为 null）。`timeline` 为 true 时 `limit` 最多 100、缺省 50。

**输出**

| 列 | 含义 |
| --- | --- |
| `date_to`、`by_wh`、`include_frozen` | 实际使用的查询条件 |
| `sale_order_checked`、`mo_state_checked` | 实际用的库存选项：销售订单、生产订单是否只算已审核（见口径） |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std`、`items[].inv_class`、`items[].unit` | 存货 |
| `items[].wh_code`、`items[].wh_name` | 仓库；没有仓库的预计收发为 null，`by_wh=false` 时都为 null |
| `items[].on_hand` | 现存量（六位小数，其余数量同） |
| `items[].in_po`、`items[].in_arrival`、`items[].in_mo` | 预计入库：采购订单未到货、到货单未入库（减去未入库的采购退货，可能为负）、生产订单未入库 |
| `items[].in_total` | 预计入库合计 |
| `items[].out_so`、`items[].out_dispatch`、`items[].out_mo_alloc` | 预计出库：销售订单未发货、发货单未出库、生产订单子件未领 |
| `items[].out_total` | 预计出库合计 |
| `items[].available` | 可用量 = `on_hand` + `in_total` − `out_total` |
| `items[].events[]` | 只在 `timeline` 为 true 时有：`date`、`kind`（`po`、`arrival`、`mo`、`so`、`dispatch`、`mo_alloc`）、`qty_in`、`qty_out`、`balance`（该笔之后的可用量）；按日期升序，同一天先入后出，最后一笔的 `balance` 等于 `available` |
| `next` | 下一页游标，末页省略（直连桥为 null） |
| `totals` | 全部符合条件的行的合计：`rows`、`on_hand`、`in_total`、`out_total`、`available` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "inv": ["I0001"], "date_to": "2026-09-30", "timeline": true, "limit": 20}
```

```json 响应
{"ok": true, "date_to": "2026-09-30", "by_wh": true, "include_frozen": false, "sale_order_checked": false, "mo_state_checked": false,
 "items": [
  {"inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "inv_class": "01", "unit": "千克", "wh_code": "W01", "wh_name": "原料库",
   "on_hand": 150.0, "in_po": 0.0, "in_arrival": 20.0, "in_mo": 0.0, "in_total": 20.0,
   "out_so": 0.0, "out_dispatch": 30.0, "out_mo_alloc": 0.0, "out_total": 30.0, "available": 140.0,
   "events": [{"date": "2026-09-20", "kind": "arrival", "qty_in": 20.0, "qty_out": 0.0, "balance": 170.0},
              {"date": "2026-09-25", "kind": "dispatch", "qty_in": 0.0, "qty_out": 30.0, "balance": 140.0}]},
  {"inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "inv_class": "01", "unit": "千克", "wh_code": null, "wh_name": null,
   "on_hand": 0.0, "in_po": 100.0, "in_arrival": 0.0, "in_mo": 0.0, "in_total": 100.0,
   "out_so": 40.0, "out_dispatch": 0.0, "out_mo_alloc": 0.0, "out_total": 40.0, "available": 60.0,
   "events": [{"date": "2026-09-28", "kind": "po", "qty_in": 100.0, "qty_out": 0.0, "balance": 100.0},
              {"date": "2026-09-29", "kind": "so", "qty_in": 0.0, "qty_out": 40.0, "balance": 60.0}]}],
 "next": null, "totals": {"rows": 2, "on_hand": 150.0, "in_total": 120.0, "out_total": 70.0, "available": 200.0}}
```

- 采购订单、销售订单行没有仓库：`by_wh=true` 时这部分单列一行，`wh_code` 为 null；指定 `wh` 时不含它们。
- 缺省去掉现存量、预计入库、预计出库都为 0 的行（`nonzero`）；劳务类存货不列。
- 日期早于登录日期的未结单据照算，按单据自己的日期计入（逾期不丢）。

**口径**

- 现存量取现存量表：整行冻结的不算，其余扣冻结量；`include_frozen` 为 true 时取整表数量。
- 预计入库（日期取括号内）：
  - 采购订单未到货 = 数量 − 直接入库 − 到货净额（计划到货日期，空时取采购订单日期），小于等于 0 不计。到货净额取累计到货（已减去退货）与「经到货入库 − 累计退货」中较大的。
  - 到货单未入库 = 数量 − 拒收 − 合格入库 − 不合格入库（到货单日期），小于等于 0 不计。
  - 采购退货单还没做红字入库的数量按负数计入 `arrival`（退货单日期），相抵方式同 U8 待入库视图：退货保存时订单行累计到货已减少（该数量重新算作订单未到货），货要么还记在到货单待入库里、要么还记在现存量里。来自采购订单的退货行不要求审核，其余要已审核；到货拒收单不计。
  - 生产订单未入库 = 数量 − 合格入库累计（完工日期，空时依次取开工日期、制单日期）。
- 预计出库（日期取括号内）：
  - 销售订单未发货 = 数量 − 累计发货（预发货日期，空时取销售订单日期）。
  - 发货单未出库 = 数量 − 累计出库（发货日期）。
  - 生产订单子件未领 = 计划用量 − 已领数量，副产品不算（子件需求开始日期，空时依次取订单行开工日期、制单日期）。
- 订单行的累计到货、累计发货在到货单、发货单上继续往下走，每一段数量只算一次。
- 已关闭的单据和行不算；采购订单、到货单、发货单还要已审核（退货行见上）。
- 销售订单是否只算已审核，取决于库存选项「是否包含未审核销售订单」：为假（缺省）时只算已审核（`sale_order_checked` 为 true），为真时连未审核的也算（为 false）。
- 生产订单取决于库存选项「库存展望是否检查生产订单状态」：为真时只算已审核（`mo_state_checked` 为 true），为假时只排除已关闭的。
- 不含调拨在途、委外、进口订单和需求预留。
- 可用量与 `stock/current` 的 `qty_forecast_available`（用现存量表上的待入、待出累计列）不是同一个数。

**权限**：功能权限 `ST020303_01`；数据权限按仓库（没有仓库的预计收发放行）、存货，在按仓库合并之前就过滤，所以 `by_wh=false` 时的各行、合计和 `timeline` 明细同样只含有权限的仓库；没有字段权限遮蔽的金额。

## 存货流水账 {#ia_journal}

按记账期间列出存货核算已记账的收发明细。共有字段和权限见 [存货核算账表](#ia)。

```op
POST reports/ia_journal
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to`、`inv`、`wh`、`vou_type`、`date_from`、`date_to` | 回显查询条件 |
| `totals` | 过滤范围内全部记录的 `count`、`in_qty`、`out_qty`、`in_amt`、`out_amt`，与翻页无关 |
| `items[].date`、`items[].period` | 单据日期、记账期间 |
| `items[].vou_type`、`items[].code` | 单据类型代码、单据号 |
| `items[].inv_code`、`items[].inv_name` | 存货 |
| `items[].wh_code`、`items[].wh_name`、`items[].batch` | 仓库、批号 |
| `items[].bus_type` | 业务类型 |
| `items[].in_qty`、`items[].out_qty`、`items[].in_amt`、`items[].out_amt` | 收入、发出数量和金额 |
| `items[].unit_cost` | 单位成本 |
| `items[].pz_id` | 凭证业务号 |
| `items[].line_id` | 记录号 |
| `items[].balance`、`items[].balance_amt` | 结存数量、金额，条件见下 |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "inv": "I0001", "wh": "W01"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9, "inv": "I0001", "wh": "W01", "vou_type": null, "date_from": null, "date_to": null,
 "totals": {"count": 1, "in_qty": 50.0, "out_qty": 0.0, "in_amt": 520.0, "out_amt": 0.0},
 "items": [{"date": "2026-09-03", "period": 9, "vou_type": "01", "code": "0000000123", "inv_code": "I0001", "inv_name": "样品物料",
   "wh_code": "W01", "wh_name": "原料库", "batch": null, "bus_type": "普通采购", "in_qty": 50.0, "out_qty": 0.0, "in_amt": 520.0, "out_amt": 0.0,
   "unit_cost": 10.4, "pz_id": null, "line_id": 3001, "balance": 170.0, "balance_amt": 1720.0}],
 "next": null}
```

- 不带 `inv` 时 `period_from` 必须等于 `period_to`，否则 400 `bad_request`。
- 指定 `inv` 且没有带 `vou_type`、`date_from`、`date_to` 时，每行另有结存 `balance`、`balance_amt`（口径同 [`ia_ledger`](#ia_ledger)）；其他情况不给结存。
- 只含已记账的记录。未记账单据见 [`ia_anomalies`](#ia_anomalies) 的 `unbooked`。年初结存行（记账期间 0）不在 1 到 12 期里，不列。
- 按期间、单据日期、记录号排序。

**权限**：功能权限 流水账查询 `IA3004_01`；数据权限、字段权限见 [存货核算账表](#ia)。

## 存货明细账 {#ia_ledger}

查一个存货若干记账期间的收发明细，带期初结存和逐行结存的数量、金额。共有字段和权限见 [存货核算账表](#ia)。

```op
POST reports/ia_ledger
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to`、`wh`、`batch` | 回显查询条件 |
| `inv`、`inv_name`、`inv_std` | 存货编码、名称、规格 |
| `opening` | `{qty, amt}`：`period_from` 之前的结存 |
| `carry` | `{qty, amt}`：本页第一行之前的结存，由服务端按游标现算 |
| `closing` | `{qty, amt}`：期末结存，只在最后一页给出 |
| `period_in_qty`、`period_out_qty`、`period_in_amt`、`period_out_amt` | 所选期间全部记录的收发合计 |
| `items[]` | 字段同 [`ia_journal`](#ia_journal) 的 `items`（不含 `inv_code`、`inv_name`），另有 `balance`、`balance_amt` |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "inv": "I0001"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9, "inv": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "wh": null, "batch": null,
 "opening": {"qty": 120.0, "amt": 1200.0}, "carry": {"qty": 120.0, "amt": 1200.0}, "closing": {"qty": 170.0, "amt": 1720.0},
 "period_in_qty": 50.0, "period_out_qty": 0.0, "period_in_amt": 520.0, "period_out_amt": 0.0,
 "items": [{"date": "2026-09-03", "period": 9, "vou_type": "01", "code": "0000000123", "wh_code": "W01", "wh_name": "原料库", "batch": null,
   "bus_type": "普通采购", "in_qty": 50.0, "out_qty": 0.0, "in_amt": 520.0, "out_amt": 0.0, "unit_cost": 10.4, "pz_id": null, "line_id": 3001,
   "balance": 170.0, "balance_amt": 1720.0}],
 "next": null}
```

- 存货不存在返回 404 `not_found`。
- `opening` 含年初结存：年初结存加之前各期间的收发。年初结存取期间 0 的期初结存单（期初暂估单已含在结存里，不重复累计）。
- 结存逐行累计收入减发出。入库调整、出库调整只有金额。

**权限**：功能权限 存货明细账查询 `IA3002_01`；数据权限、字段权限见 [存货核算账表](#ia)。

## 发出商品汇总表 {#ia_en_summary}

按存货、仓库、客户汇总发出商品账若干记账期间的期初、借方、贷方、期末数量和金额。共有字段和权限见 [存货核算账表](#ia)。

```op
POST reports/ia_en_summary
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to`、`by_wh`、`by_customer`、`nonzero` | 回显查询条件 |
| `sale_costing` | 账套的销售成本核算方式 |
| `totals` | 过滤范围内全部分组行的 `count` 和八个数值（`opening`、`in_qty`、`out_qty`、`closing` 及对应 `_amt`） |
| `items[].inv_code`、`items[].inv_name` | 存货 |
| `items[].wh_code`、`items[].wh_name` | 仓库；未按仓库分行时为 null |
| `items[].cus_code`、`items[].cus_name` | 客户；未按客户分行时为 null |
| `items[].opening`、`items[].in_qty`、`items[].out_qty`、`items[].closing` | 期初、借方（发出）、贷方、期末数量 |
| `items[].opening_amt`、`items[].in_amt`、`items[].out_amt`、`items[].closing_amt` | 对应金额 |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "customer": "C900001"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9, "by_wh": true, "by_customer": true, "nonzero": true, "sale_costing": "发货单",
 "totals": {"count": 1, "opening": 0.0, "in_qty": 30.0, "out_qty": 10.0, "closing": 20.0, "opening_amt": 0.0, "in_amt": 300.0, "out_amt": 100.0, "closing_amt": 200.0},
 "items": [{"inv_code": "I0001", "inv_name": "样品物料", "wh_code": "W01", "wh_name": "原料库", "cus_code": "C900001", "cus_name": "样品客户",
   "opening": 0.0, "in_qty": 30.0, "out_qty": 10.0, "closing": 20.0, "opening_amt": 0.0, "in_amt": 300.0, "out_amt": 100.0, "closing_amt": 200.0}],
 "next": null}
```

- `in` 是借方（发出），`out` 是贷方（开票结转、冲回、调整）；`closing = opening + in − out`。
- `opening` 是该年度年初余额（期间 0 的行只取借方列）加 `period_from` 之前各期间的借贷。
- 按销售出库单核算的账套没有发出商品账，`items` 为空；不会用销售出库单的账代替。
- `nonzero` 去掉期初、借方、贷方的数量和金额全为 0 的行。按存货、仓库、客户编码排序。

**权限**：功能权限 发出商品汇总表查询 `IA3018_01`；数据权限、字段权限见 [存货核算账表](#ia)。

## 存货核算检查 {#ia_anomalies}

列出暂估未回冲的采购入库行和存货核算未记账的库存单据行。

```op
POST reports/ia_anomalies
```

<!-- params -->

不分页：两张清单各按 `limit` 截断，`count` 是全部行数。金额为本币两位小数，数量六位小数，日期 `yyyy-MM-dd`。响应里值为 null 的顶层字段不出现，明细里的 null 照常给出。

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period` | 回显查询的会计年度、期间 |
| `period_end` | 期间最后一天 |
| `billing_as_of` | 开票状态（`billed_qty`）的时点，即登录日期 |
| `unbilled.count`、`unbilled.est_amount` | 暂估未回冲的全部行数、全部行的估价合计 |
| `unbilled.order` | `unbilled.items` 的排序：`est_amount` 按估价从大到小；金额被字段权限遮蔽时为 `date`（按日期） |
| `unbilled.items[].code`、`.date`、`.vendor_name` | 入库单号、日期、供应商 |
| `unbilled.items[].inv_code`、`.inv_name`、`.unit` | 存货、计量单位 |
| `unbilled.items[].qty`、`.billed_qty`、`.residual_qty` | 入库数量、已开票数量、`qty − billed_qty` |
| `unbilled.items[].est_amount` | `residual_qty` × 入库单行无税单价 |
| `unbilled.items[].days` | 期末日 − 入库日期 |
| `unbooked.count` | 未记账单据的全部行数 |
| `unbooked.items[].type` | `purchase_in`、`other_in`、`other_out`、`product_in`、`material_out`、`sale_out` |
| `unbooked.items[].code`、`.date`、`.wh_name` | 单号、日期、仓库 |
| `unbooked.items[].inv_code`、`.inv_name`、`.unit`、`.qty` | 存货、计量单位、数量 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 9, "limit": 20}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period": 9, "period_end": "2026-09-30", "billing_as_of": "2026-09-30",
 "unbilled": {"count": 1, "est_amount": 520.0, "order": "est_amount", "items": [{"code": "0000000123", "date": "2026-09-03", "vendor_name": "样品供应商", "inv_code": "I0001",
   "inv_name": "样品物料", "unit": "千克", "qty": 50.0, "billed_qty": 0.0, "residual_qty": 50.0, "est_amount": 520.0, "days": 27}]},
 "unbooked": {"count": 0, "items": []}}
```

- `unbilled`：已审核的采购入库单行，不含库存期初，入库日期在期末及以前，入库数量不等于已开票数量。
  - 采购发票未到的正常入库也在其中。按 `order` 排序，再按日期、单号。
  - 红字入库未开红字发票时 `residual_qty`、`est_amount` 为负数，照实计入合计，排在最后。
  - `billed_qty` 是查询时的当前开票状态，不是期末当天的：查过去的期间时，期末之后才开的发票已经算进去。
- `unbooked`：已审核、非库存期初、日期在本期、数量不为 0 的单据行，在存货核算明细里找不到。按日期从早到晚。
  - 数量为 0 的行、不参与成本核算的仓库的单据，存货核算不记账，不算。
  - 本期存货核算未做单据记账时，本期单据都会列出。
  - 出库单红字行数量为负。


**权限**：功能权限 `IA3017_01`、`IA3011_01` 任一；数据权限：供应商（可空）、存货（必需）、仓库（可空），两张清单都按，`count`、`est_amount` 只含有权限的行；字段权限：只对 `unbilled` 段生效（金额，随采购入库单）。

<details markdown="1"><summary>U8 实现</summary>

**登录子系统**：

- `stock_ledger`、`stock_summary`、`position_stock`、`batch_stock`、`stock_age`、`stock_forecast` 登录 ST。
- `ia_journal`、`ia_ledger`、`ia_en_summary`、`ia_anomalies` 登录 IA（`ia_anomalies` 同 `ia/post`）。

**stock_ledger / stock_summary**

- 七类单据为采购入库 01、其他入库 08、其他出库 09、产成品入库 10、材料出库 11、销售出库 32、库存期初 34，读表头 + 表体（`RdRecord*` / `rdrecords*`）。
- 已审核的判断是表头 `cHandler` 非空。已审核时按（仓库、存货）合计与现存量 `CurrentStock.iQuantity` 一致。
- `stock_ledger` 按日期、表体 `AutoID` 排序。

**stock_summary 金额**：取自 `IA_Summary`。

- `closing_amt` = 末月 `iMoney`；`opening_amt` = 起始月上一个月的 `iMoney`，回退行为年初结转行 `iMonth=0`。
- `in_amt`、`out_amt` = 区间各月 `iIMoney`、`iOMoney` 之和。
- 已记账判断为各月 `iPeriod=1`。
- 金额需要的存货核算查询权限功能点是 `IA3011_01`。

**position_stock**：来源 `InvPositionSum`，按其主键翻页。

**batch_stock**：来源 `CurrentStock`，只取有批号的行；`rows` 是合并的 `CurrentStock` 行数。

**stock_age**

- 现存量取 `CurrentStock`；`CurrentStock.dMdate` 是空的，不用。
- 入库类型 01、08、10、34，出库类型 09、11、32。
- 成本月份 = 不晚于登录月份的最近一个已记账（`IA_Summary.iPeriod=1`）的存货核算月份；单价 = 该月（存货，仓库）的 `iMoney / iNum`。

**ia_journal / ia_ledger**：只含 `IA_Subsidiary` 里已记账的记录。年初结存为期间 0 的期初结存单。

**ia_en_summary**：来源发出商品账 `IA_EnSubsidiary`；`in` 是借方，`out` 是贷方；`sale_costing` 是存货核算选项「销售成本核算方式」（`AccInformation` 的 IA `bSaleType`）。年初余额为期间 0 的行的借方列。

**ia_anomalies**

- 暂估未回冲：已审核（`cHandler` 非空）、非库存期初（`bIsSTQc` = 1 排除）的采购入库单行，已开票数量为 `iSumBillQuantity`（空按 0），单价为 `iUnitCost`。
- 未记账判断：`IA_Subsidiary.ID` 是单据行 `AutoID`，单据类型前缀对得上；销售出库在存货核算里的类型是 3201。
- 不参与成本核算的仓库是 `Warehouse.bInCost` = 0。


</details>

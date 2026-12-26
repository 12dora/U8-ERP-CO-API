---
title: 货位流水
summary: 读取货位收发记录，可按仓库、货位、存货、批号、来源单据、日期过滤和增量读取。
---

`stock/position_moves` 读取货位收发记录，一行是一张单据的一行在一个货位上的收或发。货位的当前结存用[货位存量](../reports/stock.md#position_stock)。

功能权限与数据权限同货位存量：按仓库和存货过滤。

## 货位流水 {#moves}

按主键分页读取货位收发记录。

```op
POST stock/position_moves
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "wh": "W01", "position": "A1", "date_from": "2026-01-01", "limit": 100}
```

```json 响应
{"ok": true,
 "items": [{"id": 2001, "doc_type": "other_out", "vouch_type": "09", "doc_id": "1000123", "line_id": "1000456",
            "date": "2026-01-05", "direction": "out", "wh_code": "W01", "position": "A101", "inv_code": "I0001",
            "batch": "", "qty": "2", "qty_aux": null, "handler": "张三", "ufts": "25131150"}],
 "next": null, "watermark": "25131155"}
```

响应 `{"ok", "items", "next", "watermark"}`。`id`、`next` 是整数；`doc_id`、`line_id`、数量是字符串，`doc_id` 用作请求参数或读取单据时先转成整数。每项的键：

| 键 | 说明 |
| --- | --- |
| `id` | 记录主键，翻页用 |
| `doc_type`、`doc_id`、`line_id` | 来源单据类型、主键、表体行主键。用[读取](../../guide/vouchers.md#load)读单据；不认识的单据短码 `doc_type` 为 `null` |
| `vouch_type` | U8 的单据短码（如 `01` 采购入库、`09` 其他出库、`19` 货位调整） |
| `date` | 记录日期 |
| `direction` | `in` 收、`out` 发。货位调整单每行一发一收 |
| `wh_code`、`position`、`inv_code` | 仓库、货位、存货编码 |
| `batch`、`free1`–`free10` | 批号、自由项 |
| `qty`、`qty_aux` | 数量、件数。红字单据为负数 |
| `handler` | U8 记在货位记录上的经手人：入出库单是制单人，货位调整单是审核人 |
| `ufts` | 行版本 |

过滤条件全部可省略：

- `position` 是货位编码前缀，含下级货位；1 到 40 个字符，不含控制字符，`%`、`_` 按字面匹配。
- `doc_id` 要和 `doc_type` 一起使用。调拨、盘点生成的货位记录属于生成的其他入库、其他出库单。
- `date_from`、`date_to` 含当天；两个都给时 `date_from` 不能晚于 `date_to`。

### 增量读取 {#changes}

`changed_since`、`after`、`watermark` 的用法与单据列表相同，见[翻页与增量](../../guide/conventions.md#paging)。

U8 删除单据、清除货位或改货位时删除原记录，已删除的记录不出现在增量结果里。要发现这类变化，按 `doc_type`、`doc_id` 重读该单据的记录，或结合单据事件处理。

维护货位流水副本时，按记录 `id` 更新。已知受影响单据时，按 `doc_type`、`doc_id` 重读并替换该单据的全部流水；需要完整对账时，定期不带 `changed_since` 按相同范围分页读取，比对记录主键。当前货位结存用[货位存量](../reports/stock.md#position_stock)核对。事件服务的 `stock` 数据源只提供现存量变化。

<details markdown="1"><summary>U8 实现</summary>

- 数据来自 `InvPosition`，按 `AutoID` 排序分页；增量按 `InvPosition.ufts`。
- `doc_type` 由 `cvouchtype` 换算；`doc_id` 是 `RdID`，`line_id` 是 `RdsID`。
- `InvPosition` 的 `ufts` 上没有索引，带 `changed_since` 的查询从 `after` 起扫描到表尾；记录很多的账套请勿使用过短的轮询间隔。

</details>

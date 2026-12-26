---
title: 现存量
summary: 按仓库、存货、批号读取库存现存量及三种可用量，可按行版本增量读取。
---

`stock/current` 读取库存现存量，一行是一个仓库、存货、批号、自由项的组合。数量单位是存货的主计量单位（`inv_unit`），不同存货的数量须先核对单位再比较。

数据权限按仓库和存货。按存货分类、期间的库存汇总见 [库存与存货核算报表](../reports/stock.md)。

## 现存量 {#current}

按仓库、存货、批号过滤，按主键分页读取现存量，可按 `changed_since` 增量读取。

```op
POST stock/current
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "wh": "W01", "inv": "I0001", "nonzero": true, "limit": 1}
```

```json 响应
{"ok": true,
 "items": [{"id": 1000789, "wh_code": "W01", "wh_name": "示例仓库", "inv_code": "I0001", "inv_name": "样品A", "inv_unit": "件",
            "batch": "", "qty": "120", "qty_frozen": "20", "qty_pending_in": "0", "qty_pending_out": "10",
            "qty_available_raw": "0", "qty_available": "100", "qty_forecast_available": "90"}],
 "next": 1000789, "watermark": "25131155"}
```

响应 `{"ok", "items", "next", "watermark"}`。`id`、`next` 是整数，`stopped` 是布尔，数量是字符串。每项主要键：

| 键 | 说明 |
| --- | --- |
| `id` | `CurrentStock` 主键，翻页用 |
| `wh_code`、`wh_name`、`inv_code`、`inv_name`、`inv_std`、`inv_class_code` | 仓库、存货信息 |
| `inv_unit` | 存货的主计量单位名；没有主计量单位时为 `null` |
| `batch`、`free1`–`free10` | 批号、自由项 |
| `qty`、`qty_aux` | 现存数量、现存件数 |
| `qty_frozen`、`qty_disabled` | 冻结数量、不可用数量 |
| `qty_pending_in`、`qty_trans_in`、`qty_pending_out`、`qty_trans_out` | 待入、调拨待入、待出、调拨待出 |
| `qty_available_raw`、`qty_available`、`qty_forecast_available` | 三种可用量，见下表 |
| `stopped`、`made_date`、`valid_until`、`mass_days`、`mass_unit`、`expires` | 冻结标志、生产日期、失效日期、保质期、保质期单位、有效期至 |
| `vmi_ven_code`、`so_type`、`so_line`、`item_id`、`ufts` | 代管供应商、需求跟踪、项目、行版本 |

| 字段 | 口径 |
| --- | --- |
| `qty_available_raw` | `CurrentStock.fAvaQuantity` 的原值。U8 通常不维护这一列 |
| `qty_available` | 按 U8 的可用量公式：整行冻结为 0，否则现存量 − 冻结量；待入、调拨待入、待出、调拨待出只在库存选项打开时计入 |
| `qty_forecast_available` | 现存 − 冻结 + 预计入库合计 − 预计出库合计。本项目的口径，U8 没有同名数值 |

- 现存量的变动时点由库存选项「是否审核时改现存量」决定（采购入库 `bPurchaseInCheck`、销售出库 `bSaleOutCheck`）：
  - 为假：单据保存时改现存量，审核、弃审不再变。
  - 为真：审核时改现存量（未在 U8 V18.0 上验证）。
- 未审核的发货单计入 `qty_pending_out`，相应库存选项打开时从 `qty_available` 扣减；生成销售出库单后从待出转为实际出库。
- `nonzero` 缺省 `false`；`true` 时只要现存量不为 0 的行，带 `changed_since` 时同样过滤。
- 翻页：上一页响应的 `next` 填入 `after`；`limit` 1 到 500，缺省 100。

### 增量读取 {#changes}

1. 第一轮不带 `changed_since`，按 `next` 读完，保存第一页的 `watermark`。
2. 下一轮将其作为 `changed_since`，只返回之后变过的行（按现存量行的 `ufts`），翻页方法不变。规则见[翻页与增量](../../guide/conventions.md#paging)。

- 数量减到 0 的行仍在现存量里，会作为变化返回。要同步一份现存量副本时请勿传 `nonzero`，否则收不到变为 0 的行。
- 被删除的行不出现在增量结果里。需要时不带 `changed_since` 整表读一遍对账。
- `qty_available` 还取决于库存选项；只改选项、名称档案（仓库名、存货名）不改现存量行的 `ufts`。
- 货位层面的收发记录见[货位流水](position-moves.md)。
- 不希望自行轮询时使用[单据事件](../../events.md)的 `stock` 数据源。

<details markdown="1"><summary>U8 实现</summary>

- 数据来自 `CurrentStock`，按 `AutoID` 排序分页；仓库名取 `Warehouse`，存货名、规格取 `Inventory`，主计量单位名取 `Inventory.cComUnitCode` → `ComputationUnit.cComUnitName`（与经营管理报表同一个连接）。
- 可用量公式是 U8 的 `ST_GetStockFormula`：整行冻结（`bStopFlag` 或 `bGSPStop`）为 0，否则 `iQuantity − fStopQuantity`；待入、调拨待入、待出、调拨待出只在库存选项 `bNormalOn*`（非批次）/ `bBatchOn*`（批次）为 True 时计入。
- 增量按 `CurrentStock.ufts`（rowversion）比较，`watermark` 是查询前的 `MIN_ACTIVE_ROWVERSION() - 1`。

</details>

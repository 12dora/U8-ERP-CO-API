---
title: 序列号查询
summary: 读取序列号的当前状态，按序列号、存货、仓库、货位、批号、状态过滤；读取一个序列号经过的单据。
---

适用于启用序列号管理（库存选项「启用序列号管理」）的账套。账套没启用或没有对应的 U8 表时，两个接口都返回空列表。单据行上的 `serials` 见各单据页和[读取单据](../../guide/vouchers.md#load)。

功能权限同[现存量](current.md)，数据权限按仓库和存货。

## 序列号状态 {#serials}

按主键分页读取序列号的当前状态，一行是一个存货的一个序列号。

```op
POST stock/serials
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "sn_prefix": "DEMO-", "state": 2, "limit": 100}
```

```json 响应
{"ok": true,
 "items": [{"id": 3001, "sn": "DEMO-001", "inv_code": "I0001", "inv_name": "样品A", "wh_code": "W01", "wh_name": "示例仓库",
            "position": null, "batch": null, "state": "2", "state_name": "在库", "in_vouch_type": "08",
            "in_code": "0000000001", "ven_code": null, "made_date": null, "valid_until": null}]}
```

响应 `{"ok", "items", "next"}`。`id`、`next` 是整数，其余是字符串或 `null`；最后一页省略 `next`。每项的键：

| 键 | 说明 |
| --- | --- |
| `id` | `ST_SNState` 主键，翻页用 |
| `sn` | 序列号 |
| `inv_code`、`inv_name`、`inv_std` | 存货信息 |
| `wh_code`、`wh_name`、`position`、`batch` | 仓库、货位、批号 |
| `free1`–`free10`、`sn_define1`–`sn_define10` | 自由项、序列号自定义属性 |
| `state`、`state_name` | 状态值和名称，见下表 |
| `in_vouch_type`、`in_code` | U8 记录的入库单据短码和单号（`cinvouchtype`、`cInCode` 原值），U8 没有记录时为 `null` |
| `ven_code` | 供应商编码 |
| `made_date`、`valid_until`、`mass_days`、`mass_unit` | 生产日期、失效日期、保质期、保质期单位 |

| `state` | 名称 | `state` | 名称 |
| --- | --- | --- | --- |
| 0 | 不存在 | 8 | 已处理 |
| 1 | 待入库 | 9 | 销售出库 |
| 2 | 在库 | 10 | 未知 |
| 3 | 待出库 | 11 | 销售发货 |
| 4 | 出库 | 12 | 销售退货 |
| 5 | 待报废 | 13 | 在制 |
| 6 | 已报废 | 14 | 改制 |
| 7 | 待处理 | 15 | 返工 |

- `sn` 整串相等，`sn_prefix` 按前缀，两者只能给一个。`position` 是货位编码前缀，含下级货位。
- 翻页：上一页响应的 `next` 填入 `after`；`limit` 1 到 500，缺省 100。
- 状态表没有行版本，不支持 `changed_since`。

<details markdown="1"><summary>U8 实现</summary>

- 数据来自 `ST_SNState`，按 `AutoID` 排序分页；仓库名取 `Warehouse`，存货名、规格取 `Inventory`。
- 状态名称取自 U8 序列号组件的 `UFSTSNSet.xml`（`statedefines`）。
- 「启用序列号管理」是 `AccInformation` 的 `ST` / `bEnableSNManage`。

</details>

## 序列号单据历史 {#history}

列出一个序列号经过的单据，按单据日期、单据类别、单据主键、行主键排列，分页读取。

```op
POST stock/serial_history
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "sn": "DEMO-001", "inv": "I0001", "limit": 100}
```

```json 响应
{"ok": true,
 "items": [{"source": "ST_SNDetail_OtherIN", "vouch_type": "08", "doc_type": "other_in", "doc_id": "1000123",
            "line_id": "1000456", "doc_code": "0000000001", "doc_date": "2026-01-05", "inv_code": "I0001",
            "wh_code": "W01", "position": null, "in_wh_code": null, "in_position": null, "batch": null, "memo": null}]}
```

响应 `{"ok", "items", "next"}`。`next` 是不透明的游标串，原样填入下一次请求的 `after`；最后一页省略。每项的键：

| 键 | 说明 |
| --- | --- |
| `source` | U8 的序列号明细表 |
| `vouch_type` | U8 的单据短码（发货单、退货单、发票取表头 `cVouchType`）；序列号调整单、借出借用转换单、拣货单、生产订单为 `null` |
| `doc_type` | 单据类型，可用于[读取](../../guide/vouchers.md#load)；本项目不认识或没有查到表头时为 `null` |
| `doc_id`、`line_id` | 单据主键、表体行主键（字符串） |
| `doc_code`、`doc_date` | 单据号、单据日期；没有查到表头时为 `null`，期初合格品、不合格品没有单据号 |
| `inv_code`、`batch`、`memo` | 存货编码、批号、序列号备注 |
| `wh_code`、`position` | 仓库、货位；调拨单是调出仓库、调出货位，货位调整单的 `position` 是调出货位 |
| `in_wh_code`、`in_position` | 调拨单的调入仓库，调拨单和货位调整单的调入货位 |

- `sn` 整串相等。同一序列号可以用于多个存货，用 `inv` 区分。
- 翻页：`limit` 1 到 500，缺省 100。
- 库存、质量单据的行按仓库和存货过滤；调拨单的调出、调入仓库都要在数据权限内，调入仓库为空的行在控制仓库权限时不返回。
- 发货单、退货单、销售发票、生产订单的行要有该单据的查询功能权限，数据权限同该单据（客户、部门、业务员、销售类型判表头，存货、仓库、生产部门判本行）。没有查询权限的单据类别不返回。
- 拣货单的行按发货单的查询权限；客户、部门等按来源发货单判断，来源不是发货单的行在账套控制这些权限时不返回。

<details markdown="1"><summary>U8 实现</summary>

库存、质量单据的明细表（`ST_SNDetail_*`）以 `iVouchID` 对应表头主键。对应关系取自 `UFSTSNSet.xml`：

| 明细表后缀 | 表头 | 短码 |
| --- | --- | --- |
| `PUIN`、`OtherIN`、`OtherOut`、`PROIN`、`MaOut`、`SaleOut`、`QC` | `rdrecord01`、`08`、`09`、`10`、`11`、`32`、`34` | 同表名后两位 |
| `Tran` | `TransVouch` | `12` |
| `InvPosAjust` | `AdjustPVouch` | `19` |
| `QARecord`、`QA`、`QCUnQ` | `ScrapVouch` | `45`、`46`、`55` |
| `QCQu`、`QCScrap` | `St_QCQualifiedSNdetail` | `SN88`、`SN89` |
| `SNAdjVouch`、`BorrowOutChange` | `ST_SNAdjustVouch`、`HY_DZ_BorrowOutChange` | 无 |

单据上的序列号：

| 明细表 | 单据 | 对应关系 |
| --- | --- | --- |
| `SA_SNDetail_Disp` | 发货单、退货单 | `idlsid` 对应 `DispatchLists.iDLsID`，表头 `DispatchList`；`cVouchType` 不是 `05` 的没有 `doc_type` |
| `SA_SNDetail_Bill` | 销售发票 | `autoid` 对应 `SaleBillVouchs.AutoID`，表头 `SaleBillVouch` |
| `KC_SNDetail_Disp` | 拣货单（没有 `doc_type`） | `isdid` 对应 `KC_SaleOutOrders.autoid`，表头 `KC_SaleOutOrder`；`idlsid` 是来源发货单行 |
| `mom_SNDetail` | 生产订单 | `iVouchsID` 对应 `mom_orderdetail.MoDId`，表头 `mom_order`，`doc_date` 是建单日期 |

账套里没有的表跳过。

</details>

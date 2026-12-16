---
title: 盘点单
summary: 按仓库记录账面数量与实盘数量，差异生成盘盈入库、盘亏出库。
types: stock_check
---

盘点单（`stock_check`）记录一个仓库的盘点结果：账面数量、实盘数量，以及由此得出的盘盈、盘亏数量。

接口可以新增、读取、列表、修改和删除盘点单，不做复盘，也不能审核、弃审。盘点单的审核请在 U8 客户端完成；审核时 U8 生成的盘盈、盘亏其他出入库单不能单独弃审、修改、删除（见 [其他入库单与其他出库单](other-in-out.md)）。

登录子系统为库存（`ST`）。通用规则见 [单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取一张盘点单。

```op
POST vouchers/load
type: stock_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "dcvdate": "2026-01-31"},
 "lines": [{"autoID": "1000456", "cinvcode": "I0001", "icvquantity": "100", "icvcquantity": "98"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见 [读取](../../guide/vouchers.md#load)。表体行主键是 `autoID`。
- 在 U8 客户端审核的盘点单，审核人是 `cAccounter`，审核日期是 `dveridate`，对应 `state.verifier`、`state.verified_at`。

## 列表 {#list}

按条件分页列出盘点单。

```op
POST vouchers/list
type: stock_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "filter": {"wh_code": "W01"}, "limit": 50}
```

```json 响应
{"ok": true, "type": "stock_check",
 "items": [{"id": 1000123, "code": "0000000123", "wh_code": "W01", "check_date": "2026-01-31", "verified": false}],
 "next": 1000123, "watermark": "0000000000a1b2c3"}
```

- `verifier`、`verified_at` 取 `cAccounter`、`dveridate`；附加列另有 `check_date`（盘点日期）。
- 筛选、分页见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的盘点单。

```op
POST vouchers/create
type: stock_check
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check",
 "head": {"cwhcode": "W01", "dcvdate": "2026-01-31"},
 "lines": [{"cinvcode": "I0001", "icvcquantity": 98}]}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

| 项 | 规则 |
| --- | --- |
| 必填 | 盘点仓库 `cwhcode`（400「必须指定盘点仓库」）；每行存货和实盘数量 `icvcquantity`（可以是 0） |
| 账面数量 | `icvquantity` 不给时按现存量填：该仓库、该存货、同批号、同自由项 1–10 的合计，没给的批号和自由项按空比较，不分货位 |
| 盘盈、盘亏 | 盘盈数量 = 实盘 − 账面（大于 0 时，否则 0），盘亏数量 = 账面 − 实盘（大于 0 时，否则 0），件数同理；由接口计算，不收调用方的值 |
| 日期 | `dcvdate`、`dacdate` 缺省登录日期 |
| 收发类别 | 缺省按名称取末级类别「盘盈入库」（`cirdcode`）、「盘亏出库」（`cordcode`）；账套里没有就留空，可自己给 |

- 同一仓库已有未审核的盘点单 `409 state_mismatch`「该仓库已有未审核的盘点单」。
- 存货、批号、自由项都相同的行重复，`400`。
- 备注、批号用本表的列名 `ccvmemo`、`ccvbatch`，没有 `cmemo` 别名。

## 修改 {#update}

修改一张未审核的盘点单。

```op
POST vouchers/update
type: stock_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "id": 1000123,
 "head": {"ccvmemo": "复核调整"},
 "lines": [{"op": "update", "line_id": 1000456, "icvcquantity": 95}, {"op": "add", "cinvcode": "I0002", "icvcquantity": 10}]}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 只改未审核的盘点单；已审核 409 `state_mismatch`「单据已审核」。
- 表头不能更换盘点仓库 `cwhcode`（实测 U8 `Update` 改仓库不会重算各行账面数量），变更时 409 `state_mismatch`「盘点单修改不能更换仓库，请删除后按新仓库重建」。
- 修改实盘数量 `icvcquantity` 或实盘件数后，接口按 `实盘 − 账面` 重算 `iAdInQuantity` / `iAdOutQuantity`（及件数）；新增行或已有行改批号 `ccvbatch` / 自由项 `cfree1`–`cfree10`（且请求未显式给 `icvquantity`）时，接口按 `CurrentStock` 重算该行账面数量。
- 合并后的表体行若存在「存货 + 批号 + 自由项」重复返回 400。
- 保存后、提交前接口通过 SQL 聚合只核对本次修改和新增的行（无行数截断）：实盘非空行核对 `iAdInQuantity - iAdOutQuantity = iCVCQuantity - iCVQuantity`（均不小于 0）；U8 客户端盘点进行中实盘为空（`iCVCQuantity IS NULL`）的行按 U8 语义保留、不误报；不符回滚并 409 `u8_rejected`。预演为 `rollback` 模式。

## 删除 {#delete}

删除一张未审核的盘点单。

```op
POST vouchers/delete
type: stock_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "deleted": true}
```

- 只删未审核的单据。在 U8 客户端审核的盘点单须先在客户端弃审。

<details markdown="1"><summary>U8 实现</summary>

- 审核不可用的原因：U8 组件生成盘盈、盘亏其他出入库单时报「类型不匹配生单时出错」。调用桥时，在任何 COM 调用之前 `400`「盘点单审核暂不支持（U8 生成盘盈盘亏单时报类型不匹配），请到 U8 客户端审核」；经 API 时类型不在可审核名单里，同样 `400`。
- 盘点单走库存业务组件 `USERPCO.VoucherCO`，与调拨单同一组方法：`Insert` 13 参、`Update` 12 参、`Delete` / `UnVerify` 9 参，都在请求连接的事务里。
- 表 `CheckVouch` / `CheckVouchs`，单号按 U8 编号规则取（`sVouchType` 18，卡片 0307），空白模板取视图 `checkm` / `checkd`。
- 账面数量取自 `CurrentStock`；盘盈件数 `iAdInNum`、盘亏件数 `iAdOutNum` 同盘盈数量 `iAdInQuantity`、盘亏数量 `iAdOutQuantity` 的算法，同 U8 界面。

</details>

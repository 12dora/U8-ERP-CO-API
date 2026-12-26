---
title: 盘点单
summary: 按仓库记录账面数量与实盘数量，差异生成盘盈入库、盘亏出库。
types: stock_check
---

盘点单（`stock_check`）记录一个仓库的盘点结果：账面数量和实盘数量，差异在审核时生成盘盈入库、盘亏出库。

接口可以新增、读取、列表、修改、审核、弃审和删除盘点单，不做复盘。新增的是普通仓库盘点；倒冲仓库盘点请在 U8 客户端录入。审核时 U8 按差异生成盘盈其他入库单、盘亏其他出库单，见 [其他入库单与其他出库单](other-in-out.md)。

登录子系统为库存（`ST`）。通用规则见 [单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取一张盘点单。读取直接查 U8 单据视图，不调用业务组件。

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
- 审核人是 `cAccounter`，审核日期是 `dveridate`，对应 `state.verifier`、`state.verified_at`。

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
 "next": 1000123, "watermark": "10597060"}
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
| 账面数量 | `icvquantity` 不给时按现存量填：该仓库、该存货、同批号、同自由项 1–10 的合计，没给的批号和自由项按空比较。行上给了货位 `cposition` 时取该货位的货位结存 |
| 货位 | `cposition` 选填：须属于盘点仓库且为末级，仓库须启用货位管理，否则 400 |
| 盈亏 | 无须传入。审核时 U8 按「实盘 − 账面调节数量」算，账面调节数量 = 账面 + 调整入库 `iAdInQuantity` − 调整出库 `iAdOutQuantity`；新增行的调整数量写 0，接口不收这两列 |
| 日期 | 盘点日期 `dcvdate` 缺省登录日期；账面日期 `dacdate` 缺省取 `dcvdate` |
| 收发类别 | 缺省按名称取末级类别「盘盈入库」（`cirdcode`）、「盘亏出库」（`cordcode`）；账套里没有就留空，可自行传入 |

- 同一仓库已有未审核的盘点单 `409 state_mismatch`「该仓库已有未审核的盘点单」。
- 存货、批号、货位、自由项都相同的行重复，`400`。
- 同一存货（批号、自由项相同）的行，要么都带货位，要么只有一行且不带货位：两种并存时账面数量重叠，U8 拒绝，`409 u8_rejected`「存货[..]在其他未审核的盘点单上有相同存货存在，不能增加此存货」（原文如此，指的是本单的另一行）。修改时相同。
- 备注、批号用本表的列名 `ccvmemo`、`ccvbatch`，没有 `cmemo` 别名。

## 修改 {#update}

修改一张未审核的盘点单。

```op
POST vouchers/update
type: stock_check
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "id": 1000123,
 "head": {"ccvmemo": "复核调整"},
 "lines": [{"op": "update", "line_id": 1000456, "icvcquantity": 95}, {"op": "add", "cinvcode": "I0002", "icvcquantity": 10}]}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 只改未审核的盘点单；已审核 409 `state_mismatch`「单据已审核」。
- 表头不能更换盘点仓库 `cwhcode`，变更时 409 `state_mismatch`「盘点单修改不能更换仓库，请删除后按新仓库重建」。
- 新增行，或已有行改批号 `ccvbatch` / 货位 `cposition` / 自由项 `cfree1`–`cfree10` 时，调整入库、调整出库数量清 0；没给 `icvquantity` 的，接口重取该行账面数量。其余修改保留单据上的账面和调整数量。
- 合并后的表体行若存在「存货 + 批号 + 货位 + 自由项」重复返回 400。
- U8 客户端盘点进行中、实盘为空（`iCVCQuantity IS NULL`）的行保留原样。
- 预演是 `rollback` 模式。

## 审核与弃审 {#verify}

审核或弃审一张盘点单。

```op
POST vouchers/verify
type: stock_check
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_check", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "stock_check", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-31",
 "generated": [{"type": "other_out", "id": 1000130}, {"type": "other_in", "id": 1000131}]}
```

- 有盘盈的行生成一张其他入库单，有盘亏的行生成一张其他出库单，都未审核：`cSource` 为「盘点」，`cBusType` 为「盘盈入库」「盘亏出库」，`cBusCode` 为本单号。只有一种差异时只生成一张；没有差异时 `generated` 为空。
- 按货位盘点时，U8 给生成的单据写了行上的货位，但没有写货位记录：先在生成的单据上[指定货位](other-in-out.md#update)（送同一个货位即可），再审核。
- 弃审时 U8 删除生成单；生成单已审核时 `409 state_mismatch`「生成的其他出入库单已审核，请先弃审」。
- 单据没有盘点类型（`cCVType` 为空，旧版本接口新增的盘点单）时 `409 state_mismatch`「盘点单没有盘点类型，U8 不能审核，请删除后重新新增」。
- 审核预演是 `rollback` 模式。通用规则见 [审核](../../guide/vouchers.md#verify)。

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

- 只删未审核的单据。已审核的先弃审。

<details markdown="1"><summary>U8 实现</summary>

- 审核用 12 参 `Verify`（同调拨单），生成的单据主键从 `Scripting.Dictionary` 读出；U8 按表头 `cCVType`（盘点类型）决定生成方式，接口新增时写「普通仓库盘点」。
- 盘点单走库存业务组件 `USERPCO.VoucherCO`，与调拨单同一组方法：`Insert` 13 参、`Update` 12 参、`Delete` / `UnVerify` 9 参，都在请求连接的事务里。
- 表 `CheckVouch` / `CheckVouchs`，单号按 U8 编号规则取（`sVouchType` 18，卡片 0307），空白模板取视图 `checkm` / `checkd`。
- 账面数量取自 `CurrentStock`，行上有货位时取自 `InvPositionSum`。`iAdInQuantity` / `iAdOutQuantity` 是账面日期到盘点日期之间的调整入库、调整出库数量，不是盘盈、盘亏；视图 `checkd` 的 `icvjustquantity` 是账面调节数量。

</details>

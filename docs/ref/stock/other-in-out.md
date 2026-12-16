---
title: 其他入库单与其他出库单
summary: 不经采购、销售的库存收发，如盘盈盘亏、领用、赠送；调拨、形态转换、组装、拆卸、盘点也会生成这两种单据。
types: other_in, other_out
---

其他入库单（`other_in`）和其他出库单（`other_out`）记录不经采购、销售、生产的库存收发。两者的字段和规则相同，只是方向相反。

新增、修改、删除只处理来源为库存的单据。调拨单、形态转换单、组装单、拆卸单、盘点单审核时由 U8 生成的其他出入库单，随来源单据弃审或删除，不能单独弃审、修改、删除。

登录子系统为库存（`ST`）。单据通用规则见 [单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取一张其他入库单或其他出库单。

```op
POST vouchers/load
type: other_in, other_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "other_in", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "crdcode": "R01", "cdepcode": "D901"},
 "lines": [{"AutoID": "1000456", "cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构、`lines` 截断和 `state` 见 [读取](../../guide/vouchers.md#load)。
- 表体行主键是 `AutoID`，修改时作 `line_id`。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。

## 列表 {#list}

按条件分页列出其他入库单或其他出库单。

```op
POST vouchers/list
type: other_in, other_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_out",
 "filter": {"wh_code": "W01", "verified": false}, "limit": 50}
```

```json 响应
{"ok": true, "type": "other_out",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": "W01", "verified": false}],
 "next": 1000123, "watermark": "0000000000a1b2c3"}
```

- 筛选、分页和增量见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的其他入库单或其他出库单，来源记为库存。

```op
POST vouchers/create
type: other_in, other_out
```

**其他入库单（`other_in`）的字段**

<!-- fields create other_in -->

**其他出库单（`other_out`）的字段**

<!-- fields create other_out -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_in",
 "head": {"cwhcode": "W01", "crdcode": "R01", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "iunitcost": 5}]}
```

```json 响应
{"ok": true, "type": "other_in", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 字段表没有必填标记：接口只核对字段名单和行数上限（随桥 `maxLines`，缺省 500），不预先核对必填项，缺少 U8 要求的内容（如仓库、存货、数量）时由 U8 拒绝，`409 u8_rejected` 带 U8 原文。
- 金额、辅数量由接口计算；有计量单位组的存货还要带辅计量，缺了 U8 拒绝。见 [金额](../../guide/vouchers.md#amounts)。
- 新增、修改用同一份字段名单；不在名单内的字段 400「不能设置字段 x」。
- 表头、表体的写入规则见 [新增](../../guide/vouchers.md#create)。
- 行可带序列号 `serials`（个数等于数量）：入库的序列号不能已在库，出库的序列号须在该仓库在库，否则 `409 u8_rejected`。见[序列号](../../guide/vouchers.md#serials)。

- 只读账套：只读例外 `{"type": "vouchers", "op": "create", "voucher": "other_out"}`（`operators` 或 `callers`）开放其他出库单新增和预演，不连带开放审核、修改、删除，也不开放其他入库单。见[只读账套](../../guide/writes.md#read-only)。

## 修改 {#update}

修改未审核的其他入库单或其他出库单，可增、改、删行。

```op
POST vouchers/update
type: other_in, other_out
```

**其他入库单（`other_in`）的字段**

<!-- fields update other_in -->

**其他出库单（`other_out`）的字段**

<!-- fields update other_out -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_out", "id": 1000123,
 "head": {"cmemo": "盘点领用"},
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 8}, {"op": "delete", "line_id": 1000457}]}
```

```json 响应
{"ok": true, "type": "other_out", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 条件 | 结果 |
| --- | --- |
| 已审核、已关闭、已记账、红字、期初，或有下游 | `409 state_mismatch` |
| 审批中 | `409 workflow_enabled` |
| 来源不是库存（调拨生成的单据） | `409`「调拨生成的单据不能修改」 |
| 形态转换单、组装单、拆卸单、盘点单生成的单据 | `409`，来源不是库存 |
| 行上换存货 | 支持原位修改 `cinvcode`（组件实测；按统一校验检查存在、未停用、非劳务、非序列号及批次/保质期规则，自动清空旧批次、日期与辅计量/换算率并重算；有货位记录的行 `409`） |
| 已有行改 `cposition` | 支持修改、重新指定或改为空串 `""` 清空；新货位须属于本仓库且为末级（非货位仓填货位 400）；拆成多条货位记录（> 1 条）的行 `409`「该行已指定多个货位，请先取消货位（vouchers/position_clear）后再重新指定」 |

- 新增行可带货位。单据有货位记录时不能换仓库。
- 已有行改 `cposition` 后，U8 `Update` 同步更新 `InvPosition` 与 `InvPositionSum`（其他出库单改到无库存的空货位会被 U8 拒绝 409 `u8_rejected`「不允许零出库」）；接口在提交前按本单在 `InvPosition` 中拥有的行回读核对（含同一请求内 `op=add` 写入同货位的新行），不符回滚 409 `u8_rejected`。
- 有货位记录的行（货位台账有该行或行上货位非空）不能删，只能改 `cposition`、`cbmemo` 和表体自定义项，其余 `409`（实测有货位时缩减数量会被 U8 拒绝，请先取消货位再改数量或单价）。
- 已录入序列号的单据不能修改（`409 state_mismatch`）。
- 行操作、`line_id`、行数上限（缺省 500，随桥 `maxLines` 配置）见 [行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核、来源为库存的其他入库单或其他出库单。

```op
POST vouchers/delete
type: other_in, other_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_in", "id": 1000123}
```

```json 响应
{"ok": true, "type": "other_in", "id": 1000123, "deleted": true}
```

- 只删来源为库存的单据；已审核、有下游的 `409 state_mismatch`。
- 单据有货位记录时，接口先清除货位记录，U8 回退货位存量，再删除。U8 拒绝清货位 `409 u8_rejected`（带 U8 原文）；删除后货位记录或表头仍在则回滚并 `409 u8_rejected`。
- 只想去掉货位、保留单据，用 [取消货位](position-adjust.md#position-clear)。
- 有序列号的单据，接口先让 U8 删除它的序列号（入库单的序列号删掉，出库单的退回在库），再删除单据。

## 审核与弃审 {#verify}

审核或弃审其他入库单、其他出库单。

```op
POST vouchers/verify
type: other_in, other_out
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_out", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "other_out", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 已处于目标状态 `409 state_mismatch`。判定与回读规则见 [审核](../../guide/vouchers.md#verify)。
- 调拨单、形态转换单、组装单、拆卸单、盘点单生成的单据不能单独弃审：`409`「该单据由形态转换单生成，不能弃审」，组装单、拆卸单、盘点单同样。
- 仓库启用货位管理时，没有货位的单据 U8 拒绝审核，原文带回。
- 只读账套：只读例外 `{"type": "vouchers", "op": "verify", "voucher": "other_out"}` 同时开放其他出库单的审核和弃审，不连带开放新增。见[只读账套](../../guide/writes.md#read-only)。

<details markdown="1"><summary>U8 实现</summary>

- 读取、审核、弃审、删除走库存业务组件 `USERPCO.VoucherCO` 的 `Load`、`Verify`、`UnVerify`、`Delete`，都只传到 `bList`，共 9 个参数；`Update` 为 12 个参数。
- 仓库启用货位管理时，U8 拒绝没有货位的单据；库存不足有专门提示。
- 删除时有货位记录的单据先 `ClearPosition`，再以 `bList=true` 删除。
- 修改的行集由桥按新增规则核对；金额、辅数量算法见 `u8-notes.md`「金额」。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_OtherIN`（其他入库）、`ST_SNDetail_OtherOut`（其他出库）（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增：`USERPCO.VoucherCO.Insert` 之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>

---
title: 其他入库单与其他出库单
summary: 不经采购、销售的库存收发，如盘盈盘亏、领用、赠送；调拨、形态转换、组装、拆卸、盘点也会生成这两种单据，不合格品记录单会生成其他出库单。
types: other_in, other_out
---

其他入库单（`other_in`）和其他出库单（`other_out`）记录不经采购、销售、生产的库存收发。两者的字段和规则相同，只是方向相反。

新增、修改、删除只处理来源为库存的单据。调拨单、形态转换单、组装单、拆卸单、盘点单、不合格品记录单审核时由 U8 生成的其他出入库单，随来源单据弃审删除；可以单独审核、弃审、指定货位，不能改其他内容，也不能单独删除。

登录子系统为库存（`ST`）。单据通用规则见 [单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取一张其他入库单或其他出库单。读取直接查 U8 单据视图，不调用业务组件。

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
- 表头另带总账凭证号 `cpzid`，表体另带行版本 `rowufts`（账套表里有供应商列时另带 `chvencode`），见[读取](../../guide/vouchers.md#load)。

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
 "next": 1000123, "watermark": "10597060"}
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

- 字段表没有必填标记：接口只核对字段名单和行数上限（随桥 `maxLines`，缺省 500）。缺少 U8 要求的内容（如仓库、存货、数量）时由 U8 拒绝，`409 u8_rejected` 带 U8 原文。
- 金额、辅数量由接口计算；有计量单位组的存货须另带辅计量，缺了 U8 拒绝。见 [金额](../../guide/vouchers.md#amounts)。
- 新增、修改用同一份字段名单；不在名单内的字段 400「不能设置字段 x」。
- 表头、表体的写入规则见 [新增](../../guide/vouchers.md#create)。
- 行可用 `positions` 代替 `cposition`，见[一行分到多个货位](../../guide/vouchers.md#positions)。
- 行可填项目，见[出入库单的项目](../../guide/vouchers.md#stock-project)。
- 行上另收 `inquantity`（应收、应发数量）、`innum`（应收、应发件数）、`cvmivencode`（代管供应商，仓库须为代管仓）、`cinvouchcode`（对应入库单号，存货须设置为追踪管理）、`cciqbookcode`（手册号）、`cbatchproperty1`–`cbatchproperty10`（批次属性），其他出库单还收 `ccusinvcode`（客户存货编码）。不符合条件时 U8 拒绝，`409 u8_rejected` 带原文。
- 行可带序列号 `serials`（个数等于数量）：按实际收发方向判断：增加库存的行（其他入库正数、其他出库负数）序列号不能已在库，减少库存的行（其他出库正数、其他入库负数）序列号须在该仓库在库，否则 `409 u8_rejected`。未启用序列号管理的仓库不检查是否在库。见[序列号](../../guide/vouchers.md#serials)。
- 只读账套按操作编号 `vouchers/create:other_out` 开放其他出库单新增，见[只读账套](../../guide/writes.md#read-only)。

### 红字 {#red}

其他入库、其他出库的红字是数量为负的行，表头没有红字标志；同一张单据可以既有正数行也有负数行。红字其他入库减少存量，红字其他出库增加存量。

```json 行
{"cinvcode": "I0001", "iquantity": -2, "iunitcost": 5, "cposition": "P01"}
```

- `iquantity` 不能为 0。数量为负时，件数 `inum`、金额 `iprice` 不能为正，单价 `iunitcost` 不能为负（`400`；修改时没有改数量、单价、金额的行不核对单价）；没有给的件数、金额由接口按负数算出。
- 批号、货位、项目的规则与正数行相同。可用量不足时 U8 拒绝，`409 stock_shortage`。
- 修改可将数量改为负数或改回正数。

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
| 已审核、已关闭、已记账、期初，或有下游 | `409 state_mismatch` |
| 审批中 | `409 workflow_enabled` |
| 调拨单、形态转换单、组装单、拆卸单、盘点单、不合格品记录单生成的单据 | 未审核时可给已有行指定、修改或清空 `cposition`；请求里有其他字段、表头或增删行时 `409`「调拨单生成的单据不能修改，只能指定已有行的货位 cposition」（按来源单据名称） |
| 行上换存货 | 可原位修改 `cinvcode`；有货位记录的行 `409` |
| 已有行改 `cposition` | 可修改、重新指定或用空串 `""` 清空；新货位须属于本仓库且为末级（非货位仓填货位 400） |
| 一行分在多个货位 | 行上用 `positions` 给出全部货位，见[一行分到多个货位](../../guide/vouchers.md#positions)。已有多条货位记录的行只给 `cposition` 时 `409`「该行已指定多个货位，请用 positions 给出全部货位，或先取消货位（vouchers/position_clear）」 |

- 换存货按存在、未停用、非劳务、非序列号及批次 / 保质期规则校验，清空旧批次、日期与辅计量 / 换算率并重算。
- 新增行可带货位。单据有货位记录时不能换仓库。
- 改 `cposition` 时 U8 同步更新货位台账；其他出库单改到无库存的货位返回 409 `u8_rejected`「不允许零出库」。提交前按本单的货位记录回读核对，不符回滚并返回 409 `u8_rejected`。
- 生成的单据只改货位时，接口不重算辅数量、单价和金额。
- 有货位记录的行（货位台账有该行或行上货位非空）不能删，只能改 `cposition`、项目、`cbmemo` 和表体自定义项，其余 `409`。改数量或单价时同时给 `positions`，或先[取消货位](position-adjust.md#position-clear)。
- 行可带 `serials`（保存后的全部序列号，`[]` 为清空），已录入序列号的单据改数量时必填、不能换仓库，见[修改序列号](../../guide/vouchers.md#serials-update)。由调拨单、盘点单等审核生成的单据带序列号时不能修改（`409 state_mismatch`）。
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
- 调拨单、形态转换单、组装单、拆卸单、盘点单、不合格品记录单生成的单据（按来源或业务类型判断）`409 state_mismatch`，请弃审来源单据，生成的单据随之删除。
- 单据有序列号、货位记录时，接口先删序列号明细，再清除货位记录，U8 回退货位存量，再删除。U8 拒绝清货位 `409 u8_rejected`（带 U8 原文）；删除后货位记录或表头仍在则回滚并 `409 u8_rejected`。
- 仅需清除货位、保留单据，使用 [取消货位](position-adjust.md#position-clear)。
- 有序列号的单据，接口先让 U8 删除它的序列号，各序列号恢复到保存这张单据之前的状态，再删除单据。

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
- 调拨单生成的单据可以分别审核、弃审（在途调拨先审出库、到货后审入库）；都弃审后调拨单才能弃审。
- 仓库启用货位管理时，没有货位的单据 U8 拒绝审核，原文带回。
- 只读账套按操作编号 `vouchers/verify#verify:other_out`、`vouchers/verify#unverify:other_out` 分别开放，见[只读账套](../../guide/writes.md#read-only)。

<details markdown="1"><summary>U8 实现</summary>

- 读取查视图 `KCOtherInH` / `KCOtherInB`、`KCOtherOutH` / `KCOtherOutB`。审核、弃审、删除走库存业务组件 `USERPCO.VoucherCO` 的 `Verify`、`UnVerify`、`Delete`，都只传到 `bList`，共 9 个参数；`Update` 为 12 个参数。
- 仓库启用货位管理时，U8 拒绝没有货位的单据；库存不足有专门提示。
- 删除时有货位记录的单据先 `ClearPosition`，再以 `bList=true` 删除。
- 修改的行集由桥按新增规则核对；金额、辅数量算法见 `u8-notes.md`「金额」。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_OtherIN`（其他入库）、`ST_SNDetail_OtherOut`（其他出库）（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增：`USERPCO.VoucherCO.Insert` 之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 修改：同一事务内先 `Save_Batch(…, "del", …)` 清除整单的序列号，再 `USERPCO.VoucherCO.Update`，然后按新增的办法写回各行最终的序列号（没改的行连同备注、序列号自定义项原样写回），核对各行个数和总数。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>

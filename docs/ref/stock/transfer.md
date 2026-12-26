---
title: 调拨单与调拨申请单
summary: 在仓库之间调拨存货；调拨申请单先申请、核准，再参照生成调拨单。
types: transfer, transfer_request
---

调拨单（`transfer`）将存货从转出仓调至转入仓。审核时 U8 生成一张其他出库单和一张其他入库单，弃审时删除这两张单据。

调拨申请单（`transfer_request`）是调拨前的申请和核准，审核只写审核人，不生成调拨单。已审核的申请单可用 [参照生单](#generate) 生成调拨单。

调拨单不支持关闭、打开；调拨申请单支持整单[关闭与打开](#close)。登录子系统为库存（`ST`）。通用规则见 [单据通用规则](../../guide/vouchers.md)；生成的出入库单见 [其他入库单与其他出库单](other-in-out.md)。

## 读取 {#load}

按主键读取一张调拨单或调拨申请单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: transfer, transfer_request
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer", "id": 1000123}
```

```json 响应
{"ok": true, "type": "transfer", "id": 1000123, "code": "0000000123",
 "head": {"cowhcode": "W01", "ciwhcode": "W02"},
 "lines": [{"autoID": "1000456", "cinvcode": "I0001", "itvquantity": "5"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见 [读取](../../guide/vouchers.md#load)。表体行主键是 `autoID`，修改和生单时作 `line_id`、`source_line_id`。
- 调拨单每行另带 `serials`（`position` 为调出货位、`in_position` 为调入货位），见[序列号](../../guide/vouchers.md#serials)。

## 列表 {#list}

按条件分页列出调拨单或调拨申请单。

```op
POST vouchers/list
type: transfer, transfer_request
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer_request", "filter": {"verified": true}, "limit": 50}
```

```json 响应
{"ok": true, "type": "transfer_request",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": "W01", "verified": true, "closer": null}],
 "next": 1000123, "watermark": "10597060"}
```

- 调拨申请单的 `wh_code`、`dep_code` 是调出方，`closer` 是表头关闭人，其余附加列同调拨单。
- 筛选、分页和增量见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的调拨单或调拨申请单。

```op
POST vouchers/create
type: transfer, transfer_request
```

<!-- fields create transfer -->

<!-- fields create transfer_request -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer",
 "head": {"cowhcode": "W01", "ciwhcode": "W02", "codepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "itvquantity": 5}]}
```

```json 响应
{"ok": true, "type": "transfer", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

| 单据 | 必填 | 说明 |
| --- | --- | --- |
| 调拨单 | 转出仓 `cowhcode`（400「必须指定转出仓库」）、转入仓 `ciwhcode`（400「必须指定转入仓库」） | 收发类别 `cordcode`、`cirdcode` 只用调用方给的，接口不补缺省；U8 要求时 `409 u8_rejected` 带原文 |
| 调拨申请单 | 转出仓、转入仓（同调拨单的 400）；每行存货和大于 0 的 `itvquantity` | 核准数量 `itvchkquantity` 见下 |

- 核准数量 `itvchkquantity`：0 或以上，最多 6 位小数，不能大于申请数量（400「核准数量不能大于申请数量」）。新增时不给取申请数量；核准件数按换算率补。
- 备注、批号使用各表自身的列名：申请单是 `ctvmemo`、`ctvbatch`，没有 `cmemo` 别名。
- 货位（选填）：调拨单行是调出货位 `coutposcode`、调入货位 `cinposcode`，申请单行是 `coposcode`、`ciposcode`。填了须属于对应的转出、转入仓库且为末级，仓库须启用货位管理，否则 400。填了调出货位的调拨单保存时就扣减该货位的存量，货位存量不够时 U8 拒绝（409）。调拨单审核时 U8 按这两个货位给生成的其他出入库单写货位记录；没填的可在审核后到生成单上[指定货位](other-in-out.md#update)。
- 保质期管理的存货：调拨单行给生产日期 `dmadedate`、失效日期 `ddisdate`、保质期 `imassdate`、保质期单位 `cmassunit`，有效期另有 `iexpiratdatecalcu`、`cexpirationdate`、`dexpirationdate`。不给时按调出仓库的结存带（[保质期存货](material-out.md#shelf-life)）；给了生产日期或失效日期时按它在结存里挑；结存记录带日期而给的日期不在其中时 `409`。
- 金额、辅数量见 [金额](../../guide/vouchers.md#amounts)。
- 调拨单的行可带序列号 `serials`（个数等于 `iTVQuantity`，须在调出仓库在库；未启用序列号管理的仓库不检查）。审核时 U8 将序列号带入生成的其他出入库单；弃审时随生成单一并删除。见[序列号](../../guide/vouchers.md#serials)。

## 修改 {#update}

修改未审核的调拨单或调拨申请单，可增、改、删行。

```op
POST vouchers/update
type: transfer, transfer_request
```

<!-- fields update transfer -->

<!-- fields update transfer_request -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer_request", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "itvchkquantity": 3}]}
```

```json 响应
{"ok": true, "type": "transfer_request", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 条件 | 结果 |
| --- | --- |
| 已审核、已关闭或有下游 | `409 state_mismatch` |
| 审批中 | `409 workflow_enabled` |
| 调拨申请单已关闭、已被调拨单参照，或累计调拨数量不为 0 | `409 state_mismatch` |
| 参照申请单生成的调拨单 | `409`，不能修改，删除后重新生成 |
| 行上换存货 | 可原位修改 `cinvcode`：按存在、未停用、非劳务、非序列号及批次规则校验，清空旧批次、日期与辅计量 / 换算率并重算 |

- 修改申请单时只调小申请数量，也按整行复核核准数量；修改已有行时核准数量只在送了才改。
- 行可带 `serials`（保存后的全部序列号，`[]` 为清空），已录入序列号的调拨单改数量时必填、不能换调出或调入仓库，见[修改序列号](../../guide/vouchers.md#serials-update)。
- 货位可改，空串 `""` 清空。修改货位或仓库的行按新增规则核对，其余行不重新核对。
- 行操作见 [行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的调拨单或调拨申请单。

```op
POST vouchers/delete
type: transfer, transfer_request
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer", "id": 1000123}
```

```json 响应
{"ok": true, "type": "transfer", "id": 1000123, "deleted": true}
```

- 只删未审核的单据，有下游的 `409 state_mismatch`。
- 调拨申请单另须未关闭、未被调拨单参照、累计调拨数量为 0。
- 参照申请单生成的调拨单删除时，接口核对申请单行的累计调拨数量已退回。
- 有序列号的调拨单，接口先让 U8 删除它的序列号（退回在库），再删除单据。

## 审核与弃审 {#verify}

审核或弃审调拨单、调拨申请单。

```op
POST vouchers/verify
type: transfer, transfer_request
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "transfer", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15",
 "generated": [{"type": "other_out", "id": 1000130}, {"type": "other_in", "id": 1000131}]}
```

- 调拨单审核后响应带 `generated`：生成的其他出库单和其他入库单，都未审核。
- 调拨单弃审删除这两张生成单，它们的货位记录一并回退；生成单已审核时 U8 拒绝，先[弃审生成单](other-in-out.md#verify)。
- 调拨申请单弃审前，表头或任一行已关闭、已有调拨单参照或累计调拨数量不为 0 时 `409 state_mismatch`。
- 已处于目标状态 `409 state_mismatch`。通用规则见 [审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照已审核的调拨申请单生成调拨单。

```op
POST vouchers/generate
type: transfer
```

<!-- fields generate transfer_request transfer -->

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer", "id": 1000123,
 "lines": [{"source_line_id": 1000456, "quantity": 3}]}
```

```json 响应
{"ok": true, "type": "transfer", "id": 1000140, "code": "0000000140", "source_type": "transfer_request", "source_id": 1000123,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | 调拨申请单（`id` 是申请单 `ID`），须已审核、未关闭、不受审批流控制 |
| `lines` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是申请单行 `autoID`，只收 `source_line_id`、`quantity`、`cbmemo` 和新增调拨单时的货位、保质期字段 |
| 货位、保质期 | 不给时取申请单行的，给了用请求的，空串 `""` 表示不带 |
| 可生单数量 | 核准数量减累计调拨数量；件数不单独查 |
| 表头 | 仓库取自申请单，不能填 |

| 错误 | 说明 |
| --- | --- |
| `409 state_mismatch` | 「明细行已关闭」「调拨申请行没有核准数量」 |
| `409 state_mismatch` | 「超过调拨申请行的可调拨数量」 |

- 库存选项 `ST.bOverTransRequestTransfer` 为真时不设上限。
- 部门、业务员、收发类别取自申请单，可由调用方改；申请单没有收发类别且调用方未给时接口不补缺省，U8 要求时由 U8 拒绝。
- 生成的调拨单不能修改，要改请删除后重新生成。申请单已有调拨单参照时不能弃审、修改、删除。参照申请单生单的行可带序列号 `serials`（个数等于 `quantity`），见[序列号](../../guide/vouchers.md#serials)。
- 生单通用规则见 [参照生单](../../guide/vouchers.md#generate)。

## 关闭与打开 {#close}

整单关闭或打开调拨申请单（`transfer_request`）。调拨单不支持关闭；调拨申请单不支持按行关闭（带 `line_ids` 返回 400）。

```op
POST vouchers/close
type: transfer_request
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "transfer_request", "id": 1000123, "action": "close"}
```

```json 响应
{"ok": true, "type": "transfer_request", "id": 1000123, "action": "close",
 "closed": true, "closed_by": "演示", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 未审核调拨申请单也可关闭。
- 未审核单据受审批流控制时 409 `workflow_enabled`。
- 打开时表头与各行均未关闭返回 409。
- 功能权限：`ST01130104`。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 调拨单、调拨申请单走库存业务组件 `USERPCO.VoucherCO`。调拨单审核用 12 参 `Verify`；调拨申请单与形态转换单、盘点单同一组方法：`Insert` 13 参、`Update` 12 参、`Delete` / `UnVerify` 9 参，调拨申请单审核为 9 参 `Verify`，只写审核人，都在请求连接的事务里。
- 调拨申请单（表 `ST_AppTransVouch` / `ST_AppTransVouchs`）单号按 U8 编号规则取（`sVouchType` 62，卡片 0324），空白模板取视图 `transrequestm` / `transrequestd`。核准数量 U8 审核不写；参照生成调拨单按核准数量算，核准为 0 的行不能参照。
- 参照生单走 `USERPCO` 的 `Insert("12")`（同调拨单新增，`vt_id` 取卡片 0304 的缺省模板、未设置时 89，`csource=1`）：表头仓库、部门、业务员、收发类别取自申请单，`ctranrequestcode` 写申请单号；表体 `itrids` 是申请单行 `autoID`，存货、批号、自由项、保质期、辅计量照申请单行，件数按换算率重算。
- 调拨申请单弃审的下游判断：调拨单行 `TransVouchs.iTRIds` 指向申请单行。
- 可生单数量 = 核准数量 `iTvChkQuantity` − 累计调拨 `iTvSumQuantity`。
- 提交前在同一事务里核对：新调拨单各行都带 `iTRIds`，申请单行 `iTvSumQuantity` 加了本次数量；不符回滚 `409 u8_rejected`。申请单行（`cBCloser`）关闭状态、可生单数量在事务里加锁再查一次。
- 接口的可生单数量按核准数量减累计调拨控制，不按存货超额比例 `fInExcess` 放宽。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_Tran`（调拨单；调拨申请单没有序列号）（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增、生单：单据保存之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 修改：同一事务内先 `Save_Batch(…, "del", …)` 清除整单的序列号，再 `USERPCO.VoucherCO.Update`，然后按新增的办法写回各行最终的序列号（没改的行连同备注、序列号自定义项原样写回），核对各行个数和总数。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>

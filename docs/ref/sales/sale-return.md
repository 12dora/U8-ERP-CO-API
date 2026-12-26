---
title: 退货单
summary: 客户退货，红字发货单。
types: sale_return
---

退货单（`sale_return`）是红字发货单，与[发货单](dispatch.md)同表，两个类型互不通用。新增有四种来源：无来源、蓝字发货单（缺省）、销售订单（只挂订单行）、[退货申请单](sale-return-apply.md)。

请求里数量填正数，接口写负数，修改时按绝对值比较。退货分两种：未开票退货（表头 `bneedbill=0`）冲减原发货行的未开票数量，不需要红字发票；已开票退货（`bneedbill=1`）用 `invoiced` 指明，之后可参照生成[红字销售发票](sale-invoice.md#generate)。

行主键 `line_id` 和 `source_line_id` 是 `DispatchLists.iDLsID`，主键是 `DispatchList.DLID`。支持整单与按行[关闭、打开](#close)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取退货单的表头、表体和审核状态。

```op
POST vouchers/load
type: sale_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000331}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "code": "0000000331",
 "head": {"ccuscode": "C900001", "cdepcode": "D901", "ddate": "2026-01-18", "breturnflag": "1"},
 "lines": [{"idlsid": "1000665", "cinvcode": "I0001", "cwhcode": "W01", "iquantity": "-2"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 读到蓝字发货单 400 `bad_request`，`detail.reason` 为 `type_mismatch`、`detail.type` 为 `dispatch`，请改用[发货单](dispatch.md)。
- 表头、表体另带扩展自定义项列，同发货单。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出红字发货单表头。

```op
POST vouchers/list
type: sale_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return",
 "filter": {"date_from": "2026-01-01"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_return",
 "items": [{"id": 1000331, "code": "0000000331", "doc_date": "2026-01-18", "cus_code": "C900001",
            "dep_code": "D901", "verified": false, "closed": false, "red": true}],
 "next": null, "watermark": "1234567"}
```

- 只列红字发货单（`cVouchType=05` 且 `bReturnFlag=1`）；蓝字发货单用 `dispatch` 列。`vouchers/search`、`vouchers/load` 同此。
- 过滤、增量和续读见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的红字发货单。参照发货单、销售订单、退货申请单生成见[参照生单](#generate)。

```op
POST vouchers/create
type: sale_return
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901"},
 "lines": [{"cwhcode": "W01", "cinvcode": "I0001", "iquantity": 2, "itaxunitprice": 113}]}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "code": "0000000331",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 不受账套选项「普通销售必有订单」限制（`SA.bMustSO_ptxs` 打开时也可新增）。没有来源，不回写；表头 `bneedbill` 取 U8 模板缺省。
- `iquantity`、`inum` 填正数，接口写负数，金额按负数量重算。业务类型固定「普通销售」，制单人是登录操作员姓名。
- 币种、部门、字段规则和 400 提示同[发货单新增](dispatch.md#create)。
- 保存后提交前核对：新单是红字、行数与请求一致、每行数量为负且合计等于请求、不挂发货行和订单行；不符回滚 409 `u8_rejected`。

## 修改 {#update}

修改未审核退货单：改表头、改退货数量或单价/税率/折扣、删行，或新增参照同一来源蓝字发货单的行。

```op
POST vouchers/update
type: sale_return
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000331,
 "lines": [{"op": "update", "line_id": 1000665, "iquantity": 1}]}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "code": "0000000331",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- `id` 须是红字发货单（`bReturnFlag=1`、`cVouchType=05`），否则 400「该单据不是退货单（红字发货单）」。通用规则见[生单来的单据](../../guide/vouchers.md#update-sourced)。
- 退货数量可在来源可退余量内增减（`iquantity` 写正数），超过可退余量 409「超过可退货数量」。
- 表头 `cgatheringplan`：与 `ddate` 一样重算立账字段。表头 `itaxrate`：级联至全部未删行；行上单独传 `itaxrate` 须与最终表头税率一致，否则 400。
- 表体定价字段：每行最多一个驱动键 `itaxunitprice` / `iunitprice` / `isum` / `kl` / `kl2` / `idiscount`，另可配 `iquotedprice`、`itaxrate`，由接口重算金额并回读核对。
- 新增行（`op: add`）只能参照本退货单已有的来源蓝字发货单（`iCorID` 指向的发货单），客户、业务类型、币种、汇率、税率校验和可退数量核对同生单。
  - 必填 `source_line_id`（原蓝字发货行 `iDLsID`）和 `iquantity`（正数）；可选 `cwhcode`、`cmemo`、定价、税率、折扣字段和 `cdefine22`–`cdefine37`。
- 修改后的表体行数超过 2000 行且多于原行数时返回 400（`field` 为 `lines`）。
- 已被销售出库或销售发票引用 409「单据已有下游单据」。
- 参照退货申请单生成的退货行改数量、删行时，申请行已退数量 `fretqty` 随之回写，接口在提交前核对，不符回滚并 409 `u8_rejected`。增加数量要求申请单、申请行未关闭且不超过申请数量，否则 409。
- 回写核对：原发货行 `iRetQuantity` 与 `fretqtywkp` / `fretqtyykp`（按表头 `bneedbill`），订单行 `fretquantity`、`iFHQuantity`、`iFHMoney`，以及改价或新增行的原币 / 本币金额与定价键；不符回滚 409 `u8_rejected`。

## 删除 {#delete}

删除一张未审核的红字发货单。

```op
POST vouchers/delete
type: sale_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000331}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "deleted": true}
```

- 只删红字发货单，且未审核、不在审批中、未被销售出库或销售发票引用。
- 删除时接口在同一事务里核对 U8 退回了回写：原发货行（按 `iCorID`）`iRetQuantity` 与 `fretqtywkp` / `fretqtyykp`（按表头 `bneedbill`）减，订单行 `fretquantity` 减、`iFHQuantity` 加（只挂订单行、`iCorID=0` 的行 `iFHQuantity` 应不变）；不符回滚并 409 `u8_rejected`。参照退货申请单生成的退货单另核对申请行 `fretqty` 已退回。

## 审核与弃审 {#verify}

审核或弃审退货单。

```op
POST vouchers/verify
type: sale_return
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000331, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-18"}
```

- 规则同[发货单的审核与弃审](dispatch.md#verify)，含审批流检查。`id` 必须是红字发货单，否则 400「该单据不是退货单（红字发货单）」。成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照来源单据的行生成退货单。

```op
POST vouchers/generate
type: sale_return
```

<!-- fields generate dispatch -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000321,
 "head": {"invoiced": false},
 "lines": [{"source_line_id": 1000654, "quantity": 2}]}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000331, "code": "0000000331", "source_type": "dispatch", "source_id": 1000321,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

三种来源的表头、表体可写字段相同，另可在表头给布尔 `invoiced`。`lines` 必填，行数上限随桥 `maxLines`（缺省 500），`quantity` 填正数。

| `source_type` | 来源 | `source_line_id` | 可退数量 |
| --- | --- | --- | --- |
| `dispatch`（缺省） | 已审核、未关闭、非期初的蓝字发货单，行未关闭 | 原发货行 `iDLsID` | 未开票退货 `iQuantity - iSettleQuantity - fretqtywkp`；已开票退货 `(iSettleQuantity - (iQuantity - fretqtywkp) > 0 ? iQuantity - fretqtywkp : iSettleQuantity) - fretqtyykp`；均不超过原发货行 `iQuantity - iRetQuantity` |
| `sale_order` | 已审核、未关闭的销售订单，行未关闭；只挂订单行 | 订单行 `iSOsID` | `isnull(iFHQuantity,0)`（订单行累计发货数量，已扣过以前的退货），超过 409「超过可退货数量（订单行累计发货数量）」 |
| `sale_return_apply` | 已审核、未关闭的[退货申请单](sale-return-apply.md)，所选申请行未关闭、都挂着同一张蓝字发货单 | 申请行 `AutoID` | 申请行 `iQuantity` 绝对值 − 已退数量 `fretqty` 绝对值 |

### 各来源规则 {#generate-rules}

- 参照发货单：来源须是蓝字发货单（`bReturnFlag=0`、`cVouchType=05`，否则 400「仅支持参照蓝字发货单」）、非期初（400「不支持期初发货单」）。行 `cwhcode` 缺省原发货行仓库。
- 参照销售订单：行 `cwhcode` 缺省订单参照带出的仓库，即存货默认仓库；都没有 400「必须指定仓库」。`invoiced` 省略为未开票退货。
- 参照退货申请单：
  - 开票标志 `bneedbill` 取申请行的，几行不一致 400；表头给了 `invoiced` 须与之一致。行 `cwhcode` 缺省取申请行仓库。功能权限 `SA03020218`。
  - 几个申请行挂同一发货行时可以在一次请求里一起生成：退货单按申请行各写一行，原发货行的可退数量与回写按合计核对。
  - 退货行写 `irtnappid`（申请行 `AutoID`）、`crtnappcode`（申请单号），U8 回写申请行的已退数量 `fretqty`；接口在提交前核对关联和回写，不符回滚并 409。预演是 `rollback` 模式。
- `invoiced`：为 false 时每行不超过未开票可退，为 true 时不超过已开票可退，否则 409「超过未开票可退数量」「超过已开票可退数量」。省略时全部行都在未开票可退内则按未开票，否则全部在已开票可退内则按已开票，均不满足时 409 `state_mismatch`，请按 `invoiced` 拆成两张。
- 保存后在同一事务里核对：新单行数、每行负数量与合计；参照发货单时原发货行 `iRetQuantity` 与 `fretqtywkp`（未开票）或 `fretqtyykp`（已开票）加了本次数量；挂订单的销售订单行 `fretquantity` 加、`iFHQuantity` 减了本次数量（同一订单行按合计）。不符回滚并 409 `u8_rejected`，审计 `detail` 记基准值和实际值。删除、修改红字数量时反向核对。
- 新单主键和单号的取法、类型不符的处理见[参照生单](../../guide/vouchers.md#generate)。

## 关闭与打开 {#close}

关闭或打开退货单，整单或按行（`line_ids` 为 `DispatchLists.iDLsID`）。

```op
POST vouchers/close
type: sale_return
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return", "id": 1000123,
 "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "sale_return", "id": 1000123, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 只收红字非期初退货单（`bReturnFlag=1`、`cVouchType=05`、`bFirst=0`）；关闭要求已审核（409「单据未审核」）；整单打开要求表头已关闭。
- 功能权限：`SA03020205`（关闭）、`SA03020206`（打开）。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

**新增**

`VoucherCO_Sa` VT 10、卡片 03 的 `GetDefaultVoucherDom` 模板，表头 `breturnflag=1`、`cvouchtype=05`，表体不写 `isosid`、`icorid`。另锁 `new:dispatch`（与发货单共用编号）。

**关闭与打开**

走 `OrderClose`，单据类型 10。

**修改参照退货申请单的行**

改数量、删行时申请行 `fretqty` 由 U8 的 `Save` 回写，接口仅核对、不自行写表。

**参照生单**

- 参照发货单：让 U8 按原发货单生成整张红字单（`GetNegaVouchData`），只留请求的行，改为新增，数量改为负的本次退货数，金额按比例缩放后由 U8 按数量和单价重算；`iCorID`、`cCorCode` 指回原发货行和原单号，原行有订单关联时挂上 `iSOsID`、`csocode`、`cordercode`、`iorderrowno`。
- 参照销售订单：`GetNegaVouchData` 只能从已有发货单做，此处改用发货单参照订单的构造（VT 10、卡片 03 模板，参照视图 `sale_RefSOVouch_T` / `sale_RefSOVouch_B`）。
  - 表头 `breturnflag=1`、`cvouchtype=05`、`bneedbill` 按 `invoiced`。
  - 表体价格、税率取订单行，数量写负的本次数量、金额按比例，挂 `iSOsID`、`csocode`、`cordercode`、`iorderrowno`，不挂 `iCorID`、`cCorCode`。
  - 可退数量在事务里加 `UPDLOCK`、`HOLDLOCK` 重读。

</details>

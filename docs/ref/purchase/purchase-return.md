---
title: 采购退货单
summary: 向供应商退货的红字到货单，参照到货单或采购订单生成。
types: purchase_return
---

采购退货单（`purchase_return`）是红字到货单，与[到货单](arrival.md)同表，类型分开。

用 `purchase_return` 读到蓝字到货单 400 `bad_request`，`detail.reason` 为 `type_mismatch`，`detail.type` 是它实际所属的类型。列表、搜索、附件同此条件。

请求里数量一律填正数，接口写成负数；修改和关闭用的行主键 `line_id` 是 `Autoid`。支持整单与按行[关闭与打开](#close)。

## 读取 {#load}

按主键读取采购退货单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: purchase_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000125}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "code": "0000000125",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "ddate": "2026-01-17"},
 "lines": [{"cinvcode": "I0001", "iquantity": "-2"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出采购退货单表头。

```op
POST vouchers/list
type: purchase_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "filter": {"ven_code": "V900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "purchase_return",
 "items": [{"id": 1000125, "code": "0000000125", "doc_date": "2026-01-17", "ven_code": "V900001",
            "verified": false, "red": true}],
 "next": null, "watermark": "10597060"}
```

- 只列 `iBillType=1` 的到货单，`red` 取 `bNegative`，附加列同到货单。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增（无来源） {#create}

不挂到货单和订单，直接新增一张未审核的红字到货单。参照生成用[参照生单](#generate)。

```op
POST vouchers/create
type: purchase_return
```

<!-- fields create -->

| 项 | 规则 |
| --- | --- |
| 必填 | 表头 `cvencode`；行 `cinvcode`、大于 0 的 `iquantity`（填正数，接口写负数、件数和金额，单价为正） |
| 名单 | 同[到货单](arrival.md#create)：部门、价税、币种、存货、计量单位和自由项规则相同 |
| 选项 | 不受「普通业务必有订单」（`PU.bPTHavePO`）限制，该选项打开时也可新增 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "ddate": "2026-01-17"},
 "lines": [{"cwhcode": "W01", "cinvcode": "I0001", "iquantity": 2, "ioritaxcost": 113}]}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "code": "0000000125",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 没有来源，不回写；表头 `bneedbill` 取 U8 模板缺省。已发布审批流时 409。
- 保存后在同一事务里核对表头 `iBillType=1`、`bNegative=1`，行 `iCorId=0`、`iPOsID=0`、数量为负，不符回滚并 409 `u8_rejected`。
- 通用规则见[新增](../../guide/vouchers.md#create)和[无来源新增](../../guide/vouchers.md#sourceless)。

## 参照生单（来源：到货单、采购订单） {#generate}

参照已审核的蓝字到货单（缺省）或采购订单，生成一张未审核的采购退货单。

```op
POST vouchers/generate
type: purchase_return
```

<!-- params -->

<!-- fields generate arrival -->

<!-- fields generate purchase_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000124,
 "lines": [{"source_line_id": 1000789, "quantity": 2}]}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "code": "0000000125", "source_type": "arrival", "source_id": 1000124,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 来源 | `source_type` | `id` | `source_line_id` | 剩余可退数量 |
| --- | --- | --- | --- | --- |
| 蓝字到货单 | `arrival`（缺省） | 到货单 `ID` | 原到货行 `Autoid` | `iQuantity - isnull(fRetQuantity,0)` |
| 采购订单 | `purchase_order` | 订单 `POID` | `PO_Podetails.ID` | `isnull(iArrQTY,0)`（U8 退货时已从累计到货中扣减） |

- `lines` 行数上限随桥 `maxLines`（缺省 500），收 `source_line_id`、`quantity`（正数），可选件数 `inum`（正数）；表头同到货单（`cWhCode` 缺省原到货行仓库，`cDepCode` 缺省原到货单部门）。
- 来源须已审核、未关闭、普通采购；参照到货单时须是蓝字，否则 409「来源须为蓝字到货单」。超过可退数量 409「超过可退货数量」。可退数量按回写口径核对：本单各行数量先按账套数量小数位四舍五入再合计，生单和修改相同。
- 参照到货单时，U8 要求累计退货的数量和件数不大于该到货行已入库的数量和件数，否则 409 `u8_rejected`「本次累计退货数量/件数大于合格入库数量/件数，不能保存！」；还没入库的到货改用[到货拒收单](arrival-reject.md)。
- 计量单位、件数和自由项的规则同[到货单](arrival.md#generate)，取自来源行。按除法折算的外币来源返回 409 `state_mismatch`。
- 多张到货单或多张采购订单用 `sources` 代替 `id` 和 `lines`（一张退货单只能用一种来源）：各张须同供应商、币种、汇率、业务类型，否则 409 `state_mismatch`；表头取第一张，每行缺省税率取自己的来源。格式见[多张来源](../../guide/vouchers.md#generate-sources)。
- 有订单行时，同一订单行上本单退货合计不能超过订单行 `iArrQTY`，否则 409「超过采购订单行可退货数量」。
- 保存后核对来源的累计退货数量、件数和订单累计到货数量、件数已按本次回写，不符回滚并 409 `u8_rejected`；删除退货单时回退。
- 采购类型、币种取自来源，来源上没有采购类型时取默认采购类型，没有币种时取本位币。通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未审核采购退货单的单价、税率、数量和表体行。

```op
POST vouchers/update
type: purchase_return
```

<!-- fields update -->


```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000125,
 "lines": [{"op": "update", "line_id": 1000790, "iquantity": 3, "ioritaxcost": 16.95, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "code": "0000000125",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 单价 `ioricost` / `ioritaxcost` 互斥；税率字段是 `itaxrate`。
- 增减数量不超过来源剩余可退数量；删行后至少留一行。
- 新增行（`op: "add"`）参照到货单或采购订单的行，与本单已有来源同一种，可以是本单还没有引用的单据（须与本单同供应商、币种、汇率、业务类型）；本单两种来源都有时只能用已引用的单据。带 `source_line_id` 和正数 `iquantity`，可选 `inum`，按本单表头汇率与税率计算。
- 数量按绝对值比较，请求写正数，接口写负数。
- 已报检或已入库返回 409 `state_mismatch`。
- 改数量或新增行后核对不超过来源剩余可退数量（按 U8 回写口径，各行数量先按账套数量小数位舍入；超限 409）；保存后核对回写：原到货行 `fRetQuantity`，订单行 `fPoRetQuantity`、`iArrQTY`，以及件数 `fRetNum`、`fPoRetNum`、`iArrNum`。
- 改数量、单价或税率时金额按采购公式重算，保持行原有的含税 / 无税计价方式。

## 删除 {#delete}

删除一张未审核、尚未报检或入库的采购退货单。

```op
POST vouchers/delete
type: purchase_return
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000125}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "deleted": true}
```

- U8 删除时回退来源行累计退货和订单行累计退货、累计到货的数量与件数；接口在同一事务里核对，未回退则回滚并 409 `u8_rejected`。

## 审核与弃审 {#verify}

审核或弃审采购退货单。

```op
POST vouchers/verify
type: purchase_return
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000125, "action": "verify"}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000125, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-17 09:00:00"}
```

- `id` 不是采购退货单（`iBillType` 不为 1）400「不是采购退货单」。
- 弃审时已报检或已入库 409 `state_mismatch`。成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 关闭与打开 {#close}

关闭或打开采购退货单，整单或按行（`line_ids` 为 `PU_ArrivalVouchs.Autoid`）。

```op
POST vouchers/close
type: purchase_return
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_return", "id": 1000124,
 "action": "close", "line_ids": [1000789]}
```

```json 响应
{"ok": true, "type": "purchase_return", "id": 1000124, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000789, "closed": true}]}
```

- 只收采购退货单（`iBillType=1`）；未审核也可关闭。
- 未审核单据受审批流控制时 409 `workflow_enabled`。
- 整单打开时表头与各行均未关闭返回 409。
- 功能权限：`PU04200203`。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 表同到货单（`PU_ArrivalVouch` / `PU_ArrivalVouchs`），登录子系统 `PU`，组件 `VoucherCO_PU`。审核、弃审与到货单是同一组方法（`ConfirmArr` / `CancelconfirmArr`），`Init` 用红字参数。
- 无来源新增：`Init` 用 `bPositive=false`、`sBillType="1"`（同参照到货单生成采购退货单），表头 `ibilltype=1`、`bnegative=1`、不写 `cpocode`，表体不写 `icorid` / `iposid` / `cordercode`。
- 参照生单：表头 `iBillType=1`、`bNegative=1`、`iVTid` 取卡片 26 的缺省模板（出厂 `8169`）；参照到货单时新行 `iCorId` 是原行 `Autoid`，有订单行时带 `iPOsID`、`cordercode`；参照订单时带 `iPOsID`、`cordercode`。单价取原到货行或订单行。
- 可退数量在事务里加 `UPDLOCK`、`HOLDLOCK` 重读。
- 生单回写核对：参照到货单时原到货行 `fRetQuantity` 加、订单行 `fPoRetQuantity` 加、`iArrQTY` 减本次数量；参照订单时订单行 `fPoRetQuantity` 加、`iArrQTY` 减。
- 锁键：与到货单共用编号，两者的生单互相串行（`new:arrival`、`new:purchase_return`）。
- 红字入库（`purchase_in` 参照采购退货单）见[采购入库单](../stock/purchase-in.md)。

</details>

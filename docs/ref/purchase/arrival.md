---
title: 到货单
summary: 供应商到货的蓝字单据，参照采购订单生成，可无来源录入。
types: arrival
---

到货单（`arrival`）记录供应商到货，只指蓝字单。红字到货单是[采购退货单](purchase-return.md)，两者同表但类型分开：用 `arrival` 读到采购退货单 400 `bad_request`，`detail.reason` 为 `type_mismatch`，`detail.type` 是它实际所属的类型。列表、搜索、附件同此条件。

到货单可报检（见[报检单](../quality/inspect.md)），也可作为[采购入库单](../stock/purchase-in.md)的来源。修改和关闭用的行主键 `line_id` 是 `Autoid`。

## 读取 {#load}

按主键读取到货单的表头、表体和审核状态。

```op
POST vouchers/load
type: arrival
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000123}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000123, "code": "0000000123",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "ddate": "2026-01-16"},
 "lines": [{"cinvcode": "I0001", "cwhcode": "W01", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出蓝字到货单表头。

```op
POST vouchers/list
type: arrival
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "filter": {"ven_code": "V900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "arrival",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-16", "ven_code": "V900001",
            "verified": false, "closed": false, "red": false}],
 "next": null, "watermark": "0000000000a1b2c3"}
```

- 只列蓝字到货单（`iBillType` 为 0 或空）。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增（无来源） {#create}

不参照订单，直接新增一张未审核的蓝字到货单。参照订单生成用[参照生单](#generate)。

```op
POST vouchers/create
type: arrival
```

<!-- fields create -->

| 项 | 规则 |
| --- | --- |
| 必填 | 表头 `cvencode`；行 `cinvcode`、大于 0 的 `iquantity`；缺必填 400「必须填写 x」 |
| 部门 | 不填 `cdepcode` 取供应商档案的分管部门；都没有时在调用 U8 之前 400「无来源到货单需要部门 cDepCode」，`field` 为 `head.cdepcode` |
| 价税 | `ioricost`（无税单价）与 `ioritaxcost`（含税单价）只能给一个，都不给按 0；税率 `itaxrate` 缺省取存货档案；`cptcode` 缺省取默认采购类型，没有就不写 |
| 币种 | 固定本位币、汇率 1；外币供应商 409「外币供应商的到货单本期不支持」 |
| 存货 | 不是外购属性 409；浮动换算率存货 409 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "ddate": "2026-01-16"},
 "lines": [{"cwhcode": "W01", "cinvcode": "I0001", "iquantity": 10, "ioritaxcost": 113}]}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 账套打开采购选项「普通业务必有订单」（`PU.bPTHavePO`）时 409 `state_mismatch`「账套设置了普通业务必有订单（PU.bPTHavePO），不能无来源录入到货单」。
- 业务类型固定「普通采购」，蓝字，制单人是登录操作员姓名；已发布审批流时 409。
- 字段不在名单 400「不能设置字段 x」，不在 U8 模板 400「未知字段 x」。通用规则见[新增](../../guide/vouchers.md#create)和[无来源新增](../../guide/vouchers.md#sourceless)。

## 参照生单（来源：采购订单） {#generate}

参照已审核的采购订单行生成一张未审核的到货单。

```op
POST vouchers/generate
type: arrival
```

<!-- params -->

<!-- fields generate purchase_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000123,
 "head": {"cWhCode": "W01", "dDate": "2026-01-16"},
 "lines": [{"source_line_id": 1000456, "quantity": 10}]}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "code": "0000000124", "source_type": "purchase_order", "source_id": 1000123,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | `id` 是采购订单 `POID`；订单须已审核、未关闭、普通采购，行未关闭、有单价 |
| `lines` | 行数上限随桥 `maxLines`（缺省 500），收 `source_line_id`（`PO_Podetails.ID`）、`quantity`，可选覆盖无税单价 `ioricost`、含税单价 `ioritaxcost`（两者互斥）与税率 `itaxrate`；不给时取采购订单行价格 |
| 剩余数量 | 超订单到货上限由 U8 组件按采购选项 `PU.bOverPO` 与存货档案 `fInExcess` 自行校验（关闭时不超 `iQuantity`，打开时上限 `iQuantity × (1 + fInExcess)`），超限时透传 U8 原文 409 `u8_rejected` |
| `head` | 只收 `cWhCode`（缺省存货默认仓库）、`dDate`（缺省登录日期）、`cMemo`、`cDepCode`（缺省订单部门），键名不分大小写 |

- 保存后在同一事务里核对 U8 已把本次数量加到订单行累计到货数 `iArrQTY`、`fPoArrQuantity` 及累计到货金额 `iArrMoney`（按原币价税合计 `iOriSum` 变动），否则回滚并 409 `u8_rejected`；U8 已自行提交时核对不过为 504 `outcome_unknown`，单据已落库，需人工核对。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未审核到货单，支持改价、改税率、增减数量（不超过采购订单行上限）、删行（至少留一行），以及参照本单已有行所引用的任一张采购订单新增行（`op: "add"`，带 `source_line_id` 和 `iquantity`，可选 `ioricost` / `ioritaxcost` / `itaxrate` / `cwhcode` / `cbmemo` / `cdefine22`–`cdefine37`，本币按本单表头汇率与税率计算）。

```op
POST vouchers/update
type: arrival
```

<!-- fields update -->


```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000124,
 "lines": [{"op": "update", "line_id": 1000789, "iquantity": 8, "ioritaxcost": 16.95, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "code": "0000000124",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 已报检或已入库 409 `state_mismatch`；有拒收数量（[到货拒收单](arrival-reject.md)）时同样 409。
- 改数量或新增行后，接口在同一事务里加锁复查订单行未关闭（`cbCloser`）且不超过可到货上限（`PU.bOverPO` 关闭时 `iQuantity - isnull(iArrQTY,0)`，打开时 `iQuantity × (1 + isnull(fInExcess,0)) - isnull(iArrQTY,0)`，超限 409），保存后核对订单行 `iArrQTY`、`fPoArrQuantity` 按数量差回写及 `iArrMoney` 按原币价税合计差回写，不符回滚并 409 `u8_rejected`；U8 已自行提交时为 504 `outcome_unknown`。
- 改数量、单价（`ioricost` / `ioritaxcost`，互斥）或税率（`itaxrate`）时金额按采购公式重算（保持行原 `bTaxCost` 并反算另一侧单价，本币税额按 `iTaxPrice = iSum - iPrice`）。到货单表体无折扣列。

## 变更已审核单据 {#change}

变更已审核的普通采购蓝字到货单，与 U8 客户端到货单「变更」（`AlterPO`）相同，保存后仍为已审核并写表头变更人 `cChanger`。

```op
POST vouchers/change
type: arrival
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000124,
 "lines": [{"op": "update", "line_id": 1000789, "iquantity": 6, "ioritaxcost": 120}]}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "code": "0000000124",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-16 09:00:00"}, "lines": 1}
```

- 字段名单、行操作（`add` / `update` / `delete`）、单价 / 税率重算与采购订单上限核对同[修改](#update)；不支持 `reason`（400）。
- 闸门：只收已审核（未审核 409「单据未审核，请用修改」）、未关闭（整单或目标行已关闭 409）、非审批流控制的普通采购蓝字到货单；权限为到货单变更 `PU04200112`（数据权限同读取）。
- 下游数量下限：U8 组件不拦截低于下游数量的变更，桥在事务内加锁 `PU_ArrivalVouchs` 核对每行数量不小于已入库（`fValidInQuan + fInValidInQuan`）+ 已退货（`fRetQuantity`）+ 已拒收（`fRefuseQuantity`），有任一下游数量的行不能删除（409 `state_mismatch`），保存后再次核对落库数量、采购订单行 `iArrQTY` / `fPoArrQuantity` / `iArrMoney` 回写及 `cVerifier` / `cChanger` 保持。支持 `dry_run`（`rollback` 模式）与组合写入。

## 删除 {#delete}

删除一张未审核、尚未报检或入库的到货单。

```op
POST vouchers/delete
type: arrival
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000124}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "deleted": true}
```

- 已报检、已入库或有拒收数量（[到货拒收单](arrival-reject.md)）时 409 `state_mismatch`。

## 审核与弃审 {#verify}

审核或弃审蓝字到货单。

```op
POST vouchers/verify
type: arrival
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000124, "action": "verify"}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-16 09:00:00"}
```

- 只收蓝字到货单；调用前已在目标状态 409 `state_mismatch`；弃审时已报检、已入库或有拒收数量（[到货拒收单](arrival-reject.md)）同样 409；成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 关闭与打开 {#close}

关闭或打开蓝字到货单，整单或按行。

```op
POST vouchers/close
type: arrival
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "arrival", "id": 1000124,
 "action": "close", "line_ids": [1000789]}
```

```json 响应
{"ok": true, "type": "arrival", "id": 1000124, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000789, "closed": true}]}
```

| 项 | 规则 |
| --- | --- |
| 类型 | 只收蓝字到货单（`iBillType=0`），采购退货单 400「仅支持蓝字到货单」；采购退货单改用 `type: purchase_return` |
| 关闭 | 未审核的到货单也可关闭（组件实测 U8 `CloseArrItems` 允许）；未审核单据启用审批流时 409 `workflow_enabled`；表头 `ccloser` 非空再关 409「单据已关闭」 |
| 打开 | 表头和各行（`cbcloser`）都没有关闭人时 409「单据未关闭」 |
| `line_ids` | 到货行 `Autoid`；按行规则同采购订单 |
| 响应 | `closed_by` 取表头 `ccloser`（操作员姓名），`closed_at` 取表头 `dclosedate`（只有日期），`lines` 是全部表体行 |

- 关闭只表示不再参照生单，采购入库、来料报检参照时拒绝已关闭的行，不要求已全部入库。
- 所选行没有变成目标状态 409「U8 没有处理任何行」；未选的行被改动 409「U8 同时改动了未选的明细行，已撤销」；U8 拒绝 409 `u8_rejected`（原文）；提交后回读失败 504 `outcome_unknown`，不要重发。
- 可预演（`dry_run`）。通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 表 `PU_ArrivalVouch` / `PU_ArrivalVouchs`，登录子系统 `PU`，组件 `VoucherCO_PU`（`Init` vt 2）。
- 审核、弃审：`ConfirmArr` / `CancelconfirmArr`。关闭、打开：`CloseArrItems` / `OpenArrItems`，与采购订单一样在请求连接的事务里。
- 无来源新增：`sBillType="0"`，表头不写 `cpocode`，表体不写 `iposid` / `cordercode`，`VoucherSave2(…, 2)`。
- 部门缺省取供应商档案分管部门；币种本位币取 `foreigncurrency.iotherused = -1`。
- 锁键：到货单与采购退货单都锁 `new:arrival` 和 `new:purchase_return`（同表同编号，同生单的互锁）。
- 关闭响应的 `closed_at` 取 `dclosedate`，该列只有日期。
- 关闭、打开的提交前核对：所处理的行关闭后都有行关闭人、打开后都没有；按行时未选的行状态和行数须与调用前相同，不符回滚。预演是回滚模式。

</details>

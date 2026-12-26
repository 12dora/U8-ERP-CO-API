---
title: 请购单
summary: 登记采购需求，经采购订单参照后下达采购。
types: purchase_requisition
---

请购单（`purchase_requisition`）登记物料需求，由[采购订单](purchase-order.md#generate)参照。只做普通采购，业务类型固定为「普通采购」。

修改用的行主键 `line_id` 是 `PU_AppVouchs.AutoID`。新增、修改、删除、审核、关闭的通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取请购单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: purchase_requisition
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "code": "0000000123",
 "head": {"cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "fquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出请购单表头。

```op
POST vouchers/list
type: purchase_requisition
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition",
 "filter": {"date_from": "2026-01-01", "verified": false}, "limit": 100}
```

```json 响应
{"ok": true, "type": "purchase_requisition",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "dep_code": "D901", "verified": false, "closed": false}],
 "next": null, "watermark": "10597060"}
```

- 过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的请购单。

```op
POST vouchers/create
type: purchase_requisition
```

<!-- fields create -->

| 字段 | 规则 |
| --- | --- |
| `head.ddate` | `yyyy-MM-dd`，缺省登录日期，格式无效 400 |
| `head.cbustype` | 只能是「普通采购」，缺省同 |
| `lines[].fquantity` | 必填，大于 0、不超过 1000000000000；数量字段是 `fquantity`，不是 `iquantity` |
| `lines[].cinvcode` | 必填 |
| `lines[].drequirdate` | 需求日期，缺省单据日期 |
| `lines[].darrivedate` | 建议订货日期，可省 |
| `lines[].ioricost`、`ioritaxcost` | 原币无税单价、含税单价，可省，不得为负；只能给一个，同给 400「单价和含税单价只能填一个」 |
| `lines[].ipertaxrate` | 税率，不小于 0、小于 1000；缺省取存货档案，档案没有取账套的采购缺省税率（同采购订单表头 `itaxrate`） |
| `lines[].cexch_name` | 币种名称，缺省本位币；按行给，各行可以不同。币种档案里没有的名称 400 |
| `lines[].iexchrate` | 汇率（本币 = 原币 × 汇率）。须大于 0；外币行必填（400「外币行必须填写汇率」）；本位币只能是 1；折算方式为除的币种 409 |
| `lines[].sodid` | 按销售订单做需求跟踪：`sotype` 为 1（缺省）时是订单行 `SO_SODetails.iSOsID`，为 5 时是销售订单号。订单（行）须存在（400），操作员须能读取该销售订单（403 `no_permission`），销售订单须已审核（409），保存事务内加锁再核对一次；存货须做订单跟踪且需求跟踪方式与 `sotype` 对应（订单行号对 1，订单号对 5），否则 U8 拒绝（409 `u8_rejected`） |
| `lines[].sotype` | 不能单独给；给 `sodid` 时为 1（按订单行，可省）或 5（按订单号），`sodid` 为空串（清除跟踪）时只能是 0 |

`sotype`、`iexchrate` 和按订单行跟踪的 `sodid` 只收数字或数字文本，按订单号跟踪的 `sodid` 收订单号文本（最长 30 字符）；布尔值 400。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition",
 "head": {"ddate": "2026-01-15", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "fquantity": 10, "ioritaxcost": 113}]}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 表头没有必填项；每行缺存货 400「必须填写存货编码」，数量不大于 0 400「数量必须大于 0」。
- 原币金额、税额由接口按所给单价计算，本币列按行汇率折算，本币税额 = 本币价税合计 − 本币无税金额（算法见[金额与计量](../../guide/vouchers.md#amounts)）。
- 给了 `sodid` 时接口写 `sotype`（缺省 1），订单号 `csocode`、行号 `irowno` 取自订单（行），不能由调用方给；按订单号跟踪的行没有行号。不回写销售订单，也不要求存货与订单行相同。
- 有计量单位组的存货，采购单位、换算率和件数由接口按存货档案补。
- 制单人是登录操作员姓名。主键、单号、审核人等不可填字段和 400 规则见[新增](../../guide/vouchers.md#create)。

## 修改 {#update}

修改未审核请购单的表头和表体，行可新增、修改、删除。

```op
POST vouchers/update
type: purchase_requisition
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "fquantity": 20}]}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 只改未审核、未关闭、没有下游的普通采购请购单，否则 409 `state_mismatch`；审批中 409 `workflow_enabled`。
- 修改数量、单价、税率、币种或汇率的行按行上的币种、汇率重算金额。给了单价以它为准；没给时含税计价的行保持原币含税单价，无税计价的保持无税单价，另一单价按税率换算。
- 更换币种时汇率未传：改为本位币取 1，改为其他外币 400。只改备注、自定义项、日期等时，币种、汇率与价税金额不动。
- `sodid` 传空串清除需求跟踪（`sotype` 归 0）；未传则不变。
- 行操作里空的 `cinvcode` 当作没传。行操作规则见[行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的请购单。

```op
POST vouchers/delete
type: purchase_requisition
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "deleted": true}
```

- 只删未审核、未关闭、普通采购、未被采购订单参照、没有累计订货或询价数量的请购单，否则 409 `state_mismatch`。

## 审核与弃审 {#verify}

审核或弃审请购单。

```op
POST vouchers/verify
type: purchase_requisition
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-15 10:30:00"}
```

| 动作 | 拒绝条件 |
| --- | --- |
| 审核、弃审 | 非普通采购；表头或任一行已关闭 409；已发布审批流或 `IsWfControlled=1` 409 `workflow_enabled` |
| 弃审 | 已被采购订单参照（`PO_Podetails.iAppIds`），或已有累计订货、合同、询价数量，409 `state_mismatch` |

- 调用前已在目标状态 409 `state_mismatch`；成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 关闭与打开 {#close}

关闭或打开请购单，支持整单或按行（`line_ids` 为 `PU_AppVouchs.AutoID`）。

```op
POST vouchers/close
type: purchase_requisition
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_requisition", "id": 1000123, "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "purchase_requisition", "id": 1000123, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 省略 `line_ids` 为整单操作：只写表头关闭状态，不改表体行的关闭状态，响应 `lines` 为空数组。
- 传 `line_ids` 为按行操作：响应 `lines` 返回全部表体行的关闭状态。
- 关闭要求已审核；表头或所选行已关闭时再关返回 409。
- 整单打开要求表头已关闭，按行打开要求所选行已关闭，否则 409「单据未关闭」。
- 通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 表 `PU_AppVouch` / `PU_AppVouchs`，卡片 27，登录子系统 `PU`。新增走 `VoucherCO_PU.VoucherSave2`（状态 2），修改状态 1，单号由 `GetVoucherNO(头, "27", …)` 取。
- 审核、弃审是 `VoucherCO_PU` 的 `ConfirmApp` / `CancelconfirmApp`，状态列 `cVerifier`、`cAuditDate`。
- 整单关闭、打开走 `CloseApp` / `OpenApp`，只写 / 清表头 `cCloser`、`dCloseDate`、`dCloseTime`；按行走 `CloseAppItems` / `OpenAppItems`。
- 价税：本位币取 `foreigncurrency.iotherused = -1`，接口补原币和本币的单价、金额、税额、价税合计（`fmoney` 是本币价税合计），`bTaxCost` 按所给单价写 1 或 0。
- 需求跟踪：`PU_AppVouchs.SoType`（1 按订单行，`SoDId` 为订单行 `iSOsID` 的文本；5 按订单号，`SoDId` 为订单号）、`csocode`、`irowno`。
- 修改、删除、弃审在事务里调用 U8 之前再查一遍下游（锁住请购行），查到就回滚并 409。

</details>

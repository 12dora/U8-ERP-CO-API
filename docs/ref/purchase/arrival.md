---
title: 到货单
summary: 供应商到货的蓝字单据，参照采购订单生成，可无来源录入。
types: arrival
---

到货单（`arrival`）记录供应商到货，只指蓝字单。红字到货单是[采购退货单](purchase-return.md)，两者同表但类型分开：用 `arrival` 读到采购退货单 400 `bad_request`，`detail.reason` 为 `type_mismatch`，`detail.type` 是它实际所属的类型。列表、搜索、附件同此条件。

到货单可报检（见[报检单](../quality/inspect.md)），也可作为[采购入库单](../stock/purchase-in.md)的来源。修改和关闭用的行主键 `line_id` 是 `Autoid`。

## 读取 {#load}

按主键读取到货单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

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
- 报检、入库回写到货行累计数量（`finspectquantity`、`fvalidinquan` 等）时到货单的行版本不变，列表增量看不到；见[单据事件](../../events.md)的「到货单的执行进度」。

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
 "next": null, "watermark": "10597060"}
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
| 存货 | 不是外购属性 409 |
| 计量单位 | 有换算率的存货可带辅计量单位 `cunitid`、件数 `inum`（正数，最多 6 位小数）；不给单位取存货的采购默认单位。固定换算不给件数时按换算率折算；浮动换算须给件数或由单位档案的换算率折算，换算率 = 数量 ÷ 件数 |
| 自由项 | `cfree1`–`cfree10`，存货启用了哪几项由 U8 核对 |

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
| `lines` | 行数上限随桥 `maxLines`（缺省 500），收 `source_line_id`（`PO_Podetails.ID`）、`quantity`，可选件数 `inum`，可选覆盖无税单价 `ioricost`、含税单价 `ioritaxcost`（两者互斥）与税率 `itaxrate`；不给时取采购订单行价格 |
| 剩余数量 | U8 按采购选项 `PU.bOverPO` 校验到货上限：关闭时不超过订单数量 `iQuantity`，打开时上限 `iQuantity × (1 + fInExcess)`（存货档案）；超限返回 409 `u8_rejected`（U8 原文） |
| 计量单位 | 单位取订单行。不给 `inum` 时，固定换算按换算率、浮动换算按订单行的数量与件数之比折算；浮动换算给 `inum` 时，换算率 = 数量 ÷ 件数。订单行没有辅计量单位时不能给 `inum`（400） |
| 自由项 | `cfree1`–`cfree10` 照抄订单行 |
| 不支持 | 按除法折算的外币订单，返回 409 `state_mismatch` |
| `head` | `cWhCode`（缺省存货默认仓库）、`dDate`（缺省登录日期）；`cMemo`、`cDepCode`、`cPersonCode`、`cPTCode`、`iTaxRate`、`iExchRate` 和 `cdefine1`–`cdefine16` 不给时取订单。给空串：`cMemo`、`cPersonCode`、`cdefine1`–`cdefine16` 留空，`cPTCode` 取默认采购类型，其余同不给；`cPayCode`（付款条件）、`cSCCode`（发运方式）不给就不写。键名不分大小写 |
| 行 | 另可带仓库 `cWhCode`、备注 `cbMemo`、`cdefine22`–`cdefine37`；备注和自定义项不给时取订单行（与 U8 客户端参照订单一致），给空串即留空。没有自带税率的行按表头给的 `iTaxRate` |
| 汇率 | 本位币只能是 1，否则 400 |

- 部门、业务员、采购类型、付款条件、发运方式的编码由 U8 保存时核对，不正确时 409 `u8_rejected`（U8 原文）。
参照多张采购订单用 `sources` 代替 `id` 和 `lines`：

| 项 | 规则 |
| --- | --- |
| 格式 | `[{"id": 订单 POID, "lines": [...]}, ...]`，通用规则见[多张来源](../../guide/vouchers.md#generate-sources) |
| 一致性 | 各张订单同供应商、币种、汇率、业务类型，否则 `409 state_mismatch`（`field` 为 `sources.<i>`）；部门、业务员、采购类型、税率可以不同 |
| 表头 | 部门、业务员、采购类型、税率、订单号 `cpocode` 取第一张订单；每行的订单号、缺省税率取自己的订单 |

- 保存后在同一事务里核对订单行的累计到货数 `iArrQTY`、`fPoArrQuantity` 按本次数量回写，累计到货金额 `iArrMoney` 按原币价税合计 `iOriSum` 回写，累计件数 `iArrNum`、`fPoArrNum` 按本单件数回写（U8 逐行按账套的数量、件数小数位舍入后累加，累计数也舍入到该位数，核对时同样计算）；不符回滚并返回 409 `u8_rejected`。
- U8 已自行提交而核对不过时返回 504 `outcome_unknown`：单据已落库，需人工核对。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未审核到货单的单价、税率、数量和表体行。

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

- 增减数量不超过采购订单行上限；删行后至少留一行。
- 新增行（`op: "add"`）参照采购订单行，可以是本单还没有引用的订单（须已审核、未关闭，与本单同供应商、币种、汇率、业务类型，否则 409 `state_mismatch`；表头订单号不变）：带 `source_line_id`、`iquantity`，可选 `inum`、`ioricost` / `ioritaxcost` / `itaxrate` / `cwhcode` / `cbmemo` / `cdefine22`–`cdefine37`；按本单表头汇率与税率计算。
- 已报检、已入库或有拒收数量（[到货拒收单](arrival-reject.md)）时返回 409 `state_mismatch`。
- 改数量或新增行后复查订单行未关闭（`cbCloser`）且不超过可到货上限：`PU.bOverPO` 关闭时 `iQuantity - iArrQTY`，打开时 `iQuantity × (1 + fInExcess) - iArrQTY`；超限返回 409。增量按 U8 回写口径（各行数量先按账套数量小数位舍入）核对。
- 保存后核对订单行 `iArrQTY`、`fPoArrQuantity`、`iArrMoney` 和件数 `iArrNum`、`fPoArrNum` 按差额回写；不符回滚并返回 409 `u8_rejected`，U8 已自行提交时返回 504 `outcome_unknown`。
- 改数量、单价（`ioricost` / `ioritaxcost`，互斥）或税率时，金额按采购公式重算：保持行原有的含税 / 无税计价方式，反算另一侧单价。到货单表体无折扣列。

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
- 只收已审核、未关闭、不受审批流控制的普通采购蓝字到货单：未审核返回 409「单据未审核，请用修改」，整单或目标行已关闭返回 409。
- 功能权限 `PU04200112`（到货单变更），数据权限同读取。
- 每行数量不小于已入库（`fValidInQuan + fInValidInQuan`）、已退货（`fRetQuantity`）、已拒收（`fRefuseQuantity`）之和；有下游数量的行不能删除。违反时返回 409 `state_mismatch`。
- 保存后核对落库数量、订单行 `iArrQTY` / `fPoArrQuantity` / `iArrMoney` 回写，以及审核人和变更人。
- 支持 `dry_run`（`rollback` 模式）和组合写入。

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
- 删除后在同一事务里核对订单行的 `iArrQTY`、`fPoArrQuantity` 和件数 `iArrNum`、`fPoArrNum` 已减回，不符回滚并 409 `u8_rejected`。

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
| 关闭 | 未审核的到货单也可关闭；未审核单据启用审批流时 409 `workflow_enabled`；表头 `ccloser` 非空再关 409「单据已关闭」 |
| 打开 | 表头和各行（`cbcloser`）都没有关闭人时 409「单据未关闭」 |
| `line_ids` | 到货行 `Autoid`；按行规则同采购订单 |
| 响应 | `closed_by` 取表头 `ccloser`（操作员姓名），`closed_at` 取表头 `dclosedate`（只有日期），`lines` 是全部表体行 |

- 关闭只表示不再参照生单，采购入库、来料报检参照时拒绝已关闭的行，不要求已全部入库。
- 所选行没有变成目标状态：409「U8 没有处理任何行」；未选的行被改动：409「U8 同时改动了未选的明细行，已撤销」。
- U8 拒绝：409 `u8_rejected`（原文）；提交后回读失败：504 `outcome_unknown`，不要重发。
- 可预演（`dry_run`）。通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 表 `PU_ArrivalVouch` / `PU_ArrivalVouchs`，登录子系统 `PU`，组件 `VoucherCO_PU`（`Init` vt 2）。
- 审核、弃审：`ConfirmArr` / `CancelconfirmArr`。关闭、打开：`CloseArrItems` / `OpenArrItems`，与采购订单一样在请求连接的事务里。
- 无来源新增：`sBillType="0"`，表头不写 `cpocode`，表体不写 `iposid` / `cordercode`，`VoucherSave2(…, 2)`。
- 部门缺省取供应商档案分管部门；币种本位币取 `foreigncurrency.iotherused = -1`。
- 锁键：到货单与采购退货单都锁 `new:arrival` 和 `new:purchase_return`（同表同编号，同生单的互锁）。
- 关闭、打开的提交前核对：所处理的行关闭后都有行关闭人、打开后都没有；按行时未选的行状态和行数须与调用前相同，不符回滚。预演是回滚模式。

</details>

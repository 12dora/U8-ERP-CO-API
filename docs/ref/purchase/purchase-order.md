---
title: 采购订单
summary: 向供应商订货，到货、入库、开票的来源单据。
types: purchase_order
---

采购订单（`purchase_order`）是向供应商的订货单。下游有[到货单](arrival.md)、[采购入库单](../stock/purchase-in.md)和[采购发票](purchase-invoice.md)，它们参照订单生成并回写订单行的累计数量。

修改、关闭和变更用的行主键 `line_id` 是 `PO_Podetails.ID`。已审核的订单改数量或明细用[变更](#change)，不能用修改。通用规则见[单据通用规则](../../guide/vouchers.md)。

订单不支持接口锁定：`vouchers/lock` 对采购订单 400。其他操作员在 U8 客户端锁定的订单，修改、删除、审核、弃审返回 409 `state_mismatch`「单据已被 X 锁定」（锁定人本人不受影响）；关闭、打开和参照生单不查锁定。

## 读取 {#load}

按主键读取采购订单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: purchase_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "code": "0000000123",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "dpodate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10", "itaxprice": "113"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15 10:30:00"}}
```

- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。
- 表体另带行版本 `dufts` 和累计接收、到货、合格、退货、拒收数量（`freceivedqty`、`fpoarrquantity`、`fpovalidquantity` 等，全部列名见[读取](../../guide/vouchers.md#load)）。

## 列表 {#list}

按条件分页列出采购订单表头。

```op
POST vouchers/list
type: purchase_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order",
 "filter": {"ven_code": "V900001", "closed": false}, "limit": 100}
```

```json 响应
{"ok": true, "type": "purchase_order",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "ven_code": "V900001",
            "verified": true, "closed": false, "locker": null}],
 "next": null, "watermark": "10597060"}
```

- 附加列 `locker` 是锁定人姓名，未锁定为 null 或空串。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的采购订单。

```op
POST vouchers/create
type: purchase_order
```

<!-- fields create -->

| 项 | 规则 |
| --- | --- |
| 必填 | 表头供应商 `cvencode`（400「必须填写供应商」）、部门 `cdepcode`（400「必须填写部门」）；每行存货 `cinvcode`（400「必须填写存货编码」）、大于 0 的 `iquantity`（400「数量必须大于 0」）、无税单价 `iunitprice` 或含税单价 `itaxprice` 之一（400「必须填写单价或含税单价」） |
| `cptcode` | 采购类型，缺省取默认采购类型；没有默认时不写，由 U8 判断，U8 要求时 409 `u8_rejected` 带原文 |
| `cbustype` | 业务类型，缺省「普通采购」 |
| `cexch_name`、`nflat` | 币种、汇率，缺省本位币、汇率 1。按除法折算的外币（折算方式 `foreigncurrency.bcal = 0`）不支持：新增、修改、变更返回 409 `state_mismatch`「币种 X 按除法折算，接口不支持」，订单原币种按除法折算时同样返回 |
| `itaxrate` | 表头税率，缺省取采购选项「专用发票默认税率」`PU.iDefaultZHBVRate`，没有时取「进项税率默认值」`AA.iImpTaxRateDefault`，再没有取 13 |
| `dpodate` | 订单日期，缺省登录日期 |
| `darrivedate`（表头） | 只作各行计划到货日的缺省 |
| `ipertaxrate`（行） | 行税率。未给时见下文「行税率缺省」 |

行税率缺省（行上未给 `ipertaxrate`）：

- 新增订单：请求表头给了 `itaxrate` 取表头值；否则取存货档案 `iTaxRate`，档案没填取表头缺省税率。
- 修改、变更时新增的行：请求表头给了 `itaxrate` 或订单表头已有税率时取表头税率；两者都为空时取存货档案 `iTaxRate`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order",
 "head": {"cvencode": "V900001", "cdepcode": "D901", "dpodate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxprice": 113}]}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 金额、价税由接口计算（U8 的业务组件保存时不重算），算法见[金额与计量](../../guide/vouchers.md#amounts)。
- 有计量单位组的存货：采购单位 `cunitid`（缺省取存货档案的采购默认单位，没有时取主计量单位）、换算率和件数 `inum` 由接口按存货档案补齐。
- 修改已有行时，浮动换算的存货只要存货和单位没变，就保留行上原有的换算率；给了 `inum` 且与换算率对不上时，换算率按数量 ÷ 件数重算。固定换算的存货仍取存货档案。
- 无计量单位组的存货不能传 `cunitid`、`inum`（400「不能设置字段 x」）。
- 响应的 `lines` 是保存后的表体行数。不可填字段和 400 规则见[新增](../../guide/vouchers.md#create)。

## 参照生单（来源：请购单） {#generate}

参照一张或多张已审核的[请购单](requisition.md)生成一张未审核的采购订单，供应商由调用方给出。

```op
POST vouchers/generate
type: purchase_order
```

<!-- params -->

<!-- fields generate purchase_requisition -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order",
 "head": {"cvencode": "S900001", "dpodate": "2026-01-16"},
 "sources": [
  {"id": 1000201, "lines": [{"source_line_id": 1000301, "quantity": 10, "itaxprice": 113}]},
  {"id": 1000202, "lines": [{"source_line_id": 1000305, "quantity": 5, "itaxprice": 56.5}]}]}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "code": "0000000123", "source_type": "purchase_requisition",
 "source_id": 1000201, "source_ids": [1000201, 1000202],
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

| 项 | 规则 |
| --- | --- |
| 来源 | 一张用 `id` + `lines`，多张用 `sources`；`id` 是请购单 `ID`，`source_line_id` 是 `PU_AppVouchs.AutoID`。请购单须已审核（变更后已重新审核）、未关闭、普通采购，业务流程允许采购订单参照请购单；行未关闭、没有合同数量。不满足返回 409 `state_mismatch`。保存事务里加锁按同样条件再核对一次，请购单行在此期间被修改也返回 409 `state_mismatch` |
| 剩余数量 | U8 按采购选项「是否允许超请购订货」`PU.bOverAPP` 校验：关闭时累计订货数量不超过请购数量 `fQuantity`，打开时上限 `fQuantity × (1 + fBuyExcess)`（存货档案）；超限返回 409 `u8_rejected`（U8 原文） |
| `head` | 字段同[新增](#create)，`cvencode` 必填。`cdepcode`、`cpersoncode`、`cptcode`、`cmemo`、表头自定义项 `cdefine1`–`cdefine16` 缺省取第一张请购单（自定义项给空串即留空），请购单也没有部门时 400「必须填写部门」 |
| 币种 | `cexch_name` 缺省取请购单行的币种。订单币种与请购单行不同时，采购选项「订单拷贝请购单允许币种不一致」`PU.bCopyVouchCanUseDiffCurrency` 须打开，否则 409 `state_mismatch`。外币的 `nflat` 缺省取请购单行的汇率，没有时 400 |
| 单价 | 行上给 `itaxprice` 或 `iunitprice`，给了的不改。都不给时：采购选项「订单参照请购生单重新取价」`PU.bCopyCGQGDToCGDDReGetCost` 打开，由 U8 按「其它单据单价录入方式」`PU.cOtherCostEditMode` 取价（取自供应商存货价格表价格、最新价格；手工录入时 U8 不取），取到时连同税率写入订单行（调用方给了行税率或表头税率时税率不改）；没取到，且「订单参照请购生单携带价格」`PU.bCopyCGQGDToCGDDUseQGDPirce` 打开且币种相同，取请购单行的原币单价；仍没有单价 400「必须填写单价或含税单价」 |
| 价格表方式 | 单价录入方式为价格表时，U8 保存订单要求每行的供应商和存货在供应商存货价格表中有记录，否则 409 `u8_rejected`（带单价的行也一样） |
| 行字段 | `ipertaxrate` 依次取行、表头 `itaxrate`、请购单行税率；`darrivedate` 依次取行、表头、请购单行需求日期；`cunitid`、`inum`、`cbmemo`、`cdefine22`–`cdefine37` 不给时取请购单行。浮动换算的存货按请购单行的数量与件数之比换算（给了 `inum` 时按本次数量与 `inum` 之比）。存货、自由项、项目、需求跟踪和预测批号取请购单行，不能覆盖（400「不能设置字段 x」） |
| 不带入 | 请购单的扩展自定义项，需要时生成后修改 |

- 保存后在同一事务里核对请购单行的累计订货数量 `iReceivedQTY` 按本次数量回写；不符回滚并返回 409 `u8_rejected`。
- 生成的订单改数量、删行、删单时，U8 相应调整请购单行的累计订货数量。
- 请购单被订单参照后不能弃审、修改、删除，见[请购单](requisition.md#verify)。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未审核采购订单的表头和表体，行可新增、修改、删除。

```op
POST vouchers/update
type: purchase_order
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 20}]}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 只改未审核、未关闭、没有下游的订单，否则 409 `state_mismatch`；审批中 409 `workflow_enabled`。
- 可写字段同新增；行操作规则见[行操作](../../guide/vouchers.md#lines)。
- 已审核订单的修改用 [变更](#change)。

## 变更已审核订单 {#change}

与 U8 客户端「变更」相同：修改已审核的采购订单，保存后仍为已审核，表头写变更人（`cChanger`）。

```op
POST vouchers/change
type: purchase_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 30}]}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "code": "0000000123",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15 10:30:00"}, "lines": 1}
```

| 拒绝条件 | 错误 |
| --- | --- |
| 单据未审核（`cVerifier` 为空） | 409 `state_mismatch`「单据未审核，请用修改」 |
| 整单关闭，要改或删的行已关闭，或他人锁定 | 409 `state_mismatch` |
| 改数量的行小于该行已到货、已入库、已开票数量的最大值，或删除有这些数量的行 | 409 `state_mismatch`「第 n 行数量不能小于已到货/已入库/已开票数量」，数据不动 |
| 表头改汇率 `nflat` 而单据有已关闭明细 | 409 `state_mismatch`「单据存在已关闭明细，不能变更汇率」 |
| 审批流控制或审批中 | 409 `workflow_enabled` |
| 保存后回读不再是已审核 | 回滚，409 `u8_rejected` |
| U8 已保存但回读失败 | 504 `outcome_unknown`，先读取核对再决定是否重试 |

- 请求结构同修改（`head`、`lines` 至少一项非空）。`reason` 只有发货单可填，采购订单填写 400。
- 下游数量下限由接口校验（U8 不校验）：保存前校验一次，提交前按实际保存的数量再校验一次。
- 不写变更历史表。改汇率会重算全部明细。
- 功能权限 `PU0306`（「录入」「修改」的功能 id 不放行变更）。写入策略要单独放行：`{"type":"purchase_order","ops":["change"]}`，只读账套的处理见[变更](../../guide/vouchers.md#change)。

## 删除 {#delete}

删除一张未审核的采购订单。

```op
POST vouchers/delete
type: purchase_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "deleted": true}
```

- 只删未审核、没有下游单据的订单，否则 409 `state_mismatch`。他人锁定的订单 409「单据已被 X 锁定」。

## 审核与弃审 {#verify}

审核或弃审采购订单。

```op
POST vouchers/verify
type: purchase_order
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-15 10:30:00"}
```

- 调用前已在目标状态 409 `state_mismatch`；他人锁定 409 `state_mismatch`；成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 关闭与打开 {#close}

关闭或打开采购订单，整单或按行。

```op
POST vouchers/close
type: purchase_order
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_order", "id": 1000123,
 "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "purchase_order", "id": 1000123, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- `line_ids` 是 `PO_Podetails.ID`，省略为整单。
- 关闭要求订单已审核，未审核返回 409「单据未审核」。
- 只关部分行时表头关闭人为空；全部行关闭后 U8 才写表头。
- 提交前核对表头与目标行达到目标关闭状态、未选行保持原状，否则回滚并返回 409：表头不符「U8 返回成功但表头关闭状态不符」，行未处理「U8 没有处理任何行」。
- 关闭只表示不再参照生单，不要求已全部到货。通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 登录子系统 `PU`。关闭、打开、变更都走 U8 采购组件，在请求连接的事务里；变更的预演是 `rollback` 模式，销售、采购组件都留在事务里，最后回滚。
- 变更的数据权限对象同读取。
- U8 采购组件的 `DoLock` 一律回「本张已经被修改,不能锁定.」，所以接口不开放锁定（见[已知限制](../../limitations.md)）。
- 锁定人在表头 `cLocker`，值是操作员姓名；比较姓名时两边去空格。

</details>

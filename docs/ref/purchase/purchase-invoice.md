---
title: 采购发票
summary: 供应商开具的发票，参照采购入库单或采购订单生成，也可无来源新增；复核后可在应付款管理审核。
types: purchase_invoice
---

采购发票（`purchase_invoice`）只做普通采购，类型 `cPBVBillType` 为 `01` 专用发票、`02` 普通发票或 `03` [运费发票](#freight)，都分蓝字和红字。三种建法：

- 参照[采购入库单](../stock/purchase-in.md)：一张或多张入库单合并成一张发票，见[参照生单](#generate)。
- 直接参照[采购订单](purchase-order.md)：没有入库单时开票，见[参照生单](#generate)。
- 无来源：见[新增](#create)。运费发票只有这一种。

发票再用于[采购结算](purchase-settle.md)。

修改用的行主键 `line_id` 是发票行 `ID`。发票有两级审核：采购复核（`verify`、`unverify`）和应付款管理的应付审核（`arap_verify`、`arap_unverify`），见[审核与弃审](#verify)。

读取返回的 `state`：

- `verified`、`verifier`、`verified_at`：采购复核。
- `arap_verified`、`arap_verifier`、`arap_verified_at`：应付审核。
- `gl_voucher`：应付明细是否已制单。

本页所有写入要求账套的会计期间为自然月，否则返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。

新增、生单、修改、删除另要求账套启用采购管理（有采购启用日期），否则返回 409 `state_mismatch`「账套未启用采购管理（没有采购启用日期），不能处理采购发票」。

## 读取 {#load}

按主键读取采购发票的表头、表体和审核状态。

```op
POST vouchers/load
type: purchase_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "id": 1000130}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "code": "I0000001",
 "head": {"cvencode": "V900001", "cpbvbilltype": "01"},
 "lines": [{"cinvcode": "I0001", "ipbvquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "arap_verified": false, "gl_voucher": false}}
```

- 查询运费发票用采购发票的读取权限，不另设一项。
- 读取直接查表。返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出采购发票表头。

```op
POST vouchers/list
type: purchase_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "filter": {"ven_code": "V900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "purchase_invoice",
 "items": [{"id": 1000130, "code": "I0000001", "doc_date": "2026-01-18", "ven_code": "V900001",
            "verified": false, "reviewer": null, "reviewed_at": null, "ap_verifier": null}],
 "next": null, "watermark": "10597060"}
```

- 附加列 `reviewer`、`reviewed_at`（采购复核，与 `verifier`、`verified_at` 相同）和 `ap_verifier`（应付款管理的审核人）。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增（无来源） {#create}

不参照入库单和订单，直接新增一张未复核的采购发票。表头 `red` 为 `true` 时是红字发票。

```op
POST vouchers/create
type: purchase_invoice
```

<!-- fields create -->

| 项 | 规则 |
| --- | --- |
| 必填 | 表头 `cvencode`、`cpbvcode`；行 `cinvcode`、大于 0 的 `ipbvquantity`，以及 `ioricost`（无税单价）与 `ioritaxcost`（含税单价）中的一个 |
| 红字 | 数量仍填正数，接口写负的数量和金额，单价为正 |
| 缺省 | 部门、业务员、币种取供应商档案；行税率依次取行 `itaxrate`、表头 `ipbvtaxrate`、存货档案；普通发票（`02`）税率为 0 |
| 币种 | `cexch_name` 是币种名称；外币必须给汇率 `cexchrate`，本位币汇率只能是 1；按除法折算的外币 409 |
| 存货 | 须是外购或应税劳务属性，否则 409。应税劳务存货的行写费用标志 `bExBill=1`，与 U8 客户端参照存货时相同 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice",
 "head": {"cvencode": "V900001", "cpbvcode": "I0000002", "cpbvbilltype": "01", "dpbvdate": "2026-01-18", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "ipbvquantity": 10, "ioricost": 100, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000131, "code": "I0000002",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 账套打开采购选项「普通业务必有订单」（`PU.bPTHavePO`）时，蓝字发票 409 `state_mismatch`「账套设置了普通业务必有订单（PU.bPTHavePO），不能无来源录入采购发票」；红字发票不受限制。
- 没有来源，不回写入库单和订单的累计开票数。
- 保存后核对红蓝字标志、数量方向和行上没有来源，不符回滚并 409 `u8_rejected`。
- 通用规则见[新增](../../guide/vouchers.md#create)和[无来源新增](../../guide/vouchers.md#sourceless)。

### 运费发票 {#freight}

表头 `cPBVBillType` 为 `03`，其余同上，不同处：

| 项 | 规则 |
| --- | --- |
| 存货 | 只收应税劳务属性的存货，否则 409 |
| 扣税类别 | 表头 `idiscounttaxtype`：`1` 应税内含（缺省），税额 = 价税合计 × 税率；`0` 应税外加，税额 = 无税金额 × 税率。只有运费发票可以给 |
| 金额 | 行上给单价，或给价税合计 `iorisum`（与单价互斥，大于 0，最多 2 位小数）。写了 `iorisum` 就不能为空。给 `iorisum` 时数量可以不填，单价随之为空 |
| 税率 | 依次取行、表头、存货档案，须不小于 0 且小于 100（先按 4 位小数四舍五入）；三处都没有时 400 |
| 必有订单 | 不受「普通业务必有订单」限制，与 U8 相同 |
| 红字 | `red` 为 `true`，数量和 `iorisum` 都填正数 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice",
 "head": {"cvencode": "V900001", "cpbvcode": "I0000003", "cpbvbilltype": "03", "dpbvdate": "2026-01-18", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0009", "iorisum": 1000, "itaxrate": 9}]}
```

- 参照生单不收运费发票（400）：U8 的运费发票没有参照生单。
- 修改同[修改](#update)：另可改 `iorisum`，不能新增行；改数量时单价不变；没有单价的行只改数量时金额不变，只改税率时原币无税金额不变、重算税额和价税合计；没有数量的行改单价时必须同时给数量，否则 400。
- [采购结算](purchase-settle.md)（自动、手工）都不收运费发票（409），费用结算和费用分摊请在 U8 客户端处理。
- 应付审核、制单、核销、转账、并账、红票对冲、汇兑损益和票据背书与其他采购发票相同，往来单据类型代码是 `03`。

## 参照生单（来源：采购入库单、采购订单） {#generate}

参照已审核的采购入库单行（缺省）或采购订单行，生成一张未复核的采购发票。

```op
POST vouchers/generate
type: purchase_invoice
```

<!-- params -->

来源是采购入库单时的可写字段：

<!-- fields generate purchase_in -->

来源是采购订单时的可写字段：

<!-- fields generate purchase_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice",
 "head": {"cPBVCode": "I0000001", "cPBVBillType": "01", "dPBVDate": "2026-01-18"},
 "sources": [{"id": 1000140, "lines": [{"source_line_id": 1000141, "quantity": 10}]},
             {"id": 1000142, "lines": [{"source_line_id": 1000143, "quantity": 5}]}]}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "code": "I0000001", "source_type": "purchase_in", "source_id": 1000140,
 "source_ids": [1000140, 1000142],
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

| `source_type` | 来源 | `source_line_id` | 数量 |
| --- | --- | --- | --- |
| `purchase_in`（缺省） | 已审核、普通采购、行未结算且有单价的采购入库单，蓝字或红字，参照订单或无来源的都可以 | 入库行 `AutoID` | 不超过入库数量 − 已开票数量（红字取绝对值），超过 409「超过可生单数量」 |
| `purchase_order` | 已审核、普通采购、行有单价的采购订单 | 订单行 `ID` | U8 不按订单数量和关闭状态限制，接口也不限制 |

| 项 | 规则 |
| --- | --- |
| 单张、多张 | 一张来源用 `id` + `lines`，多张用 `sources`（1 到 200 张，`id` 不重复，与 `id`、`lines` 互斥）。行数合计上限随桥 `maxLines`（缺省 500） |
| 多张的一致性 | 须同一供应商、业务类型、币种、汇率，否则 409（`field` 为 `sources.<i>.id`）；部门、业务员、采购类型、税率可以不同，表头取第一张蓝字来源，没有蓝字来源时取第一张 |
| 红字发票 | 参照入库单：来源全部是红字入库单，`quantity` 填正数。参照订单：表头 `red` 为 `true`，`quantity` 填正数。接口写负的数量和金额，单价为正 |
| 红字行并入蓝字发票 | 红字入库单与蓝字入库单一起参照时，红字行 `quantity` 填负数，发票仍是蓝字；至少要有一行蓝字。只能用 `sources`，单张来源的 `quantity` 必须大于 0 |
| 表头 | `cPBVCode`（发票号）必填，最长 30；`cPBVBillType` 为 `01` 专用（缺省）或 `02` 普通；`dPBVDate` 缺省登录日期 |
| 表头缺省 | 部门、业务员、采购类型、税率、汇率、备注和 `cdefine1`–`cdefine16` 不给时取来源；开票单位 `cUnitCode` 缺省为供应商；付款条件、开户银行和账号不给就不写。给空串：部门、业务员、备注和 `cdefine1`–`cdefine16` 留空，`cPTCode` 取默认采购类型，其余同不给；`cPBVBillType`、`dPBVDate` 给空串 400 |
| 行 | `quantity` 之外可带无税单价 `ioricost` 或含税单价 `ioritaxcost`（互斥）、税率 `itaxrate`、备注 `cbmemo`、`cdefine22`–`cdefine37`，不给时取来源行；备注和自定义项给空串即留空；没有自带税率的行按表头给的 `iPBVTaxRate` |
| 普通发票 | `02` 的税率必须为 0（非 0 时 400），`ioricost`、`ioritaxcost` 都按无税单价生效 |
| 其他条件 | 发票日期所在期间采购未结账；同一发票号加类型已存在 409「发票号已存在」；本位币汇率只能是 1；按除法折算的外币来源 409 `state_mismatch` |

- 部门、业务员、采购类型、付款条件、开票单位的编码由 U8 保存时核对，不正确时 409 `u8_rejected`（U8 原文，如「业务员录入不正确，请检查！」）。
- 采购类型来源上没有时取默认采购类型，也没有则不写，由 U8 判断；币种没有时取本位币。
- 参照入库单的行另复制批号和辅计量。备注、自定义项、批号和辅计量从来源复制，与 U8 客户端参照生单一致。
- 保存后核对累计开票数按本次数量回写：入库行 `rdrecords01.iSumBillQuantity`，有订单行时另核对订单行 `PO_Podetails.iInvQTY`。
- 核对不符回滚并返回 409 `u8_rejected`；U8 已自行提交时返回 504 `outcome_unknown`：单据已落库，需人工核对。
- 通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改未复核采购发票的单价、税率、数量和表体行。

```op
POST vouchers/update
type: purchase_invoice
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "id": 1000130,
 "lines": [{"op": "update", "line_id": 1000131, "ipbvquantity": 8, "ioricost": 20, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "code": "I0000001",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 单价 `ioricost` / `ioritaxcost` 互斥；普通发票（`02`）两者均生效，税率 `itaxrate` 须为 0。
- 增减数量不超过来源入库行的可开票剩余；删行后至少留一行。
- 新增行（`op: "add"`）可参照任一张同供应商、业务类型、币种、汇率、红蓝字的已审核入库单，直接参照订单或无来源的发票也可以：带 `source_line_id` 和正数 `ipbvquantity`，按本单表头汇率与税率计算。
- 已复核、已应付审核、已结算、已现付、期初、有应付明细、采购期间已结账，都返回 409 `state_mismatch`。
- 红蓝字行混合的发票返回 409。红字发票的数量仍填正数。
- 改数量或新增行后按整次修改的净增加量核对，不超过入库行剩余可开票数量（超限 409）；同一请求可以删掉一行再参照同一入库行新增；保存后核对入库行 `iSumBillQuantity` 与采购订单行 `PO_Podetails.iInvQTY`。没有入库行的红字行不核对。
- 运费发票的价税合计 `iorisum`、新增行的限制见[运费发票](#freight)；其他类型给 `iorisum` 返回 400。
- 采购发票表体无折扣列。

## 删除 {#delete}

删除一张采购发票。

```op
POST vouchers/delete
type: purchase_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "id": 1000130}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "deleted": true}
```

- 只删未复核、未应付审核、未结算、未现付、非期初、没有应付明细、采购期间未结账的发票，否则 409 `state_mismatch`。
- 红字发票同样可删。U8 退回入库行 `iSumBillQuantity` 和订单行 `iInvQTY`（直接参照订单的发票只有后者），接口在同一事务里核对，不符回滚 409 `u8_rejected`。

## 审核与弃审 {#verify}

采购复核与取消复核（`verify`、`unverify`），以及应付款管理的应付审核与弃审（`arap_verify`、`arap_unverify`）。

```op
POST vouchers/verify
type: purchase_invoice
action: verify, unverify, arap_verify, arap_unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "id": 1000130, "action": "arap_verify"}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "action": "arap_verify",
 "verified_by": "op001", "verified_at": "2026-01-18",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-18",
           "arap_verified": true, "arap_verifier": "op001", "arap_verified_at": "2026-01-18", "gl_voucher": false}}
```

| 动作 | 登录子系统 | 前置条件和拒绝 |
| --- | --- | --- |
| `verify` | `PU` | 只收普通采购的发票（`01` / `02` / `03`）；未复核；受审批流控制或已发布审批流 409 `workflow_enabled`；红字发票同样可复核 |
| `unverify` | `PU` | 已复核，且未在应付款管理审核（409「已在应付款管理审核，请先弃审」）、未结算、未现付、没有应付明细，否则 409 `state_mismatch` |
| `arap_verify` | `AP` | 类型只收 `01` / `02` / `03`（否则 400「只支持专用发票、普通发票和运费发票」，先于状态检查）；已复核（否则 409「发票未复核，请先复核」）、未应付审核、不受审批流控制（409 `workflow_enabled`）、未被网络锁定、表体没有关联线索；登录月份应付未结账（409「应付已结账」） |
| `arap_unverify` | `AP` | 已应付审核；明细没有凭证号（409「已生成凭证，请先删除凭证」）；没有核销或其他处理（409「已核销或有其他处理，请先取消」）；审核登记行所在期间未结账。审核人是否本人由 U8 判断 |

- U8 拒绝复核或 `CanSign` / `Sign` 返回 false 时 409 `u8_rejected`（U8 原文）；除上表的 400 和 `workflow_enabled` 外，应付审核的拒绝都是 409 `state_mismatch`。
- 应付审核写入应付审核人（登录操作员姓名）和日期，不生成凭证；取不到往来单位的往来控制科目时整笔回滚，409 `state_mismatch`「取不到往来单位 … 的往来控制科目，请先在 U8 应收应付的科目设置里设好」。
- 复核和应付审核提交后都会回读，回读失败 504 `outcome_unknown`（已提交，先核对，不要直接重投）。
- 应付审核响应的 `verified_by`、`verified_at` 是应付审核人和日期，`state` 带 `arap_verified`、`arap_verifier`、`arap_verified_at`、`gl_voucher`。
- 功能权限：应付审核 `AP050104`、弃审 `AP050105`；数据权限按表头供应商和部门。
- 只读账套上，参照生单、修改、复核 / 弃复、删除、应付审核 / 弃审按操作编号经 `open` 开放只读例外（旧写法不含修改），见[只读账套](../../guide/writes.md#read-only)。
- 成功判定见[审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 表 `PurBillVouch` / `PurBillVouchs`，登录子系统读取、复核 `PU`，应付审核 `AP`。读取直接查表。
- 复核：`VoucherCO_PU` 的 `ConfirmBill` / `CancelconfirmBill`，状态列 `cVerifier`、`cAuditDate`；红字发票 `Init` 的 `bPositive` 传 false。
- 应付审核：UFAPBO 的 `clsPub_AP`，先 `PUVouchCanSign`，再 `Sign_PurBill`（弃审 `CancelSign_PurBill`），都在接口的事务里。
- 登记行的往来科目 `cCode` 由接口在同一事务里调 U8 的 `clsPub_AP.CusVenToCtrlKMForSAPU`（往来单位、币种、采购类型、存货、`AP`）补上，与 U8 客户端审核的结果一致；制单按这一列取往来科目。
- 未结账判断列：`GL_mend.bflag_AP`（应付）、采购结账 `GL_mend.bflag_PU`。
- 生单经 `VoucherCO_PU` 保存。
- 应付审核写 `cPBVVerifier` 和审核日期，在 `Ap_Detail` 登记原始行。复核、应付审核提交前核对审核人（及登记行）已写入或清除。
- 回写列：入库行 `iSumBillQuantity` 与关联采购订单行 `PO_Podetails.iInvQTY`（红字按符号 −1 写负数量，入库行的负累计数朝 0 移动）；红字发票表头 `bNegative=1`，来源入库单 `bredvouch=1`。
- 复核的前置核对列：`IsWfControlled`、网络锁 `iNetLock`、表体 `cClue`。

</details>

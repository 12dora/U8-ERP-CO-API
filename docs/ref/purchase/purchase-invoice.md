---
title: 采购发票
summary: 供应商开具的发票，参照采购入库单生成；复核后可在应付款管理审核。
types: purchase_invoice
---

采购发票（`purchase_invoice`）只能参照[采购入库单](../stock/purchase-in.md)生成，没有 `vouchers/create`。蓝字入库单生成蓝字发票，红字入库单生成红字发票。发票再用于[采购结算](purchase-settle.md)。

修改用的行主键 `line_id` 是发票行 `ID`。发票有两级审核：采购复核（`verify`、`unverify`）和应付款管理的应付审核（`arap_verify`、`arap_unverify`），见[审核与弃审](#verify)。

读取返回的 `state`：

- `verified`、`verifier`、`verified_at`：采购复核。
- `arap_verified`、`arap_verifier`、`arap_verified_at`：应付审核。
- `gl_voucher`：应付明细是否已制单。

本页所有写入要求账套的会计期间为自然月，否则返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。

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
 "next": null, "watermark": "0000000000a1b2c3"}
```

- 附加列 `reviewer`、`reviewed_at`（采购复核，与 `verifier`、`verified_at` 相同）和 `ap_verifier`（应付款管理的审核人）。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 参照生单（来源：采购入库单） {#generate}

参照已审核的采购入库单行，生成一张未复核的采购发票。

```op
POST vouchers/generate
type: purchase_invoice
```

<!-- params -->

<!-- fields generate purchase_in -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "purchase_invoice", "id": 1000140,
 "head": {"cPBVCode": "I0000001", "cPBVBillType": "01", "dPBVDate": "2026-01-18"},
 "lines": [{"source_line_id": 1000141, "quantity": 10}]}
```

```json 响应
{"ok": true, "type": "purchase_invoice", "id": 1000130, "code": "I0000001", "source_type": "purchase_in", "source_id": 1000140,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | `source_type` 只能是 `purchase_in`；入库单须已审核、普通采购、行未结算 |
| `head` | 只收字符串：`cPBVCode`（发票号，必填，最长 30）、`cPBVBillType`（`01` 专用 / `02` 普通，缺省 `01`）、`dPBVDate`（缺省登录日期）、`cPBVMemo`（最长 255） |
| `lines` | 行数上限随桥 `maxLines`（缺省 500），收 `source_line_id`（入库行 `AutoID`）、`quantity`（正数），可选覆盖无税单价 `ioricost`、含税单价 `ioritaxcost`（两者互斥）与税率 `itaxrate`；普通发票（`02`）税率必须为 0（非 0 时 400），传 `ioricost` 或 `ioritaxcost` 均按无税 0 税率生效 |
| 剩余数量 | 入库行数量 − 已开票数量；红字入库行取两者绝对值之差；超过 409「超过可生单数量」 |
| 蓝字发票 | 来源入库单是蓝字，来源为采购订单、来料检验单或采购到货单，行有订单行和单价 |
| 红字发票 | 来源入库单是红字，来源为库存、采购订单、来料检验单或采购到货单；行数量为负、有单价，不要求订单行 |
| 其他条件 | 发票日期所在期间采购未结账；同一发票号加类型已存在 409「发票号已存在」；按除法折算的外币来源返回 409 `state_mismatch` |

- 红字发票：`quantity` 填正数，接口写负的数量和金额（单价为正），表头标红字。
- 采购类型取来源，来源上没有时取默认采购类型，也没有则不写，由 U8 判断；币种没有时取本位币。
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
- 新增行（`op: "add"`）可参照本单已有行引用的任一张已审核入库单：带 `source_line_id` 和正数 `ipbvquantity`，按本单表头汇率与税率计算。
- 已复核、已应付审核、已结算、已现付、期初、有应付明细、采购期间已结账，都返回 409 `state_mismatch`。
- 红蓝字行混合的发票返回 409。红字发票的数量仍填正数。
- 改数量或新增行后核对不超过入库行剩余可开票数量（超限 409）；保存后核对入库行 `iSumBillQuantity` 与采购订单行 `PO_Podetails.iInvQTY`。订单行直开、没有入库行的红字行不核对。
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
- 红字发票同样可删，U8 退回入库行的累计开票数，接口核对。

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
| `verify` | `PU` | 只收普通采购的专用、普通发票（`01` / `02`）；未复核；受审批流控制或已发布审批流 409 `workflow_enabled`；红字发票同样可复核 |
| `unverify` | `PU` | 已复核，且未在应付款管理审核（409「已在应付款管理审核，请先弃审」）、未结算、未现付、没有应付明细，否则 409 `state_mismatch` |
| `arap_verify` | `AP` | 类型只收 `01` / `02`（否则 400「只支持专用发票和普通发票」，先于状态检查）；已复核（否则 409「发票未复核，请先复核」）、未应付审核、不受审批流控制（409 `workflow_enabled`）、未被网络锁定、表体没有关联线索；登录月份应付未结账（409「应付已结账」） |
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

---
title: 收款单与付款单
summary: 收款单、付款单和两种退款单：读取、列表、新增、修改、删除、审核与弃审。
types: ar_receipt, ap_payment, ar_refund, ap_refund
---

四种单据都是 U8 应收（应付）款管理的收付款单。核销、制单见 [核销](writeoff.md)、[制单](voucher.md)。

| `type` | 单据 | U8 卡片 | 往来单位 |
| --- | --- | --- | --- |
| `ar_receipt` | 收款单 | `AR48` | 客户 |
| `ap_payment` | 付款单 | `AP49` | 供应商 |
| `ar_refund` | 客户退款（应收的付款单） | `AR49` | 客户 |
| `ap_refund` | 供应商退款（应付的收款单） | `AP48` | 供应商 |

`id` 是收付款单主键（`iID`）。

新增、修改、删除只处理手工录入的蓝字单据。字段名不分大小写，用 U8 列名；名单外的字段 400「不能设置字段 x」，同名重复 400「字段重复 x」。表头自定义项 `cdefine1`–`16`，表体 `cdefine22`–`37`。

收款单和付款单的类型不能互换：同一个 `id` 按别的类型读取是 404。应收应付单见 [应收单与应付单](bills.md)，票据登记生成的收付款单见 [票据](notes.md)。

## 录入规则 {#entry-rules}

收付款单和 [应收单与应付单](bills.md) 的新增、修改共用下表。

| 规则 | 说明 |
| --- | --- |
| 日期 | `dVouchDate` 缺省登录日期。单据日期所在月份应收（应付）已结账时 409 `state_mismatch`「应收已结账」/「应付已结账」 |
| 币种 | 缺省账套本位币。本位币汇率缺省 1 且必须是 1，原币金额必须等于本币，消息里写本位币名称，如「人民币单据的汇率必须是 1」。与本位币有关的检查在登录后做，登录前只查字段和金额格式 |
| 外币 | `iExchRate` 必填（400「外币必须给汇率」），每行必须给原币金额。本币不给时按 `round(原币 × 汇率, 2)` 算，给了须与之相差不超过 0.01 |
| 金额 | 大于 0、不超过 1000000000000、最多两位小数；只能建蓝字单据 |
| 档案 | 币种、结算方式、部门（末级）、业务员、项目大类和项目先查存在，不存在 400 |
| 计算 | 表头金额、未核销金额由接口计算（见 [U8 注意事项](../../u8-notes.md)）。部门、业务员、摘要在行上没给时取表头 |

## 读取 {#load}

读取一张收付款单的表头、表体和审核状态。

```op
POST vouchers/load
type: ar_receipt, ap_payment, ar_refund, ap_refund
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt", "id": 1001}
```

```json 响应
{"ok": true, "type": "ar_receipt", "id": 1001, "code": "0000000123",
 "head": {"cDwCode": "C900001", "cCode": "1002", "cSSCode": "1", "dVouchDate": "2026-09-24"},
 "lines": [{"cKm": "1122", "iAmt": "113.00", "iType": "0"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "gl_voucher": "",
           "settled": false, "amount": "113.00", "unsettled_amount": "113.00"}}
```

- 通用响应见 [单据通用规则](../../guide/vouchers.md#load)；`head`、`lines` 的值是字符串。
- `state` 另有 `gl_voucher`（凭证号，未制单为空串）、`settled`、`amount`、`unsettled_amount`。
- 无权看金额字段时，`state.settled` 与金额组一并为 null，并列入 `masked_fields`（见 [U8 权限](../../guide/permissions.md)）。

## 列表 {#list}

按主键列出收付款单表头，可筛选、增量、续读。

```op
POST vouchers/list
type: ar_receipt, ap_payment, ar_refund, ap_refund
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt",
 "filter": {"cus_code": "C900001", "verified": false}, "limit": 50}
```

```json 响应
{"ok": true, "type": "ar_receipt", "next": 1001, "watermark": "1001",
 "items": [{"id": 1001, "code": "0000000123", "doc_date": "2026-09-24", "cus_code": "C900001",
            "verified": false, "closed": null, "red": null, "ufts": "00000000000A1B2C"}]}
```

- 参数、增量与续读见 [单据通用规则](../../guide/vouchers.md#list)。
- 列表不含银行账号列。收付款单没有 `settled` 筛选（`vouchers/search` 同）。

## 新增 {#create}

新增一张未审核的收付款单。

```op
POST vouchers/create
type: ar_receipt, ap_payment, ar_refund, ap_refund
```

**收款单 `ar_receipt`**

<!-- fields create ar_receipt -->

**付款单 `ap_payment`**

<!-- fields create ap_payment -->

**客户退款 `ar_refund`**

<!-- fields create ar_refund -->

**供应商退款 `ap_refund`**

<!-- fields create ap_refund -->

字段约束（必填项以上表为准）：

| 字段 | 位置 | 约束 |
| --- | --- | --- |
| `cDwCode` | 表头 | 往来单位：收款单、客户退款是客户，付款单、供应商退款是供应商 |
| `cCode` | 表头 | 结算科目，存在且末级 |
| `cSSCode` | 表头 | 结算方式，必须存在 |
| `cKm` | 表体 | 本模块的受控科目（应收或应付） |
| `iAmt`、`iAmt_f` | 表体 | 本币、原币金额，规则见 [录入规则](#entry-rules) |
| `iType` | 表体 | 0 应收付款，1 预收付款 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt",
 "head": {"cDwCode": "C900001", "cCode": "1002", "cSSCode": "1", "dVouchDate": "2026-09-24", "cDigest": "货款"},
 "lines": [{"cKm": "1122", "iAmt": 113.00, "iType": 0}]}
```

```json 响应
{"ok": true, "type": "ar_receipt", "id": 1001, "code": "0000000123", "lines": 1}
```

- 录入规则见 [上表](#entry-rules)；通用请求形态、幂等和预演见 [新增](../../guide/vouchers.md#create)、[幂等键](../../guide/writes.md#idempotency)、[预演](../../guide/writes.md#dry-run)。
- 新单据保持未审核，用[审核](#verify)生效。响应可能不带 `state`。
- 表体行数上限随桥 `maxLines`（缺省 500）。

## 修改 {#update}

修改一张未审核的手工收付款单。

```op
POST vouchers/update
type: ar_receipt, ap_payment, ar_refund, ap_refund
```

可写字段与新增字段相同，含往来单位 `cDwCode`、币种 `cexch_name`、汇率 `iExchRate`，以及开户行、合同、订单、阶段编码等扩展字段。

- 改表头 `cDwCode` 时，接口同步更新未显式指定 `cCusVen` 的表体行。
- 换币种或汇率时，重算未显式给金额的保留行。

以收款单为例：

<!-- fields update ar_receipt -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt", "id": 1001,
 "head": {"cDigest": "9月货款"}, "lines": [{"op": "update", "line_id": 5001, "iAmt": 120.00}]}
```

```json 响应
{"ok": true, "type": "ar_receipt", "id": 1001, "code": "0000000123", "lines": 1,
 "state": {"verified": false, "verifier": "", "verified_at": "", "gl_voucher": "",
           "settled": false, "amount": "120.00", "unsettled_amount": "120.00"}}
```

- 拒绝条件同[删除](#delete)。行的增删改见 [行操作](../../guide/vouchers.md#lines)，金额可增可减；表头合计和未核销金额由接口重算。
- `cdigest`、`cmemo`、`cdefine*` 传空串 `""` 为清空；传 `null` 被拒绝（API 层 422，直接调桥 400）。金额、日期、编码传空值忽略。
- 改到别的月份时，接口同时改表头会计期间 `iPeriod`。
- 提交前核对仍没有往来明细、表头金额等于表体合计，以及往来单位（含全部表体行 `cCusVen`）、币种和汇率已按请求落库。

## 删除 {#delete}

删除一张未审核的手工收付款单。

```op
POST vouchers/delete
type: ar_receipt, ap_payment, ar_refund, ap_refund
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt", "id": 1001}
```

```json 响应
{"ok": true, "type": "ar_receipt", "id": 1001, "deleted": true}
```

- 要求未审核且没有任何往来明细。已生成凭证、非手工录入（含期初）、来自票据或网银、已核销的单据一律拒绝，409 `state_mismatch`。
- 票据登记生成的收付款单不能用本接口删除，用 [`notes/delete`](notes.md#delete)。

## 审核与弃审 {#verify}

审核或弃审收付款单，走应收应付模块的审核。

```op
POST vouchers/verify
type: ar_receipt, ap_payment, ar_refund, ap_refund
action: verify, unverify
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_receipt", "id": 1001, "action": "verify"}
```

```json 响应
{"ok": true, "type": "ar_receipt", "id": 1001, "action": "verify",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-09-24",
           "gl_voucher": "", "settled": false, "amount": "113.00", "unsettled_amount": "113.00"}}
```

- 通用规则见 [审核与弃审](../../guide/vouchers.md#verify)。成功要求在新连接上读到审核人等于登录操作员姓名。
- 弃审拒绝：已生成凭证、非手工录入（含期初）、来自票据或网银、已核销；除本单审核行以外还有往来明细；审核行所在期间已结账。都是 409 `state_mismatch`。
- 例外：[`notes/create`](notes.md#create) 登记生成的收款单可以弃审，条件见 [票据](notes.md#create)；这类收款单不能修改、删除。
- 应收模块的销售发票、应付模块的采购发票另有「应收审核 / 应付审核」，见 [销售发票](../sales/sale-invoice.md)、[采购发票](../purchase/purchase-invoice.md)。

## 退款单 {#refund}

`ar_refund`、`ap_refund` 的读取、列表、新增、修改、删除、审核、弃审同收款单、付款单，字段、行数、`iType`（0 应收付款、1 预收付款）也相同。

- 金额填正数；审核时 U8 在往来明细里记负数。
- 可作核销（[`arap/writeoff`](writeoff.md#writeoff) 与 [`arap/writeoff/auto`](writeoff.md#auto)）的收付款单侧核销红字发票或红字应收应付单；不能用于票据、转账、并账和坏账，请在 U8 客户端处理。
- 可以制单（往来红字、结算正数同在一方），见 [制单](voucher.md#voucher)；取消制单见 [取消制单](voucher.md#voucher-delete)。
- 功能权限同孪生类型：供应商退款同付款单，客户退款同收款单。写入策略的金额上限对退款单生效。
- 条码前缀：供应商退款 `||ap48|`，客户退款 `||ar49|`。

<details markdown="1"><summary>U8 实现</summary>

- UFAPBO 保存时不写修改人，接口补写修改人、修改日期和修改时间（行集里有这些列时）。审核、弃审的响应可能不带 `acc`。
- 表：`Ap_CloseBill`（表头，`cFlag`、`cVouchType`：收款单 `AR`/`48`，付款单 `AP`/`49`，客户退款 `AR`/`49`，供应商退款 `AP`/`48`）、`Ap_CloseBills`（表体）。
- 新增、修改、删除、审核、弃审走 UFAPBO 的 `clsCloseBill`：修改以 `SaveVouch(…, IsAdd=false)` 保存，在桥的事务里；审核走 `Sign`、弃审走 `CancelSign`。
- 审核成功的判定：U8 返回成功，桥在本连接提交后 `@@TRANCOUNT` 为 0，并在新连接上读到审核人等于登录操作员姓名。
- 退款单：U8 审核时把退款登记成负数往来明细（`iFlag` 0 往来行、6 结算行、3 票据登记行）。
- 票据登记生成的收款单标记 `cSrcFlag='C'`、`cCoVouchType='50'`。弃审条件：票据号与来源号一致、来源票据的 `iCloseID` 指向本单（分包票据的收款单票据号是「票据号-起-止」，起止须与票据的子票区间一致）、票据不是期初、没有处理记录（`AP_Note_Sub`）、余额等于票面、没换票；不满足 409 `state_mismatch`，如「票据 X 已有处理记录（结算、贴现、背书等），不能弃审其收款单」。已生成凭证、已核销、期间已结账等其他弃审条件同样适用。
- 表头会计期间 `iPeriod` 随单据日期所在月份。

</details>

---
title: 应收单与应付单
summary: 应收单、应付单：读取、列表、新增、修改、删除、审核与弃审。
types: ar_bill, ap_bill
---

`ar_bill`（应收单，U8 类型 `R0`）和 `ap_bill`（应付单，`P0`），`id` 是单据主键（`Auto_ID`）。新增、修改、删除只处理手工录入的蓝字单据。

字段名不分大小写，用 U8 列名；名单外的字段 400「不能设置字段 x」，同名重复 400「字段重复 x」。表头自定义项 `cdefine1`–`16`，表体 `cdefine22`–`37`。

日期、币种、金额、档案检查等录入规则同收付款单，见 [录入规则](receipts.md#entry-rules)。期初应收应付单不走本页路由，见 [应收应付期初](openings.md)。

## 读取 {#load}

读取一张应收单或应付单的表头、表体和审核状态。

```op
POST vouchers/load
type: ar_bill, ap_bill
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill", "id": 2001}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 2001, "code": "0000000045",
 "head": {"cDwCode": "C900001", "cCode": "1122", "dVouchDate": "2026-09-24"},
 "lines": [{"cCode": "6001", "iAmount": "100.00", "iTaxRate": "13"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "gl_voucher": "",
           "settled": false, "amount": "113.00", "unsettled_amount": "113.00"}}
```

- 通用响应见 [单据通用规则](../../guide/vouchers.md#load)。
- 应收应付单没有字段权限对象，金额不会被遮蔽。

## 列表 {#list}

按主键列出应收单或应付单表头，可筛选、增量、续读。

```op
POST vouchers/list
type: ar_bill, ap_bill
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill", "filter": {"verified": true}, "limit": 50}
```

```json 响应
{"ok": true, "type": "ar_bill", "next": 2001, "watermark": "2001",
 "items": [{"id": 2001, "code": "0000000045", "doc_date": "2026-09-24", "verified": true,
            "open_amount": "113.00", "settled": false}]}
```

- 参数与续读见 [单据通用规则](../../guide/vouchers.md#list)。
- 附加列 `open_amount`（未核销金额）和 `settled`。只受记录权限约束，按 `settled` 筛选不会 403。`vouchers/search` 的 `settled: true` 只要已核销，`false` 为未核销金额不为 0。

## 新增 {#create}

新增一张未审核的应收单或应付单。

```op
POST vouchers/create
type: ar_bill, ap_bill
```

**应收单 `ar_bill`**

<!-- fields create ar_bill -->

**应付单 `ap_bill`**

<!-- fields create ap_bill -->

字段约束（必填项以上表为准）：

| 字段 | 位置 | 约束 |
| --- | --- | --- |
| `cDwCode` | 表头 | 往来单位：应收单是客户，应付单是供应商 |
| `cCode` | 表头 | 本模块的受控科目（应收或应付） |
| `cCode` | 表体 | 对方科目，不能是应收、应付受控科目 |
| `iAmount`、`iAmount_f` | 表体 | 本币、原币金额。也收 `iAmt` / `iAmt_f`，同义的两个只能填一个 |
| `iTaxRate` | 表体 | 0 到 100 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill",
 "head": {"cDwCode": "C900001", "cCode": "1122", "dVouchDate": "2026-09-24"},
 "lines": [{"cCode": "6001", "iAmount": 113.00, "iTaxRate": 13}]}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 2001, "code": "0000000045", "lines": 1}
```

- 录入规则见 [收付款单](receipts.md#entry-rules)；请求形态、幂等和预演见 [新增](../../guide/vouchers.md#create)。
- 不含税金额和税额由接口按行含税金额和 `iTaxRate` 计算。新单据保持未审核。
- 外币单据的行币种、表头合计见下节。

### 外币单据 {#foreign}

| 项 | 规则 |
| --- | --- |
| 行币种 | 省略行上 `cexch_name`、`iExchRate` 时，按行科目（单据日期所在年度的科目表）定，与 U8 客户端录入一致：科目核算币种等于表头币种的行用表头币种、汇率和原币金额，其余科目记本位币、汇率 1、`iAmount_f` = `iAmount`。`bexchange` 不参与判断 |
| 行上的币种字段 | 表体行可显式传 `cexch_name`、`iExchRate`（按行自己的币种与汇率计算原币与本币，如本位币表头挂外币科目行，或外币表头下使用不同行汇率）；省略时按表头币种送原币 `iAmount_f` |
| 科目币种不符 | 行科目核算的外币既不是表头币种也不是本位币：400「科目 x 按…核算，与单据币种…不一致」（`field` 为 `lines.N.ccode`） |
| 表头合计 | 表头本币必须等于各行本币之和，也等于 `round(表头原币 × 汇率, 2)`；表头原币是各行原币之和。两者不等时，接口把差额并到一行记本位币、本币未由调用方给出的行（优先本次送了原币的行） |
| 调不平 | 没有可调的行、差额超过 0.01 × 行数、或调整后该行不大于 0：400「表头本币 … 与原币合计 … × 汇率 … = … 不一致，请调整某一记本位币行的本币金额」（`field` 为 `lines`），不调用 U8。全是外币科目行的多行单据尾差一分时同样 400 |

## 修改 {#update}

修改一张未审核的手工应收单或应付单。

```op
POST vouchers/update
type: ar_bill, ap_bill
```

可写字段与新增字段相同（含表头 `cDwCode`、`cexch_name`、`iExchRate` 与表体行 `cexch_name`、`iExchRate`；改表头 `cDwCode` 时接口同步全部未删除表体行的 `cDwCode` 并在提交前回读核对，改表头币种或汇率时重算保留行）。以应收单为例：

<!-- fields update ar_bill -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill", "id": 2001,
 "head": {"cDigest": "9月销货"}, "lines": [{"op": "update", "line_id": 6001, "iAmount": 226.00}]}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 2001, "code": "0000000045", "lines": 1,
 "state": {"verified": false, "verifier": "", "verified_at": "", "gl_voucher": "",
           "settled": false, "amount": "226.00", "unsettled_amount": "226.00"}}
```

- 拒绝条件同[删除](#delete)。行的增删改见 [行操作](../../guide/vouchers.md#lines)，金额可增可减；表头合计和未核销金额由接口重算，税额拆分同新增。
- 只改备注、部门等时不动行的税额拆分；送了金额或 `iTaxRate` 的行才重算。
- `cdigest`、`cmemo`、`cdefine*` 传空串 `""` 为清空；传 `null` 被拒绝（API 层 422，直接调桥 400）。
- 外币单据：表头原币只按删除、新增、改金额、改币种的行增减（记本位币的已有行按 `round(本币 / 汇率, 2)` 折回原币）；只改表头或备注、部门等时表头合计不动。本币尾差并入不动的行时，该行按新金额重拆税额。
- 提交前核对仍没有往来明细、表头金额等于表体合计。

## 删除 {#delete}

删除一张未审核的手工应收单或应付单。

```op
POST vouchers/delete
type: ar_bill, ap_bill
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill", "id": 2001}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 2001, "deleted": true}
```

- 要求未审核且没有任何往来明细。已生成凭证、非手工录入（含期初）、来自票据或网银、已核销的单据一律拒绝，409 `state_mismatch`。

## 审核与弃审 {#verify}

审核或弃审应收单、应付单，走应收应付模块的审核。

```op
POST vouchers/verify
type: ar_bill, ap_bill
action: verify, unverify
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_bill", "id": 2001, "action": "verify"}
```

```json 响应
{"ok": true, "type": "ar_bill", "id": 2001, "action": "verify",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-09-24",
           "gl_voucher": "", "settled": false, "amount": "113.00", "unsettled_amount": "113.00"}}
```

- 通用规则见 [审核与弃审](../../guide/vouchers.md#verify)。成功要求在新连接上读到审核人等于登录操作员姓名。
- 弃审拒绝：已生成凭证、非手工录入（含期初）、来自票据或网银、已核销；除本单审核行以外还有往来明细；审核行所在期间已结账。都是 409 `state_mismatch`。
- 票据退回生成的应收单（应付单）不能审核或弃审，409「单据由票据退回等处理生成，不能审核或弃审」；只能取消退回，见 [票据处理](notes.md#process)。

<details markdown="1"><summary>U8 实现</summary>

- UFAPBO 保存时不写修改人，接口补写修改人、修改日期和修改时间（行集里有这些列时）。审核、弃审的响应可能不带 `acc`。
- 表：`Ap_Vouch`（表头，`bStartFlag=1` 为期初单据）、`Ap_Vouchs`（表体）。
- 新增、修改、删除、审核、弃审走 UFAPBO：修改以 `SaveVouch(…, IsAdd=false)` 保存，在桥的事务里；审核走 `Sign`、弃审走 `CancelSign`。
- 附件登记在通用附件表 `VoucherAccessories`，`VoucherID` 取应收应付单的 `cLink`。
- 票据退回生成的应收单（`R0`）、应付单（`P0`）经 U8 应收单、应付单组件保存，保存后补写处理标记、余额 0、审核人和审核日期。
- 外币单据的表头金额：U8 保存时同时检查「表头本币 = 各行本币之和」和「表头本币 = `round(表头原币 × 汇率, 2)`」，所以接口在调用 U8 前先调平。

</details>

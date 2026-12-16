---
title: 销售报价单
summary: 向客户报出的价格和数量，审核后可参照生成销售订单。
types: sale_quote
---

销售报价单（`sale_quote`）记录向客户的报价，审核后可由[销售订单](sale-order.md#generate-quote)参照生成，订单行回写报价单行的累计订货数量。

行主键 `line_id` 是 `SA_QuoDetails.AutoID`，主键是 `SA_QuoMain.ID`。读取按操作员的数据权限（客户、部门、业务员、销售类型、存货）过滤。支持整单关闭、打开（`vouchers/close`，`OrderClose` vt 21，表体无关闭列故不支持 `line_ids`，未审核报价单也可关闭）。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取销售报价单的表头、表体和审核状态。

```op
POST vouchers/load
type: sale_quote
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote", "id": 1000003}
```

```json 响应
{"ok": true, "type": "sale_quote", "id": 1000003, "code": "0000000006",
 "head": {"ccuscode": "C900001", "cstcode": "01", "ddate": "2026-01-15", "cexch_name": "人民币"},
 "lines": [{"autoid": "1000003", "cinvcode": "I0001", "iquantity": "10", "itaxunitprice": "113", "isum": "1130",
            "fdhquantity": "0"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 行上的 `fdhquantity` 是累计订货数量（已参照生成销售订单的数量）。
- 功能权限：查询 `SA03000101`，列表 `SA03000201`。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出销售报价单表头。

```op
POST vouchers/list
type: sale_quote
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote",
 "filter": {"cus_code": "C900001", "verified": true}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_quote",
 "items": [{"id": 1000003, "code": "0000000006", "doc_date": "2026-01-15", "cus_code": "C900001",
            "verified": true, "closed": false, "line_count": "2", "quantity": "7", "amount": "485.9",
            "ordered_quantity": "0"}],
 "next": null, "watermark": "1234567"}
```

- 附加列 `sale_type`、`bus_type`、`wf`、`verify_state`、`currency`、`memo`、`line_count`、`quantity`、`amount`、`ordered_quantity`（各行累计订货数量之和）、`created_at`、`modified_at`。增量按表头 `ufts`。
- 过滤、增量和续读见[列表](../../guide/vouchers.md#list)；按编号、日期、存货、表头自定义项查找用[查询](../../guide/vouchers.md#search)。

## 新增 {#create}

新增一张未审核的销售报价单。

```op
POST vouchers/create
type: sale_quote
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 113, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "sale_quote", "id": 1000003, "code": "0000000006",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 行数上限随桥 `maxLines`（缺省 500）。金额、税额由接口逐行调用 U8 的 `BodyCheck`，按数量和单价重算，见[金额与计量](../../guide/vouchers.md#amounts)；行上「报价含税」取账套选项「销售报价是否含税」。
- 行税率 `itaxrate` 不传时按 0 计算，U8 不从存货档案带出。
- 缺省：业务类型 `cbustype` 为「普通销售」，单据日期为登录日期；不带币种或填本位币时写本位币、汇率 1，外币必须给大于 0 的汇率；多计量单位存货按存货档案补计量单位组、单位、换算率。
- 单号按 U8 的编号规则生成，以响应的 `code` 为准；制单人是登录操作员姓名。
- 功能权限：录入 `SA03000102`。

## 修改 {#update}

修改未审核销售报价单的表头和表体，行可新增、修改、删除。

```op
POST vouchers/update
type: sale_quote
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote", "id": 1000003,
 "head": {"cmemo": "示例备注"},
 "lines": [{"op": "update", "line_id": 1000003, "iquantity": 12},
           {"op": "add", "cinvcode": "I0002", "iquantity": 3, "itaxunitprice": 11.3, "itaxrate": 13}]}
```

```json 响应
{"ok": true, "type": "sale_quote", "id": 1000003, "code": "0000000006",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 只改未审核、未关闭、没有销售订单参照的报价单：已审核 409 `state_mismatch`「单据已审核」，有订单参照 409「销售报价单已有销售订单参照，请先删除销售订单」，在审批中 409 `workflow_enabled`。U8 销售报价单卡片（`SA_16voucher`）没有「变更」按钮、`SA_QuoMain` 没有 `cChanger` / `cChangeMemo` 列，因此不接入 `vouchers/change`（400）；已审核报价单须先弃审再修改。
- 字段名单同新增；`add` 行必填 `cinvcode`、`iquantity`（大于 0）。改了数量、件数、换算率、单价或税率的行由接口调用 U8 重算金额；只给 `inum` 时按件数重算数量。不能删光明细（400）。
- 已有行不能换存货、计量单位或单位组（`cinvcode`、`cunitid`、`cgroupcode`、`igrouptype`、`ccomunitcode` 与原行不同时 400），请删除该行后新增。
- 表头改了币种 `cexch_name` 或汇率 `iexchrate`：各行按原数量和单价由接口调用 U8 重算本币金额。
- 行操作规则见[行操作](../../guide/vouchers.md#lines)；功能权限同录入 `SA03000102`。

## 删除 {#delete}

删除一张未审核的销售报价单。

```op
POST vouchers/delete
type: sale_quote
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote", "id": 1000003}
```

```json 响应
{"ok": true, "type": "sale_quote", "id": 1000003, "deleted": true}
```

- 条件同修改：未审核、未关闭、不在审批中、没有销售订单参照。功能权限 `SA03000108`。

## 审核与弃审 {#verify}

审核或弃审销售报价单。

```op
POST vouchers/verify
type: sale_quote
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote", "id": 1000003, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_quote", "acc": "801", "id": 1000003, "action": "verify",
 "verified_by": "op001", "verified_at": "2026-01-15 10:20:30"}
```

- 受审批流控制的报价单 409 `workflow_enabled`「销售报价单受审批流控制，请到 U8 客户端处理」。
- 弃审要求未关闭、没有销售订单参照（409「销售报价单已有销售订单参照，请先删除销售订单」）。
- 功能权限：审核 `SA03000103`，弃审 `SA03000111`。审核后可用[销售订单参照生单](sale-order.md#generate-quote)。
- 新增、修改、删除、审核在同一事务里完成，U8 拒绝时回滚并 409 `u8_rejected`；预演见[预演](../../guide/writes.md#dry-run)。

## 关闭与打开 {#close}

整单关闭或打开销售报价单。表体无关闭列，不支持按行关闭（带 `line_ids` 返回 400）。

```op
POST vouchers/close
type: sale_quote
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_quote", "id": 1000123, "action": "close"}
```

```json 响应
{"ok": true, "type": "sale_quote", "id": 1000123, "action": "close",
 "closed": true, "closed_by": "演示", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 未审核报价单也可关闭（组件实测 U8 `OrderClose` vt 21 允许）；未审核单据审批在途时 409 `workflow_enabled`；打开要求表头已关闭。
- 功能权限：`SA03000104`（关闭）、`SA03000112`（打开）。响应 `lines` 随表头 `closed` 返回。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

**组件**

销售 CO `VoucherCO_Sa.ClsVoucherCO_SA`，`Init` 的单据类型取类型库枚举 `VoucherTypeSA.SAQuo`（21），卡片 16。新增：`GetDefaultVoucherDom` 取模板，`getDefaltVTID` 取显示模板，逐行 `BodyCheck` 重算价税，`GetVoucherNO` 取号写入 `cCode`（不给号时 `Save` 报「未设置对象变量」，接口 409「没有生成报价单号」），`Save(头, 体, 0, "")`；新单主键只认 `Save` 给出的值。修改：`GetVoucherData` 读入，`Save` 状态 1。删除：每行 `editprop=D` 后 `Delete`。审核、弃审：`VerifyVouch(表头, 布尔)`。这几项都遵从 `bManualTrans`，在请求连接的事务里。

**读取与列表**

读取走 `GetVoucherData`，表头状态另查 `SA_QuoMain`（`cVerifier`、`dverifydate`、`dverifysystime`、`cCloser`、`iswfcontrolled`、`iverifystate`）。列表、查询、单据追溯、事件按 `SA_QuoMain.ufts`。

**下游核对**

订单参照：`SO_SODetails.iQuoID` 指报价单行 `AutoID`，`cQuoCode` 是报价单号；报价单行 `fdhquantity` 由 U8 在订单保存、删除时回写。修改、删除、弃审前查这两处，有则 409。

**字段权限**

字段权限对象：`VCH_16`（销售报价单）、`16`（销售报价单列表）、`quotepriceref`（参照报价单）。

</details>

---
title: 退货申请单
summary: 客户提出退货的申请，审核后可参照生成退货单。
types: sale_return_apply
---

退货申请单（`sale_return_apply`，销售管理卡片 SA31）登记客户的退货申请，经审核后由[退货单](sale-return.md)参照生成。表体数量、金额为负数。

新增只能参照已审核的蓝字发货单行，不支持无来源新增。行主键 `line_id` 是 `SA_ReturnsApplyDetail.AutoID`，主键是 `SA_ReturnsApplyMain.ID`。支持整单与按行[关闭、打开](#close)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取退货申请单的表头、表体和审核状态。

```op
POST vouchers/load
type: sale_return_apply
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply", "id": 1000341}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "code": "0000000341",
 "head": {"ccuscode": "C900001", "ddate": "2026-01-17"},
 "lines": [{"autoid": "1000677", "cinvcode": "I0001", "cwhcode": "W01", "iquantity": "-2"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- `state.verified` 看审核人，`state.closed` 看关闭人。
- 数据权限按客户、部门、业务员、销售类型、存货（仓库可空）；功能权限：查询 `SA03250104`，列表 `SA03250201`。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出退货申请单表头。

```op
POST vouchers/list
type: sale_return_apply
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply",
 "filter": {"cus_code": "C900001"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_return_apply",
 "items": [{"id": 1000341, "code": "0000000341", "doc_date": "2026-01-17", "cus_code": "C900001",
            "verified": false, "closed": false, "quantity": -2, "amount": -226, "line_count": 1}],
 "next": null, "watermark": "1234567"}
```

- 附加列 `sale_type`、`bus_type`、`wf`、`verify_state`、`currency`、`memo`、`line_count`、`quantity`、`amount`（负数）。增量按表头 `ufts`。
- 过滤、增量和续读见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

参照已审核的蓝字发货单行新增一张未审核的退货申请单。

```op
POST vouchers/create
type: sale_return_apply
```

<!-- params -->

| 位置 | 字段 | 规则 |
| --- | --- | --- |
| 表头 | `ddate`、`cmemo`、`cdepcode`、`cpersoncode`、`cdefine1`–`cdefine16` | 可选 |
| 行 | `source_line_id` | 必填，发货行 `iDLsID` |
| 行 | `quantity` | 必填，填正数，接口写负数 |
| 行 | `cwhcode` | 行上没有仓库时必填 |
| 行 | `cmemo`、`creasoncode`（退货原因码，须存在）、`cdefine22`–`cdefine37` | 可选 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply",
 "head": {"ddate": "2026-01-17"},
 "lines": [{"source_line_id": 1000654, "quantity": 2, "cwhcode": "W01", "creasoncode": "01"}]}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "code": "0000000341",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 发货单须已审核、未关闭、非期初，且是蓝字。行数上限随桥 `maxLines`（缺省 500），各行同一客户、同一币种。
- 可申请数量 = 发货行数量 − 已退数量 − 其他申请行尚未退完的部分（已关闭的申请行同样占用，同 U8），超过 409 `state_mismatch`「超过可退货数量」。

## 修改 {#update}

修改未审核退货申请单：改、加、删行。

```op
POST vouchers/update
type: sale_return_apply
```

<!-- params -->

| 位置 | 可改字段 |
| --- | --- |
| 表头 | `ddate`、`cmemo`、`cdefine1`–`cdefine16` |
| 行（`op: update`） | `iquantity`（正数）、`cmemo`、`creasoncode`、`cdefine22`–`cdefine37` |
| 行（`op: add`） | `source_line_id`（发货行 `iDLsID`）、`iquantity`（正数）必填；`cwhcode`、`cmemo`、`creasoncode`、`cdefine22`–`cdefine37` 同[新增](#create) |
| 行（`op: delete`） | 只带 `line_id` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply", "id": 1000341,
 "lines": [{"op": "update", "line_id": 1000677, "iquantity": 1},
           {"op": "add", "source_line_id": 1000655, "iquantity": 1, "cwhcode": "W01"}]}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "code": "0000000341",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 修改、删除要求：未审核、未关闭、不受审批流控制（409 `workflow_enabled`「退货申请单受审批流控制，请到 U8 客户端处理」）、没有下游退货单（409「退货申请单已有退货单，请先删除退货单」）。
- 加的行与新增同一套来源条件（蓝字、非期初、已审核、未关闭），客户、币种须与本单相同。
- 可申请数量按同一发货行合计本次改、加的行，删除和修改数量的行原占用先释放；超过 409「超过可退货数量」。
- 至少保留一行。行操作规则见[行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的退货申请单。

```op
POST vouchers/delete
type: sale_return_apply
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply", "id": 1000341}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "deleted": true}
```

- 条件同修改：未审核、未关闭、不受审批流控制、没有下游退货单。功能权限 `SA03250110`。

## 审核与弃审 {#verify}

审核或弃审退货申请单。

```op
POST vouchers/verify
type: sale_return_apply
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply", "id": 1000341, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-17"}
```

- 弃审要求未关闭、没有下游退货单。功能权限：审核 `SA03250102`，弃审 `SA03250103`。
- 审核后可用[参照生单](sale-return.md#generate)生成退货单：申请行 `AutoID` 是 `source_line_id`。

## 关闭与打开 {#close}

关闭或打开退货申请单，整单或按行（`line_ids` 为 `SA_ReturnsApplyDetail.AutoID`）。

```op
POST vouchers/close
type: sale_return_apply
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_return_apply", "id": 1000341,
 "action": "close", "line_ids": [1000677]}
```

```json 响应
{"ok": true, "type": "sale_return_apply", "id": 1000341, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000677, "closed": true}]}
```

- 关闭要求已审核（按审核人判断，409「单据未审核」）；整单打开要求表头已关闭。表头没有关闭日期，`closed_at` 为空。
- 关闭的申请单、申请行不能参照生成退货单。已关闭行尚未退完的数量仍占发货行的可申请数量。
- 只关闭部分行的申请单可弃审，弃审后已关闭的行可改、可删（U8 接受）；全部行关闭时表头一并关闭。
- 功能权限：`SA03250105`（关闭）、`SA03250106`（打开）。
- 在接口事务内执行：任一行失败整体回滚，预演是 `rollback` 模式，可组合写入。

## 写入方式 {#write-model}

新增、修改、删除、审核这几项写入的共同点（[关闭、打开](#close)在接口事务内）：

- 功能权限在每次写入时检查：录入 `SA03250101`，审核 `SA03250102`，弃审 `SA03250103`，删除 `SA03250110`。
- 检查全部在调用 U8 之前完成，不跨调用持锁。
- 保存、删除、审核由 U8 的 .NET 服务自行提交，接口无法包进事务：调用异常或之后回读不符一律 504 `outcome_unknown`（消息写明已保存或已删除），先[读取](#load)核对；U8 返回拒绝文本时 409 `u8_rejected`（U8 已回滚）。
- 预演是 `validate` 模式，停在调用 U8 之前，不占单号。

<details markdown="1"><summary>U8 实现</summary>

**读取**

读取直接查表 `SA_ReturnsApplyMain`、`SA_ReturnsApplyDetail`，不调用业务组件。

**写入方式**

销售 CO 的单据类型 34，表 `SA_ReturnsApplyMain`、`SA_ReturnsApplyDetail`。读取（SQL）、列表、查询、单据追溯、事件按表头 `ufts`。

关闭、打开调 `OrderClose(头, 关闭[, AutoID])`，在接口事务内（`Save`、`Delete`、`VerifyVouch` 由 U8 自行提交，`OrderClose` 不会）。

</details>

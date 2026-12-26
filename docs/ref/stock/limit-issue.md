---
title: 限额领料单
summary: 按产品和产量列出每种材料的计划出库数量，在限额内分几轮领料。
types: limit_issue
---

限额领料单（`limit_issue`）先列出生产一批产品要用的材料和每种材料的计划出库数量（限额），之后分几次领料。U8 记录每行累计已出库数量，超过限额（及账套、存货允许的超额）时拒绝。登录子系统为库存（`ST`）。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 使用过程 {#flow}

| 步骤 | 调用 | 结果 |
| --- | --- | --- |
| 1 定限额 | [`vouchers/create`](#create) | 每行一种材料、一个仓库和计划出库数量；不占库存 |
| 2 领一轮料 | [`vouchers/generate`](material-out.md#generate-limit)（`source_type: limit_issue`） | 按本次数量生成未审核的材料出库单，累计已出库数量增加 |
| 3 出库 | 材料出库单的[审核](material-out.md#verify) | 现存量减少 |
| 4 结束本轮 | 限额领料单的[审核](#verify) | 清空本次数量，可以领下一轮。上一轮的材料出库单都已审核时，下一次生成自动结束上一轮 |
| 5 关闭 | [`vouchers/close`](#close) | 不再领料 |

重复第 2 到 4 步。表体每行的三个数量：

| 列 | 含义 |
| --- | --- |
| `iplanquantity` | 计划出库数量（限额） |
| `iactiquantity` | 本次出库数量，结束本轮时清空 |
| `isumactiquantity` | 累计已出库数量，各轮相加，退料减少 |

- 限额按累计已出库数量判断，见[参照生单](material-out.md#generate-limit)。
- 本轮已分单（生成了材料出库单）而未结束时，[读取](#load)响应的 `state.round_open` 为 true，行上的 `ccode` 是本轮的出库单号。

## 撤回与退料 {#withdraw}

| 要撤回的内容 | 条件 | 做法 |
| --- | --- | --- |
| 刚生成的一轮 | 本单只有这一张材料出库单，本轮未结束，出库单未审核（已审核的先弃审），本单未关闭 | [删除该材料出库单](material-out.md#delete)，累计已出库数量退回 |
| 整张限额领料单 | 生成的材料出库单都未审核，本单未关闭 | [删除限额领料单](#delete)，材料出库单一起删除 |
| 其他已领的数量（本单另有材料出库单，或本轮已结束） | 本轮的材料出库单都已审核 | 用负数数量[再生成一轮](material-out.md#generate-limit)退料，生成红字材料出库单，累计已出库数量减少 |
| 关闭 | 无 | [打开](#close) |
| 审核（结束本轮） | U8 没有弃审 | 不能撤回 |

## 读取 {#load}

按主键读取一张限额领料单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: limit_issue
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "id": 1000123}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "code": "0000000123",
 "head": {"cpspcode": "I0009", "quantity": "10"},
 "lines": [{"autoid": "1000456", "cinvcode": "I0001", "cwhcode": "W01", "iplanquantity": "20", "iactiquantity": "5",
            "isumactiquantity": "5", "ccode": "0000000125"}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "closed": false, "round_open": true}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。表体行主键是 `autoid`，修改和生单时作 `line_id`、`source_line_id`。
- 表头没有审核人，`state.verified` 恒为 false；另有 `closed`（已关闭）、`round_open`（本轮已分单、未结束）。

## 列表 {#list}

按条件分页列出限额领料单。

```op
POST vouchers/list
type: limit_issue
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "filter": {"closed": false, "inventory": "I0001"}, "limit": 50}
```

```json 响应
{"ok": true, "type": "limit_issue",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "maker": "示例制单人", "verified": false,
            "closed": false, "product": "I0009", "product_quantity": "10", "rd_code": "202", "memo": "", "mo_code": null}],
 "next": null, "watermark": "10597060"}
```

- `doc_date` 是计划下达时间 `plandate`；`verified` 恒为 false。
- 附加列：`product`、`product_quantity`、`rd_code`、`memo`、`mo_code`、`modified_at`。
- 仓库、部门在表体，不能按 `wh_code`、`dep_code` 筛选；`inventory` 按材料。增量只按表头 `ufts`。见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张限额领料单，即材料的领用计划。

```op
POST vouchers/create
type: limit_issue
```

<!-- fields create limit_issue -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue",
 "head": {"cpspcode": "I0009", "quantity": 10, "crdcode": "202"},
 "lines": [{"cinvcode": "I0001", "cwhcode": "W01", "iplanquantity": 20}]}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 必填：产品 `cpspcode`、产量 `quantity`（大于 0）；每行材料 `cinvcode`、仓库 `cwhcode`。
- 日期 `plandate`（`yyyy-MM-dd`）缺省登录日期，可以在已结账的期间。单号按 U8 单据编号规则自动给出。
- 计划出库数量 `iplanquantity` 可以不给或为 0，之后[修改](#update)。
- 材料须是存货档案里的「生产耗用」存货，否则 U8 拒绝（409 `u8_rejected`）。
- 批号 `cbatch` 可以在领料时再给；领料时批号有变化的行，主键 `autoid` 会改变（见[参照生单](material-out.md#generate-limit)）。有辅计量时给库存单位码 `cassunit` 和件数 `iplannum`；给了件数按给的保存，不给按换算率计算。
- 表体另收自由项 `cfree1`–`cfree10`、自定义项 `cdefine22`–`cdefine37`；表头另收 `cdefine1`–`cdefine16`。
- 项目给 `citem_class` 和 `ccodeobject`（项目编码），两个一起给或一起清空，须是未关闭的项目，名称按档案补，生成时带到材料出库单的行上；关联生产订单给表头 `cmpid`、`iproorderid` 和行 `impoids`（子件 `AllocateId`），生成材料出库单时子件已领数量随之变化。
- 接口不按物料清单展开明细，每种材料都要在请求里给出。

## 修改 {#update}

修改一张未关闭的限额领料单。

```op
POST vouchers/update
type: limit_issue
```

<!-- fields update limit_issue -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iplanquantity": 30}]}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 状态 | 可改内容 |
| --- | --- |
| 从未分单 | 表头；行可增、删、改，可原位换材料 |
| 分过单（含已结束的轮次） | 只能改已有行的 `iplanquantity`、`iplannum`，否则 409 `state_mismatch`。计划改到已领数量以下时，由 U8 按库存选项「允许超限额领料」和存货的出库超额上限判断 |

- 计划出库数量不能小于累计已出库数量，U8 拒绝，409 `u8_rejected`。
- 已关闭 409 `state_mismatch`「单据已关闭」。
- 预演是 `rollback` 模式。行操作见[行操作](../../guide/vouchers.md#lines)。

## 审核（结束本轮） {#verify}

结束本轮领料。限额领料单的审核不是整张单据的审核状态，每一轮做一次。

```op
POST vouchers/verify
type: limit_issue
action: verify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "acc": "801", "action": "verify", "state": {"round_open": false}}
```

- 清空各行的本次出库数量、签收数量、出库单号和分单号；累计已出库数量不变。在 U8 客户端已「领料」、未「分单」的数量也一并清空。
- 本轮的材料出库单有未审核的：409 `state_mismatch`，操作员能读取该材料出库单时消息带单号。
- 不能撤回：`action` 送 `unverify` 返回 400「限额领料单没有弃审」。
- 已关闭 409「单据已关闭」。响应没有 `verified_by`、`verified_at`。
- 预演是 `rollback` 模式。

## 删除 {#delete}

删除限额领料单，连同它生成的未审核材料出库单。

```op
POST vouchers/delete
type: limit_issue
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "id": 1000123}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "deleted": true,
 "deleted_docs": [{"type": "material_out", "id": 1000125, "code": "0000000125"}]}
```

- `deleted_docs` 列出一起删除的材料出库单；没有时为空数组；操作员没有材料出库单或单号字段的读取权限时 `code` 为空串。占用的可用量随之退回，材料出库单上的货位记录和序列号先清除。
- 有已审核的材料出库单：409 `state_mismatch`，先弃审。
- 已关闭 409「单据已关闭」，先打开。
- 写入策略、只读例外另须放行材料出库单的删除。
- 预演是 `rollback` 模式。

## 关闭与打开 {#close}

整单关闭或打开。关闭表示不再领料。

```op
POST vouchers/close
type: limit_issue
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "limit_issue", "id": 1000123, "action": "close"}
```

```json 响应
{"ok": true, "type": "limit_issue", "id": 1000123, "action": "close", "closed": true, "closed_by": "示例制单人", "closed_at": "",
 "lines": [{"line_id": 1000456, "closed": true}]}
```

- 不要求先审核。不收 `line_ids`（400「该单据类型只支持整单关闭或打开」）。
- 关闭后不能修改、审核、删除、生成材料出库单，也不能撤回已生成的一轮。
- 重复关闭 409「单据已关闭」；打开未关闭的单据 409「单据未关闭」。
- 通用规则见[关闭与打开](../../guide/vouchers.md#close)。

## 功能权限 {#permission}

按 U8 客户端对应按钮授权。

| 操作 | U8 功能 id |
| --- | --- |
| 读取、列表 | `ST010701` |
| 新增、修改 | `ST010702` |
| 删除 | `ST010711` |
| 审核（结束本轮） | `ST010708` |
| 关闭、打开 | `ST010709` |
| 参照生成材料出库单 | `ST010705`（领料）和 `ST010704`（分单）；要结束上一轮时另需 `ST010708` |

新增以外的写入都要求能读取该单据：有 `ST010701`，并在操作员的数据权限（存货、仓库、部门、收发类别）内；新增、修改后的单据也须在数据权限内。删除时，一起删除的材料出库单和其中的货位同样要在数据权限内。不满足 403 `no_permission`。

<details markdown="1"><summary>U8 实现</summary>

- 走库存业务组件 `USERPCO.VoucherCO`，单据类型 39（卡片 0310），表 `MatchVouch` / `MatchVouchs`，空白模板取视图 `MatchVouchM` / `MatchVouchD`。
- 新增 `Insert`、修改 `Update`（状态空串，即「计划」）、结束本轮 `VouchCheck`、关闭打开 `VouchClose` / `VouchOpen`、删除 `Delete`，都在请求连接的一个外层事务里：没有外层事务时，失败的调用会留下部分写入。
- `MatchVouch` 没有审核人、审批流和来源列。本轮是否分单看 `MatchVouchs.cCode`，已出库数量看 `iSumActiQuantity`，关闭人是 `cCloser`。
- 生成的材料出库单 `cSource`、`cBusType` 为「限额领料」，`cBusCode` 为本单号，`rdrecords11.iTrIds` 是生成时本单行的 `AutoID`；行的批号后来改变过时，以前各轮的 `iTrIds` 指向已不存在的行，按 `cBusCode` 关联才完整。领料和撤回的调用见[材料出库单](material-out.md#generate-limit)。

</details>

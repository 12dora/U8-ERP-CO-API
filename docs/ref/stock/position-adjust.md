---
title: 货位调整
summary: 在同一仓库内把存货从一个货位挪到另一个货位；另可取消库存单据已指定的货位。
types: position_adjust
---

货位调整单（`position_adjust`，U8 单据类型 19）在同一仓库内把存货从调出货位挪到调入货位，不改变仓库现存量。新增、修改、审核、弃审、删除都是普通写入。

保存时 U8 不写货位台账，审核时才写；弃审退回。货位调整单只用于货位管理仓库。

本页另有 [取消货位](#position-clear)：撤销采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单上已指定的货位，单据本身保留。

登录子系统为库存（`ST`）。通用规则见 [单据通用规则](../../guide/vouchers.md)；货位档案见 [仓库、货位与收发类别](../archives/warehouse.md)；货位存量报表见 [库存与存货核算报表](../reports/stock.md)。

## 读取 {#load}

按主键读取一张货位调整单，响应带货位台账。

```op
POST vouchers/load
type: position_adjust
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust", "id": 1000123}
```

```json 响应
{"ok": true, "type": "position_adjust", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "ddate": "2026-01-15"},
 "lines": [{"autoID": "1000456", "cinvcode": "I0001", "cbposcode": "P01", "caposcode": "P02", "iquantity": "5"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"},
 "positions": [
  {"id": "1000701", "line_id": "1000456", "inbound": "0", "pos": "P01", "inv": "I0001", "batch": "", "qty": "5", "date": "2026-01-15", "handler": "op001"},
  {"id": "1000702", "line_id": "1000456", "inbound": "1", "pos": "P02", "inv": "I0001", "batch": "", "qty": "5", "date": "2026-01-15", "handler": "op001"}]}
```

- `positions` 是本单的货位台账：`id`、`line_id`、`inbound`（1 入、0 出）、`pos`、`inv`、`batch`、`qty`、`date`、`handler`。未审核时为空。
- 台账超过 1000 行时只给前 1000 行，并带 `positions_truncated: true`。
- 表体行主键是 `autoID`。

## 列表 {#list}

按条件分页列出货位调整单。

```op
POST vouchers/list
type: position_adjust
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust", "filter": {"wh_code": "W01"}, "limit": 50}
```

```json 响应
{"ok": true, "type": "position_adjust",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": "W01", "verified": true, "memo": null}],
 "next": 1000123, "watermark": "10597060"}
```

- `code` 是 `cVouchCode`，`doc_date` 是 `dDate`，`wh_code` 是表头仓库，`verifier`、`verified_at` 是 `chandler`、`dVeriDate`。
- 没有 `cus_code`、`ven_code`、`closed`、`red`；附加列 `memo`、`source`、`created_at`、`modified_at`。增量只按表头。
- 筛选、分页见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的货位调整单。

```op
POST vouchers/create
type: position_adjust
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust",
 "head": {"cwhcode": "W01"},
 "lines": [{"cinvcode": "I0001", "cbposcode": "P01", "caposcode": "P02", "iquantity": 5}]}
```

```json 响应
{"ok": true, "type": "position_adjust", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

必填：表头仓库 `cwhcode`（400「必须指定仓库」）；每行存货、调出货位 `cbposcode`、调入货位 `caposcode`、大于 0 的 `iquantity`。`ddate` 缺省登录日期；件数按换算率补，不收 `inum`。

调用 U8 之前，接口按下表核对：

| 条件 | 结果 |
| --- | --- |
| 仓库不存在，或不是货位管理仓库（`Warehouse.bWhPos=1`） | `400`「仓库 x 不是货位管理仓库」 |
| 仓库是代管仓（`bProxyWh=1`） | `400` |
| 调出、调入货位不是本仓库的末级货位（`Position.bPosEnd=1`） | `400`，`field` 指到行 |
| 调出和调入货位相同 | `400`「调出货位和调入货位不能相同」 |
| 存货不存在 | `400` |
| 保质期管理存货：调出货位上该批号有多组日期而行上没给 `dmadedate`、`ddisdate`，或给的日期不在结存里；没有带日期的结存记录且缺日期 | `409`；`400`，见[保质期存货](material-out.md#shelf-life) |
| 调出货位上有代管供应商（`cvmivencode`）的结存 | `400` |
| 批次管理的存货没给 `cbatch`，或非批次管理的存货给了 | `400`，`field` 为 `lines.N.cbatch` |
| 调出货位结存不够 | `409 stock_shortage` |
| U8 在中间状态拒绝 | `409 u8_rejected`，原文带回，整笔回滚 |

保质期管理的存货按调出货位的结存带生产日期、失效日期等各列；同一批号有多组日期时用 `dmadedate`、`ddisdate` 指明（[保质期存货](material-out.md#shelf-life)）。

- 结存按货位、存货、批号、自由项 1–10 合计，按本单的净变动核对：同一单据里调入某货位的行先抵掉从它调出的行（A→B、B→C 两行时，B 的净变动是两者之差），净减少的不能超过当前结存。
- 功能权限：新增、修改、删除要「录入」`ST010806`，审核 `ST010802`、弃审 `ST010803`，查询 `ST010807`。写入时在任何 COM 调用之前现查，没有 `403 no_permission`。
- 数据权限：仓库（表头）、存货（行）、部门和业务员（可空）。见 [U8 权限](../../guide/permissions.md)。

## 修改 {#update}

修改未审核的货位调整单，可增、改、删行。

```op
POST vouchers/update
type: position_adjust
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 3}]}
```

```json 响应
{"ok": true, "type": "position_adjust", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 只改未审核的单据：已审核 `409`「单据已审核」，审批流在途 `409 workflow_enabled`。
- 表头可改 `cwhcode`、`ddate`、`cdepcode`、`cpersoncode`、`cmemo`、`cdefine1`–`cdefine16`；行的字段名单同新增，`line_id` 是 `autoID`，不能修改已有行的存货编码（`400`「不能修改存货编码，请删除该行后新增」）。
- 接口按改完的整张单据做与新增相同的核对，对每一行做，不只是改动的行。本来就不符合新增规则的单据（有代管结存的调出货位、不在本仓库的货位等），连只改备注也 `400` / `409`，请在 U8 客户端修改。
- `400` 的 `field` 里 `lines.N` 的 N 是改完之后的行序（按行号排序，从 0 起），不是请求 `lines` 的下标。
- 行操作见 [行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的货位调整单。

```op
POST vouchers/delete
type: position_adjust
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust", "id": 1000123}
```

```json 响应
{"ok": true, "type": "position_adjust", "id": 1000123, "deleted": true}
```

- 只删未审核的单据，已审核 `409`「单据已审核」。
- 若存在货位台账，接口先清货位再删除（同其他库存单据）。提交前确认表头、表体都已删除，否则回滚并返回 `409 u8_rejected`。

## 审核与弃审 {#verify}

审核或弃审货位调整单；审核时 U8 写货位台账并改货位结存，弃审退回。

```op
POST vouchers/verify
type: position_adjust
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "position_adjust", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "position_adjust", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15",
 "ledger_rows": 2,
 "bin_moves": [
  {"wh": "W01", "pos": "P01", "inv": "I0001", "batch": "", "before": "20", "after": "15"},
  {"wh": "W01", "pos": "P02", "inv": "I0001", "batch": "", "before": "0", "after": "5"}]}
```

| 响应字段 | 说明 |
| --- | --- |
| `ledger_rows` | 货位台账行数；审核后是行数的 2 倍（每行一出、一入），弃审后 0 |
| `bin_moves` | 每个货位结存的变动：`wh`、`pos`、`inv`、`batch`、`before`、`after` |

- 调用前按本单的净变动查结存：审核看调出，弃审看退回，按货位、存货、批号、自由项合计；不够 `409 stock_shortage`。
- 调用后核对审核人、台账行数和每个结存的变动，不符回滚 `409 u8_rejected`。
- 审核人列 `chandler`，审核日期 `dVeriDate`。通用规则见 [审核](../../guide/vouchers.md#verify)。

## 取消货位 {#position-clear}

撤销库存单据已指定的货位：整张单据，或只取消一行。单据本身、数量、现存量和审核状态不变。

```op
POST vouchers/position_clear
type: purchase_in, other_in, other_out, product_in, material_out, sale_out
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "other_out", "id": 1000123, "line_id": 1000456}
```

```json 响应
{"ok": true, "type": "other_out", "id": 1000123, "code": "0000000123", "line_id": 1000456, "cleared": 1}
```

- 成功响应 `cleared` 是删除的货位记录行数；整单取消时没有 `line_id`。
- 已审核、已记账的单据可以取消。期初结存单、货位调整单、调拨单、形态转换单、调拨申请单、盘点单不支持。
- 预演（`dry_run`）照常执行后回滚。支持 [幂等键](../../guide/writes.md#idempotency)；单据锁与修改该单据相同。

| 错误 | 说明 |
| --- | --- |
| `400 bad_request` | 类型不支持（经 API 时请求校验就失败）；`line_id` 不是本单据的行，「明细行不存在」，`field` 为 `line_id` |
| `404 not_found` | 单据不存在 |
| `409 state_mismatch` | 「单据没有指定货位」：仓库未启用货位管理，或本单（本行）没有货位记录 |
| `409 period_closed` | 「库存已结账的月份不能取消货位」：单据日期所在会计期间库存已结账 |
| `409 u8_rejected` | 货位结存会变为负数，整笔回滚：整单带 U8 原文，按行为「U8 拒绝取消该行货位（货位结存不允许为负）」；回读不一致「U8 取消货位的结果与请求不一致」 |
| `504 outcome_unknown` | U8 结束了事务且结果无法核对，先读取单据核对 |
| `403 account_read_only` | 只读账套，没有命中[只读例外](../../guide/writes.md#read-only) |

- 功能权限「取消货位」`ST010813`，数据权限按单据仓库和涉及行的存货。
- 写入分类 `(<type>, position_clear)`，规则键 `write:voucher:<type>:position_clear`。写入策略放行 `vouchers/update`、`delete` 不连带放行本路由，要单独配置。只读账套见 [只读账套](../../guide/writes.md#read-only)。

<details markdown="1"><summary>U8 实现</summary>

- 命令行 `position-clear --type other_out --id N [--line-id M]`，可加 `--dry-run`、`--idempotency-key`。
- 货位调整单（表 `AdjustPVouch` / `AdjustPVouchs`，卡片 0313）新增走 `USERPCO.VoucherCO.Insert("19")`，空白模板取视图 `AdjustPM` / `AdjustPD`，`VT_ID` 取卡片 0313 的缺省模板（未设置时 113），单号按卡片 0313 的编号规则取。审核、弃审用 9 参 `Verify` / `UnVerify`，不生单。
- 保存后、提交前在同一事务里回读：新主键能读到，表头仓库、表体行数和逐行的存货、调出货位、调入货位、批号、数量与请求一致，还没有货位台账，涉及的货位结存没有变；不符回滚 `409 u8_rejected`。修改同样回读整张单据（逐行不看行号，另核对自由项）。
- 审核时 U8 写货位台账 `InvPosition`（`cvouchtype=19`，每行一出、一入两条）并改货位结存 `InvPositionSum`，弃审退回。结存按 `InvPositionSum` 合计。
- 删除前如有货位台账，先 `ClearPosition`，再以 `bList=true` 删除。
- 读取是 SQL：表头、表体照表，`positions` 读自货位台账。
- 取消货位：在接口自己的事务里调 U8 库存组件，整单 `USERPCO.VoucherCO.ClearPosition`，一行 `SavePositionByTempTable`（只带该行要去掉的货位记录）；删除货位台账 `InvPosition`、回写货位结存 `InvPositionSum`、清空表体行 `cPosition`。提交前在同一事务里回读，涉及行的货位记录和 `cPosition` 都清空、其他行的货位记录没有变才提交，否则回滚 `409 u8_rejected`。U8 组件不检查会计期间和记账，会计期间已结账由接口自己拒绝。
- 客户端函数 `position_clear(call, kind, line_id=None, idempotency_key=None)`，`call.doc_id` 是单据主键。

</details>

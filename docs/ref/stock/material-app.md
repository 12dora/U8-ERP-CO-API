---
title: 领料申请单
summary: 生产或部门领料前的申请，可无来源录入或参照生产订单生成，审核后参照生成材料出库单。
types: material_app
---

领料申请单（`material_app`）记录领料前的申请，登录子系统为库存（`ST`）。可以无来源录入，也可以参照已审核的生产订单按子件生成。审核只写审核人，不生成其他单据；已审核的申请单可[参照生成材料出库单](material-out.md#generate-app)。

表头没有仓库，仓库 `cwhcode` 在每一行上。已关闭（表头或任一行）、已有材料出库单参照的申请单不能修改、删除、弃审；参照生产订单生成的申请单不能修改。支持整单与按行关闭、打开（`vouchers/close`，`USERPCO.VoucherCO.VouchClose` / `VouchOpen` 与 `VouchLineClose` / `VouchLineOpen`，`line_ids` 为 `AutoID`，未审核申请单也可关闭）。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取一张领料申请单。

```op
POST vouchers/load
type: material_app
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000123}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "code": "0000000123",
 "head": {"ddate": "2026-01-15T00:00:00", "cdepcode": "D901", "crdcode": "202"},
 "lines": [{"autoid": "1000456", "cinvcode": "I0001", "iquantity": "2.0000000000", "cwhcode": "W01"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。表体行主键是 `autoid`，修改和生单时作 `line_id`、`source_line_id`。

## 列表 {#list}

按条件分页列出领料申请单。

```op
POST vouchers/list
type: material_app
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "filter": {"verified": true}, "limit": 50}
```

```json 响应
{"ok": true, "type": "material_app",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "dep_code": "D901", "verified": true, "closer": null,
            "rd_code": "202", "memo": "", "source": ""}],
 "next": 1000123, "watermark": "0000000000a1b2c3"}
```

- 没有 `wh_code`（仓库在行上）；附加列 `rd_code`、`memo`、`source`、`created_at`、`modified_at`。
- 增量只按表头 `ufts`。筛选、分页和增量见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的领料申请单。

```op
POST vouchers/create
type: material_app
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app",
 "head": {"cdepcode": "D901", "crdcode": "202", "cmemo": "领料"},
 "lines": [{"cinvcode": "I0001", "iquantity": 2, "cwhcode": "W01"}]}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 每行 `cinvcode` 和大于 0 的 `iquantity`（最多 6 位小数）必填；表头字段都可省，但请求里必须有 `head` 键（可为 `{}`），缺少 400；日期缺省取登录日期。
- 表头 `ddate`、行上 `dduedate` 须是 `yyyy-MM-dd`，否则 `400`。
- 部门、收发类别、仓库只用调用方给的，接口不补缺省；U8 拒绝时 `409 u8_rejected` 带原文（如部门不存在或没有权限）。
- 单号按 U8 编号规则取。辅数量见[金额与计量](../../guide/vouchers.md#amounts)。

## 修改 {#update}

修改未审核的领料申请单，可增、改、删行。

```op
POST vouchers/update
type: material_app
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000123,
 "head": {"cmemo": "改"},
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 3}, {"op": "add", "cinvcode": "I0002", "iquantity": 1, "cwhcode": "W01"}]}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

| 条件 | 结果 |
| --- | --- |
| 已审核 | `409 state_mismatch`「单据已审核」 |
| 表头或任一行已关闭 | `409 state_mismatch`「单据已关闭」 |
| 已有材料出库单参照、或累计出库数量不为 0 | `409 state_mismatch`「单据已有下游单据」 |
| 参照生产订单生成 | `409 state_mismatch`「参照生产订单生成的领料申请单不能修改，请删除后重新生成」 |
| 已启用审批流 | `409 workflow_enabled` |

- 日期格式同[新增](#create)。行操作见[行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的领料申请单。

```op
POST vouchers/delete
type: material_app
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000123}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "deleted": true}
```

- 只删未审核、未关闭、没有材料出库单参照的单据，否则 `409 state_mismatch`；已启用审批流 `409 workflow_enabled`。
- 参照生产订单生成的申请单删除后，U8 退回子件的已申请数量。通用规则见[删除](../../guide/vouchers.md#delete)。

## 审核与弃审 {#verify}

审核或弃审领料申请单。

```op
POST vouchers/verify
type: material_app
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 审核不生成其他单据。
- 弃审前，表头或任一行已关闭、已有材料出库单参照或累计出库数量不为 0 时 `409 state_mismatch`。
- 已处于目标状态 `409 state_mismatch`。通用规则见[审核](../../guide/vouchers.md#verify)。

## 参照生单（来源：生产订单） {#generate}

参照已审核的生产订单，按子件生成未审核的领料申请单。

```op
POST vouchers/generate
type: material_app
```

<!-- params -->

<!-- fields generate production_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000045,
 "head": {"cwhcode": "W01"},
 "lines": [{"source_line_id": 1000046, "quantity": 5}]}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000124, "code": "0000000124", "source_type": "production_order", "source_id": 1000045,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| 项 | 规则 |
| --- | --- |
| 来源 | 生产订单（`id` 是 `MoId`）；订单行须已审核、未关闭，否则 `409` 生产订单未审核 / 生产订单已关闭 |
| `lines` | 行数上限随桥 `maxLines`（缺省 500）；`source_line_id` 是子件 `AllocateId`，须属于同一订单行；只收 `source_line_id`、`quantity`、`cbatch`、`cbmemo` |
| 子件 | 须是领料方式，否则 `409` 该子件不是领料方式，不能参照生成 |
| 表头 | 都可省：`cwhcode` 写到每一行，不给取子件的仓库；`cdepcode` 缺省取订单部门；`crdcode` 给了须是出库类末级收发类别；`ddate` 须是 `yyyy-MM-dd` |

- 申请数量不限，U8 保存时累加子件的已申请数量；删除申请单时退回。生成的申请单不能修改，要改请删除后重新生成。
- 仓库、部门不存在 `400`；收发类别不存在、非末级或方向不对 `400` 收发类别无效。
- 来源行重复 `400` 来源明细重复；字段、日期不对在登录前 `400`。通用规则见[参照生单](../../guide/vouchers.md#generate)；生产订单见[生产订单](../production/production-order.md)。

## 关闭与打开 {#close}

关闭或打开领料申请单，整单或按行（`line_ids` 为 `MaterialAppVouchs.AutoID`）。

```op
POST vouchers/close
type: material_app
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "material_app", "id": 1000123,
 "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "material_app", "id": 1000123, "action": "close",
 "closed": false, "closed_by": "", "closed_at": "", "lines": [{"line_id": 1000456, "closed": true}]}
```

- 未审核领料申请单也可关闭（组件实测 U8 `VouchClose` / `VouchLineClose` 允许）；未审核单据受审批流控制时 409 `workflow_enabled`；整单打开时表头与各行均未关闭返回 409。
- 功能权限：`ST011903`。支持 `dry_run` 与组合写入；通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 读写走库存业务组件 `USERPCO.VoucherCO`，单据类型短码 `64`（卡片 `0413`；传卡片号时 `Load` 返回 false、`Insert` 报「未设置对象变量」）：`Insert` 13 参、`Update` 12 参、`Verify` / `UnVerify` / `Delete` 9 参，都在请求连接的事务里。审核只写 `cHandler` / `dVeriDate`。
- 表 `MaterialAppVouch` / `MaterialAppVouchs`，空白模板取视图 `materialappm` / `materialappd`，`vt_id` 30718（卡片 0413 的缺省模板）。单号按 U8 编号规则取（`USCOMMON.PublicSub.GetBillRuleXml("64")` + `UFBillComponent.GetNumber`）。
- 参照生产订单：表头 `csource=生产订单`、`imquantity` 为订单行数量；表体 `impoids` / `ipesodid` 为子件 `AllocateId`，`cmocode`、`imoseq`、`iopseq`、`invcode`、`ipesotype=7`。U8 保存时累加 `mom_moallocate.RequisitionQty`，删除时退回。
- 下游判断：表头 `cCloser`、行 `cBCloser`；行累计出库 `fOutQuantity`；材料出库行 `rdrecords11.iMaIDs` 指向申请单行 `AutoID`。
- 关闭、打开：`VoucherCO` 的 `VouchClose` / `VouchOpen`（整单）与 `VouchLineClose` / `VouchLineOpen`（按行），短码 `64`。

</details>

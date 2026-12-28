---
title: 库存期初
summary: 库存管理的期初结存单，一张单据一行存货。
types: stock_opening
---

期初结存单（`stock_opening`，U8 单据类型 34）是库存管理的期初数据，一张单据只有一行存货。U8 的库存期初没有记账，只有审核、弃审。

读取、列表、搜索始终开放。新增、修改、删除、审核、弃审默认关闭，开启后对测试账套开放，见[默认关闭的写入](../../guide/writes.md#enable-writes)。只读账套可按操作编号经 `open` 逐项放行，见[只读账套](../../guide/writes.md#read-only)。

| 状态 | 响应 |
| --- | --- |
| 开关关闭 | `403 feature_disabled` |
| 账套不在测试账套名单 | `403 test_account_only`「期初结存单只对配置为测试账套的账套开放」 |

以上检查在登录 U8 之前进行。期初记账见 [期初记账](../period/openings.md)。

账套任一年度的会计期间不是自然月时，本页所有写入返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。

## 读取 {#load}

按主键读取一张期初结存单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: stock_opening
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening", "id": 1000123}
```

```json 响应
{"ok": true, "type": "stock_opening", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "ddate": "2025-12-31"},
 "lines": [{"AutoID": "1000456", "cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见 [读取](../../guide/vouchers.md#load)。
- 表头另带总账凭证号 `cpzid`，表体另带行版本 `rowufts`（账套表里有供应商列时另带 `chvencode`），见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出期初结存单。

```op
POST vouchers/list
type: stock_opening
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening", "filter": {"wh_code": "W01"}, "limit": 50}
```

```json 响应
{"ok": true, "type": "stock_opening",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2025-12-31", "wh_code": "W01", "verified": false}],
 "next": 1000123, "watermark": "10597060"}
```

- 列和附加列同采购入库单（见 [采购入库单](purchase-in.md)）。`vouchers/search` 另支持按存货和表头自定义项查找。
- 筛选、分页见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增期初结存单；请求的每一行建成一张单据，单号由 U8 编。默认关闭。

```op
POST vouchers/create
type: stock_opening
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening",
 "head": {"cwhcode": "W01"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "iunitcost": 5}, {"cinvcode": "I0002", "iquantity": 4, "iprice": 40}]}
```

```json 响应
{"ok": true, "type": "stock_opening", "id": 1000123, "code": "0000000123",
 "docs": [
  {"id": 1000123, "code": "0000000123", "line": 0, "wh": "W01", "inv": "I0001", "qty": 10},
  {"id": 1000124, "code": "0000000124", "line": 1, "wh": "W01", "inv": "I0002", "qty": 4}],
 "count": 2, "date": "2025-12-31"}
```

| 响应字段 | 说明 |
| --- | --- |
| `docs` | 按请求行次序；`line` 是请求 `lines` 的下标，从 0 开始 |
| `id`、`code` | 第一张单据的主键和单号 |
| `count`、`date` | 建成的张数；单据日期 |
| `warnings` | 传入的日期未采用时给出 |

行上的 `cwhcode` 覆盖表头的仓库；`ddate` 不使用。字段名单以外的字段 `400`「期初结存单不能设置字段 x」。

以下检查在调用 U8 之前完成，不通过 `400` 并带 `field`：

| 条件 | 说明 |
| --- | --- |
| 缺仓库、存货 | 「缺少仓库 cwhcode」「缺少存货编码 cinvcode」 |
| 数量 | 须大于 0；小数位不超过账套的存货数量小数位 |
| 仓库、存货 | 不存在 |
| 批号 | 批次管理的存货没填批号，或未启用批次管理却填了批号 |
| 货位 | 货位管理仓库的货位无效 |

- 单据日期固定为库存启用日前一天，传入的 `ddate` 不使用，响应 `warnings` 给出提示。库存管理未启用 `409 state_mismatch`。
- 只给单价或金额时，接口补另一项。
- 保质期管理的存货没给 `imassdate`、`cmassunit` 时，新增和修改新增行都取存货档案。
- 预演（`dry_run`）为 `rollback` 模式：在事务内执行新增并回读预览后回滚，响应 `detail.entries` 是将要建成的张数。见 [预演](../../guide/writes.md#dry-run)。
- 全部请求行在单个事务内保存；任一行被 U8 拒绝时整笔回滚并返回 `409 u8_rejected`（多行时按「第 n 行：原文」列出），不留单据。货位管理的仓库提交前核对 `InvPosition` 写入一致，不符回滚。
- 库存启用的第一个月已月结：`409 u8_rejected`「库存启用的第一个月已月结,不可以增加删除期初!」。存货核算已期初记账：`409 state_mismatch`「存货核算已期初记账，不能修改库存期初结存」。

## 修改 {#update}

修改一张未审核的期初结存单。默认关闭。

```op
POST vouchers/update
type: stock_opening
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 12, "iunitcost": 5}]}
```

```json 响应
{"ok": true, "type": "stock_opening", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 库存启用的第一个月已月结：409 `u8_rejected`；存货核算已期初记账：409 `state_mismatch`；单据已审核：409。
- 表头不能更换仓库 `cwhcode`，变更时 409 `state_mismatch`「期初结存单修改不能更换仓库，请删除后按新仓库重新录入」。
- 已有行可改数量 `iquantity`、单价 `iunitcost`、金额 `iprice`、货位 `cposition`（改写或用空串 `""` 清空）等字段；改数量或单价时接口重算金额。
- 新增行（`op: "add"`）执行与新增相同的存货、批次、小数位、仓库与货位校验（400）。
- 多行单据可用 `op: "delete"` 删除部分行；删除全部明细行返回 400「不能删除全部明细」，整张删除用 `vouchers/delete`。
- 有货位记录的行只改货位外字段（如数量）返回 409。本单据不支持 `vouchers/position_clear`：先将 `cposition` 改为空串 `""` 清空货位后再改数量，或在 U8 客户端修改。
- 改 `cposition` 后提交前按本单的货位记录回读核对，不符回滚并返回 409 `u8_rejected`。
- 预演是 `rollback` 模式。

## 删除 {#delete}

删除一张期初结存单。默认关闭。

```op
POST vouchers/delete
type: stock_opening
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening", "id": 1000123}
```

```json 响应
{"ok": true, "type": "stock_opening", "id": 1000123, "deleted": true}
```

- 库存启用的第一个月已月结 `409 u8_rejected`；存货核算已期初记账 `409 state_mismatch`（提示同新增）。
- 预演为 `rollback` 模式：正常执行后回滚。

## 审核与弃审 {#verify}

审核或弃审期初结存单。默认关闭。

```op
POST vouchers/verify
type: stock_opening
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "stock_opening", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "stock_opening", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2025-12-31"}
```

- 审核日期写成单据日期，与 U8 里录入的期初单一致。
- 存货核算已期初记账后弃审 `409 state_mismatch`；审核不受影响。
- 预演为 `rollback` 模式。通用规则见 [审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 表 `rdrecord34` / `rdrecords34`，卡片 0319。
- 新增走 `USERPCO.VoucherCO.Insert("34", …)`，在请求连接的单个事务内逐行保存（每行建成一张单据，单号由 U8 按主键自编）。空白 DOM 取 U8 期初视图 `kcinit` 并补 `0 as id_1`、`'' as editprop`（`USERPDMO.OtherInPst.Insert` 须写入表体 `Id_1` 列，`KCQCHead`/`KCQCBody` 及 `Load("34", …, bGetBlank=true)` 均不含该列）；货位 DOM 传空，货位管理仓库由 U8 按表体 `cPosition` 写 `InvPosition` / `InvPositionSum`，提交前在事务内回读核对。
- 任一行失败整笔事务回滚；预演在提交点回滚。
- 登录日期：新增、修改、删除、审核、弃审均以库存启用日（第一个库存期间的第一天）登录 U8，不使用请求的 `date`（期初日可能落在没有会计期间的年度）。请求的 `date` 与启用日不同时，接口为本请求另登录一次，用完即关，不进登录缓存。
- 单据日期取 `AccInformation` 的 `dSTStartDate` 减一天。
- 审核走 `USERPCO.VoucherCO`；审核后接口在同一事务内将审核日期写为单据日期（U8 写的是登录日期）。

</details>

---
title: 不合格品记录单与处理单
summary: 把库存记为不合格品并生成其他出库单，再登记不合格品的处理结果。
types: scrap_record, scrap_disposal
---

不合格品记录单（`scrap_record`）把一个仓库里的存货记为不合格品，不合格品处理单（`scrap_disposal`）登记这些不合格品的处理结果。登录子系统都是库存（`ST`）。通用规则见[单据通用规则](../../guide/vouchers.md)。

两种单据之间没有关联列：处理单不参照记录单，U8 只控制处理数量不超过同仓库、同存货、同批号、同自由项的不合格品现存量。一张记录单可以分几次处理，一张处理单也可以处理几张记录单的数量。

## 读取不合格品记录单 {#record-load}

按主键读取一张不合格品记录单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: scrap_record
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record", "id": 1000123}
```

```json 响应
{"ok": true, "type": "scrap_record", "id": 1000123, "code": "0000000123",
 "head": {"ddate": "2026-01-15T00:00:00", "coutwhcode": "W01", "csource": "库存"},
 "lines": [{"autoid": "1000456", "cinvcode": "I0001", "iquantity": "2"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。表体行主键是 `autoid`，修改时作 `line_id`。
- 两种单据同表，按另一种类型的主键读取返回 404。

## 不合格品记录单列表 {#record-list}

按条件分页列出不合格品记录单。

```op
POST vouchers/list
type: scrap_record
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record", "filter": {"wh_code": "W01", "verified": true}, "limit": 50}
```

```json 响应
{"ok": true, "type": "scrap_record",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": "W01", "verified": true,
            "out_rd_code": "202", "memo": "", "source": "库存"}],
 "next": 1000123, "watermark": "10597060"}
```

- `wh_code` 取表头 `cOutWhCode`；附加列 `out_rd_code`、`memo`、`source`、`created_at`、`modified_at`。
- 增量只按表头 `ufts`。筛选、分页和增量见[列表](../../guide/vouchers.md#list)。

## 新增不合格品记录单 {#record-create}

新增一张未审核的不合格品记录单。

```op
POST vouchers/create
type: scrap_record
```

<!-- fields create scrap_record -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record",
 "head": {"coutwhcode": "W01", "cordcode": "202"},
 "lines": [{"cinvcode": "I0001", "iquantity": 2}]}
```

```json 响应
{"ok": true, "type": "scrap_record", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 必填：仓库 `coutwhcode`（400「必须指定仓库 coutwhcode」），每行存货 `cinvcode` 和数量 `iquantity`（大于 0，否则 400；U8 也不收负数）。日期 `ddate` 缺省登录日期。
- 给单位成本 `iunitcost` 时金额 `iprice` 按数量重算；只给金额时反算单位成本。有辅计量的存货按换算率补件数。
- 批次管理的存货必须给批号 `cbatch`，否则 U8 拒绝，409 `u8_rejected`。
- 不自动带单价：库存选项「不合格记录是否自动带单价」「不合格处理是否自动带单价」只在 U8 客户端录入时起作用，需要单价时由调用方给。
- 这两种单据的表体没有货位列，不收 `cposition`。
- 收发类别 `cordcode` 会带到审核生成的其他出库单上。入库仓库由 U8 置成与 `coutwhcode` 相同，接口不收 `cinwhcode`。

## 修改不合格品记录单 {#record-update}

修改一张未审核的不合格品记录单，行可增、删、改。

```op
POST vouchers/update
type: scrap_record
```

<!-- fields update scrap_record -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 3}, {"op": "add", "cinvcode": "I0002", "iquantity": 1}]}
```

```json 响应
{"ok": true, "type": "scrap_record", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 已审核 409 `state_mismatch`「单据已审核」。已有行不能换存货，请删除该行后新增。
- 预演是 `rollback` 模式。

## 审核与弃审不合格品记录单 {#record-verify}

审核或弃审一张不合格品记录单。

```op
POST vouchers/verify
type: scrap_record
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "scrap_record", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15",
 "generated": [{"type": "other_out", "id": 1000130}]}
```

- 审核时 U8 增加该仓库存货的不合格品数量（`CurrentStock.fDisableQuantity`），并生成一张未审核的其他出库单：`cSource`、`cBusType` 为「不合格品」，`cBusCode` 为本单号。现存量在那张其他出库单审核后才减少，不合格品数量不变。
- 审核记录单时接口不比较现存量，记录数量大于现存量时是否拒绝由 U8 按账套选项决定。
- 库存选项「不合格记录审核时改现存」（`bScrapCheck`）打开或关闭，结果都是上述一种。
- 启用货位管理的仓库，先在生成的其他出库单上[指定货位](other-in-out.md#update)，再审核；没有货位时 U8 拒绝审核。
- 生成的其他出库单不能单独删除，修改只能指定已有行的货位。
- 弃审时 U8 删除生成的其他出库单并退回不合格品数量。生成单已审核时 409 `state_mismatch`「生成的其他出入库单已审核，请先弃审」。
- 不合格品现存量不足以退回时，U8 拒绝弃审，409 `u8_rejected`。
- 审核预演是 `rollback` 模式。通用规则见[审核](../../guide/vouchers.md#verify)。

## 删除不合格品记录单 {#record-delete}

删除一张未审核的不合格品记录单。

```op
POST vouchers/delete
type: scrap_record
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_record", "id": 1000123}
```

```json 响应
{"ok": true, "type": "scrap_record", "id": 1000123, "deleted": true}
```

- 已审核的先弃审。未审核单据受审批流控制时 409 `workflow_enabled`。

## 读取不合格品处理单 {#disposal-load}

按主键读取一张不合格品处理单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: scrap_disposal
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal", "id": 1000123}
```

```json 响应
{"ok": true, "type": "scrap_disposal", "id": 1000123, "code": "0000000123",
 "head": {"ddate": "2026-01-15T00:00:00", "coutwhcode": "W01"},
 "lines": [{"autoid": "1000456", "cinvcode": "I0001", "iquantity": "2"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见[读取](../../guide/vouchers.md#load)。表体行主键是 `autoid`，修改时作 `line_id`。
- 两种单据同表，按另一种类型的主键读取返回 404。

## 不合格品处理单列表 {#disposal-list}

按条件分页列出不合格品处理单。

```op
POST vouchers/list
type: scrap_disposal
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal", "filter": {"wh_code": "W01", "verified": true}, "limit": 50}
```

```json 响应
{"ok": true, "type": "scrap_disposal",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": "W01", "verified": true,
            "out_rd_code": "202", "memo": "", "source": null}],
 "next": 1000123, "watermark": "10597060"}
```

- `wh_code` 取表头 `cOutWhCode`；附加列 `out_rd_code`、`memo`、`source`、`created_at`、`modified_at`。
- 增量只按表头 `ufts`。筛选、分页和增量见[列表](../../guide/vouchers.md#list)。

## 新增不合格品处理单 {#disposal-create}

新增一张未审核的不合格品处理单。

```op
POST vouchers/create
type: scrap_disposal
```

<!-- fields create scrap_disposal -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal",
 "head": {"coutwhcode": "W01", "cordcode": "202"},
 "lines": [{"cinvcode": "I0001", "iquantity": 2, "cdealmode": "文本A", "ddealdate": "2026-01-16"}]}
```

```json 响应
{"ok": true, "type": "scrap_disposal", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 必填：仓库 `coutwhcode`（400「必须指定仓库 coutwhcode」），每行存货 `cinvcode` 和数量 `iquantity`（大于 0，否则 400；U8 也不收负数）。日期 `ddate` 缺省登录日期。
- 给单位成本 `iunitcost` 时金额 `iprice` 按数量重算；只给金额时反算单位成本。有辅计量的存货按换算率补件数。
- 批次管理的存货必须给批号 `cbatch`，否则 U8 拒绝，409 `u8_rejected`。
- 不自动带单价：库存选项「不合格记录是否自动带单价」「不合格处理是否自动带单价」只在 U8 客户端录入时起作用，需要单价时由调用方给。
- 这两种单据的表体没有货位列，不收 `cposition`。
- 处理日期 `ddealdate`、处理地点 `cdealplace`、处理方式 `cdealmode` 在行上，选填；处理方式是自由文本，U8 没有对应的枚举。

## 修改不合格品处理单 {#disposal-update}

修改一张未审核的不合格品处理单，行可增、删、改。

```op
POST vouchers/update
type: scrap_disposal
```

<!-- fields update scrap_disposal -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 3}, {"op": "add", "cinvcode": "I0002", "iquantity": 1}]}
```

```json 响应
{"ok": true, "type": "scrap_disposal", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 已审核 409 `state_mismatch`「单据已审核」。已有行不能换存货，请删除该行后新增。
- 预演是 `rollback` 模式。

## 审核与弃审不合格品处理单 {#disposal-verify}

审核或弃审一张不合格品处理单。

```op
POST vouchers/verify
type: scrap_disposal
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "scrap_disposal", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 审核时 U8 按仓库、存货、批号、自由项减少不合格品数量（`CurrentStock.fDisableQuantity`），弃审时加回。不生成出入库单，现存量不变，响应没有 `generated`。
- 处理数量超过不合格品现存量时 U8 拒绝审核，409 `u8_rejected`「…不能超不合格品现存量出库」。
- 审核预演是 `rollback` 模式。通用规则见[审核](../../guide/vouchers.md#verify)。

## 删除不合格品处理单 {#disposal-delete}

删除一张未审核的不合格品处理单。

```op
POST vouchers/delete
type: scrap_disposal
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "scrap_disposal", "id": 1000123}
```

```json 响应
{"ok": true, "type": "scrap_disposal", "id": 1000123, "deleted": true}
```

- 已审核的先弃审。未审核单据受审批流控制时 409 `workflow_enabled`。

<details markdown="1"><summary>U8 实现</summary>

- 两种单据走库存业务组件 `USERPCO.VoucherCO`，单据类型 45（卡片 0314）和 46（卡片 0315）：`Insert` 13 参、`Update` 12 参、`Delete` / `UnVerify` 9 参，都在请求连接的事务里。记录单审核用 12 参 `Verify`，生成的单据主键从 `Scripting.Dictionary` 读出；处理单审核用 9 参。
- 表 `ScrapVouch` / `ScrapVouchs`，按 `cVouchType` 区分；空白模板取视图 `KCScrapHead` / `KCScrapBody` 和 `KCScrapdealHead` / `KCScrapdealBody`。
- 接口新增的记录单来源 `cSource` 写「库存」，为空时 U8 报「使用 Null 无效」。

</details>

---
title: 形态转换、组装与拆卸
summary: 形态转换单、组装单、拆卸单将一组存货转换为另一组存货；审核时生成其他出库单和其他入库单。
types: shape_change, assembly, disassembly
---

形态转换单（`shape_change`）、组装单（`assembly`）、拆卸单（`disassembly`）同表，类型分开：形态转换单按组（`igroupno`）记录转换前、转换后的存货；组装单、拆卸单是一行套件（`bavtype=套件`）和至少一行散件（`bavtype=散件`），没有组号。组装时散件出库、套件入库，拆卸反之。

审核时 U8 生成一张其他出库单和一张其他入库单（`cSource` 为「形态转换」「组装」或「拆卸」，`cBusCode` 为本单号），弃审时删除。用一种类型读到同表的另一种单据按不存在处理（404）。

表头没有仓库，仓库写在每一行上。登录子系统为库存（`ST`）。通用规则见 [单据通用规则](../../guide/vouchers.md)；生成的出入库单见 [其他入库单与其他出库单](other-in-out.md)。

## 读取 {#load}

按主键读取一张形态转换单、组装单或拆卸单。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: shape_change, assembly, disassembly
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change", "id": 1000123}
```

```json 响应
{"ok": true, "type": "shape_change", "id": 1000123, "code": "0000000123",
 "head": {"davdate": "2026-01-15", "cdepcode": "D901"},
 "lines": [{"autoID": "1000456", "cinvcode": "I0001", "cwhcode": "W01", "bavtype": "转换前", "igroupno": "1", "iavquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应结构见 [读取](../../guide/vouchers.md#load)。表体行主键是 `autoID`，修改时作 `line_id`。
- 组装单、拆卸单的表头另有配套件 `caccpcode`（套件的存货编码），行上没有 `igroupno`。

## 列表 {#list}

按条件分页列出形态转换单、组装单或拆卸单。

```op
POST vouchers/list
type: shape_change, assembly, disassembly
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change", "limit": 50}
```

```json 响应
{"ok": true, "type": "shape_change",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "wh_code": null, "in_rd_code": "R02", "out_rd_code": "R01", "verified": false}],
 "next": 1000123, "watermark": "10597060"}
```

- 各类型只列本类型（按 `cVouchType` 15 / 13 / 14）。`wh_code` 恒为 null；附加列 `in_rd_code`、`out_rd_code`、`source`、`created_at`、`modified_at`，组装单、拆卸单另有 `kit_code`（配套件）。
- 增量只按表头。筛选、分页见 [列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的形态转换单、组装单或拆卸单。

```op
POST vouchers/create
type: shape_change, assembly, disassembly
```

**形态转换单（`shape_change`）的字段**

<!-- fields create shape_change -->

**组装单、拆卸单（`assembly`、`disassembly`）的字段，两者相同**

<!-- fields create assembly -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change",
 "head": {"davdate": "2026-01-15", "cdepcode": "D901"},
 "lines": [
  {"cinvcode": "I0001", "cwhcode": "W01", "bavtype": "转换前", "igroupno": 1, "iavquantity": 10},
  {"cinvcode": "I0002", "cwhcode": "W01", "bavtype": "转换后", "igroupno": 1, "iavquantity": 10}]}
```

```json 响应
{"ok": true, "type": "shape_change", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "assembly",
 "head": {"davdate": "2026-01-15", "cdepcode": "D901"},
 "lines": [
  {"cinvcode": "I0001", "cwhcode": "W01", "bavtype": "套件", "iavquantity": 1},
  {"cinvcode": "I0002", "cwhcode": "W01", "bavtype": "散件", "iavquantity": 2}]}
```

| 项 | 规则 |
| --- | --- |
| 每行必填 | 仓库 `cwhcode`（400「<单据名称>每行都要有仓库 cwhcode」）、存货、大于 0 的 `iavquantity`、`bavtype` |
| 分组（形态转换） | `bavtype` 为「转换前」或「转换后」；`igroupno` 缺省 1；每组至少一行转换前、一行转换后（400「形态转换每组（igroupno）都要有转换前和转换后的行」） |
| 套件与散件（组装、拆卸） | `bavtype` 为「套件」或「散件」（400「bavtype 只能是「套件」或「散件」」）；恰好一行套件、至少一行散件（400「一张单据只能有一行套件」「要有一行套件和至少一行散件」）；散件不能与套件是同一存货 |
| 配套件（组装、拆卸） | 表头 `caccpcode` 不给时取套件行的存货；给了要与套件行一致（400「配套件 caccpcode 要与套件行的存货一致」） |
| 日期 | `davdate` 缺省登录日期 |
| 收发类别 | 形态转换缺省按名称取末级类别「转换出库」（`cordcode`）、「转换入库」（`cirdcode`），账套里没有就留空；组装、拆卸不取缺省，需要时自行传入 |

- 备注、批号用本表的列名 `cavmemo`、`cavbatch`，没有 `cmemo` 别名。
- 行上货位 `cposition` 选填：须属于该行仓库且为末级，仓库须启用货位管理，否则 400。审核时 U8 按它给生成的其他出入库单写货位记录；弃审时先清除这些货位记录再删除生成单，货位存量复原。
- 组装、拆卸不按产品结构（BOM）展开散件，也不核对散件与套件的结构关系；不收单价字段，也不按库存选项自动带出单价。
- 金额、辅数量见 [金额](../../guide/vouchers.md#amounts)。

## 修改 {#update}

修改未审核的形态转换单、组装单或拆卸单，可增、改、删行。

```op
POST vouchers/update
type: shape_change, assembly, disassembly
```

**形态转换单（`shape_change`）的字段**

<!-- fields update shape_change -->

**组装单、拆卸单（`assembly`、`disassembly`）的字段，两者相同**

<!-- fields update assembly -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iavquantity": 8}]}
```

```json 响应
{"ok": true, "type": "shape_change", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

- 已审核或有下游 `409 state_mismatch`；审批中 `409 workflow_enabled`。
- 不能修改已有行的存货编码（`400`「不能修改存货编码，请删除该行后新增」）。
- 修改后按整单再校验一次：形态转换每组仍须有转换前和转换后的行；组装、拆卸仍须恰好一行套件、至少一行散件，表头配套件随套件行更新。
- 行操作见 [行操作](../../guide/vouchers.md#lines)。

## 删除 {#delete}

删除一张未审核的形态转换单、组装单或拆卸单。

```op
POST vouchers/delete
type: shape_change, assembly, disassembly
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change", "id": 1000123}
```

```json 响应
{"ok": true, "type": "shape_change", "id": 1000123, "deleted": true}
```

- 只删未审核的单据。审核后生成的其他出入库单随弃审删除。

## 审核与弃审 {#verify}

审核或弃审形态转换单、组装单或拆卸单。

```op
POST vouchers/verify
type: shape_change, assembly, disassembly
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "shape_change", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "shape_change", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15",
 "generated": [{"type": "other_out", "id": 1000130}, {"type": "other_in", "id": 1000131}]}
```

- 审核生成其他出库单、其他入库单各一张，都未审核：`cSource` 为「形态转换」「组装」「拆卸」，`cBusType` 为「转换出库 / 转换入库」「组装出库 / 组装入库」「拆卸出库 / 拆卸入库」，`cBusCode` 为本单号。
- 弃审时 U8 删除生成单；生成单已审核时 `409 state_mismatch`「生成的其他出入库单已审核，请先弃审」。
- 生成的其他出入库单可以单独审核、弃审、指定货位，不能改其他内容，也不能单独删除。通用规则见 [审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 形态转换单、组装单、拆卸单、调拨申请单、盘点单都走库存业务组件 `USERPCO.VoucherCO`，与调拨单同一组方法：`Insert` 13 参、`Update` 12 参、`Delete` / `UnVerify` 9 参，审核同调拨单（12 参 `Verify`），都在请求连接的事务里。
- 表 `AssemVouch` / `AssemVouchs`，按 `cVouchType` 分类型，模板 `vt_id` 取各卡片的缺省模板：
  - 形态转换 15：卡片 0305（未设置时 91），视图 `AssemM` / `AssemD`。
  - 组装 13：卡片 0308（未设置时 31），视图 `groupvouchm` / `groupvouchd`。
  - 拆卸 14：卡片 0309（未设置时 33），视图 `sepvouchm` / `sepvouchd`。
- 用一种类型读到另一种按不存在处理。单号按 U8 编号规则各自取。组装、拆卸的视图不带组号列，`igroupno` 不写。
- 形态转换、组装、拆卸的读取权限分别是 `ST010501`、`ST010301`、`ST010401`。
- 备注、批号使用各表自身的列名（`cavmemo`、`cavbatch`），不做 `cmemo` 别名。

</details>

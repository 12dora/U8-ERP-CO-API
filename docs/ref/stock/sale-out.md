---
title: 销售出库单
summary: 销售货物出库，通常参照发货单生成；账套未启用销售管理时可无来源录入。
types: sale_out
---

销售出库单记录销售货物出库，登录子系统为库存（`ST`）。已启用销售管理的账套，销售出库单须[参照发货单生成](#generate)；退货单生成红字销售出库也在该节。只用库存管理的账套可以[无来源新增](#create)。

修改规则按来源分类：来源为库存的单据可自由修改；来源为发货单的单据可以改日期、加减数量，并可在同一事务内连带修改来源发货单的日期和数量、弃审或重新审核（[同一事务改发货单、重新审核](#update-joint)）。已审核的出库单不带 `reverify` 或 `unverify` 不能修改。

取消已指定的货位见[取消货位](position-adjust.md#position-clear)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

读取一张销售出库单的表头、表体和审核状态。读取直接查 U8 单据视图，不调用业务组件。

```op
POST vouchers/load
type: sale_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000123, "code": "0000000123",
 "head": {"cwhcode": "W01", "ccuscode": "C900001", "chdefine3": "示例"},
 "lines": [{"cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- 响应另带扩展自定义项：表头 `chdefineN`、表体 `cbdefineN`，列名小写（如 `chdefine3`、`cbdefine5`）。
- 扩展表的值覆盖组件返回的同名列；浮点列规整后返回（`float` 列读出 `"1234.5"`）。单据尚无扩展行时这些键不出现。
- 其余结构见[读取](../../guide/vouchers.md#load)。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。
- 表头另带总账凭证号 `cpzid`，表体另带行版本 `rowufts`（账套表里有供应商列时另带 `chvencode`），见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出销售出库单。

```op
POST vouchers/list
type: sale_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123"}], "next": null, "watermark": "…"}
```

- 过滤条件、分页和增量读取见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

无来源新增一张未审核的销售出库单（来源为库存，业务类型「普通销售」）。

```op
POST vouchers/create
type: sale_out
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out",
 "head": {"cwhcode": "W01", "ccuscode": "C900001", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10}]}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

必填：表头 `cwhcode`、`ccuscode`、`cdepcode`；每行 `cinvcode`、`iquantity`。表头另可写 `crdcode`（出库类末级收发类别）、`cpersoncode`、`ddate`、`cmemo`、`cstcode`；行字段同[其他出库单](other-in-out.md#create)（批号、货位、成本、自由项等），不要求成本。行数上限随桥 `maxLines`（缺省 500）。

| 条件 | 拒绝 |
| --- | --- |
| 账套已启用销售管理（销售管理的启用日期非空） | `409 state_mismatch` 账套已启用销售管理，销售出库单须参照发货单生成 |
| 库存选项「销售出库单由销售系统生成」打开 | `409 state_mismatch` 库存选项设置了销售出库单由销售系统生成 |
| 批次管理的存货没有批号，或非批次存货填了批号 | `400` |
| 保质期管理的存货：有多组日期而行上没指明，或给的日期不在结存里；批号没有带日期的结存记录且缺日期 | `409`；`400`（`field` 为 `lines.dmadedate`），见[保质期存货](material-out.md#shelf-life) |
| 货位管理的仓库 | 规则同[其他出库单](other-in-out.md#create) |

- 账套已启用销售管理、库存选项两项在调用 U8 之前检查。
- 修改、删除这类单据的规则见[修改](#update)、[删除](#delete)。
- 行可用 `positions` 代替 `cposition`，见[一行分到多个货位](../../guide/vouchers.md#positions)。
- 行可带序列号 `serials`（个数等于数量；出库的序列号须在该仓库在库；未启用序列号管理的仓库不检查），见[序列号](../../guide/vouchers.md#serials)。

## 修改 {#update}

修改未审核的销售出库单（来源为发货单的，带 `reverify` 或 `unverify` 时也可以是已审核的）。来源为库存的单据可增、改、删行；来源为发货单的单据可以改出库日期、加减已有行的数量、删行，不能新增行。

```op
POST vouchers/update
type: sale_out
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123,
 "head": {"cmemo": "补录", "chdefine3": "示例"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 8}]}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

行操作、`line_id` 和通用拒绝条件见[修改](../../guide/vouchers.md#update)、[行操作](../../guide/vouchers.md#lines)。来源为库存的单据按上方字段表和[新增](#create)的规则增、改、删行。

| 来源 | 行操作 | 可写字段 |
| --- | --- | --- |
| 库存 | `add`、`update`、`delete` | 上方字段表 |
| 发货单 | `update`、`delete`；不能新增行；数量可增可减，至少留一行 | 见下 |
| 其他来源 | 不能修改 | `409` |

来源为发货单的单据可写：

- 表头 `ddate`、`cwhcode`、`cmemo`、`ccode`（[改单号](#update-code)）、`chdefine1`–`chdefine99`、`cdefine1`–`cdefine16`。
- 表体 `iquantity`、`cbmemo`、项目 `citem_class` / `citemcode`（见[出入库单的项目](../../guide/vouchers.md#stock-project)）、`cbdefine1`–`cbdefine99`、`cdefine22`–`cdefine37`。
- 另收 `dispatch`、`reverify`、`unverify`，见[同一事务改发货单、重新审核](#update-joint)。

改表头仓库 `cwhcode`（库存或发货单来源）受库存选项「普通销售类型销售出库单允许修改仓库」（`ST.bCanModifySaleoutWh`）控制：

- 选项关闭返回 409 `state_mismatch`。
- 选项打开时只放行未审核、未记账且没有货位、序列号、批次、跟踪记录的单据。
- 目标仓库须存在、未冻结、未停用且不是货位仓；清空仓库返回 400。
- 同一事务核对单据仓库和新旧仓库现存量的待发数量（`CurrentStock.fOutQuantity`）已迁移。

不可改与状态限制：

- 来源为库存的单据不能清空客户、部门；修改客户、部门、销售类型、收发类别时重新检查档案。
- 已审核返回 409「单据已审核」。来源为发货单且未开票的，可带 `reverify` 或 `unverify` 先弃审再改；已开票的已审核出库单 U8 拒绝弃审。
- 已记账返回 409。
- 存货 `cinvcode`（400「不能修改存货编码，请删除该行后新增」）、来源行关联、单价不能改。
- 修改数量的行重算金额：来源为库存按单价 × 数量，来源为发货单按生单时的算法。
- 有下游销售发票（`SaleBillVouchs.isaleoutid` 指向本单行）且未审核时，只能修改表头自定义项（`cdefine1`–`cdefine16`、`chdefine1`–`chdefine99`）。
- 上述情形下改其他表头字段、表体行、`ccode`、带 `dispatch` / `reverify` / `unverify`，以及删除，返回 409 `state_mismatch`「单据已有下游单据」。
- 有货位记录的行只能改备注、项目和自定义项，带 `positions` 时可以同时改数量（[一行分到多个货位](../../guide/vouchers.md#positions)）；其余规则同其他库存单据。
- 行可带 `serials`（保存后的全部序列号，`[]` 为清空），已录入序列号的行改数量时必填，见[修改序列号](../../guide/vouchers.md#serials-update)。带 `dispatch`、`reverify`、`unverify` 时同样适用。

来源为发货单时的日期与数量：

- `ddate` 为 `yyyy-MM-dd`，格式无效 400（`field` 为 `head.ddate`）。
- 新日期或出库单原日期所在月份库存已结账：409 `period_closed`。
- 库存选项「允许超发货单出库」关闭时，发货行累计出库数量超过发货数量返回 409 `over_dispatch`；选项打开时允许超过。
- 修改时不检查现存量，现存量不足在审核时返回 409 `stock_shortage`。

扩展自定义项：

- 表头 `chdefine1`–`chdefine99`、表体 `cbdefine1`–`cbdefine99`，编号不带前导零；只有来源为发货单的单据可写（来源为库存的 400）。
- 值是字符串（最长 120 个字符，不超过列宽）或有限数字。账套没有该列、类型或范围不符返回 400。
- 空串视为未给（不写、不清空）；不接受 JSON `null`。请求里没有其他修改时返回 400「没有要修改的内容」。
- 可以只改扩展自定义项；写入与单据在同一事务，保存后回读核对。

### 同一事务改发货单、重新审核 {#update-joint}

来源为发货单的销售出库单修改另收 `dispatch`、`reverify`、`unverify`：出库单修改与来源发货单的日期和数量变更、弃审、重新审核在同一个 U8 事务里完成。任何一步被 U8 拒绝，整笔回滚，出库单、发货单、现存量、累计数和审核人均不变。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123,
 "head": {"ddate": "2026-01-15"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 12}],
 "dispatch": {"id": 1000045, "ddate": "2026-01-15", "lines": [{"line_id": 900000021, "iquantity": 12}], "reason": "文本A"},
 "reverify": true}
```

`dispatch` 的键：

| 键 | 规则 |
| --- | --- |
| `id` | 本出库单的来源发货单；每一行都须挂在这张发货单上，否则 409 `state_mismatch` |
| `ddate` | 可选，发货单新日期（`yyyy-MM-dd`，格式无效 400，`field` 为 `dispatch.ddate`）；等于现日期时不改 |
| `lines` | 可选，1 到 `maxLines` 行（缺省 500）；每行只有 `line_id`（发货单明细主键）和大于 0 的 `iquantity`（改后的发货数量） |
| `reason` | 可选，同[变更](../../guide/vouchers.md#change)的变更原因 |

- `ddate` 和 `lines` 至少给一个，否则 400。
- 发货单须已审核，按 `vouchers/change` 变更（保持已审核，写变更人），门槛、权限、金额重算同变更。
- 次序：加数量的发货行和发货日期在出库单之前改，减数量的发货行在出库单之后改；数量不变的行不改。

改日期的限制：

- 发货单原日期或新日期所在月份销售管理已结账（该期间没有结账行也算已结账），或日期不在任何会计期间内：409 `period_closed`（`field` 为 `dispatch.ddate`）。U8 客户端不做这项检查。
- U8 不要求发货日期与出库日期的先后，但出库日期不能早于发货单的审核日期（409 `u8_rejected`「单据日期早于发货单审核日期」，整笔回滚）。改日期不改变发货单的审核日期。

`reverify` 与 `unverify`（不能同时给，否则 400，`field` 为 `unverify`）：

| 键 | 出库单已审核时 | 出库单未审核时 |
| --- | --- | --- |
| `reverify: true` | 同一事务内弃审、修改、重新审核；审核人是本次操作员，审核日期是本次登录日期 | 正常修改，不审核 |
| `unverify: true` | 同一事务内弃审、修改，不再审核，留给仓库重新审核 | 正常修改 |
| 均不传 | 409 `state_mismatch` | 正常修改 |

- 已记账、已开票等门槛正常适用。后面任一步失败，弃审一起撤销。
- 库存不足、超发货单出库等失败由接口回滚整个事务；U8 在调用里自行结束了事务时返回 504 `outcome_unknown`，需人工核对。
- 提交前核对出库日期、发货日期等于请求；重新审核后审核人是本次操作员且有审核日期，弃审后两者为空。
- 已经写过之后事务不在了（U8 自行提交或回滚），返回 504 `outcome_unknown`。
- `dispatch.lines` 某行 400 的 `field` 用请求里的原下标。

跨月与放行：

- 改出库日期或发货日期时按新日期登录。重新审核的审核日期即登录日期。
- 跨月检查（`sameMonth`）：来源为发货单的出库单带新日期修改时，只比较新日期与登录日期；`dispatch.ddate` 同样只比较发货单新日期与登录日期。
- 写入策略和只读例外按单独发出这几条请求判定，全部放行才执行。
- 带 `dispatch` 另需发货单变更（`vouchers/change:dispatch`）。
- 带 `reverify: true` 另需 `vouchers/verify#unverify:sale_out` 和 `vouchers/verify#verify:sale_out`；带 `unverify: true` 只另需前者。
- 跨月检查另看发货单日期，以及出库单重新审核时的新日期；行数上限将 `dispatch.lines` 计入。
- 其他单据类型带这三个键返回 400。

### 改单号 {#update-code}

来源为发货单的未审核销售出库单，表头可带 `ccode`，将单号改为给定的值。用于删除旧出库单、重新生成之后沿用旧单号；重新生成时也可以直接[指定单号](#generate-code)。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000124,
 "head": {"ccode": "0000000123"}}
```

- 值是字符串，去首尾空白后 1 到 30 个字符，不含空白和「|」，否则 400（`field` 为 `head.ccode`）。可以只改单号，也可以与其他字段一起改。
- 等于现单号时不改。只给了 `ccode` 且没有别的修改时不调用 U8，直接返回单据（已审核的单据也是 200）。
- 来源不是发货单的单据：400「只有来源为发货单的销售出库单能改单号」。
- 编号规则为完全自动编号：409 `code_auto_only`。「完全手工编号」和「手工改动，重号时自动重取」可以改。
- 单号已被其他销售出库单使用：409 `code_taken`。
- 单号末尾的流水号大于编号历史里已取到的流水号，或找不到对应的编号历史：409 `code_unissued`。末尾不是规定位数的数字，或总长与定长编号规则不同的单号不按流水号检查。
- 已审核：409 `state_mismatch`「单据已审核」。其余拒绝条件同上。
- 保存后在同一事务里回读：单号等于请求且只有本单一张，系统条码里没有原单号，编号历史和行的数量、金额、成本、批号、货位不变；不符回滚并返回 409 `u8_rejected`。
- 预演是 `rollback` 模式。
- U8 已取的流水号不退回，改回旧单号后留下一个断号。

## 删除 {#delete}

删除一张未审核的销售出库单。

```op
POST vouchers/delete
type: sale_out
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000123, "deleted": true}
```

- 只删来源为发货单或库存、且没有发票行指向它的单据；来源为库存的已开票 `409`。
- 来源为库存的单据没有回写；来源为发货单的，U8 删除时退回发货行累计出库数量，红字销售出库退回退货行累计出库数量。
- 有货位记录时，接口先让 U8 清除该单据的货位记录再删除，U8 拒绝 `409 u8_rejected`；只清货位见[取消货位](position-adjust.md#position-clear)。
- 有序列号的单据，接口先让 U8 删除它的序列号，各序列号恢复到保存这张单据之前的状态（出库恢复为在库，红字恢复为已出库），再删除单据。
- 删除不检查审批流状态，由 U8 判断。
- 只读账套按操作编号 `vouchers/delete:sale_out` 开放（红字销售出库同样适用），见[只读账套](../../guide/writes.md#read-only)。
- 通用规则见[删除](../../guide/vouchers.md#delete)。

## 审核与弃审 {#verify}

审核或弃审销售出库单。

```op
POST vouchers/verify
type: sale_out
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

- 已审核的出库单不能再修改（`vouchers/update` 返回 `409` 单据已审核），要改先弃审。
- 扩展自定义项不受审核、弃审影响。
- 只读账套按操作编号 `vouchers/verify#verify:sale_out`、`vouchers/verify#unverify:sale_out` 分别开放，见[只读账套](../../guide/writes.md#read-only)。
- 状态判定和 `409 state_mismatch` 见[审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照发货单生成销售出库单；参照退货单生成红字销售出库单。

```op
POST vouchers/generate
type: sale_out
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000045,
 "lines": [{"source_line_id": 1000046, "quantity": 5, "cwhcode": "W02", "cbatch": "B001"}]}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000124, "code": "0000000124", "source_type": "dispatch", "source_id": 1000045, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 来源须已审核、未关闭。
- 表头 `head` 可选：`ddate`、`cmemo`、`cdefine1`–`cdefine16`、`chdefine1`–`chdefine99`，参照发货单另收 `ccode`（见[指定单号](#generate-code)）。其他表头字段 400。
- `ddate` 须在库存未结账期间（否则 409 `period_closed`；没给时按行新增用登录日期，同样检查）；早于发货单审核日期由 U8 拒绝。
- `cdefineN`、`chdefineN` 按账套列的类型和长度校验，与出库单在同一事务写入并回读。U8 整单生成（见下文）的出库单带有货位记录时不能写表头字段，`409 state_mismatch`；带 `lines` 没有这个限制。
- `lines` 可省略（出全部剩余）；行数上限随桥 `maxLines`（缺省 500），只收下面字段表里的键（含 `cbdefine1`–`cbdefine99`），其他键 400「不能设置字段 x」。
- 来源发货行与新出库行共有的 `cbdefineN` 列由接口在同一事务里复制并回读；`lines[].cbdefineN` 的请求值优先。
- 目标列类型或长度放不下的来源值跳过该列，在响应 `skipped_extras` 中报告，生单正常完成。

| 来源 | `source_type` | `id` | `source_line_id` | 剩余数量 |
| --- | --- | --- | --- | --- |
| 蓝字发货单（缺省） | `dispatch` 或省略 | 发货单主键 | 发货行 `iDLsID` | `iQuantity − isnull(fOutQuantity,0)`；超发见[数量上限](#generate-limit) |
| 退货单（红字发货单），生成红字出库 | `sale_return` | 退货单 `DLID` | 退货行 `iDLsID` | 每行 `abs(iQuantity) − abs(isnull(fOutQuantity,0))`；整张只取未关闭且大于 0 的行 |

<!-- fields generate dispatch -->

<!-- fields generate sale_return -->

每行必填 `source_line_id` 和大于 0 的 `quantity`；红字也填正数，接口写负数。`cwhcode` 最长 10，`cbatch` 最长 60，`cposition` 最长 20。保质期存货指定批号时按结存带日期（[保质期存货](material-out.md#shelf-life)）；该批号有多组日期时另给 `dmadedate`、`dvdate`（须与 `cbatch` 一起给，其他存货给了 `400`）。换过批号的出库单删除后，发货单行仍是原批号，U8 将待出库数量留在替换后的批号上。

- 只处理 `lines` 列出的行；同一发货单的其他行没有库存、缺批号或货位，均不影响。
- 同一 `source_line_id` 可列多次（按仓库、批号或货位拆行），各次数量之和是该发货行的应出数量。（行、仓库、批号、货位、日期）都相同才算重复，`400` 明细行重复。
- 省略 `lines` 时出该发货单剩余的全部行，已关闭的行（`cSCloser` 非空）不出；没有剩余 `409` 没有可出库数量。
- 每个出库仓库生成一张销售出库单。多于一张时响应另有 `ids`（全部新主键，升序，`id` 是第一张）。
- 行不属于该发货单 `400` 明细行不存在；行已关闭 `409 state_mismatch` 明细行已关闭。
- `lines` 列出下列行时 `409 state_mismatch`：没有仓库、存货不管库存（折扣或应税劳务）、成套件的子件、期初发货单上不是库存期初的行、已结算完毕、需要发货检验。需要发货检验的行以检验合格数量为准，请在 U8 客户端参照生成。
- 按行新增不能替来源行补结存的归属：启用出库跟踪入库的存货、从代管仓库出库而发货行没有代管供应商（或反过来）时 `409 state_mismatch`。需求跟踪方式和跟踪号照抄发货行，发货行没有的按普通库存出库。
- 同一发货行拆成多行时，件数按数量累计比例分到各行，合计等于该行应出的件数。
- 不带 `source_type` 时来源必须是蓝字发货单，退货单 `400` 仅支持蓝字发货单；参照退货单生成红字销售出库请用 source_type: sale_return（`field` 为 `source_type`）。

### 出库仓库 {#generate-warehouse}

行上的 `cwhcode` 是这一行的出库仓库，蓝字、红字均可传；省略时用发货行的仓库。

- 与发货行的仓库相同（不分大小写）时总是接受。
- 与发货行不同时须打开库存选项「普通销售类型销售出库单允许修改仓库」（`ST.bCanModifySaleoutWh`），否则 `409 state_mismatch`。
- 仓库不存在 `400`（`field` 为 `lines.<i>.cwhcode`）；已冻结或已停用 `409 state_mismatch`；操作员没有该仓库的数据权限 `403`。
- `cbatch`、`cposition`、`positions`、`serials` 都按出库仓库核对。发货行上的批号带到别的仓库，同样核对可用量；货位不带。
- `cwhcode` 给 `null` 或空串算没给。
- 一个发货行可以分到几个仓库，每个仓库一行，不要求批次或货位管理。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000045,
 "lines": [{"source_line_id": 1000046, "quantity": 3}, {"source_line_id": 1000046, "quantity": 2, "cwhcode": "W02"}]}
```

### 数量上限 {#generate-limit}

带 `lines` 时，同一发货行各次数量之和加上已出库数量，不能超过上限，否则 `409 state_mismatch` 超过可生单数量。上限由顶层字段 `allow_over_dispatch`（布尔，缺省 `false`）决定：

| `allow_over_dispatch` | 上限 |
| --- | --- |
| `false` 或省略 | 发货数量，不看库存选项 |
| `true` | 库存选项「允许超发货单出库」（`ST.bOverDispOut`）打开时，发货数量 ×（1 + 存货档案的出库超额上限 `fOutExcess`，空按 0）；选项关闭时，发货数量 |

- `true` 只限参照发货单并带 `lines`，否则 `400`；用于其他单据类型也是 `400`（`field` 为 `allow_over_dispatch`）。`null` 也是 `400`；组合写入里不能用 `$ref` 给它取值。
- 红字的上限是退货数量（绝对值）。

### 单事务生成与失败

生成在同一个事务里完成，全部核对通过后统一提交，任一步失败即回滚。预演返回的即最终单据。

- 带 `lines`，或发货单已出过一部分、有行已关闭：接口按来源行组装新单，用 U8 组件新增保存。
- 省略 `lines`，且发货单一次都没出过、没有关闭的行：由 U8 整单生成。

整单、按行生成（含红字）均可作为 `transactions` 的一步，例如生成后用 `$ref` 取 `id` 审核；后面的步骤失败时，出库单、来源累计出库、现存量和货位记录一起回滚。跨仓库生成多张时用 `ids[0]`、`ids[1]` 逐张审核。同一组合里不能再修改刚生成的出库单（`400 not_composable`），表头字段、单号、批号、货位请在生成时给出。见[组合写入](../../guide/writes.md#compose-gates)。

| 情形 | 结果 |
| --- | --- |
| 整单生成时任一行不能出库（库存不足、批次存货缺批号等） | `409`（如 `stock_shortage`），不留出库单。改用 `lines` 只出能出的行 |
| 保存后的行与请求的数量、批号、日期或货位不一致，或来源行累计出库不符 | `409 u8_rejected`，不留出库单，来源累计出库不变 |
| 现存量不足 | 库存选项 `ST.bSaleOutCheck` 打开时保存不拒绝，审核时 `409`；关闭时保存就 `409` |
| U8 在调用中自行结束了事务 | `504 outcome_unknown`；先到 U8 核对，请勿直接重发 |

### 指定单号并将单号写入自定义项 {#generate-code}

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000045,
 "head": {"ccode": "0000000123", "ddate": "2026-01-16"}, "code_to_head": ["chdefine5"]}
```

**`head.ccode`**：新出库单用给定的单号，用于删除旧出库单、重新生成时沿用旧单号。格式、编号规则、占用、流水号和条码的规则及错误码同[改单号](#update-code)。

- 只限参照发货单；参照退货单 `400`（`field` 为 `head.ccode`）。带或不带 `lines` 均可。
- 会生成多张销售出库单（多个出库仓库）时 `409 state_mismatch` 发货单会生成多张销售出库单，不能指定单号。`lines` 只有一个出库仓库时可以指定。
- 按行新增时：流水号已取过的单号直接用来保存，不另取流水号。流水号尚未取过的，先按编号规则取一个号，正好等于给定的单号则使用该号，否则 `409 code_unissued`；取过的号在拒绝、回滚和预演后均不退回，留下断号。
- U8 整单生成时先取流水号再改成给定的单号，留下一个断号，失败回滚和预演也不退回；出库单带有货位记录时 `409 state_mismatch`。

**`code_to_head`**：接收最终单号的表头扩展自定义项列表（`chdefine1`–`chdefine99`，1 到 99 个）。写入的是保存后的单号：传入 `ccode` 即为该值，否则为 U8 生成的单号；生成多张时各自写入自身的单号。蓝字、红字都收，可以单独使用，与 `ccode` 无关。接口不认识这些字段的含义。

- 名称无效、重复、同时出现在 `head` 里，或用于其他单据类型：`400`，`field` 指到出错的一项（如 `code_to_head.0`）。
- 列须是账套里有的文本列，否则 `400`；单号超过列宽 `409 state_mismatch`。指定了单号时在调用 U8 之前查，否则在生成之后按真实单号查，不符回滚。
- 与 `head` 里的 `chdefineN` 一样在同一事务里写入并回读，有货位记录的出库单也可以用。

响应的 `code`、幂等重放和预演 `docs` 里的单号均为最终单号；预演的单号不是正式生成时会得到的号，指定了 `ccode` 的除外。

删除旧单和重新生成可以放在同一个 `transactions` 里（弃审 → 删除 → 生成 → 审核），任一步失败旧单不变，见[组合写入](../../guide/writes.md#compose-gates)。

### 批号与货位

调用 U8 之前接口先查，不符 `400` / `409`：

- 存货未启用批次管理却填批号 `400` 存货 X 未启用批次管理，不能填批号 cbatch。
- 出库仓库未启用货位管理却填货位 `400` 仓库 W 未启用货位管理，不能填货位 cposition；货位不存在、不属于该仓库、非末级 `400`。
- 不拆行也可以分到多个货位：行上用 `positions` 代替 `cposition`（[一行分到多个货位](../../guide/vouchers.md#positions)）。同一发货行、同一仓库、同一批号只能写一行，全部货位放进它的 `positions`，否则 `400`。发货行已录入序列号的只能给一个货位，多个 `400`。
- 填 `positions` 或 `cposition` 时，操作员须有该仓库的数据权限（U8 控制货位权限时须另有所填货位的权限），否则 `403`，不查询可用量和货位结存。
- 同一发货行在同一仓库拆成多行时，批次存货每行均须有批号，货位仓每行均须有货位；两项均不管理的不能拆（`400`）。分到不同仓库不受此限。
- 批号在出库仓库的可用量（`iQuantity − fStopQuantity`，冻结行为 0，按自由项、代管供应商和需求跟踪匹配）、货位上该存货的结存（批号取请求的或发货行的）不足 `409 stock_shortage`。同一批号的行合计，包括没填批号、沿用发货行批号的行；合计的行均未填批号且未更换仓库时，由 U8 判断。
- 没给货位时取发货行上的货位（出库仓库与发货行相同时）；货位仓两处都没有时保存不拒绝。

### 红字销售出库（参照退货单）

- 操作员须有退货单的读取权限（功能权限和该单据的数据权限），否则 `403`，且在读取权限通过之前不返回来源单据的任何信息。来源不是退货单 `400`（`field` 为 `source_type`），未审核、已关闭 `409`。
- 省略 `lines` 时应出的是未关闭且剩余为正的退货行，各按剩余数量，其中一行不能生成（如已结算）时整张请求 `409`；一行都没有 `409` 没有可出库数量（调用 U8 之前判，已关闭的行或超出的行不会抵消别的行的剩余）。
- 红字是入库方向，不查现存量、货位结存。批次管理的存货要有批号：缺省取退货行的 `cBatch`，退货行没有批号时须按行给 `cbatch`；缺少 `400`，按行请求的 `field` 为 `lines.<i>.cbatch`，整张请求（没有 `lines`）为 `lines`，消息不含存货编码。该预检只在退货行没有批号时起作用。
- 货位仓不必给货位：没给 `cposition` 时取退货行的货位，退货行没有时与 U8 整单生成一样留空，审核前补上。入到别的仓库时不带货位，请在行上给出。
- 同一仓库拆行时每行均须传 `cbatch`（批次存货）和 `cposition`（货位仓），缺少 `400`，`field` 为 `lines.<i>.cbatch` / `lines.<i>.cposition`。
- 数量可以小于剩余，带货位的行也可以。
- 红字另核对：退货行累计出库数量正好变化本次生成的数量，不符的回滚并 `409`。
- 删除红字出库用 `vouchers/delete`；预演是 `rollback` 模式，返回最终单据。
- 只读账套按操作编号开放：参照发货单 `vouchers/generate:sale_out<-dispatch`，红字出库 `vouchers/generate:sale_out<-sale_return`（请求须写 `source_type: sale_return`），见[只读账套](../../guide/writes.md#read-only)。

参照发货单、退货单生单的行可带序列号 `serials`（个数等于 `quantity`），见[序列号](../../guide/vouchers.md#serials)。通用规则见[参照生单](../../guide/vouchers.md#generate)；发货单见[发货单](../sales/dispatch.md)，退货单见[退货单](../sales/sale-return.md)。

<details markdown="1"><summary>U8 实现</summary>

**表头扩展自定义项的落库核对**

- 表 `rdrecord32_extradefine`（主键 `ID`，对应 `rdrecord32.ID`；表体 `rdrecords32_extradefine` 按 `AutoID`），每张出库单一行。
- 按来源行新增的单据：扩展项随表头 DOM 一起交 `Insert` 保存，请求给出而表头 DOM 没有的列由接口在同一事务里补写；发货单上的列不在账套的扩展关联定义（`voucherextendinfo`）里时不带到出库单，U8 整单生成也不带；修改和整单生成（`MakeOutVouch`）的单据不经 DOM，按下一条写。
- 库存组件 `Update` 成功之后、来源累计数核对之前，接口在同一事务里写入（有行改、没有行插入）并回读：数值列按数值比，`float` 列两侧同一规整（`"1234.50"` 与 `1234.5` 相同）；不符回滚 `409 u8_rejected`。预演同样写入、回读后回滚，`docs` 的表头带这些列。
- 仅修改这些列时，DOM 仅将表头标 `editprop=M`，`Update` 正常调用。
- 校验：`cdefineN` 只收 1–16，`chdefineN` 的 N 是 1–99；文本去首尾空白后最长 120 个字符，数值绝对值不超过 1e12；列须在账套里存在，文本不超过列宽，数值列要能按数值解析且列能表示该值，日期列须为 `yyyy-MM-dd`。
- U8 组件 `Update` 不清除已写的扩展行；审核、弃审不动扩展行；删除出库单后扩展行连带删除。
- 有下游销售发票时只改表头自定义项的 `Update` 不改动 `fSettleQty` 与发票关联。

**无来源新增**

- 走 `USERPCO.VoucherCO`，同其他出库单；`cSource=库存`、业务类型「普通销售」。

**审核、弃审**

- 组件 `USERPCO.VoucherCO` 的 `Verify` / `UnVerify`，状态列 `cHandler`、`dVeriDate`；扩展自定义项（`rdrecord32_extradefine`）不受影响。

**修改的来源累计数核对**

- 保存前先锁来源行读累计数，保存后按每行数量差核对：发货行 `fOutQuantity`、`fOutNum`（来源值为空时只记审计）；扩展自定义项回读。不符回滚 `409 u8_rejected`，U8 已自行提交时 `504 outcome_unknown`。

**单事务生成的细节**

1. 预检来源单据与请求行后，在同一个桥事务里加锁读发货行 `iQuantity`、`fOutQuantity`、`cSCloser` 作基线。
2. 带 `lines`、已出过一部分或有行已关闭时，按来源行组装：存货、单位、项目、订单关联、自由项只取来源行，请求决定数量、仓库、批号、货位和自定义项。
   - 每个出库仓库一张，单价由 `GetUnitCostSrv` 按库存选项 `ST.bAutoPriceSaleOut` 填，再调 `Insert("32")`，不提交。
   - 换批号时按批次属性档案 `AA_BatchProperty` 填批号属性，按出库仓库的结存填日期。
   - 部分出库过的发货单不能用 `MakeOutVouch`：它仍按整行数量生成。
3. 其余情形调 `MakeOutVouch` 整单生成，表头覆盖再经 `Update("32")` 写入。
4. 按来源行组装的核对发货行累计出库数量、出库行与请求一一对应、货位记录、批次属性；整单生成的核对生成数量不多于剩余，红字和修改表头的另核对累计出库数量。全部通过后统一提交（预演在此回滚）。
   - 业务拒绝整笔回滚并返回 409。
   - COM / SQL 内部错误整笔回滚并返回 500 `internal`；U8 自行结束事务时返回 504 `outcome_unknown`。

**红字出库**

- 退货行累计出库数量按绝对值核对；红字另核对见上。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_SaleOut`（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增、生单：单据保存之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 修改：同一事务内先 `Save_Batch(…, "del", …)` 清除整单的序列号，再 `USERPCO.VoucherCO.Update`，然后按新增的办法写回各行最终的序列号（没改的行连同备注、序列号自定义项原样写回），核对各行个数和总数。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。删除与销售出库生单共用 `new:sale_out` 锁。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>

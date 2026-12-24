---
title: 销售出库单
summary: 销售货物出库，通常参照发货单生成；账套未启用销售管理时可无来源录入。
types: sale_out
---

销售出库单记录销售货物出库，登录子系统为库存（`ST`）。已启用销售管理的账套，销售出库单须[参照发货单生成](#generate)；退货单生成红字销售出库也在该节。只用库存管理的账套可以[无来源新增](#create)。

修改规则按来源分类：来源为库存的单据可自由修改；来源为发货单的单据可以改日期、加减数量，并可在同一事务里带改来源发货单的日期和数量、弃审或重新审核（[同一事务改发货单、重新审核](#update-joint)）。已审核的出库单不带 `reverify` 或 `unverify` 不能修改。

取消已指定的货位见[取消货位](position-adjust.md#position-clear)。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

读取一张销售出库单的表头、表体和审核状态。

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
- 扩展表的值覆盖组件返回的同名列；浮点列规整后返回（`float` 列读出 `"1234.5"`）。单据还没有扩展行时这些键不出现。
- 其余结构见[读取](../../guide/vouchers.md#load)。
- 序列号管理的存货每行另带 `serials`，见[序列号](../../guide/vouchers.md#serials)。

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
| 保质期管理的存货 | `409` 存货 X 启用保质期管理，本期不支持无来源销售出库 |
| 货位管理的仓库 | 规则同[其他出库单](other-in-out.md#create) |

- 以上账套闸门在调用 U8 之前检查。
- 修改、删除这类单据的规则见[修改](#update)、[删除](#delete)。
- 行可带序列号 `serials`（个数等于数量，须在该仓库在库），见[序列号](../../guide/vouchers.md#serials)。

## 修改 {#update}

修改未审核的销售出库单（来源为发货单的，带 `reverify` 时也可以是已审核的）。来源为库存的单据可增、改、删行；来源为发货单的单据可以改出库日期、加减已有行的数量、删行，不能新增行。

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
| 发货单 | `update`、`delete`；不能新增行；数量可增可减，至少留一行 | 表头 `ddate`、`cwhcode`（受库存选项 `ST.bCanModifySaleoutWh` 控制）、`cmemo`、`ccode`（[改单号](#update-code)）、`chdefine1`–`chdefine99`、`cdefine1`–`cdefine16`；表体 `iquantity`、`cbmemo`、`cbdefine1`–`cbdefine99`、`cdefine22`–`cdefine37`；另收 `dispatch`、`reverify`、`unverify`（[同一事务改发货单、重新审核](#update-joint)） |
| 其他来源 | 不能修改 | `409` |

- 修改表头仓库 `cwhcode`（不论来源为库存或发货单）统一按库存选项「普通销售类型销售出库单允许修改仓库」（`ST.bCanModifySaleoutWh`）门控（`SaleOutWhRule`）：选项关闭时 `409 state_mismatch` 拒绝；选项开启时仅放行未审核、未记账、无货位 / 序列号 / 批次 / 跟踪记录的单据，按档案校验目标仓库存在、未冻结、未停用且非货位仓，并在同一事务内核对 `rdrecord32.cWhCode` 与旧仓 / 新仓 `CurrentStock.fOutQuantity` 迁移（清空仓库 `400`）。来源为库存的单据不能清空客户、部门；改了客户、部门、销售类型、收发类别时重新检查档案。
- 已审核 `409` 单据已审核（U8 客户端无审核后不弃审修改自定义项的功能或选项，组件实测拒绝修改，原文「该单据已经审核，不能修改」；来源为发货单且未开票的可带 `reverify` 或 `unverify` 先弃审再改；已开票的已审核出库单 U8 弃审亦拒绝，原文「存货…,已生成销售发票」），已记账 `409`。存货 `cinvcode`（`400`「不能修改存货编码，请删除该行后新增」）、来源行关联、单价不能改。改了数量的行，金额按单价 × 数量重算（库存）或按生单时的算法重算（发货单）。
- 已有下游销售发票（`SaleBillVouchs.isaleoutid` 指向本单行）且未审核时：仅修改表头自定义项（`cdefine1`–`cdefine16` 或 `chdefine1`–`chdefine99`，不含其他表头字段、表体行、`ccode`、`dispatch`、`reverify`、`unverify`）允许写入（测试账套实测 U8 组件 `Update` 接受，不改动 `fSettleQty` 与发票关联）；其他任何表头字段（如 `cmemo`、`ddate`、`cwhcode`）、表体修改（含 `cbdefineN`）、改单号、复合修改及删除仍返回 `409 state_mismatch` 单据已有下游单据。
- 来源为发货单：`ddate` 为 `yyyy-MM-dd`，格式不对 `400`（`field` 为 `head.ddate`），新日期或出库单原日期所在月份库存已结账 `409 period_closed`。加数量后发货行累计出库数量超过发货数量、而账套的库存选项「允许超发货单出库」关闭时 `409 over_dispatch`（U8 也拒绝）；选项打开时 U8 照收，发货行累计出库可以大于发货数量。现存量不足不在修改时拒绝，审核时 U8 拒绝（`409 stock_shortage`）。
- 有货位记录的行只能改备注和自定义项；其余规则同其他库存单据。已录入序列号的单据不能修改（`409 state_mismatch`）。
- 扩展自定义项：表头 `chdefine1`–`chdefine99`（`rdrecord32_extradefine`）与表体 `cbdefine1`–`cbdefine99`（`rdrecords32_extradefine`）编号不带前导零，只收来源为发货单的单据（来源为库存的 `400`）；均按 `INFORMATION_SCHEMA` 校验列存在、类型和长度，保存后在同一事务里写入并回读核对，可以只改这些。
- 扩展自定义项的值是字符串（最长 120 个字符，不超过列宽）或有限数字。账套没有该列、类型或范围不符 `400`；空串等于没给（不写、不清空），JSON `null` 不接受；请求里除此之外没有别的修改时 `400` 没有要修改的内容。

### 同一事务改发货单、重新审核 {#update-joint}

来源为发货单的销售出库单修改另收三个键，把出库单的修改和来源发货单的日期、数量变更、弃审和重新审核放进同一个 U8 事务：任何一步被 U8 拒绝，整笔回滚，出库单、发货单（含日期）、现存量、发货行累计出库、订单行累计发货、审核人都不变。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000123,
 "head": {"ddate": "2026-01-15"},
 "lines": [{"op": "update", "line_id": 900000011, "iquantity": 12}],
 "dispatch": {"id": 1000045, "ddate": "2026-01-15", "lines": [{"line_id": 900000021, "iquantity": 12}], "reason": "文本A"},
 "reverify": true}
```

- `dispatch`：`id` 是这张出库单的来源发货单（每一行都挂在这张发货单上，否则 `409 state_mismatch`）；`ddate` 可选，发货单的新日期（`yyyy-MM-dd`，格式不对 `400`，`field` 为 `dispatch.ddate`；等于现日期时不改）；`lines` 可选，1 到 200 行，每行只有 `line_id`（发货单明细主键）和大于 0 的 `iquantity`（改后的发货数量）；`ddate` 和 `lines` 至少给一个（都没有 `400`）；`reason` 可选，同[变更](../../guide/vouchers.md#change)的变更原因。发货单须已审核，按 `vouchers/change` 变更（保持已审核，写变更人），闸门、权限、金额重算同变更。
- 次序：加数量的发货行和发货日期在出库单之前改，减数量的发货行在出库单之后改（U8 不允许发货数量低于已出库数量，也不允许在选项关闭时超发货单出库）；等于现数量的行不改。
- 改发货日期：发货单原日期或新日期所在月份销售管理已结账（`GL_mend.bflag_SA`，该期间没有结账行同样算已结账），或日期不在任何会计期间里，`409 period_closed`（`field` 为 `dispatch.ddate`）。U8 自己不拦（测试账套实测：已审核发货单变更可以把日期改进、改出销售已结账的月份），由本服务在调用 U8 之前拒绝。U8 不要求发货日期与出库日期的先后（出库日期早于、晚于发货日期都收），但出库日期不能早于发货单的**审核日期**（U8 拒绝，`409 u8_rejected`「单据日期早于发货单审核日期」，整笔回滚）；改日期不改发货单的审核日期，所以出库单不能改到发货单审核之前。
- `reverify: true`：出库单已审核时，在同一事务里先弃审、改完再审核，审核人是本次操作员，审核日期是本次登录日期；出库单未审核时照常修改、不审核。不带时已审核的出库单 `409 state_mismatch`。已记账、已开票等闸门照旧。
- `unverify: true`：出库单已审核时，在同一事务里先弃审、改完**不再审核**（提交前核对出库单仍未审核，否则回滚 409），出库单保持未审核，留给仓库重新审核；出库单未审核时照常修改。与 `reverify: true` 不能同时给（`400`，`field` 为 `unverify`）。回滚保证同上：后面任何一步失败，弃审也一起撤销。
- U8 返回失败之前可能已经写了一部分（实测审核时库存不足、超发货单出库时都已写库），由本服务回滚整个事务。U8 在调用里自行结束了事务时 `504 outcome_unknown`，需要人工核对。
- 改出库日期请按新日期登录（发货日期同理）：U8 不要求登录日期与出库单原日期同月（测试账套实测），重新审核的审核日期就是登录日期；跨月检查（`sameMonth`）对带新日期、来源为发货单的销售出库单修改只比新日期与登录日期，不看存的旧日期（按旧日期登录改到别的月，`block` 时 `409 cross_month`）；带 `dispatch.ddate` 时连带的发货单变更同样只比发货单新日期与登录日期。
- 写入策略、只读例外、跨月检查（`sameMonth`）按「单独发这几条请求」判定：带 `dispatch` 时另要 `(dispatch, change)` 放行（只读例外 `vouchers` 的 `change` + `dispatch`），带 `reverify: true` 时另要 `(sale_out, unverify)` 和 `(sale_out, verify)` 放行（只读例外 `verify` + `sale_out`），带 `unverify: true` 时只另要 `(sale_out, unverify)`，主请求和连带的每一条都放行才执行；跨月检查另看发货单的日期、以及出库单审核时的新日期。行数上限把 `dispatch.lines` 算进去。
- 别的单据类型带这三个键 `400`。销售出库单修改一律另锁 `new:sale_out`（与参照发货单生成销售出库串行），带 `dispatch` 时再锁这张发货单。
- 提交前在事务里核对：出库日期、发货日期等于请求、审核后审核人是本次操作员且有审核日期（弃审后两者为空）。已经有一步写过之后，任何一步结束时事务不在了（U8 自行提交或回滚），一律 `504 outcome_unknown`，不报 `409`。`dispatch.lines` 里某行的 `400` 的 `field` 用请求里的原下标。

### 改单号 {#update-code}

来源为发货单的未审核销售出库单，表头可带 `ccode`，把单号改成给定的值。用于删掉旧出库单、重新生成之后沿用旧单号；重新生成时也可以直接[指定单号](#generate-code)。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000124,
 "head": {"ccode": "0000000123"}}
```

- 值是字符串，去首尾空白后 1 到 30 个字符，不含空白和「|」，否则 `400`（`field` 为 `head.ccode`）。可以只改单号，也可以与其他字段一起改。
- 等于现在的单号时不改。只给了这个、没有别的修改时不调用 U8，直接返回单据（已审核的单据也是 `200`）。
- 来源不是发货单（如来源为库存）的单据：`400` 只有来源为发货单的销售出库单能改单号。
- 编号规则为完全自动编号：`409 code_auto_only`。完全手工编号和「手工改动，重号时自动重取」可以改。
- 单号已被其他销售出库单使用：`409 code_taken`。保存前在事务里加锁再查一次。
- 单号末尾的流水号（编号规则的流水号位数）大于编号历史里已取到的流水号，或找不到对应的编号历史：`409 code_unissued`，以免以后自动编号重号。末尾不是该位数数字，或总长与定长编号规则不同的单号（自动编号不会取到）不按流水号检查。
- 已审核：`409 state_mismatch` 单据已审核。其余拒绝条件同上。
- 保存后在同一事务里回读，不符回滚 `409 u8_rejected`：单号等于请求；系统条码（表头 `csysbarcode`、表体 `cbsysbarcode`）里没有原单号那一段；单号只有本单一张；编号历史没有变；只改条码的行数量、金额、成本、批号、货位没有变。预演是 `rollback` 模式。
- 重新生成时 U8 已取的流水号不退回，改回旧单号后留下一个断号。
- 已在测试账套实测，见 [U8 行为说明](../../u8-notes.md)「改单号」。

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
- 来源为库存的没有发货单回写；来源为发货单的，发货行累计出库数量由 U8 删除组件退回。红字销售出库同理，退回退货行累计出库数量。
- 有货位记录时，接口先让 U8 清除该单据的货位记录再删除，U8 拒绝 `409 u8_rejected`；只清货位见[取消货位](position-adjust.md#position-clear)。
- 有序列号的单据，接口先让 U8 删除它的序列号（退回在库），再删除单据。
- 删除与销售出库生单共用 `new:sale_out` 锁，串行执行。通用规则见[删除](../../guide/vouchers.md#delete)。
- 只读账套：只读例外 `{"type": "vouchers", "op": "delete", "voucher": "sale_out"}`（`operators` 或 `callers`）开放删除和预演（红字销售出库同样放行），不由审核、修改的例外连带开放；桥不查审批流状态，交给 U8。见[只读账套](../../guide/writes.md#read-only)。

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
- 只读账套：只读例外 `{"type": "vouchers", "op": "verify", "voucher": "sale_out"}`（`operators` 或 `callers`）同时开放审核和弃审，不连带开放修改和删除（另配 `"op": "update"`、`"op": "delete"`）。见[只读账套](../../guide/writes.md#read-only)。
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
 "lines": [{"source_line_id": 1000046, "quantity": 5, "cbatch": "B001"}]}
```

```json 响应
{"ok": true, "type": "sale_out", "id": 1000124, "code": "0000000124", "source_type": "dispatch", "source_id": 1000045, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

来源须已审核、未关闭。表头 `head` 可选，支持 `ddate`（单据日期，须在未结账库存期间，否则 `409 period_closed`；早于发货单审核日期由 U8 拒绝）、`cmemo`、`cdefine1`–`cdefine16` 及表头扩展自定义项 `chdefine1`–`chdefine99`（调 U8 前按列目录校验 `cdefineN` 与 `chdefineN` 的日期 / 数值 / 文本类型与长度，在同一个事务里随出库单写入并按列类型回读核对，有货位记录的出库单不支持表头 DOM 覆盖，其余表头字段 `400`）。参照发货单时 `head` 另收 `ccode`，`code_to_head` 把最终单号写进表头扩展自定义项，见[指定单号](#generate-code)。`lines` 可省略（整张剩余）；带了的行数上限随桥 `maxLines`（缺省 500），只收下面字段表里的键（含 `cbdefine1`–`cbdefine99`），其他键 `400` 不能设置字段 x。测试通道实测 U8 客户端「参照发货」（`MakeOutVouch`）自身即将发货单行扩展自定义项带入销售出库单，接口据此在同一事务里把来源发货行 `DispatchLists_extradefine` 与 `rdrecords32_extradefine` 共有的 `cbdefineN` 列按目标列类型与长度 / 范围校验后复制到新出库行（不写死列含义），调用方可在 `lines[].cbdefineN` 中显式覆盖（请求值优先），并逐项回读核对；某来源列因目标列类型或长度放不下该值时跳过该列并在响应 `skipped_extras` 中报告，不阻塞整笔生单。

| 来源 | `source_type` | `id` | `source_line_id` | 剩余数量 |
| --- | --- | --- | --- | --- |
| 蓝字发货单（缺省） | `dispatch` 或省略 | 发货单主键 | 发货行 `iDLsID` | 整张：`sum(iQuantity − isnull(fOutQuantity,0)) > 0`；按行：`iQuantity − isnull(fOutQuantity,0)` |
| 退货单（红字发货单），生成红字出库 | `sale_return` | 退货单 `DLID` | 退货行 `iDLsID` | 整张：`sum(abs(iQuantity) − abs(isnull(fOutQuantity,0))) > 0`；按行：`abs(iQuantity) − abs(isnull(fOutQuantity,0))` |

<!-- fields generate dispatch -->

<!-- fields generate sale_return -->

每行必填 `source_line_id` 和大于 0 的 `quantity`；红字也填正数，接口写负数。`cbatch` 最长 60，`cposition` 最长 20。

- 同一 `source_line_id` 可列多次（按批号或货位拆行），各次数量之和是该发货行的应出数量。（行、批号、货位）都相同才算重复，`400` 明细行重复；该判断在读取发货单之后，发货单不存在、未审核先返回 `404` / `409`。
- 省略 `lines` 一次生成该发货单剩余的全部行，没有剩余 `409` 没有可出库数量。已关闭的发货行（`cSCloser` 非空）整单生成时不出，`lines` 列出它 `409 state_mismatch` 明细行已关闭。行不属于该发货单 `400` 明细行不存在。
- 仓库不能改，跟发货行；要换仓库请在发货单生单时写行上的 `cwhcode`。
- 跨仓库时一张发货单生成多张销售出库，响应另有 `ids`（保留下来的全部新主键，升序，`id` 是第一张）。
- 不带 `source_type` 时来源必须是蓝字发货单，退货单 `400` 仅支持蓝字发货单；参照退货单生成红字销售出库请用 source_type: sale_return（`field` 为 `source_type`）。

### 单事务生成与失败

生成在同一个事务里完成：先让 U8 整单生成，再在同一事务里把多出的数量、行改回应出数量并写入批号 / 货位，全部核对通过后统一提交；任一步失败直接回滚，不留半状态。预演同样覆盖修整和批号 / 货位后的最终单据。

整单、按行生成（含红字）都可以作为 `transactions` 的一步，例如生成后用 `$ref` 取 `id` 审核；后面的步骤失败时，出库单、来源累计出库、现存量和货位记录一起回滚。跨仓库生成多张时用 `ids[0]`、`ids[1]` 逐张审核。同一组合里不能再修改刚生成的出库单（`400 not_composable`），表头字段、单号、批号、货位请在生成时给出。见[组合写入](../../guide/writes.md#compose-gates)。

| 情形 | 结果 |
| --- | --- |
| 第一步总是出整张发货单的剩余全部行，任一未出完的行不能整行出库（库存不足、货位仓缺货位、批次存货缺批号） | 整个请求 `409` 并回滚（如 `stock_shortage`，消息里可能是未列出的另一行的存货）。先在 U8 处理那一行，或在 U8 客户端出库 |
| 修整或批号 / 货位失败（含带 `lines` 时生成不足请求数量、要改数量的出库单有货位记录） | 整笔事务回滚，`409 u8_rejected`（消息说明具体原因），不留出库单、来源累计出库不变 |
| U8 在调用中自行结束了事务 | `504 outcome_unknown`；先到 U8 核对，不要直接重发 |

### 指定单号、把单号写进自定义项 {#generate-code}

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_out", "id": 1000045,
 "head": {"ccode": "0000000123", "ddate": "2026-01-16"}, "code_to_head": ["chdefine5"]}
```

**`head.ccode`**：生成后在同一事务里把单号改成给定的值，用于删掉旧出库单、重新生成时沿用旧单号。格式、编号规则、占用、流水号和条码的规则及错误码同[改单号](#update-code)。

- 只限参照发货单；参照退货单 `400`（`field` 为 `head.ccode`）。带不带 `lines` 都可以。
- 发货单会生成多张销售出库单（跨仓库）时 `409 state_mismatch` 发货单会生成多张销售出库单，不能指定单号，整笔回滚。`lines` 只留一个仓库的行时只保留一张，可以指定。
- 出库单带有货位记录时，同其他表头字段一样 `409 state_mismatch`。
- U8 生成时取的流水号已经用掉，留下一个断号；失败回滚和预演也不退回。生成的单号正好等于给定的单号时不改。

**`code_to_head`**：接收最终单号的表头扩展自定义项列表（`chdefine1`–`chdefine99`，1 到 99 个）。写入的是保存后的单号：给了 `ccode` 就是它，否则是 U8 生成的单号；生成多张时各写自己的单号。蓝字、红字都收，可以单独使用，与 `ccode` 无关。接口不认识这些字段的含义。

- 名称不对、重复、同时出现在 `head` 里，或用于其他单据类型：`400`，`field` 指到出错的一项（如 `code_to_head.0`）。
- 列须是账套里有的文本列，否则 `400`；单号超过列宽 `409 state_mismatch`。指定了单号时在调用 U8 之前查，否则在生成之后按真实单号查，不符回滚。
- 与 `head` 里的 `chdefineN` 一样在同一事务里写入并回读，有货位记录的出库单也可以用。

响应的 `code`、幂等重放和预演 `docs` 里的单号都是最终单号；预演的单号不是正式生成时会得到的号，指定了 `ccode` 的除外。

删除旧单和重新生成可以放在同一个 `transactions` 里（弃审 → 删除 → 生成 → 审核），任一步失败旧单不变，见[组合写入](../../guide/writes.md#compose-gates)。

### 批号与货位

调用 U8 之前接口先查，不符 `400` / `409`：

- 存货未启用批次管理却填批号 `400` 存货 X 未启用批次管理，不能填批号 cbatch；保质期管理的存货填批号 `409`（暂不支持）。
- 仓库未启用货位管理却填货位 `400` 仓库 W 未启用货位管理，不能填货位 cposition；货位不存在、不属于该仓库、非末级 `400`。
- 拆行时批次存货每次都要有批号，货位仓每次都要有货位；两样都不管理的存货不能拆（`400`）。
- 批号在该仓库的可用量（`iQuantity − fStopQuantity`，冻结行为 0，按自由项匹配）、货位上该存货的结存（批号取请求的或发货行的）不足 `409 stock_shortage`（多行合计）。
- U8 生成时已带出货位记录的出库单又要改批号或货位时拒绝（409 回滚）。

### 红字销售出库（参照退货单）

- 操作员须有退货单的读取权限（功能权限和该单据的数据权限），否则 `403`，且在读取权限通过之前不返回来源单据的任何信息。来源不是退货单 `400`（`field` 为 `source_type`），未审核、已关闭 `409`。
- 省略 `lines` 时应出的是未关闭且剩余为正的退货行，各按剩余数量；一行都没有 `409` 没有可出库数量（调用 U8 之前判，已关闭的行或超出的行不会抵消别的行的剩余）。
- 红字是入库方向，不查现存量、货位结存。批次管理的存货要有批号：缺省取退货行的 `cBatch`，退货行没有批号时须按行给 `cbatch`；缺少 `400`，按行请求的 `field` 为 `lines.<i>.cbatch`，整张请求（没有 `lines`）为 `lines`，消息不含存货编码。该预检只在退货行没有批号时起作用。
- 货位仓不必给货位：U8 生成出库单时自己带出货位（取原出库的货位）。`cposition` 可选，给了就在数量调整之后改到该末级货位。
- 出库单已带出货位记录时只支持单行、数量不变、不换批号地改货位，其他情形（拆行、改批号、需要把数量改小）`409` 请在 U8 客户端处理并回滚。
- 拆行时每个拆分项都要给 `cbatch`（批次存货）和 `cposition`（货位仓），缺少 `400`，`field` 为 `lines.<i>.cbatch` / `lines.<i>.cposition`。
- 红字另核对：U8 生成的每一行数量方向都与退货单一致，每个应出行都生成到应出数量（省略 `lines` 也一样），退货行累计出库数量正好比生成前多出本次生成的数量；不符的回滚并 `409`。
- 删除红字出库用 `vouchers/delete`；预演是 `rollback` 模式，覆盖修整与批号 / 货位后的最终结果。
- 只读账套：参照退货单生成红字出库只由只读例外 `{"type": "vouchers", "op": "generate_return", "voucher": "sale_out"}` 开放（请求须写 `source_type: sale_return`）；`"op": "generate"` 的项只开放参照发货单。见[只读账套](../../guide/writes.md#read-only)。

生单（含参照发货单、退货单）的行不收序列号，须在 U8 客户端补录后才能审核。通用规则见[参照生单](../../guide/vouchers.md#generate)；发货单见[发货单](../sales/dispatch.md)，退货单见[退货单](../sales/sale-return.md)。

<details markdown="1"><summary>U8 实现</summary>

**表头扩展自定义项的落库核对**

- 表 `rdrecord32_extradefine`（主键 `ID`，对应 `rdrecord32.ID`；表体 `rdrecords32_extradefine` 按 `AutoID`），每张出库单一行。扩展项不进 U8 组件的 DOM。
- 库存组件 `Update` 成功之后、来源累计数核对之前，接口在同一事务里写入（有行改、没有行插入）并回读：数值列按数值比，`float` 列两侧同一规整（`"1234.50"` 与 `1234.5` 相同）；不符回滚 `409 u8_rejected`。预演同样写入、回读后回滚，`docs` 的表头带这些列。
- 只改这些列时，DOM 只把表头标 `editprop=M`，`Update` 照常调用。
- 校验：`cdefineN` 只收 1–16，`chdefineN` 的 N 是 1–99；文本去首尾空白后最长 120 个字符，数值绝对值不超过 1e12；列须在账套里存在，文本不超过列宽，数值列要能按数值解析且列能表示该值，日期列要是 `yyyy-MM-dd`。
- U8 组件 `Update` 不清掉已写的扩展行；未审核且已有下游销售发票关联（`SaleBillVouchs.isaleoutid`）时实测 `Update` 接受仅改表头 `cdefine1`–`cdefine16` / `chdefineN` 且不改动 `fSettleQty` 与发票关联；已审核单据 U8 无审核后修改自定义项的功能或选项，实测 `Update` 一律拒绝（「该单据已经审核，不能修改」）；审核、弃审不动扩展行；删除出库单后扩展行连带删除。

**无来源新增**

- 走 `USERPCO.VoucherCO`，同其他出库单；`cSource=库存`、业务类型「普通销售」。
- 修改销售出库单（来源为库存或发货单）换仓库统一由 `SaleOutWhRule` 遵循库存选项 `ST.bCanModifySaleoutWh`：关闭时 409 拒绝；开启时仅放行无货位 / 序列号 / 批次 / 跟踪记录的单据，按档案校验目标仓存在、未冻结、未停用且非货位仓，并在同一事务内验证 `rdrecord32.cWhCode` 与旧仓 / 新仓 `CurrentStock.fOutQuantity` 迁移。

**审核、弃审**

- 组件 `USERPCO.VoucherCO` 的 `Verify` / `UnVerify`，状态列 `cHandler`、`dVeriDate`；扩展自定义项（`rdrecord32_extradefine`）不受影响。

**修改的来源累计数核对**

- 保存前先锁来源行读累计数，保存后按每行数量差核对：发货行 `fOutQuantity`、`fOutNum`（来源值为空时只记审计）；扩展自定义项回读。不符回滚 `409 u8_rejected`，U8 已自行提交时 `504 outcome_unknown`。

**单事务生成的细节**

1. 预检来源单据与请求行后，在同一个桥事务里先以 `UPDLOCK` 读发货行 `iQuantity`、`fOutQuantity`、`cSCloser` 作基线并取 `max(ID)` 作 `Floor`（已关闭的行不算应出），再调用 `MakeOutVouch` 整单生成（同一连接传给 `cnnFrom`，`@@TRANCOUNT` 保持 1，不提交）。
2. 在同一事务内按发货行比较生成数量与应出数量（带 `lines` 为请求数量，不带为该行剩余数量），多出时在请求连接上用 `SET NO_BROWSETABLE OFF` 与客户端可更新游标（`adLockBatchOptimistic`）从视图构造与 `Load` 同结构的 DOM（含 `ava*`/`taskguid` 计算列与 `voucherextendinfo` 扩展列，扩展表存在但缺关联定义或未实测类型均以 409 `state_mismatch` 拒绝，避免另开连接的 `USERPCO.Load` 互锁），调 `Update("32")` 改为应出数量（辅数量按换算率、有单位成本时金额按数量重算）、不要的行标 `editprop=D`、一行都不要的整张 `Delete`（有货位记录时先 `ClearPosition` 再 `bList=true`，并在同一事务内核对 `InvPositionSum` 回退与 `CurrentStock` 无漂移）；核对发货行累计出库数量等于生成前加应出数量。不带 `lines` 时这一步通常无动作；部分出库过的发货单 U8 会按原剩余数量整份再出，接口在同一事务内改回真实剩余。
3. 出库行的批号、货位与请求一致则不改；否则仍在同一事务内按同样方式装载 DOM 并调 `Update("32")`：该发货行的第 1 行改为请求的第 1 次（数量、批号、货位；换批号时清掉批次属性和生产 / 失效日期等随批号的列，再按批次属性档案 `AA_BatchProperty` 填新批号属性；应发数量、应发件数随之改），多出的次数复制该行追加（同一 `iDLsID`），多余的行删掉；货位记录（`InvPosition`）由 U8 保存时写。核对发货行累计出库数量、每个发货行的出库行与请求一一对上、带货位的行都有货位记录、指定批号的行批次属性与档案一致，全部通过后统一提交（预演在此回滚并预览最终保留的单据）；业务拒绝整笔回滚并返回 409，修整或批号阶段若发生意外的 COM / SQL 内部错误同样整笔回滚并返回 500 `internal`（U8 自行结束事务时返回 504 `outcome_unknown`）。

**红字出库**

- 退货行累计出库数量按绝对值核对；红字另核对见上。

**序列号**

- 读取：按单据主键查序列号明细表 `ST_SNDetail_SaleOut`（`iVouchID` 表头主键、`iVouchsID` 表体主键），按 `iVouchsID` 并到各行。
- 新增：`USERPCO.VoucherCO.Insert` 之后、提交之前，同一连接同一事务调序列号组件 `UFSTSNCO.clsUFSTSNCO`：`Init`，`Load(bAddew=true)` 取 U8 按数量排好的空行，填 `cinvsn`，`Save(bSelfTran=false)`；再回读明细行数。不直接写 `ST_SNDetail_*` / `ST_SNState`。
- 删除：单据有序列号明细时，先 `Save_Batch(…, "del", …)` 再 `Delete`（否则 `Delete` 卡在模态界面）。详见 [U8 行为说明](../../u8-notes.md)「序列号」。

</details>

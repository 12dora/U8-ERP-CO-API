---
title: 生产订单
summary: 按订单行下达生产，U8 按标准 BOM 展开子件；支持新增、修改、审核、关闭和参照销售订单生成。
types: production_order
---

生产订单（`production_order`）由订单行和每行的子件组成。`id` 是 `MoId`，行主键 `line_id` 是 `MoDId`。材料出库和产成品入库参照它生成，见[材料出库单](../stock/material-out.md)、[产成品入库单](../stock/product-in.md)。

读取、列表和关闭登录 U8 子系统 `SA`，审核、新增、修改、删除登录 `MO`。U8 生产制造服务（`U8MPool`）没在运行时，写入返回 503 `u8_unavailable`。

修改子件数量和替代料的两条路径（`allocations`、`components`）默认关闭，见[写入开关](../../guide/writes.md#enable-writes)。

## 读取 {#load}

按 `MoId` 读取生产订单，含子件分配。

```op
POST vouchers/load
type: production_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "code": "0000000300",
 "head": {"MoCode": "0000000300"},
 "lines": [{"MoDId": "1000301", "InvCode": "I0100", "Qty": "10", "Status": "3"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15 10:30:00", "closed": false},
 "allocations": [{"InvCode": "I0001", "Qty": "20", "substitutes": []}]}
```

| 键 | 说明 |
| --- | --- |
| `state` | `verified` 表示全部明细行都已审核；另有 `closed`、`verifier`、`verified_at` |
| `allocations` | 子件分配，超过 500 行时只返回前 500 行并带 `allocations_truncated: true` |
| `allocations[].substitutes` | 替代料，没有为空数组；每项 `sequence`（优先级）、`inv_code`（替代存货）、`factor`（替代系数）、`replace_flag`、`eff_begin`、`eff_end`（`yyyy-MM-dd`）；表体自定义项有值时另有 `defines`（键 `define22`…`define37`，形状同[物料清单](bom.md#load)的 `substitutes`） |

- 字段权限：子件的存货 `InvCode` 无权查看时，替代料的 `inv_code` 一并为 null；`Define22`–`37` 对应 `define22`–`37`；系数、日期、是否替换不遮。
- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出生产订单表头。

```op
POST vouchers/list
type: production_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "filter": {"verified": true}, "limit": 100}
```

```json 响应
{"ok": true, "type": "production_order",
 "items": [{"id": 1000300, "code": "0000000300", "doc_date": "2026-01-15", "verified": true, "closed": false}],
 "next": null, "watermark": "0000000000a1b2c3"}
```

- 过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

新增一张未审核的标准生产订单，U8 按存货在开工日期有效的标准 BOM 自动展开子件。

```op
POST vouchers/create
type: production_order
```

<!-- fields create -->

字段名不分大小写，不在名单的 400「不能设置字段 x」。

| 位置 | 字段 | 规则 |
| --- | --- | --- |
| 表头 | `mo_code` | 最长 30，省略则 U8 按单据编号规则（MO21）自动编号；已存在 409 `state_mismatch`「生产订单号已存在：x」。单号叫 `mo_code` 是因为 `code` 在全局禁写名单里 |
| 表头 | `remark` | 最长 255。作各行备注 `DRemark` 的缺省 |
| 表体 | `inv_code` | 存货存在、是自制件、在开工日期未停用，否则 400 |
| 表体 | `qty` | 大于 0、不超过 1000000000000、最多 6 位小数的 JSON 数；另按账套存货数量小数位检查，多出的小数 400「第 n 行：qty 最多 d 位小数（U8 存货数量小数位）」 |
| 表体 | `start_date`、`due_date` | `yyyy-MM-dd`（不早于 1753-01-01）。完工早于开工 400「due_date 不能早于 start_date」 |
| 表体 | `mo_type` | 生产订单类别编码，不存在 400 |
| 表体 | `dept_code` | 生产部门，存在且是末级部门，否则 400 |
| 表体 | `wh_code` | 预入仓库，存在且未停用（400） |
| 表体 | `remark` | 最长 255，覆盖表头 `remark` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order",
 "head": {"remark": "示例"},
 "lines": [{"inv_code": "I0100", "qty": 10, "start_date": "2026-01-15", "due_date": "2026-01-25",
            "mo_type": "01", "dept_code": "D901", "wh_code": "W01"}]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "code": "0000000300",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 2,
 "details": [{"line_id": 1000301, "sort_seq": 1, "inv_code": "I0100", "qty": "10", "status": "2", "allocates": 2}]}
```

- 表体 1 到 50 行，订单类别固定「标准」，不收销售订单关联；ATO 模型存货 U8 拒绝，用[参照生单](#generate)。
- 不送子件，U8 按标准 BOM 展开用料（数量为基本用量分子 / 分母 × `qty`）；存货没有有效的标准 BOM 时照样保存、不展开，该行 `allocates` 为 0，响应带 `warnings`。
- 编码类字段和备注去首尾空白后不能含控制字符（制表符、零宽字符等；全角空格照收）。
- 响应另给 `allocates`（全部行的子件行数）、`details`（每行 `line_id`、`sort_seq`、`inv_code`、`qty`、`status`、`allocates`）、`warnings`；新订单行未审核。
- 功能权限生产订单输入卡片「增加」`MO02001N`（403）；每行的存货、部门、仓库须在数据权限内（403）。可带 `Idempotency-Key`，见[幂等](../../guide/writes.md#idempotency)。

结果错误：

| 情形 | 错误 |
| --- | --- |
| U8 拒绝（`InvokeApi` 返回 false） | 409 `u8_rejected`，原文取第一行（去掉 .NET 异常类型名和堆栈） |
| 生产制造服务没起 | 503 `u8_unavailable` |
| 调用中途异常或 IPC 错误，或 U8 返回成功却没有 `MoId`，而回读对不上 | 504 `outcome_unknown`；不要重投，先按列表核对 |

通用规则见[新增](../../guide/vouchers.md#create)。

## 参照生单（来源：销售订单，ATO 模型） {#generate}

参照已审核销售订单中存货为 ATO 模型的行，生成生产订单。非 ATO 存货用[新增](#create)。

```op
POST vouchers/generate
type: production_order
```

<!-- params -->

<!-- fields generate sale_order -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000400,
 "head": {"mo_type": "01"},
 "lines": [{"source_line_id": 1000401, "quantity": 10, "dept_code": "D901"}]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000302, "code": "0000000302", "source_type": "sale_order", "source_id": 1000400,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 3,
 "details": [{"line_id": 1000303, "sort_seq": 1, "inv_code": "I0100", "qty": "10", "status": "2", "allocates": 3,
              "source_line_id": 1000401}]}
```

| 项 | 规则 |
| --- | --- |
| 来源 | `id` 是销售订单主键；来源须已审核、未关闭；只收存货为 ATO 模型的行 |
| `lines` | 行数上限随桥 `maxLines`（缺省 500），`source_line_id` 是订单行 `iSOsID`，只收 `source_line_id`、`quantity`、`dept_code`（缺省取 U8 的生产部门缺省值） |
| 剩余数量 | U8 参照生单列表的可生单数量：订单行数量扣除已保留、已生产和已下达的数量；超过 409「超过可生单数量」 |
| `head` | `mo_type` 必填（生产订单类别编码，最长 2）；`mo_code`（最长 30）；`remark`（缺省取各销售订单行备注） |
| `mo_code` | 与 U8 生产订单（MO21）单据编号设置一致：完全自动编号时不能指定（400「该账套生产订单号为自动编号，不能指定 mo_code」），完全手工编号时必须指定（400「该账套生产订单号为手工编号，必须指定 mo_code」），其余可省；已存在 409「生产订单号已存在：x」 |

- 全部行生成一张生产订单。选配过的行按选配结果展开子件，未选配的按标准物料清单；U8 写来自订单标记、需求跟踪、已生产量和 ATO 净需求。
- 生产制造选项「允许超计划下达」打开时，与 U8 界面一样不按可生单数量拦，已全部下达的行也可再生成。
- 功能权限「生产订单生成」的保存 `MO05001M`；存货和生产部门在数据权限内（403）。销售订单行不在 U8 的生产订单生成列表里时，受数据权限控制的操作员 403（销售部门、生产订单类别、工厂），否则 409。
- 响应的 `details` 每行另有 `source_line_id`、`cust_bom`。全部生成但 U8 后续步骤异常时 200 并带 `warnings`。
- U8 逐行提交：一行都没生成时按 U8 的原因 409（数据权限 403）；调用异常、只生成了部分行或回读对不上时 504 `outcome_unknown`（消息列出已生成的生产订单号和 `MoDId`），不要重发，先用[列表](#list)核对。通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改生产订单行的数量、完工日期、备注和文本型自定义项。

```op
POST vouchers/update
type: production_order
off: partial
```

<!-- fields update -->

| 项 | 规则 |
| --- | --- |
| `head` | 只收 `remark`（最长 255）；表头 `remark` 写到本次没有单独给 `remark` 的每一行 |
| `lines` | 0 到 50 行，`op` 只能是 `update`（`add`、`delete` 400「生产订单修改暂不能新增行 / 删除行」），按 `line_id`（`MoDId`）定位，不是本单的行 400「明细行不存在」 |
| `qty` | 大于 0，小数位不超过账套存货数量小数位 |
| `due_date` | `yyyy-MM-dd`，不早于开工日期；有产出品子件的行 409（U8 重建子件时不重算产出品需求日期） |
| `remark`、自定义项 | `remark` 最长 255；文本型表体自定义项 `define22`–`define25`（最长 60）和 `define28`–`define33`（最长 120）。都不能送空串（U8 不写空值，400）；只带 `null` 的行、只有 `null` 的表头按无改动 400 |
| 不可改 | `start_date` 一律 400「暂不支持修改开工日期（U8 重建子件时不重算需求日期）」；`inv_code` 只能送当前值，换存货 400 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300,
 "lines": [{"op": "update", "line_id": 1000301, "qty": 20, "due_date": "2026-01-30"}]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "code": "0000000300",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 2, "changed": 1,
 "details": [{"line_id": 1000301, "sort_seq": 1, "inv_code": "I0100", "qty": "20", "status": "2", "allocates": 2}]}
```

拒绝条件（409，除注明外为 `state_mismatch`）：

| 情形 | 消息 |
| --- | --- |
| 任一行已关闭 | 「生产订单已关闭，请先打开再修改」（先用 `vouchers/close` 的 `open`）；其他非未审核、已审核状态同样 409 |
| 集合生产订单 | 409 |
| 受审批流控制 | 409 `workflow_enabled` |
| 已报检，或已被产成品入库引用 | 409 |
| 已领料且改后需求少于已领数量 | 「第 n 行子件 X 已领 a，改后需求 b 少于已领数量，不能修改」；出库行存货与子件不同（替代料出库）同样 409 |
| 子件被其他单据或计划引用 | 「生产订单子件已被其他单据或计划引用，不能修改（表名）」，如分段损耗、缺料明细、领料申请、调拨申请、配比出库、材料出库历史、报废、MRP / 计划、下级订单 |
| 同一行上行号、存货都相同的两个子件 | 409 |
| 子件有 U8 修改接口不能保留的设置 | 「子件有 U8 修改接口不能保留的设置（列名），不能修改」，如母件损耗率、偏置期、质检、成本在制关联、需求跟踪、工厂、各种累计量和标志、成本项、由替代料生成的子件，以及结束需求日期不等于开始需求日期 |

- 已审核的订单按 U8 客户端「变更」直接修改，不弃审，改后仍为已审核。请求值与现值完全相同时不调用 U8，`changed` 为 0。
- U8 修改会换新全部子件的 `AllocateId`；响应 `changed` 是本次改动的行数（含只改了替代料的行）。
- 功能权限生产订单输入卡片「修改」`MO02001M`；每行的存货、部门、仓库须在数据权限内（403）。
- 保存后接口回读核对行、数量、日期、备注、自定义项和每行子件，不符 504 `outcome_unknown`，请到 U8 客户端核对用料，不要重投；U8 报错且数据未变时 409 `u8_rejected`（原文第一行），生产制造服务未启动 503 `u8_unavailable`。通用规则见[修改](../../guide/vouchers.md#update)。

改了数量的行，子件数量按 U8 的用量算法重算：

| 项 | 规则 |
| --- | --- |
| 系数 | `1 + 子件损耗率/100`；变动用量且非返工订单时再除以 `1 − 母件损耗率/100` |
| 子件数量 | 变动用量 = 新行数量 × 基本用量分子 / 分母 × 系数；固定用量不随行数量变；按存货数量小数位四舍五入。手工调过数量的子件同样重算；没改数量的行子件原样重送 |
| 辅计量 | 有换算率的子件按辅用量计算，件数 = 未舍入数量 / 换算率（按件数小数位）。主用量须等于辅用量 × 换算率，或等于其按存货数量小数位四舍五入的值 |
| 拒绝 | 只等于舍入值时，U8 按存货的「BOM 展开单位」走主计量或辅计量算法，接口读不到该设置，两条都算，新数量和件数都相同才修改，否则 409「按主计量和辅计量算出的新数量不同（取决于存货的 BOM 展开单位）」；两者都不等 409「辅计量用量与主用量不一致」；有换算率却没有辅用量、母件损耗率不小于 100 的子件也 409 |

### 替代料（allocations，默认关闭） {#allocations}

行上可带 `allocations`（1 到 200 项）改子件的替代料。带了 `allocations` 的请求（含预演）默认关闭，只对测试账套开放：开关未开 403 `feature_disabled`，账套不在名单 403 `test_account_only`，见[写入开关](../../guide/writes.md#enable-writes)。

| 项 | 规则 |
| --- | --- |
| 定位 | 每项 `sort_seq`（子件行号）、`inv_code`（子件存货）定位本行的一个子件。对不上子件，或同一行有行号、存货都相同的两个子件，409 `state_mismatch`；同一行里同一子件列两次 400 |
| `substitutes` | 该子件的目标替代料：整组替换现有的，空数组清空；没列出的子件、没带 `allocations` 的行保留现有替代料。只带 `allocations` 的行也算修改 |
| 替代料字段 | `inv_code` 必填；`sequence` 1 到 10000 缺省 1；`factor` 大于 0、最多 6 位小数，缺省 1；`replace_flag` 缺省 false；`eff_begin` / `eff_end` 为 `yyyy-MM-dd`、不能倒置，没给的写空；每个子件最多 50 项、存货不重复；存货须存在、允许做 BOM 子件、未停用、有不带自由项的物料，不能是该子件本身或行上的母件，否则 400 |
| `defines` | `define22`–`define37`：22–25 文本最长 60，28–33 文本最长 120，26 / 27 数，34 / 35 整数，36 / 37 为 `yyyy-MM-dd` 或 `yyyy-MM-dd HH:mm:ss`；没给的为空；日期不早于 1753-01-01 |

- 只改替代料（行字段都与现值相同）时不调用 U8 的修改接口，子件 `AllocateId` 不变。
- 响应另给 `allocations`（回读的值：`line_id`、`allocate_id`、`sort_seq`、`inv_code`、`substitutes`）。

### 子件增删改（components，默认关闭） {#components}

行上带 `components` 时，整个请求改走 U8 生产订单卡片子件页同一套组件，可改、增、删子件。带了 `components` 的请求（含预演）默认关闭，只对测试账套开放，错误同上，见[写入开关](../../guide/writes.md#enable-writes)。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300,
 "lines": [{"op": "update", "line_id": 1000301,
            "components": [{"op": "update", "allocate_id": 1000351, "qty": 22}]}]}
```

| 项 | 规则 |
| --- | --- |
| 行形状 | `{"op": "update", "line_id": <MoDId>, "components": [...]}`，只能有这三个键；同一请求里不能再改行字段、表头 `remark` 或替代料 `allocations`（400，分两次提交）。`components` 1 到 200 项，`allocate_id` 不能重复 |
| `op: update`：必填与核对 | `allocate_id` 必填；`inv_code` 可作核对值，与子件当前存货不同 409 `state_mismatch`；除这两项外至少再给一项下表的可改字段，没给的保留 |
| `op: update`：可改字段 | 见表后的「子件修改的可改字段」。改了数量且子件有辅计量时件数按换算率重算，用量不随数量自动重算 |
| `op: add`：必填 | `inv_code`、`qty` |
| `op: add`：可选 | `sort_seq`（1–99999，缺省为该行子件最大行号 + 10）、`wh_code`、`comp_scrap`（缺省 0）、`wip_type`（1–4，缺省 3 领用）、`remark`；`base_qty_n` 与 `base_qty_d` 要么都给、要么都不给，缺省为子件数量 / 行数量 |
| `op: add`：默认与校验 | 需求日期取行的开工日期，变动用量、普通件。存货须存在、允许做 BOM 子件、未停用、有不带自由项的物料（400）；仓库须存在、未停用（400）；与同一行已有子件行号、存货都相同 409 |
| `op: delete` | `allocate_id` 必填，`inv_code` 可作核对值。子件已领料 409「子件已领料，不能删除」；已有材料出库 409「子件已有材料出库，不能删除」；已有领料申请 409「子件已有领料申请，不能删除」；有质检标记、或被其他单据或计划引用 409。子件的替代料随子件删除 |

子件修改的可改字段：

| 字段 | 规则 |
| --- | --- |
| `qty` | 大于 0，小数位不超过账套存货数量小数位 |
| `wh_code` | 仓库编码 |
| `comp_scrap` | 0 到小于 100，最多 3 位小数 |
| `wip_type` | 1–4；5 会让 U8 生成集合生产订单，不收 |
| `base_qty_n`、`base_qty_d` | 大于 0，最多 6 位小数 |
| `remark` | 最长 255，可为空串 |
| `start_dem_date`、`end_dem_date` | `yyyy-MM-dd`，开始不晚于结束 |

闸门顺序：先定位行和子件、查功能和数据权限（403 在任何状态闸门之前），再查状态。

| 情形 | 错误 |
| --- | --- |
| 供应类型为 5 的子件改、删 | 409 |
| 涉及的行未审核与已审核混合 | 409 |
| 请求改了数量，改后数量小于已领数量 | 409 |
| `allocate_id` 不是该行的子件 | 404 `not_found` |
| `line_id` 不是本单的行 | 400 |

- 功能权限：在「修改」`MO02001M` 之外，未审核另要「子件修改」`MO02001IM`（或列表的 `MO03001IM`），已审核另要「子件修改」`MO03002IM` 和「变更」`MO03002M`；涉及的行和每个子件（改仓库时原、新两个仓库都查）要在数据权限内，403。
- 响应在改动的行（`details[]`）上给 `components`：每项 `allocate_id`（新增的是新主键）、`sort_seq`、`inv_code`、`qty`、`op`；`changed` 为改动的行数。没动的子件保留 `AllocateId` 和全部列。
- 预演（`dry_run`，校验模式）在保存前停，`detail.input` 给分支（`audited`）和每项目标值。回读不符 504 `outcome_unknown`；保存报错且数据没有变化时 409 `u8_rejected`，生产制造服务未运行 503 `u8_unavailable`。

## 删除 {#delete}

删除一张未审核的生产订单，U8 一并删除表头、明细、日程和子件。

```op
POST vouchers/delete
type: production_order
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "deleted": true}
```

| 拒绝 | 错误 |
| --- | --- |
| 集合生产订单 | 409 `state_mismatch`「集合生产订单请在 U8 客户端删除」 |
| 任一行已审核或已关闭 | 409「已审核或关闭的生产订单不能删除」 |
| 受审批流控制且已提交 | 409 `workflow_enabled` |
| 已被材料出库单或产成品入库单引用 | 409 |

- 功能权限「删除」（卡片 `MO02001D` 或生产订单列表 `MO03001D`），每行在数据权限内。
- U8 拒绝 409 `u8_rejected`（原文第一行，去掉堆栈），生产制造服务未启动 503，调用异常且表头仍在 504 `outcome_unknown`。

## 审核与弃审 {#verify}

审核（下达）或弃审生产订单。

```op
POST vouchers/verify
type: production_order
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300, "action": "verify"}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "action": "verify",
 "state": {"verified": true, "closed": false, "verifier": "op001", "verified_at": "2026-01-15 10:30:00"}}
```

- `state.verified` 表示全部明细行都已审核，另有 `closed`、`verifier`、`verified_at`；响应可能不带 `acc`。
- 受审批流控制的订单 409 `workflow_enabled`。成功判定见[审核](../../guide/vouchers.md#verify)。

## 关闭与打开 {#close}

按行关闭或打开生产订单。

```op
POST vouchers/close
type: production_order
action: close, open
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300,
 "action": "close", "line_ids": [1000301]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "action": "close", "code": "0000000300", "changed": 1,
 "closed": true, "closed_by": "op001", "closed_at": "2026-01-30", "lines": [{"line_id": 1000301, "closed": true}],
 "state": {"verified": true, "closed": true, "verifier": "op001", "verified_at": "2026-01-15 10:30:00"}}
```

`line_ids` 是 `MoDId`：

| 情形 | 规则 |
| --- | --- |
| 不带 `line_ids` | 关闭取全部已审核未关闭的行（`Status=3`），打开取全部已关闭的行（`Status=4`）。一行都没有时，关闭 409「单据已关闭」（全部已关闭）或「单据未审核」，打开 409「单据未关闭」 |
| 带 `line_ids` | 行不属于本单 400「明细行不存在」，重复 400「明细行重复」；关闭时该行已关闭 409「单据已关闭」、未审核 409「单据未审核」；打开时该行未关闭 409「单据未关闭」 |

拒绝条件：

| 情形 | 错误 |
| --- | --- |
| 选中的行受审批流控制 | 409 `workflow_enabled`「单据已启用审批流，本期不支持」 |
| 登录日期所在月已做成本计算 | 409 `u8_rejected`「本月成本已计算，不能关闭」（打开为「不能打开」） |
| 关闭时该行还有在制品（车间管理工序结存不为 0） | 409 `u8_rejected`「生产订单还有在制，不能关闭」；U8 界面缺省允许关闭在制订单，接口不关闭在制订单 |
| 缺少功能权限：关闭 `MO03001CLS`、打开 `MO03001UNC`（生产订单列表的「关闭」「还原」按钮，输入卡片上没有） | 403「没有生产订单关闭权限」「没有生产订单打开权限」 |
| 选中各行的存货、生产部门、仓库不在数据权限内 | 403「没有该单据的数据权限」；关闭时 U8 报无权限也是 403 |
| 打开时恢复预留后预留量超过现存量 | 409 `u8_rejected`「预留量超过现存量或没有权限，不能打开」 |

- 任一行处理失败整笔回滚；提交前核对选中的行到达目标状态、其他行不变。
- 响应另有 `code`（生产订单号）、`changed`（本次处理行数）、`state`。`closed` 表示全部行已关闭；`closed_by`、`closed_at`（日期）取第一条已关闭的行，是 U8 记在行上的操作员编码，没有已关闭的行时为空。
- 通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

- 表：`mom_order`（表头）、`mom_orderdetail`（行）、`mom_moallocate`（子件）、`mom_moallocatesub`（替代料）。表头没有备注列。
- 新增走 U8 API 框架的 `MOrderAdd`（与审核同一个 `U8ApiComBroker`，登录子系统 `MO`），U8 自己提交，不在接口的事务里。新订单制单人是操作员编码；展开子件走存储过程 `Usp_MO_GenAllocate`。
- 新增的结果确认：新 `MoId` 取自 U8 返回的实体，接口在新连接上确认这张订单存在且制单人是本操作员。拿不到 `MoId` 时，接口取「调用前的最大 `MoId` 之后、本操作员建的」订单逐张比对：只有恰好一张有相同存货，且行数、每行行号、存货、数量（按存货数量小数位）、部门、类别、仓库、备注、开工和完工日期都相同、创建时间不早于调用前的数据库时间（带了 `mo_code` 再比单号），才按成功返回；有多张、没有或对不上都是 504 `outcome_unknown`（U8 返回了成功时消息是「U8 已返回成功但回读不到新生产订单，结果未知」）。
- 表 `mom_order`（表头）、`mom_orderdetail`（行）、`mom_moallocate`（子件）、`mom_moallocatesub`（替代料）、`mom_motype`（订单类别）、`mom_parameter`（选项，如 `RlsOverPlanFlag` 允许超计划下达）。行状态 `Status`：1、2 未审核，3 已审核，4 关闭。
- 修改的闸门列：`CollectiveFlag`、`IsWFControlled`、`DeclaredQty`、子件 `IssQty`、`FVFlag`（变动用量）、`MoClass`（返工）、`AuxBaseQtyN`（辅用量）；材料出库行 `rdrecords11.iMPoIds` 指向子件，产成品入库行 `rdrecords10.iMPoIds` 指向订单行；子件被引用的表含分段损耗、缺料明细、子件历史、领料申请、调拨申请、配比出库、报废、`mps_*`、`PAllocateId`。
- 删除子件的检查：`rdrecords11.iMPoIds` 或 U8 `GetSTFlag`（材料出库），`GetSTApplyFlag`（领料申请），`QmFlag`（质检标记）。
- 新增的订单类别固定 `DMoClass=1`，不收 `DOrderType` / `DOrderCode` / `DOrderSeq`；自制件判断列 `bSelf`；参照生单的剩余数量是 `iQuantity - HandToTKeepQty - iMoQuantity - fomquantity`，销售订单主键 `SO_SOMain.ID`。
- 关闭、打开：U8 没有关闭 / 打开的 API，接口按 U8 界面的做法在请求连接的事务里调用 `Usp_MO_Close` / `Usp_MO_UnClose`（`@v_closeflag=0`，不关闭在制订单）。
- 审核、弃审走 U8 API 框架，登录子系统 `MO`；删除是 `MOrderDelete`。
- 参照销售订单：U8 组件「生产订单生成」，U8 逐行提交。
- 修改走 U8 API：`MOrderLoad` 取出整张订单（表头、行、全部子件），在加载出的实体上修改，再以新的 `U8EnvContext` / `U8ApiComBroker` 调用 `MOrderUpdate` 交回（登录子系统 `MO`，U8 自行提交，不在接口的事务里）。`MOrderUpdate` 按行号（`DSortSeq`）对行，并删除每一行的全部子件、按送去的子件重插（`AllocateId` 全部换新）：不送子件即清空用料，所以接口总是重送加载出的全部子件；`MOrderUpdate` 不读表头 `remark` 以外的字段。
- 调用前接口在请求连接上记下全部行和子件，把每个子件要写回的快照值和旧 `AllocateId` 写进审计事件 `mo_update_snapshot`。U8 加载出的行数、行号、子件数、子件（行号、存货、用量、仓库、自由项）与库里不符时不调用 `MOrderUpdate`，409「…，未修改」。用量、数量和换算率按快照原值写回实体（Load 时按精度舍入过）。
- 写回子件列：U8 重插子件时丢失 `OpComponentId`、`VirOpComponentIds`、`cSubSysBarCode`、`SoDId`、`UpperMoQty`（变为 0 / NULL），接口在自己的事务里写回快照原值（`UpperMoQty` 是展开时的母件数量，U8 客户端改数量时也不动它）：`UPDLOCK` 重读本单子件，确认子件确已重插（现有 `AllocateId` 都不在快照里），按（行、行号、存货）为每个快照子件对上恰好一行，要写的列须仍是 U8 重建后的缺省或已等于快照值（否则可能有人在 U8 客户端改过，不覆盖）；任何失败回滚并 504（U8 的修改已提交，按审计事件手工恢复）。
- 写回替代料：`MOrderUpdate` 不带替代料，重插子件后 `mom_moallocatesub` 为空。调用前接口按旧 `AllocateId` 读出全部替代料，随 `mo_update_snapshot` 记入审计；在上一步的同一事务里把它们原样插到对上的新子件（优先级、替代存货、替代系数、生效 / 失效日期、是否替换、自定义项；替代系数不随行数量缩放），新子件上已有相同的不动、已有不同的不覆盖（504）；插入后在事务里重读核对行数和全部列，不符回滚并 504。请求里给了替代料的子件，目标是请求的替代料：新子件上没有就插入请求的，仍是快照的先删再插。
- 改写材料出库关联：`MOrderUpdate` 不改出库行 `rdrecords11.iMPoIds`（仍指向旧 `AllocateId`，已领量随重插带到同一子件的新行），接口按 U8 客户端变更后的结果补齐。调用前把全部引用行写进审计事件 `mo_update_refs`（表、`AutoID`、出库单 `ID`、旧 `AllocateId`、子件的行 / 行号 / 存货、数量）；U8 提交后在自己的事务里 `UPDLOCK` 读现有子件，按（行、行号、存货）把旧 `AllocateId` 对到唯一一行新子件，按 `AutoID` 改写 `iMPoIds`，再核对每一行都指向同一存货的新子件、旧 id 不再被引用、新子件已领量等于旧值且不超过需求，全部通过才提交，旧→新对照写进审计事件 `mo_update_remap`。对不上或核对失败回滚并 504 `outcome_unknown`（U8 的修改已提交），消息带修复办法：按两条审计事件修正出库行的子件关联，或到 U8 客户端核对。
- 只改替代料时：接口在请求连接的事务里 `UPDLOCK, HOLDLOCK` 锁住要改的子件（须仍是读取时的 `AllocateId`、行、行号、存货，否则 409），锁读现有替代料，删除后按请求插入（主键 `newid()`），同一事务里重读核对行数和全部列等于请求才提交（不符回滚 500）。预演走同一事务，提交前回滚；行字段和替代料一起改时照常调用 U8，写回替代料时被替换的子件用请求的替代料代替快照。调用方给的替代料是复现 U8 保存 SQL 的写入，所以默认关闭。
- 修改的核对（新连接）：行数不变，每行存货不变、数量 / 件数 / 日期 / 备注 / 自定义项等于请求，每行子件数不变，每个子件数量、件数、`UpperMoQty` 等于目标，其余受保护的列不变，替代料行数等于目标（替代料的内容已在写回事务里核对；给了替代料的子件回读时再比全部列）。响应模型 `CoUpdateOut`。
- 子件增删改（`components`）用 `UFSoft.U8.U8M.BFDispatcher.MOMExecutor`：装载整张订单（未审核 `BFMOrder_LoadData`，已审核 `BFMOrder_LoadAuditData`，每行并入子件和替代料），在数据集上只改请求涉及的子件，再保存（未审核 `BFMomProcess_HMOSaveWithDocNoPara`，已审核 `BFMomProcess_AuditdMoSave`，状态保持已审核）。U8 自行提交，不在接口的事务里，不改写材料出库引用。回读核对（新连接）：没动的子件 `AllocateId` 和全部列不变，修改的子件目标列等于请求，删除的不在了，新增的按（行、行号、存货）恰好出现一个新 `AllocateId`。
- 实测状态：固定用量（`FVFlag=2`）、带子件损耗率的子件改数量后，U8 写入的数量等于上述算法；已审核订单改后仍为已审核；领料后修改时已领量带到新子件。尚未验证：Load 的数量精度是否就是 `iStrsQuanDecDgt`；主用量与辅用量 × 换算率严格相等时辅计量子件改数量的写入；小数位多于件数精度的子件换算率写回；替代料写回与替换（U8 客户端显示和「用替代料出库」是否认 SQL 插入的替代料）。`components` 路径的保存尚未在测试账套实测（见 [U8 行为说明](../../u8-notes.md)）。

</details>

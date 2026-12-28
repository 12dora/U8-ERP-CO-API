---
title: 生产订单
summary: 按订单行下达生产，子件由 U8 按标准 BOM 展开或由调用方给出；支持新增、修改、审核、关闭和参照销售订单生成。
types: production_order
---

生产订单（`production_order`）由订单行和每行的子件组成。`id` 是 `MoId`，行主键 `line_id` 是 `MoDId`。材料出库和产成品入库参照它生成，见[材料出库单](../stock/material-out.md)、[产成品入库单](../stock/product-in.md)。

读取、列表和关闭登录 U8 子系统 `SA`，审核、新增、修改、删除登录 `MO`。新增、修改、审核、弃审、删除和参照销售订单生成均在桥进程内调用 U8 生产制造组件。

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
 "lines": [{"MoDId": "1000301", "InvCode": "I0100", "Qty": "10", "Status": "3", "StartDate": "2026-01-16", "DueDate": "2026-01-23"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15 10:30:00", "closed": false},
 "allocations": [{"InvCode": "I0001", "Qty": "20", "substitutes": []}]}
```

`lines` 是订单行（`mom_orderdetail`）整行，另带计划开工日期 `StartDate`、完工日期 `DueDate`（`mom_morder`）；生产订单类别 `MoClass`、累计报检数量 `DeclaredQty`、累计合格入库数量 `QualifiedInQty` 在同一行上。子件已领数量是 `allocations[].IssQty`。

| 键 | 说明 |
| --- | --- |
| `state` | `verified` 表示全部明细行都已审核；另有 `closed`、`verifier`、`verified_at` |
| `lines_truncated` | 订单行超过 500 行时为 true |
| `allocations` | 子件分配；超过 500 个子件时带 `allocations_truncated: true` |
| `allocations[].substitutes` | 替代料，没有为空数组；每项 `sequence`（优先级）、`inv_code`（替代存货）、`factor`（替代系数）、`replace_flag`、`eff_begin`、`eff_end`（`yyyy-MM-dd`）；替代物料有自由项时另有 `free1`…`free10`；表体自定义项有值时另有 `defines`（键 `define22`…`define37`，形状同[物料清单](bom.md#load)的 `substitutes`） |

- 字段权限：子件的存货 `InvCode` 无权查看时，替代料的 `inv_code` 一并为 null；`Define22`–`37` 对应 `define22`–`37`；系数、日期、是否替换不遮。
- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。
- `lines` 按 `MoDId` 升序最多返回 500 行。`allocations` 只查询本次返回的订单行，最多返回 500 个子件。任一截断标志为 true 时，不能据此判断整单子件是否齐全。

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
 "next": null, "watermark": "10597060"}
```

- 过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。
- 行的 `ufts` 和 `changed_since` 看订单头、订单行、计划日期（`mom_morder`）和子件用料（`mom_moallocate`）：领料回写子件已领数量、仅修改计划日期均会出现在增量里。

## 新增 {#create}

新增一张未审核的生产订单，标准（缺省）或非标准。明细不带 `components` 时 U8 按标准 BOM 展开子件，带了就用给的子件。

```op
POST vouchers/create
type: production_order
```

<!-- fields create -->

字段名不分大小写，不在名单的 400「不能设置字段 x」。

| 位置 | 字段 | 规则 |
| --- | --- | --- |
| 表头 | `mo_code` | 最长 30，省略则 U8 按单据编号规则（MO21）自动编号；已存在 409 `state_mismatch`「生产订单号已存在：x」 |
| 表头 | `remark` | 最长 255。作各行备注 `DRemark` 的缺省 |
| 表头 | `define1`–`define16` | 表头自定义项 |
| 表体 | `mo_class` | 1 标准（缺省），2 非标准；U8 新增组件不处理 3（重复计划），400 |
| 表体 | `inv_code` | 存货存在、在开工日期未停用，标准订单须是自制件，否则 400；U8 另要求存货允许生产订单 |
| 表体 | `qty` | 大于 0、不超过 1000000000000、最多 6 位小数的 JSON 数；另按账套存货数量小数位检查，多出的小数 400「第 n 行：qty 最多 d 位小数（U8 存货数量小数位）」 |
| 表体 | `start_date`、`due_date` | `yyyy-MM-dd`（不早于 1753-01-01）。完工早于开工 400「due_date 不能早于 start_date」 |
| 表体 | `mo_type` | 生产订单类别编码，可省；不存在 400 |
| 表体 | `dept_code` | 生产部门，存在且是末级部门，否则 400 |
| 表体 | `wh_code` | 预入仓库，存在且未停用（400） |
| 表体 | `remark` | 最长 255，覆盖表头 `remark` |
| 表体 | `mo_lot`、`reason_code`、`supply_wh_code` | 生产批号；原因码（U8 要求是生产制造类原因）；供应仓库（存在且未停用，400），没给 `wh_code` 的子件用它 |
| 表体 | `bom_version`、`bom_ident` | 指定展开的标准 BOM 版本号，或替代 BOM 的标识，只能给一个；不存在时 U8 拒绝 |
| 表体 | `order_type`、`order_code`、`order_line` | 来源订单类型（1–8，1 是销售订单）、单号、行号；类型和单号须同时给，行号可省。订单不存在时 U8 拒绝。ATO 模型用[参照生单](#generate) |
| 表体 | `mrp_qty`、`lead_time`、`wip_type` | 计划数量（规则同 `qty`，缺省等于 `qty`）；提前期（天，0 或正整数）；行的供应类型 1 入库倒冲、2 工序倒冲、3 领用、5 按物料清单（缺省）。给 2 时，没有指定工序的子件可能被 U8 存为 1，以读取结果为准 |
| 表体 | `factory_code` | 工厂编码，最长 50。账套启用多工厂时才收，编码须在工厂档案里，否则 400 |
| 表体 | `aux_unit_code`、`change_rate`、`aux_qty` | 辅计量单位、换算率、件数。`change_rate`、`aux_qty` 均须与 `aux_unit_code` 一起使用。固定换算率单位的 `change_rate` 可省略，传入时须等于档案值。给出件数且换算率已知时，件数乘换算率按账套数量小数位四舍五入后须等于 `qty`，否则返回 400 |
| 表体 | `free1`–`free10` | 存货自由项，存货未启用该自由项 400 |
| 表体 | `define22`–`define37` | 表体自定义项，类型同[子件替代料](#allocations)的 `defines` |
| 表体 | `components` | 子件，见[新增时给子件](#create-components) |

表头自定义项中，`define1`–`3` 为最长 20 个字符的文本，`define8`、`define9`、`define10` 分别最长 4、8、60 个字符，`define11`–`14` 最长 120 个字符。`define4`、`define6` 为日期时间，`define5`、`define15` 为整数，`define7`、`define16` 为数。

编码长度上限：`inv_code`、`mo_lot` 60，`mo_type`、`bom_ident`、各自由项 20，`dept_code` 12，`wh_code`、`supply_wh_code`、`reason_code` 10，`order_code` 30，`aux_unit_code` 35。子件同名字段限制相同，`remark` 最长 255。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order",
 "head": {"remark": "示例"},
 "lines": [{"inv_code": "I0100", "qty": 10, "start_date": "2026-01-15", "due_date": "2026-01-25",
            "mo_type": "01", "dept_code": "D901", "wh_code": "W01"}]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "code": "0000000300",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 2,
 "details": [{"line_id": 1000301, "sort_seq": 1, "inv_code": "I0100", "qty": 10, "status": 2, "allocates": 2}]}
```

- 表体 1 到 50 行。ATO 模型存货 U8 拒绝，用[参照生单](#generate)。
- 标准订单不带 `components` 时，U8 按标准 BOM 展开用料（数量为基本用量分子 / 分母 × `qty`）；存货没有建过物料清单时 U8 拒绝（409）；建过但没有有效的标准 BOM 时仍正常保存、不展开，该行 `allocates` 为 0，响应带 `warnings`。
- 非标准订单不带 `components` 时，是否展开由 U8 生产制造选项 `bAbnormalGetBomData` 决定；给了 `bom_version` 就按该版本展开。没有子件可以保存、审核和报检，不提示。
- 浮动换算率的单位没给 `change_rate` 时由 U8 换算；保存后的数量与请求不同时，响应带 `warnings`。
- 编码类字段和备注去首尾空白后不能含控制字符（制表符、零宽字符等；全角空格照收）。
- 响应另给 `allocates`（全部行的子件行数）、`details`（每行 `line_id`、`sort_seq`、`inv_code`、`qty`、`status`、`allocates`）、`warnings`；新订单行未审核。
- 功能权限生产订单输入卡片「增加」`MO02001N`（403）；每行的存货、部门、仓库和供应仓库须在数据权限内（403）。可带 `Idempotency-Key`，见[幂等](../../guide/writes.md#idempotency)。

### 新增时给子件（components） {#create-components}

明细带 `components` 时，子件以请求为准。字段名同[修改子件](#components)，没有 `op`、`allocate_id`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "head": {},
 "lines": [{"mo_class": 2, "inv_code": "I0100", "qty": 10, "start_date": "2026-01-15", "due_date": "2026-01-25",
            "dept_code": "D901",
            "components": [{"inv_code": "I0001", "qty": 20, "wh_code": "W01"},
                           {"inv_code": "I0002", "base_qty_n": 2, "base_qty_d": 5, "comp_scrap": 10}]}]}
```

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 必填，存货存在、未停用（400）；能否作子件由 U8 判断 |
| `qty` | 子件数量，大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数，且不得超过账套存货数量小数位。与用量都给时以它为准 |
| `base_qty_n`、`base_qty_d` | 用量分子、分母，大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数；须同时传入或同时省略。没给 `qty` 时 U8 按用量和损耗率计算数量；只给 `qty` 时用量记为 `qty` / 行数量，固定用量（`fv_flag` 0）记为 `qty` / 1 |
| `sort_seq` | 子件行号 1–99999，同一行内不重复，缺省 10、20… |
| `comp_scrap` | 损耗率，0 到小于 100，最多 3 位小数 |
| `fv_flag` | 1 变动用量，0 固定用量（不乘行数量） |
| `product_type` | 1 普通，2 联产品，3 副产品；2、3 的供应类型须为领用 |
| `wip_type` | 供应类型 1 入库倒冲、2 工序倒冲（U8 要求设定工序）、3 领用、4 虚拟件 |
| `wh_code`、`remark`、`start_dem_date` | 仓库；备注；需求日期，缺省取行的开工日期 |
| `lot_no`、`factory_code` | 批号，最长 60，是否有库存不查；工厂同表体 |
| `aux_unit_code`、`change_rate`、`aux_qty` | 辅计量。传入单位时不接收 `qty`（U8 会重算），须给用量，可另给件数。`change_rate`、`aux_qty` 为大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数 |
| `free1`–`free10`、`define22`–`define37` | 同表体 |

- 每行 1 到 200 个子件。没给的仓库、损耗率、供应类型由 U8 取缺省值。
- 只要有一行带 `components`，U8 对整张订单均不展开 BOM。因此同一订单里不带 `components` 的标准行，或指定了 `bom_version`、`bom_ident` 却没带子件的行 400，请分成两张订单。
- 带 `components` 的订单，U8 不生成表头、行和子件的条码。
- 功能权限另要「子件修改」`MO02001IM`（或列表的 `MO03001IM`）；每个子件的存货、仓库也须在数据权限内（403）。

### 新增的结果错误

| 情形 | 错误 |
| --- | --- |
| U8 拒绝（提交前异常均回滚） | 409 `u8_rejected`，原文取第一行（去除 .NET 异常类型名和堆栈） |
| U8 生产制造组件加载失败 | 503 `com_unavailable` |
| 提交阶段异常，或 U8 返回成功却未能确认新 `MoId` | 504 `outcome_unknown`；请勿重试，先按列表核对 |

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
 "details": [{"line_id": 1000303, "sort_seq": 1, "inv_code": "I0100", "qty": 10, "status": 2, "allocates": 3,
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
- 生产制造选项「允许超计划下达」打开时，与 U8 界面一样不受可生单数量限制，已全部下达的行也可再生成。
- 功能权限「生产订单生成」的保存 `MO05001M`；存货和生产部门在数据权限内（403）。销售订单行不在 U8 的生产订单生成列表里时，受数据权限控制的操作员 403（销售部门、生产订单类别、工厂），否则 409。
- 响应的 `details` 每行另有 `source_line_id`、`cust_bom`。全部生成但 U8 后续步骤异常时 200 并带 `warnings`。
- U8 逐行提交：一行都没生成时按 U8 的原因 409（数据权限 403）；调用异常、只生成了部分行或回读不一致时 504 `outcome_unknown`（消息列出已生成的生产订单号和 `MoDId`），请勿重发，先用[列表](#list)核对。通用规则见[参照生单](../../guide/vouchers.md#generate)。

## 修改 {#update}

修改生产订单行的数量、开工和完工日期、类别、部门、仓库、备注和自定义项，表头备注和自定义项；未审核的订单另可新增、删除订单行。已审核、已领料、已报检、已入库的订单也能修改。

```op
POST vouchers/update
type: production_order
off: none
```

<!-- fields update -->

| 项 | 规则 |
| --- | --- |
| `head` | `remark`（最长 255，写入本次未单独传入 `remark` 的每一行）和自定义项 `define1`–`define16`（类型、长度同[新增](#create)）。只改自定义项时，订单须有未关闭的行 |
| `lines` | 0 到 50 行，`op` 为 `update`、`delete` 时按 `line_id`（`MoDId`）定位，不是本单的行 400「明细行不存在」；`delete` 只能带 `line_id` |
| `op: add` | 字段和检查同[新增](#create)的表体，不收 `components`；U8 按物料清单展开子件，行号接在最大行号之后。订单须有未审核的行，否则 409；订单里有集合生产订单的行或受审批流控制的行时也是 409。新增后订单不能超过 2000 行（400） |
| `op: delete` | 只删未审核的行，连同子件。有材料出库、产成品入库、报检、序列号、领料申请或其他单据引用，子件已领料、有质检标记或供应类型为 5，或行来自改制、质量处理的 409；不能删光全部行（400） |
| `qty` | 大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数，且不得超过账套存货数量小数位 |
| `start_date`、`due_date` | `yyyy-MM-dd`，完工不早于开工。子件需求日期由 U8 按工作日历和偏置期重算 |
| `mo_type`、`dept_code`、`wh_code` | 生产订单类别、生产部门、预入仓库的编码；送空串清空 |
| `remark`、自定义项 | `remark` 最长 255；表体自定义项 `define22`–`define37` 类型同[子件替代料](#allocations)的 `defines`。各类型均可送空串清空；只带 `null` 的行、只有 `null` 的表头按无改动 400 |
| 不可改 | `inv_code` 只能送当前值，换存货 400；要换存货，用 `delete` 加 `add` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300,
 "lines": [{"op": "update", "line_id": 1000301, "qty": 20, "due_date": "2026-01-30"}]}
```

```json 响应
{"ok": true, "type": "production_order", "id": 1000300, "code": "0000000300",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "allocates": 2, "changed": 1,
 "details": [{"line_id": 1000301, "sort_seq": 1, "inv_code": "I0100", "qty": 20, "status": 2, "allocates": 2}]}
```

拒绝条件（409，除注明外为 `state_mismatch`）：

| 情形 | 消息 |
| --- | --- |
| 要改的行已关闭 | 「生产订单已关闭，请先打开再修改」（先用 `vouchers/close` 的 `open`） |
| 要改的行同时有未审核和已审核的 | 409，分两次提交 |
| 集合生产订单 | 409 |
| 受审批流控制 | 409 `workflow_enabled` |
| 数量少于累计合格入库量 | 409 `u8_rejected`，U8 原文 |
| 改后子件需求少于已领量或已申请量 | 409 `u8_rejected`，U8 原文。只在生产制造选项 `bCheckModifyMoQty` 打开时检查，并计入存货的超额领料比例；选项关闭时 U8 允许 |

- 已审核的订单按 U8 客户端「变更」直接修改，不弃审，改后仍为已审核。仅修改行字段或替代料时，请求值与现值完全相同则不调用 U8，`changed` 为 0；修改表头自定义项时 `changed` 为全部行数。`components` 请求仍执行保存，`changed` 按涉及的订单行数统计。
- 子件原行保留，`AllocateId`、替代料、材料出库和领料申请的引用均不变。响应 `changed` 是本次改动的行数（含仅修改了替代料的行）。
- 功能权限生产订单输入卡片「修改」`MO02001M`，改已审核的行另要「变更」`MO03002M`；每行的存货、部门、仓库须在数据权限内（403）。
- 保存在一个事务里：U8 中途拒绝时整张订单不变，409 `u8_rejected`（原文第一行）。
- 保存后接口回读核对，不符或 U8 报错后数据有变化时 504 `outcome_unknown`，请到 U8 客户端核对，请勿重试。通用规则见[修改](../../guide/vouchers.md#update)。

修改数量的行，U8 按比例重算子件：

| 项 | 规则 |
| --- | --- |
| 变动用量 | 新数量 = 子件原数量 × 新行数量 / 原行数量，按存货数量小数位四舍五入；件数同理，按件数小数位。手工调过的子件数量也按比例变 |
| 固定用量 | 不变 |

### 替代料（allocations） {#allocations}

行上可带 `allocations`（1 到 200 项）改子件的替代料。

- 只读账套可在 `readOnlyExceptions` 的 `open` 写明 `vouchers/update:production_order+allocations` 放行；同时改行字段或表头的请求须另配置 `vouchers/update:production_order`，见[只读账套](../../guide/writes.md#read-only)。
- 功能权限和数据权限同[子件增删改](#components)，对象是列出的子件（存货、仓库）和请求的替代存货。
- 替代料随订单一起保存。参照生产订单领用替代料时，在材料出库行填写 `cinvcode`；退料须参照替代出库后生成的新子件行。见[替代出库](../stock/material-out.md#generate-substitute)。

| 项 | 规则 |
| --- | --- |
| 定位 | 每项 `sort_seq`（子件行号）、`inv_code`（子件存货）定位本行的一个子件。对不上子件，或同一行有行号、存货都相同的两个子件，409 `state_mismatch`；同一行里同一子件列两次 400 |
| `substitutes` | 该子件的目标替代料：同一替代物料（存货加自由项）的现有行原地修改（主键不变），没列出的删除，空数组清空；已有子件由某条替代料生成时不能删除该替代料，409 `state_mismatch`；没列出的子件、没带 `allocations` 的行保留现有替代料。只带 `allocations` 的行也算修改 |
| 替代料字段 | `inv_code` 必填；`sequence` 1 到 10000 缺省 1；`factor` 大于 0、最多 6 位小数，缺省 1；`replace_flag` 缺省 false；`eff_begin` / `eff_end` 为 `yyyy-MM-dd`、不能倒置，没给的写空；`free1`–`free10` 可省，最长 20；每个子件最多 50 项，物料不重复，存货相同而自由项不同的算两种物料；存货须存在、允许做 BOM 子件、未停用、有所给自由项的物料（没给即不带自由项），不能是该子件本身或行上的母件，否则 400 |
| `defines` | `define22`–`define37`：22–25 文本最长 60，28–33 文本最长 120，26 / 27 数，34 / 35 整数，36 / 37 为 `yyyy-MM-dd` 或 `yyyy-MM-dd HH:mm:ss`；没给的为空；日期不早于 1753-01-01 |

- 处理期间该子件或其替代料已被其他会话修改时 409 `state_mismatch`，不保存，请重新读取后再提交。
- 可以与行字段在同一请求里改，一次保存；子件 `AllocateId` 不变。
- 仅替代料实际发生变化时返回 `allocations`（回读的值），每项包含 `line_id`、`allocate_id`、`sort_seq`、`inv_code`、`substitutes`。未变化的子件不列出。

### 子件增删改（components） {#components}

行上带 `components` 时，整个请求改走 U8 生产订单卡片子件页同一套组件，可改、增、删子件。

- 只读账套可在 `readOnlyExceptions` 的 `open` 写明 `vouchers/update:production_order+components` 放行，见[只读账套](../../guide/writes.md#read-only)。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "production_order", "id": 1000300,
 "lines": [{"op": "update", "line_id": 1000301,
            "components": [{"op": "update", "allocate_id": 1000351, "qty": 22}]}]}
```

| 项 | 规则 |
| --- | --- |
| 行形状 | `{"op": "update", "line_id": <MoDId>, "components": [...]}`，只能有这三个键；同一请求里不能再改行字段、表头字段或替代料 `allocations`（400，分两次提交）。`components` 1 到 200 项，`allocate_id` 不能重复 |
| `op: update`：必填与核对 | `allocate_id` 必填；`inv_code` 可作核对值，与子件当前存货不同 409 `state_mismatch`；除这两项外至少再给一项下表的可改字段，没给的保留 |
| `op: update`：可改字段 | 见表后的「子件修改的可改字段」。修改数量且子件有辅计量时件数按换算率重算，用量不随数量自动重算 |
| `op: add`：必填 | `inv_code`、`qty` |
| `op: add`：可选 | `sort_seq`（1–99999，缺省为该行子件最大行号 + 10）、`wh_code`、`comp_scrap`（缺省 0）、`wip_type`（1–4，缺省 3 领用）、`remark`、`lot_no`、`free1`–`free10`、`aux_unit_code`、`change_rate`、`aux_qty`；`base_qty_n` 与 `base_qty_d` 须同时传入或同时省略，缺省为子件数量 / 行数量 |
| `op: add`：默认与校验 | 需求日期取行的开工日期，变动用量、普通件。存货须存在、允许做 BOM 子件、未停用、有不带自由项的物料（400）；仓库须存在、未停用（400）；与同一行已有子件行号、存货都相同 409 |
| `op: delete` | `allocate_id` 必填，`inv_code` 可作核对值。子件已领料 409「子件已领料，不能删除」；已有材料出库 409「子件已有材料出库，不能删除」；已有领料申请 409「子件已有领料申请，不能删除」；有质检标记、或被其他单据或计划引用 409。子件的替代料随子件删除 |

子件修改的可改字段：

| 字段 | 规则 |
| --- | --- |
| `qty` | 大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数，且不得超过账套存货数量小数位 |
| `wh_code` | 仓库编码 |
| `comp_scrap` | 0 到小于 100，最多 3 位小数 |
| `wip_type` | 1–4；5 会让 U8 生成集合生产订单，不收 |
| `base_qty_n`、`base_qty_d` | 大于 0、不超过 1000000000000 的 JSON 数，最多 6 位小数 |
| `remark` | 最长 255，可为空串 |
| `start_dem_date`、`end_dem_date` | `yyyy-MM-dd`，开始不晚于结束 |
| `lot_no` | 批号，最长 60，送空串清空。是否有库存不查 |
| `free1`–`free10` | 自由项，最长 20，存货须启用该自由项（400），送空串清空。结构性自由项的组合须已有物料，否则 409 `u8_rejected`。已领料的子件也可改，已有材料出库单的自由项不变 |
| `aux_unit_code` | 辅计量单位，须属于子件存货的计量单位组（400）；送空串时单位、换算率、件数一起清空 |
| `change_rate` | 换算率。固定换算率的单位可省，传入时须等于档案值；浮动换算率没给时按 `qty` / `aux_qty`，两者没有同时给时用子件原换算率 |
| `aux_qty` | 件数，小数位不超过账套件数小数位。没给 `qty` 时数量 = 件数 × 换算率，算出的数量须大于 0、不超过 1000000000000（400）；都给时须相等（400） |

闸门顺序：先定位行和子件、查功能和数据权限（403 在任何状态闸门之前），再查状态。

| 情形 | 错误 |
| --- | --- |
| 供应类型为 5 的子件改、删 | 409 |
| 涉及的行未审核与已审核混合 | 409 |
| 请求修改了数量，改后数量小于已领数量 | 409 |
| `allocate_id` 不是该行的子件 | 404 `not_found` |
| `line_id` 不是本单的行 | 400 |

- 功能权限：在「修改」`MO02001M` 之外，未审核另要「子件修改」`MO02001IM`（或列表的 `MO03001IM`），已审核另要「子件修改」`MO03002IM` 和「变更」`MO03002M`；涉及的行和每个子件（改仓库时原、新两个仓库都查）要在数据权限内，403。
- 响应在改动的行（`details[]`）上给 `components`：每项 `allocate_id`（新增的是新主键）、`sort_seq`、`inv_code`、`qty`、`op`；`changed` 为改动的行数。没动的子件保留 `AllocateId` 和全部列。
- 预演（`dry_run`，校验模式）在保存前停，`detail.input` 给分支（`audited`）和每项目标值。回读不符 504 `outcome_unknown`；保存报错且数据未变化时 409 `u8_rejected`，U8 生产制造组件不可用时 503 `com_unavailable`。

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
- 提交前 U8 拒绝即回滚并返回 409 `u8_rejected`（原文第一行，去除堆栈），U8 生产制造组件不可用时 503 `com_unavailable`，提交阶段异常且表头仍在时 504 `outcome_unknown`。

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
- 受审批流控制的订单 409 `workflow_enabled`。U8 没有执行（如弃审已有报检单的订单）时 409 `u8_rejected`，订单不变。成功判定见[审核](../../guide/vouchers.md#verify)。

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
| 关闭时该行存在在制品（车间管理工序结存不为 0） | 409 `u8_rejected`「生产订单还有在制，不能关闭」；U8 界面缺省允许关闭在制订单，接口不关闭在制订单 |
| 缺少功能权限：关闭 `MO03001CLS`、打开 `MO03001UNC`（生产订单列表的「关闭」「还原」按钮，输入卡片上没有） | 403「没有生产订单关闭权限」「没有生产订单打开权限」 |
| 选中各行的存货、生产部门、仓库不在数据权限内 | 403「没有该单据的数据权限」；关闭时 U8 报无权限也是 403 |
| 打开时恢复预留后预留量超过现存量 | 409 `u8_rejected`「预留量超过现存量或无权限，不能打开」 |

- 任一行处理失败整笔回滚；提交前核对选中的行到达目标状态、其他行不变。
- 响应另有 `code`（生产订单号）、`changed`（本次处理行数）、`state`。`closed` 表示全部行已关闭；`closed_by`、`closed_at`（日期）取第一条已关闭的行，是 U8 记在行上的操作员编码，没有已关闭的行时为空。
- 通用规则见[关闭与打开](../../guide/vouchers.md#close)。

<details markdown="1"><summary>U8 实现</summary>

**表与状态**

- `mom_order`（表头，没有备注列）、`mom_orderdetail`（行）、`mom_moallocate`（子件）、`mom_moallocatesub`（替代料）、`mom_motype`（订单类别）、`mom_parameter`（选项，如 `RlsOverPlanFlag` 允许超计划下达）。
- 行状态 `Status`：1、2 未审核，3 已审核，4 关闭。
- 修改的闸门列：`Status`、`CollectiveFlag`、`IsWFControlled`。材料出库行 `rdrecords11.iMPoIds` 指向子件，产成品入库行 `rdrecords10.iMPoIds` 指向订单行。
- 删除子件的检查：`rdrecords11.iMPoIds` 或 U8 `GetSTFlag`（材料出库）、`GetSTApplyFlag`（领料申请）、`QmFlag`（质检标记）。

**调用**

- 新增、修改、审核、弃审、删除均登录子系统 `MO`，在桥进程内调用 U8 客户端生产订单卡片与批处理同一套 .NET 组件（`MOMExecutor`、`MOrder`、`U8MCommonExecutor`、`BASExecutor`、`SFExecutor`），写入包在 U8 自身的事务（`TransactionCreator`）里。
- 新增：建空白 `MOrderDs`，按 `MO21` 构造 `AutoDocNoGenerateParam`（未指定单号时由 `BFVoucher_GetVoucherID` 预取），经 `MOrder` 业务对象赋值表头、行和子件，在事务内 `Pack` 后保存：无子件走 `BFMomProcess_HMOSaveWithDocNoPara`（按 BOM 展开），有子件走 `BFMomProcess_ExPortMOSave`。新订单制单人为操作员编码，`mo_class` 写 `MoClass`。
- 审核与弃审：`BFMOrder_LoadData` 装载订单行，事务内调用 `BFMomProcess_MOStatusProcess`（`RLS` / `UNR`）并核对每行 `Errflag`（任一行失败即回滚并 409），按选项写变更日志（`BFMomProcess_SaveVariation`），审核且启用自动工序计划（`AutoSFCFlag`）时调用 `BFSfcProcess_MoToMoRouting`。
- 删除：`BFMOrder_LoadData` / `BFMOrder_LoadMoAllocates` / `BFMOrder_LoadMoAllocateSubs` 装载整单，事务内调用 `MOrder.Delete` 与 `BFMomProcess_HMOSaveWithDocNoPara`，按选项写变更日志。
- 关闭、打开：U8 没有对应 API，接口在请求连接的事务里调用 `Usp_MO_Close` / `Usp_MO_UnClose`（`@v_closeflag=0`，不关闭在制订单）。
- 参照销售订单：U8 组件「生产订单生成」，逐行提交；剩余数量是 `iQuantity - HandToTKeepQty - iMoQuantity - fomquantity`。
- 修改（行字段、`allocations`、`components`）：与 U8 生产订单卡片同一套组件，见下。

**新增的结果确认**

新 `MoId` 由保存方法直接返回并在新连接上回读确认。提交阶段异常或无法确认时，接口查询调用前最大主键之后由本操作员新增的订单。仅有一张订单包含请求中的存货，且创建时间、订单行和可核对字段均匹配时，确认成功。候选不唯一、回读失败或请求含无法核对的 `bom_version`、`bom_ident` 时返回 504 `outcome_unknown`。

**修改**

`MOMExecutor` 装载整张订单（未审核 `BFMOrder_LoadData`，已审核 `BFMOrder_LoadAuditData`），在 U8 业务对象上赋值，再保存（未审核 `BFMomProcess_HMOSaveWithDocNoPara`，已审核 `BFMomProcess_AuditdMoSave`）。保存包在 U8 自身的事务（`TransactionCreator`）里，正常返回才提交。预演在保存前停。

</details>

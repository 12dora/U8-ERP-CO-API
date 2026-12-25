---
title: 物料清单
summary: 母件的标准 BOM 版本：新增、修改、审核和删除。
types: bom
---

物料清单（`bom`）描述一个母件由哪些子件按什么用量构成。接口只做标准 BOM（`BomType=1`）的版本管理，不收替代 BOM，不做停用。每个版本一张清单，生产订单按母件在开工日期有效的标准 BOM 展开子件，见[生产订单](production-order.md)。

读取和列表登录 U8 子系统 `SA`，新增、修改、审核、弃审和删除登录 `BO`。U8 生产制造服务（`U8MPool`）没在运行时写入返回 503 `u8_unavailable`。

清单没有单号，`code` 是母件存货编码，`id` 是 `bom_bom.BomId`。修改、删除时行按 `sort_seq` 定位，不用 `line_id`。清单模块 `BO` 不按存货数据权限过滤。

## 读取 {#load}

按 `BomId` 读取一个标准 BOM 版本。替代 BOM 400「只支持标准物料清单」。

```op
POST vouchers/load
type: bom
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "id": 1000200}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "code": "I0100", "version": 10,
 "head": {"bom_id": "1000200", "bom_type": "1", "inv_code": "I0100", "version": "10", "status": "1", "eff_date": "2026-01-15"},
 "lines": [{"line_id": "1000201", "sort_seq": "10", "inv_code": "I0001", "base_qty_n": "2", "base_qty_d": "1",
            "substitutes": [], "locators": []}],
 "state": {"verified": false, "verifier": "", "verified_at": "", "closed": false}}
```

键是固定的小写下划线名：

| 位置 | 键 |
| --- | --- |
| 表头 | `bom_id`、`bom_type`（恒为 `"1"`）、`inv_code`、`inv_name`、`inv_std`、`part_id`（母件物料主键）、`version`、`version_desc`、`eff_date`、`end_date`、`status`（1 未审核、3 已审核、4 停用）、`verifier`、`verified_at`、`parent_scrap`、`wf`、`created_by`、`created_at`、`modified_by`、`modified_at`、`ufts`（十进制） |
| 每行 | `line_id`（子件行主键）、`sort_seq`、`op_seq`、`inv_code`、`inv_name`、`inv_std`、`base_qty_n`、`base_qty_d`、`comp_scrap`、`wip_type`、`wh_code`、`dept_code`、`eff_beg`、`eff_end`、`remark`、`fv_flag`、`product_type`、`byproduct_flag`、`offset_days`、`plan_rate`、`accu_cost_flag`、`optional_flag`、`mutex_rule`、`cost_wip_rel`、`aux_unit`、`client_only`、`substitutes`、`locators` |
| `substitutes`（每行，没有为空数组） | `sequence`（优先级，整数）、`inv_code`、`factor`（替代系数，数）、`replace_flag`（布尔）、`eff_begin`、`eff_end`（`yyyy-MM-dd`，库里为空时 null）；表体自定义项 `Define22`…`Define37` 有值的放在 `defines`（键 `define22`…，文本、数或日期） |
| `locators`（每行） | 定位符数组，每项 `sort_seq`、`loc` |

- `state.verified` 是 `status` 为 3，`state.closed` 是 `status` 为 4。
- `client_only` 为 `"1"` 表示该行带分段损耗，或子件、替代料的物料带自由项：这样的清单接口不能修改。辅计量看 `aux_unit`，见[修改](#update)。
- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出标准 BOM 版本。

```op
POST vouchers/list
type: bom
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "filter": {"code": "I0100"}, "limit": 100}
```

```json 响应
{"ok": true, "type": "bom",
 "items": [{"id": 1000200, "code": "I0100", "doc_date": "2026-01-15", "verified": false, "closed": false,
            "version": "10", "status": "1"}],
 "next": null, "watermark": "10597060"}
```

| 列 | 说明 |
| --- | --- |
| `code` | 母件存货编码；`filter.code` 按母件筛 |
| `doc_date` | 版本生效日期 |
| `maker` | 制单人编码 |
| `verified`、`closed`、`closer` | `verified` 是已审核状态，`closed` 是停用状态，`closer` 是停用人 |
| 附加列 | `version`、`version_desc`、`end_date`、`status`、`wf`、`created_at`、`modified_at` |

- 只列标准 BOM。过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

为一个母件新建一个标准 BOM 版本。

```op
POST vouchers/create
type: bom
```

<!-- fields create -->

只列有约束的字段；另外 `version_desc`、`remark` 最长 255，`op_seq` 最长 4、缺省 `0000`。

表头：

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 母件存货：存在、允许做 BOM 母件（`bBomMain`；模型、选项类不必是自制件）、在登录日期未停用、有不带自由项的物料（`bas_part`），否则 400 |
| `version` | 正整数。省略时取该母件现有标准 BOM 的最大版本加版本增量（读不到按 10）；给了且已存在 409 `state_mismatch`「物料清单版本已存在」 |
| `eff_date` | `yyyy-MM-dd`（不早于 1753-01-01），缺省登录日期；与该母件其他版本的生效日期相同 409 `state_mismatch` |
| `parent_scrap` | 母件损耗率（%），0 到小于 100，最多 3 位小数，缺省 0 |

明细行数上限随桥 `maxLines`（缺省 500）：

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 子件：存在、允许做 BOM 子件（`bBomSub`）、未停用、有不带自由项的物料，不能是母件本身（400） |
| `base_qty_n` | 基本用量分子，大于 0、不超过 1000000000000、最多 6 位小数 |
| `base_qty_d` | 基本用量分母，规则同上，缺省 1 |
| `comp_scrap` | 子件损耗率（%），规则同 `parent_scrap`，缺省 0 |
| `wip_type` | 供应类型：1 入库倒冲、2 工序倒冲、3 领用、4 虚拟件、5 直接供应，缺省 3。子件是选项类、计划品或 PTO 模型时须为 4（U8 拒绝 409） |
| `wh_code` | 最长 10；存在且未停用（400）；省略时 U8 取存货档案的缺省仓库 |
| `sort_seq` | 子件行号 1 到 99999，同一请求里不能重复；省略的行接在已用的最大行号后面，每次加 10 |
| `optional` | 布尔，缺省 `false`。`true` 为选配子件；母件须是模型（`bInvModel`）或选项类（`bCheckItem`），否则 409「母件不是模型或选项类，子件不能选配」 |
| `mutex_rule` | 互斥规则：1 单选、2 全选、3 任选、4 至少选一，省略取 2。只用于 `optional: true` 的行，否则 400「mutex_rule 只用于选配子件」 |
| `substitutes` | 替代料数组，最多 50 项，字段见下表 |
| `locators` | 定位符数组，最多 50 项，每项 `{"loc": "…"}`，`loc` 必填、最长 255，同一行不能重复（400） |

`substitutes` 每项（字段名不分大小写）：

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 规则同子件；不能是该行子件本身（400「替代料不能是子件本身」）、不能是母件本身（400「替代料不能是母件本身」），同一行里不能重复（400「替代料存货重复」） |
| `sequence` | 优先级，1 到 10000 的整数，缺省 1 |
| `factor` | 替代系数，大于 0、不超过 1000000000000、最多 6 位小数，缺省 1 |
| `replace_flag` | 布尔，是否替换，缺省 `false`；为 `true` 时替代存货不能是 MPS 件、不能有替换日期（U8 拒绝 409） |
| `eff_begin`、`eff_end` | `yyyy-MM-dd`（不早于 1753-01-01），缺省取该行子件的生效、失效日期；生效晚于失效 400 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom",
 "head": {"inv_code": "I0100", "version_desc": "初版", "eff_date": "2026-01-15"},
 "lines": [{"inv_code": "I0001", "base_qty_n": 2, "base_qty_d": 1, "wip_type": 3,
            "substitutes": [{"inv_code": "I0002", "factor": 1}], "locators": [{"loc": "A1"}]}]}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "code": "I0100",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "version": 10,
 "components": [{"line_id": 1000201, "sort_seq": 10, "inv_code": "I0001", "base_qty_n": 2, "base_qty_d": 1}]}
```

- 母件是选项类或 PTO 模型时子件不能带替代料（409，选项类消息「母件是选项类，子件不能带替代料」）；产出品、虚拟件的行同样不能带（U8 拒绝 409）。替代料的表体自定义项不经接口写入，新加的为空。
- 新版本状态按 U8 选项「BOM 缺省状态」，一般是 1 未审核。功能权限物料清单卡片「增加」`BO01001N`（403）。
- 响应另给 `version`、`lines`（子件行数）、`components`（每行 `line_id`、`sort_seq`、`inv_code`、`base_qty_n`、`base_qty_d`）。U8 拒绝 409 `u8_rejected`（原文第一行）。通用规则见[新增](../../guide/vouchers.md#create)。

结果确认失败：

| 情形 | 错误 |
| --- | --- |
| 新版本已建成，但替代料或定位符与请求不符 | 504 `outcome_unknown`，消息带 `BomId`。请先读取该版本核对，不要直接重发 |
| 存在该版本但无法确认是否本次新建 | 504 `outcome_unknown` |
| 一行都没有 | IPC 错误 503，其他 504 |

504 时不要重投，先按列表核对。可带 `Idempotency-Key`，见[幂等](../../guide/writes.md#idempotency)。

## 修改 {#update}

修改未审核标准 BOM 的表头和明细行，按 `sort_seq` 定位行。

```op
POST vouchers/update
type: bom
```

<!-- fields update -->

| 项 | 规则 |
| --- | --- |
| 表头 | 只收 `version_desc`、`eff_date`、`parent_scrap`，规则同新增。改了 `eff_date` 且与该母件其他版本相同 409；子件生效日期等于旧版本日期或早于新日期的，跟到新日期 |
| `update` 行 | 须带 `sort_seq` 并至少再改一个字段，可改 `base_qty_n`、`base_qty_d`、`comp_scrap`、`wip_type`、`wh_code`、`remark`、`op_seq`、`optional`、`mutex_rule`、`substitutes`、`locators`，未送的保持现值 |
| `update` 行的限制 | 带 `inv_code` 400「不能修改存货编码，请删除该行后新增」；`wh_code`、`remark` 不能改成空（400） |
| `delete` 行 | 只能有 `op` 和 `sort_seq` |
| `add` 行 | 字段同新增的行；`sort_seq` 不能与现有行重复（400「sort_seq 已存在」），省略时取最大行号加 10 |
| 通用 | `sort_seq` 重复 400「明细行重复」，不存在 400「明细行不存在」，删光 400「不能删除全部明细」；新增或改过的行按新增规则查存货和仓库 |
| `optional`、`mutex_rule` | `optional: false` 时互斥改回 2；已是选配的行可只送 `mutex_rule`，改完后不是选配时带 `mutex_rule` 400「mutex_rule 只用于选配子件」 |
| `substitutes`、`locators` | `update` 行带了就整组替换该行现有的（空数组清空），没带保留现有的；只改它们的 `update` 行也算改了字段；`add` 行形状同新增 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "id": 1000200,
 "lines": [{"op": "update", "sort_seq": 10, "base_qty_n": 3}]}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "code": "I0100",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "version": 10,
 "components": [{"line_id": 1000201, "sort_seq": 10, "inv_code": "I0001", "base_qty_n": 3, "base_qty_d": 1}]}
```

- 只改未审核、未进审批流的标准 BOM：已审核 409 `state_mismatch`「已审核的物料清单不能修改」，停用 409，受审批流控制 409 `workflow_enabled`。功能权限「修改」`BO01001M`。
- 任何一行带分段损耗或自由项（读取里 `client_only` 为 `"1"`）时 409 `state_mismatch`「第 n 行带分段损耗或自由项（子件或替代料），请在 U8 客户端修改」，不论本次是否改那一行。
- 行带辅计量（`aux_unit` 非空）时该行不能改 `base_qty_n` / `base_qty_d`，409「第 n 行带辅计量，用量请在 U8 客户端修改」。
- 响应同新增。通用规则见[修改](../../guide/vouchers.md#update)。
- 保存后接口回读比对：调用异常且不一致 504 `outcome_unknown`；U8 返回成功却不一致同样 504；生产制造服务未启动 503 `u8_unavailable`（回读已是目标状态时按成功返回）。

## 删除 {#delete}

删除一个未审核的标准 BOM 版本。

```op
POST vouchers/delete
type: bom
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "id": 1000200}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "deleted": true, "code": "I0100"}
```

| 拒绝 | 错误 |
| --- | --- |
| 已审核 | 409 `state_mismatch`「已审核的物料清单不能删除」 |
| 已停用 | 409 `state_mismatch`「已停用的物料清单不能删除」 |
| 受审批流控制 | 409 `workflow_enabled` |
| 被单据引用 | 409「X已引用该物料清单，不能删除」 |
| 是该母件最后一个标准 BOM 且还有替代 BOM 或共享 BOM | 409 `u8_rejected`（U8 拒绝） |

- 引用方 X 依次查：生产订单、委外订单、组装 / 拆卸 / 形态转换单、配比出库单、调拨单。U8 删除本身不查这些引用，由接口挡住。
- 功能权限「删除」`BO01001D`；响应另带 `code`（母件）。
- 接口在新连接上确认已不在；未删掉时调用异常 504、IPC 错误 503、U8 返回成功却仍在 504。

## 审核与弃审 {#verify}

审核或弃审标准 BOM 版本。

```op
POST vouchers/verify
type: bom
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "id": 1000200, "action": "verify"}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "action": "verify",
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15", "closed": false}}
```

- 审核只收未审核，弃审只收已审核，停用的 409「物料清单已停用」；受审批流控制 409 `workflow_enabled`。
- 审核需要 `BO01001A`，弃审需要 `BO01001UA`。缺少对应功能权限返回 403 `no_permission`。
- 审核时 U8 会顺延同一母件其他版本的失效日期；弃审时 U8 不查生产订单是否在用这个版本，接口也不拦。
- 接口在新连接上回读 `Status`，没到目标时：调用异常 504，IPC 错误 503，U8 返回成功却不符 504。响应带 `state`（同读取）。成功判定见[审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 走 U8 API 框架：新增 `BomAdd`，修改 `BomUpdate`，审核 `BomAuditing`、弃审 `BomUnauditing`（参数是母件 `PartId`、1、版本号字符串），删除 `BomDelete`（参数同审核）。U8 API 自行提交，不在接口的事务里。
- 新增每行的其他标志按 U8 缺省送：变动用量、偏置期 0、计划比例 100、非产出品、计成本、非选配、互斥全部、产出类型 1、不带分段损耗、不关联成本在制；选配、互斥按 `optional`、`mutex_rule`。缺了 U8 保存时报 `CheckStructureIntegrity`。
- 新增的结果确认：U8 不把新 `BomId` 写回实体，接口在新连接上按（母件、版本、主 BOM）找。U8 返回成功时认创建时间不早于调用前数据库时间的那一行；调用中途异常或 IPC 错误时还要制单人是本操作员、行号、子件和用量分子逐行相同。
- 修改的闸门由接口做（U8 API 本身不查状态）。接口读出现有全部行和每行的标志，叠上本次修改，以差异更新（`UpdateByDiff=true`）送全部行：U8 按行号更新，未送的行号删除（不带差异更新时 U8 整表替换）。差异更新对行上附属内容的处理决定了哪些清单能改：

| 行上带的内容 | 差异更新时 U8 的处理 | 接口 |
| --- | --- | --- |
| 替代料（`bom_opcomponentsub`） | 按物料对上已有的，未送的删除 | 每行重送现有的（保留）；行上带了 `substitutes` 时换成给的 |
| 定位符（`bom_opcomponentloc`） | 按 `DLoc` 对上已有的，未送的删除 | 每行重送现有的（保留）；行上带了 `locators` 时换成给的 |
| 分段损耗（`bom_opcomponentscrap`） | 接口不能送分段损耗 | 拒绝（409） |
| 子件、替代料的自由项 | 按送来的 `DInvCode` 和自由项重取物料；接口不送自由项，会变成不带自由项的物料 | 拒绝（409） |
| 表体自定义项（`Define22`…`Define37`） | 只写送了的，未送保留原值 | 可以改，自定义项不变 |
| 领料部门（`DrawDeptCode`） | 只在送了 `DDeptCode` 时写 | 可以改，部门不变 |
| 辅计量（`AuxUnitCode`） | 只在送了辅计量单位时写，未送保留单位、辅用量和换算率；改主用量时辅用量不重算 | 可以改，但该行不能改 `base_qty_n` / `base_qty_d` |

- 删除的引用查询列：`mom_orderdetail.BomId`、`OM_MODetails.BomId`、`AssemVouch.BomId`、`MatchVouch.BomId` 或表体 `MatchVouchs.Bomid`、`TransVouch.BomId`。
- 状态列 `Status`：1 未审核、3 已审核、4 停用；`IsWFControlled=1` 为审批流控制。母件物料主键 `bas_part.PartId`，子件行主键 `OpComponentId`。
- U8 修改物料清单时不把替代料的变化带到已有的生产订单。
- 修改回读比对的项：表头版本说明、生效日期、母件损耗率，行数，每行行号、工序行号、子件、用量分子分母、子件损耗率、供应类型、仓库、备注、生效和失效日期，接口送的全部标志（变动用量、偏置期、计划比例、产出品、计成本、选配、互斥、产出类型、成本在制关联），以及替代料（存货、优先级、系数、替换标志、起止日期）和定位符。按替代料物料对上已有的，保留原有的表体自定义项。

</details>

---
title: 物料清单
summary: 母件的标准 BOM 版本和替代 BOM：新增、修改、审核和删除。
types: bom
---

物料清单（`bom`）描述母件的子件构成及用量。接口支持两类清单，不做停用：

| 类型 | 区分方式 | 生产订单怎样用 |
| --- | --- | --- |
| 标准 BOM（`bom_type` 1，缺省） | 版本号 `version`，带版本生效日期 | 缺省按开工日期有效的版本展开 |
| 替代 BOM（`bom_type` 2） | 替代标识 `ident_code`，没有版本号和版本生效日期 | 行上给 `bom_ident` 时按它展开 |

见[生产订单](production-order.md)。母件、子件和替代料都按「存货编码 + 自由项 `free1`–`free10`」认物料。

读取和列表登录 U8 子系统 `SA`，新增、修改、审核、弃审和删除登录 `BO`。远程生产制造服务未运行（IPC 不可达）时写入返回 503 `u8_unavailable`。

清单没有单号，`code` 是母件存货编码，`id` 是 `bom_bom.BomId`。修改、删除时行按 `sort_seq` 定位，不使用 `line_id`。清单模块 `BO` 不按存货数据权限过滤。

## 读取 {#load}

按 `BomId` 读取一张标准 BOM 或替代 BOM。客户、订单等专用清单 400「只支持标准 BOM 和替代 BOM」。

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
| 表头 | `bom_id`、`bom_type`（`"1"` 标准、`"2"` 替代）、`ident_code`、`ident_desc`（替代 BOM）、`free1`–`free10`（母件自由项，有值才有）、`inv_code`、`inv_name`、`inv_std`、`part_id`（母件物料主键）、`version`、`version_desc`、`eff_date`、`end_date`、`status`（1 未审核、3 已审核、4 停用）、`verifier`、`verified_at`、`parent_scrap`、`wf`、`created_by`、`created_at`、`modified_by`、`modified_at`、`ufts`（十进制） |
| 每行 | `line_id`（子件行主键）、`sort_seq`、`op_seq`、`inv_code`、`free1`–`free10`（有值才有）、`inv_name`、`inv_std`、`base_qty_n`、`base_qty_d`、`comp_scrap`、`wip_type`、`wh_code`、`dept_code`、`eff_beg`、`eff_end`、`remark`、`fv_flag`、`product_type`、`byproduct_flag`、`offset_days`、`plan_rate`、`accu_cost_flag`、`optional_flag`、`mutex_rule`、`cost_wip_rel`、`aux_unit`、`client_only`、`substitutes`、`locators` |
| `substitutes`（每行，没有为空数组） | `sequence`（优先级，整数）、`inv_code`、`free1`–`free10`（有值才有）、`factor`（替代系数，数）、`replace_flag`（布尔）、`eff_begin`、`eff_end`（`yyyy-MM-dd`，库里为空时 null）；表体自定义项 `Define22`…`Define37` 有值的放在 `defines`（键 `define22`…，文本、数或日期） |
| `locators`（每行） | 定位符数组，每项 `sort_seq`、`loc` |

- `state.verified` 是 `status` 为 3，`state.closed` 是 `status` 为 4。
- 响应顶层：标准 BOM 给 `version`；替代 BOM 给 `bom_type`（2）和 `ident_code`，不给 `version`。
- `client_only` 为 `"1"` 表示该行带分段损耗：分段只能在 U8 客户端改，其他内容可以经接口改，见[修改](#update)。
- 返回结构、字段裁剪和 `masked_fields` 见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出标准 BOM 版本或替代 BOM。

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
| `doc_date` | 版本生效日期；替代 BOM 为 null |
| `maker` | 制单人编码 |
| `verified`、`closed`、`closer` | `verified` 是已审核状态，`closed` 是停用状态，`closer` 是停用人 |
| 附加列 | `bom_type`、`ident_code`、`ident_desc`、`version`、`version_desc`、`end_date`、`status`、`wf`、`created_at`、`modified_at` |

- `filter.bom_type`：1 只列标准 BOM（缺省），2 只列替代 BOM。替代 BOM 没有日期，请勿同时传入日期范围。
- 过滤、增量和续读规则见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

为一个母件新建一个标准 BOM 版本或一张替代 BOM。

```op
POST vouchers/create
type: bom
```

<!-- fields create -->

只列有约束的字段；另外 `version_desc`、`remark` 最长 255，`op_seq` 最长 4、缺省 `0000`；`free1`–`free10` 最长 20。

表头：

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 母件存货：存在、允许做 BOM 母件（`bBomMain`；模型、选项类不必是自制件）、在登录日期未停用、有所给自由项的物料（`bas_part`；没给自由项时是不带自由项的物料），否则 400 |
| `free1`–`free10` | 母件的自由项 |
| `bom_type` | 1 标准 BOM（缺省），2 替代 BOM |
| `ident_code` | 替代 BOM 必填，最长 20；该母件已有同标识的替代 BOM 409 `state_mismatch`。标准 BOM 不收（400） |
| `ident_desc` | 替代标识说明，最长 60，只用于替代 BOM |
| `version` | 正整数。省略时取该母件现有标准 BOM 的最大版本加版本增量（读不到按 10）；给了且已存在 409 `state_mismatch`「物料清单版本已存在」 |
| `eff_date` | 只用于标准 BOM（`version`、`version_desc` 相同，替代 BOM 给了 400）。`yyyy-MM-dd`（不早于 1753-01-01），缺省登录日期；与该母件其他版本的生效日期相同 409 `state_mismatch` |
| `parent_scrap` | 母件损耗率（%），0 到小于 100，最多 3 位小数，缺省 0 |

明细行数上限随桥 `maxLines`（缺省 500）：

| 字段 | 规则 |
| --- | --- |
| `inv_code` | 子件：存在、允许做 BOM 子件（`bBomSub`）、未停用、有所给自由项的物料。标准 BOM 的子件不能是母件本身（400） |
| `free1`–`free10` | 子件的自由项；同一存货自由项不同的是不同物料 |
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
| `inv_code` | 规则同子件；不能是该行子件本身（400「替代料不能是子件本身」）、不能是母件本身（400「替代料不能是母件本身」），同一行里存货和自由项都相同的不能重复（400「替代料存货重复」） |
| `free1`–`free10` | 替代料的自由项 |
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

替代 BOM 的请求：

```json
{"acc": "801", "operator": "op001", "password": "…", "type": "bom",
 "head": {"inv_code": "I0100", "bom_type": 2, "ident_code": "ALT1", "ident_desc": "替代配方"},
 "lines": [{"inv_code": "I0002", "base_qty_n": 2}]}
```

- 母件须先有未停用的标准 BOM 方可建替代 BOM，否则 409 `state_mismatch`。
- 母件是选项类或 PTO 模型时子件不能带替代料（409，选项类消息「母件是选项类，子件不能带替代料」）；产出品、虚拟件的行同样不能带（U8 拒绝 409）。替代料的表体自定义项不经接口写入，新加的为空。
- 新版本状态按 U8 选项「BOM 缺省状态」，一般是 1 未审核。功能权限物料清单卡片「增加」`BO01001N`（403）。
- 响应另给 `version`（替代 BOM 是 `bom_type` 和 `ident_code`）、`lines`（子件行数）、`components`（每行 `line_id`、`sort_seq`、`inv_code`、`base_qty_n`、`base_qty_d`）。U8 拒绝 409 `u8_rejected`（原文第一行）。通用规则见[新增](../../guide/vouchers.md#create)。

结果确认失败：

| 情形 | 错误 |
| --- | --- |
| 新版本已建成，但替代料或定位符与请求不符 | 504 `outcome_unknown`，消息带 `BomId`。请先读取该版本核对，请勿直接重发 |
| 存在该版本但无法确认是否本次新建 | 504 `outcome_unknown` |
| 一行都没有 | 组件不可用 503，其余 504 |

504 时请勿重试，先按列表核对。可带 `Idempotency-Key`，见[幂等](../../guide/writes.md#idempotency)。

## 修改 {#update}

修改未审核物料清单的表头和明细行，按 `sort_seq` 定位行。

```op
POST vouchers/update
type: bom
```

<!-- fields update -->

| 项 | 规则 |
| --- | --- |
| 表头 | 标准 BOM 收 `version_desc`、`eff_date`、`parent_scrap`，替代 BOM 收 `ident_desc`、`parent_scrap`，规则同新增；给了另一类的字段 400。`bom_type`、`ident_code`、`version` 和自由项不能改。修改 `eff_date` 且与该母件其他版本相同 409；子件生效日期等于旧版本日期或早于新日期的，跟到新日期 |
| `update` 行 | 须带 `sort_seq` 并至少再改一个字段，可改 `base_qty_n`、`base_qty_d`、`comp_scrap`、`wip_type`、`wh_code`、`remark`、`op_seq`、`optional`、`mutex_rule`、`substitutes`、`locators`，未送的保持现值 |
| `update` 行的限制 | 带 `inv_code` 400「不能修改存货编码，请删除该行后新增」，自由项同样不能改；`wh_code`、`remark` 不能改成空（400） |
| `delete` 行 | 只能有 `op` 和 `sort_seq` |
| `add` 行 | 字段同新增的行；`sort_seq` 不能与现有行重复（400「sort_seq 已存在」），省略时取最大行号加 10 |
| 通用 | `sort_seq` 重复 400「明细行重复」，不存在 400「明细行不存在」，删光 400「不能删除全部明细」；新增或改过的行按新增规则查存货和仓库 |
| `optional`、`mutex_rule` | `optional: false` 时互斥改回 2；已是选配的行可只送 `mutex_rule`，改完后不是选配时带 `mutex_rule` 400「mutex_rule 只用于选配子件」 |
| `substitutes`、`locators` | `update` 行带了就整组替换该行现有的（空数组清空），没带保留现有的；仅修改它们的 `update` 行也算修改了字段；`add` 行形状同新增 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "bom", "id": 1000200,
 "lines": [{"op": "update", "sort_seq": 10, "base_qty_n": 3}]}
```

```json 响应
{"ok": true, "type": "bom", "id": 1000200, "code": "I0100",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1, "version": 10,
 "components": [{"line_id": 1000201, "sort_seq": 10, "inv_code": "I0001", "base_qty_n": 3, "base_qty_d": 1}]}
```

- 只改未审核、未进审批流的物料清单：已审核 409 `state_mismatch`「已审核的物料清单不能修改」，停用 409，受审批流控制 409 `workflow_enabled`。功能权限「修改」`BO01001M`。
- 处理期间清单已被其他会话修改时 409 `state_mismatch`，不保存，请重新读取后再提交。
- 行带分段损耗（读取里 `client_only` 为 `"1"`）时，分段原样保留，接口不能改分段；`comp_scrap` 可以改，但不会改变分段里的损耗率。
- 行带辅计量（`aux_unit` 非空）时改 `base_qty_n`，辅用量或换算率由 U8 按计量单位组重算。
- 响应同新增。通用规则见[修改](../../guide/vouchers.md#update)。
- 保存后接口回读比对：调用异常且不一致 504 `outcome_unknown`；U8 返回成功却不一致同样 504；生产制造服务未启动 503 `u8_unavailable`（回读已是目标状态时按成功返回）。

## 删除 {#delete}

删除一张未审核的物料清单。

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
| 是该母件最后一个标准 BOM 且存在替代 BOM 或共享 BOM | 409 `u8_rejected`（U8 拒绝） |

- 引用方 X 依次查：生产订单、委外订单、组装 / 拆卸 / 形态转换单、配比出库单、调拨单。U8 删除本身不查这些引用，由接口挡住。
- 功能权限「删除」`BO01001D`；响应另带 `code`（母件）。
- 接口在新连接上确认已不在；提交前 U8 拒绝 409、组件不可用 503，提交阶段异常或回读仍在时 504 `outcome_unknown`。

## 审核与弃审 {#verify}

审核或弃审物料清单。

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
- 审核标准 BOM 时 U8 会顺延同一母件其他版本的失效日期，审核替代 BOM 不影响标准 BOM；弃审时 U8 不查生产订单是否在用这个版本，接口也不拦。
- 接口在新连接上回读 `Status`，已知业务拒绝直接返回 409 `u8_rejected`，组件不可用返回 503 `com_unavailable`，提交阶段异常或回读不符返回 504 `outcome_unknown`。响应带 `state`（同读取）。成功判定见[审核](../../guide/vouchers.md#verify)。

<details markdown="1"><summary>U8 实现</summary>

- 全部写操作均走 U8 客户端使用的业务对象（`BomEntity`）与业务函数调度器（`BOMExecutor`）：新增、修改、删除在 U8 事务内执行 `BFStandardBom_Save`（标准 BOM）或 `BFSubstituteBom_Save`（替代 BOM），审核与弃审先装载读取 `StrUfts` 再执行 `BFBomStateProcess_ChangeState`（内部自带 `RequiresNew` 事务）。全部写操作由 U8 事务自行提交，不在接口的 `CoTrans` 中。
- 新增每行的标志按 U8 缺省写入：变动用量、偏置期 0、计划比例 100、非产出品、计成本、非选配、互斥全部、产出类型 1、不关联成本在制；选配、互斥按 `optional`、`mutex_rule`。缺项时 U8 在 `CheckStructureIntegrity` 拒绝。
- 新增的结果确认：接口在新连接上按（母件、版本）查找，替代 BOM 按（母件、替代标识）查找。保存返回成功时认创建时间不早于调用前数据库时间的那一行；提交阶段异常时须同时核对制单人为当前操作员、行号、子件和用量分子逐行一致。
- 修改的闸门由接口做（U8 保存时不查状态）。接口读出现有全部行和每行的标志，叠上本次修改，按行号写回，目标里没有的行号删除。写入前按行版本（`Ufts`）核对表头、行、替代料和定位符，读取之后已被其他会话修改的不保存。行上附属内容的处理：

| 行上带的内容 | 写回时的处理 | 接口 |
| --- | --- | --- |
| 替代料（`bom_opcomponentsub`） | 按物料对上已有的，目标里没有的删除 | 每行带上现有的（保留）；行上带了 `substitutes` 时替换为传入值 |
| 定位符（`bom_opcomponentloc`） | 按内容对上已有的，目标里没有的删除 | 每行带上现有的（保留）；行上带了 `locators` 时替换为传入值 |
| 分段损耗（`bom_opcomponentscrap`） | 不处理 | 可以改其他内容，分段不变；接口不能改分段 |
| 子件、替代料的自由项 | 按存货编码和自由项重取物料 | 每行带上现有的自由项（保留） |
| 表体自定义项（`Define22`…`Define37`） | 不写，保留原值 | 可以改，自定义项不变 |
| 领料部门（`DrawDeptCode`） | 不写，保留原值 | 可以改，部门不变 |
| 辅计量（`AuxUnitCode`） | 不写，保留单位；改主用量时按计量单位组重算辅用量或换算率 | 可以改 |

- 删除的引用查询列：`mom_orderdetail.BomId`、`OM_MODetails.BomId`、`AssemVouch.BomId`、`MatchVouch.BomId` 或表体 `MatchVouchs.Bomid`、`TransVouch.BomId`。
- 状态列 `Status`：1 未审核、3 已审核、4 停用；`IsWFControlled=1` 为审批流控制。母件物料主键 `bas_part.PartId`，子件行主键 `OpComponentId`。
- U8 修改物料清单时不将替代料的变化同步至已有的生产订单。
- 修改回读比对的项：表头版本说明、生效日期（替代 BOM 是标识说明）、母件损耗率，行数，每行行号、工序行号、子件、用量分子分母、子件损耗率、供应类型、仓库、备注、生效和失效日期，接口送的全部标志（变动用量、偏置期、计划比例、产出品、计成本、选配、互斥、产出类型、成本在制关联），以及替代料（存货、自由项、优先级、系数、替换标志、起止日期）和定位符。按替代料物料对上已有的，保留原有的表体自定义项。

</details>

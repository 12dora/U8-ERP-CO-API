---
title: 生产、成本与质量报表
summary: 物料清单、生产订单、产成品入库、检验统计，以及成本核算的单位成本、期间数据和成本明细。
---

本页报表分三组，所有报表只查数据库，不调用 U8 组件，也不写数据：

- 生产类：`bom`、`mo_progress`、`mo_consumption`、`mo_lines`、`mo_allocations`、`material_check`、`production_daily`。
- 质量统计：`qm_indicators`、`qm_pass_rate`。
- 成本类：`cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip`。

公共参数、翻页和金额格式见 [报表通用参数](overview.md)。

各组的共同约定写在下面三个小节。每张报表的权限写在卡片末尾，字段权限均不遮蔽（只有数量或没有对应的字段权限对象）。

### 生产类报表 {#mo-common}

`production_daily`、`mo_progress`、`mo_consumption` 是聚合结果，没有游标（不收 `after`）。最多返回 `limit` 行，超过时 `truncated` 为 true。响应都有 `ok`、`items`、`count`、`truncated`。

- 数量是六位小数，单位是存货主计量单位（`unit`）。吨、万件等换算以及完工率、单耗、差异都由调用方算。
- `production_daily`、`mo_progress`、`mo_consumption`、`mo_lines` 必须提供 `date_from`，`date_to` 缺省为登录日期，早于 `date_from` 时返回 400 `bad_request`。`mo_allocations` 的两个日期均可省略，缺省不限。`material_check` 不收 `date_from`，`as_of` 和 `date_to` 均缺省为登录日期。
- 数据权限按存货逐行过滤，只统计有权限的行（比单据级「表体有一行放行就保留」更严）。受控而没有授权的对象使结果为空，不报错。
- 数据权限对象：
  - `production_daily` 同产成品入库单（部门、仓库、存货必需；客户、供应商、业务员、收发类别可空）。
  - `mo_progress`、`mo_consumption`、`mo_lines` 同生产订单（存货必需；部门、仓库可空）。
  - `mo_allocations`、`material_check` 见各自页面内容。

### 质量统计报表 {#qm-common}

`qm_indicators`、`qm_pass_rate` 读来料检验单（QM03）和产品检验单（QM04）。两类分开统计，`kind` 必填：`incoming` 来料、`product` 产品。其他检验单（QM15）不统计。

- 缺省只算已审核；`include_unverified` 为 true 时连未审核的一起算。
- `date_from` 必填，`date_to` 缺省为 `date`，两端含当天，`date_from` 晚于 `date_to` 时返回 400。
- `inv`、`vendor` 各 1 到 20 个编码（每个 1 到 60 个字符），`inv_class` 是存货分类编码前缀（含下级）。
- `vendor` 和 `group_by=vendor` 只能和 `kind=incoming` 一起用，否则返回 400。
- 数量和统计值（均值、标准差）是六位小数。比率不在响应里，由调用方自行计算。
- 数据权限按检验单表头：来料按供应商（可空）和存货（必需），产品按存货。有功能权限但数据权限受限时，只统计授权范围内的检验单，不返回 403。操作员没有对应 `kind` 的功能权限时返回 403。

### 成本报表 {#cost-common}

`cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip` 是单账套的成本管理（CA）数据。

- 金额是本币两位小数，数量六位小数，单位成本六位小数（元 / 主计量单位），日期 `yyyy-MM-dd`，期间 `yyyy-MM`。
- 响应里值为 null 的顶层字段不出现，明细里的 null 正常给出。
- `cost_unit` 按期间范围取；`ca_inputs` 每张表按 `limit` 截断（`count` 是全部行数）；`cost_finished`、`cost_wip` 键集翻页。
- 数据权限条件加在清单行上，行变少正常返回 200。
- 成本要素编码：0 材料费用、1 人工费用、2 辅助费用、3 制造费用、4 其他费用、6 委外加工费、9 共耗费用。响应里的 `element_names` 给出出现过的要素编码对应的名称。

`cost_finished`、`cost_wip` 的行都带下列公共列。`by=item` 另有 `item_code`、`item_name`（成本项目）。

| 列 | 含义 |
| --- | --- |
| `period` | 期间 `yyyy-MM` |
| `object_id` | 成本核算对象号 |
| `batch` | 批号 |
| `cost_center`、`cost_center_name` | 成本中心 |
| `inv_code`、`inv_name`、`unit` | 产品存货、产品主计量单位 |
| `mo_code`、`mo_line` | 生产订单号、行号；没有订单时 `mo_line` 为 null |
| `element` | 成本要素编码 |
| `item_code`、`item_name` | 成本项目，仅 `by=item`。材料要素（0）的成本项目是子件物料：取子件的存货编码和名称，废品回收行名称为「废品回收」。<br>其他要素的名称取当期成本项目，当期没有时取该年度的成本项目定义，都没有时为 null |

## 物料清单 {#bom}

按生效日期读取母件的已审核物料清单，可多层展开。

```op
POST reports/bom
```

<!-- params -->

不分页：最多返回 `limit` 行，超出时 `truncated` 为 true。

**输出**

| 列 | 含义 |
| --- | --- |
| `parent`、`as_of`、`levels` | 回显查询条件 |
| `bom_id`、`version` | 命中的物料清单 id、整数版本号 |
| `truncated` | 是否被 `limit` 截断 |
| `items[].level` | 层级 |
| `items[].parent` | 这一层的母件 |
| `items[].component`、`items[].name`、`items[].spec` | 子件编码、名称、规格 |
| `items[].sort` | 序号 |
| `items[].qty_n`、`items[].qty_d` | 基本用量的分子、分母 |
| `items[].qty` | 每 1 个根母件累计需要的数量：全精度相乘后保留六位小数，不含损耗率；分母为 0 时为 null |
| `items[].path` | 展开路径，从根母件到本子件，形如 `/I0001/I0002/` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "parent": "I0001", "as_of": "2026-09-30", "levels": 2}
```

```json 响应
{"ok": true, "parent": "I0001", "as_of": "2026-09-30", "levels": 2, "bom_id": 501, "version": 2,
 "items": [{"level": 1, "parent": "I0001", "component": "I0002", "name": "样品原料", "spec": "20kg", "sort": 1, "qty_n": 2.0, "qty_d": 1.0, "qty": 2.0, "path": "/I0001/I0002/"},
  {"level": 2, "parent": "I0002", "component": "I0003", "name": "样品辅料", "spec": "5kg", "sort": 1, "qty_n": 1.0, "qty_d": 4.0, "qty": 0.5, "path": "/I0001/I0002/I0003/"}],
 "truncated": false}
```

- 该日期没有已审核的物料清单返回 404 `not_found`。
- 同一存货有多个物料（自由项不同）时，先取不带自由项的，再取最高版本。
- 按层级、母件、序号、子件排序。已在路径上的子件不再展开（防环）；每个母件只查一次。

**权限**：需要 `BO01001Q`。清单模块 `BO` 不按存货数据权限过滤母件和子件。

## 生产订单完工状况 {#mo_progress}

按订单行列出生产订单的数量、合格入库数量和状态。共同约定见 [生产类报表](#mo-common)。

```op
POST reports/mo_progress
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `count`、`truncated` | 返回行数；是否被 `limit` 截断 |
| `items[].mo_code`、`items[].mo_line` | 生产订单号、行号 |
| `items[].create_date`、`items[].start_date`、`items[].due_date` | 制单、开工、完工日期；`due_date` 可为 null |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | 产品存货、计量单位 |
| `items[].dept_name` | 生产部门 |
| `items[].qty` | 订单数量 |
| `items[].qualified_in` | 合格入库数量累计，含不良品处理单入库的合格量 |
| `items[].closed` | 是否已关闭 |
| `items[].status` | `closed` 已关闭、`open` 已审核生产中、`planned` 未审核的计划 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "open_only": true}
```

```json 响应
{"ok": true, "count": 1, "truncated": false,
 "items": [{"mo_code": "0000000201", "mo_line": 1, "create_date": "2026-09-02", "start_date": "2026-09-05", "due_date": "2026-09-20",
   "inv_code": "I0001", "inv_name": "样品物料", "unit": "千克", "dept_name": "生产部", "qty": 500.0, "qualified_in": 320.0, "closed": false, "status": "open"}]}
```

- `date_from`、`date_to` 按订单制单日期取区间。按制单日期、订单号、行号排序。
- 订单行没有单独的「锁定」状态，`status` 不会出现 `locked`。
- 合格入库量达到订单数量时订单行自动关闭，所以 `closed` 行的 `qualified_in` 可以大于或小于 `qty`（超产、人工关闭）。

**权限**：功能权限 `MO04005_01`；数据权限：存货必需，部门、仓库可空。

## 生产订单用料分析 {#mo_consumption}

按母件（产品）和子件（材料）列出区间内已审核生产订单的标准用量和已领数量。共同约定见 [生产类报表](#mo-common)。

```op
POST reports/mo_consumption
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `count`、`truncated` | 返回行数；是否被 `limit` 截断 |
| `items[].parent_code`、`items[].parent_name`、`items[].parent_unit` | 母件存货、计量单位 |
| `items[].mo_count`、`items[].mo_qty` | 订单张数、订单数量合计 |
| `items[].qualified_in` | 合格入库合计 |
| `items[].comp_code`、`items[].comp_name`、`items[].comp_unit` | 子件存货、计量单位 |
| `items[].bom_qty` | 子件标准用量合计；已按订单数量折算 |
| `items[].issued_qty` | 子件已领数量合计，U8 累计 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "parent": ["I0001"]}
```

```json 响应
{"ok": true, "count": 1, "truncated": false,
 "items": [{"parent_code": "I0001", "parent_name": "样品物料", "parent_unit": "千克", "mo_count": 2, "mo_qty": 800.0, "qualified_in": 760.0,
   "comp_code": "I0002", "comp_name": "样品原料", "comp_unit": "千克", "bom_qty": 1600.0, "issued_qty": 1520.0}]}
```

- `date_from`、`date_to` 按订单制单日期取区间。按母件、子件编码排序。
- 只含已审核（含已关闭）的订单行。未审核的计划行没有领料，副产品不是耗用，均不计。
- 母件的 `mo_count`、`mo_qty`、`qualified_in` 在各子件行上重复；已先按订单行合计再连子件，不会被子件行数翻倍。
- 标准单耗 = `bom_qty ÷ mo_qty`，实际单耗 = `issued_qty ÷ qualified_in`，由调用方算。子件与母件的单位可能不同（如 KG、千克），按 `comp_unit` 换算。

**权限**：功能权限 `MO04005_01`、`MO03005Q` 任一；数据权限同生产订单，按母件订单行过滤。

## 生产订单明细 {#mo_lines}

按订单行列出生产订单明细，可翻页读全。

```op
POST reports/mo_lines
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_field`、`date_from`、`date_to` | 回显查询条件 |
| `items[].mo_id`、`items[].line_id` | 生产订单 id、订单行 id |
| `items[].mo_code`、`items[].mo_line` | 订单号、行号 |
| `items[].create_date`、`items[].start_date`、`items[].due_date` | 制单、开工、完工日期 |
| `items[].inv_code`、`items[].inv_name`、`items[].inv_std`、`items[].unit` | 产品存货 |
| `items[].mo_class` | 订单类别。`standard` 为标准订单，`nonstandard` 为非标准订单，其他类别或未填写时为 `null` |
| `items[].dept_code`、`items[].dept_name` | 生产部门 |
| `items[].wh_code`、`items[].wh_name` | 预入仓库 |
| `items[].qty` | 订单数量 |
| `items[].qualified_in` | 合格入库数量累计 |
| `items[].declared_qty` | 报检数量 |
| `items[].status`、`items[].closed` | 状态（同 [`mo_progress`](#mo_progress)）、是否已关闭 |
| `items[].issued_qty` | 子件已领数量合计，仅 `include_issued` 为 true 时给出 |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "date_field": "start", "status": ["open"], "include_issued": true}
```

```json 响应
{"ok": true, "date_field": "start", "date_from": "2026-09-01", "date_to": "2026-09-30",
 "items": [{"mo_id": 601, "line_id": 7001, "mo_code": "0000000201", "mo_line": 1, "create_date": "2026-09-02", "start_date": "2026-09-05", "due_date": "2026-09-20",
   "inv_code": "I0001", "inv_name": "样品物料", "inv_std": "25kg", "unit": "千克", "dept_code": "D901", "dept_name": "生产部", "wh_code": "W01", "wh_name": "原料库",
   "qty": 500.0, "qualified_in": 320.0, "declared_qty": 320.0, "status": "open", "closed": false, "issued_qty": 980.0}],
 "next": null}
```

- 区间最多 366 天，超过返回 400 `bad_request`。
- 按所选日期、订单、订单行升序。游标不能跨 `date_field` 使用，否则 400。
- `issued_qty` 是该订单行各子件已领数量直接相加，副产品不计。子件计量单位不同时只用来判断是否领过料，按子件分析用 [`mo_consumption`](#mo_consumption)。
- U8「生产订单明细表」只列已审核且未关闭的订单行，日期条件是开工日期。`date_field=start`、`status=["open"]` 为同一范围。

**权限**：功能权限 `MO04002_01`；数据权限同生产订单，按订单行过滤。

## 生产订单子件明细 {#mo_allocations}

按子件行列出生产订单的应领、已领和未领数量，可带现存量、在途和缺料。副产品不列。

```op
POST reports/mo_allocations
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `date_field` | 回显日期口径 |
| `items[].mo_id`、`items[].line_id`、`items[].allocate_id` | 生产订单 id、订单行 id、子件行 id |
| `items[].mo_code`、`items[].mo_line`、`items[].mo_class` | 订单号、行号、类别（`standard`、`nonstandard`，其他类别或未填写时为 `null`） |
| `items[].status`、`items[].closed` | 订单行状态（同 [`mo_progress`](#mo_progress)）、是否已关闭 |
| `items[].inv_code`、`items[].inv_name` | 产品 |
| `items[].dept_code`、`items[].dept_name` | 生产部门 |
| `items[].seq`、`items[].op_seq` | 子件行号、工序行号 |
| `items[].comp_code`、`items[].comp_name`、`items[].comp_std`、`items[].unit` | 子件及其主计量单位 |
| `items[].wh_code`、`items[].wh_name` | 子件领料仓库 |
| `items[].wip_type` | 供应类型（取值见[物料清单](../production/bom.md)） |
| `items[].demand_date` | 需求日期：子件开始需求日期，空时取订单行开工日期、再取制单日期 |
| `items[].required`、`items[].issued`、`items[].remaining` | 应领数量、已领数量（U8 累计）、未领数量（应领减已领，超领为 0） |
| `items[].has_substitutes` | 是否登记了替代料 |
| `items[].on_hand`、`items[].on_the_way` | `include_stock` 时给出：现存量（不含冻结）、需求日期及以前的预计入库 |
| `items[].other_demand` | `include_stock` 时给出：需求日期及以前的销售订单、发货单未出库数量 |
| `items[].mo_demand` | `include_stock` 时给出：排到本行为止的生产订单子件未领合计 |
| `items[].shortage` | `include_stock` 时给出：本行缺料数量 |
| `next` | 下一页游标 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "status": ["open"], "include_stock": true, "only_short": true}
```

```json 响应
{"ok": true, "date_field": "demand",
 "items": [{"mo_id": 601, "line_id": 7001, "allocate_id": 9001, "mo_code": "0000000201", "mo_line": 1, "mo_class": "standard",
   "status": "open", "closed": false, "inv_code": "I0001", "inv_name": "样品物料", "dept_code": "D901", "dept_name": "生产部",
   "seq": 10, "op_seq": "0000", "comp_code": "I0002", "comp_name": "样品原料", "comp_std": "25kg", "unit": "千克",
   "wh_code": "W01", "wh_name": "原料库", "wip_type": 3, "demand_date": "2026-09-05", "required": 1000.0, "issued": 200.0,
   "remaining": 800.0, "has_substitutes": false, "on_hand": 500.0, "on_the_way": 100.0, "other_demand": 0.0,
   "mo_demand": 800.0, "shortage": 200.0}],
 "next": null}
```

- 按 `date_field` 指定的日期、子件行 id 升序。没有该日期的行不在结果里。游标不能跨 `date_field` 使用。
- `only_open` 只要订单行没有关闭、且应领大于已领的行。
- 现存量、在途、占用的口径和[库存展望](stock.md)相同：冻结不算现存量；订单是否要求已审核按库存选项；`stock_wh` 只取指定仓库，此时没有仓库的采购订单、销售订单不计入。
- **多张订单争用同一库存**：同一子件按需求日期先后累计占用，日期相同按子件行 id。占用包括全部未结生产订单子件（不受本次过滤条件限制），以及需求日期及以前的销售订单、发货单未出库数量。`shortage` = `mo_demand + other_demand − on_hand − on_the_way`，小于 0 记 0，大于 `remaining` 记 `remaining`。
- 本行不计入预计出库（订单状态不计，或领料仓库不在 `stock_wh` 内）时 `mo_demand` 为 null，`shortage` 在未领为 0 时给 0、否则为 null。没有该存货的库存数据权限时库存各列为 null。
- `only_short` 仅返回 `shortage` 大于 0 的行，翻页正常。
- 查询库存时，每批最多处理 500 个存货。单批未结收发记录达到 200000 行时返回 400 `bad_request`「未结单据过多，请缩小查询范围」。

**权限**：功能权限 `MO04002_01`、`MO03005Q` 任一；数据权限同生产订单，按订单行过滤，子件另按存货、仓库过滤。`include_stock` 另需[库存展望](stock.md)的功能权限，库存数据按库存展望的数据权限过滤。

## 用料检查 {#material_check}

给出一组拟生产的产品和数量（尚未下订单），按物料清单算出各子件的需求，并和现存量、在途、已有占用比较。

```op
POST reports/material_check
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `as_of`、`date_to`、`levels` | 回显物料清单日期、供需截止日期、展开层数 |
| `items[].comp_code`、`items[].comp_name`、`items[].comp_std`、`items[].unit` | 子件 |
| `items[].level`、`items[].expanded` | 出现的最浅层级、它的下级子件是否已计入本次清单 |
| `items[].required` | 需求数量，全部产品合计 |
| `items[].on_hand`、`items[].on_the_way`、`items[].demand` | 现存量、截至 `date_to` 的预计入库、预计出库 |
| `items[].available` | `on_hand + on_the_way − demand` |
| `items[].shortage` | 缺料数量：需求超出可用量的部分（可用量为负按 0） |
| `no_bom` | 在 `as_of` 没有已审核主物料清单的产品 |
| `truncated` | 为 true 表示结果不全：任一产品展开超过 5000 行、经过的虚拟件超过 5000 个，或单批物料清单查询达到 50000 行 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "items": [{"inv": "I0001", "qty": 500}], "levels": 3, "date_to": "2026-09-30"}
```

```json 响应
{"ok": true, "as_of": "2026-09-01", "date_to": "2026-09-30", "levels": 3,
 "items": [{"comp_code": "I0002", "comp_name": "样品原料", "comp_std": "25kg", "unit": "千克", "level": 1, "expanded": false,
   "required": 1000.0, "on_hand": 500.0, "on_the_way": 100.0, "demand": 0.0, "available": 600.0, "shortage": 400.0}],
 "no_bom": [], "truncated": false}
```

- 物料清单版本的取法同 [`bom`](#bom)。`levels` 缺省 1（单层）。
- 变动用量 = 母件数量 × 基本用量 × (1 + 子件损耗率) ÷ (1 − 母件损耗率)；固定用量不随母件数量变，也不计母件损耗。
- 副产品不计。有下级清单的虚拟件不列，直接替换为它的子件，不占层数（清单里只有副产品时没有子件可列）。替代料不考虑。
- 多层展开是毛需求：子件自身有库存时不冲减它下级的需求。
- 现存量、在途、占用的口径同 [`mo_allocations`](#mo_allocations)。没有库存数据权限的子件库存各列为 null。
- 查询库存时，每批最多处理 500 个存货。单批未结收发记录达到 200000 行时返回 400 `bad_request`「未结单据过多，请缩小查询范围」。
- 用量分母为 0、变动用量的母件损耗率不小于 100%，或用量计算溢出时，无法计算的子件返回 409 `state_mismatch`。

**权限**：功能权限 `BO01001Q`，另需[库存展望](stock.md)的功能权限。清单模块 `BO` 不控制存货（见 [U8 权限](../../guide/permissions.md)），产品和子件清单不按存货数据权限过滤；库存各列按库存展望的数据权限：没有某子件的库存存货权限时该子件这几列为 null，仓库只计有权限的。

## 产成品入库日报 {#production_daily}

按日（或按月）、按产品（或存货分类）汇总产成品入库的数量和入库单张数。共同约定见 [生产类报表](#mo-common)。

```op
POST reports/production_daily
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `count`、`truncated` | 返回行数；是否被 `limit` 截断 |
| `days` | 区间内有入库的日期个数；同样的过滤条件，不受 `limit` 影响 |
| `items[].date` | 日期 `yyyy-MM-dd`；`group_by=month` 时为 `yyyy-MM` |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | `by=product` 时给出：产品存货、计量单位 |
| `items[].class_code`、`items[].class_name` | `by=class` 时给出：存货分类；不给单位 |
| `items[].qty` | 入库数量合计，红字为负 |
| `items[].docs` | 入库单张数，组内去重 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "day", "by": "product"}
```

```json 响应
{"ok": true, "count": 1, "truncated": false, "days": 1,
 "items": [{"date": "2026-09-12", "inv_code": "I0001", "inv_name": "样品物料", "unit": "千克", "qty": 320.0, "docs": 2}]}
```

- 按日期升序，同日期内数量从大到小，再按编码。
- 日期取表头入库日期。已审核的判断和取日期方式与 [`mgmt/cash_stock`](mgmt.md#mgmt-cash-stock) 的 `production` 段相同，同一自然月数量一致。
- `by=class` 时存货的分类比 `class_grade` 浅则保持其自身分类。

**权限**：功能权限 产成品入库单查询 `ASM0301`；数据权限同产成品入库单，存货按行过滤。

## 检验指标统计 {#qm_indicators}

按（存货，检验指标）汇总检验行：检验次数、数值型检验值的分布、不良次数、逐月走势和最近的不良批次。共同约定见 [质量统计报表](#qm-common)。

```op
POST reports/qm_indicators
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `kind`、`date_from`、`date_to`、`include_unverified` | 回显查询条件 |
| `count`、`truncated` | 返回行数；`truncated` 为 true 表示存在更多行 |
| `items[].inv_code`、`items[].inv_name`、`items[].guide_code`、`items[].guide_name` | 存货、检验指标 |
| `items[].guide_unit` | 检验行上的计量单位。实际存的是存货的计量单位，不是指标的量纲；量纲看 `guide_name`，如「水分/%」 |
| `items[].standard` | 标准值文字（如 `≤10.0`）：取出现次数最多的，同数取字典序最小 |
| `items[].n`、`items[].numeric_n` | 检验行数；其中检验值能解析成小数的行数 |
| `items[].mean`、`items[].min`、`items[].max` | 数值型检验值的均值、最小、最大；`numeric_n` 为 0 时为 null |
| `items[].stdev` | 样本标准差（n−1）；`numeric_n` 小于 2 时为 null |
| `items[].bad_n` | 单项判定含「不良」或「不合格」的行数 |
| `items[].months` | 逐月 `{month, n, mean, bad_n}`，`month` 为 `YYYY-MM`，升序 |
| `items[].bad_batches` | 最近的不良批次，最多 10 条，新的在前：`date`、`check_code`、`batch`（可为 null）、`value`（检验值原文） |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "kind": "incoming", "date_from": "2026-09-01", "date_to": "2026-09-30", "inv": ["I0001"]}
```

```json 响应
{"ok": true, "kind": "incoming", "date_from": "2026-09-01", "date_to": "2026-09-30", "include_unverified": false, "count": 1, "truncated": false,
 "items": [{"inv_code": "I0001", "inv_name": "样品物料", "guide_code": "G01", "guide_name": "水分/%", "guide_unit": "千克", "standard": "≤10.0",
   "n": 12, "numeric_n": 12, "mean": 8.45, "min": 7.9, "max": 9.6, "stdev": 0.52, "bad_n": 0,
   "months": [{"month": "2026-09", "n": 12, "mean": 8.45, "bad_n": 0}], "bad_batches": []}]}
```

- 按存货编码、指标编码排序。`limit` 限制（存货，指标）行数。
- 检验值是文字列，去除首尾空白后只含正负号、数字和一个小数点才算数值。「外观」一类文字、`9.5-11.0`、`≥95.0`、千分位、指数写法、绝对值超过 1e12 的串只计入 `n`。
- 不良以 U8 记下的单项判定为准，不按标准值重判（检验行的上下限字段实际留空）。
- 区间内检验明细超过 100000 行返回 400 `bad_request`（`field` 为 `date_from`），请缩小日期范围或指定存货。

**权限**：功能权限 来料 `QM040125_01`、产品 `QM040329_01`（按 `kind` 选）；数据权限见 [质量统计报表](#qm-common)。

## 检验合格率统计 {#qm_pass_rate}

按月份、供应商或存货统计检验单张数和各类数量，不含比率。共同约定见 [质量统计报表](#qm-common)。

```op
POST reports/qm_pass_rate
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `kind`、`date_from`、`date_to`、`group_by`、`include_unverified` | 回显查询条件 |
| `count`、`truncated` | 返回行数；`truncated` 为 true 表示存在更多分组 |
| `totals` | 全部分组的度量合计，不受 `limit` 影响 |
| `items[].month` | `group_by=month` 的分组键，`YYYY-MM` |
| `items[].vendor_code`、`items[].vendor_name` | `group_by=vendor` 的分组键 |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | `group_by=inventory` 的分组键；`unit` 是存货主计量单位名 |
| `items[].docs` | 检验单张数，一张表头一单 |
| `items[].pass_docs` | 合格单数 = `docs` − `fail_docs` − `undecided_docs`，含让步 |
| `items[].fail_docs` | 不合格单：结论含「不合格」或「不接受」，或结论为空且不合格数量大于 0 |
| `items[].undecided_docs` | 未判定单：结论为空且没有不合格数量；不算合格也不算不合格 |
| `items[].concession_docs` | 让步单：结论含「让步」且不是不合格单；已含在 `pass_docs` 里 |
| `items[].qty`、`items[].reg_qty`、`items[].con_qty`、`items[].dis_qty` | 报检、合格、让步、不合格数量合计 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "kind": "incoming", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "vendor"}
```

```json 响应
{"ok": true, "kind": "incoming", "date_from": "2026-09-01", "date_to": "2026-09-30", "group_by": "vendor", "include_unverified": false, "count": 1, "truncated": false,
 "items": [{"vendor_code": "V900001", "vendor_name": "样品供应商", "docs": 10, "pass_docs": 9, "fail_docs": 1, "undecided_docs": 0, "concession_docs": 1,
   "qty": 5000.0, "reg_qty": 4900.0, "con_qty": 50.0, "dis_qty": 50.0}],
 "totals": {"docs": 10, "pass_docs": 9, "fail_docs": 1, "undecided_docs": 0, "concession_docs": 1, "qty": 5000.0, "reg_qty": 4900.0, "con_qty": 50.0, "dis_qty": 50.0}}
```

- 按分组键排序。一张检验单只有一个月份、一个供应商、一个存货，分组不会重复计数。分组超过 20000 个返回 400 `bad_request`。
- 建议比率（调用方算）：
  - 批次合格率 = `pass_docs ÷ (docs − undecided_docs)`，未判定单不进分母。
  - 数量合格率 = `(reg_qty + con_qty) ÷ qty`。
- 来料检验单常整批只记合格数量，数量合格率接近 100%；批次合格率受个别不合格单影响，两者可能差很多。

**权限**：功能权限 来料 `QM040101_01`、产品 `QM040301_01`（按 `kind` 选）；数据权限见 [质量统计报表](#qm-common)。

## 完工产品单位成本 {#cost_unit}

查成本核算每个产品每个会计期间的单位成本，按成本要素列出。共同约定见 [成本报表](#cost-common)。

```op
POST reports/cost_unit
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to` | 回显实际使用的年度和期间；没有已结账期间又没给期间时没有 `period_from`、`period_to`，`items` 为空 |
| `items[].inv_code`、`items[].inv_name`、`items[].unit` | 产品存货、计量单位 |
| `items[].period` | 期间 `yyyy-MM` |
| `items[].qty` | 该期间完工数量；没有时为 null |
| `items[].elements` | 成本要素编码 → 单位成本，如 `{"0": 3.1, "1": 0.125}` |
| `items[].unit_total` | 各要素之和 |
| `element_names` | 出现过的要素编码 → 名称 |
| `closed_periods` | 该会计年度成本核算已结账的期间 `yyyy-MM`，升序 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "inv": ["I0001"]}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9,
 "items": [{"inv_code": "I0001", "inv_name": "样品物料", "unit": "千克", "period": "2026-09", "qty": 320.0, "elements": {"0": 3.1, "1": 0.125}, "unit_total": 3.225}],
 "element_names": {"0": "材料费用", "1": "人工费用"}, "closed_periods": ["2026-08", "2026-09"]}
```

- 按存货编码、期间排序，每个（产品，期间）一项。
- 未结账的期间只要有成本数据也照列，是否已结账看 `closed_periods`。
- 单位成本是该期间完工产品的成本核算结果，与存货核算的期末单价口径不同，不能直接比较。
- `qty` 与产成品入库单的入库数量一致。

**权限**：功能权限 `CA0504_01`、`CA0512` 任一；数据权限按存货。

## 成本核算期间数据 {#ca_inputs}

查成本管理某个会计期间的成本核算数据，以及成本计算和结账状态。共同约定见 [成本报表](#cost-common)。

```op
POST reports/ca_inputs
```

<!-- params -->

`tables` 的取值：

| 表名 | 内容 |
| --- | --- |
| `work_hours` | 工时统计：成本核算对象 × 工时类型，`iRealWkt`、`iOnpWkt`。由成本计算从工时日报汇总生成 |
| `daily_hours` | 工时日报：日期落在该会计期间起止日期内的行，`iRealWkt`、`iOnpWkt` |
| `labor` | 人工费用：成本中心，`iDirectPay`、`iInDirectPay` |
| `overhead` | 制造费用：成本中心 × 成本项目，`imanAmo` |
| `depreciation` | 折旧费用：成本中心，`iDepreciation`、`cFrom`（取数来源，文本，空不输出） |
| `wip_fixed` | 在产品固定约当系数：按会计年度，与 `period` 无关 |
| `wip_variable` | 在产品变动约当系数 |
| `distr_input` | 自定义分配项目：表上除键列以外的全部数值列 |
| `product_qty` | 完工产品产量统计：`iQua`、`iWasteQua`。由成本计算从完工产量日报汇总生成 |

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period` | 回显年度、期间 |
| `status.calculated_through` | 成本核算最近一次成本计算到的期间 `yyyy-MM`；没算过为 null。计算过不等于结账 |
| `status.closed` | 该会计期间成本核算是否已结账；没有该期间的记录时为 false |
| `tables.<表名>.count` | 该期间的全部行数 |
| `tables.<表名>.rows` | 最多 `limit` 行，行的列见下 |
| `skipped` | 因无权限而跳过的表 `[{table, reason: "no_permission"}]` |
| `warnings` | 读不到系统库的会计期间时给出 |

`rows` 的列：

| 列 | 含义 |
| --- | --- |
| `period` | 期间 `yyyy-MM`；`daily_hours` 改给 `date`，`wip_fixed` 改给 `year`，三者互斥 |
| `date` | 日期 `yyyy-MM-dd`，仅 `daily_hours` |
| `year` | 年度，仅 `wip_fixed` |
| `cost_center`、`cost_center_name` | 成本中心 |
| `object_id`、`inv_code`、`inv_name`、`mo_code`、`batch` | 成本核算对象行（工时、约当、分配项目、产量）：成本核算对象号、存货、生产订单号、批号 |
| `base_object_id`、`inv_code`、`inv_name` | `wip_fixed` 的基础对象：基础对象号和存货；没有生产订单，缺省系数行（对象号 -1）没有对象 |
| `item_code`、`item_name` | `overhead` 的成本项目（制造费用要素），按项目编码的数值排序 |
| `type` | 工时行的工时类型 |
| `values` | U8 表上的列原名 → 数值（六位小数），空值不输出 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 9, "tables": ["labor", "product_qty"], "limit": 100}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period": 9, "status": {"calculated_through": "2026-09", "closed": false},
 "tables": {"labor": {"count": 1, "rows": [{"period": "2026-09", "cost_center": "CC01", "cost_center_name": "示例车间", "values": {"iDirectPay": 12000.0, "iInDirectPay": 3000.0}}]},
  "product_qty": {"count": 1, "rows": [{"period": "2026-09", "cost_center": "CC01", "cost_center_name": "示例车间", "object_id": 88, "inv_code": "I0001",
    "inv_name": "样品物料", "mo_code": "0000000201", "values": {"iQua": 320.0, "iWasteQua": 0.0}}]}},
 "skipped": []}
```

- 解析不到的编码不输出。期初行（期间 YYYY00）不在 1 到 12 期里，不返回。
- 读哪张表要有对应录入窗体的功能权限。指定的表缺权限返回 403；没带 `tables` 时只读有权限的表，其余列在 `skipped`，全部无权读取时仍返回 403。
- 费用、约当、分配项目等表是会计人员每期录入或取数的结果。
- `work_hours`、`product_qty` 由成本计算汇总生成，该期间未计算时为空或不是最新，对照 `status.calculated_through`。
- 本接口只读，不写入、不触发成本计算。

**权限**：

- 功能权限按所读的表，所读的每张表均须具备：人工费用 `CA0303`、折旧费用 `CA0304`、制造费用 `CA0305`、工时统计与工时日报 `CA0308`、完工产品产量统计 `CA0309`、在产品约当 `CA0314`、自定义分配项目 `CA0315`。
- 数据权限：存货（可空），按成本核算对象解析出的存货过滤。解析不到存货的行和只有成本中心的表（人工、制造、折旧费用）不过滤。

## 完工产品成本明细 {#cost_finished}

查成本计算结果中完工部分的明细：每个会计期间、成本核算对象、批号、成本项目一行，`by=element` 时按成本要素汇总。共同约定和公共列见 [成本报表](#cost-common)。

```op
POST reports/cost_finished
```

<!-- params -->

口径同 U8「完工产品成本明细表」的默认显示：不做成本还原，变动与固定成本都列。

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to`、`by`、`include_zero` | 回显查询条件 |
| `items[]` | [公共列](#cost-common)，加下表数值字段 |
| `next` | 下一页游标 |
| `totals` | 全部符合条件的行（不只本页）：`count`、`fin_qty`、`fin_amt`、`adj_amt`、`elements`（成本要素编码 → 完工成本）；仅第一页 |
| `element_names` | `totals.elements` 里的要素编码 → 名称；仅第一页 |

| 数值字段 | 含义 |
| --- | --- |
| `fin_qty` | 该成本核算对象本期完工数量，同一对象各行相同 |
| `fin_amt` | 完工成本 = 总成本 − 在产成本 |
| `unit_amt` | 单位完工成本；没有完工数量时为 null |
| `adj_amt` | 调整金额 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "by": "element", "inv": ["I0001"]}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9, "by": "element", "include_zero": false,
 "items": [{"period": "2026-09", "object_id": 88, "batch": null, "cost_center": "CC01", "cost_center_name": "示例车间", "inv_code": "I0001", "inv_name": "样品物料",
   "unit": "千克", "mo_code": "0000000201", "mo_line": 1, "element": "0", "fin_qty": 320.0, "fin_amt": 992.0, "unit_amt": 3.1, "adj_amt": 0.0}],
 "next": null, "totals": {"count": 1, "fin_qty": 320.0, "fin_amt": 992.0, "adj_amt": 0.0, "elements": {"0": 992.0}}, "element_names": {"0": "材料费用"}}
```

- 排序：期间、成本核算对象号、批号、成本项目编号、成本要素（`by=element` 时到成本要素为止）。
- 缺省只列完工数量不为 0 或完工成本四舍五入到分不为 0 的行；`include_zero=true` 列出全部成本行。
- `totals.fin_qty` 每个期间、成本核算对象、批号计一次；产品的计量单位不同时仅供核对。
- 合计只在第一页返回：带 `after` 的请求不返回 `totals`、`element_names`。一次最多 3 个会计期间，超过返回 400。
- 未做成本计算的期间没有行；成本计算的期初行不返回。

**权限**：功能权限 `CA0512_01`；数据权限：存货（成本核算对象的产品，必需），子件物料不另行过滤。

## 在产品成本明细 {#cost_wip}

查成本计算结果中期末在产部分的明细，带在产数量和工时；行结构同 [`cost_finished`](#cost_finished)。共同约定和公共列见 [成本报表](#cost-common)。

```op
POST reports/cost_wip
```

<!-- params -->

口径同 U8「在产品成本明细表」的默认显示：不做成本还原，变动与固定成本都列。

**输出**

| 列 | 含义 |
| --- | --- |
| `fiscal_year`、`period_from`、`period_to`、`by`、`include_zero` | 回显查询条件 |
| `items[]` | [公共列](#cost-common)，加下表数值字段 |
| `next` | 下一页游标 |
| `totals` | 全部符合条件的行（不只本页）：`count`、`wip_qty`、`wip_amt`、`elements`（成本要素编码 → 在产成本）；仅第一页 |
| `element_names` | `totals.elements` 里的要素编码 → 名称；仅第一页 |

| 数值字段 | 含义 |
| --- | --- |
| `wip_amt` | 在产成本 |
| `wip_qty` | 在产数量 = `online_qty` + `completed_qty` |
| `online_qty`、`completed_qty` | 在线数量、在产完工数量 |
| `wip_hours` | 在产工时 |
| `labor_hours`、`machine_hours`、`mould_hours`、`other_hours` | 人工、机器、模具、其他工时 |

数量和工时按成本核算对象记录，同一对象各行相同，没有记录时为 null。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period_from": 9, "period_to": 9, "by": "element"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period_from": 9, "period_to": 9, "by": "element", "include_zero": false,
 "items": [{"period": "2026-09", "object_id": 88, "batch": null, "cost_center": "CC01", "cost_center_name": "示例车间", "inv_code": "I0001", "inv_name": "样品物料",
   "unit": "千克", "mo_code": "0000000201", "mo_line": 1, "element": "0", "wip_amt": 310.0, "wip_qty": 100.0, "online_qty": 60.0, "completed_qty": 40.0,
   "wip_hours": 12.0, "labor_hours": 8.0, "machine_hours": 4.0, "mould_hours": 0.0, "other_hours": 0.0}],
 "next": null, "totals": {"count": 1, "wip_qty": 100.0, "wip_amt": 310.0, "elements": {"0": 310.0}}, "element_names": {"0": "材料费用"}}
```

- 排序同 `cost_finished`。缺省只列在产成本不为 0 或在产数量不为 0 的行；`include_zero=true` 列出全部成本行。
- 在产是期末余额，查多个期间时 `totals` 是各期末相加。`totals.wip_qty` 每个期间、成本核算对象、批号计一次。
- 合计只在第一页返回。一次最多 3 个会计期间，超过返回 400。
- 不含在产品专用材料剩余盘点：U8 报表选择计入时，材料成本会比本接口多出这部分。

**权限**：功能权限 `CA0513_01`；数据权限：存货（成本核算对象的产品，必需），子件物料不另行过滤。

<details markdown="1"><summary>U8 实现</summary>

**登录子系统**：

| 报表 | 子系统 |
| --- | --- |
| `bom` | SA |
| `production_daily` | ST |
| `mo_progress`、`mo_consumption` | 同生产订单的 `vouchers/load` |
| `mo_lines`、`mo_allocations`、`material_check` | MO |
| `qm_indicators`、`qm_pass_rate` | 同对应 `kind` 的检验单列表（来料检验单、产品检验单） |
| `cost_unit`、`ca_inputs`、`cost_finished`、`cost_wip` | GL |

**bom**：只取标准 BOM（`BomType=1`，同 U8 的展开算法，不含替代 BOM）当天有效的已审核版本；子件取当天有效的。

**production_daily**：来源是产成品入库单 `rdrecord10` / `rdrecords10`，日期取表头 `dDate`，已审核判断是 `cHandler` 非空。

**mo_progress**：来源 `mom_order`（制单日期 `CreateDate`）、`mom_morder`。`qualified_in` 是 `QualifiedInQty`；`closed` 即 `Status=4`；`open` 即 `Status=3`；`planned` 即 `Status` 1、2。

**mo_consumption**：`bom_qty` 是 `mom_moallocate.Qty`，`issued_qty` 是 `mom_moallocate.IssQty`。副产品标志 `ByproductFlag=1`。实际领用取 `IssQty` 而不汇总材料出库单：出库单的 `iMPoIds` 关联在订单被修改后可能指向已删除的子件。

**mo_lines**：`date_field=create` 取 `mom_order.CreateDate`，`start` 取 `mom_morder.StartDate`；订单行主键 `MoDId`；`issued_qty` 取 `mom_moallocate.IssQty`，副产品不计。

**qm_indicators / qm_pass_rate**

- 读检验单 `QMCHECKVOUCHER` 加 `QMCHECKVOUCHERS`；来料检验单 QM03，产品检验单 QM04，其他检验单 QM15。
- 已审核判断是 `CVERIFIER` 非空；数据权限对象来料为供应商 `CVENCODE`、存货 `CINVCODE`。
- 指标编码 `QMCHECKGUIDE.CCHKGUIDECODE`；检验值列 `CCHECKVALUE`；单项判定 `CTARGETQJUG`；计量单位 `CGUIDEUNIT`；结论 `CCHKCONCLUSION`。
- 数量列 `FQUANTITY`（报检）、`FREGQUANTITY`（合格）、`FCONQUANTIY`（让步）、`FDISQUANTITY`（不合格）；日期 `DDATE`。

**cost_unit**

- 来源成本核算的单位成本表 `Caq_UnitAmo` 和成本核算对象 `Caq_CoBase`；同一产品在几个成本中心各有一行时按产品号合并。要素名称取 `Ca_AmoTypeName`。
- `qty` 取成本核算生产订单成本行 `CA_AmoCt` 上每张订单每期的完工数量 `iFinqua`（同一订单各行相同，取最大），按产品合计。
- 默认截止期间取最近一个成本核算已结账的期间（`GL_mend.bflag_CA` = 1），不晚于登录月份（会计年度不是登录年度时不晚于 12 月）。

**ca_inputs**

`tables` 表名对应的 U8 表：

| 表名 | U8 表 |
| --- | --- |
| `work_hours` | `CA_TimSt` |
| `daily_hours` | `CA_DayTiS`（日期取 `UFSYSTEM..UA_Period` 的期间起止，读不到时按自然月） |
| `labor` | `CA_DirMA` |
| `overhead` | `CA_ManCt` |
| `depreciation` | `CA_DepCs` |
| `wip_fixed` | `CA_OnPQu` |
| `wip_variable` | `CA_OnPCE` |
| `distr_input` | `CA_DistrInput` |
| `product_qty` | `CA_ComPS` |

- `wip_fixed` 的成本核算对象是基础对象（产品 × 成本中心，没有生产订单），`cPPID` 为 -1 的行是缺省系数行。
- `status.calculated_through` 取 `CA_CBSys.iCalculate`，`status.closed` 取 `GL_mend.bflag_CA`。
- 成本核算对象来自 `Caq_CoReal`（`cPPID` = `iRealCOID`；`wip_fixed` 的 `cPPID` 是基础对象，来自 `Caq_CoBase.iBaseCOID`）。
- 成本中心名称取 `CA_CostCenter`，成本项目取 `CA_CostCD` 里该年度制造费用要素（成本要素 3）的项目。

**cost_finished / cost_wip**

- 来源 `CA_AmoCt`、成本核算对象 `Caq_CoReal`；在产数量与工时取 `CA_EnMOP`。
- 成本计算的期初行为 `CA_AmoCt.bQC` = 1；在产品专用材料剩余盘点表为 `CA_EnMOM`。
- 成本项目名称取当期成本项目 `Ca_CostExpDetail_Period`，没有时取 `CA_CostCD`。
- 权限功能点：`cost_finished` 为 `CA0512_01`，`cost_wip` 为 `CA0513_01`。


</details>

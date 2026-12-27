---
title: 单据通用规则
summary: 读取、列表、查询、新增、修改、删除、审核、关闭、生单、变更的通用规则，适用于所有单据类型。
---

`vouchers/*` 路由用请求体的 `type` 区分单据类型，同一路由对所有类型的请求和响应形状相同。各单据的字段、前置条件和特例见[接口目录](matrix.md)对应页；本页只写所有类型共有的规则。

- 每个类型支持哪些操作见[支持总览](matrix.md)。`type` 不在路由的支持名单里是 400「单据类型无效」。
- 写路由都支持[预演](writes.md#dry-run)和[幂等键](writes.md#idempotency)。接口的写入由 U8 业务组件完成，状态和权限按 U8 规则校验。
- 写入结果不明时返回 504 `outcome_unknown`：操作可能已经生效，先读取核对，再决定是否重试，见[错误码](errors.md)。
- 修改时的行主键是 `line_id`，生单时来源行的行主键是 `source_line_id`；两者是同一列，每个类型的行主键列写在它的接口页上。
- 写入策略可能在登录 U8 之前拒绝任何写路由，见[写入策略](writes.md#policy)。

## 读取 {#load}

按类型和主键读取一张单据的表头、表体和审核状态。

```op
POST vouchers/load
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123",
 "head": {"ccuscode": "C900001", "cdepcode": "D901", "ddate": "2026-01-15"},
 "lines": [{"isosid": "1000456", "cinvcode": "I0001", "iquantity": "10"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"}}
```

响应键：

| 键 | 说明 |
| --- | --- |
| `type`、`id`、`code` | 类型、主键、单据号 |
| `head` | 表头。值是 U8 存成的字符串，空值省略；二进制列（含 `ufts`）用十六进制 |
| `lines` | 表体，每行同样是字符串字典。超过 500 行时只返回前 500 行，并带 `lines_truncated: true` |
| `state` | `verified`、`verifier`、`verified_at`；有关闭状态的类型另有 `closed`。各类型另带的状态键见各接口页 |

- 个别类型另带键，如检验单和不良品处理单的审批状态 `wf`、报检单的来源 `source`、生产订单的子件 `allocations`，见各接口页。
- 采购入库、其他入出库、产成品入库、材料出库、销售出库、调拨单的每行另带 `serials`（该行的序列号，没有为 `[]`），见[序列号](#serials)。
- 库存单据（[货位调整单](../ref/stock/position-adjust.md#load)除外，它的货位记录是顶层的 `positions`）有货位记录的行另带 `positions`，一个货位一项：`cposcode`、`iquantity`，另有非空的 `inum`、`cbatch`、`cfree1`–`cfree10`。一行分在多个货位时有多项；没有货位记录的行不带这个键。调拨单在审核前是调出货位的记录，审核后记录转到生成的其他出入库单。跨单据读货位记录用[货位流水](../ref/stock/position-moves.md)。
- 有字段权限的字段无权查看时值为 null，列入 `masked_fields`，见 [U8 权限](permissions.md)。没有数据权限的操作员先得到 403。
- 同表分类型的单据只认本类型：
  - `dispatch` 与 `sale_return`（发货单、红字发货单）；`arrival`、`purchase_return` 与 `arrival_reject`（到货单、采购退货单、到货拒收单）。
  - 读到另一类型的单据返回 400 `bad_request`，`detail.reason` 是 `type_mismatch`，`detail.type` 是它实际所属的类型（两个类型都不属于时省略）。
  - 批量读取、列表、查询、附件按同一条件。
- 读取方式分经 U8 业务组件和直接查表（SQL）两种，后者在接口页上注明。
- 组件按 U8 视图读出，视图不带的主表列另查后并入（键名小写，账套表里没有的列不带；字段权限同其他列）：

  | 类型 | 表头 | 表体 |
  | --- | --- | --- |
  | 出入库单（`rdrecord*`：采购入库、其他入出库、产成品入库、材料出库、销售出库、库存期初） | `cpzid`（总账凭证号） | `rowufts`、`chvencode` |
  | 采购订单 | — | `dufts`、`freceivedqty`、`freceivednum`、`fpoarrquantity`、`fpoarrnum`、`fpovalidquantity`、`fpovalidnum`、`fporetquantity`、`fporetnum`、`fporefusequantity`、`fporefusenum` |

  `rowufts`、`dufts` 是行版本的十进制字符串，与列表的 `ufts` 可直接比较。

## 批量读取 {#load-many}

一次读同一类型的 1 到 20 张单据，整个请求只登录一次。

```op
POST vouchers/load_many
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "ids": [1000123, 1000124]}
```

```json 响应
{"ok": true, "type": "sale_order",
 "items": [{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123", "head": {"ccuscode": "C900001"}, "lines": []},
           {"id": 1000124, "error": {"code": "not_found", "message": "单据不存在"}}]}
```

- `items` 按请求顺序，成功项与[读取](#load)的响应体相同，失败项是 `{id, error}`。单项的 4xx（`not_found`、`no_permission`、U8 拒绝等）只记在该项的 `error` 里，整个响应仍是 200。
- 一次最多读几张取决于读取方式：
  - 经 U8 业务组件读取的类型（销售订单、发货单、退货单、销售发票、销售报价单、应收应付的单据）逐张读、逐张持单据锁，最多 5 张；多了 400「该类型逐张用 COM 读取，一次最多 5 张」（`field` 为 `ids`）。
  - 按 SQL 读取的类型最多 20 张：采购订单、到货单、采购退货单、到货拒收单、请购单、出入库单和其他库存单据、采购发票、生产订单、物料清单、采购结算单、出入库调整单、存货调价单、退货申请单、报检单、检验单、不良品处理单、供应商存货调价单。
- 请求级错误照常返回：请求体不合法（400，`field` 如 `ids`）、登录失败、许可满、繁忙等。任何一项遇到 5xx（服务不可用、结果未知、内部错误），整个请求按该错误失败，改用单张读取定位。
- `fields`、`compact` 只作用在每一项的顶层键，`items[].head`、`items[].lines` 不裁剪。每项总会保留 `id`、`code`、`ok`、`error`、`masked_fields`，见[响应裁剪](conventions.md#fields-compact)。

## 一致性校验 {#parity}

按单据类型和主键批量执行只读一致性校验（1 到 200 张），与销售单据写后提交前校验共用同一套 U8 规则。

```op
POST vouchers/parity
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "ids": [1000123, 1000124]}
```

```json 响应
{"ok": true, "type": "sale_order",
 "items": [{"id": 1000123, "code": "0000000123", "version": "0000000000001a2b.0000000000001a3c", "violations": [], "warnings": []}],
 "missing": [1000124]}
```

- `type` 支持 `sale_order`、`dispatch`、`sale_return`、`sale_invoice`；其他类型 400（`field` 为 `type`）。`ids` 为 1 到 200 个不重复的正整数。
- `items` 每项的键：
  - `id`、`code`。
  - `version`：单据在 U8 的行版本 `"<表头 rowversion>.<表体最大 rowversion>"`，16 位小写十六进制无 `0x`；表体无 rowversion 列或无明细行时后段为 16 个 `0`。
  - `violations`：每条为 `{rule, column, row, expected, actual}`，`row` 为 `"head"` 或明细行主键。
  - `warnings`：账套配置了 `parityProfile` 时的画像告警，结构同 `violations`。规则号为 `profile_copy` / `profile_own` / `profile_new_column`；画像检查本身出错时为 `profile_error`，只影响这一张的画像告警。画像告警不算违规，不阻断写请求。
- 单据不存在、属于同表另一类型或不在操作员数据权限内的主键列在 `missing`。
- 权限同[读取](#load)（需要该单据类型的读取功能权限，只读账套允许调用）；纯 SQL 读取，不修改 U8 数据，且不受桥配置 `parity` 逃生阀影响。
- 校验规则（每次调用现读账套 U8 设置，不跨请求缓存）见下表。写入后的提醒见 [`parity_warnings`](writes.md#parity-warnings)。

| 规则 | 内容 | 适用 |
| --- | --- | --- |
| `P01` | 立账标志与信用日期 | 蓝字发货单、蓝字发票 |
| `P02` | 出库关联 | 蓝字发票、混开发票退货行、参照退货单的红字发票；红冲蓝字发票跳过 |
| `P03` | 本单位开户银行 | 订单新增非空；蓝字发货单参照订单等于来源；发票、退货单、红字、无来源按账套的开户银行取值规则 |
| `P04` | 名称 | 订单新增非空；发货单、退货单、发票与来源一致 |
| `P05` | 含税报价标志 | 销售单据 |
| `P07` | 币种与税率 | 蓝字发票；汇率不比，可与发货单不同 |

- 修改路径只校验 `P01`。
- 红字退货单校验 `P03`、`P04`、`P05`；参照退货单的红字发票另校验 `P02`。

## 按显示模板读取 {#view}

按 U8 客户端打开单据时使用的显示模板，返回模板上可见的表头字段和表体列：标签、顺序取自账套模板，值取自该卡片的显示视图（含存货名称、部门名称等名称列，无需再查档案）。

```op
POST vouchers/view
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_check", "id": 101}
```

```json 响应
{"ok": true, "type": "qm_product_check", "id": 101, "code": "0000000101", "vt_id": 354, "vt_name": "示例模板",
 "head": [{"name": "ccheckcode", "label": "示例标题", "value": "0000000101"},
          {"name": "ibatchchkresult", "label": "示例标题", "value": 0, "display": "文本A"},
          {"name": "fquantity", "label": "示例标题", "value": 1.5}],
 "columns": [{"name": "cchkguidename", "label": "示例标题"}],
 "lines": [{"cchkguidename": "文本B"}],
 "skipped": 0, "truncated": false}
```

标签、模板号、取值为示意，实际取自账套；账套修改模板（增删字段、修改标题、调整位置）后，响应随之变化。

- 权限同[读取](#load)：功能权限按该类型的读取，越权 403 `no_permission`；字段权限拒绝的字段不出现在 `head`、`columns`、`lines` 里，名字列在 `masked_fields`。
- 字段：模板里显示的项（表头、表体各一组）。标签取账套的显示名称；自定义项在账套里设置了名称而模板标题还是 U8 默认标题时，用设置的名称。`name` 一律小写。显示视图里没有的模板项（例如存在扩展自定义项表里的 `chdefine*`）跳过，个数在 `skipped`。
- 顺序：表头按版面（先按行再按列），表体按网格列序。
- 值：`bit` 为 `true` / `false`；整数为整数；小数为 JSON 数字，不补尾部的 0；日期为 `yyyy-MM-dd`，带非零点时间的 `datetime` 为 `yyyy-MM-dd HH:mm:ss`；定长字符去掉尾部空格；null 和空白串为 null。
- 枚举：模板标为枚举且账套有取值的字段，表头项另带 `display`（枚举名），`value` 仍是原值；表体行直接给枚举名，找不到时给原值。
- 表体最多 500 行，超过时 `truncated` 为 true。`code` 是卡片的单号列，没有时为 null。
- 错误：该类型没有显示模板 400 `bad_request`「该单据类型没有显示模板」（`field` 为 `type`，登录前拒绝）；单据不存在或不属于本类型 404 `not_found`；同表两个类型的另一类型 400，同[读取](#load)。
- 卡片元数据、模板项和枚举取值按账套和年度缓存 10 分钟，修改显示模板最迟 10 分钟后生效；单据的值每次实时读取。

## 附件列表 {#attachments}

列出单据卡片上的附件清单（U8 通用附件表），不提供下载。

```op
POST vouchers/attachments/list
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123,
 "items": [{"card": "17", "file_id": "F0001", "name": "contract.pdf", "memo": "", "size": 20480, "stored": "database"}],
 "truncated": false}
```

| 键 | 说明 |
| --- | --- |
| `card` | 卡片号 |
| `file_id` | 文件标识 |
| `name` | 原文件名 |
| `memo` | 备注 |
| `size` | 内容存在 U8 库里时的字节数，否则 null |
| `stored` | `database`：内容在 `FileContent` 列；`file_server`：只登记了 U8 文件服务器上的文件标识 |

- 权限同读取该单据（功能权限和记录级数据权限，越权 403）；单据不存在 404 `not_found`。
- 按文件名排序，最多 500 个，超过时 `truncated` 为 true。只列清单，不提供下载，见[已知限制](../limitations.md)。
- 同一张表头表的全部卡片（例如发货单和退货单共用 `DispatchList`）下挂在这张单据上的附件都会列出。
- `card`、`file_id`、`stored` 未在 U8 V18.0 上验证，使用前先核对。

## 列表 {#list}

按主键列出某类单据的表头，可过滤、增量同步。

```op
POST vouchers/list
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order",
 "filter": {"date_from": "2026-01-01", "verified": false}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_order",
 "items": [{"id": 1000123, "code": "0000000123", "doc_date": "2026-01-15", "cus_code": "C900001", "dep_code": "D901",
            "verified": false, "closed": false, "red": false, "ufts": "1234567"}],
 "next": null, "watermark": "1234567"}
```

`type` 收所有可读取的单据类型，另收只读的票据 `ar_note`、`ap_note`（见下文「票据」）。总账凭证用 [`gl/vouchers/list`](../ref/gl/vouchers.md)。

`filter` 的键：

| 键 | 说明 |
| --- | --- |
| `code`、`code_from`、`code_to` | 单据号，及其范围 |
| `date_from`、`date_to` | 单据日期范围 |
| `cus_code`、`ven_code`、`wh_code`、`dep_code`、`person_code` | 客户、供应商、仓库、部门、业务员编码 |
| `maker` | 制单人（字符串，1 到 60 字） |
| `inventory` | 存货编码：明细里有这个存货的单据（表头有存货列的类型按表头） |
| `source_type` 加 `source_id` 或 `source_code` | 来源单据，见[按来源单据筛选](#source-filter) |
| `bom_type` | 物料清单：1 标准 BOM（缺省）、2 替代 BOM |
| `verified`、`closed`、`red` | 布尔：已审核、已关闭、红字。材料出库、产成品入库各行数量都是负数时也算红字（U8 做这两种红字单据时不写红字标记） |

- 该类型没有对应列的键 400「该单据类型不支持筛选字段 x」，未知键 400「未知筛选字段 x」。
- 完整行的键固定，没有值时为 null：`id`、`code`、`doc_date`、`cus_code`、`ven_code`、`wh_code`、`dep_code`、`person_code`、`maker`、`verifier`、`verified_at`、`closer`、`verified`、`closed`、`red`、`ufts`，再加各类型的附加列（见各接口页）。
- `keys_only` 为 true 时每项只有 `id`、`code`、`ufts`。
- 部分类型的附加列：

  | 类型 | 附加列 |
  | --- | --- |
  | 销售发票 | `tax_invoice_no`、`amount`、`open_amount`、`settled`（只含操作员可见的明细行，无权查看时为 null） |
  | 应收单、应付单 | `open_amount`、`settled` |
  | 检验单、不良品处理单 | `wf`、`wf_state`（`0` 未提交、`1` 审批中、`2` 通过、`-1` 不通过）、`current_auditor` |
  | 报检单 | `source`、`source_code`、`source_id`、`inspect_dep_code` |
- 翻页（`after`、`next`）和增量（`changed_since`、`watermark`）见[翻页与增量](conventions.md#paging)；表体没有 rowversion 的类型，增量只按表头。
- 同一张表分开列的类型：
  - `arrival` 只列蓝字到货单（`iBillType` 为 0 或空）；`purchase_return` 只列 `iBillType=1` 的到货单（`red` 取 `bNegative`）。
  - `dispatch` 只列蓝字发货单；`sale_return` 只列红字发货单（`bReturnFlag=1`）。
- 收付款单列表不含银行账号列。
- 生产订单表头没有部门、仓库：`dep_code`、`wh_code` 按订单行的生产部门、预入仓库；和 `inventory` 一起给时要落在同一行上。
- 这些条件可以和 `changed_since` 一起用。

### 按来源单据筛选 {#source-filter}

`source_type` 是来源单据类型，`source_id`（主键）和 `source_code`（单号）二选一：只列明细行或生成单据记录了这张来源单据的单据。按来源筛选时，必须给 `source_type`，并且只给 `source_id`、`source_code` 中的一个。

```json
{"type": "purchase_in", "filter": {"source_type": "purchase_order", "source_code": "0000000001"}}
```

- 各类型可用的 `source_type` 是 [`reports/doc_trace`](../ref/reports/sales.md#doc_trace) 链路图里指向它的上游类型；其他值 400 并列出可用值，没有上游的类型 400。
- 按 U8 记录的来源列判断，隔着中间单据的也算：经到货单入库的采购入库单，按采购订单也能筛到。
- 调拨、形态转换、组装、拆卸、盘点、不合格品记录单生成的其他出入库单按来源单号认。
- 收款单、付款单按核销记录关联到发票。
- 权限同单据追溯：另需来源单据类型的查询权限（没有返回 403）；记录级权限看不到的来源单据按没有匹配处理。

### 票据 {#notes-list}

`ar_note`、`ap_note` 列应收、应付票据，只读，不是单据类型：`vouchers/load` 和写路由 400，单张用 `notes/get`。

- `id` 是 `Auto_ID`，`code` 是票据号，`doc_date` 是签发日期，往来单位在 `cus_code`（应收）或 `ven_code`（应付），常为空，单位名称在附加列 `dw_name`；`maker` 取经办人，为空时取登记人。
- 票据没有审核，`verified` 恒为 false；`closed` 表示余额为 0；没有 `red`、`wh_code`。
- 附加列：`settle_code`、`amount`、`remainder`、`close_id`（登记时生成的收款单）、`opening`（期初票据）、`expire_date`、`dw_name`、`currency`。
- 增量只按表头（结算、贴现、背书、退回回写余额时表头随之变化）。功能权限 `AR2231` / `AP2231`（票据列表查询），数据权限按往来单位、部门、业务员、项目。登录子系统 `AR` / `AP`。

## 查询 {#search}

按条件找某类单据，取数、权限和续读与[列表](#list)相同；增量同步用列表的 `changed_since`，本路由不给 `watermark`。

```op
POST vouchers/search
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "order": "desc", "limit": 20}
```

```json 响应
{"ok": true, "type": "sale_order", "order": "desc", "order_applied": true,
 "items": [{"id": 1000124, "code": "0000000124", "doc_date": "2026-01-16", "cus_code": "C900001", "verified": false}],
 "next": "2026-01-16 00:00:00.000|1000124"}
```

条件（都可省略，文字条件 1 到 60 个字符）：

| 条件 | 说明 |
| --- | --- |
| `code_like` | U8 单据编号包含这段文字，1 到 40 个字符（`%`、`_` 按字面匹配）。销售发票同时匹配账套配置的数电 / 金税发票号列（同一号码可命中多张）；操作员无权看该列时只匹配 U8 单号 |
| `partner` | 客户或供应商编码；收付款单、应收应付单是往来单位 |
| `dept`、`person`、`maker`、`warehouse` | 部门、业务员、制单人、表头仓库；生产订单的部门、仓库按订单行 |
| `inventory` | 存货编码：明细里有这个存货的单据（表头有存货列的类型按表头） |
| `source_type`、`source_id`、`source_code` | 来源单据，同列表的[按来源单据筛选](#source-filter)（此处为请求的顶层字段） |
| `date_from`、`date_to` | 单据日期，`yyyy-MM-dd`，含两端 |
| `verified`、`closed` | 已审核 / 未审核、已关闭 / 未关闭 |
| `settled` | 已核销 / 未核销，仅销售发票、应收单、应付单；`false` 为未核销金额不为 0 |
| `defines` | 表头自定义项条件，见下 |
| `order`、`after`、`limit` | 排序、续读、每页条数（1 到 200，缺省 50） |

- 该类型没有对应列时 400「该单据类型不支持按 <字段> 搜索」，`field` 为该字段；不支持的类型 400，`field` 为 `type`。
- `settled` 的限制：
  - 只用于销售发票、应收单、应付单，其他类型 400（`field` 为 `settled`）。
  - 销售发票无权看金额字段时 403「无权按 settled 筛选：缺少字段查看权限」。无权看任何明细行时 `settled` 为 null，true / false 都筛不到。
  - 应收应付单只受记录权限约束，按 `settled` 筛选不会 403。其他查询条件受字段权限的限制见 [查询条件](permissions.md#field-permission-query)。
- 响应每项同列表的完整条目，另有：
  - 有往来单位列的类型：`partner_name`。
  - 销售发票：`tax_invoice_no`、`amount`、`open_amount`、`settled`。
  - 应收应付单：`open_amount`、`settled`。
  - 请求带了 `defines` 时：`defines`。

### 表头自定义项 `defines` {#search-defines}

按表头文本自定义项找单据，例如销售订单表头自定义项 1 里的单号。1 到 4 个键，键与键、与其他条件之间都是 AND。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "defines": {"define1": "DEMO-001"}}
```

- 键是 `define1`–`define3`、`define8`–`define14`（文本）；`define4`、`define6` 是日期，`define5`、`define15` 是整数，`define7`、`define16` 是小数，不能按文本搜索。
- 值：`"DEMO-001"` 或 `{"eq": "DEMO-001"}` 规整后相等；`{"like": "示例"}` 包含（`%`、`_`、`[` 按字面匹配）；`{"prefix": "DEMO-"}` 开头是。对象必须恰好一个 `eq`、`like` 或 `prefix`。
- 规整：全角空格（U+3000）和不换行空格（U+00A0）换成半角空格，再去掉两端的半角空格，请求值和列值都这样处理；其他空白字符原样保留。规整后的值 1 到 120 个字符，不含控制字符。
- 错误（`field` 为 `defines.<键>`，除非另说）：
  - 键不认识（须恰好是 `define` 加编号）400「未知的表头自定义项 …」；日期、数字列 400「… 是日期或数字列，不能按文本搜索」。`hint` 列出可用的键。
  - 值不合法 400。
  - `defines` 不是对象、是空对象或多于 4 个键：400，`field` 为 `defines`。
- 操作员被字段权限拒绝查看 `cDefineN` 时，带该键的筛选 403 `no_permission`「无权按 defines.defineN 筛选：缺少字段查看权限」，不会静默忽略；响应的 `defines` 只含本次筛选用到的键。
- 表头没有 `cDefine1`–`16` 的类型返回 400「该单据类型没有表头自定义项 <键>」（`field` 为 `defines`）。
- 不支持的类型：`production_order`、`bom`、`purchase_settle`、`inventory_price_adjust`；其余单据类型均支持。

### 最新在前 {#search-order}

- `order` 缺省 `asc`：主键升序，`after` 是整数主键。`desc` 按单据日期降序，同日按主键降序，一次调用 `limit: 20` 就是最新的 20 张。
- `desc` 的 `next` 是不透明的游标文本，原样放进下一次请求的 `after`，下一页接在本页最后一行之后；响应另有 `order: "desc"`。
  - 游标只对产生它的 `order` 有效，换了 `order` 要从头读。
  - `desc` 的 `after` 传入整数、`asc` 的 `after` 传入游标文本，或游标格式无效：400（`field` 为 `after`）。
  - `asc` 的 `after` 写成数字字符串（`"123"`）时收成整数。
- `order` 不是 `asc` / `desc` 400，`field` 为 `order`。该类型没有单据日期列时 `desc` 400（现有类型都有）。单据日期是 NULL 的单据排在最后。
- `order_applied` 表示排序是否按请求执行；没给 `order` 时响应不带它。
  - `true`：按请求的顺序排（`asc` 总是 `true`）。
  - `false`：桥版本低于 API、不支持 `order`。列表是最旧在前，`next` 是整数主键，继续读时不要带 `order`。
- 游标里的日期按 datetime 全精度比较，须在 1753-01-01 到 9999-12-31 23:59:59.997 内，否则 400。
- `desc` 按主键游标分页；没有日期索引时每页要扫一遍筛选后的集合，用 `date_from` 等条件缩小集合。

## 新增 {#create}

新增一张未审核的单据。

```op
POST vouchers/create
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order",
 "head": {"ccuscode": "C900001", "cdepcode": "D901"},
 "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 113}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}}
```

- `head` 为对象，`lines` 为对象数组，字段值通常为字符串、数字或布尔。物料清单行可带 `substitutes`、`locators` 对象数组，生产订单行可带 [`components`](../ref/production/production-order.md#create-components) 对象数组；支持序列号的库存单据另可带 `serials` 字符串数组。
- 表体行数上限随桥 `maxLines` 配置（缺省 500，范围 1 到 2000，以 `meta` 返回的 `features.max_lines` 与各类型 `writable` 项为准）。受 U8 限制的类型另有上限：

  | 类型 | 上限 |
  | --- | --- |
  | 采购手工结算 | 账套 U8 选项 `PU.iSettleLoadRowCount`（出厂 400，最多 2000；`meta` 报出厂值） |
  | 生产订单新增与修改 | 50 |
  | 产成品入库参照产品检验单、采购入库参照来料检验单，每张检验单 | 20（合并检验；非合并检验 1） |
  | 检验单参照报检单 | 普通检验 1 行；来料、产品合并检验用 `source_ids`，每张 2–20 条不重复的报检单表体行 |
  | 总账凭证分录 | 2 到 200 |
  | 多来源生单的 `sources` 张数 | 1 到 200（合计行数随 `maxLines`） |
- 能新增的类型和字段名单见各接口页（可写字段表由 meta 生成）；不能新增的类型 400「该单据类型不支持新增」。固定资产变动单用 [`fa/changes/create`](../ref/archives/assets.md)。
- 新单据通常未审核。来料、产品报检单由 U8 按账套选项自动审核；其他报检单开启自动审核时由桥在保存后补审，补审失败仍返回新增成功并带 `auto_verify_error`。以响应的 `state` 为准。供应商存货调价单的顶层字段 `overwrite` 见[价格已存在时](../ref/purchase/vendor-price-adjust.md#overwrite)。成功响应的 `state` 和表体行数 `lines` 因类型而异（销售订单和库存类单据只返回 `state`），以各接口页的响应示例为准；生产订单、物料清单另有专有键。
- 新增响应只返回单据 `id`，不返回行主键。要用这张单据的行生单（`source_line_id`），先用[读取](#load)或[列表](#list)取来源单据的行主键。
- 「生单」类型（只能参照来源新增）用 `vouchers/create` 是 400，改用[参照生单](#generate)。`ia_adjust`、`inventory_price_adjust` 只读，写路由一律 400。

### 字段规则 {#create-fields}

- 字段值不能填：
  - 主键和来源行 id：`id`、`autoid`、`isosid`、`idlsid`、`iposid`、`poid`、`dlid`、`cbsysbarcode`。
  - 单号、制单人、审核人、`ufts`、`editprop`。
  - 销售订单行的关闭人和累计数量：`cscloser`、`ifhquantity`、`ikpquantity`、`foutquantity`。
  - 行号 `irowno` 仅在该类型的可写字段表列出时可填；其他入库、其他出库等库存单据由桥按请求顺序编号，传了 400。
- 不在该类型允许名单里的字段 400「不能设置字段 x」；在名单里但不在 U8 行集 schema 里的 400「未知字段 x」；自定义项和自由项不接受前导零（`cdefine01`、`cfree07`）。
- 表头自定义项 `cdefine1`–`cdefine16`、表体自定义项 `cdefine22`–`cdefine37`、自由项 `cfree1`–`cfree10` 对多数类型可写，不逐页重复。
- 金额、价税、辅数量由接口计算，见[金额与计量](#amounts)。必填项、缺省值和类型专有校验见各接口页。

### 无来源新增 {#sourceless}

发货单、退货单、先开票的销售发票、到货单、采购退货单、采购发票、材料出库单等不挂来源单据的新增，账套选项不允许时 409 `state_mismatch`，消息带 U8 选项名；由 U8 组件拒绝的情况见下。

- 例如「账套设置了普通销售必有订单（SA.bMustSO_ptxs），不能无来源录入发货单」。
- 各类型对应的选项和字段见各接口页。
- 退货单、红字先开票销售发票、采购退货单、红字采购发票和红字材料出库单（退料）不受该选项限制。
- `SA.bMustSO_ptxs` 与 `SA.bMustSO_thbydd`（退货必有订单）同时打开时，无来源退货单和红字先开票销售发票由 U8 组件拒绝：409 `u8_rejected`，消息是 U8 原文。

### 扩展自定义项与落库核对 {#extra-defines}

销售订单、发货单、销售发票、销售出库单的新增、修改、生单，另有表头、表体扩展自定义项（`chdefine1`–`chdefine99`、`cbdefine1`–`cbdefine99`）和少数纯标注列。它们不进 U8 组件，由接口在保存后写入并回读核对；按行参照生成的销售出库单随单据一起保存，接口回读核对，缺的补写。通用规则：

- 取值：
  - 编号：`cdefineN` 只收 1–16，`chdefineN`、`cbdefineN` 的 N 是 1–99，都不接受前导零。
  - 值是字符串（去首尾空白后最长 120 个字符）或有限数字（绝对值不超过 1e12）；JSON `null` 不接受。
  - 编码类字段（`cgatheringplan`、`caddcode`、`cunitid`、`cwhcode`）是非空字符串（最长 60 个字符）。
  - `inum` 是大于 0 的有限数字或数字字符串。
- 保存前校验，不符 400 `bad_request`（`field` 为请求字段路径，如 `lines.0.cbdefine5`）：
  - 列须在账套里存在（「账套没有扩展自定义项 cbdefine5（表 SO_SODetails_extradefine）」）；文本不超过列宽。
  - 数值列要能按数值解析（认指数写法如 `1E+01`；千分位、括号负数、货币符号 400），且列能表示该值（整型列须是整数，`decimal` 按精度和小数位，`money` 最多 4 位小数）。
  - 日期列须是 `yyyy-MM-dd`。
- 回读核对：保存后、提交前逐项回读（数值按数值、日期按日期、文本去首尾空白后不分大小写比较）。
  - 与请求不同时回滚，409 `u8_rejected`「U8 保存后 lines.0.cbdefine5 与请求不一致：请求 X，保存 Y」，`field` 为字段路径。
  - U8 组件已自行提交时 504 `outcome_unknown`。
- 修改时只核对请求里列出的字段，编码类字段的空串表示清空；没有请求的字段不回读、不比较。预演的 `docs` 和[读取](#load)的表头、表体另带这些扩展列（小写，如 `cbdefine5`、`chdefine3`）。
- 参与 U8 计算的字段（`cunitid`、`inum`、`cgatheringplan`）只交给 U8 组件：本账套的单据模板没有该字段时，保存前 400「本账套的单据模板没有 inum：它参与 U8 的计算，只能由 U8 组件保存，不能设置」，接口不补写。
- 哪些单据的哪些字段走这套规则，见[销售订单](../ref/sales/sale-order.md)、[发货单](../ref/sales/dispatch.md)、[销售发票](../ref/sales/sale-invoice.md)。

### 出入库单的项目 {#stock-project}

采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单的行可填写项目：项目大类 `citem_class` 和项目编码 `citemcode`。新增、修改，以及采购入库、产成品入库、材料出库的参照生单都收；销售出库单生成后用修改填写。

```json 行
{"cinvcode": "I0001", "iquantity": 2, "citem_class": "00", "citemcode": "DEMO-001"}
```

- 两个字段须同时填写；修改时只给一个，另一个取行上原值。
- 大类名称 `citemcname`、项目名称 `cname` 由接口按档案写，不收。项目档案取大类登记的档案表（`fitem.ctable`）；借用存货档案的大类，项目编码就是存货编码。
- 修改时两个都给空串 `""`，清空行上的项目；清空也要有项目字段的字段权限。没有给项目字段的修改不改动、也不检查原有项目。
- 参照生单时没有给项目的行，项目为空，不取来源单据的项目。销售出库单例外：生单不收项目，取发货行、退货行的项目。
- 新填的项目在保存的事务里锁住再查一次，期间被删除或关闭时 `400`，单据不保存。
- 换存货不改项目，需要时在同一行里一起给新的项目。

| 条件 | 结果 |
| --- | --- |
| 大类、编码只有一个有值 | `400`（`field` 为缺的那个字段，如 `lines.0.citemcode`） |
| 大类或项目不存在 | `400` |
| 项目已关闭（结算） | `400` |
| 新增、更换或清空项目而没有项目字段的字段权限，或没有该项目的数据权限 | `403 no_permission` |

### 序列号 {#serials}

序列号管理的存货（存货档案「序列号管理」，账套已启用库存选项「启用序列号管理」）一件一个序列号。新增、生单、[修改](#serials-update)时行上可带 `serials`，由 U8 的序列号组件在同一事务里保存。

```json 新增的行
{"cinvcode": "I0001", "iquantity": 2, "iunitcost": 5, "serials": ["SN0001", "SN0002"]}
```

```json 读取的行
{"AutoID": "1000456", "cinvcode": "I0001", "iquantity": "2",
 "serials": [{"sn": "SN0001"}, {"sn": "SN0002", "position": "P01"}]}
```

- 新增（`vouchers/create`）：采购入库、产成品入库、其他入库、其他出库、销售出库、调拨单、材料出库。
- 生单（`vouchers/generate`，含 `sources`）：采购入库、产成品入库、材料出库、销售出库、调拨单的各种来源（材料出库参照限额领料单除外，生成后修改时录入）。
- 红字单据同样收：序列号类型由 U8 按单据方向判断。红字入库的序列号须在库，红字出库的序列号须已出库（库存选项 `bCanInputSNForRedMaterialOut`、`bCanInputSNForRedOtherOut`、`bCanInputSNForRedSaleOut` 打开时，对应的红字单据可以录入新序列号）。
- `serials` 是字符串数组，不符 400（`field` 为 `lines.N.serials`，多来源时 `sources.N.lines.M.serials`）：
  - 每个 1 到 60 个字符，不含控制字符。
  - 个数等于该行数量（生单 `quantity`，新增调拨单 `iTVQuantity`，其余 `iQuantity`；1 到 100000 的整数，红字按绝对值）。
  - 同一存货在整张请求里不能重复（不分大小写）。
- 账套未启用序列号管理 409 `state_mismatch`；存货不是序列号管理 400。这两项在取单号之前检查，不占单号。
- `meta/fields`（`op=create`、`op=generate`、`op=update`）的表体字段列出 `serials`。
- U8 只给启用序列号管理的仓库（仓库档案）记录序列号状态并检查是否在库；其他仓库只保存明细。
- 保存后的明细行按行号（请求次序）、存货和来源行与请求对应，找不到唯一的一行时 409 `state_mismatch`，整张单据不保存。
- 蓝字销售出库生单时，出库仓库启用序列号管理的，`serials` 须是该仓库在库的序列号；红字按入库方向，见上。
- 发货单已录入序列号（在 U8 客户端录入）时，U8 自动将其带入销售出库单，无需重复提供；若提供 `serials`，仅可使用该发货行上的序列号，否则 409 `u8_rejected`。发货行部分出库时必须提供，拆分为多行（多个仓库、批号、货位）或从其他仓库出库时每行均须提供，否则 409 `state_mismatch`。
- 增加库存的行序列号已在库或已录入、减少库存的行序列号不在该仓库在库：409 `u8_rejected` 带 U8 原文，整张单据不保存。
- 不带 `serials` 时仍保存（U8 允许），但审核时 U8 拒绝「序列号录入个数不等于数量」，可以用 `vouchers/update` 或在 U8 客户端补录。
- 读取时返回每行的全部序列号，不截断；整个响应超过 8 MiB 时按[通用约定](conventions.md)处理。
- 读取时每行的 `serials` 项：`sn`，另有非空的 `batch`、`position`（调拨单为调出货位，另有调入货位 `in_position`）、`memo`。审核、弃审、删除时序列号状态由 U8 自动更新；删除单据时一并删除其序列号，各序列号恢复至保存该单据前的状态。

#### 修改序列号 {#serials-update}

`vouchers/update` 修改未审核的采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库、调拨单时，行上可带 `serials`，给出该行**保存后的全部序列号**：

```json 修改的行
{"op": "update", "line_id": 1000456, "iquantity": 3, "serials": ["SN0001", "SN0002", "SN0003"]}
```

| 行 | 结果 |
| --- | --- |
| 带 `serials` | 整行替换为给出的序列号，个数等于保存后的数量（可以只给 `serials`，不给数量） |
| `"serials": []` | 清空该行的序列号 |
| 不带 `serials` | 序列号、备注和序列号自定义项不变 |
| 未携带 `serials`，但修改了已录入序列号行的数量或存货，或使用 `positions` 拆分为多个货位 | 400，`field` 为 `lines.N.serials` |
| `op` 为 `add` | 同新增，可不带 |
| `op` 为 `delete` | 序列号随行删除；带 `serials` 时 400 |

- 同一存货的序列号在整张单据中不可重复，包括未修改的行。将序列号移至另一行时，两行均须提供 `serials`。
- 已有的行不能换成序列号管理的存货（409 `state_mismatch`，带 `serials` 也不行）：删除该行后新增。
- 替换时原来就在单据上的序列号保留它的备注和序列号自定义项。
- 已录入序列号的单据不能同时改仓库（409 `state_mismatch`），先清空各行的序列号再改。
- 由来源单据审核生成的其他出入库单带序列号时不能修改（409 `state_mismatch`），先弃审来源单据。
- 填 `serials` 的行可以用 `positions` 给一个货位，不能给多个（400）；修改后行上仍有多条货位记录时，不能给非空的 `serials`（409 `state_mismatch`，调拨单除外）。
- 被拒绝时整张单据和原有的序列号都不变。修改或删除返回 504 `outcome_unknown` 表示 U8 中途结束了事务，须核对单据的序列号。

### 一行分到多个货位 {#positions}

采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单的一行可以放进（或取自）多个货位：行上用 `positions` 代替单个货位 `cposition`，新增、修改、参照生单都收（材料出库参照限额领料单生成时除外，生成后修改时指定）。键与[读取](#load)返回的 `positions` 相同。

```json 新增的行
{"cinvcode": "I0001", "iquantity": 5, "iunitcost": 5,
 "positions": [{"cposcode": "P01", "iquantity": 2}, {"cposcode": "P02", "iquantity": 3}]}
```

```json 参照生单的行
{"source_line_id": 1000123, "quantity": 5,
 "positions": [{"cposcode": "P01", "iquantity": 2}, {"cposcode": "P02", "iquantity": 3}]}
```

```json 修改的行
{"op": "update", "line_id": 1000456, "iquantity": 4,
 "positions": [{"cposcode": "P01", "iquantity": 1}, {"cposcode": "P02", "iquantity": 3}]}
```

- 每项必填 `cposcode`（本仓库的末级货位，同一行不能重复）和 `iquantity`（不为 0，各项方向一致）；最多 200 项。
- 数量合计须等于该行数量（按绝对值比较）。参照生单和红字退库的请求数量填正数，`positions` 也填正数，接口按单据方向写入。
- 参照多张来源生单时，写在 `sources[].lines[]` 的行上，`field` 相应为 `sources.<i>.lines.<j>.positions…`。
- 件数 `inum` 可省，省略时按数量分摊；要填就每项都填，合计等于该行件数。
- `cbatch`、`cfree1`–`cfree10` 取自明细行，给了必须与明细行一致。一行只有一个批号；不同批号请分成多行。
- 新增的行保存后按行号（请求次序）、存货和来源行与请求对应，找不到唯一的一行时 409 `state_mismatch`，整张单据不保存。
- 修改时给出该行保存后的全部货位，原有记录整体替换；`iquantity`、单价等可以同时改。行上已有货位记录时，存货、批号、自由项、计量单位、生产日期、失效日期等货位记录里也有的列不能同时改（409），要先[取消货位](../ref/stock/position-adjust.md#position-clear)才能改；没有货位记录的行可以在一次修改里换存货并指定货位。
- 行上已有多条货位记录时（包括在 U8 客户端指定的），其他行和表头照常修改；本行可改备注和自定义项，用单个 `cposition` 改货位返回 409，请用 `positions`。
- 出错返回 400，`field` 指到具体项（如 `lines.0.positions.1.cposcode`）；货位档案在取单号之前检查，不占单号。U8 拒绝（如货位存量不够「不允许零出库」）返回 409 `u8_rejected`，整张单据回滚。
- 操作员没有该仓库的数据权限，或 U8 打开了货位权限控制（库存选项 `bPostionCheck`）而没有其中某个货位的权限时，返回 403，不查询货位结存。
- 新增、生单时填 `serials` 的行不能填 `positions`；修改时只能给一个货位。期初结存单、调拨单、形态转换单、组装拆卸单、盘点单、不合格品记录单和处理单、限额领料单不收。
- `meta/fields` 的表体字段列出 `positions`。

## 修改 {#update}

修改未审核、未关闭且没有下游的单据：改表头、改表体行，或增删表体行。

```op
POST vouchers/update
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123,
 "head": {"cmemo": "示例备注"},
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 20}, {"op": "delete", "line_id": 1000457}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

`head` 与 `lines` 至少一项非空，两项都空 400「没有要修改的内容」；类型不在可修改名单里 400「该单据类型不支持修改」。各类型的行操作如下，具体限制见对应接口页：

| 组 | 类型 | 行操作 |
| --- | --- | --- |
| 自由修改 | `sale_order`、`sale_quote`、`purchase_order`、`other_in`、`other_out`、`transfer`、`purchase_requisition`、`shape_change`、`transfer_request`、`position_adjust`、`stock_check`、`scrap_record`、`scrap_disposal`、`stock_opening`（第二级） | `add`、`update`、`delete` |
| 自由修改（限来源） | `purchase_in`（来源为库存，含蓝红字）、`sale_out`（来源为库存）、`material_out`（来源为库存；打开「领料必有订单」时只限红字）、`product_in`（来源为库存） | `add`、`update`、`delete` |
| 生单来的单据 | `dispatch`、`sale_return`、`sale_invoice`、`sale_out`（来源为发货单）、`product_in`、`material_out`（来源为生产订单）、`purchase_in`（来源为采购订单、采购到货单或来料检验单）、`arrival`、`purchase_return`、`purchase_invoice`、`arrival_reject` | `update`、`delete`；销售单据（`dispatch`、`sale_return`、`sale_invoice`）与采购单据（`arrival`、`purchase_return`、`purchase_invoice`、订单/到货来源 `purchase_in`）、`material_out`、来源为生产订单或产品检验单的 `product_in` 另支持同来源 `add` |
| 应收应付手工单 | `ar_receipt`、`ap_payment`、`ar_bill`、`ap_bill`、`ar_refund`、`ap_refund` | `add`、`update`、`delete` |
| 退货申请单 | `sale_return_apply` | `add`（参照蓝字发货单行）、`update`、`delete` |
| 组装、拆卸 | `assembly`、`disassembly` | `add`、`update`、`delete`，保存时核对套件和散件 |
| 领料申请 | `material_app` | `add`、`update`、`delete`，限未关闭、没有材料出库单且不是参照生产订单生成的 |
| 限额领料 | `limit_issue` | `add`、`update`、`delete`，限未关闭；分过单后只能改计划出库数量 |
| 供应商存货调价 | `vendor_price_adjust` | `add`、`update`、`delete`，已有行不能改 `operationtype`、`ipriceid` |
| 不良品处理 | `qm_incoming_reject`、`qm_product_reject` | 改表头；处理行 `add`、`update`、`delete` |
| 质量单据 | `qm_incoming_check`、`qm_product_check`、`qm_other_check`、`qm_other_inspect` | 不收 `lines`，只改表头 |

- 通常只改未审核、未关闭、没有下游的单据，否则 409 `state_mismatch`；在审批中 409 `workflow_enabled`。例外：生产订单按行状态判断；来料、产品检验单审批中满足权限和流程条件时可改；未审核的销售出库单已有下游发票时可只改表头自定义项。各类型的拒绝条件见各接口页。
- 销售订单、采购订单被其他操作员锁定时修改也是 409 `state_mismatch`「单据已被 X 锁定」，见[销售订单锁定](../ref/sales/sale-order.md#lock)。已审核的单据改用[变更](#change)。
- 来源为发货单的销售出库单另收下面三个键（别的类型带它们 400），见[销售出库单](../ref/stock/sale-out.md#update-joint)：
  - `dispatch`：同一事务里变更来源发货单的日期和行数量。
  - `reverify`：已审核的先弃审、改完再审核。
  - `unverify`：已审核的先弃审、改完不审核。
- 成功响应的 `lines` 是保存后的表体行数。U8 的销售、应收应付业务组件保存时不写修改人，接口补写修改人、修改日期和修改时间（行集里有这些列时）。
- 提交后回读失败 504 `outcome_unknown`：修改已保存，不要重投。

### 行操作 {#lines}

`lines` 的行数上限统一随桥 `maxLines` 配置（缺省 500，生产订单固定 50，以 `meta` 返回值为准），每行有 `op`：

| `op` | 要求 |
| --- | --- |
| `add` | 不能带 `line_id`，其余键是字段值，名单同新增 |
| `update` | `line_id` 为正整数，至少再改一个字段 |
| `delete` | 只能有 `op` 和 `line_id` |

- 其他 `op` 400「op 只能是 add、update 或 delete」；同一请求 `line_id` 重复 400「明细行重复」；`line_id` 不属于本单 400「明细行不存在」；删光现有行又不新增 400「不能删除全部明细」。
- 原位换存货（`cinvcode`）：
  - 只有其他入库（08）、其他出库（09）、调拨单（12）、调拨申请单（62）、无来源材料出库单（11）、无来源产成品入库单（10）、无来源采购入库单（01）的无货位行和限额领料单（39）的行支持。
  - 组装单 13、拆卸单 14、形态转换单 15、货位调整单 19、销售出库单 32 及已有货位记录的行返回 400「不能修改存货编码，请删除该行后新增」。
- 物料清单按 `sort_seq` 定位行。生产订单支持 `add`、`update`、`delete`：新增要求订单有未审核的行，删除限未审核、未关闭且没有下游的行，新增行不收 `components`。规则见[物料清单](../ref/production/bom.md)、[生产订单](../ref/production/production-order.md)。
- 文本字段送空串 `""` 为清空；任何字段送 JSON `null` 都返回 400 `bad_request`。

### 生单来的单据 {#update-sourced}

这些单据挂着来源行，按类型放行行操作与可写字段：

- **新增行**：销售单据（`dispatch`、`sale_return`、`sale_invoice`）与采购单据（`arrival`、`purchase_return`、`purchase_invoice`、来源为采购订单 / 采购到货单的 `purchase_in`，含参照采购退货单的红字）允许 `op: add`，参照本单来源单据的行（先开票和红冲蓝字的销售发票不可新增行，400 `bad_request`）；`arrival` 与 `purchase_in` 另可参照本单尚未引用的来源单据（见各接口页）。
- **增加数量**：上述单据允许，上限如下。来源为发货单的 `sale_out`、来源为生产订单或产品检验单的 `product_in`、来源为生产订单的 `material_out` 亦允许增加（超领由 U8 判断）。其中 `product_in`（生产订单、产品检验单来源）和 `material_out`（生产订单来源）可 `add` 来源行，来源可为本单尚未引用的单据；`sale_out` 不可新增行。

  | 单据 | 超过来源剩余时 |
  | --- | --- |
  | 发货单 | 账套销售选项 `SA.bOverOrder` 为 `True` 时超过 409 `state_mismatch` |
  | 到货单、来源为采购订单的采购入库单 | 上限遵循采购选项 `PU.bOverPO` 与存货档案 `fInExcess` |
  | 退货单、发票、采购退货单、来源为来料检验 / 到货单的入库单 | 409 |

- **只能缩减**：到货拒收单 `arrival_reject`。
  - 不能 `add`（400「该单据类型修改不能新增行」）。
  - 大于原数量 400「修改只能减少数量」。
  - 不良品处理单来源（产品、来料）的 `product_in`、`purchase_in` 锁定数量不能改。
- 可以删行（至少留一行），不良品处理单来源的 `product_in`、`purchase_in` 除外；数量不大于 0 400「数量必须大于 0」。
- 红字单据（退货单、红字销售发票、采购退货单、红字采购发票、红字材料出库、红字产成品入库）按绝对值比较，请求写正数，接口写负数，同生单。
- **可写字段**：只有各接口页所列，加表头 `cdefine1`–`cdefine16`、表体 `cdefine22`–`cdefine37`。名单外 400「不能修改字段 x」，在名单里但不在 U8 行集 schema 里 400「未知字段 x」。
  - 销售单据（`dispatch`、`sale_return`、`sale_invoice`）可改单价、价税合计、税率、折扣 / 扣率：每行最多给一个驱动价 / 折扣键，逐行重算并在提交前核对金额；已开票发货行不能改价、税率、折扣。
  - 采购单据（`arrival`、`purchase_return`、`purchase_invoice`、有来源 `purchase_in`）可改单价与税率（单价键互斥，按原含税口径重算）。
  - 来源为发货单且未审核的销售出库单支持表体扩展自定义项 `cbdefine1`–`cbdefine99`。换仓库 `cwhcode` 仅在库存选项 `ST.bCanModifySaleoutWh` 开启且无货位、序列号、批次、跟踪号时开放。
  - 不能改：存货编码、来源行关联、退货单的 `bneedbill` / `invoiced`、销售发票的 `cvouchtype`。
- **金额重算与回写核对**：修改了数量或价格字段的行按该类型生单时的算法重算金额，见[金额与计量](#amounts)。
  - 事务里先锁来源行读累计数，保存后按每行数量差核对来源累计数（未改的行应变 0）。
  - 另核对本单行数、数量，销售单据改价行和新增行的原币与本币金额，`SO_SODetails.iFHMoney` / `iKPMoney`，销售发票关联出库行 `rdrecords32.fSettleQty`，销售出库单换仓后的 `CurrentStock.fOutQuantity`。
  - 不符回滚，409 `u8_rejected`，审计 `detail` 记基准值和实际值。U8 在保存中已自行提交时为 504 `outcome_unknown`，需人工核对。

## 删除 {#delete}

删除一张未审核的单据，并挡住下游。

```op
POST vouchers/delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "deleted": true}
```

- [限额领料单](../ref/stock/limit-issue.md#delete)连同它生成的未审核材料出库单一起删除，响应 `deleted_docs` 列出这些单据。
- 成功 `deleted` 为 true 表示表头已不在；报检单、检验单、物料清单另带 `code`（被删单号）。类型不在可删除名单里 400「该单据类型不支持删除」。
- 只删未审核的单据，并挡住下游（409 `state_mismatch`）；各类型的下游条件见各接口页。销售订单、采购订单被其他操作员锁定时 409 `state_mismatch`。
- 扩展自定义项：删除发货单、蓝字销售发票时，接口在同一删除事务里一并删掉它的扩展自定义项行；U8 已连带删除时无操作。预演随事务回滚。
- 货位：库存单据（采购入库、其他入库、其他出库、销售出库、材料出库、产成品入库）有货位记录时，删除事务里先清掉该单据的货位记录并回退货位存量，再删除。
  - U8 拒绝清货位：409 `u8_rejected`（原文带回）。
  - 删除后货位记录或表头仍在：回滚，409 `u8_rejected`。
- 由 U8 自行提交的删除（报检单、检验单、不良品处理单、退货申请单等）不在接口的事务里：条件在单据锁下查完，调用后在新连接上确认表头已不在；调用异常且回读不清 504 `outcome_unknown`，先[读取](#load)核对再决定是否重发。

## 审核与弃审 {#verify}

审核或弃审单据。

```op
POST vouchers/verify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

`action` 是 `verify`（审核）或 `unverify`（弃审）；采购发票、销售发票另有 `arap_verify`、`arap_unverify`（应付、应收审核），其他类型送这两个值 400。

成功响应：

- `type`、`id`、`action`。
- 有则返回：`verified_by`、`verified_at`、`acc`、`state`、`generated`（审核时 U8 生成的下游单据）、`ar_verifier`（销售发票的应收审核人）。收付款单、应收应付单和生产订单可能不返回 `acc`。

- 调用前单据已经处于目标状态：409 `state_mismatch`。
- 成功的判定：U8 返回成功，接口提交后在一条新连接上读到目标状态：审核人和审核日期都非空、审核人等于登录操作员的姓名；弃审则两者都空。回读对不上是 504 `outcome_unknown`（销售报价单为 409 `state_mismatch`），这时事务已经提交：先读取单据核对，不要直接重发。
- 销售订单被其他操作员锁定时审核、弃审也是 409 `state_mismatch`。
- [限额领料单](../ref/stock/limit-issue.md#verify)的审核是结束本轮领料：只有 `verify`，响应没有 `verified_by`、`verified_at`。
- 检验单（QM03、QM04）不能直接审核，用 [`workflow/*`](../ref/quality/workflow.md)。各类型的前置条件、特例和另带的响应键见各接口页。
- 销售订单、发货单另有专用审核路由，见[销售订单](../ref/sales/sale-order.md#verify-route)、[发货单](../ref/sales/dispatch.md#verify-route)。

## 关闭与打开 {#close}

关闭或打开单据，整单或按行。关闭只表示不再参照生单，不要求已全部处理。

```op
POST vouchers/close
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123, "action": "close", "line_ids": [1000456]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "action": "close", "closed": false, "closed_by": "", "closed_at": "",
 "lines": [{"line_id": 1000456, "closed": true}]}
```

- 可关闭的类型：`sale_order`、`dispatch`、`sale_return`、`sale_return_apply`、`sale_quote`、`purchase_order`、`arrival`、`purchase_return`、`purchase_requisition`、`material_app`、`transfer_request`、`limit_issue`、`production_order`。
  - 其他类型（含 U8 没有关闭功能的 `sale_invoice`、`sale_out`、`purchase_in`、`purchase_invoice`）400「该单据类型不支持关闭」。
  - `action` 只能是 `close` 或 `open`，否则 400「action 只能是 close 或 open」。
- `line_ids` 省略表示整张单据；带上则为不重复的正整数（各类型的行主键），上限随桥 `maxLines` 配置（缺省 500，以 `meta` 为准）。
  - 写成 JSON `null` 是 400，不视为整单。
  - `sale_quote`、`transfer_request` 与 `limit_issue` 只支持整单，带 `line_ids` 返回 400「该单据类型只支持整单关闭或打开」。
- 关闭时是否要求已审核按类型区分。`sale_return_apply` 的 U8 组件不检查审核状态，接口按其他销售单据的规则要求已审核（以审核人非空为准）：

  | 类型 | 关闭时 |
  | --- | --- |
  | `dispatch`、`sale_return`、`sale_return_apply`、`purchase_order`、`purchase_requisition`、`production_order` | 要求已审核，否则 409「单据未审核」 |
  | `sale_order`、`sale_quote`、`arrival`、`purchase_return`、`material_app`、`transfer_request` | 允许未审核 |
  | `limit_issue` | 不要求（U8 没有审核状态） |

  - 未审核单据受审批流控制或审批在途时返回 409 `workflow_enabled`（同修改、删除）。
  - 已审核单据不另加审批流检查（请购单仍检查审批流）。
- 状态检查（不符 409）：
  - 整单已关闭再关：「单据已关闭」。
  - 整单打开：销售类（`sale_order`、`dispatch`、`sale_return`、`sale_return_apply`、`sale_quote`）、`purchase_requisition` 与 `limit_issue` 要求表头已关闭；`purchase_order`、`arrival`、`purchase_return`、`material_app`、`transfer_request` 在表头与各行均未关闭时拒绝。消息都是「单据未关闭」。
  - 按行：逐行检查，已关再关或未关打开均 409。
  - 提交前在同一事务内核对表头与目标行关闭人（`sale_quote` 与请购单整单只核表头），不符回滚 409；U8 已自行提交时 504 `outcome_unknown`。
- 功能权限：下列类型在调用 U8 之前按功能 id 校验，无权限 403 `no_permission`：

  | 类型 | 功能 id |
  | --- | --- |
  | `dispatch` | `SA03020105` / `SA03020106` |
  | `sale_return` | `SA03020205` / `SA03020206` |
  | `sale_return_apply` | `SA03250105` / `SA03250106` |
  | `sale_quote` | `SA03000104` / `SA03000112` |
  | `purchase_return` | `PU04200203` |
  | `material_app` | `ST011903` |
  | `transfer_request` | `ST01130104` |
  | `limit_issue` | `ST010709` |
- 成功响应：`ok`、`type`、`id`、`action`、`closed`、`closed_by`、`closed_at`，`lines` 是全部表体行 `{line_id, closed}`。
  - `sale_quote`、`limit_issue` 表体无关闭人，行的 `closed` 随表头。
  - 请购单整单关闭、打开返回 `lines: []`；按行返回全部表体行。
  - 响应结构固定，不支持 `fields`、`compact`（预演响应可以）。
- 各类型的特例（仅整单、红蓝字要求、生产订单权限等）见各接口页。

## 参照生单 {#generate}

参照来源单据的行生成新单据，来源行的累计数量由 U8 回写。

```op
POST vouchers/generate
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "dispatch", "id": 1000123,
 "lines": [{"source_line_id": 1000456, "quantity": 5}]}
```

```json 响应
{"ok": true, "type": "dispatch", "id": 1000321, "code": "0000000321", "source_type": "sale_order", "source_id": 1000123,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- `type` 是要生成的单据，`id` 是来源单据主键，可选 `source_type`、`head`、`lines`。来源须已审核、未关闭（采购发票直接参照采购订单不看关闭状态）；新单据通常未审核（销售发票为未复核），例外见[新增](#create)。[限额领料单](../ref/stock/material-out.md#generate-limit)没有整单审核，只要求未关闭。
- `source_type` 省略取该目标的缺省来源。
  - 来源不在名单里 400「该单据类型不能参照此来源类型生单」；类型不能生单 400「该单据类型不支持生单」。
  - 各目标的来源、表头和行可写字段见目标单据的接口页。
  - 单号通常由 U8 生成。采购发票必填 `head.cPBVCode`（最长 30 个字符）；生产订单的 `head.mo_code` 按编号规则填写（完全手工编号必填，完全自动编号不能填）；参照发货单生成销售出库单可指定 `head.ccode`（[指定单号](../ref/stock/sale-out.md#generate-code)）。
- 来源行主键 `source_line_id` 取自来源单据的[读取](#load)响应（新增来源单据的响应不返回行主键）。
  - 每行必填 `source_line_id`（正整数）和 `quantity`（大于 0，不超过 1000000000000；例外见[多张来源](#generate-sources)；参照限额领料单时负数表示退料）。
  - `source_line_id` 和 `quantity` 使用上述小写键名。其余业务字段按各接口页填写；同一字段以不同大小写重复提交时返回 400「字段重复」。
  - 同一来源内的来源行主键不得重复（400「来源明细重复」）。例外：销售出库同一发货行可按仓库、批号、货位拆行；[不良品处理单](../ref/quality/reject.md#generate)每行一种处置，各行的来源行相同。
  - 可生单数量按目标和来源确定，超过时 409「超过可生单数量」。例外：采购发票直接参照采购订单时不按订单数量和关闭状态限制；销售出库给 `allow_over_dispatch: true` 时按库存选项和存货的超额上限[超发](../ref/stock/sale-out.md#generate-limit)；材料出库超领由 U8 判断；产成品入库按库存选项 `ST.bOverMPIn` 判断；[产品报检单](../ref/quality/inspect.md#generate)按质量选项「产品报检控制方式」判断。其余限制见各接口页。
- 成功响应：`ok`、`type`、`id`、`code`、`source_type`（实际来源）、`source_id`、`state`、`lines`（新单据的表体行数）。
  - 用 `sources` 参照[多张来源](#generate-sources)时另有 `source_ids`。
  - 检验单、不良品处理单另有 `wf`；生产订单另有 `allocates`、`details`、`warnings`。

### 多张来源 {#generate-sources}

一张单据参照多张来源单据时，用 `sources` 代替 `id` 和 `lines`，不能与它们或 `source_ids` 同时给。

| 目标 | 来源（`source_type`，第一个是缺省） |
| --- | --- |
| [`sale_invoice`](../ref/sales/sale-invoice.md#generate) | `dispatch`、`sale_return`（后者须开启 `allowMixedReturnInvoices`） |
| [`dispatch`](../ref/sales/dispatch.md#generate-sources) | `sale_order` |
| [`purchase_in`](../ref/stock/purchase-in.md#generate-sources) | `purchase_order`、`arrival`、`qm_incoming_check`、`purchase_return`、`qm_incoming_reject` |
| [`arrival`](../ref/purchase/arrival.md#generate) | `purchase_order` |
| [`purchase_return`](../ref/purchase/purchase-return.md#generate) | `arrival`、`purchase_order` |
| [`arrival_reject`](../ref/purchase/arrival-reject.md#generate) | `arrival` |
| [`purchase_order`](../ref/purchase/purchase-order.md#generate) | `purchase_requisition` |
| [`purchase_invoice`](../ref/purchase/purchase-invoice.md#generate) | `purchase_in`、`purchase_order` |
| [`material_out`](../ref/stock/material-out.md#generate) | `production_order` |
| [`product_in`](../ref/stock/product-in.md#generate) | `qm_product_check`、`qm_product_reject`、`production_order` |

```json
{"type": "purchase_in", "head": {"cWhCode": "01"},
 "sources": [{"id": 1000045, "lines": [{"source_line_id": 1000061, "quantity": 2}]},
             {"id": 1000046, "lines": [{"source_line_id": 1000063, "quantity": 1}]}]}
```

- 1 到 200 张，`id` 不重复（400「来源单据重复」）；每张都要有 `lines`，合计行数随 `maxLines`。与 `id`、`lines` 同时给 400。
- [合并检验](../ref/quality/check.md#merge-check)不用 `sources`，用 `source_ids` 填报检单表体 `AUTOID`，不能同时给 `id` 或 `sources`。`merge_rules` 最多一项，缺省 `["0"]`。
- 各张来源须能合成一张单据（同客户或供应商、币种、汇率、业务类型等，见各接口页）。
- 出错时 `field` 指出是哪一张来源，如 `sources.1.lines.0.quantity`。
- `quantity` 可以为负的只有两种：红字入库单并入蓝字采购发票；开启 `allowMixedReturnInvoices` 后，已开票的退货行并入蓝字销售发票。
- 响应的 `source_id` 是第一张来源，`source_ids` 是全部来源，按请求顺序。
- 其他目标 400「不支持多来源生单」。

### 主键与回写核对 {#generate-check}

- 发货单（参照销售订单）和蓝字销售发票（参照发货单）生单：`id` 是 U8 `Save` 给出的新单主键，`code` 以库里该单的单号为准。U8 在取到的单号已被占用时会自行顺延到下一个空号（发货单与退货单同表同编号），所以 `code` 可能不是取号时的号。
- 保存后认不出新单、或认出的单据不属于目标类型（例如生成发货单却是退货单）：提交前回滚 409 `u8_rejected`；U8 已自行提交时 504 `outcome_unknown`。
- 提交后的回读发现类型不符，同样 504 `outcome_unknown`，`detail.reason` 是 `type_mismatch`、`detail.id` 是回读的主键。
  - 单据已保存，先在 U8 中核对，不要重投（同一个 `Idempotency-Key` 72 小时内重发得到同一个 504）。
- 采购发票和到货单保存后，接口在同一事务里核对本次数量已加到来源累计数上，否则回滚，409 `u8_rejected`。
  - U8 在保存中已自行提交时无法回滚：504 `outcome_unknown`「U8 已自行提交（已保存/已删除），回写核对失败，需要人工核对」，单据已落库。

## 变更已审核单据 {#change}

与 U8 客户端卡片上的「变更」相同：改已审核的发货单、销售订单、采购订单、蓝字到货单，保存后单据仍为已审核，表头写变更人（`cChanger`）。

```op
POST vouchers/change
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "id": 1000123,
 "lines": [{"op": "update", "line_id": 1000456, "iquantity": 12}]}
```

```json 响应
{"ok": true, "type": "sale_order", "id": 1000123, "code": "0000000123", "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"}, "lines": 1}
```

- 请求同[修改](#update)：`type`、`id`，`head`、`lines` 至少一项非空，行 `op` 为 `add`、`update`、`delete`，可写字段、新增行规则与该类型的修改相同。
  - 只有 `dispatch`、`sale_order`、`purchase_order`、`arrival` 收，其他类型 400。
  - 未审核的单据用修改。
- 另收可选 `reason`（1 到 120 字，去首尾空白，不含控制字符）：只有发货单可填，写入变更原因；销售订单、采购订单、到货单填写 400。
- 拒绝：
  - 未审核 409 `state_mismatch`「单据未审核，请用修改」。
  - 整单关闭、要改或删的行已关闭、他人锁定（销售订单、采购订单）：409 `state_mismatch`。
  - 表头改汇率而单据有已关闭明细：409 `state_mismatch`「单据存在已关闭明细，不能变更汇率」。
  - 审批流控制或审批中：409 `workflow_enabled`。
  - 各类型与修改的不同见各接口页。
- 保存后、提交前回读仍为已审核，否则回滚 409 `u8_rejected`。U8 已保存但回读失败 504 `outcome_unknown`，先[读取](#load)核对再决定是否重试。不写变更历史表（U8 的变更历史选项关闭时客户端也不写）。
### 策略与权限 {#change-policy}

- 写入策略的操作名是 `change`，要单独放行，放行 `update` 不连带放行 `change`。
  - 例如 `{"type":"dispatch","ops":["change"]}`；规则键 `write:voucher:<type>:change`。
  - 只读账套上 403 `account_read_only`，可配只读例外 `{"type":"vouchers","op":"change","voucher":"<type>"}`，见[只读账套](writes.md#read-only)。
- 单据锁、幂等键、预演（`rollback` 模式）同修改。
- 数据权限对象同该类型的读取。
- 功能权限（「录入」「修改」的功能 id 不放行变更）：发货单变更 `SA03020113`、销售订单变更 `SA03010105`、采购订单变更 `PU0306`、到货单变更 `PU04200112`。

## 金额与计量 {#amounts}

- 金额、税额、价税合计和辅数量由接口按单价和数量算好再交给 U8，调用方不必传（U8 业务组件保存时不重算）。
  - 销售单据逐行调用 U8 的 `BodyCheck` 重算，采购、库存按各业务的公式补算（见 [U8 行为说明](../u8-notes.md)「金额」）。
  - 有计量单位组的存货还要辅计量，缺了 U8 会拒绝；多计量单位存货的计量单位组、单位、换算率和件数通常由接口按存货档案补。
- 小数位：
  - 销售单据的生单和修改、出入库与调拨单的修改（库存期初结存除外），请求数量超过 6 位小数时先四舍五入到 6 位，再比较剩余、累计和算价；四舍五入后为 0 的按数量不大于 0 拒绝。注明最多 6 位小数的接口不收更长的数量（400），见各接口页。
  - 采购入库、到货单、采购退货单、采购发票的税率先四舍五入到 4 位小数，再算价和写入。
- 修改已有行数量时，浮动换算的存货按本行原数量与件数之比折算件数，固定换算的按换算率计算；同时更换存货、辅计量单位或换算率的按新换算率计算。
- 币种：
  - 无来源到货单、采购退货单只收本币供应商，汇率 1；参照来源生单用来源的币种和汇率（到货单可用 `head.iexchrate` 指定，本币须为 1）。销售单据、请购单（按行）可填外币，规则见各接口页。汇率为 1 时本币金额等于原币金额。
  - 采购单据、采购入库、税额拆分修正、应收应付单据及其处理的本币，以及总账凭证的原币，按 本币 = 原币 × 汇率 计算。
  - 按除法折算的币种（`caltype` 为 0）不支持，见[已知限制](../limitations.md)。
- 红字单据（退货单、采购退货单、红字发票、红字采购入库、红字材料出库、红字产成品入库）：请求的数量、金额填正数，接口写负数；修改时按绝对值比较。其他入库、其他出库用负数量表示红字。例外：红冲蓝字销售发票生单和修改时，行 `isum`（价税合计）填小于 0 的数，`quantity` 仍填正数，见[销售发票](../ref/sales/sale-invoice.md#generate)。
- 修改了数量的行，接口按该类型生单时的算法重算金额（销售按比例缩放后单行重算，采购按含税标志，库存按单价 × 数量），单价不变；仅修改备注、自定义项的行不重算金额。
- 销售订单新增和修改的计量组校验（数量、件数、换算率、计量单位）见[销售订单](../ref/sales/sale-order.md#measure)。

<details markdown="1"><summary>U8 实现</summary>

**读取**

- 销售订单和发货单的读取由 U8 按操作员的数据权限过滤。
- 登录子系统：

  | 范围 | 子系统 |
  | --- | --- |
  | 销售和质量单据；列表、现存量、`login-check`、不带 `type` 的待办 | `SA` |
  | 库存 / 采购 | `ST` / `PU` |
  | 收款单、客户退款、应收单 / 付款单、供应商退款、应付单 | `AR` / `AP` |
  | 生产订单 | 读取、关闭 `SA`；审核、新增、修改、删除 `MO` |
  | 物料清单 | 读取、列表 `SA`；审核、新增、修改、删除 `BO` |
  | 总账 / 档案 | `GL` / `AS` |

  个别写入另用 `QM`、`AR`、`AP`，在各接口页注明。
- 读取直接查表的类型不调用业务组件；SQL 读取的类型批量读取上限更高，见下文批量读取。

**按显示模板读取**

- 模板、字段、顺序和取值规则见 [U8 行为说明](../u8-notes.md)「按显示模板读取」。只查数据库，不调用 U8 业务组件。

**附件列表**

U8 单据卡片上的「附件」登记在通用附件表 `VoucherAccessories`，只查数据库，不调用 U8 组件。

- `VoucherTypeID` 是卡片号（`vouchers.CardNumber`，如销售订单 `17`）。
- `VoucherID` 是该卡片主键列（`vouchers.VchTblPrimarykeyNames`，应收应付单是 `cLink`）的值。

**最新在前**

`desc` 的实现：

- 续读条件 `(单据日期 <= D AND (单据日期 < D OR 主键 < ID)) OR 单据日期 IS NULL`，排序 `ORDER BY 单据日期 DESC, 主键 DESC`。
- 游标里的日期文本是 `CONVERT(varchar(23), CONVERT(datetime, 日期), 121)`，不丢精度；游标日期为空表示只剩日期为 NULL 的行。
- 其他筛选和数据权限条件与升序时相同。


**审核与生单的事务判定**

U8 返回成功后，接口检查本连接提交后事务计数 `@@TRANCOUNT` 为 0（U8 已自行提交时核对不过无法回滚，返回 504 `outcome_unknown`），并在一条新连接上（不加 `NOLOCK`）读回目标状态。

**删除时清货位**

库存单据在 `InvPosition` 有该单据的行时，接口先调用 U8 的 `ClearPosition`，U8 回退货位结存 `InvPositionSum`。

**金额重算**

销售按比例缩放后单行 `BodyCheck`，采购按 `btaxcost`，库存按单价 × 数量。

</details>

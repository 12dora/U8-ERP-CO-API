---
title: 元数据与字段标签
summary: 查询单据类型、可写字段、档案标签，以及本账套单据模板里的标签与显示模板。
---

六条只读路由，查询接口元数据、账套清单、字段标签、显示模板、设置指纹和手工生单的字段复制关系：

| 路由 | 登录 | 内容 |
| --- | --- | --- |
| `meta` | 否 | 与账套无关的静态名单：单据类型、可写字段、档案标签、预演模式、桥的路由表 |
| `meta/accounts` | 否 | 调用方可用的账套：名称、启用年度、本位币、各年度会计期间、是否只读 |
| `meta/fields` | 是 | 本账套单据模板里的中文名、类型、必填、枚举，是 `meta` 可写字段的子集；本账套的自定义项设置 |
| `meta/view` | 是 | 一个单据类型的全部显示模板，以及每张模板上看得见的表头字段和表体列 |
| `meta/settings_fingerprint` | 否 | 本账套 U8 销售/应收应付设置与参照视图的分块 SHA-256 指纹；`detail=1` 分页拉全列明细（运维读取，需信任项 `stats: true`） |
| `meta/parity_profile` | 是 | 统计窗口内手工单据各列的复制关系并分类（`copy` / `own` / `mixed` / `unknown`），输出单据画像 |

字段名以 `meta` 为准，API 请求模型里的 `Literal` 只是便利。接口页上的可写字段表由 `meta` 生成。

## 元数据 {#meta}

返回桥上的字段元数据，供调用方生成请求和校验字段。

```op
GET meta
```

- API：`GET /v1/co/meta`（读权限）。桥：`POST /u8co/v1/meta`，正常 HMAC 签名，请求体为空或 `{}`，其他字段 400「含未知字段」。客户端命令：`meta`（不读口令）。
- **不带** `acc`、`year`、`operator`、`password`、`password_enc`、`date`。桥不登录 U8、不进工作队列；内容由桥按自身的校验表生成。
- 缓存：桥在所有档案标签都读到后缓存到进程结束；API 在进程内缓存成功结果 60 秒，失败不缓存。缓存过期时同时到达的请求只调一次桥，其余等待（最多 100 秒，超时 503 `unavailable`）。
- 桥返回 504 `outcome_unknown` 时 API 改报 503 `unavailable`（只读，可直接重试）。

```json 响应
{"ok": true, "version": "1", "revision": "9f2c…", "complete": true,
 "kinds": [{"name": "sale_order", "title": "销售订单", "ops": {"create": true, "update": true, "delete": true, "verify": true, "close": true, "lock": true},
            "sources": [], "dry_run": {"create": "rollback", "verify": "rollback"},
            "writable": {"create": {"head": {"exact": ["ccuscode", "cdepcode"], "spans": [{"prefix": "cdefine", "from": 1, "to": 16}]},
                                    "lines": {"exact": ["cinvcode", "iquantity"], "spans": []},
                                    "required": {"head": [], "lines": []}, "lines_min": 1, "lines_max": 500}}}],
 "archives": [], "gl": {}, "list_kinds": ["sale_order"], "routes": [],
 "field_refs": {"ccuscode": "customer", "cinvcode": "inventory"},
 "gl_field_refs": {"account": "account", "dept": "department"},
 "dry_run_routes": {"gl/vouchers/create": "validate", "arap/writeoff": "rollback"},
 "features": {"signatures": {"summary": "ok"}, "compat": {"summary": "ok"}, "max_lines": 500}}
```

### 顶层字段 {#meta-fields}

| 字段 | 说明 |
| --- | --- |
| `version` | 元数据格式版本，现为 `"1"` |
| `revision` | 除 `features`、`read_only_accounts`、`read_only_exceptions` 外全部内容的规范 JSON（键按序数排序）的 SHA-256，十六进制小写。可用来判断是否需要重新生成调用方的字段表 |
| `complete` | 档案标签是否全部读到。某个档案的 EAI 字段定义读不到时为 `false`，该档案 `tags`、`writable` 为 null，另带 `tags_error` |
| `kinds` | 单据类型，见[下表](#meta-kinds) |
| `archives` | 档案类型，每项的字段见[下表](#meta-archives) |
| `gl` | 总账凭证：`head`、`line`、`cash_flow` 字段名，`required_head`、`required_line`，`lines_min` 2、`lines_max` 200、`cash_flow_max` 50、`post_max`（一次记账最多的凭证张数） |
| `list_kinds` | `vouchers/list` 支持的类型 |
| `routes` | 桥的全部路由，见下 |
| `field_refs` | 写字段名（小写）到档案类型的映射，例如 `ccuscode` → `customer`、`cinvcode` → `inventory`、`cwhcode` / `cowhcode` / `ciwhcode` → `warehouse`。用于将名称解析为编码时选档案 |
| `field_refs_notes` | `field_refs` 的补充说明（档案取决于单据的字段） |
| `gl_field_refs` | 总账分录键到档案类型：`account` → `account`、`dept` → `department`、`person` → `person`、`customer` → `customer`、`supplier` → `vendor`、`item` → `project`、`settle` → `settle_style`、`currency` → `currency`、`sign` → `voucher_sign` |
| `dry_run_routes` | 单据路由以外的写路由的预演模式，例如 `{"gl/vouchers/create": "validate", "archives/create": {"project": "rollback", "*": "validate"}, "arap/writeoff": "rollback"}`；值是模式名，或按档案类型分的对象（`*` 为其余类型）。不在表里的路由不支持预演，见 [写入](../../guide/writes.md#dry-run) |
| `dry_run_routes_notes` | 依赖账套选项的预演模式补充说明，例如[常规五项核算设置](../period/ia.md#scope)以外的 `ia/post`、`ia/period_end`、`periods/close` 预演返回 `validate` |
| `features` | 运行信息，例如 COM 签名自检 `signatures`（对象）、单据行数上限 `max_lines`（缺省 500，见[配置](../../configuration.md)）、发货单能否参照多张销售订单 `dispatch_multi_source`，可能随时变化。各操作的上限以 `writable` 的 `lines_max` 为准 |
| `read_only_accounts`、`read_only_exceptions` | 桥的只读账套和只读例外摘要，见 [健康检查](health.md#health-fields) |

`routes` 每项（分派表里的路由和 `login-check` 按路径排序，之后是 `meta`、`compat/status`、`perm/check_operations`、`meta/accounts`，请按 `path` 查找）：

| 字段 | 说明 |
| --- | --- |
| `path` | 桥路径 |
| `keys` | 请求体允许的顶层字段，含公共字段；为 null 表示分派表和字段表不一致，应当报告 |
| `optional` | `keys` 之外的可选字段：写路由的 `idempotency_key`、`caller` 和 `dry_run`。两条专用审核路由没有 `dry_run`；`arap/writeoff/auto` 的 `dry_run` 在 `keys` 里 |

### archives 每项 {#meta-archives}

| 字段 | 说明 |
| --- | --- |
| `name`、`root`、`rs_file`、`table`、`key`、`name_col` | 档案类型名、EAI 根标签、字段定义文件、表、键列、名称列 |
| `need_template` | 新增是否须带 `template` |
| `read_only` | 为 true 只能 get、list，`writable` 为空数组 |
| `deletable`、`updatable` | 是否支持 `archives/delete`、`archives/update`；只读档案和个别不支持的档案为 false |
| `tags` | EAI 字段定义里的全部标签。没有字段定义的只读档案为 null，不带 `tags_error`；`project` 固定为 `name`、`bclose`、`citemccode`（不走 EAI） |
| `writable` | `tags` 排除不可写的项；`project` 同 `tags` |
| `block` | 不能写的标签，另有公共的 `code`、`CreatePerson`、`ModifyPerson`、`ModifyDate` |
| `private` | get 正常返回，但不从模板复制的标签 |

### kinds 每项 {#meta-kinds}

| 字段 | 说明 |
| --- | --- |
| `name`、`title`、`family`、`sub_id`、`verify_sub` | 类型名、标题、所属族、登录子系统 |
| `tables` | `head`、`id`、`code`、`body`、`body_fk`、`line_id`、`verifier`、`verify_date` |
| `ops` | 各操作是否支持（布尔值），见下 |
| `sources` | 生单来源，第一个是缺省 |
| `blocked` | 任何写操作均不可填的字段（小写）：全局名单加该类型的主键、单号、审核人、审核日期列 |
| `dry_run` | 该类型各写操作的预演模式，如 `{"create": "rollback", "verify": "rollback", "generate": {"sale_order": "rollback"}}`（`generate` 按来源类型分）；不支持预演的组合不出现 |
| `writable` | 可写字段，见下 |

`ops` 的键：

| 键 | 说明 |
| --- | --- |
| `create`、`update`、`delete`、`verify`、`close`、`workflow`、`generate` | 对应操作 |
| `lock` | 只有销售订单为 true |
| `arap_verify`、`arap_unverify` | 能做应收应付审核、弃审的类型 |
| `writeoff`、`writeoff_cancel`、`writeoff_auto` | 参与核销的收付款单、发票、应收应付单 |
| `arap_merge` | 可并账的单据（发票、应收单、应付单） |
| `arap_transfer` | 可参与应收冲应付 / 应付冲应收的单据 |
| `arap_voucher` | 支持制单的单据（发票、应收应付单、收付款单、退款单，共八种） |

`writable`：

- `writable.create`、`writable.update`：不支持时为 null。`writable.generate`：按来源类型分的对象，没有来源时为 `{}`。
- 每个操作 `{"head","lines","required","lines_min","lines_max","line_control"}`。`head` 或 `lines` 为 `null` 表示该操作不接受对应部分；字段表非空表示支持该部分，是否必填由 `required` 和 `lines_min` 决定。字段表是 `{"exact":[…],"spans":[{"prefix","from","to"}]}`：`exact` 逐个列出的字段（小写），`spans` 是 `cdefine`、`cfree` 的编号区间，例如 `{"prefix":"cdefine","from":22,"to":37}`。字段名不分大小写。
- `required`：`{"head":[…],"lines":[…]}`，登录前检查的必填字段。U8 自身要求的字段（例如销售订单的客户）不在此列，缺了由 U8 拒绝。
- `line_control`：表体控制字段。修改是 `op`、`line_id`（物料清单是 `op`、`sort_seq`，`sort_seq` 也是新增行可写的字段）；生单是 `source_line_id`、`quantity`（必带）。
- `writable` 是与账套无关的静态名单。销售订单新增 / 修改、销售类无来源新增和生单的表头，字段还须出现在本账套的 U8 单据模板里（或由桥在模板外补写），否则 400；按本账套筛过的名单用[字段标签](#fields)。

## 账套清单 {#accounts}

列出调用方可用的账套，用来给用户选账套、按会计期间取日期范围。

```op
GET meta/accounts
```

- API：`GET /v1/co/meta/accounts`（读权限）。桥：`POST /u8co/v1/meta/accounts`，正常 HMAC 签名，请求体 `{"accounts": ["801", "802"]}`。
- **不带** `acc`、`operator`、`password`。桥不登录 U8、不进工作队列，只读系统库 `UA_Account`、`UA_Period`。
- 只列本服务 `U8CO_ACCOUNTS`、令牌的账套声明、桥的 `allowedAccounts` 都允许且系统库里有记录的账套。

```json 响应
{"ok": true, "accounts": [{"acc": "801", "name": "示例账套", "first_year": 2025, "currency": "人民币", "read_only": false,
   "years": [{"year": 2026, "periods": [{"period": 1, "begin": "2026-01-01", "end": "2026-01-31"}]}]}]}
```

| 字段 | 说明 |
| --- | --- |
| `acc`、`name` | 账套号、账套名称 |
| `first_year` | 账套启用年度 |
| `currency` | 本位币名称 |
| `read_only` | 本服务或桥将该账套设为只读时为 true |
| `years` | 有会计期间的各年度，按年度排序；`periods` 每项 `period`（期间号）、`begin`、`end`（`yyyy-MM-dd`） |

系统库读不到时 503 `unavailable`。

## 字段标签 {#fields}

返回单据、档案或总账凭证的可写字段及其标签。要登录，因为每个账套的单据模板不同。

```op
POST meta/fields
type: sale_order, dispatch, sale_invoice, purchase_order, arrival, purchase_invoice, purchase_in, other_in, other_out, product_in, material_out, sale_out, transfer, production_order, qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject, ar_receipt, ap_payment, ar_bill, ap_bill, ap_refund, ar_refund, purchase_return, sale_return, purchase_requisition, qm_incoming_inspect, qm_product_inspect, bom, shape_change, transfer_request, stock_check, stock_opening, qm_other_inspect, qm_other_check, purchase_settle, position_adjust, ia_adjust, inventory_price_adjust, sale_return_apply, sale_quote, arrival_reject, assembly, disassembly, material_app, scrap_record, scrap_disposal, vendor_price_adjust, limit_issue
archive: customer, vendor, inventory, department, person, warehouse, customer_class, vendor_class, inventory_class, account, unit, unit_group, settle_style, voucher_sign, currency, bank, project, project_category, position, rd_style, purchase_type, sale_type, district_class, trade_class, aa_bank, customer_address, customer_invoice_company, pay_agreement, user_define, customer_inventory, vendor_inventory, exchange_rate, fa_card, operator, role, customer_bank, vendor_bank, customer_contact, vendor_contact, reason, equipment, expense_item, batch_property, shipping_choice, pay_condition, voucher_rd_style, warehouse_inventory, inventory_position
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_order", "op": "create"}
```

```json 响应
{"ok": true, "type": "sale_order", "op": "create", "vt_id": 95, "card": "17", "vt_source": "card_default",
 "head": [{"name": "ccuscode", "label": "客户编码", "type": "string", "required": false, "max_length": 20},
          {"name": "cbustype", "label": "业务类型", "type": "enum", "required": true,
           "enum": [{"code": "普通销售", "name": "普通销售"}]},
          {"name": "cdefine1", "label": "表头自定义项1", "type": "string", "required": false, "max_length": 20}],
 "lines": [{"name": "iquantity", "label": "数量", "type": "decimal", "required": true}],
 "line_control": [],
 "fields_revision": "…"}
```

标签、模板号为示意，实际取自账套。

- `type`、`archive`、`gl`、`user_defines` 只能给一个；`gl: true` 表示总账凭证，`user_defines: true` 表示[自定义项设置](#user-defines)。除能登录外不查功能权限（`values` 例外），不进写闸门。
- `op` 只配合 `type`：`create`（缺省）、`update`、`generate`。`source` 在 `op` 为 `generate` 时必填，是来源单据类型；其他情况不能给。
- 错误（400 `bad_request`，带 `field`）：`type` / `archive` / `gl` / `user_defines` 都没给或给了不止一个；单据类型、档案类型不认识（`hint` 指向 `/v1/co/meta`）；该类型不支持这个操作（`op`）；`generate` 缺来源、来源无效、非 `generate` 带了来源（`source`）。
- 经 API 时这些组合先由请求模型检查，`message` 为「请求参数无效：…」。
- 客户端命令 `meta-fields`；MCP 的 `u8_describe type=…` / `archive=…` / `gl=true` 一并返回。

### 单据的响应 {#fields-voucher}

| 响应键 | 说明 |
| --- | --- |
| `head`、`lines` 每项的 `name` | 桥对该类型、该操作接受的可写字段，与 `meta` 的 `kinds[].writable` 同源（自定义项、自由项区间已展开成 `cdefine1`…`cdefine16` 等） |
| `label`、`type` | 标签和类型。类型为 `bool`、`string`、`int`、`decimal`、`date`，模板标为枚举的字符串字段是 `enum`；其他类型按 `string`。模板里没有但仍列出的字段（不筛的操作、桥在模板外补写的字段、桥自身处理的请求键）两者为 null |
| `enum` | 模板标为枚举、账套枚举定义里有取值的字段都带（`code`、`name`，按顺序）；非字符串的枚举字段 `type` 保留原类型 |
| `required`、`max_length` | `required`：模板设为必输，或桥自身要求（`meta` 的 `required`）；`max_length` 有才给 |
| `line_control` | 修改、生单时表体的控制字段（`op`、`line_id`、`sort_seq`、`source_line_id`、`quantity`），与 `lines` 分开列出，结构相同、标签固定；新增时为空数组 |
| `fields_revision` | 返回的字段列表的 SHA-256，模板变更时随之变化 |
| `vt_source`、`vt_id`、`card` | 用的是哪种模板：`fixed`（桥固定的模板号）、`user_default`（操作员的缺省模板）、`card_default`（系统缺省模板）、`none`（没有模板；此时 `vt_id` 为 null、标签全为 null）。`card` 是 U8 的卡片号 |

本账套不能写入的字段不列出，因此按本账套筛过的名单是 `writable` 的子集：

1. 写入时将字段放入 U8 单据模板、模板里没有就 400 的操作：销售订单新增和修改、销售类（发货单、退货单、销售发票）无来源新增的表头和表体、销售类生单的表头。本账套模板里没有、桥也不在模板外补写的字段不列出。
2. 落库核对字段（桥按列目录校验、在模板外补写）在本账套有该列时才列出：
    - 销售订单：表头 `caddcode`、`cdefine1`–`16`，表体 `cwhcode`、`cbdefineN`；
    - 发货单参照订单生单：表头 `caddcode`、`cdefine1`–`16`、`chdefineN`，表体 `cbdefineN`；
    - 蓝字销售发票参照发货单生单：表体 `cbdefineN`。

    生单表体也按此筛（与模板无关，取不到模板行时同样筛）；参与计算的 `cgatheringplan`、`cunitid`、`inum` 还须在模板里。
3. 桥自身处理、不进模板的请求键（无来源销售发票的 `cvouchtype`，生单表头的 `cwhcode`、`invoiced`）正常列出；生单的 `cvouchtype` 会写入表头，须在模板里。

其余操作列出全部 `writable`；取不到模板行（`vt_source` 为 `none`）时不做第 1 项。个别模板里没有的字段（如销售订单表体 `ccomunitcode`）不列出，仍可按 `writable` 提交。

### 档案与总账凭证的响应 {#fields-archive}

| 对象 | 响应 | 说明 |
| --- | --- | --- |
| 档案 | `{"ok", "archive", "fields": [...], "fields_revision"}` | 见下「档案字段」 |
| 总账凭证 | `{"ok", "gl": true, "head", "lines", "cash_flow", "fields_revision"}` | 字段名同 `meta` 的 `gl`（分录的 `cash_flow` 类型为 `array`）。标签固定：凭证类别、日期、附件数；科目、摘要、借方、贷方、部门、人员、客户、供应商、项目大类、项目、结算方式、票据号、票据日期、币种、汇率、数量、现金流量；现金流量里的流量项目、借、贷。必填同 `gl.required_head` / `required_line` |

档案字段：

- 字段名是 `meta` 的 `archives[].writable` 标签；`label` 依次取 EAI 标签、表列、U8 列字典，取不到为 null。
- `type` 为 null，没有枚举。只读档案 `fields` 为空数组；批次档案除外，见下。
- 批次档案 `batch_property` 返回账套定义了名称的批次属性：`name` 是列名（`cBatchProperty1`–`10`），`label` 取自定义项设置（`UserDef_Base` 类别「批次属性」及 `UserDef_Lang`），`type` 为 null，`required` 为 false。
- `required` 是桥新增时要求的标签：名称（名称由 U8 生成或没有名称的档案除外）；开户银行的账号、所属银行、币种；计量单位组的类型；货位的仓库；计量单位的计量单位组；客户和供应商银行账户的开户行；项目的所属分类 `citemccode`（项目大类写在 `code` 里）；原因码的类型 `Reasontype`；存货货位对照的优先顺序。

单据的标签实时查询，总账凭证的标签固定。

### 自定义项设置 {#user-defines}

`{"user_defines": true}` 返回本账套的自定义项设置。`class` 只列一个类别（U8 的类别名，如 `单据头`、`单据体`、`客户`、`存货`、`批次属性`），省略时列全部；`values: true` 时各项另带自定义项档案里的值，这时要有自定义项档案的查询权限（`AS025Q` 或 `AS025`），没有时 403 `no_permission`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "user_defines": true, "class": "单据头", "values": true}
```

```json 响应
{"ok": true, "user_defines": [{"id": "01", "class": "单据头", "item": "自定义项1", "field": "cDefine1", "title": "示例标题",
   "type": "文本", "length": 20, "fixed_length": false, "decimals": null, "required": false, "check": true,
   "data_source": 0, "rel_archive": "", "rel_field": "", "values": [{"value": "文本A", "alias": ""}]}]}
```

| 字段 | 说明 |
| --- | --- |
| `id`、`class`、`item`、`field` | 自定义项号（`archives` 的 `user_define` 编码第一段）、类别、项名、单据或档案里的字段名 |
| `title` | 账套设置的名称（`UserDef_Lang`），没有时为空串 |
| `type`、`length`、`fixed_length`、`decimals` | U8 设置的类型名、使用长度、是否定长、小数位数 |
| `required`、`check` | 是否必输、是否要求合法性检查 |
| `data_source`、`rel_archive`、`rel_field` | 取值来源设置的 U8 原值 |
| `values` | 只在 `values: true` 时有：自定义项档案的值 `value` 和代码 `alias`。取自其他档案或单据的项按来源设置另查 |

## 显示模板结构 {#view}

不读单据，给出一个单据类型（U8 卡片）的全部显示模板，以及每张模板上看得见的表头字段和表体列，取法、顺序和标签与 `vouchers/view` 相同。调用方可以据此得知 `vouchers/view` 在各张模板下返回的字段，或按模板做界面。

```op
POST meta/view
type: sale_order, dispatch, sale_invoice, purchase_order, arrival, purchase_invoice, purchase_in, other_in, other_out, product_in, material_out, sale_out, transfer, production_order, qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject, ar_receipt, ap_payment, ar_bill, ap_bill, ap_refund, ar_refund, purchase_return, sale_return, purchase_requisition, qm_incoming_inspect, qm_product_inspect, bom, shape_change, transfer_request, stock_check, stock_opening, qm_other_inspect, qm_other_check, purchase_settle, position_adjust, ia_adjust, inventory_price_adjust, sale_return_apply, sale_quote, arrival_reject, assembly, disassembly, material_app, scrap_record, scrap_disposal, vendor_price_adjust, limit_issue
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_check"}
```

```json 响应
{"ok": true, "type": "qm_product_check", "card": "QM04", "default_vt": 354,
 "templates": [{"vt_id": 354, "vt_name": "示例模板",
                "head": [{"name": "ccheckcode", "label": "示例标题", "enum": false},
                         {"name": "ibatchchkresult", "label": "示例标题", "enum": true}],
                "columns": [{"name": "cchkguidename", "label": "示例标题", "enum": false}],
                "skipped": 5},
               {"vt_id": 30103, "vt_name": "示例模板", "head": [], "columns": [], "skipped": 0}]}
```

标签、模板号为示意，实际取自账套。

- 请求在公共字段之外只有 `type`（同 `vouchers/view`），不带 `id`。登录即可，与 `meta/fields` 一样不要求该类型的读取权限（不含单据数据）。客户端命令 `meta-view --type <类型>`；MCP 路由目录登记为只读。
- 没有登记卡片的类型在登录前 400 `bad_request`「该单据类型没有显示模板」（`field` 为 `type`，同 `vouchers/view`）；卡片没有表头显示视图或一张显示模板都没有时同样 400。

| 项 | 说明 |
| --- | --- |
| 模板 | 卡片的显示模板（不含打印模板）。卡片缺省显示模板总在第一张（`default_vt`），其余按模板号升序。`vt_name` 是模板名（简体中文），没有时为 null |
| 字段 | 模板上可见、且卡片显示视图里有这一列的项。表头按版面行列排序，表体按网格列序，`name` 一律小写。卡片显示视图里没有的项和口令类列名跳过，个数在该模板的 `skipped`。标签取自模板；自定义项的默认标题替换为账套自定义项设置的名称（已修改的模板标题优先） |
| `enum` | 为 `true` 时 `vouchers/view` 会给该字段枚举名（表头项的 `display`，表体行直接给名） |
| 字段权限 | 全部模板的字段并在一起，按 `vouchers/load` 的同一遮蔽范围判断一次，被拒绝的字段从每张模板中移除，名字列在 `masked_fields`，见 [U8 权限](../../guide/permissions.md#field-permission) |
| 缓存 | 卡片元数据、模板清单、模板项和枚举取值按账套和年度缓存 10 分钟（与 `vouchers/view` 共用），修改显示模板最迟 10 分钟后生效 |

<details markdown="1"><summary>U8 实现</summary>

- `meta` 的 `archives` 里，`rs_file` 是 U8 安装目录下 EAI 字段定义文件（RsXml）的文件名；没有 RsXml 的只读档案 `tags` 为 null。
- `meta` 只读进程内的表和 U8 安装目录下的 RsXml，不调用 COM；RsXml 按文件缓存，U8 安装变更后要重启桥。
- `u8co-bridge.exe --dump-meta` 将 `meta` 中与账套无关的静态部分输出为确定的 JSON（供文档生成器使用）。不登录 U8、不读运行目录，档案字段表读 `--u8-home` 指向的 U8 安装目录的 RsXml。
- `meta/fields` 的**模板（VT）**：取桥写这类单据时用的模板，按顺序取第一张在本账套有模板行的：
  1. `fixed`：桥固定的模板号，只有质量单据。
  2. `user_default`：经 U8 组件取缺省显示模板的类型（销售类、采购订单、请购单），先看操作员自选的模板 `Voucher_UserDefaultTemplate`，按操作员姓名、再按编码找。
  3. `card_default`：该卡片号的缺省模板 `vouchers.DEF_ID`；卡片没有缺省模板时用 U8 出厂模板号，也报 `fixed`。
- 桥新增、生单采购和库存单据写入的模板号同此取法，普通采购发票固定 `8165`。
- `meta/fields` 的档案标签：普通档案的 `label` 取自 `AA_ColumnDic_base.cCaption`，枚举取自 `AA_Enum`。批次档案的 `label` 优先取 `UserDef_Lang` 的简体中文名称，缺失时取 `UserDef_Base.cItem`。
- `meta/fields` 的标签来自模板行（`voucheritems` + `voucheritems_lang`，简体中文，按字段名和表头 / 表体匹配，不分大小写）。
- `meta/view` 的模板：
  - `vouchertemplates_base` 里 `VT_CardNumber` 为本卡片、`VT_TemplateMode=0` 的模板（`0` 显示模板，`1` 打印模板；打印模板在 `voucheritems` 里没有可见项）。
  - 不按 `vouchers.DEF_ID_PRN` 排除：不少卡片的缺省显示模板同时即缺省打印模板。
  - 卡片缺省显示模板 `vouchers.DEF_ID` 总在第一张（即使它的模式不是 0，`vouchers/view` 也以其作为保底）。
  - `vt_name` 取 `vouchertemplates_lang`（简体中文）。
- `meta/view` 的字段：`ShowIt=1` 的项，表头 `CardSection='T'`、表体 `'B'`；标签取 `voucheritems_lang`（简体中文）、`voucheritems.carditemname`。
- `enum`：模板标为枚举且 `AA_Enum`（zh-CN）有取值。`meta/view` 只查数据库，不调用 U8 组件。


</details>

## 账套设置指纹 {#settings-fingerprint}

返回账套 U8 销售/应收应付设置与参照视图的各分块规范 SHA-256 指纹；`detail=1` 分页拉取单块全列明细，用于比对变更和同步设置。

```op
GET meta/settings_fingerprint
```

- API：`GET /v1/co/meta/settings_fingerprint?acc=801`（摘要按普通读权限，只读账套允许调用）。
- 桥：`GET /u8co/v1/meta/settings_fingerprint?acc=801`，HMAC 签名覆盖含查询串的完整 `RawUrl`；不需要操作员口令，不登录 U8、不占许可点数。
- 客户端命令：`settings-fingerprint --acc 801 [--detail --part aa-agreement --offset 0 --limit 500]`。
- 摘要模式（缺省）：返回 12 个固定分块的规范有序行转储 SHA-256 哈希和条目数。分块为：
    - `sales-ref-views`、`sales-extradefine-cols`、`sales-voucher-templates`、`sales-voucher-template-texts`、`sales-voucher-defaults`
    - `sa-voucher-field-config`、`sa-refer-fill-config`、`sa-voucher-cell-check`、`sa-field-exch`
    - `acc-options`、`aa-agreement`、`bank`
- 某分块读取失败时该项只有 `part`、`label` 和简短中文 `error`（没有 `hash`），其余分块正常返回；响应里不含服务器的错误原文。
- 明细模式：`detail=1&part=<分块标识>[&offset=0&limit=500]`（`limit` 上限 1000）是运维读取：API 只放行信任项写了 `stats: true`（且令牌有读或写权限）的调用方，否则 403 `forbidden`。返回该分块的全部列和行：

| 字段 | 含义 |
| --- | --- |
| `columns` | 底层表的全部可读列（不含计算列和时间戳列），与 `rows` 同序；结构分块为结构列名 |
| `rows` | 当前页行数组，值为文本或 `null`；时间为 ISO 8601（`yyyy-MM-ddTHH:mm:ss`），浮点为往返格式 |
| `key` | 主键列（没有主键时为分块声明的自然键） |
| `scope` | 复制范围 `[{column, values}]`：先删这些列同时取这些值的行再插入；`column` 与 `columns` 同一写法；无限定为空数组 |
| `replace` | 复制方式：`scope`、`key`（按键替换）、`table`（整表替换）；不可复制为空串 |
| `copyable` | 行能否整行复制；结构分块（视图列、自定义项列）、开户银行（只含编码与停用标志）为 `false` |
| `table`、`db`、`identity` | 底层表名（结构分块为空串）、所在库（`data` 为账套库）、标识列名（没有为空串，复制时需要 `IDENTITY_INSERT`） |
| `hash`、`items`、`total`、`offset`、`limit`、`has_more` | 该分块全量行的 SHA-256、总行数、分页信息 |

- 哈希覆盖的列：表分块为底层表的全部可读列（模板排版、公式等任一列变化均会被发现）；`bank` 只含 `cBCode`、`bBFlag`（`SaleBank` 取第一个未停用银行只看这两列，账号等列不读、不外传）；结构分块为列名、类型、长度、精度、小数位和可空。
- 读取使用桥自身的数据库登录（不是某个操作员），只涉及设置类配置表（单据模板、参照与回填配置、字段对照、系统选项、收付款协议、银行编码），不含业务单据。
- 连接解析：优先用 `sql.json` 配置的桥专用登录，其次本账套最近一次登录、任一已登录账套的连接；每次经 `UFSystem..UA_AccountDatabase` 取当前年度库（结果缓存 5 分钟），桥重启后只要配置了 `sql.json` 即可读取。读不到连接返回 503 `unavailable`，响应只有固定中文说明，错误号只进审计。

```json 响应
{"ok": true, "acc": "801",
 "parts": [{"part": "aa-agreement", "label": "收付款协议", "hash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "items": 6},
           {"part": "bank", "label": "本单位开户银行", "error": "没有读取权限"}]}
```

## 单据画像 {#parity-profile}

统计窗口内手工单据的参照视图与目标表各列关系计数（`SAME` / `DIFF` / `TARGET_NULL` / `SOURCE_NULL` / `BOTH_NULL`，`null`、`0`、`''` 视为相同），按下表分类，生成单据画像 JSON。

| 分类 | 条件（非双空样本） | 含义 | 桥是否复制该列 |
| --- | --- | --- | --- |
| `copy` | 样本 ≥ 30 且 `SAME ≥ 99%` | 手工照搬 | 复制 |
| `own` | 样本 ≥ 30 且 `SAME ≤ 1%` | 手工几乎不照搬 | 不复制 |
| `mixed` | 样本 ≥ 30 的其余列 | 照搬与不照搬均有 | 复制（不告警） |
| `unknown` | 样本 < 30 | 样本不足 | 复制 |

启用后参照生单（发货单 ← 订单、蓝字销售发票 ← 发货单）仅跳过 `own` 列。以下受保护的列永不跳过：

- 一致性规则 P01–P07 读写的列。
- 立账字段、本单位开户银行、销售出库关联及含税标志处理读写的列。
- 表头的键与标识列。
- 按数量折算金额及表体校验依赖的数量、金额列。
- 自定义项族（`cdefine*`、`cbdefine*`、`chdefine*`）。

`skipped` 列出画像生效后桥不再复制的列（已排除受保护的列），供确认画像的人核对。

```op
POST meta/parity_profile
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "route": "invoice_from_dispatch", "date_from": "2026-01-01", "date_to": "2026-06-30", "exclude_ids": [1000123]}
```

```json 响应
{"ok": true, "route": "invoice_from_dispatch",
 "window": {"date_from": "2026-01-01", "date_to": "2026-06-30"},
 "n_docs": 120,
 "columns": {"head.bcredit": {"class": "own", "counts": {"SAME": 0, "DIFF": 0, "TARGET_NULL": 60, "SOURCE_NULL": 60, "BOTH_NULL": 0}},
             "head.ccuscode": {"class": "copy", "counts": {"SAME": 120, "DIFF": 0, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0}}},
 "skipped": ["head.csysbarcode"]}
```

- `route` 支持 `dispatch_from_order`（发货单 ← 销售订单）与 `invoice_from_dispatch`（销售发票 ← 发货单）；权限随目标单据类型读取权限（`voucher:dispatch` / `voucher:sale_invoice`），只读账套允许调用。
- `exclude_ids` 可选，排除外部系统已生单的目标单据主键（最多 5000 个）。
- 客户端离线与构建命令：`parity-profile build --acc 801 --operator op001 --route invoice_from_dispatch --from 2026-01-01 --to 2026-06-30 [--exclude-file ids.txt] > invoice_from_dispatch.json`、`parity-profile diff old.json new.json`（纯离线对比，输出分类变更和「生效后停止照搬的列」及其与旧画像的差别）。
- 桥运行时按 `config.json` 的 `parityProfile` 加载 `<route>.json`（见[配置](../../configuration.md)）。

写入提交之后与 `vouchers/parity` 核对画像，输出以下告警（分别位于写响应 `parity_warnings` 和 `vouchers/parity` 的 `items[].warnings`）。画像告警不阻断写入，不影响一致性规则（P0x）结果；预演不执行画像检查。

| 告警 | 含义 |
| --- | --- |
| `profile_copy` | `copy` 列与来源不同 |
| `profile_own` | 非保护的 `own` 列与来源相同 |
| `profile_new_column` | 视图中存在画像未包含的新列 |
| `profile_error` | 画像检查本身出错（此时仅输出本项） |

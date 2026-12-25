---
title: 档案通用操作
summary: 基础档案的读取、列表、批量读取、新增、修改、删除和名称解析，所有档案共用的规则。
types:
archives:
---

基础档案（客户、存货、部门等）共用一组路由 `archives/get`、`list`、`get_many`、`create`、`update`、`delete`、`resolve`，用请求体的 `archive` 区分档案。接口登录 U8 的 `AS` 子系统（币种、凭证类别、汇率的新增按 `GL` 登录，见[财务档案](finance.md)）。`archive` 不在下表时返回 400「未知档案类型 x」。

各档案的编码写法、可写字段和特有规则见各档案页：[客户与供应商](partners.md)、[存货与计量单位](inventory.md)、[部门、人员与操作员](org.md)、[仓库、货位与收发类别](warehouse.md)、[财务档案](finance.md)、[其他档案](other.md)、[对照表、发运方式与付款条件](contrast.md)、[固定资产与设备](assets.md)。本页只写所有档案共用的规则；通用请求参数见 [请求约定](../../guide/conventions.md#common-params)。

## 档案总表 {#kinds}

| `archive` | 名称 | 编码（`code`） | 操作 | 页面 |
| --- | --- | --- | --- | --- |
| `customer`、`vendor` | 客户、供应商 | 最长 30 | 读 增 改 删 | [客户与供应商](partners.md#customer-vendor) |
| `customer_class`、`vendor_class` | 客户分类、供应商分类 | 最长 30 | 读 增 改 删 | [客户与供应商](partners.md#class) |
| `district_class` | 地区分类 | 最长 12 | 读 增 改 删 | [客户与供应商](partners.md#district-class) |
| `trade_class` | 行业分类 | 最长 12 | 读 | [客户与供应商](partners.md#trade-class) |
| `customer_bank`、`vendor_bank` | 客户、供应商银行账户 | `<客户或供应商编码>:<银行账号>`（20、50） | 读 增 改 删 | [客户与供应商](partners.md#bank-account) |
| `customer_contact`、`vendor_contact` | 客户、供应商联系人 | `<客户或供应商编码>:<联系人编码>`（20、30） | 读 增 改 删 | [客户与供应商](partners.md#contact) |
| `customer_address` | 客户收货地址 | `<客户编码>:<地址编码>`（20、30） | 读（写用专用路由） | [客户与供应商](partners.md#customer-address) |
| `customer_invoice_company` | 客户开票单位 | `<客户编码>:<开票单位编码>`（20、20） | 读（写用专用路由） | [客户与供应商](partners.md#invoice-company) |
| `inventory`、`inventory_class` | 存货、存货分类 | 存货最长 60，分类最长 30 | 读 增 改 删 | [存货与计量单位](inventory.md) |
| `unit`、`unit_group` | 计量单位、计量单位组 | 最长 35 | 读 增 改 删 | [存货与计量单位](inventory.md) |
| `customer_inventory` | 客户存货对照 | `<客户编码>:<存货编码>`（20、60） | 读 增 改 删 | [存货与计量单位](inventory.md#customer-inventory) |
| `vendor_inventory` | 供应商存货对照 | `<供应商编码>:<存货编码>:<供应类型>`（20、60、1） | 读 增 改 删 | [存货与计量单位](inventory.md#vendor-inventory) |
| `batch_property` | 批次档案 | `<存货编码>:<批号>[:<自由项>…]`（60、120、20；含转义最长 771） | 读 改 | [存货与计量单位](inventory.md#batch-property) |
| `department`、`person` | 部门、人员 | 最长 30 | 读 增 改 删 | [部门、人员与操作员](org.md) |
| `operator`、`role` | U8 操作员、角色 | 最长 20 | 读 | [部门、人员与操作员](org.md#operator-role) |
| `warehouse` | 仓库 | 最长 30 | 读 增 改 删 | [仓库、货位与收发类别](warehouse.md) |
| `position` | 货位 | 最长 20 | 读 增 改 删 | [仓库、货位与收发类别](warehouse.md#position) |
| `rd_style` | 收发类别 | 最长 5 | 读 增 改 删 | [仓库、货位与收发类别](warehouse.md#rd-style) |
| `account` | 会计科目 | 最长 40 | 读 | [财务档案](finance.md#account) |
| `currency` | 币种 | 币种名称，最长 8 | 读 增 改 删 | [财务档案](finance.md#currency) |
| `exchange_rate` | 汇率 | `<币种>:<年度>:<期间>[:<日>]` | 读 增 改 删 | [财务档案](finance.md#exchange-rate) |
| `settle_style` | 结算方式 | 最长 3 | 读 增 改 删 | [财务档案](finance.md#settle-style) |
| `voucher_sign` | 凭证类别 | 类别字，最长 2 | 读 增 改 删 | [财务档案](finance.md#voucher-sign) |
| `bank` | 本单位开户银行 | 最长 3 | 读 增 改 删 | [财务档案](finance.md#bank) |
| `aa_bank` | 银行档案（所属银行） | 最长 5 | 读 增 改 删 | [财务档案](finance.md#aa-bank) |
| `expense_item` | 费用项目 | 最长 50 | 读 增 改 删 | [财务档案](finance.md#expense-item) |
| `pay_agreement` | 收付款协议 | 最长 10 | 读 增 改 删 | [财务档案](finance.md#pay-agreement) |
| `project` | 项目 | `<项目大类>:<项目编码>` | 读 增 改 删 | [其他档案](other.md#project) |
| `project_category` | 项目分类 | `<项目大类>:<分类编码>` | 读 增 改 删 | [其他档案](other.md#project-category) |
| `reason` | 原因码 | 最长 10 | 读 增 改 删 | [其他档案](other.md#reason) |
| `user_define` | 自定义项档案 | `<自定义项号>:<档案值>`（10、400） | 读 增 改 删 | [其他档案](other.md#user-define) |
| `purchase_type`、`sale_type` | 采购类型、销售类型 | 最长 2 | 读 增 改 删 | [其他档案](other.md#purchase-sale-type) |
| `shipping_choice`、`pay_condition` | 发运方式、付款条件 | 最长 2、3 | 读 增 改 删 | [对照表、发运方式与付款条件](contrast.md) |
| `voucher_rd_style` | 单据类型与收发类别对照 | 单据业务类型，最长 4 | 读 增 删 | [对照表、发运方式与付款条件](contrast.md) |
| `warehouse_inventory` | 仓库存货对照 | `<仓库编码>:<存货编码>`（10、60） | 读 | [对照表、发运方式与付款条件](contrast.md) |
| `inventory_position` | 存货货位对照 | `<存货编码>:<货位编码>`（60、20） | 读 增 删 | [对照表、发运方式与付款条件](contrast.md) |
| `fa_card` | 固定资产卡片 | 卡片编号，最长 20 | 读 增 改（部分） 删（撤销本期新增） | [固定资产与设备](assets.md#fa-card) |
| `equipment` | 设备台账 | 设备编码，最长 30 | 读 增 | [固定资产与设备](assets.md#equipment) |

`code` 不含控制字符，前后没有空格（中间可以有空格）。两段编码按第一个冒号拆开：第一段不含冒号，第二段可以含冒号，两段都按表中长度限制。`vendor_inventory` 是三段：最后一个冒号之后是一位供应类型（`1`、`2`、`3`），之前的部分按两段的规则拆成供应商编码和存货编码。`code_prefix` 最长与该档案的编码相同，`name_like` 1 到 60 个字符，都不含控制字符。

## 读取 {#get}

按编码读取一条档案。

```op
POST archives/get
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901"}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901", "fields": {"name": "示例部门", "rank": "1", "endflag": "1"}}
```

- `fields` 的键：客户、供应商、存货、部门、人员、仓库、三类分类和原因码是 EAI 标签（小写）；其余档案是表列名，返回全部非空列，去掉口令类列（列名含 `password`、`pwd`）和原始 rowversion。有 rowversion 的表在响应顶层另带十进制 `ufts`，EAI 档案不带。特例见各档案页。
- EAI 档案返回对照表里有对应列的全部标签的当前值，包括银行账号、联系方式，按需给调用方授只读权限（[U8 权限](../../guide/permissions.md)）。
- 档案不存在 404 `not_found`；没有读取权限 403 `no_permission`，权限见 [读取权限](#read-permissions)。
- 请求体的 `code` 不合法 400，`field` 为 `code`。

## 列表 {#list}

按编码排序分页列出一类档案，可按编码前缀、名称、增量过滤。

```op
POST archives/list
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer", "code_prefix": "C9", "limit": 2}
```

```json 响应
{"ok": true, "archive": "customer",
 "items": [{"code": "C900001", "name": "示例客户有限公司", "class_code": "01", "ufts": "1234567"},
           {"code": "C900002", "name": "示例客户乙", "class_code": "01", "ufts": "1234568"}],
 "next": "C900002", "watermark": "1234568"}
```

- 翻页：`limit` 1 到 500（缺省 100）；响应的 `next` 原样放进下一次请求的 `after`，最后一页的响应没有 `next` 键（API 丢弃 null；直连桥是 `null`，见[翻页](../../guide/conventions.md#paging)）。
- 增量：`changed_since` 取上一轮第一页响应的 `watermark`，只返回 `ufts` 更大的档案。
- 没有 rowversion 的档案（`voucher_sign`、`project`、`project_category`、`customer_address`、`customer_invoice_company`、`customer_bank`、`vendor_bank`、`fa_card`、`operator`、`role`）：列表不带 `ufts`、`watermark`，带 `changed_since` 400，需要增量时整轮重读。
- `keys_only: true`（任何档案都可用）时每项只有 `code`、`ufts`，整轮的编码集合可用来发现被删的档案。
- 两段编码的档案（`customer_address`、`customer_invoice_company`、`customer_bank`、`vendor_bank`、`customer_contact`、`vendor_contact`、`user_define`、`customer_inventory`、`warehouse_inventory`、`inventory_position`）、三段编码的 `vendor_inventory`：`code_prefix` 按整串匹配，例如 `C900001:` 只列这个客户的收货地址；`class_code` 是第一段；按（第一段，第二段）排序，`vendor_inventory` 按（供应商编码，存货编码，供应类型）排序；`next` / `after` 是整串编码。
- `project`、`project_category`：`code_prefix`、`next` / `after` 和排序都按整串编码；`class_code` 分别是所属分类、上级分类。
- 只给特定档案的参数：`project_class`（`project`、`project_category`）、`currency`、`fiscal_year`（`exchange_rate`）、`type_code`、`dept_code`、`include_disposed`（`fa_card`），其余档案传这些参数返回 400 `bad_request`。

列表项的键：

| 键 | 适用 | 说明 |
| --- | --- | --- |
| `code`、`name`、`class_code`、`ufts` | 全部 | 编码、名称、分类（或所属上级）、rowversion。没有分类的档案省略 `class_code`，各档案的 `class_code` 含义见各档案页 |
| `end_date`、`disabled` | `customer`、`vendor`、`warehouse`、`department`、`person`、`inventory` | `end_date` 是停用日期 `yyyy-mm-dd`，未填时省略；`disabled` 在填了停用日期时为 `true`（不与当天比较），否则为 `false` |
| `bin_managed` | `warehouse` | 启用货位管理 |
| `leaf` | `position`、`account` | 末级货位、末级科目 |
| `batch_managed`、`shelf_life_managed` | `inventory` | 批次管理、保质期管理 |
| `default`、`account_name`、`bank_code` | `customer_bank`、`vendor_bank` | 默认账户、账户名称、所属银行编码；数据库值为 NULL 时 `account_name`、`bank_code` 省略，空字符串原样返回；`name` 是开户银行 |
| `project_class`、`closed` | `project`（`project_class` 另见 `project_category`） | 项目大类、项目已关闭 |

整行的标志（上表中除 `code`、`ufts` 外的键）`keys_only` 时不给；列值为空按 `false`。

已知限制：两段编码里某一段带前导或尾随空格的记录：

- 仍出现在 `list` 里（编码原样带空格），但 `get` 返回 400。
- 它是一页的最后一行时，下一页请求返回 400；用 `code_prefix` 或 `name_like` 缩小范围跳过。

## 批量读取 {#get-many}

一次读同一类档案的 1 到 20 条，整个请求只登录一次。

```op
POST archives/get_many
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer", "codes": ["C900001", "C900009"]}
```

```json 响应
{"ok": true, "archive": "customer",
 "items": [{"ok": true, "archive": "customer", "code": "C900001", "fields": {"name": "示例客户有限公司"}},
           {"code": "C900009", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- `codes` 1 到 20 个，不能重复（不分大小写），写法同 [读取](#get) 的 `code`。响应按请求顺序，成功项与 `archives/get` 的响应体相同。
- 单项的 4xx（`not_found`、`no_permission` 等）只记在该项的 `error` 里，整个响应仍是 200。请求体不合法（400，`field` 如 `codes.2`）、登录失败、许可满、繁忙等请求级错误照常返回。
- 任何一项遇到 5xx（服务不可用、结果未知、内部错误），整个请求按该错误失败；改用单条读取定位。
- `fields`、`compact` 只裁剪每一项的顶层键（`items[].fields` 不裁剪），每一项总会保留 `code`、`ok`、`error`，见 [字段裁剪](../../guide/conventions.md#fields-compact)。

## 新增 {#create}

新增一条档案。多数档案经 U8 EAI 新增，项目、收付款协议等走受控 SQL，见各档案页。

```op
POST archives/create
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901",
 "fields": {"name": "示例部门"}}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901"}
```

- `fields` 的键是 EAI 标签（不分大小写，发送时换成 U8 对照表的写法），值是字符串、数字或布尔，`null` 表示不发送。各档案可写的标签见各档案页。
- 未知标签 400「未知字段 x」；编码、建档人、变更人、日期、统计类标签（例如客户的应收余额、最后交易日）400「不能设置字段 x」。
- 必填字段见各档案页（存货必须带 `template`；付款条件的名称由 U8 生成，不能填 `name`）。编码已存在 409「档案编码已存在」。
- 写入由 U8 自行提交。U8 拒绝时 409 `u8_rejected`，`message` 是 U8 原文；原文含「不可为空」时后面加「（U8 档案设置为必输）」，要在 `fields` 里给出该字段。
- U8 返回成功但回读不一致，或应答无法解析时返回 504 `outcome_unknown`：先调用 `archives/get` 核对，再决定是否重试。
- EAI 对照文件读不到或格式不对返回 503 `u8_unavailable`。
- 写入可带幂等键和 `dry_run`，见 [幂等键](../../guide/writes.md#idempotency)、[预演](../../guide/writes.md#dry-run)：经 EAI 的写入预演停在调用 U8 之前（`validate`），受控 SQL 的写入在事务内跑完检查后回滚（`rollback`）。

## 修改 {#update}

修改一条档案，只改 `fields` 里列出的标签。

```op
POST archives/update
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901",
 "fields": {"name": "示例部门乙"}}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901"}
```

- 至少改一个字段，不能改编码。桥发整条记录（当前值打底，再用 `fields` 覆盖），因为 U8 修改时按档案设置检查全部必输项。
- 字段规则、错误同 [新增](#create)。档案不存在 404 `not_found`。
- 只开放部分字段的档案（`fa_card`、`user_define`、`customer_inventory`、`vendor_inventory`、`project` 等）和不能修改的档案（`equipment`）见各档案页。
- 客户的 EAI 修改会清空开户银行与银行账号、改写最后收款日期，只改个别列用 [客户字段](partners.md#customer-fields)。
- `fa_card` 另收 `expect`，见 [固定资产与设备](assets.md#fa-card-update)。

## 删除 {#delete}

删除一条档案。

```op
POST archives/delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901"}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901", "deleted": true}
```

- 已被单据使用的档案由 U8 拒绝，409 `u8_rejected`。桥自己查引用的档案，被引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」，见各档案页。
- 档案不存在 404 `not_found`；撤销固定资产卡片（`fa_card`）不是资产减少，见 [固定资产与设备](assets.md#fa-card-delete)。
- 504 `outcome_unknown`：结果不明，先 `get` 核对再决定是否重试。

## 名称解析 {#resolve}

把名称、简称、助记码或编码解析成写单据要用的编码，一次最多 20 项。

```op
POST archives/resolve
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "items": [{"archive": "customer", "q": "示例客户"}, {"archive": "inventory", "q": "示例存货X1"}],
 "limit": 5, "include_disabled": false}
```

```json 响应
{"ok": true, "results": [
  {"archive": "customer", "q": "示例客户", "status": "exact",
   "match": {"code": "C900001", "name": "示例客户有限公司", "match": "abbr"},
   "candidates": [{"code": "C900001", "name": "示例客户有限公司", "match": "abbr", "abbr": "示例客户"}],
   "more": false},
  {"archive": "inventory", "q": "示例存货X1", "status": "partial",
   "match": {"code": "I0001", "name": "示例存货", "match": "contains"},
   "candidates": [{"code": "I0001", "name": "示例存货", "match": "contains", "spec": "X1", "unit": "01"}],
   "more": false}]}
```

匹配分五档，按顺序找，第一档有命中就停，同档内按编码排序：

| 档 | `match` | 规则 |
| --- | --- | --- |
| 1 | `code` | 编码完全相等（项目写 `<大类>:<编码>` 或只写编码） |
| 2 | `name` | 名称完全相等 |
| 3 | `abbr` | 简称完全相等：客户 `cCusAbbName`、供应商 `cVenAbbName` |
| 4 | `mnemonic`、`add_code` | 助记码完全相等（不分大小写）：客户 `cCusMnemCode`、供应商 `cVenMnemCode`、存货 `cInvMnemCode`；存货代码 `cInvAddCode`（`add_code`）同一档 |
| 5 | `contains` | 名称包含 `q`；客户、供应商的简称包含 `q`；存货的「名称 + 规格」包含 `q`（直接相连或中间隔一个空格都算，所以「示例存货X1」能找到名称「示例存货」、规格「X1」的存货） |

响应的 `results[]`：

| 字段 | 说明 |
| --- | --- |
| `status` | `exact`：第 1 到 4 档恰好一个命中，可以直接用；`ambiguous`：命中的那一档不止一个，需要挑选；`partial`：只有第 5 档命中且恰好一个，建议确认后再用；`none`：没有命中 |
| `match` | 只在 `exact`、`partial` 时有：选中的 `code`、`name` 和命中的档 |
| `candidates` | 命中那一档的前 `limit` 个，`none` 时为空数组。每个候选有 `code`、`name`、`match`，有值时另带 `abbr`、`spec`（存货规格 `cInvStd`）、`unit`（存货主计量单位 `cComUnitCode`）、`class_code`（分类）、`disabled` |
| `more` | 命中那一档超过 `limit` 个 |

- `items[].archive` 只收支持 `list` 的单段编码档案和 `project`。
- 多段编码的档案（`customer_address`、`customer_invoice_company`、`customer_inventory`、`vendor_inventory`、`customer_bank`、`vendor_bank`、`customer_contact`、`vendor_contact`、`user_define`、`warehouse_inventory`、`inventory_position`）返回 400。`exchange_rate`、`fa_card`、`equipment`、`project_category`、`batch_property`、`voucher_rd_style` 也不支持解析，返回 400，请用 `archives/list` 查询。
- 费用项目（`expense_item`）只按编码、名称匹配。
- `q` 去掉前后空白后 1 到 100 个字符；`include_disabled` 为 `true` 时停用的记录参加匹配，候选标 `disabled: true`。
- 权限同该档案的 `list`：功能权限按每一项的档案类型查，记录级数据权限照样过滤，越权的记录不会出现在候选里；任何一项的档案没有功能权限，整个请求 403 `no_permission`。
- 停用的判断（没有这类列的档案不排除）：
  - 客户、供应商 `dEndDate`，存货 `dEDate`，部门 `dDepEndDate`，仓库 `dWhEndDate`，收付款协议 `dEDate` 不晚于登录日期。
  - 会计科目、项目 `bclose = 1`；操作员已停用。
- 会计科目只取末级（`bend = 1`），按登录日期的年份（会计年度）查，同 `archives/list`。
- 写单据时某个字段该查哪个档案，看 `meta` 的 `field_refs` 和 `gl_field_refs`（[请求约定](../../guide/conventions.md)）。

## 读取权限 {#read-permissions}

读取要 U8 功能权限，另按记录级数据权限过滤（`list` 去掉越权的记录，`get` 403）。表中没有的档案（客户、供应商、存货、部门、人员、仓库、分类等）按 U8 档案查询权限。

| 档案 | 功能权限（读取） | 记录级数据权限 |
| --- | --- | --- |
| `position` | `AS030Q` 或 `AS030` | 无 |
| `bank` | `AS013Q` 或 `AS013` | 无 |
| `rd_style` | `AS016Q` 或 `AS016` | 收发类别 |
| `trade_class` | `AS050Q` 或 `AS050` | 无 |
| `district_class` | `AS001` | 无 |
| `user_define` | `AS025Q` 或 `AS025` | 无 |
| `reason` | 登录即可 | 无 |
| `equipment` | `EQ0020201` | 无 |
| `expense_item` | `AS024Q` 或 `AS024` | 无 |
| `customer_inventory` | `AS1204Q` 或 `AS1204E` | 客户和存货（`get` 分别判断两段） |
| `vendor_inventory` | `AS120102` 或 `AS120101` | 供应商和存货（`get` 分别判断两段） |
| `customer_invoice_company` | `AS011Q` 或 `AS011` | 客户（开票单位也按客户判断，两段都要有权限） |
| `batch_property` | `AS703Q` | 存货 |
| `shipping_choice`、`pay_condition`、`voucher_rd_style` | `AS006Q` / `AS006`、`AS003Q` / `AS003`、`AS1205Q` / `AS1205E` | 无 |
| `warehouse_inventory` | `AS120202` 或 `AS120201` | 仓库和存货（`get` 分别判断两段） |
| `inventory_position` | `AS120302` 或 `AS120301` | 存货 |
| `customer_bank` | `AS011Q` 或 `AS011` | 客户（编码第一段） |
| `vendor_bank` | `AS005Q` 或 `AS005` | 供应商（编码第一段） |
| `customer_contact` | `CS020202`、`AS011Q` 或 `AS011` | 客户（编码第一段） |
| `vendor_contact` | `AS020302`、`AS005Q` 或 `AS005` | 供应商（编码第一段） |
| `pay_agreement` | `AS60201` 或 `AS60202` | 无 |
| `purchase_type` | `AS007Q` 或 `AS007` | 采购类型 |
| `sale_type` | `AS012` | 销售类型 |
| `customer_address` | `AS011Q` 或 `AS011` | 客户 |
| `currency`、`exchange_rate` | `AS028M` | 无 |
| `fa_card` | `FA1501` 或 `FA1505` | 使用部门，见 [固定资产与设备](assets.md#fa-card) |
| `operator`、`role`、`aa_bank` | 只有请求年度的账套主管（单独判定，不看 `admin` 授权行），否则 403 `no_permission` | 无 |

客户、供应商银行账户和开户银行（`bank`）的写入要填所属银行编码（`bank_code`，取自银行档案）；非账套主管读不到银行档案，需向账套主管要编码。

## 写入策略、权限与只读账套 {#write-policy}

档案写入受写入策略、U8 功能权限和只读账套规则约束，通用规则见 [写入](../../guide/writes.md)、[U8 权限](../../guide/permissions.md)。

- 写入策略分类 `archives`：放行 `archives/create`、`update`、`delete` 不连带放行下表的专用路由，专用路由要单独放行（`allow` 里加 `{"type":"archives","ops":["customer_fields"]}` 这样的项）。固定资产卡片的新增、修改、撤销归 `fa_card` 类，变动单归 `(fa_card, fa_change)`，都不归 `archives`。
- 只读账套上的档案写入一律 403 `account_read_only`，例外按下表和 [只读账套](../../guide/writes.md#read-only)。

| 专用路由 | 规则键 | 只读例外 | 页面 |
| --- | --- | --- | --- |
| `archives/customer_person` | `write:archive:customer:customer_person` | 可开放 | [客户与供应商](partners.md#customer-person) |
| `archives/customer_fields` | `write:archive:customer:customer_fields` | 可开放 | [客户与供应商](partners.md#customer-fields) |
| `archives/customer_address` | `write:archive:customer:customer_address` | 可开放 | [客户与供应商](partners.md#customer-address-edit) |
| `archives/customer_address_add` | `write:archive:customer:customer_address_add` | 可开放 | [客户与供应商](partners.md#customer-address-add) |
| `archives/customer_address_delete` | `write:archive:customer:customer_address_delete` | 可开放 | [客户与供应商](partners.md#customer-address-delete) |
| `archives/customer_invoice_company_add`、`customer_invoice_company_delete`、`customer_invoice_company` | `write:archive:customer:<路由名>` | 可开放 | [客户与供应商](partners.md#invoice-company) |
| `archives/person_salesperson` | `write:archive:person:person_salesperson` | 可开放（`open`） | [部门、人员与操作员](org.md#person-salesperson) |
| `archives/person_operator` | `write:archive:person:person_operator` | 不能开放（受控 SQL） | [部门、人员与操作员](org.md#person-operator) |

档案写入的操作编号是 `archives/create:<档案>`、`archives/update:<档案>`、`archives/delete:<档案>`，专用路由是 `archives/<路由名>`，人员对应操作员另带 `#link` / `#unlink`。在只读例外的 `open` 里逐个写明后开放，仍受写入策略和 U8 权限约束：

```json
[{"accounts": ["801"], "operators": ["op009"], "open": ["archives/create:district_class", "archives/delete:district_class", "archives/customer_fields"]}]
```

- 各档案、各操作互不连带；由受控 SQL 写入的、没有真实用例的不能开放，见[配置参考](../../configuration.md)「只读例外」。
- `archives/update:customer` 经 EAI 修改客户时会清空银行账号等列，改客户字段优先开放 `archives/customer_fields`。
- 误新增的地区分类用 `archives/delete:district_class` 删除；误新增的客户用 `customer_fields` 写 `end_date` 停用。
- 存货新增由桥检查「存货档案编辑」`AS009`。

<details markdown="1"><summary>U8 实现</summary>

- 读取走 SQL（只读库连接）；EAI 档案的 `get` 把表列按 RsXml 对照表换成 EAI 标签；写入经 `U8SrvTrans.IClsCommon.Transact`（根标签与 RsXml 文件见各档案页）。
- 修改经 EAI 时发整条记录（`proc=diffedit`，除 `reason` 用 `proc=edit`），当前值打底再叠 `fields`。
- 选择器标志（`bin_managed`、`leaf`、`batch_managed`、`shelf_life_managed`、`default`）不影响事件服务的档案指纹，指纹只看名称、分类、停用状态和停用日期。
- `customer_bank`、`vendor_bank` 的整行键读自 `cAccountName`、`cBank`、`bDefault` 列，权限规则与 `get` 相同，按所属客户或供应商过滤，不另做字段遮蔽。
- `get` 的 `code` 比较按账套库的排序规则（`operator`、`role` 用系统库三段名读取，同样按账套库排序规则）。
- Python 客户端 `arc_update` 与 `arc_create` 一样可带 `idempotency_key`。
- 名称解析的取数列：客户 `cCusAbbName`、`cCusMnemCode`，供应商 `cVenAbbName`、`cVenMnemCode`，存货 `cInvMnemCode`、`cInvAddCode`、`cInvStd`、`cComUnitCode`。

</details>

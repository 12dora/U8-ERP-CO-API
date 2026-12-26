---
title: 客户与供应商
summary: 客户、供应商及其分类、银行账户、联系人、收货地址、开票单位，以及客户的专用写入路由。
types:
archives: customer, vendor, customer_class, vendor_class, district_class, trade_class, customer_bank, vendor_bank, customer_contact, vendor_contact, customer_address, customer_invoice_company
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则：读取、列表、批量读取、新增、修改、删除。客户的银行账户、联系人、收货地址、开票单位是客户的子档案，编码均为 `<客户编码>:<子编码>`。

客户档案另有几条专用写入路由（专管业务员、按白名单改字段、收货地址、开票单位）：它们不走 U8 客户 EAI，只改请求里列出的列，因为 EAI 的客户修改会清空开户银行与银行账号、改写最后收款日期并拒绝未填所属行业的客户。专用路由默认不随 `archives/update` 放行，见 [写入策略](overview.md#write-policy)。

## 读取与列表 {#read}

本页档案的读取、列表、批量读取。通用规则见 [概览](overview.md#get)，下表是各档案的编码和列表差异。

| `archive` | 编码 | `class_code` | `changed_since` | 说明 |
| --- | --- | --- | --- | --- |
| `customer` | 客户编码 | 客户分类 | 支持 | EAI 标签；整行另有 `end_date`、`disabled` |
| `vendor` | 供应商编码 | 供应商分类 | 支持 | 同上 |
| `customer_class`、`vendor_class` | 分类编码 | 无 | 支持 | EAI 标签 |
| `district_class` | 地区分类编码，1 到 12 个字符 | 无 | 支持 | 表列名 |
| `trade_class` | 行业分类编码，1 到 12 个字符 | 无 | 支持（列名 `ufts`） | 表列名；只读 |
| `customer_bank`、`vendor_bank` | `<客户或供应商编码>:<银行账号>` | 客户或供应商编码 | 不支持（400） | 表列名；见 [银行账户](#bank-account) |
| `customer_contact`、`vendor_contact` | `<客户或供应商编码>:<联系人编码>` | 客户或供应商编码 | 支持 | 列表 `name` 是联系人姓名 |
| `customer_address` | `<客户编码>:<地址编码>` | 客户 | 不支持（400） | 只读；见 [收货地址](#customer-address) |
| `customer_invoice_company` | `<客户编码>:<开票单位编码>` | 客户 | 不支持（400） | 只读；见 [开票单位](#invoice-company) |

按编码读取一条客户、供应商、分类、银行账户、联系人、收货地址或开票单位档案。

```op
POST archives/get
archive: customer, vendor, customer_class, vendor_class, district_class, trade_class, customer_bank, vendor_bank, customer_contact, vendor_contact, customer_address, customer_invoice_company
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_address", "code": "C900001:01"}
```

```json 响应
{"ok": true, "archive": "customer_address", "code": "C900001:01",
 "fields": {"cCusCode": "C900001", "cAddCode": "01", "cDeliverAdd": "示例车间", "cDeliverUnit": "示例收货单位", "bDefault": "1"}}
```

- 银行账户、联系人、收货地址、开票单位的数据权限按编码第一段（客户或供应商）：`get` 403，`list` 过滤不在授权内的行。权限见 [读取权限](overview.md#read-permissions)。
- 地区分类、行业分类不受记录级控制。

按编码排序分页列出客户、供应商、分类、银行账户、联系人、收货地址或开票单位档案，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: customer, vendor, customer_class, vendor_class, district_class, trade_class, customer_bank, vendor_bank, customer_contact, vendor_contact, customer_address, customer_invoice_company
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_address", "code_prefix": "C900001:"}
```

```json 响应
{"ok": true, "archive": "customer_address",
 "items": [{"code": "C900001:01", "name": "示例车间", "class_code": "C900001"}]}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。`customer_bank`、`vendor_bank` 的整行另有 `account_name`、`bank_code`、`default`，`name` 是开户银行。

批量读取同一类客户、供应商、分类、银行账户、联系人、收货地址或开票单位档案的 1 到 20 条。

```op
POST archives/get_many
archive: customer, vendor, customer_class, vendor_class, district_class, trade_class, customer_bank, vendor_bank, customer_contact, vendor_contact, customer_address, customer_invoice_company
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer", "codes": ["C900001", "C900009"]}
```

```json 响应
{"ok": true, "archive": "customer", "items": [{"ok": true, "archive": "customer", "code": "C900001", "fields": {"name": "示例客户有限公司"}}, {"code": "C900009", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 客户与供应商 {#customer-vendor}

客户和供应商经 U8 EAI 新增、修改、删除。需要只改个别列时，客户用 [客户字段](#customer-fields)。

### 新增 {#customer-vendor-create}

新增一个客户或供应商。

```op
POST archives/create
archive: customer, vendor
```

<!-- archive-fields customer -->

<!-- archive-fields vendor -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer", "code": "C900001",
 "fields": {"name": "示例客户有限公司", "abbrname": "示例客户", "tax_reg_code": "X0000000001", "sort_code": "01"}}
```

```json 响应
{"ok": true, "archive": "customer", "code": "C900001"}
```

- 必须有 `name`，客户、供应商要给税号类必填项（`tax_reg_code`），缺了由 U8 报错 409 `u8_rejected`；可选 `template`（已有档案编码），按它铺满其余标签。
- 应收余额、最后交易日等统计类标签不能设置（400）；银行账号、联系方式等标签可以写，读取时也会返回。
- 编码已存在 409「档案编码已存在」。

### 修改 {#customer-vendor-update}

修改客户或供应商，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: customer, vendor
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor", "code": "V900001",
 "fields": {"abbrname": "示例供应商"}}
```

```json 响应
{"ok": true, "archive": "vendor", "code": "V900001"}
```

- 可写标签同 [新增](#customer-vendor-create)，至少改一个，不能改编码。
- 客户经 EAI 修改时 U8 会清空开户银行与银行账号、改写最后收款日期并拒绝未填所属行业的客户；要避开这些副作用用 [客户字段](#customer-fields)。

### 删除 {#customer-vendor-delete}

删除一个客户或供应商。

```op
POST archives/delete
archive: customer, vendor
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor", "code": "V900001"}
```

```json 响应
{"ok": true, "archive": "vendor", "code": "V900001", "deleted": true}
```

- 已被单据使用的档案由 U8 拒绝，409 `u8_rejected`。

## 客户分类与供应商分类 {#class}

客户分类、供应商分类经 U8 EAI 写入，规则同 [通用操作](overview.md#create)。

### 新增 {#class-create}

新增客户分类或供应商分类。

```op
POST archives/create
archive: customer_class, vendor_class
```

<!-- archive-fields customer_class -->

<!-- archive-fields vendor_class -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_class", "code": "01",
 "fields": {"name": "示例分类"}}
```

```json 响应
{"ok": true, "archive": "customer_class", "code": "01"}
```

- 必须有 `name`；编码已存在 409「档案编码已存在」。

### 修改 {#class-update}

修改客户分类或供应商分类，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: customer_class, vendor_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "vendor_class", "code": "01",
 "fields": {"name": "示例分类乙"}}
```

```json 响应
{"ok": true, "archive": "vendor_class", "code": "01"}
```

- 不能改编码。

### 删除 {#class-delete}

删除客户分类或供应商分类。

```op
POST archives/delete
archive: customer_class, vendor_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_class", "code": "01"}
```

```json 响应
{"ok": true, "archive": "customer_class", "code": "01", "deleted": true}
```

- 已被引用的由 U8 拒绝，409 `u8_rejected`。

## 地区分类 {#district-class}

地区分类经 U8 EAI 写入，编码按 U8 编码方案分级。

### 新增 {#district-class-create}

新增地区分类。

```op
POST archives/create
archive: district_class
```

<!-- archive-fields district_class -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "district_class", "code": "01",
 "fields": {"name": "示例地区"}}
```

```json 响应
{"ok": true, "archive": "district_class", "code": "01"}
```

- 编码最长 12，按编码方案（例如 `2222`）分级，长度不落在某一级末尾 400。
- 第 2 级起上级必须存在（400）；上级是末级且已被使用时 409。下级新增后上级的末级标志由 U8 维护。

### 修改 {#district-class-update}

修改地区分类，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: district_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "district_class", "code": "01",
 "fields": {"name": "示例地区乙"}}
```

```json 响应
{"ok": true, "archive": "district_class", "code": "01"}
```

- 不能改编码。

### 删除 {#district-class-delete}

删除地区分类。

```op
POST archives/delete
archive: district_class
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "district_class", "code": "01"}
```

```json 响应
{"ok": true, "archive": "district_class", "code": "01", "deleted": true}
```

- 有下级时不能删除（409）；被客户、供应商档案使用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」。

## 行业分类 {#trade-class}

行业分类只读，只有 [读取与列表](#read) 的 `get`、`list`、`get_many`，写入路由返回 400「该档案只读」（API 在转发前拒绝）。

## 客户、供应商银行账户 {#bank-account}

客户银行账户、供应商银行账户一次只动一行，同一客户（供应商）的其他行不动。写入用下表的固定标签（不分大小写），其他标签 400「未知字段 x」，不收 `template`。上级客户（供应商）必须存在（400）。

| 项 | 客户银行账户 `customer_bank` | 供应商银行账户 `vendor_bank` |
| --- | --- | --- |
| 编码 | `<客户编码>:<银行账号>`（20、50） | `<供应商编码>:<银行账号>`（20、50） |
| 读取权限 | `AS011Q` 或 `AS011` | `AS005Q` 或 `AS005` |
| 新增、修改、删除权限 | `AS011` | `AS005` |

### 新增 {#bank-account-create}

新增一个银行账户。

```op
POST archives/create
archive: customer_bank, vendor_bank
```

<!-- archive-fields customer_bank -->

<!-- archive-fields vendor_bank -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_bank", "code": "C900001:0000000000000001",
 "fields": {"branch": "示例银行支行", "bank_code": "001", "account_name": "示例客户有限公司", "default": true}}
```

```json 响应
{"ok": true, "archive": "customer_bank", "code": "C900001:0000000000000001"}
```

- 必填 `branch`（开户银行）；`bank_code` 取自银行档案。长度：`branch` 100，`bank_code`、`branch_id_sec` 5，`account_name`、`cbb_dep_id`、`branch_id` 60，`province`、`city` 20。
- 每个客户（供应商）至多一个默认账户。第一个账户没给 `default` 时自动设为默认，给 `default=false` 409；设某个账户为默认时其余清成非默认。账号已存在 409「档案编码已存在」。

### 修改 {#bank-account-update}

修改一个银行账户，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: customer_bank, vendor_bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_bank", "code": "C900001:0000000000000001",
 "fields": {"default": true}}
```

```json 响应
{"ok": true, "archive": "customer_bank", "code": "C900001:0000000000000001"}
```

- 默认账户不能取消默认（409），变更默认须将另一个账户设为默认。账户不存在 404。

### 删除 {#bank-account-delete}

删除一个银行账户。

```op
POST archives/delete
archive: customer_bank, vendor_bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_bank", "code": "C900001:0000000000000002"}
```

```json 响应
{"ok": true, "archive": "customer_bank", "code": "C900001:0000000000000002", "deleted": true}
```

- 默认账户在存在其他账户时不能删除（409，须先将另一个设为默认），仅剩该账户时可以删除。
- 单据里的账号是文字副本，删除账户不查单据。
- 超时或回读不一致 504 `outcome_unknown`，先 `get` 或 `list`（`code_prefix` 为 `C900001:`）核对。

## 客户、供应商联系人 {#contact}

联系人一次只动一行。写入的标签是固定标签（不分大小写），其他标签 400「未知字段 x」，不收 `template`，上级客户（供应商）必须存在（400）。

| 项 | 客户联系人 `customer_contact` | 供应商联系人 `vendor_contact` |
| --- | --- | --- |
| 编码 | `<客户编码>:<联系人编码>`（20、30） | `<供应商编码>:<联系人编码>`（20、30） |
| 新增时的编码 | `<客户编码>:`（冒号后留空，U8 编号） | `<供应商编码>:` |
| 读取权限 | `CS020202`、`AS011Q` 或 `AS011` | `AS020302`、`AS005Q` 或 `AS005` |
| 新增权限 | `CS020204` | `AS020305` |
| 修改权限 | `CS020201` | `AS020301` |
| 删除权限 | `CS020205` | `AS020306` |
| 写入方式 | 新增、修改、删除都走 EAI（`customerlinker`） | 新增走 EAI，修改、删除走受控 SQL |
| 预演 | `validate` | 新增 `validate`，修改、删除 `rollback` |

### 新增 {#contact-create}

新增一个联系人，编码由 U8 编。

```op
POST archives/create
archive: customer_contact, vendor_contact
```

<!-- archive-fields customer_contact -->

<!-- archive-fields vendor_contact -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_contact", "code": "C900001:",
 "fields": {"name": "联系人甲", "mobile": "0000000000", "be_main_linker": true}}
```

```json 响应
{"ok": true, "archive": "customer_contact", "code": "C900001:0000000001"}
```

- `code` 的第二段必须留空，否则 400。响应的 `code` 是 `<客户编码>:<U8 编的号>`，之后修改、删除用它。
- 必填 `name`，前后不能有空格。
- `sex` 取男 / 女 / 不详，`birthday` 为 YYYY-MM-DD，`marriage` 取已婚 / 未婚 / 离异 / 不详。
- 长度按列宽，超长 400：

| 字段 | 最长 |
| --- | --- |
| `name`、`web` | 50 |
| `title`、`bp`、`postcode`、`charge_person`、`self_define1`–`3` | 20 |
| `native`、`direct_leader` | 30 |
| `self_define4`–`6` | 60 |
| `self_define7`–`10` | 120 |
| `memo` | 240 |
| 其余 | 100 到 255 |

- 客户联系人没给性别、婚姻状况按「不详」；供应商联系人未传则不发。供应商联系人没有 `position`、`favorite`，列宽相同，字段见上方字段表。
- 主要联系人 `be_main_linker`：供应商每家至多一个，已有其他主要联系人时新增或改成主要 409（须先修改原主要联系人）。
- 调用后回读新行：恰好一行且字段一致才成功。
- 有新行但不唯一或字段不符返回 504 `outcome_unknown`，消息带新行编码；请勿重发，以免重复。
- 未读到新行时按 U8 应答处理：U8 拒绝返回 409，U8 返回成功但未写入返回 504。

### 修改 {#contact-update}

修改一个联系人，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: customer_contact, vendor_contact
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_contact", "code": "C900001:0000000001",
 "fields": {"title": "经理"}}
```

```json 响应
{"ok": true, "archive": "customer_contact", "code": "C900001:0000000001"}
```

- 第二段为空 400。客户联系人当前的性别、婚姻状况在 U8 基础编码里找不到又没在 `fields` 里给时 409。
- 供应商联系人：性别、婚姻状况转换为 U8 基础编码，无法转换时 409；空串写成空值；供应商档案上登记的主要联系人不能取消主要（409），桥不改供应商档案。

### 删除 {#contact-delete}

删除一个联系人。

```op
POST archives/delete
archive: customer_contact, vendor_contact
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "customer_contact", "code": "C900001:0000000001"}
```

```json 响应
{"ok": true, "archive": "customer_contact", "code": "C900001:0000000001", "deleted": true}
```

- 被引用时 409。客户联系人查：客户档案和客户对照上的主要联系人、收货地址、销售订单、发货单、销售发票、销售报价单、销售支出单、合同联系人。供应商联系人查：供应商档案和供应商对照上的主要联系人、采购订单、采购发票、委外订单、进项发票登记、供应商资格审批、合同联系人。

## 客户收货地址 {#customer-address}

客户收货地址 `customer_address` 通用路由只读，读取见 [读取与列表](#read)。改已有地址、新增、删除使用下面三条专用路由，均不走 EAI（U8 没有收货地址组件），不改客户档案的修改人和修改日期。

收货地址行没有行版本，**`expect` 是并发核对的依据**：改地址和删地址必填，不符 409 `state_mismatch`。

### 修改收货地址 {#customer-address-edit}

改客户已有的一行收货地址（编码、名称、收货单位、默认标志），不新增、不删除。

```op
POST archives/customer_address
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001", "address": "1",
 "fields": {"code": "01", "name": "示例车间", "unit": "张三", "default": true},
 "expect": {"name": "示例车间B", "unit": "", "default": false}}
```

```json 响应
{"ok": true, "code": "C900001", "address": "1", "new_address": "01", "changed": true,
 "before": [{"code": "1", "name": "示例车间B", "unit": "", "default": false}],
 "after": [{"code": "01", "name": "示例车间", "unit": "张三", "default": true}]}
```

| `fields` 键 | 规则 |
| --- | --- |
| `code` | 新地址编码，1 到 30 个字符，首尾不能有空白；新编码不能已被该客户的另一个地址使用（409 `address_code_taken`）；旧编码不能被任何单据引用（409 `address_in_use`，消息列出表名） |
| `name` | 地址名称，空串清空，最长 255 |
| `unit` | 收货单位，空串清空，最长 255 |
| `default` | `true`：本行设为默认，同客户其余地址取消默认（同一事务）；`false`：只取消本行 |

- `fields` 至少一项，键只收上表四个。`expect` 要给出 `fields` 里除 `code` 以外的每一项当前值（NULL 按空串比较），缺项 400，键须在 `fields` 里。
- 请求值全部已等于当前值时成功返回 `changed: false`，不写库。`before`、`after` 是该客户的全部地址行，可直接留作改前存档。
- 错误：404 `not_found` 客户不存在；404 `address_not_found`；400 键、长度或缺少 `expect`；409 `state_mismatch`、`address_code_taken`、`address_in_use`；504 `outcome_unknown`。

### 新增收货地址 {#customer-address-add}

给客户新增一行收货地址。

```op
POST archives/customer_address_add
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001", "address": "02",
 "fields": {"name": "示例车间二", "unit": "张三", "default": false}}
```

```json 响应
{"ok": true, "code": "C900001", "address": "02", "changed": true,
 "before": [{"code": "01", "name": "示例车间", "unit": "张三", "default": true}],
 "after": [{"code": "01", "name": "示例车间", "unit": "张三", "default": true},
           {"code": "02", "name": "示例车间二", "unit": "张三", "default": false}]}
```

| `fields` 键 | 规则 |
| --- | --- |
| `name` | 必填，1 到 255 个字符，不能全是空白，不含控制字符 |
| `unit` | 可省略，最长 255；空串按空，写 NULL |
| `default` | 缺省 `false`；`true`：本行设为默认，同客户其余地址取消默认（同一事务） |

- `address` 是新地址编码，1 到 30 个字符，首尾不能有空白。其它 `fields` 键 400。
- 重放：该客户已有这个编码，且名称、收货单位、默认标志与请求一致时，成功返回 `changed: false`，不写库。同编码但任何一项不同 409 `address_code_taken`；另一个地址已经用了同一个名称 409 `address_name_taken`。
- 回滚用 [删除收货地址](#customer-address-delete)。错误：404 `not_found`；400 键、长度或缺少 `name`；409 `address_code_taken`、`address_name_taken`；504 `outcome_unknown`，先读该客户的地址行核对再决定是否重试。

### 删除收货地址 {#customer-address-delete}

删除客户的一行收货地址，用来回滚新增或清理多余的地址。

```op
POST archives/customer_address_delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001", "address": "02",
 "expect": {"name": "示例车间二", "unit": "张三", "default": false}}
```

```json 响应
{"ok": true, "code": "C900001", "address": "02", "changed": true,
 "before": [{"code": "01", "name": "示例车间", "unit": "张三", "default": true},
            {"code": "02", "name": "示例车间二", "unit": "张三", "default": false}],
 "after": [{"code": "01", "name": "示例车间", "unit": "张三", "default": true}]}
```

- `expect` 必填，键恰为 `name`、`unit`、`default`，是这一行当前的名称、收货单位（NULL 按空串）、默认标志，缺项或多键 400。
- 拒绝条件按顺序：
  1. 404 `address_not_found`。
  2. 409 `state_mismatch`：`expect` 不符，消息列出字段。
  3. 409 `address_is_default`：该行为默认且客户存在其他地址，先用[修改收货地址](#customer-address-edit)将默认移至其他地址；仅剩该行时允许删除。
  4. 409 `address_in_use`：任何单据或档案引用了该客户的这个编码。
- 其它错误：404 `not_found`；400 缺少或多出 `expect` 的键；504 `outcome_unknown`。

## 客户开票单位 {#invoice-company}

客户开票单位 `customer_invoice_company` 的通用路由只读，读取见 [读取与列表](#read)；新增、删除、设默认用三条专用路由。一个客户可以有几个开票单位，开票单位本身也是客户档案。

读取要点：

- `fields.bdefault` 为 1 的是默认开票单位；`name` 是开票单位编码（`name_like` 也按这个编码匹配），`class_code` 是客户。
- 用 `list` 加 `code_prefix`（如 `C900001:`）取一个客户的全部开票单位；名称用 `get` 读该编码的客户档案。
- 客户档案本身的读取不带开票单位。同客户同开票单位有重复行时 `get` 只返回其中一条。

三条路由的参数：

- `code` 写成 `<客户编码>:<开票单位编码>`（两段最长 20、首尾没有空白）。
- `expect.bdefault`（布尔）是这一行当前的默认标志，删除、设默认必填；不符 409 `state_mismatch`（`detail.current.bdefault` 给当前值）。
- `expect.customer_ufts` 是客户当前 `ufts`（档案 `get` 返回），可选，不符同样 409。
- 开票单位须是已有的客户档案（已停用的也可以），否则 409 `invoice_company_invalid`；不要求有自身那一行。

共同规则：

- 默认开票单位变化时，同事务将客户档案的默认开票单位改为新默认，写修改人、修改日期，并按版本乐观锁（并发修改 409 `state_mismatch`）；不改任何单据（单据上的开票单位是当时的副本）。
- 两个编码均须有客户记录级权限；功能权限 `AS011`（`AS011Q` 只能读）。预演 `validate`：事务里跑完全部检查后回滚。
- 响应 `{"ok", "code", "changed", "before", "after"}`，行是 `{"code", "bdefault"}`，`before`、`after` 是该客户全部开票单位行，可直接留作写入前后的存档。
- 客户不存在 404 `not_found`；写后回读不一致 504 `outcome_unknown`，先 `archives/list`（`code_prefix` 为 `C900001:`）核对再决定是否重试。

### 新增开票单位 {#invoice-company-add}

给客户新增一个开票单位。

```op
POST archives/customer_invoice_company_add
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001:C900002", "default": true}
```

```json 响应
{"ok": true, "code": "C900001:C900002", "changed": true,
 "before": [{"code": "C900001", "bdefault": true}],
 "after": [{"code": "C900001", "bdefault": false}, {"code": "C900002", "bdefault": true}]}
```

- 客户尚无默认（含第一行）或 `default: true` 时，新行成为唯一默认，其余行取消默认。
- 同一对已存在时按重放处理，成功返回 `changed: false`，不写库；仅当要求 `default: true` 而该行不是默认时 409 `invoice_company_taken`（改默认用设默认）。
- 回滚新增用 [删除开票单位](#invoice-company-delete)（非默认行）。

### 删除开票单位 {#invoice-company-delete}

删除客户的一个开票单位。

```op
POST archives/customer_invoice_company_delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001:C900002", "expect": {"bdefault": false}}
```

```json 响应
{"ok": true, "code": "C900001:C900002", "changed": true,
 "before": [{"code": "C900001", "bdefault": true}, {"code": "C900002", "bdefault": false}],
 "after": [{"code": "C900001", "bdefault": true}]}
```

- `expect.bdefault` 必填。该客户没有这一对 404 `invoice_company_not_found`；默认行 409 `invoice_company_is_default`「默认开票单位不能删除，请先设置其他默认」，所以客户有了开票单位就至少留一行，且必有默认。

### 设默认开票单位 {#invoice-company-default}

将客户的一个开票单位设为默认，同客户其余行取消默认。

```op
POST archives/customer_invoice_company
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001:C900002", "expect": {"bdefault": false}}
```

```json 响应
{"ok": true, "code": "C900001:C900002", "changed": true,
 "before": [{"code": "C900001", "bdefault": true}, {"code": "C900002", "bdefault": false}],
 "after": [{"code": "C900001", "bdefault": false}, {"code": "C900002", "bdefault": true}]}
```

- `expect.bdefault` 必填。这一行已是唯一默认时 `changed: false`；不存在 404 `invoice_company_not_found`。
- 回滚对原默认行再调用本路由。

## 客户专管业务员 {#customer-person}

只改客户档案的专管业务员。

```op
POST archives/customer_person
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001", "person": "P901", "expect": "P900"}
```

```json 响应
{"ok": true, "code": "C900001", "before": "P900", "after": "P901",
 "dept_before": "D901", "dept_after": "D902", "dept_note": null}
```

- `person` 是目标业务员编码，1 到 20 个字符，首尾不能有空白，不含控制字符。`expect` 可选，是调用方认为的当前专管业务员，空串表示当前为空，省略则不校验。
- 当前专管业务员对应的人员部门与客户分管部门一致、或分管部门为空时，一并将分管部门改为目标业务员的部门；已经不一致则仅修改专管业务员。新部门须是末级且未停用，否则不改分管部门，`dept_note` 说明原因（`dept_after` 等于 `dept_before`）。
- 当前值已是 `person` 时成功返回（`before` 等于 `after`），不写库。预演 `validate`：`{"ok": true, "dry_run": true, "mode": "validate", "code", "before", "dept_before", "dept_note"}`。
- 功能权限 `AS011`；记录级客户权限同档案读取。
- 错误：404 `not_found` 客户不存在；409 `state_mismatch`（`expect` 不符，`detail.current = {"person": 当前编码}`，当前为空时是空串；或并发修改「已被他人修改」，无 `detail`）；409 `u8_rejected` 业务员不存在；504 `outcome_unknown`，先 `archives/get` 核对再决定是否重试。

## 客户字段 {#customer-fields}

按白名单改客户档案的列。

```op
POST archives/customer_fields
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "C900001",
 "fields": {"abbrname": "示例简称", "contact": "联系人甲", "bank_open": "示例银行", "ccustradeccode": "01", "self_define1": "文本A"},
 "expect": {"abbrname": "示例客户有限公司", "contact": "", "bank_open": "", "ccustradeccode": "", "self_define1": ""}}
```

```json 响应
{"ok": true, "code": "C900001", "changed": true,
 "before": {"abbrname": "示例客户有限公司", "contact": "", "bank_open": "", "ccustradeccode": "", "self_define1": ""},
 "after": {"abbrname": "示例简称", "contact": "联系人甲", "bank_open": "示例银行", "ccustradeccode": "01", "self_define1": "文本A"}}
```

- `fields` 至少一项，键只收下表的键（全小写，区分大小写），其它键 400。`expect` 可选，强烈建议带上：键须在 `fields` 里，值是调用方认为的当前值；空串表示当前为空；日期按 `yyyy-MM-dd`；档案编码类的键不分大小写，其余逐字比较。
- 请求值全部已等于当前值时成功返回 `changed: false`，不写库。`before`、`after` 只含请求 `fields` 里的键，空值是空串。预演 `validate`：事务里跑完全部检查后回滚。
- 客户档案读取不按字段权限遮蔽，`detail.current` 与 `archives/get` 返回的数据相同。功能权限 `AS011`；记录级客户权限同档案读取。
- 不在下表的列不进这条路由：U8 维护的期末与往来统计、助记码、版本与审计列、默认开票单位（用 [开票单位](#invoice-company)）、部门与专管业务员（用 [专管业务员](#customer-person)）、可修订项（`bShop` / `bOnGPinStore`，需配套门店字段）。

取值写法：

| 类型 | 规则 |
| --- | --- |
| 文本 | 去除首尾空白后不超过列宽，不含控制字符；带「必填」的不能为空，其余写空串清为 `NULL` |
| 档案编码 | 首尾不能有空白，不超过列宽，不分大小写，写入档案里存的编码；写空串清空（必填的除外）。档案里找不到、不是末级、已停用（停用日期非空且不晚于登录日期）或不符合协议用途时 409 `<键>_invalid`；请求值已等于当前值时不检查（旧数据里不是末级的分类、已停用的协议原样保留） |
| 日期、0/1、数值 | 日期 `yyyy-MM-dd`，年份不早于 1900，空串清空；0/1 只收 `"0"`、`"1"`，不能清空；数值是十进制小数（不带指数、最多 8 位小数），空串清空，范围见表 |

| `fields` 键 | 类型和规则 |
| --- | --- |
| `abbrname` | 文本 60，必填。唯一：与其他客户相同（按库的排序规则，不分大小写）409 `abbrname_taken`，并发撞上唯一索引同样 409 |
| `name` | 文本 98，必填。账套开启客户名称唯一时与其他客户重名 409 `name_taken`，否则不查重。不改历史单据上的客户名称副本，也不重算助记码 |
| `tax_no` | 文本 50 |
| `contact`、`phone`、`mobile`、`fax`、`bp`、`email`、`address` | 文本，最长依次 50、100、100、100、20、100、255 |
| `postcode` | 文本 20，只含 `0-9`、小写 `a-z`、`-` |
| `legal_man`、`memo` | 文本 100、1000 |
| `devliver_site` | 文本 255（发货地址，键名沿用 EAI 拼写） |
| `bank_open`、`bank_acc_number` | 文本 100、50 |
| `ccusbankcode` | 编码 50，银行档案 `aa_bank` |
| `pay_condition` | 编码 20，付款条件 |
| `ccussscode` | 编码 20，结算方式 `settle_style` |
| `deliver_mode` | 编码 10，发运方式 |
| `deli_warehouse` | 编码 10，仓库 `warehouse` |
| `ccusexch_name` | 币种名称 50，必填，须是币种 `currency` |
| `district` | 编码 12，地区分类 `district_class` 末级，409 `district_invalid` |
| `sort_code` | 编码 12，必填，客户分类 `customer_class` 末级 |
| `ccustradeccode` | 编码 12，行业分类 `trade_class` 末级；同时写行业名称，清空时一起清 |
| `head_corp_code` | 编码 20；空串表示总公司为本客户，否则须是已有客户。客户的开票单位既不是本客户也不是新总公司时 409 `head_corp_invoice_company`（先用开票单位路由调整） |
| `crelvendor` | 编码 20，供应商 `vendor`；一个供应商只能对应一个客户，已对应其他客户 409 `crelvendor_taken`。同一事务里维护供应商档案的反向关联 |
| `sa_protocol` | 编码 20，收付款协议 `pay_agreement` 未停用；销售模块已启用时协议用途取 0 或 1，否则只取 1 |
| `ccusexprotocol`、`ccusotherprotocol`、`ccuscmprotocol`、`ccusimagentprotocol` | 编码 20，收付款协议未停用，协议用途依次取 2 或 3、5、5 / 6 / 8 / 9、12 |
| `end_date`、`seed_date` | 日期。`end_date`（停用日期）不得早于 `seed_date`（发展日期），发展日期为空时不得早于建档日期，否则 400；请求没改任何一个日期、或结果与当前值相同时不查 |
| `self_define1`…`self_define16` | 类型与长度：1–3 文本 20，4–6 文本 60，7–10 文本 120，11–12 整数，13–14 小数，15–16 日期。自定义项的含义由调用方决定。另按账套的客户自定义项设置校验，见下表 |
| `bcusdomestic`、`bcusoverseas`、`bserviceattribute`、`brequestsign` | 0/1 |
| `discount_rate`、`fcusdiscountrate`、`fadvancepaymentratio` | 数值 0–100（含） |
| `icustaxrate` | 数值 0–100（含 0，不含 100） |
| `credit_check`、`credit_by_head`、`credit_days_check` | 0/1：信用额度控制、按总公司控制信用、信用期限控制 |
| `credit_line` | 数值，不小于 0（信用额度） |
| `credit_grade` | 文本 6（信用等级） |
| `credit_days` | 整数，不小于 0，必填（信用天数；不能清空，不设限写 0） |
| `credit_company` | 编码 20，客户；空串表示信用单位为本客户，否则须是已有客户，409 `credit_company_invalid` |
| `active` | 0/1：有效 |
| `price_grade` | 整数 −1 到 32767，必填；−1 表示无 |
| `limit_sale` | 0/1：限销 |
| `country`、`port` | 编码 10，出口档案国家、港口，只查存在，409 `country_invalid`、`port_invalid` |
| `en_name` | 文本 100（英文名称） |
| `en_addr1`…`en_addr4` | 文本 255（英文地址） |
| `commission_rate`、`insure_rate` | 数值 0–100（含 0，不含 100）：佣金率、保险费率 |
| `home_branch` | 0/1：国内分公司。为 0 时分公司地址、电话必须为空：请求造成「`home_branch` 为 0 且地址或电话非空」的新状态时 409 `home_branch_off`（先清空地址、电话，或同时将 `home_branch` 设为 1；库里已有的组合原样保留） |
| `branch_addr`、`branch_phone`、`branch_person` | 文本 255、100、50（分公司地址、电话、联系人） |
| `cprimaryven` | 编码 20，供应商 `vendor`（只查存在，不拦截已停用供应商）；不存在 409 `cprimaryven_invalid` |
| `licence_date`、`business_date` | 0/1：是否管理营业执照有效期、经营许可证有效期 |
| `licence_sdate`、`licence_edate` | 日期：营业执照起始日、到期日；两者均非空时起始日不得晚于到期日（400） |
| `business_sdate`、`business_edate` | 日期：经营许可证起始日、到期日；两者均非空时起始日不得晚于到期日（400） |
| `gsp_sdate`、`gsp_edate` | 日期：GSP 认证起始日、到期日；两者均非空时起始日不得晚于到期日（400） |
| `licence_adays`、`business_adays`、`gsp_adays` | 整数，不小于 0（空串清空）：营业执照、经营许可证、GSP 预警天数 |
| `licence_no`、`business_no` | 文本 120：营业执照号、经营许可证号 |
| `licence_range`、`business_range` | 文本 255：营业执照经营范围、经营许可证范围 |
| `cus_licence_no` | 文本 20：客户证照号 |
| `gsp_auth_no`、`gsp_auth_range` | 文本 120、255：GSP 认证书号、GSP 认证范围 |

`self_define1`…`self_define16` 按账套的客户自定义项设置校验：

| 设置 | 校验 |
| --- | --- |
| 必输 | 不能清空，400 |
| 长度 | 文本不超过使用长度和最大长度；定长的必须等长 |
| 小数位 | 小数不超过设置的小数位数，超出 400 |
| 合法性检查 | 值必须在该自定义项的档案里，否则 409 `self_define<N>_invalid`；路由不会自动往档案里加值 |
| 值取自其他档案 | 要求合法性检查的这类自定义项本路由不处理，409 |

错误：

| 状态码 | 含义 |
| --- | --- |
| 404 `not_found` | 客户不存在 |
| 400 | 键、长度、格式、数值范围、必填键为空、停用日期早于发展日期或建档日期 |
| 409 `state_mismatch` | `expect` 与当前值不符，或并发修改 |
| 409 `<键>_invalid` | 引用的档案不存在、不是末级、已停用或不符合协议用途（`district_invalid`、`sa_protocol_invalid`、`sort_code_invalid`、`ccustradeccode_invalid`、`credit_company_invalid`、`cprimaryven_invalid`、`country_invalid`、`self_define3_invalid` 等） |
| 409 | `abbrname_taken`、`name_taken`、`crelvendor_taken`、`head_corp_invoice_company`、`home_branch_off` |
| 504 `outcome_unknown` | 写后回读不一致，先 `archives/get` 核对再决定是否重试 |

`expect` 不符时的错误体（并发修改「客户 C 已被他人修改」没有 `detail`）：

```json
{"error": {"code": "state_mismatch", "message": "与 expect 不符：name 当前是示例客户有限公司", "retryable": false,
 "detail": {"current": {"name": "示例客户有限公司", "tax_no": ""}}}}
```

`current` 的键是请求 `fields` 的全部键（不只不符的那几个），值是当前值（空为空串，日期 `yyyy-MM-dd`），调用方据此判断「当前已是目标值」或带 `expect` 重试，不必解析中文消息。Python 客户端抛出 `U8CoStateMismatch`，当前值在 `.current`。

<details markdown="1"><summary>U8 实现</summary>

- 读取：客户、供应商、两类分类的 EAI 标签来自 U8 的 RsXml 对照文件；`get` 读表后按对照表转换为标签。EAI 档案的 RsXml 与根标签：客户 `CustomerXmlRs.xml`（`customer`）、供应商 `VendorXmlRs.xml`（`vendor`）、客户分类 `CustomerClassXmlRs.xml`、供应商分类 `VendorClassXmlRs.xml`、地区分类 `DistrictClassXmlRs.xml`（`districtclass`）。表：`Customer`、`Vendor`、`CustomerClass`、`VendorClass`、`DistrictClass`、`TradeClass`、`CustomerBank`、`VendorBank`、`Crm_Contact`、`Ven_Contact`、`CusDeliverAdd`、`sa_invoicecustomers`。
- 银行账户写入是桥的受控 SQL：一个事务里锁住上级行和它的全部账户，只改目标行，目标设为默认时清其他默认，并将上级档案的开户银行、银行账号、所属银行编码改为该账户的值（同 U8）；删除最后一个账户时，若上级档案上的账号即该账户则清空这三列。提交后在新连接上回读该上级的全部账户，与预期有任何不同 504。
- 客户联系人写入走 EAI（`customerlinker`，`proc` 为 `add`、`edit`、`Delete`）；修改发整条当前记录再叠 `fields`，修改后回读比较整行，调用方没改的列（变更人、变更日期、rowversion 除外）有变化 504。
- 供应商联系人新增经 U8 EAI 分发器（`U8Distribute.iDistribute.ProcessEx`，根标签 `vendorcontact`），U8 编号为供应商编码加 8 位流水，回读另要求与应答的 `u8key` 一致；修改、删除走受控 SQL（EAI 不支持）：一个事务里锁住该行，修改只写给出的标签，变更人、变更日期按本操作员、当前时间补上，事务内和提交后各回读一次。
- `customer_person`：只写 `Customer.cCusPPerson`（EAI 的客户修改会改动银行账号、最后收款日等无关列）。部门对比 `Person.cDepCode` 与客户分管部门 `cCusDepart`；新部门须在 `Department` 中、末级（`bDepEnd=1`）且 `dDepEndDate` 为空或晚于登录日期。分管部门实际改动时，同一事务同步 `Customer_Auth`：`Account_ID` 为客户编码且 `Privilege_Type=0` 的行将 `Privilege_ID` 写成新部门，没有则插入（`autoId` 是 IDENTITY，插入不写该列）。U8 自维护列（修改人、修改日期、行版本）正常更新。
- `customer_fields`：一个事务内 `UPDLOCK` 读出请求的列和校验要用的列，核对 `expect`，只 `UPDATE` 请求里列出的列，加修改人（操作员姓名）和修改日期，乐观锁 `pubufts`，写后同事务回读，不符回滚并返回 504。列对应见下表。建档日期列 `dCusCreateDatetime`。账套开启客户名称唯一指 `AccInformation` 的 AA `RptCusName=1`；唯一索引冲突码 2627、2601。

    | 请求字段 | U8 列 | 说明 |
    | --- | --- | --- |
    | `abbrname` | `cCusAbbName` |  |
    | `name` | `cCusName` |  |
    | `tax_no` | `cCusRegCode` |  |
    | `contact` | `cCusPerson` |  |
    | `phone` | `cCusPhone` |  |
    | `mobile` | `cCusHand` |  |
    | `fax` | `cCusFax` |  |
    | `bp` | `cCusBP` |  |
    | `email` | `cCusEmail` |  |
    | `address` | `cCusAddress` |  |
    | `postcode` | `cCusPostCode` |  |
    | `legal_man` | `cCusLPerson` |  |
    | `memo` | `cMemo` |  |
    | `devliver_site` | `cCusOAddress` |  |
    | `bank_open` | `cCusBank` |  |
    | `bank_acc_number` | `cCusAccount` |  |
    | `ccusbankcode` | `cCusBankCode` | 参照 `AA_Bank` |
    | `pay_condition` | `cCusPayCond` | 参照 `PayCondition` |
    | `ccussscode` | `cCusSSCode` | 参照 `SettleStyle` |
    | `deliver_mode` | `cCusOType` | 参照 `ShippingChoice` |
    | `deli_warehouse` | `cCusWhCode` | 参照 `Warehouse` |
    | `ccusexch_name` | `cCusExch_name` | 参照 `foreigncurrency.cexch_name` |
    | `district` | `cDCCode` | 参照 `DistrictClass` |
    | `sort_code` | `cCCCode` | 参照 `CustomerClass` |
    | `ccustradeccode` | `cCusTradeCCode`、`cTrade` | 取 `cTradeCName` |
    | `head_corp_code` | `cCusHeadCode` |  |
    | `crelvendor` | `cRelVendor` | `Vendor.cRelCustomer` 反向关联：先清除本客户原关联的供应商，再指向新的 |
    | `sa_protocol` | `cCusSAProtocol` | 参照 `AA_Agreement`，协议用途列 `iLZYJ` |
    | `ccusexprotocol` | `cCusExProtocol` | 参照 `AA_Agreement`，协议用途列 `iLZYJ` |
    | `ccusotherprotocol` | `cCusOtherProtocol` | 参照 `AA_Agreement`，协议用途列 `iLZYJ` |
    | `ccuscmprotocol` | `cCusCMProtocol` | 参照 `AA_Agreement`，协议用途列 `iLZYJ` |
    | `ccusimagentprotocol` | `cCusImAgentProtocol` | 参照 `AA_Agreement`，协议用途列 `iLZYJ` |
    | `end_date` | `dEndDate` |  |
    | `seed_date` | `dCusDevDate` |  |
    | `self_define1`…`16` | `cCusDefine1`…`16` | 设置表 `UserDef_Base`：`bInput`、`bCheckVal`、`iDataSource`；档案 `UserDefine`；`bArchive` 自动建档只对 U8 界面录入生效 |
    | `bcusdomestic` | `bCusDomestic` |  |
    | `bcusoverseas` | `bCusOverseas` |  |
    | `bserviceattribute` | `bServiceAttribute` |  |
    | `brequestsign` | `bRequestSign` |  |
    | `discount_rate` | `iCusDisRate` |  |
    | `fcusdiscountrate` | `fCusDiscountRate` |  |
    | `fadvancepaymentratio` | `fAdvancePaymentRatio` |  |
    | `icustaxrate` | `iCusTaxRate` |  |
    | `credit_check` | `bCredit` |  |
    | `credit_by_head` | `bCreditByHead` |  |
    | `credit_days_check` | `bCreditDate` |  |
    | `credit_line` | `iCusCreLine` |  |
    | `credit_grade` | `cCusCreGrade` |  |
    | `credit_days` | `iCusCreDate` |  |
    | `credit_company` | `cCusCreditCompany` |  |
    | `active` | `bCusState` |  |
    | `price_grade` | `iCostGrade` | U8 客户卡片同样用 −1 |
    | `limit_sale` | `bLimitSale` |  |
    | `country` | `cCusCountryCode` | 参照 `EX_Nation` |
    | `port` | `cCusPortCode` | 参照 `EX_Port` |
    | `en_name` | `cCusEnName` |  |
    | `en_addr1`…`4` | `cCusEnAddr1`…`4` |  |
    | `commission_rate` | `fCommisionRate` |  |
    | `insure_rate` | `fInsueRate` |  |
    | `home_branch` | `bHomeBranch` |  |
    | `branch_addr` | `cBranchAddr` |  |
    | `branch_phone` | `cBranchPhone` |  |
    | `branch_person` | `cBranchPerson` |  |
    | `cprimaryven` | `cPrimaryVen` | 参照 `Vendor` |
    | `licence_date` | `bLicenceDate` |  |
    | `licence_sdate`、`licence_edate` | `dLicenceSDate`、`dLicenceEDate` |  |
    | `licence_adays` | `iLicenceADays` |  |
    | `licence_no`、`licence_range` | `cLicenceNo`、`cLicenceRange` |  |
    | `business_date` | `bBusinessDate` |  |
    | `business_sdate`、`business_edate` | `dBusinessSDate`、`dBusinessEDate` |  |
    | `business_adays` | `iBusinessADays` |  |
    | `business_no`、`business_range` | `cCusBusinessNo`、`cCusBusinessRange` |  |
    | `cus_licence_no` | `cCusLicenceNo` |  |
    | `gsp_auth_no`、`gsp_auth_range` | `cCusGSPAuthNo`、`cCusGSPAuthRange` |  |
    | `gsp_sdate`、`gsp_edate` | `dCusGSPSDate`、`dCusGSPEDate` |  |
    | `gsp_adays` | `iCusGSPADays` |  |

- `customer_address`：`CusDeliverAdd` 没有行版本，事务内先 `UPDLOCK, ROWLOCK` 锁住该客户的全部地址行，校验后 `UPDATE`，写后回读该客户全部地址行，不符回滚并返回 504。引用检查：桥在运行时从 `INFORMATION_SCHEMA.COLUMNS` 找出所有带 `cAddCode` 列（不分大小写）的基表（`CusDeliverAdd` 自身除外），表有客户列（`cCusCode`）时按「客户 + 旧编码」查，没有客户列时只按旧编码查（保守）；表名和列名只取自 `INFORMATION_SCHEMA`，加方括号引用，值走参数。
- `customer_address_add`：锁 `UPDLOCK, HOLDLOCK, ROWLOCK`；新行只写 `cAddCode`、`cDeliverAdd`、`cDeliverUnit`、`bDefault` 并生成行 GUID（`cCusAddressGUID` 取 `NEWID()`，`id` 自增），英文地址、联系人等其余列留 NULL。
- `customer_invoice_company*`：表 `sa_invoicecustomers` 只有自增列作主键，没有行版本，也没有（客户，开票单位）唯一约束。事务内先 `UPDLOCK` 锁客户行，再锁住该客户的全部开票单位行，判重、核对 `expect`、写入，同事务回读整个客户的开票单位行，不符回滚并返回 504。U8 客户 EAI 的修改会按单据重写整张开票单位表（缺子表时仅保留一条自身默认行并删除其余），所以不经 `archives/update`。
- 锁键：客户专用路由 `arc:customer:<客户编码>`（开票单位取编码第一段）、`arc:write`。
- 写入分类：`(archives, <路由名>)`。

客户端与命令行（命令行完整参数见 [命令行](../../guide/cli.md)）：

| 路由 | Python 客户端 | 命令行 |
| --- | --- | --- |
| `customer_person` | `arc_customer_person(call, code, person, expect=None, idempotency_key=None)` | `arc-customer-person --code C --person P` |
| `customer_fields` | `arc_customer_fields(call, code, fields, expect=None, idempotency_key=None)` | `arc-customer-fields --code C --file edit.json`（文件 `{"fields":{...},"expect":{...}}`） |
| `customer_address` | `arc_customer_address(call, CustomerAddressEdit(code, address, fields, expect), idempotency_key=None)` | `arc-customer-address --code C --address A --file edit.json` |
| `customer_address_add` | `arc_customer_address_add(call, CustomerAddressAdd(code, address, fields), idempotency_key=None)` | `arc-customer-address-add --code C --address A --file add.json`（文件 `{"fields":{...}}`） |
| `customer_address_delete` | `arc_customer_address_delete(call, CustomerAddressDelete(code, address, expect), idempotency_key=None)` | `arc-customer-address-delete --code C --address A --file drop.json`（文件 `{"expect":{...}}`） |
| `customer_invoice_company_add` | `arc_customer_invoice_company_add(call, CustomerInvoiceAdd(code, default, customer_ufts))` | `arc-customer-invoice-company-add --code C:D [--default]` |
| `customer_invoice_company_delete`、`customer_invoice_company` | `arc_customer_invoice_company_delete(call, CustomerInvoiceRow(code, bdefault, customer_ufts))`、`arc_customer_invoice_company(call, CustomerInvoiceRow(...))` | `arc-customer-invoice-company-delete`、`arc-customer-invoice-company`，`--code C:D --expect-bdefault true|false`，可选 `--customer-ufts` |

以上命令均可带 `--dry-run`、`--idempotency-key`，Python 客户端的预演用 `client.dry()`。

</details>

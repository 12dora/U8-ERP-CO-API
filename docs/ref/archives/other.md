---
title: 其他档案
summary: 项目、原因码、自定义项档案、采购类型和销售类型。
types:
archives: project, project_category, reason, user_define, purchase_type, sale_type
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则。项目走受控 SQL，其余经 U8 EAI 写入；自定义项档案的修改例外，走受控 SQL。

## 读取与列表 {#read}

| `archive` | 编码 | `class_code` | `changed_since` | 说明 |
| --- | --- | --- | --- | --- |
| `project` | `<项目大类>:<项目编码>`，例如 `98:01` | 项目分类 `citemccode` | 不支持（400） | 表列名；没有 rowversion；见 [项目](#project) |
| `reason` | 原因码 `cReasonCode`，1 到 10 个字符 | 无 | 支持 | EAI 标签（`code`、`name`、`Reasontype`、`ReasonMemo`），读取走 SQL；登录即可读，不按记录过滤 |
| `user_define` | `<自定义项号>:<档案值>`（`cID` 10、`cValue` 400），例如 `1002:示例值` | 自定义项号 | 支持 | 表列名；`name` 就是档案值 `cValue`，别名、上级值等在 `fields` 里；不受记录级控制 |
| `purchase_type` | `cPTCode`，1 到 2 个字符 | 无 | 支持 | 表列名；按采购类型的记录权限 |
| `sale_type` | `cSTCode`，1 到 2 个字符 | 无 | 支持 | 表列名；按销售类型的记录权限 |

按编码读取一条项目、原因码、自定义项档案、采购类型或销售类型档案。

```op
POST archives/get
archive: project, reason, user_define, purchase_type, sale_type
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project", "code": "98:01"}
```

```json 响应
{"ok": true, "archive": "project", "code": "98:01", "project_class": "98",
 "fields": {"citemcode": "01", "citemname": "示例项目", "bclose": "0", "citemccode": "01"}}
```

按编码排序分页列出项目、原因码、自定义项档案、采购类型或销售类型档案，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: project, reason, user_define, purchase_type, sale_type
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project", "project_class": "98"}
```

```json 响应
{"ok": true, "archive": "project",
 "items": [{"code": "98:01", "name": "示例项目", "class_code": "01", "project_class": "98", "closed": false}]}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。`user_define` 的 `code_prefix` 按整串匹配，例如 `1002:`；`class_code` 是第一段。
- `project` 的 `list` 可选 `project_class` 只列一个大类，省略时列全部大类（超过 100 个大类时 400，请按大类分别列），按整串编码排序翻页，`code_prefix` 也按整串匹配（例如 `98:`）；每项另带 `project_class` 和 `closed`（项目已关闭）。

批量读取同一类项目、原因码、自定义项档案、采购类型或销售类型档案的 1 到 20 条。

```op
POST archives/get_many
archive: project, reason, user_define, purchase_type, sale_type
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "purchase_type", "codes": ["1", "99"]}
```

```json 响应
{"ok": true, "archive": "purchase_type", "items": [{"ok": true, "archive": "purchase_type", "code": "1", "fields": {"cPTName": "示例采购类型"}}, {"code": "99", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 项目 {#project}

项目档案只认项目大类设置里有独立项目表的大类；借用其他档案的大类（如存货核算）用对应的档案读。

- 大类是 1 到 2 位字母数字，项目编码 1 到 60 个字符（`code`、`code_prefix` 整串最长 63）。
- `get` 另带 `project_class`；大类不存在 404「项目大类不存在」。

写入走桥的受控 SQL（U8 没有单个项目的写入组件，EAI 的项目导入只收大类）。功能权限「项目目录」`AS029` 或「项目编辑」`AS029M`，没有 403；不检查项目的记录级数据权限。预演 `rollback`。

### 新增 {#project-create}

新增项目。

```op
POST archives/create
archive: project
```

<!-- archive-fields project -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project", "code": "98:02",
 "fields": {"name": "示例项目乙", "citemccode": "01"}}
```

```json 响应
{"ok": true, "archive": "project", "code": "98:02"}
```

| 字段 | 规则 |
| --- | --- |
| `code` | `<项目大类>:<项目编码>`，编码不能改 |
| `name` | 必填，1 到 255 个字符，不能全是空白 |
| `citemccode` | 必填，所属分类，须是该大类的末级分类 |
| `bclose` | 是否结算，布尔或 0 / 1，新增缺省 0 |

- 不收 `template`。
- 存货核算大类 `ch` 借用存货档案，写入 400 `bad_request`（项目分类同）；其他大类不存在或没有独立项目表 404。编码已存在（按库的排序规则，不分大小写）409「档案编码已存在」。
- 有子表的大类 409「该项目大类有子表，请在 U8 客户端维护（栏目名）」。
- 大类的额外栏目（项目结构 `fitemstructure` 里的主表栏目）按列名写在 `fields` 里，列名与 `get` 返回的一致，可以是中文：
  - 类型按表列：文本按列长；整数、`decimal`、`money` 按该列类型的取值范围和小数位（`money` 4 位）；`float`、`real` 最多 8 位小数、15 位有效数字；整数和定点数按原数字写入，小数最多 28 位、去掉小数点后的整数不超过 `79228162514264337593543950335`（28 位有效数字都可写，29 位的只有不超过该值的可写），超出的 400。要求精确的值必须用字符串传：带小数点或指数的 JSON 数字在接口层按双精度浮点读取（约 15 位有效数字），超出的部分在校验之前已经丢失；日期 `yyyy-MM-dd`，不早于 1900-01-01（`smalldatetime` 不晚于 2079-06-06）；布尔或 0 / 1。提交前在事务里回读，值不一致 409 并回滚。空串清空，列不可空时数值、日期、布尔 400。
  - 大类没有的栏目、固定列和类型不支持的栏目 400。不校验栏目引用的系统档案（栏目来源为系统档案时）。
  - 必填且没有缺省值的栏目新增时必须给，否则 409「项目栏目 x 必填且没有缺省值，请在 fields 里给出」。
- 项目编码不按编码规则校验（编码规则只约束项目分类）。
- 提交后在新连接上回读核对；回读失败或不一致 504 `outcome_unknown`（「已提交」，先 `get` 核对，不要直接重发）。

### 修改 {#project-update}

修改项目，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: project
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project", "code": "98:02",
 "fields": {"bclose": true}}
```

```json 响应
{"ok": true, "archive": "project", "code": "98:02"}
```

- 可改 `name`、`bclose`、`citemccode` 和额外栏目（规则同新增），不能改编码。

### 删除 {#project-delete}

删除项目。

```op
POST archives/delete
archive: project
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project", "code": "98:02"}
```

```json 响应
{"ok": true, "archive": "project", "code": "98:02", "deleted": true}
```

- 只删一个项目，不删大类和分类；同样拒绝有子表的大类。该编码恰好一行（没有 404）。
- 已被引用时 409 `state_mismatch`「项目已被使用（表名），不能删除」。
  - 检查账套库里引用项目的全部表（总账、应收应付、购销存、存货核算、质量、预算等及其历史、备份表）和项目子表。
  - 现金流量项目（大类 `98`）另查现金流量明细和现金流量项目数据来源。
  - 引用表多于 2000 张时不删，返回 500。
- 删除后复查，提交后在新连接上回读；还读得到或回读失败 504 `outcome_unknown`。
- 查完引用到提交之间其他连接新写入的引用查不到；用其他列名引用项目的表（例如对方项目列）不查。

## 项目分类 {#project-category}

`project_category` 是项目大类下的分类（`fitemss<大类>class`）。编码 `<项目大类>:<分类编码>`，分类编码 1 到 22 个字符；可写字段只有 `name`（分类名称，1 到 20 个字符）。

- 读取权限同项目档案（`AS029Q` / `AS029M`），写入权限 `AS029` / `AS029M`；不检查记录级数据权限。预演 `rollback`。
- 写入走桥的受控 SQL：U8 的 EAI 按整个大类导入结构和分类，没有单个分类的修改、删除。
- 分类编码按大类的编码规则（`fitem.crule`，每位数字是一级的长度）分级；长度不符合任何一级 400。
- 列表项另带 `project_class`、`leaf`（末级），`class_code` 是上级分类编码；可选 `project_class` 只列一个大类（省略时列全部大类，超过 100 个大类 400）。没有 rowversion，不支持 `changed_since`。
- 不能新增项目大类。

读取一个项目分类。

```op
POST archives/get
archive: project_category
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project_category", "code": "98:01"}
```

```json 响应
{"ok": true, "archive": "project_category", "code": "98:01", "project_class": "98",
 "fields": {"cItemCcode": "01", "cItemCname": "示例分类", "iItemCgrade": "1", "bItemCend": "1"}}
```

分页列出项目分类。

```op
POST archives/list
archive: project_category
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project_category", "project_class": "98"}
```

```json 响应
{"ok": true, "archive": "project_category",
 "items": [{"code": "98:0101", "name": "示例分类", "class_code": "01", "project_class": "98", "leaf": true}]}
```

新增一个末级分类；上级分类改为非末级。

```op
POST archives/create
archive: project_category
```

<!-- archive-fields project_category -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project_category", "code": "98:0101",
 "fields": {"name": "示例下级"}}
```

```json 响应
{"ok": true, "archive": "project_category", "code": "98:0101"}
```

- 编码已存在 409；上级分类不存在 400；上级是末级且其下已有项目 409（项目只能挂末级分类）。

修改分类名称。

```op
POST archives/update
archive: project_category
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project_category", "code": "98:0101",
 "fields": {"name": "示例下级乙"}}
```

```json 响应
{"ok": true, "archive": "project_category", "code": "98:0101"}
```

删除分类。

```op
POST archives/delete
archive: project_category
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "project_category", "code": "98:0101"}
```

```json 响应
{"ok": true, "archive": "project_category", "code": "98:0101", "deleted": true}
```

- 有下级分类、分类下有项目、或被其他表按分类编码引用时 409 `state_mismatch`。
- 上级没有其他下级后改回末级。

## 原因码 {#reason}

原因码 `reason` 经 U8 EAI 写入（按 `AS` 登录），`get`、`list` 走 SQL。U8 没有为原因码档案设功能 id：读取登录即可，写入由 U8 判断。预演 `validate`。`meta` 的 `field_refs` 把 `creasoncode` 指向 `reason`，`archives/resolve` 可按名称解析原因码。

| 标签 | 说明 |
| --- | --- |
| `code`（顶层 `code`） | 原因码，1 到 10 个字符，不能改，不能放进 `fields` |
| `name` | 1 到 30 个字符，新增必填 |
| `Reasontype` | 所属类型，0 到 255 的整数，新增必填。1 不良品原因、2 让步放行原因、3 采购退货原因、4 销售退货原因、5 变更原因、6 拖欠原因；其他取值按 U8 原因码分类（如预置的 `Refund` 是 15 退款退货）。不良品处理单（QM05 / QM06）表体的 `creasoncode` 要 1 |
| `ReasonMemo` | 说明，最长 240，给空串清空 |

### 新增 {#reason-create}

新增原因码。

```op
POST archives/create
archive: reason
```

<!-- archive-fields reason -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "reason", "code": "R01",
 "fields": {"name": "示例原因", "Reasontype": 1}}
```

```json 响应
{"ok": true, "archive": "reason", "code": "R01"}
```

- 必填 `name`、`Reasontype`。编码已存在 409「档案编码已存在」。

### 修改 {#reason-update}

修改原因码，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: reason
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "reason", "code": "R01",
 "fields": {"ReasonMemo": "示例说明"}}
```

```json 响应
{"ok": true, "archive": "reason", "code": "R01"}
```

- 至少改一个字段，不能改编码。

### 删除 {#reason-delete}

删除原因码。

```op
POST archives/delete
archive: reason
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "reason", "code": "R01"}
```

```json 响应
{"ok": true, "archive": "reason", "code": "R01", "deleted": true}
```

- 被引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」：不良品处理单（表头退货原因、表体不良原因）、检验单（不良原因、退货原因）、报检单（退货原因）、发货单、销售发票、退货申请单、销售结算。生产、车间单据的原因列不查；U8 自己拒绝时 409 `u8_rejected`。

## 自定义项档案 {#user-define}

自定义项档案 `user_define` 的编码是 `<自定义项号>:<档案值>`（10、400）。新增、删除走 EAI；U8 的 EAI 不提供修改，修改走受控 SQL。不收 `template`。功能权限（没有 403）：新增 `AS025A`，修改 `AS025`，删除 `AS025D`。

### 新增 {#user-define-create}

新增自定义项档案。

```op
POST archives/create
archive: user_define
```

<!-- archive-fields user_define -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "user_define", "code": "1002:示例值",
 "fields": {"alias": "SL"}}
```

```json 响应
{"ok": true, "archive": "user_define", "code": "1002:示例值"}
```

- 自定义项号必须在自定义项设置里、设为「需要建档」、不取自其他档案；档案值不超过使用长度（按字符计；定长时必须等长），否则 400。`fields` 里给 `id`、`value` 400。
- 没有必填标签（名称就是档案值）。

### 修改 {#user-define-update}

修改自定义项档案，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: user_define
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "user_define", "code": "1002:示例值",
 "fields": {"alias": "SL2", "barcode": ""}}
```

```json 响应
{"ok": true, "archive": "user_define", "code": "1002:示例值"}
```

- `fields` 只收 `alias`（最长 20）、`barcode`（最长 30），传空串清为 NULL；编码两段不能改。
- 同一自定义项下代码 `alias`、条码 `barcode` 不能与别的档案值重复（U8 自己的唯一性规则），重复 409 `state_mismatch`「代码已被档案值 x 使用」（条码同）。预演 `rollback`。

### 删除 {#user-define-delete}

删除自定义项档案。

```op
POST archives/delete
archive: user_define
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "user_define", "code": "1002:示例值"}
```

```json 响应
{"ok": true, "archive": "user_define", "code": "1002:示例值", "deleted": true}
```

## 采购类型与销售类型 {#purchase-sale-type}

采购类型、销售类型的编码最长 2，经 U8 EAI 写入。功能权限不查，由 U8 判断。

| 项 | 采购类型 `purchase_type` | 销售类型 `sale_type` |
| --- | --- | --- |
| 类别标签 `rstype_code` | 入库类别 | 出库类别 |
| `bdefau`、`bpfdefault` 缺省 | 都缺省 0 | `bdefau` 缺省 0 |
| 删除时查的引用 | 采购订单、到货单、采购发票、采购入库单、请购单、委外订单 | 销售订单、发货单、销售发票、销售出库单、报价单 |

### 新增 {#purchase-sale-type-create}

新增采购类型、销售类型。

```op
POST archives/create
archive: purchase_type, sale_type
```

<!-- archive-fields purchase_type -->

<!-- archive-fields sale_type -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "sale_type", "code": "9",
 "fields": {"name": "示例销售类型", "rstype_code": "1"}}
```

```json 响应
{"ok": true, "archive": "sale_type", "code": "9"}
```

- 必填 `name`。`rstype_code` 新增时给了或修改时改了，必须是存在的末级收发类别（400）。
- 档案设置把入库 / 出库类别设为必输时，不给 `rstype_code` 由 U8 拒绝（如「入库类别不可为空！」），409 `u8_rejected` 加「（U8 档案设置为必输）」。
- `bdefau` 置 1 时 U8 把其他类型的默认标志清成 0；之后删掉这个类型，原默认不会恢复，需要把原类型改回 `bdefau=1`。

### 修改 {#purchase-sale-type-update}

修改采购类型、销售类型，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: purchase_type, sale_type
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "sale_type", "code": "9",
 "fields": {"name": "示例销售类型乙"}}
```

```json 响应
{"ok": true, "archive": "sale_type", "code": "9"}
```

- 至少改一个字段，不能改编码。

### 删除 {#purchase-sale-type-delete}

删除采购类型、销售类型。

```op
POST archives/delete
archive: purchase_type, sale_type
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "sale_type", "code": "9"}
```

```json 响应
{"ok": true, "archive": "sale_type", "code": "9", "deleted": true}
```

- 被引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」，引用见上表。U8 自己还会拒绝更多引用（409 `u8_rejected`）。

<details markdown="1"><summary>U8 实现</summary>

- EAI 对照文件与根标签：原因码 `ReasonXmlRs.xml`（`reason`，表 `Reason`，修改发整条记录 `proc=edit`，当前值打底再叠 `fields`，删除只带 `code`）；自定义项档案 `DefineXmlRs.xml`（`define`，表 `UserDefine`，编码发送时拆成 `id`、`value`）；采购类型 `PurchaseTypeXmlRs.xml`（`purchasetype`，表 `PurchaseType`）；销售类型 `SaleTypeXmlRs.xml`（`saletype`，表 `SaleType`）。其余 EAI 修改发整条记录（`proc=diffedit`）。
- 项目的大类取自 `fitem`，只认 `ctable` 恰好是 `fitemss<大类>` 且表存在的大类；标准栏目是 `I_id`、`citemcode`、`citemname`、`bclose`、`citemccode`、`iotherused`，项目表不能有其他非空无缺省值的列。
- 项目：桥在一个事务里锁住大类、所属分类和编码，再插入或更新，提交后在新连接上回读核对。删除：事务里锁住大类，排他锁确认该编码恰好一行，再查引用，删除后在同一事务里复查。引用表是同时有项目编码列（`citemcode`、`citem_id`、`citemid`）和项目大类列（`citem_class`、`citemclass`）的表，从数据库目录现取，U8 临时表 `UFTmpTable*`、`TMPUF_*` 除外。大类 `98` 另查不带大类列的引用：列名为 `cCashItem` 的列（`GL_CashTable` 等）和 `GL_CashItemDataSource.cItemCode`，按项目编码查。
- 自定义项档案的修改是受控 SQL：一个事务里 `UPDLOCK, HOLDLOCK` 数出该编码的行（0 行 404），只 `UPDATE` 调用方给的非主键列，事务内读回核对、提交后新连接再读回核对，不符 504 `outcome_unknown`。

</details>

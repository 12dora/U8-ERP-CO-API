---
title: 固定资产与设备
summary: 固定资产卡片的读取、新增、修改、撤销，设备台账，以及固定资产变动单。
types:
archives: fa_card, equipment
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则。固定资产卡片可读、新增、修改名称等 12 项可直改字段、撤销本期新增；设备台账只读和新增；变动单用 `fa/changes/create`。固定资产的结账、计提折旧、变动单删除、资产减少不在 API 里，在 U8 客户端做。

账套任一年度的会计期间不是自然月时，固定资产卡片和变动单的写入返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。

写入策略里卡片的新增、修改、撤销归 `fa_card` 类（`create`、`update`、`delete`），变动单归 `(fa_card, fa_change)`，均不归 `archives`；放行 `archives` 不连带放行。设备台账归 `archives`。

## 读取与列表 {#read}

| `archive` | 编码 | `changed_since` | 说明 |
| --- | --- | --- | --- |
| `fa_card` | 卡片编号，1 到 20 个字符 | 不支持（400） | 见下；列表项没有 `class_code`，项里有 `type_code`；`ufts`、`watermark` 为 `null` |
| `equipment` | 设备编码，1 到 30 个字符 | 支持（列名 `ufts`） | 表列名；列表 `name` 是设备名称，支持 `code_prefix`、`name_like`、`after`、`changed_since`、`keys_only`；读取权限 `EQ0020201` |

### 读取固定资产卡片 {#fa-card-get}

按编码读取一条固定资产卡片、设备台账。

```op
POST archives/get
archive: fa_card, equipment
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "fa_card", "code": "000001"}
```

```json 响应
{"ok": true, "archive": "fa_card", "code": "000001", "fiscal_year": 2026, "as_of": "2026-09-30", "depr_period": 9,
 "fields": {"code": "000001", "name": "示例设备", "asset_num": "A0001", "spec": "X1",
            "type_code": "01", "type_name": "示例类别", "status_code": "1", "status": "在用",
            "origin_code": "1", "origin": "直接购入", "depreciation_method_code": "1", "depreciation_method": "平均年限法",
            "start_date": "2025-01-01", "entry_date": "2025-01-05", "useful_life_months": 60, "used_months": 20,
            "original_value": 10000.0, "accumulated_depreciation": 3000.0, "impairment": 0.0, "net_value": 7000.0,
            "net_salvage": 500.0, "disposed": false, "location": "示例车间",
            "depts": [{"code": "D901", "name": "示例部门", "ratio": 1}]}}
```

按编码排序分页列出固定资产卡片、设备台账，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: fa_card, equipment
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "fa_card", "type_code": "01", "limit": 2}
```

```json 响应
{"ok": true, "archive": "fa_card", "fiscal_year": 2026, "as_of": "2026-09-30", "depr_period": 9,
 "items": [{"code": "000001", "name": "示例设备", "asset_num": "A0001", "type_code": "01", "type_name": "示例类别",
            "status_code": "1", "status": "在用", "start_date": "2025-01-01", "useful_life_months": 60,
            "original_value": 10000.0, "accumulated_depreciation": 3000.0, "net_value": 7000.0, "disposed": false,
            "depts": [{"code": "D901", "name": "示例部门", "ratio": 1}]}]}
```

- `fa_card` 的 `get` 的 `fields` 与 `list` 的每一项（示例中只列部分键）相同，不是表列名，金额保留两位小数：

| 键 | 含义 |
| --- | --- |
| `code`、`name`、`asset_num`、`spec` | 卡片编号、资产名称、资产编号、规格型号 |
| `type_code`、`type_name` | 资产类别 |
| `status_code`、`status` | 使用状况 |
| `origin_code`、`origin` | 增加方式 |
| `depreciation_method_code`、`depreciation_method` | 折旧方法 |
| `start_date`、`entry_date` | 开始使用日期、录入日期 |
| `useful_life_months`、`used_months` | 使用年限（月）、已使用月份 |
| `original_value`、`accumulated_depreciation`、`impairment` | 原值、累计折旧、减值准备 |
| `net_value`、`net_salvage` | 净值（= 原值 − 累计折旧 − 减值准备）、净残值 |
| `disposed`、`disposed_date`、`disposal_code`、`disposal_way` | 已减少、减少日期、减少方式 |
| `keeper`、`location` | 保管人、存放地点 |
| `series_num`、`commodity_code`、`vendor_code`、`pur_date` | 序列号、商品编码、供应商编码、采购日期 |
| `build_area`、`build_num`、`machin_num`、`machin_w` | 建筑面积、间（座）数、电机数量、电机功率 |
| `depts` | 使用部门 `[{"code", "name", "ratio"}]`，单部门卡片 `ratio` 是 1 |

- `list` 按卡片编号排序，缺省只列在役卡片，`include_disposed: true` 连已减少的一起列；`type_code`（1 到 20 个字符）按类别编码前缀匹配，含下级类别；`dept_code`（1 到 12 个字符）是使用部门之一；`name_like` 按资产名称匹配。`get` 对已减少的卡片正常返回（`disposed` 为 `true`）。
- 读取口径：U8 每次变动、减少都新增一个卡片版本。桥取截至日（登录日期所在月的月末）当时的版本，即录入、变动、减少日期均不晚于截至日的最后一个版本，同 U8 卡片查询；截至日尚未录入的卡片 404。响应另带 `fiscal_year`、`as_of`（截至日）和 `depr_period`（所取的已计提期间，本年尚未计提为 `null`）。
- 累计折旧取登录年度「已计提期间」期末的累计值（已计提期间是该年度不晚于登录月份的最大计提期间）；本年尚未计提时取年初数（本年录入的卡片取录入时的累计折旧）；已减少的卡片取减少时的累计折旧；登录年度固定资产尚未建账时为 `null`。
- 会计期间不是自然月的账套的读取结果、多部门卡片 `ratio` 的口径未在 U8 V18.0 上验证。
- 读取功能权限 `FA1501`（卡片管理「打开」）或 `FA1505`（「修改」）。部门开了数据权限控制时按使用部门：全部版本的全部使用部门都在授权内才给（同固定资产报表），`list` 过滤越权卡片，`get`、`get_many` 403；不按类别过滤。

批量读取同一类固定资产卡片、设备台账的 1 到 20 条。

```op
POST archives/get_many
archive: fa_card, equipment
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "equipment", "codes": ["E0001", "E0009"]}
```

```json 响应
{"ok": true, "archive": "equipment", "items": [{"ok": true, "archive": "equipment", "code": "E0001", "fields": {"name": "示例设备"}}, {"code": "E0009", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 固定资产卡片 {#fa-card}

卡片新增、修改可直改项与撤销本期新增均通过受控 SQL 在单事务内执行，写入后于事务内回读核对（新增与撤销另核对汇总表 `fa_Total`，不一致则回滚），提交后再于新连接上回读确认。

- 提交后回读不一致或确认失败返回 504 `outcome_unknown`。
- 功能权限：新增 `FA1502`、撤销 `FA1506`、修改 `FA1505`（互不连带），另按使用部门核对数据权限（403）。
- 预演：新增、修改、撤销均为 `rollback`。

新增、撤销的期间检查：账套须已启用固定资产，登录日期须位于固定资产当前期间，且该期间固定资产未结账，否则返回 409 `state_mismatch`。

### 新增 {#fa-card-create}

新增一张原始卡片。

```op
POST archives/create
archive: fa_card
```

<!-- archive-fields fa_card -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "fa_card", "code": "A0001",
 "fields": {"name": "示例设备", "type_code": "01", "original_value": 10000, "start_date": "2025-01-01",
            "origin_code": "1", "status_code": "1", "depreciation_method_code": "1", "dept_code": "D901"}}
```

```json 响应
{"ok": true, "archive": "fa_card", "code": "000001", "asset_num": "A0001", "card_id": 1}
```

- `code` 是**资产编号**（`fa_Cards.sAssetNum`，1 到 20 个字符，已存在 409），不是卡片编号；卡片编号按账套选项 `bAutoFillNumber`、`iCardNumLen`、`sBeginCardNum` 分配。响应的 `code` 是新卡片的卡片编号（之后 `get`、`delete` 使用该编号），`asset_num` 是资产编号，`card_id` 是 U8 卡片内部编号。
- 数字字段可以是 JSON 数字或数字字符串。`code` 之外的取值约束：

| 字段 | 约束 |
| --- | --- |
| `name` | 最长 50 |
| `original_value` | 保留两位小数后须大于 0，不超过 1e12 |
| `start_date` | 须早于固定资产当前期间的第一天（新增的是原始卡片） |
| `type_code`、`origin_code`、`status_code`、`dept_code` | 须为末级；`origin_code` 须为增加方式；`dept_code` 仅支持单部门（比例 1） |
| `depreciation_method_code` | 须存在；不支持工作量法（`bNeedWorkInfo = 1` 返回 400） |
| `useful_life_months` | 0 到 11988 的整数；留空取资产类别默认值；计提折旧资产须大于 0 |
| `used_months` | 0 到 11988 的整数，且不超过当前期间与开始使用期间之差减 1；留空为 0 |
| `impairment` | 仅支持 0 或留空（非 0 返回 409，请在 U8 客户端处理） |
| `accumulated_depreciation` | 不小于 0，不超过 1e12，且不超过原值减净残值 |
| `net_salvage`、`net_salvage_rate` | `net_salvage` 不小于 0 且不超过原值，`net_salvage_rate` 满足 0 ≤ x < 1；仅传其一时自动换算另一项，两者皆留空时取资产类别默认净残值率，两者同传时须一致 |
| `spec`、`location` | 最长 50 |
| `keeper` | 最长 20；非空时须是人员档案里的编码或姓名 |
| `currency` | 仅收本位币名称，留空取本位币 |
- 不收 `template`（400）。编码不存在或不是末级返回 400。账套启用按资金来源或按项目计提折旧，或卡片编号方式非纯数字流水号时返回 409 `state_mismatch`。

### 修改 {#fa-card-update}

修改卡片的 12 项可直改字段（对应 U8 `fa_Items.bEdit=1`）。

```op
POST archives/update
archive: fa_card
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "fa_card", "code": "000001",
 "fields": {"location": "示例车间二", "build_area": "1234.5678"}, "expect": {"location": "示例车间"}}
```

```json 响应
{"ok": true, "archive": "fa_card", "code": "000001",
 "fields": {"location": "示例车间二", "build_area": "1234.5678"}, "previous": {"location": "示例车间", "build_area": ""}}
```

- `code` 是卡片编号。`fields` 只收下表 12 个字段；其他字段（`original_value`、`status_code`、`depreciation_method_code`、`dept_code` 等）400「固定资产卡片不能直接修改：原值、使用状况等的变化请做变动单（`fa/changes/create`）」，字段路径是 `fields.<名>`。

| 字段 | 类型与限制 | 空串 |
| --- | --- | --- |
| `name` | 文本，最长 255 | 不允许 |
| `spec` | 文本，最长 255 | 清空 |
| `location` | 文本，最长 50 | 清空 |
| `keeper` | 文本，最长 20；非空时须是人员档案里的编码或姓名 | 清空 |
| `series_num` | 文本，最长 400（序列号） | 清空 |
| `commodity_code` | 文本，最长 400（商品编码） | 清空 |
| `vendor_code` | 编码，最长 20（供应商编码；非空时须存在于 `Vendor`） | 清空 |
| `pur_date` | 日期 `yyyy-MM-dd`（采购日期，年份不早于 1900） | 清空 |
| `build_area` | 非负小数，输入最长 20 个字符，按 6 位小数规整（建筑面积） | 清空 |
| `build_num` | 非负整数，最多 9 位（间（座）数，`fa_Cards.lBuildNum` 为 `int`） | 清空 |
| `machin_num` | 非负整数，最多 5 位（电机数量，`fa_Cards.lMachinNum` 为 `int`） | 清空 |
| `machin_w` | 非负小数，输入最长 20 个字符，按 6 位小数规整（电机功率） | 清空 |

- `expect`（可选，建议带）：键必须是 `fields` 里的字段，值是修改前的值（当前为空写空串；数值字段按十进制数值比较）。卡片表没有行版本，`expect` 是并发修改的核对依据；与当前值不符 409 `state_mismatch`，`error.detail.current` 给当前值。
- 响应的 `fields` 是写入后的值，`previous` 是修改前的值（空值是空串）；将 `previous` 作为下一次 `update` 的 `fields` 即可撤销。值没有变化时不写库，返回 200。
- 登录日期不必在固定资产当前期间内。
- 不新增版本、不产生变动单，卡片的全部版本行一起改；变动单、盘点单、年终备份里的历史快照不改。
- `keeper` 按请求文本原样写入，校验时接受人员档案中的编码或姓名。
- 设备台账单独保存名称、地点，不随卡片同步。

| 状态码 | 条件 |
| --- | --- |
| 404 | 卡片不存在 |
| 403 | 没有 `FA1505`，或没有卡片使用部门的数据权限 |
| 409 `state_mismatch` | 卡片已减少；各版本的这些字段不一致；U8 里有人正在编辑该卡片；`expect` 不符 |
| 409 `period_closed` | 固定资产当前期间已结账 |
| 400 | 字段格式或范围不符；保管人、供应商不存在 |

### 撤销本期新增 {#fa-card-delete}

撤销本期新增的卡片（不是资产减少）。

```op
POST archives/delete
archive: fa_card
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "fa_card", "code": "000001"}
```

```json 响应
{"ok": true, "archive": "fa_card", "code": "000001", "deleted": true}
```

- `code` 是卡片编号；不存在返回 404。
- 仅可撤销满足全部条件的卡片，否则返回 409 `state_mismatch`：当前期间录入；单部门、单版本（无变动单、减少、制单、设备台账关联、工作量、资金来源、项目分配、存货关联、附属设备、附件、评估、拆卡、盘点、附表记录及减值准备）；本期未计提折旧；无人正在 U8 客户端编辑；资产编号不与其他卡片重复。
- 资产减少、变动单删除不在 API 里，在 U8 客户端做。

## 设备台账 {#equipment}

设备台账 `equipment` 仅支持新增，采用受控 SQL 写入 `EQ_EQData`（预演模式 `rollback`）。修改返回 400，删除返回 400，请在 U8 客户端处理。

### 新增 {#equipment-create}

新增设备台账。

```op
POST archives/create
archive: equipment
```

<!-- archive-fields equipment -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "equipment", "code": "E0001",
 "fields": {"name": "示例设备", "ceqtypecode": "01", "cstacode": "01", "cdepcode": "D901", "cmemo": "示例备注"}}
```

```json 响应
{"ok": true, "archive": "equipment", "code": "E0001"}
```

- `fields` 必填 `name`，写入时须提供已审核的设备类别 `ceqtypecode` 与设备状态 `cstacode`（未提供或不存在返回 409），部门 `cdepcode`、供应商 `cvencode`、ABC 分类 `cabccode`、上级设备 `csupeqcode`、安装位置 `cpcode`、固定资产编号 `cassetnum` 传入时逐项校验存在性（固定资产编号须唯一对应一张卡片，多于一张返回 409，并带出当前版本的 `cAssetName`、`cCardNum`）。制单人（登录操作员姓名）和日期（登录日期）由接口填写。
- 功能权限「设备台账增加」`EQ0020208`，无权限返回 403 `no_permission`。
- 不支持 `template`（400）。编码已存在返回 409。

## 固定资产变动单 {#changes-create}

为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」）：U8 在卡片上生成新版本，记录变动前后的值。

```op
POST fa/changes/create
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "card": "000001", "change_type": 1,
 "value": "1000.00", "reason": "示例变动原因"}
```

```json 响应
{"ok": true, "card": "000001", "asset_no": "A0001", "change_no": "0000000001", "change_type": 1, "period": 9, "version": 2}
```

参数约束（补充上面的参数表）：

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `card` / `asset_no` | 二选一 | 卡片编号 / 资产编号，按卡片当前版本变动。U8 只按资产编号定位变动单：卡片的资产编号为空或同时被其他卡片使用时 409，请在 U8 客户端处理（给 `card` 同样要查） |
| `change_type` | 是 | U8 的变动类型 1 到 13；办理的类型见下表，其余 409 |
| `value` | 是 | 变动内容（文本），含义和格式随 `change_type`，见下表；金额最多 2 位小数 |
| `reason` | 是 | 变动原因，最多 200 个字符 |
| `site_after`、`handler`、`currency`、`exchange_rate` | 否 | 变动后存放地点（50）、经手人（20，缺省登录操作员）、币种名称（8，缺省本位币）、汇率（缺省 1，要同时给 `currency`） |
| `work_total`、`work_unit`、`work_done` | 见说明 | 只用于折旧方法调整（7）改为按工作量计提的方法：`work_total` 工作总量（数字或数字文本，大于 0）、`work_unit` 工作量单位（最多 10 个字符）必填，`work_done` 累计工作量（不小于 0）缺省 0。数值整数最多 12 位、最多 2 位小数。其余情况给了 400 |

办理的变动类型：

| `change_type` | 名称 | `value` 的含义和格式 | 改变的值 |
| --- | --- | --- | --- |
| 1 | 原值增加 | 增加的金额，大于 0 | `original_value` |
| 2 | 原值减少 | 减少的金额，大于 0 | `original_value` |
| 4 | 使用状况调整 | 变动后的使用状况编码（末级） | `status_code` |
| 5 | 累计折旧调整 | 变动后的累计折旧（不是增减额），不小于 0；是否超过上限由 U8 判断，与现值相同 U8 仍会生成变动单 | `accumulated_depreciation` |
| 6 | 使用年限调整 | 变动后的使用年限（月），1 到 999 的整数 | `useful_life_months` |
| 7 | 折旧方法调整 | 变动后的折旧方法编码；改为工作量法时另给 `work_total`、`work_unit`（`work_done`） | `depreciation_method_code` |
| 8 | 工作总量调整 | 变动后的工作总量，大于 0；工作量单位、累计工作量沿用卡片现值 | 工作总量 |
| 9 | 净残值调整 | 变动后的净残值金额（不是净残值率），不小于 0；U8 按它换算净残值率 | `net_salvage` |
| 10 | 类别调整 | 变动后的资产类别编码（末级） | `type_code` |
| 11 | 计提减值准备 | 计提的金额，大于 0；记在减值准备上，不改原值 | `impairment` |

**3 部门转移、12 转回减值准备、13 减值准备期初一律 409 `state_mismatch`「该变动类型暂不支持经接口办理，请在 U8 客户端操作」**（先于登录和其他字段校验）；14 增值税调整及其他数字 400。另见[限制](../../limitations.md)。

规则：

| 场景 | 结果 |
| --- | --- |
| 编码类（4、7、10） | 最多 20 个字符，只含数字、字母、下划线、点和连字符；不存在或不是末级 400 `bad_request`（`field` 为 `value`）；格式不符合类型的 `value` 在登录前 400 |
| 4、6、7、8、10 的 `value` 与卡片现值相同 | 409 `state_mismatch`「变动后内容与变动前相同」；这项检查、编码核对和工作量检查在调用 U8 之前做，预演同样返回 |
| 折旧方法调整（7） | 改为按工作量计提的方法（如工作量法）时缺 `work_total` 或 `work_unit` 400（`field` 为缺的字段），改为其他方法时给了 `work_*` 400；卡片当前的方法按工作量计提时 409 `state_mismatch`「卡片当前的折旧方法按工作量计提，改为其他折旧方法请在 U8 客户端处理」；其余规则（如不计提折旧的资产）由 U8 判断，拒绝时 409 `u8_rejected` |
| 工作总量调整（8） | 卡片当前的方法不按工作量计提时 409 `state_mismatch`「该资产的折旧方法不按工作量计提，不能调整工作总量」；不收 `work_*`（400）；整数位超出账套设置时 U8 拒绝（「变动后工作总量整数位超长」，409 `u8_rejected`） |
| 累计折旧调整（5）、净残值调整（9） | 接口只校验 `value` 的格式，其余由 U8 判断，见下 |
| 使用部门、资金来源比例 | 沿用卡片当前版本 |
| 连续变动 | 同一张卡片同一期间可以连续做多张变动单（含同类型）；原值减少可以冲回原值增加；类别调整（10）U8 一次生成两个卡片版本 |
| 变动日期和期间 | 取固定资产当前期间，见下 |

累计折旧调整、净残值调整：

- 金额上限和「与变动前相同」由 U8 判断，拒绝时 409 `u8_rejected` 带 U8 原文（如「变动后内容不应和变动前内容相同!」）。
- 净残值按换算出的净残值率比较，率不变即视为相同。
- 累计折旧给与现值相同的值时 U8 不拒绝，仍生成一张变动单。
- 这两项的预演不返回 U8 的结论。

变动日期：

- 请求的 `date` 在当前期间内时用 `date`，在期间之外时取期间的第一天或最后一天。
- 每张变动单成功后固定资产的可写日期前移到变动日期；更早的变动日期被 U8 拒绝（「变动日期必须在本账套最新会计期间内！」），`date` 须在可写日期当天或之后。

响应 `{ok, card, asset_no, change_no, change_type, period, version}`：`change_no` 是新变动单号，`version` 是卡片新版本号。

- 变动前后的值用 `reports/fa_changes` 查（`before_value`、`after_value`；净残值调整记的是净残值率）。
- 调用后在新连接上回读新变动单和新版本，回读不到 504 `outcome_unknown`：先用 `reports/fa_changes` 核对，请勿直接重发。

| 状态码 | 含义 |
| --- | --- |
| 404 `not_found` | 卡片不存在 |
| 409 `period_closed` | 固定资产当前期间已结账 |
| 409 `state_mismatch` | 变动类型暂不支持。<br>变动后内容与变动前相同（4、6、7、8、10）。<br>卡片当前按工作量计提时调整折旧方法；卡片不按工作量计提时调整工作总量。<br>卡片已减少。<br>卡片是固定资产当前期间新增的（「本期新增的资产请直接修改卡片」，U8 不允许对当月原始录入或新增的资产做变动业务）。<br>卡片的资产编号为空或同时被其他卡片使用。<br>读不到固定资产当前期间 |
| 409 `u8_rejected` | U8 在组件里拒绝（原文带回） |
| 504 `outcome_unknown` | 回读不到新变动单 |

- 没有撤销：U8 的 EAI 不提供变动单删除。**删除变动单（`FA1606`）在 U8 客户端做**；计提减值准备（11）没有可用的转回（12 暂不支持），要撤销同样在客户端删除这张变动单；资产减少同样在客户端。
- 功能权限 `FA1602`（变动单增加，与卡片新增 `FA1502` 独立）；数据权限：卡片全部版本的全部使用部门都在授权内（403）。
- 写入策略归 `(fa_card, fa_change)`：放行卡片新增、撤销不连带放行本路由。只读账套 403 `account_read_only`，可用只读例外的 `open` 写 `fa/changes/create` 开放。
- 支持幂等键和预演（`validate`：校验卡片、期间和变动内容后停在 U8 组件之前，结果在 `detail.fa_change`）。
- 带工作量信息时（7 改为工作量法、8），预演的 `detail.fa_change` 另有 `work_total`、`work_unit`、`work_done`。

<details markdown="1"><summary>U8 实现</summary>

- 卡片新增与撤销：U8 客户端的卡片保存与删除位于界面程序 `GDZC/GdzcSql.dll`，无独立无界面组件，接口采用受控 SQL（单事务内锁定 `fa_Objects` 计数器并持锁复核固定资产当前期间与结账标志，写入或删除 `fa_Cards`、`fa_DeptScale`、`fa_Cards_Detail`、`fa_DeprTransactions`、`fa_DeprTransactions_Detail`、`fa_ItemsManual`，更新 `fa_Total` 与基础档案引用计数，事务内回读并与 `fa_Total` 对账，预演回滚，提交后在新连接上回读确认）。表：`fa_Cards`（卡片，每次变动、减少新增一个版本）。
- 卡片修改：U8 的 EAI 不提供卡片修改（`proc=edit` 回 710），接口采用受控 SQL：单事务内 `UPDLOCK, HOLDLOCK` 锁定该卡片的全部版本行并持锁复核当前期间未结账，仅写请求列出的可直改列，写后事务内回读并核对其余列未变，预演回滚，提交后在新连接上回读确认（不符返回 504 `outcome_unknown`）。U8 自身的批量修改也按卡片编号写全部版本。
- 设备台账新增走受控 SQL（表 `EQ_EQData`）：同一事务内对编码加 `UPDLOCK, HOLDLOCK`，对引用的设备类别、设备状态、部门、供应商、ABC 分类、上级设备、安装位置及固定资产卡片加 `HOLDLOCK`（资产编号须唯一对应一张卡片，取 `sCardID` 最大的当前版本），补齐默认列并在事务内与提交后新连接各回读一次，预演模式为 `rollback`。
- 变动单经 U8 官方 EAI 组件 `EAIFaCards.clsFaVouchers.Transact` 直接调用（分发器 `ProcessEx` 对变动单不可用），由 U8 自行提交；变动类型 1 到 13 对应的表和列：`fa_Cards`（`original_value` 等）、`fa_Status.sID`（使用状况）、`fa_Depreciations.sID`（折旧方法，`bNeedWorkInfo=1` 为按工作量计提）、`fa_AssetTypes.sNum`（类别）、`fa_Cards.dblCanWork`（工作总量）、`fa_Vouchers.sNum`（变动单号）、`fa_Cards.lOptID`（卡片版本号）。工作总量调整的报文：工作总量取 `value`，工作量单位取卡片的 `sWorkUnit`，累计工作量取卡片现有的累计工作量（`fa_WorkLoad` 当前年度 `iyear` 行的 `dblWorkT<固定资产当前期间>`，没有为 0），只改总量。EAI `proc=delete` 对变动单回 710「固定资产模块暂不提供delete功能」。
- 锁键：卡片 `arc:fa_card:<编码>`。

</details>

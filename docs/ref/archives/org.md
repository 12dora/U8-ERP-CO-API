---
title: 部门、人员与操作员
summary: 部门、人员、U8 操作员和角色，以及人员设置业务员、人员对应操作员。
types:
archives: department, person, operator, role
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则。部门、人员经 U8 EAI 写入；U8 操作员和角色只读，只列本账套有授权的。

人员档案另有两条专用写入路由：设置或取消业务员、对应操作员。它们默认不随 `archives/update` 放行，只读账套上 403 `account_read_only`；业务员可用只读例外的 `open` 开放，对应操作员不能开放，见 [写入策略](overview.md#write-policy)。

## 读取与列表 {#read}

| `archive` | 编码 | `class_code` | `changed_since` | 说明 |
| --- | --- | --- | --- | --- |
| `department` | 部门编码 | 无 | 支持 | EAI 标签；整行另有 `end_date`、`disabled` |
| `person` | 人员编码 | 所属部门 | 支持 | EAI 标签；整行另有 `end_date`、`disabled` |
| `operator` | U8 操作员编码 `cUser_Id`，1 到 20 个字符 | 无 | 不支持（400） | 见 [操作员与角色](#operator-role) |
| `role` | 角色编码 `cGroup_Id`，1 到 20 个字符 | 无 | 不支持（400） | 见 [操作员与角色](#operator-role) |

按编码读取一条部门、人员、操作员或角色档案。

```op
POST archives/get
archive: department, person, operator, role
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "person", "code": "P901"}
```

```json 响应
{"ok": true, "archive": "person", "code": "P901", "fields": {"name": "示例人员", "cdept_num": "D901"}}
```

- 人员的银行账号、联系方式、证件号等标签也会返回，按需给调用方授只读权限。

按编码排序分页列出部门、人员、操作员或角色档案，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: department, person, operator, role
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "limit": 2}
```

```json 响应
{"ok": true, "archive": "department",
 "items": [{"code": "D901", "name": "示例部门", "ufts": "1234567"}],
 "watermark": "1234567"}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。`operator`、`role` 的 `ufts`、`watermark` 为 `null`，整轮重读。

批量读取同一类部门、人员、操作员或角色档案的 1 到 20 条。

```op
POST archives/get_many
archive: department, person, operator, role
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "codes": ["D901", "D999"]}
```

```json 响应
{"ok": true, "archive": "department", "items": [{"ok": true, "archive": "department", "code": "D901", "fields": {"name": "示例部门"}}, {"code": "D999", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 部门 {#department}

部门经 U8 EAI 写入，规则同 [通用操作](overview.md#create)。

### 新增 {#department-create}

新增部门。

```op
POST archives/create
archive: department
```

<!-- archive-fields department -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901",
 "fields": {"name": "示例部门"}}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901"}
```

- 必须有 `name`。编码已存在 409「档案编码已存在」。

### 修改 {#department-update}

修改部门，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: department
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D901",
 "fields": {"name": "示例部门乙"}}
```

```json 响应
{"ok": true, "archive": "department", "code": "D901"}
```

- 至少改一个字段，不能改编码。

### 删除 {#department-delete}

删除部门。

```op
POST archives/delete
archive: department
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "department", "code": "D902"}
```

```json 响应
{"ok": true, "archive": "department", "code": "D902", "deleted": true}
```

- 已被引用的部门由 U8 拒绝，409 `u8_rejected`。

## 人员 {#person}

人员经 U8 EAI 写入。设为业务员、对应操作员用下面两条专用路由，不要用通用修改。

### 新增 {#person-create}

新增人员。

```op
POST archives/create
archive: person
```

<!-- archive-fields person -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "person", "code": "P901",
 "fields": {"name": "示例人员", "cdept_num": "D901"}}
```

```json 响应
{"ok": true, "archive": "person", "code": "P901"}
```

- 必须有 `name`；`cdept_num` 是所属部门编码。编码已存在 409「档案编码已存在」。

### 修改 {#person-update}

修改人员，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: person
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "person", "code": "P901",
 "fields": {"name": "示例人员乙"}}
```

```json 响应
{"ok": true, "archive": "person", "code": "P901"}
```

- 至少改一个字段，不能改编码。

### 删除 {#person-delete}

删除人员。

```op
POST archives/delete
archive: person
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "person", "code": "P902"}
```

```json 响应
{"ok": true, "archive": "person", "code": "P902", "deleted": true}
```

- 已被单据、辅助核算等引用的人员由 U8 拒绝，409 `u8_rejected`。

## 操作员与角色 {#operator-role}

`operator`（U8 操作员）、`role`（角色）只读，数据在 U8 系统库。只列本账套有授权的：操作员本人或所属角色在本账套、请求年度或年度库启用年度有任一授权；角色本身有这样的授权。系统管理员（`admin`）不列；不在范围内的编码 `get` 404。

只有请求年度的账套主管能读，否则 403 `no_permission`。`get` 的 `fields` 与 `list` 的每一项相同；`name_like` 按姓名或角色名称匹配；口令、口令日期、邮箱、手机、系统用户名等列不读。

| 档案 | `fields` |
| --- | --- |
| `operator` | `code`、`name`、`dept`（操作员档案上的所属部门，文本原样）、`state`（0 正常、1 停用）、`disabled`（`state` 不是 0）、`roles`（所属角色编码，只含本账套有授权的角色）、`person_code`、`person_name`（关联的人员，与登录对象、审批任务的人员是同一编码；没有关联为 `null`） |
| `role` | `code`、`name`、`members`（成员操作员编码，系统管理员除外） |

```json 响应
{"ok": true, "archive": "operator", "code": "op002",
 "fields": {"code": "op002", "name": "示例操作员", "dept": "示例部门", "state": 0, "disabled": false,
            "roles": ["R01"], "person_code": "P901", "person_name": "示例人员"}}
```

写入路由对这两个档案 400「该档案只读」。人员与操作员的对应用 [人员对应操作员](#person-operator)。

## 人员设置、取消业务员 {#person-salesperson}

把人员设为业务员，或取消（U8 人员档案的「设置业务员」按钮）。

```op
POST archives/person_salesperson
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "code": "P901", "salesperson": true,
 "dept": "D901", "valid_date": "2026-10-20", "expect": false}
```

```json 响应
{"ok": true, "archive": "person", "code": "P901", "salesperson": true, "changed": true}
```

- `salesperson` 必填：`true` 设为业务员，`false` 取消。`dept`（业务部门编码，最长 12，须是已有的末级部门，省略时取人员档案的部门）、`valid_date`（业务员有效日期 `yyyy-MM-dd`，年份不早于 1900，省略时 U8 取登录日期）只在 `salesperson` 为 `true` 时给，取消时给了 400。`expect` 可选，是调用方认为的当前是否业务员，省略则不校验。
- 当前已是请求的状态时成功返回 `changed: false`，不调用 U8，预演同样如此。取消业务员时 U8 同时删除业务员档案行；人员已在总账辅助核算（人员往来）中使用时 U8 拒绝，409 `u8_rejected`（消息为 U8 原文）。
- 设为业务员要有业务部门：没有可用部门 409 `dept_required`，部门不存在或不是末级 409 `dept_invalid`。
- 功能权限「设置业务员」`AS020T`（放行「人员档案编辑」`AS020` 不连带）；数据权限：人员，设为业务员时业务部门另按部门数据权限判断。
- 预演 `validate`：校验完停在 U8 之前，响应 `{"ok": true, "dry_run": true, "mode": "validate", "archive", "code", "salesperson", "changed"}`。

| 状态码 | 含义 |
| --- | --- |
| 404 `not_found` | 人员不存在 |
| 400 | `salesperson`、`expect` 不是布尔值，`dept`、`valid_date` 写法不对，或 `salesperson` 为 `false` 时给了 `dept`、`valid_date` |
| 409 `state_mismatch` | `expect` 与当前不符，`detail.current.salesperson` 是当前值 |
| 409 `dept_required`、`dept_invalid` | 业务部门缺失、不存在或不是末级 |
| 409 `u8_rejected` | U8 拒绝（消息为 U8 原文） |
| 504 `outcome_unknown` | 回读与请求不符；EAI 自己提交，先 `archives/get` 核对再决定是否重试 |

## 人员对应操作员 {#person-operator}

把人员与一个 U8 操作员建立对应，或解除（U8 人员档案的「对应操作员」）。

```op
POST archives/person_operator
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "person": "P901", "user": "op002", "action": "link"}
```

```json 响应
{"ok": true, "person": "P901", "user": "op002", "linked": true}
```

- 请求里的 `operator` 是登录用的操作员，所以被对应的操作员键名叫 `user`（最长 20）。`person` 是人员编码。`action` 为 `link` 建立对应，`unlink` 解除。响应的 `person`、`user` 是库里存的写法，`linked` 是处理后的状态。在 `archives/list` 的 `operator` 里能看到对应的人员（`person_code`）。
- 一个人员只对应一个操作员，一个操作员只对应一个人员。已有对应的人员或操作员再 `link` 一律 409 `state_mismatch`，不自动替换，先 `unlink` 再 `link`；`error.detail.current` 给现有的对应（`user` 或 `person`，空串表示没有）。
- `link`：人员须在人员档案里（404）；操作员须在系统库里、不是系统管理员 `admin`（404）、未停用（否则 409）。账套的人事参数打开「离职人员停用操作员」时 U8 会停用离职人员的操作员，桥不写系统库，所以这种账套上不在职的人员 409，不对应。
- `unlink`：这一对须正是现有的对应，否则 409（人员没有对应，或对应的是别的操作员）；操作员已从系统库删除时也能解除。撤销就是反向的 `action`。
- 功能权限「对应操作员」`AS020R`（放行 `AS020`、`AS020T` 不连带）；数据权限：人员，以及人员所在部门的部门数据权限。预演 `rollback`：真实写入并回读，提交前回滚，库不变。

| 状态码 | 含义 |
| --- | --- |
| 404 `not_found` | 人员不存在，或 `link` 时操作员不存在 |
| 400 | `action` 不是 `link` / `unlink`，或 `person`、`user` 写法不对 |
| 409 | 已有对应（`state_mismatch`）、操作员已停用、`unlink` 的对不上 |
| 504 `outcome_unknown` | 事务已提交但回读与请求不符，先查人员或操作员档案核对再决定是否重试 |

<details markdown="1"><summary>U8 实现</summary>

- EAI 对照文件与根标签：部门 `DepartmentXmlRs.xml`（`department`，表 `Department`），人员 `V_AA_Hr_Hi_PersonXmlRs.xml`（`v_aa_hr_hi_person`，主表 `hr_hi_person`，子表 `Person`）。
- `operator`、`role`：桥用三段名 `UFSYSTEM..UA_User`、`UA_Group`、`UA_Role`、`UA_HoldAuth` 读取，比较编码时按账套库的排序规则。
- `person_salesperson`：走人员档案的 EAI 修改（`hr_hi_person` 的 `bpsnperson`，设为业务员时另带业务部门 `cdepcode` 和有效日期 `dpvaliddate`），人员的其他字段不动。取消业务员时 U8 把 `hr_hi_person.bPsnPerson` 置 0 并删除 `Person` 行；设为业务员时 U8 重建 `Person` 行。调用 U8 之后桥在新连接上回读 `hr_hi_person.bPsnPerson` 与 `Person` 行是否存在（设为业务员时部门也核对）。
- 人事参数 `HM_IsLogoutCpsnNum` 即「离职人员停用操作员」。
- `person_operator`：受控 SQL 在一个事务里只写账套库 `UserHrPersonContro`（`cPsn_Num` ↔ `cUser_Id`）的一行，系统库 `UFSYSTEM` 只读；不走人员档案组件（人员档案修改会整卡重写，勾「是操作员」还可能新增系统库里的操作员）。事务内用 `UPDLOCK, HOLDLOCK` 锁人员行和两个方向的对应记录（系统库的操作员行普通读取，不加锁：这些行管着 U8 登录），写一行（`INSERT` 只带 `cPsn_Num`、`cUser_Id`，`cGUID` 取列缺省值）或删一行，同一事务内回读；提交后在新连接上再核对。该表没有行版本列，并发检查靠锁和事务内重读。
- 锁键 `arc:person:<人员编码>`、`arc:write`。写入分类 `(archives, person_salesperson)`、`(archives, person_operator)`；写入策略 `allow` 要单独加 `{"type":"archives","ops":["person_salesperson"]}`。
- 客户端与命令行：`arc_person_salesperson(call, PersonSalesperson(code, salesperson, dept=None, valid_date=None, expect=None), idempotency_key=None)`，命令行 `arc-person-salesperson --code P901 --salesperson true|false`，可选 `--dept`、`--valid-date`、`--expect true|false`；`arc_person_operator(call, PersonOperator(person, user, link=True), idempotency_key=None)`，命令行 `arc-person-operator --person P901 --user op002 --action link|unlink`。都可带 `--dry-run`、`--idempotency-key`。

</details>

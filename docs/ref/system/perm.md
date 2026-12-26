---
title: 权限查询
summary: 返回某个 U8 操作员的有效权限快照，供下游按人员过滤；检查操作员是否有写入操作所需的功能权限。
---

`perm/snapshot` 和 `perm/evaluate` 给出读路由过滤用的同一份权限快照（同一个 60 秒缓存），供下游按人员过滤，例如审批应用的档案选择。

- 只执行只读查询，不调用 U8 组件。
- 响应不含口令和档案名称。
- 权限的含义和读路由的过滤规则见 [U8 权限](../../guide/permissions.md)。

`perm/check_operations` 检查操作员是否有写入操作所需的功能权限，见[写入操作的权限自检](#check-operations)。

## 当前操作员 {#snapshot}

返回登录操作员自身在该账套、年度的有效权限。登录成功即可。

```op
POST perm/snapshot
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…"}
```

```json 响应
{
  "ok": true, "acc": "801", "year": 2026, "acct_year": 2026, "operator": "op001",
  "supervisor": false, "gl_subj_ctl": false,
  "module_options": {"ST": {"department": false, "warehouse": false}, "SA": {"department": false}},
  "roles": ["R01"], "functions": ["AS011Q", "SA03010104"],
  "objects_on": ["code", "customer", "user"], "data_admin": [],
  "data": {
    "customer": {"codes": ["C900001", "C900002"]},
    "fitem": {"all": true},
    "warehouse": {"all": true}
  },
  "columns": {"0303": ["iPrice", "iUnitCost"]},
  "ttl_s": 60,
  "fingerprint": "<64 位小写十六进制>"
}
```

- 请求体只有公共字段（`acc`、`year`、`operator`、`password`、`date`）。桥上是 `POST /u8co/v1/perm/snapshot`。
- API：读权限，使用调用方自行提交的操作员和口令，原样转给桥。
- `perm/snapshot` 在 MCP 路由目录里。

## 指定操作员 {#evaluate}

用登录操作员的身份查询另一个操作员（`subject`）的有效权限，不需要 `subject` 的口令。响应形状同上，`operator` 是被查询的操作员，另带 `subject`。

```op
POST perm/evaluate
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "subject": "op002"}
```

- `subject`：被查询的操作员编码，1 到 20 个字符，不含空白、单引号、分号；不合法 400。
- 只允许桥 `config.json` 的 `permEvaluateOperators` 里的调用操作员（不分大小写）；账套主管不因主管身份放行。
- 名单缺省为空，即一律 403 `no_permission`「该操作员不能查询其他操作员的权限」。正式账套建议名单留空。
- `subject` 不存在或已停用时 404 `not_found`「操作员不存在或已停用」。
- API 的访问级别是 `perm_evaluate`：只有信任项设了 `perm_evaluate: true`、令牌又有读或写权限的调用方能调，否则 403 `forbidden`「无权查询其他操作员的权限」，不访问桥，见 [认证与令牌](../../guide/auth.md#access-levels)。
- 它不是写路由，不受写入策略和只读账套限制，不带 `caller`。`perm/evaluate` 不在 MCP 路由目录里。

## 写入操作的权限自检 {#check-operations}

检查操作员是否持有写入操作所需的 U8 功能权限，只列缺权限和没有登记依据的操作。用于开放写入前核对，以及每日巡检。

```op
POST perm/check_operations
```

<!-- params -->

```json 请求
{"accounts": ["801"], "operators": ["op001", "op002"], "operations": ["vouchers/generate:dispatch<-sale_order", "vouchers/verify#verify:sale_invoice", "workflow/approve:qm_incoming_check"]}
```

```json 响应
{
  "ok": true, "year": 2026,
  "accounts": [{
    "acc": "801",
    "operators": [
      {"operator": "op001", "user": "active", "supervisor": false, "operations": [{
        "id": "vouchers/generate:dispatch<-sale_order",
        "missing": [{"any_of": [{"code": "SA03020101", "title": "发货单录入"}], "source": "u8"}]
      }, {
        "id": "vouchers/verify#verify:sale_invoice",
        "missing": [
          {"any_of": [{"code": "SA03030203", "title": "专用发票：复核"}], "source": "u8"},
          {"any_of": [{"code": "SA03030303", "title": "普通发票：复核"}], "source": "u8"}
        ]
      }]},
      {"operator": "op002", "user": "active", "supervisor": true, "operations": []}
    ],
    "undeclared": ["workflow/approve:qm_incoming_check"]
  }]
}
```

- 请求字段均可省略，`{}` 检查只读例外（`U8CO_READONLY_EXCEPTIONS`）已开放的全部操作：

| 字段 | 省略时 |
| --- | --- |
| `year` | 当前年度。授权取该年度所在年度库的启用年度，与其他权限判断相同 |
| `accounts` | 调用方可用的全部账套 |
| `operators` | 例外的 `operators`；按 `callers` 开放的，取该信任项的 `operators.allow` 减去 `deny`，只在该信任项 `accounts` 允许的账套上检查 |
| `operations` | 例外放行的操作。与 `operators` 同时给出时直接检查，不要求已开放 |

- 操作编号的写法是 `<路由>[#<action>][:<单据类型或档案>][<-<来源>]`，例如 `vouchers/create:sale_order`、`vouchers/verify#unverify:dispatch`、`vouchers/generate:sale_out<-sale_return`、`archives/create:customer`、`arap/writeoff/cancel:AR`。生单必须写来源。
- `operations`：该操作员缺功能权限的操作。`missing` 的每一项均须补齐（分子类型的见下一条），`any_of` 里有其一即可。
- 发票的权限按专用、普通分开，操作编号不分类型：有一种的完整权限即不列出；两种都缺时都列出，类型写在 `title` 前面，补齐其中一种即可。
- `undeclared`：没有登记依据的操作，每个账套列一次，须人工确认，不代表可用。写错的编号也列在此处。没有时省略。
- `source`：`bridge` 由桥在写入前检查；`u8` 按 U8 客户端的按钮权限登记，由桥的 [`writePermission`](../../configuration.md#write-permission) 决定是否检查：`enforce` 时缺权限的写入返回 403，`off`、`log` 时不拒绝。
- `user`：`active`、`disabled`（已停用）、`missing`（不存在）。停用、不存在的操作员和账套主管（`supervisor`）不列操作。
- `unscoped`：没有操作员可查的操作。带 `caller` 的是该信任项没有配 `operators.allow`（或全部被 `deny` 排除），不带的是没有例外开放它；在请求里给 `operators` 再查。
- 权限齐全不代表单据一定能写：数据权限、字段权限、单据状态和审批人不在检查范围。
- 无须操作员口令，不登录 U8，不占许可点数。桥需要已有的数据库连接（`sql.json`，或启动后至少有过一次 U8 登录），否则 503 `unavailable`。
- 访问级别与 `perm/evaluate` 相同（`perm_evaluate`），不看桥的 `permEvaluateOperators`。
- 桥须将 `permCheckOperations` 设为 `true`，缺省关闭，关闭时 403 `feature_disabled`。账套不在调用方可用范围时 403 `account_not_allowed`。
- 不在 MCP 路由目录里。
- 命令行：`perm-check [--acc …] [--operator …] [--operation …] [--year …]`，地址和令牌同 `stats`。
- 命令行输出另带 `problems`：不存在、已停用、缺权限的操作员，或一个操作员都没有检查；不为空时退出码为 1。每日巡检见 [测试](../../testing.md)「每日设置监视」。

## 响应字段 {#response}

以下是 `perm/snapshot` 和 `perm/evaluate` 的响应字段。

| 字段 | 说明 |
| --- | --- |
| `supervisor` | 是否账套主管。为 `true` 时数据权限全部不受限 |
| `gl_subj_ctl` | 总账选项「明细账查询权限控制到科目」是否打开（等同 `module_options.GL.code`；账套主管同样返回真实选项值） |
| `module_options` | 各模块参与过滤的记录级数据权限选项 `{模块: {对象: bool}}`，模块和对象均按序数排序，见下 |
| `acct_year` | 账套的建账年度，只供参考，不参与权限判断 |
| `roles`、`functions`、`objects_on`、`data_admin` | 角色、功能权限编码、账套级数据权限开关已打开的对象、数据权限管理员的对象，都按序数排序。`objects_on` 含读取不使用的 `user`、`gzauth`，不随模块选项关闭而移除 |
| `data` | 账套级口径下每个读取会用到的对象一项：客户、供应商、部门、人员、仓库、存货、会计科目 `code`、项目 `fitem`、销售类型、采购类型、收发类别、凭证类别 `dsign`（`user`、`gzauth`、货位不给） |
| `columns` | 字段权限：`{对象 id: [拒绝查看的字段]}`，字段名照 U8 字段权限里的写法原样给出（去空格），只列至少有一个字段的对象，对象和字段都按序数排序；账套主管、没有字段权限时为 `{}` |
| `ttl_s` | 缓存有效秒数 |
| `fingerprint` | 权限指纹，见下 |

`module_options` 说明：

- `SA.user` 已对 `bMaker` 取反，`QM` 已与主开关 `bAuthControl` 做与。
- 只输出参与过滤的选项；`FA.bControlByDept`、`GL.bPZFZCtlFZ` 不参与过滤，不输出。

`data` 的每一项：

- 不受控（开关没开、账套主管、该对象的数据权限管理员；科目另要总账选项打开）：`{"all": true}`。
- 受控：`{"codes": [...]}`；项目是 `{"pairs": [{"class": "00", "code": "P1"}]}`。受控而数组为空表示一条均不可见。
- 编码超过 100 个时仍全部给出，另带 `"live": true`（读路由此时改用实时条件）。
- 按分类授权的对象（存货分类、客户分类、供应商分类等）的 `codes` 是展开后的档案编码，如授了分类 `01`，列出分类为 `01` 的全部存货编码。

- `objects_on` 与 `data` 保持账套级口径（与基础档案过滤一致，不受各模块选项开关影响）；下游若需按单据 / 报表所属模块实现与桥一致的过滤，须结合目标模块在 `module_options` 中的开关判断。

指纹：

- `fingerprint` 是 `{columns, data, functions, module_options, supervisor}` 规范 JSON（键按序数排序、数组已排序）的 SHA-256，不含账套、操作员、角色和口令；权限或模块选项变更时指纹随之变化。
- 下游按（账套、操作员、指纹）缓存，`ttl_s` 秒内有效。模块选项变化在下一次读取时生效；账套级数据权限开关的变更最迟 `ttl_s` 秒后生效。

<details markdown="1"><summary>U8 实现</summary>

- `subject` 的存在与停用判断：`UFSYSTEM..UA_User` 里不存在，或 `nState` 不为 0。
- `objects_on` 取自 `AA_BusObject_base`；读路由每次查缓存前读一次 `AccInformation` 的模块选项。
- 建账年度取自 `UFSYSTEM..UA_Account.iYear`；字段权限取自 `AA_ColumnAuth.cFld`。
- `perm/check_operations` 在桥上是 `POST /u8co/v1/perm/check_operations`，四个字段中除 `year` 外必填。
  - 一次最多 32 个账套、200 个操作员、600 个操作编号，三者乘积不超过 8000（响应约 8 MB 以内），账套数乘操作员数不超过 1000。
  - API 每个账套调一次桥，超过上限时按操作员分批。
  - 只读 `UFSYSTEM` 的 `UA_User`、`UA_AccountDatabase`、`UA_HoldAuth`、`UA_Role` 和名称表 `UA_Auth_lang`。
- 操作编号与功能权限的对应在 `co/bridge/res/write-perm-catalog.json`：
  - 桥检查的引用 `PermRegistry` 的规则键；交给 U8 组件的写明功能编码及其在 `UFMeta..AA_FormButtonAuths` 里的窗体和按钮。
  - 只对一种子类型需要的写 `subtype`（专用发票与普通发票，采购发票另分红字；生产订单子件修改的未审核订单与已审核订单，后者含「变更」权限）。编号不分子类型，有一种子类型的权限齐全则不列出，否则各种均列出。
- 审计行 `detail` 只记 `subject`、功能 id 个数、受控对象个数、编码个数、字段权限的对象-字段对数（`columns=`）和指纹，不记编码和字段清单。

- `perm/evaluate` 的 `subject` 不登录 U8，年度窗口同调用方，不进权限缓存。
- `permEvaluateOperators` 在桥配置里，见 [配置参考](../../configuration.md)。

</details>

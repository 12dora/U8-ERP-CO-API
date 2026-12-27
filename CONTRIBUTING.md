# 贡献指南

欢迎提交 issue 和拉取请求。本项目直接修改 U8 中的业务数据，因此对「如何证明改动正确」要求较严。开始前请阅读本页。

安全问题请勿提交公开 issue，见 `SECURITY.md`。

## 1. 基本规则

1. **不要提交任何真实业务信息。** 公司、客户、供应商、人员的名称和编码，真实的单据号、金额、账套号、服务器地址、口令、密钥，都不能进入代码、测试、文档或提交信息。示例使用文档保留地址（`192.0.2.x`、`198.51.100.x`、`203.0.113.x`、`example.com`）和占位值：账套 `801`、`802`、`803`（另有 `998`、`999`：`999` 是 U8 自带的演示账套号，`998` 是桥协议测试向量里固定的账套号，这两个照写，不要改），客户 `C900001`，供应商 `S900001`，操作员 `op001`（张三）、`op002`（李四），部门 `D901`。示例操作员只用 `op001`、`op002`；U8 自带的内置操作员（`SYSTEM`、`UFSOFT`、`demo`）只在说明 U8 本身的行为时提及，不得用作示例操作员。
2. **先实测，后编码。** 文档中未记载的 U8 调用，先在测试账套上验证通过，核对 U8 回写的表和累计数，将观察到的行为写入 `docs/u8-notes.md`，再合入桥。不要依据非官方资料、社区帖子或推测编写代码；调用形状以测试账套上实际验证通过的为准。
3. **仅在测试账套上验证。** 写操作仅在专用测试账套上进行（`docs/testing.md`）。切勿在正式账套上验证，也不要在代码中将任何账套写入白名单。
4. **不引入第三方 U8 封装包。** 不部署、不拷贝它们的程序或代码。
5. 代码注释和文档使用中文，平实陈述事实。
6. **不按消息文本作分支判定。** 程序须依据错误码、字段路径、数据库原生错误号或类型化标记作决策，不得比对异常或响应消息文本。因外部组件缺乏结构化信号而暂留的例外须登记在 `scripts/quality/msg-decision-allow.json` 并注明原因，且清单只减不增。

## 2. 通用层原则

本项目是 U8 的通用接入层：不假设任何自定义项的业务含义，不硬编码特定公司的列约定、编号格式、空值约定或业务流程。写入列、空值标记（`empty_values`）、是否联动修改下游（`cascade`）均由调用方传参；列标题取自账套（`meta/fields`），不写入代码、文档或测试。

示例与测试只用占位值：

| 对象 | 占位值 |
| --- | --- |
| 账套 | `801`、`802`、`803`，另有 `998`、`999` |
| 往来单位、人员 | 客户 `C900001`、`C900002`，供应商 `S900001`，人员 `P900001`、`P900002`、`P900011`、`P900012` |
| 操作员、调用方 | `op001`、`op002`，系统后台操作员 `op009`；信任项 / 调用方名称 `app-a` |
| 自定义项的值 | 文本 `文本A`、`文本B`、`DEMO-001`，数值 `1.5`、`2`，前缀 `DEMO-` |
| 自定义项的标题 | `示例标题` |
| 数电 / 金税发票号列 | `cDefine14` |
| 时间窗 | `"days": "1-6"`、`"start": "08:00"`、`"end": "20:00"` |

CI 的「泄露与中立性扫描」会拒绝自定义项列名后面紧跟业务说明的写法（列名加中文业务标题）。

## 3. 代码质量门禁

入口是 `scripts/check-quality.sh`，检查文件过长、函数过长、圈复杂度过高、源码中的 SQL 是否正确、生产代码是否按消息文本作分支判定，以及版本号和第三方组件声明是否一致（见下「版本号与第三方组件声明」）。风格问题（缩进、引号、import 顺序）不在此检查。Ruff、体积、PowerShell、C#、SQL 任一段失败，脚本即以非 0 退出。仓库带有 `api/tools/quality_gates` 时另查生产 Python 的跨文件重复（霰弹段）；公开仓库不含该工具，这一段跳过。

```bash
bash scripts/check-quality.sh            # 整个仓库
bash scripts/check-quality.sh --changed  # 相对 HEAD 的改动，含未跟踪文件
git config core.hooksPath .githooks      # 可选：提交时自动运行完整检查
```

### 上限

这些数字是审查时仍能一次读完的上限，超过即失败，促使代码拆分。

| 范围 | 规则 | 上限 |
| --- | --- | --- |
| Python | McCabe `C901` | 10 |
| Python | 分支数 `PLR0912` | 12 |
| Python | 参数个数 `PLR0913` | 5 |
| Python | 语句数 `PLR0915` | 50 |
| Python 文件 | 非空非注释行 | 400 |
| `test_*.py` / `*_test.py` | 非空非注释行 | 800 |
| Python 函数 / 方法 | 非空非注释行 | 60 |
| shell 文件 | 非空非注释行 | 300 |
| shell 函数 | 非空非注释行 | 60 |
| SQL 文件 | 非空非注释行 | 400 |
| PowerShell 文件 | 非空非注释行 | 400 |
| PowerShell 函数 | 非空非注释行 | 60 |
| PowerShell 函数 | 圈复杂度估计 | 10 |
| PowerShell 文件 | 解析错误 | 0 |
| C# 文件（`co/**/*.cs`、`api/windows/src/*.cs`、`scripts/quality/sql/*.cs`） | 非空非注释行 | 500 |
| C# 函数 / 方法 | 非空非注释行（lizard NLOC） | 60 |
| C# 函数 / 方法 | 圈复杂度（lizard CCN） | 10 |
| C# 函数 / 方法 | 参数个数 | 6 |

- Python 参数上限为 5：新代码用上下文对象收拢参数，不要再加形参。测试文件只放宽**文件**上限到 800，函数长度、圈复杂度和参数个数与源文件相同。
- shell 比 Python 更严（300），因为部署脚本没有测试兜底。SQL 文件过长时应按主题拆分。Markdown 不参与计数。
- C# 文件上限为 500：花括号单独成行，同样的逻辑行数更多。参数上限为 6：COM 包装需要传一个上下文对象和若干 COM 句柄，再多须收拢。
- Ruff 检查 `api/`、`co/`、`events/`、`mcp/` 下的 Python 与 `scripts/` 里的扫描、文档、SQL 门禁脚本和测试（以 `ruff.toml` 的 `include` 为准）。`api/pyproject.toml` 中另有一套只查风格的 ruff 配置；门禁始终以 `--config` 指向仓库根目录的 `ruff.toml`。

### 计数规则

体积由 `scripts/quality/sizes.py` 计算，只数非空、非注释行。

- 一行中既有代码又有行尾注释：计一行。只含注释：不计。字符串内容计为代码，Python 文档字符串也计。
- Python 用标准库 `tokenize` 区分注释和代码；语法错误时报 `py-parse`，行数退回「`#` 到行尾」的粗略计数。函数和方法用 `ast`（含 `async def`）；嵌套函数各自计长度，外层函数的跨度包含内层源码；装饰器行计入函数；lambda 不计。
- shell：`#` 只有在词首才是注释（`${#arr}`、`foo#bar` 中的不是）。`<<'PY'` 等 heredoc 正文计为代码，`<<<` 不当作 heredoc。函数识别 `name() {`、`function name {`、`function name() {`，从定义行到**同一缩进**的结束 `}`；单行函数不单独报告；找不到结束括号时在标准错误告警。扩展名为 `.sh` / `.bash`，或 shebang 指向 `bash` / `sh` / `dash` 的无扩展名文件（如 `.githooks/pre-commit`）都按 shell 计。
- SQL：`--` 和 `/* */`；字符串、双引号标识符、方括号标识符中的 `--` 不当作注释。
- PowerShell 的行数和函数行数由 `scripts/quality/ps-metrics.ps1` 用 `[System.Management.Automation.Language.Parser]::ParseFile` 计算，注释 token 和空行不计。圈复杂度从 1 起，每遇到下列一项加 1：`if`、`elseif`、`switch` 的每个子句（含 `default`）、`for`、`foreach`、`while`、`do`、`catch`、`trap`、`-and`、`-or`；`else`、`try`、`finally` 不加。嵌套函数的决策点只计在内层函数。解析错误每条报一行 `ps-parse`。
- C# 文件行数由 `scripts/quality/cs_metrics.py` 计算：去掉 `//` 和 `/* */` 注释后的空行不计，字符串（`"..."`、`@"..."`）和字符字面量中的注释记号不当作注释。函数的 NLOC、圈复杂度和参数个数用固定版本的 lizard：`uvx --from lizard==1.17.13 lizard -l csharp --csv`。超限报告格式为 `path:line CS-CCN|CS-PARAMS|CS-NLOC metric=N limit=M name=Class::Method`；文件超限为 `file-lines`。

### SQL

`scripts/quality/sql/` 收集 `co/bridge` 的 C#、全部 `.sql` 脚本，以及 `co/e2e`、`co/client`、`api`、`events`、`mcp` 里 Python 的 T-SQL，用微软的 T-SQL 解析库 ScriptDom（MIT 许可，固定版本并核对 sha256，按 SQL Server 2014 语法）解析，再对照库结构快照核对名字。

| 规则 | 报告什么 |
| --- | --- |
| `SQL-SYNTAX` | 解析不通过 |
| `SQL-OBJECT`、`SQL-COLUMN`、`SQL-ALIAS`、`SQL-AMBIGUOUS` | 没有这个表、视图、过程、函数、列或别名；不带别名的列在几个来源里都有 |
| `SQL-PARAM`、`SQL-COUNT`、`SQL-UNION` | 过程没有这个参数或参数过多；`INSERT` 的列数和值数不同；`UNION` 两边列数不同 |
| `SQL-VERSION` | 用了 SQL Server 2016 以后才有的函数 |
| `SQL-WHERE` | 对真实表的 `UPDATE`、`DELETE`、`MERGE` 没有条件 |
| `SQL-DIRTY` | 有写语句的 C# 类、脚本或 Python 文件里用 `NOLOCK` / `READ UNCOMMITTED` 读 |
| `SQL-CONCAT` | 请求对象的文本字段直接拼进 SQL；值走参数，标识符取自固定清单 |
| `SQL-STAR`、`SQL-GUARD` | `INSERT … SELECT *` 写进固定列的表；判断表存在和读这个表写在同一个条件里（表不存在时整条语句仍然编译失败） |

- 只读字符串表达式：常量、拼接、`string.Format`、连续的 `Append`、f 字符串、字符串常量字段、只赋值一次的局部变量，条件表达式的分支各读一遍。其余部分当空位，换几种填法，有一种能解析就算通过。不跟踪分支、循环和方法调用；片段补上外壳单独解析，片段里的别名在同一文件和互相引用的文件里找。
- 所以看不到：运行时才知道的表名及其列、别名用错成另一个已有的别名、`EXEC(@sql)` 里的文本、数据类型、跨类的脏读、先存进变量再拼接的请求文本。UFSystem 和系统视图不在快照里，不核对。汇总行写明有多少段没有查到，`python3 scripts/quality/sql/check_sql.py --list-unchecked` 列出位置。
- 先以 `OBJECT_ID`、`COL_LENGTH` 或 `sysobjects` 判断后再使用的对象和列，快照里没有也不报；扩展自定义列 `chdefineN`、`cbdefineN` 一律放行。
- 确有理由的地方，在该行或紧邻的上方注释写「SQL 豁免：理由」；连续几行是同一条规则的发现时写在第一行上面。理由写事实（例如「U8 组件运行时建的暂存表」），不写「误报」。
- 库结构快照只在私有仓库里；没有快照时跳过核对名字的规则，其余照查。
- 同一段还运行 `scripts/tests/test_gen_compat_refs.py` 里的拼接处检查：表名不在字符串常量里的新拼接处要评审并登记。

### 没有基线，没有豁免

体积和复杂度检查不保留基线文件，也没有「旧债可留、只许变好」的棘轮：已有文件超限与新增超限一样失败。没有豁免名单，也没有按目录放宽的上限。超限时应拆分，或修改上表上限并说明理由。

不要写 `# noqa`、`ruff: noqa`，除非同一行或紧邻的注释写明为何必须豁免、由谁同意。禁止使用 `ruff check --add-noqa`。

### 工具

脚本先确认 `python3` 和 `uvx` 可用，失败时用中文说明原因。Ruff 固定为 `uvx ruff@0.16.9`，C# 度量固定为 `uvx --from lizard==1.17.13 lizard`，均不装进本仓库，缓存沿用本机 uv 的缓存目录。lizard 不可用时 C# 段说明原因并以非 0 退出。

PowerShell 段和 SQL 段需要 `pwsh`。`scripts/quality/pwsh.sh` 依次使用 PATH 中的 `pwsh`、`~/.cache/u8co/pwsh-7.4.6/` 中已校验的副本，或下载官方 `powershell-7.4.6-linux-x64.tar.gz` 并用脚本中固定的 sha256 核对（下载使用环境中的 `https_proxy` / `HTTPS_PROXY`，核对失败即删除压缩包）。SQL 段的 ScriptDom 由 `scripts/quality/sql/scriptdom.sh` 从 NuGet 下载到同一缓存目录，核对办法相同。

`--changed` 下没有 Python 改动时跳过 Ruff，没有 ps1 改动时跳过 PowerShell，没有 C# 改动时跳过 C#；体积与 C# 段只测量本次改动的文件。SQL 段在有带 SQL 的源码改动时查全部文件（别名、常量和临时表会跨文件引用），否则跳过。提交钩子 `.githooks/pre-commit` 运行完整检查；停用：`git config --unset core.hooksPath`。

### 版本号与第三方组件声明

- 产品版本号只有一个来源：仓库根的 `VERSION`。`api`、`events`、`mcp` 的版本号、两份 `uv.lock` 和 Compose 样例的镜像标签随其同步更新；桥和管理工具的版本属性由构建脚本生成，不在源码中硬编码。`scripts/quality/check_version.py` 核对。
- `uv.lock` 的运行时依赖变化后执行 `python3 scripts/quality/notices.py --write`（需要联网下载组件包，按锁文件核对 sha256），提交三个 `THIRD-PARTY-NOTICES.txt`。
- 发布物里的 `*.ps1` 须能在 Windows PowerShell 5.1（Server 2012 R2 起）和 PowerShell 7 上运行，带 UTF-8 BOM；CI 用 `scripts/ci/ps-compat.ps1` 检查。`co/e2e`、`co/probe`、`scripts` 下的开发脚本要求 PowerShell 7.4，不在检查范围。
- 工作流里的 Actions 按提交 SHA 固定，镜像按摘要固定。

## 4. 测试

开发环境（一条命令启动 API 和模拟桥）、修改 API 和桥的步骤、从 fork 构建，见 `docs/development.md`。模拟桥不能证明在 U8 上可行，不能代替测试账套上的验证。

各组件的离线单元测试、桥的自检命令，以及在测试账套上验证的步骤，见 `docs/testing.md`。CI（`.github/workflows/ci.yml`）在每次推送和拉取请求上运行代码质量门禁、各组件的单元测试，以及桥在 Windows 上的编译和 `--selftest`。

文本文件统一使用 LF，`.bat` / `.cmd` 保持 CRLF（`.gitattributes`）。

## 5. C# 约束

桥用 Windows 自带的 C# 5 编译器编译，不安装 SDK：

- 不用 `?.`、`$""`、`nameof`、表达式体成员、`out var`、元组、模式匹配、`using static`。
- 不引用互操作程序集。COM、ADO、MSXML 一律晚绑定，只经 `ComUtil.*`。
- 平台 x86，源文件 UTF-8。
- 错误一律使用 `BridgeException(status, code, message)`，`message` 用中文。500 对调用方只写「内部错误」，细节进审计。

修改 `co/bridge` 或审查此类改动时，逐条核对 `co/bridge/CHECKLIST.md`。

## 6. 新增单据类型或操作

以「为某类单据新增一个操作」为例，按以下顺序进行：

1. **实测。** 在测试账套上验证调用序列：确认所用组件、`Init` 参数、方法签名、按引用参数、成功返回值、U8 回写的表与累计数、事务是否可回滚、删除后能否回退。将结论写入 `docs/u8-notes.md`。新增的 COM 成员须加入桥的签名期望表（`co/bridge/src/SigTable.cs`），并用 `--check-signatures` 核对。
2. **桥。**
   - 类型信息在 `co/bridge/src/Kinds.cs` 的 `VoucherKind`：表、列、登录子系统、生单来源、能否审核等。
   - 请求解析和字段校验在 `Requests*.cs`，可写字段走该类型的白名单，并与 U8 行集 schema 一致。
   - 写路由必须在 `DocLocks.KeysOf` 中有锁键、在 `WriteGate.cs` 中登记；纯 SQL 的读路由须在 `RouteClass.cs` 登记才走读线程池，并在 `PermRegistry` 中登记权限规则（未登记的读路由一律 403）。
   - 请求连接上的 U8 写放入 `CoTrans`，提交后在新连接上回读确认；自行提交的组件不包事务，调用前完成门槛检查，调用后回读，失败返回 504 `outcome_unknown`（`docs/architecture.md`「事务」）。
   - 调用前检查门槛（状态、下游引用、审批流），拒绝用 409 `state_mismatch` 并写明原因。
   - 在预演模式表 `DryRunModes` 中登记该操作的预演模式，自行提交的组件之前调用 `DryRun.Stop`。
3. **API。** 在 `api/u8co_api/co_models*.py` 中添加请求和响应模型，在路由模块中添加路由，在 `co_access.py` 的 `ACCESS` 中登记读或写（未登记按写处理）。桥返回的额外响应字段不要在 API 层丢弃。
4. **客户端。** `co/client/u8co_kinds.py` 的类型名单、库方法和命令行子命令；如有需要，同步 MCP 的 `mcp/u8co_mcp/routes.json`。
5. **测试。**
   - API、客户端的离线测试：正文形状、字段校验、拒绝路径。
   - 在测试账套上按 `docs/testing.md` 验证：至少一条正向、一条拒绝；支持预演的操作另需验证预演前后单据和来源累计数均无变化；删除新建的单据并确认来源累计数回到原值。
6. **文档。** `docs/ref/<模块>/<页面>.md` 里该单据（或档案、报表）页的操作卡片（`op` 块、字段标记、示例；格式见 `docs/ref/` 现有页面，覆盖测试 `api/tests/test_docs_coverage.py` 要求每个接口都有卡片）、新错误码写进 `docs/guide/errors.md`、`docs/u8-notes.md`（观察到的 U8 行为）、必要时 `docs/limitations.md`，以及 `CHANGELOG.md`：在最新版本之上的 `## [Unreleased]` 一节（没有时新建）里按「新增」「变更」「修复」分类记录。

## 7. 拉取请求

- 一个拉取请求仅包含一项改动，说明修改内容、原因及验证方式。
- 修改了桥的 U8 调用时，写明在对应 U8 版本的测试账套上验证过的操作（正向、拒绝、预演、反向操作）。仅运行过离线测试的，写明「未在 U8 上验证」。
- 门禁和离线测试须通过。
- 不要在同一个拉取请求中顺带修改无关的格式。

## 8. 许可

提交即表示同意按 Apache-2.0（`LICENSE`）授权贡献内容。

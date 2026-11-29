# comprobe：JSON 驱动的 COM 探针

`comprobe` 是在 U8 服务器上运行的 32 位小程序（`comprobe.exe`），按一份 JSON 脚本依次登录 U8、创建组件对象、调用方法、读写属性、读写 DOM 和执行 SQL，每步输出一行 JSON。用来在**测试账套**上研究 U8 组件的调用序列和返回值，例如桥要对接的新组件、某个方法的参数形状、U8 报错的原文。它和自动回归共用 `co/e2e` 的配置和调试会话，前提和配置见 [`docs/testing.md`](../../docs/testing.md) 第 4 节。

| 文件 | 作用 |
| --- | --- |
| `comprobe.py`、`comprobe_remote.py` | 本机的命令行：校验脚本、上传源码、经 SSH 在服务器上编译和运行 |
| `comprobe/*.cs`、`comprobe/build.ps1`、`comprobe/comprobe.exe.config` | `comprobe.exe` 的 C# 源码、编译脚本和配置 |
| `u8co-probe.ps1`、`u8co-probe-login.ps1`、`run-u8co-probe.bat` | 安装前探针（另一个工具，见下节「安装前探针」） |

## 安装前探针

`u8co-probe.ps1` 在装桥之前，在 U8 服务器上只读地探一遍环境：.NET 版本、U8 注册表和安装目录、`U8Login.clsLogin` 等 COM 组件是否注册及文件版本、本机 SQL Server 的账套和库清单；可选地用测试账套登录一次。不写注册表，不用 `sa`，写出的文件只有本目录 `results\u8co-probe-*.txt`。目录查询只读；可选的登录会在 `UFSystem` 留下登录记录，不能说成完全不改库。

在 U8 服务器上用 `run-u8co-probe.bat` 运行（它起 32 位 PowerShell 7，需要已安装 `C:\Program Files (x86)\PowerShell\7\pwsh.exe`），参数原样传给 `u8co-probe.ps1`：

| 参数 | 作用 |
| --- | --- |
| `-U8Home` | U8 安装目录，缺省 `D:\U8SOFT`。读该目录下的文件必须显式带 `-ReadU8Files`，否则只报 `skipped-need-ReadU8Files` |
| `-ReadU8Files` | 允许读 `-U8Home` 下的文件（取版本号） |
| `-Server` | SQL Server 主机名或 IPv4，缺省 `127.0.0.1`，不能是连接串 |
| `-TestAccount`、`-Operator`、`-Year`、`-Date` | 要登录一次时给：账套号（3 位数字）、操作员、会计年度（必须显式给，4 位数字）、日期（`yyyy-MM-dd`，缺省今天）；口令在控制台提示输入，不回显，不写入结果文件。账套和操作员都不给时不登录 |
| `-TestAccountAllowlist` | 允许登录的账套号清单（逗号分隔，pwsh 里要加引号，例如 `'801,802'`）；`-TestAccount` 必须在其中，没给清单就不登录 |
| `-DenyAccounts` | 始终拒绝登录的账套号（如正式账套），写法同上 |

例：只读探测，再用测试账套登录一次。

```powershell
.\run-u8co-probe.bat -ReadU8Files -TestAccount 801 -TestAccountAllowlist '801' -Operator op001 -Year 2024
```

## 编译和运行

```bash
RUN="uv run --no-project --python 3.12 --with cryptography python -m"
$RUN co.e2e.session open                              # 含写步骤的脚本要先打开调试会话
$RUN co.probe.comprobe build                          # 上传源码并在服务器上编译（见下）
$RUN co.probe.comprobe run --script probe.json
$RUN co.e2e.session close
```

- `build` 按 e2e 配置生成 `comprobe.json`（账套、年度、桥的运行目录、U8 安装目录），连同 `comprobe/` 里的源码上传到服务器上 `server.remote_root` 下的 `comprobe` 目录，由那里的 `build.ps1` 用 32 位 `csc /platform:x86` 编译。改过探针源码或升级后要重新 `build`。
- `run --script x.json` 把脚本送给 `comprobe.exe` 执行。脚本是 `{"steps": [...]}`，最大 1 MiB；每步一个 `op`，结果变量写在 `var`，引用已有变量写成 `$名字`。出错就停（带 `tolerate` 的 `call` / `net.call` / `http.post` 除外，全部跑完退出码为 2）。输出里的 `message` 是 U8 或 COM 的原文。
- `call` 和 `net.*` 步骤可带 `timeout_s`（1–900 秒，缺省 300）：到点仍未返回（多半是弹出了模态窗口或卡住），探针输出一行 `"code":"step_timeout"` 的错误并以退出码 3 结束进程。
- 配置同 `co/e2e`：缺省读 `~/.config/u8co/e2e.json`，`U8CO_E2E_CONFIG` 可换一份。

## 步骤

| `op` | 作用 |
| --- | --- |
| `login` | `sub`（子系统，必填），可选 `year`、`operator`、`date`、`server`；`year`、`operator` 省略时取操作员凭据文件里的值，`server` 省略时读桥 `config.json` 的 `u8Server`。登录后内置变量 `$login`、`$conn`（账套库 ADO 连接）和 `$sysconn`（同一账号在 `UFSystem` 库上另开的 ADO 连接，打不开时为 null，输出 `"sysconn":false`） |
| `hold` | `sub`、`count`（1–20）：连续登录并保持 `count` 次，记下成功次数，最后全部登出；用来测许可点数 |
| `create` | `progid`（ProgID 或 `{CLSID}`）和 `var`，得到 COM 对象 |
| `call` | `target`、`method`，可选 `args`、`byref`、`dispatch_null`、`var`、`tolerate`。参数可以是字面量、`$var`、`{"short":n}`、`{"int":n}`、`{"byte":n}`（VB 的 Byte）、`{"bool":b}`、`{"date":"yyyy-MM-dd"}`（按引用传的 VB 日期参数要用它）、`$__secret`（操作员口令，只能当 `call` 的参数，不进变量表、不回显）和 `$__connstr`（`$conn` 所用的登录连接串，只能当 `call` / `net.call` 的参数，同样不进变量表，输出里含它的字符串整个换成 `***`） |
| `get` / `set` | 读、写 `target` 的 `prop`（`set` 另有 `value`；对象值用 PROPERTYPUTREF） |
| `dom.new` / `dom.blank` / `dom.load` | 空的 MSXML DOM；按 `sql` 存成没有行的 DOM；按 `sql` 和整数 `id`（绑定 `?`）装载，没有行就失败 |
| `dom.addrow` / `dom.set` / `dom.single` | 在 DOM 上追加 `z:row`；设置或（`value` 为 null 时）删除某行的属性；克隆 DOM 只留一行 |
| `dom.rows` / `dom.xml` | 打印行（`cols` 为 `*` 或逗号分隔的列名）；打印 XML（`max` 为截断长度） |
| `sql` | `query` 和 `params`（`?` 绑定），走本次登录的连接，打印行；可选 `max`、`timeout_s`；`var` 把第一行存成字典（列名 → 值，没有行为 null），`vars`（`{"变量":"列名"}`）把第一行的单个值存进变量，后面的步骤用 `$变量` 当参数，没有行时报「查询没有返回行」 |
| `dict.new` / `dict.set` / `dict.get` / `dict.rows` | 给要字典参数的方法备字典：`dict.new` 的 `kind` 为 `hashtable`（缺省，`System.Collections.Hashtable`，交给 COM 时按 mscorlib 的 `IDictionary` 封送）或 `scripting`（`Scripting.Dictionary`）；`dict.set` 给 `dict`、`key`、`value`（编码同 `net.*` 的参数）；`dict.get` 取一个键（可存 `var`）；`dict.rows` 打印键和值（可选 `max`）。也认 `sql` 的 `var` 等别的字典变量 |
| `trans.begin` / `trans.commit` / `trans.rollback` | 登录连接上的事务；提交时把「没有事务」当成已经提交 |
| `lastsql` | 另开一条连接，读本进程每个会话最近执行的 SQL |
| `net.*` | 调用 U8 自己的 .NET 组件，见下节「调用 .NET 组件」 |
| `http.post` | 向本机 U8 的 HTTP 服务发 JSON POST，见「调用本机 HTTP 服务」 |

`call`、`get`、`set` 另可带 `iface`（接口名，如 `_IGlVoucherProvider`）：对象的缺省 IDispatch 看不到 VB6 `Implements` 的接口方法时，探针按对象所在类型库找到该接口的 IID，`QueryInterface` 后直接在该接口指针上 `GetIDsOfNames` / `Invoke`；按引用参数的写回规则与缺省调用相同。`typelib`（类型库的盘符绝对路径，`.dll`/`.tlb`/`.ocx`/`.olb`/`.exe`，须同时给 `iface`）只在对象自己给不出类型库时回退使用，只读载入、不登记。找不到接口报「找不到接口 X」，`QueryInterface` 失败报 HRESULT。

```json
{"op":"call","target":"$cfp","iface":"_IGlVoucherProvider","method":"GetCashFlowColFromDB",
 "args":["$conn","GL_accvouch",{"int":9},{"short":2},{"int":105},{"date":"2026-09-23"}],"byref":[0],"var":"col"}
```

例：读一张销售订单的表头，打印单号和审核人。

```json
{"steps":[
  {"op":"login","sub":"SA"},
  {"op":"dom.load","var":"head","sql":"select '' as editprop, saleorderq.* from SaleOrderQ saleorderq where saleorderq.id=?","id":1000000003},
  {"op":"dom.rows","dom":"$head","cols":"csocode,cverifier"}
]}
```

## 调用 .NET 组件

U8 新界面背后的 .NET 组件（如总账 `LZW\UFIDA.U8.GL.Rules` 的 `BalanceRule`、`VoucherRule`）不走 COM，用 `net.*` 步骤按反射调用，与桥的总账记账（`co/bridge/src/GlPostNet.cs`）同一套做法。

| `op` | 作用 |
| --- | --- |
| `net.context` | `login` 之后跑一次：按 U8 安装目录的 `LZW`、`LServer`、`Framework`、`U8Framework`、`Interop` 和安装目录本身解析依赖，建 U8 的 `UserData`（连接串 `ConnString4Dn`、`UserName`、`AccID`、`iYear`、`operDate`、`UserId`、`cSubID`），挂到当前线程的 `HttpLoginContext.UserData`。输出 `{"fields":[已设置的字段]}`；可选 `fields` 另设字符串字段（如 `{"cSubID":"GL"}`），连接串、口令类字段不能设；可选 `var` 把这个 UserData 存成不透明句柄。重新 `login` 后要再跑一次 |
| `net.load` | `dir`（上面五个子目录之一）、`assembly`（短名，不带 `.dll`）、`var`：加载 `<u8Home>\<dir>\<assembly>.dll`，输出程序集全名和文件版本 |
| `net.new` | `assembly`（`net.load` 得到的变量）、`type`（类型全名）、`var`，可选 `args`：按参数个数和类型挑构造函数 |
| `net.call` | 实例方法给 `target`，静态方法给 `assembly` + `type`；`method`，可选 `args`、`byref`（按引用参数的序号，写回 `$变量`，输出 `refs`）、`var`、`tolerate`、`max`。重载按参数个数和可转换的类型挑，输出 `signature` 写明选中的是哪个 |
| `net.get` / `net.set` | 读、写公共属性或字段（`prop`，`set` 另有 `value`），实例或静态同上 |
| `net.methods` | 列出类型的公共方法（名字、参数类型、返回类型）和构造函数，可选 `name` 只列同名的；只读，用来发现签名 |

参数在 `call` 的编码之外另有：`{"strings":[…]}` → `List<string>`，`{"string[]":[…]}` → `string[]`，`{"dict":{…}}` → `Dictionary<string,object>`（值为字符串、数字或布尔），`{"null":"类型名"}` → 指定类型的 null（用来区分重载）。数字只转数字，字符串不转成数字。结果按类型输出：标量原样；`DataTable` 给 `columns`、`count` 和前 `max` 行（缺省 20）；`DataSet` 逐表；列表、字典给 `count` 和前 `max` 项；其他对象给类型名和公共属性、字段（只展开一层，最多 60 个）。像连接串的字符串（含 `Password=`、`Pwd=`、`User ID=`）一律输出 `***`。U8 抛的异常输出内层异常的 `message` 和 `type`。

例：读汇兑损益试算（只读）。账套 801 的测试通道。

```json
{"steps":[
  {"op":"login","sub":"GL"},
  {"op":"net.context"},
  {"op":"net.load","dir":"LZW","assembly":"UFIDA.U8.GL.Rules","var":"rules"},
  {"op":"net.methods","assembly":"$rules","type":"UFIDA.U8.GL.Rules.BalanceRule","name":"GetHdSyTrialData"},
  {"op":"net.new","assembly":"$rules","type":"UFIDA.U8.GL.Rules.BalanceRule","var":"br"},
  {"op":"net.call","target":"$br","method":"GetHdSyTrialData","args":["11",{"strings":["1002"]},{"bool":false}],"max":10}
]}
```

- `net.new`、`net.call`、`net.set` 会执行 U8 的代码，按写步骤对待（见下节）；`net.context`、`net.load`、`net.get`、`net.methods` 是读步骤。上例 `GetHdSyTrialData` 本身只读，但 `net.new` / `net.call` 仍要求调试会话开着。
- **`trans.*` 管不到 .NET 组件。** U8 的 .NET DAL 按 `ConnString4Dn` 自己开 `SqlConnection`，不在登录连接 `$conn` 的事务里；`trans.rollback` 撤不掉它写的数据。.NET 写步骤的试跑只靠调试会话结束时的还原。
- 调用都在探针主线程上（STA）。弹窗类的界面方法不要调；真卡住了由 `timeout_s` 终止。

## 调用本机 HTTP 服务

`http.post` 向 U8 自己在本机开的 HTTP 服务发一个 JSON POST（例如带登录令牌的接口）。

| 字段 | 说明 |
| --- | --- |
| `url` | 必填，只能是 `http://localhost:<端口>/…` 或 `http://127.0.0.1:<端口>/…`（端口必给），别的一律拒绝（「只允许本机地址」）；不跟重定向，不走代理 |
| `body` | 必填，字符串（JSON 文本，UTF-8，最大 1 MiB）或 `$变量` |
| `headers` | 可选，`{名字: 值}`，值可以是 `$变量`（如登录令牌）；`Content-Type`、`Host`、`Content-Length` 等由探针设置的头不能指定。输出里只打印头的名字，不回显值 |
| `var` | 可选，把完整响应体字符串存进变量；响应体像口令、连接串时不存，输出带 `"var_refused":true` |
| `max` | 可选，输出里 `body` 的截断长度，1–20000，缺省 4000；截断时输出 `"truncated":true` |
| `timeout_s` | 可选，1–300 秒，缺省 60；超时报 `http_timeout`。看门狗比它多等 15 秒，再不返回才按 `step_timeout` 终止进程 |
| `tolerate` | 可选，连接失败、超时这类错误后继续（退出码 2） |

输出 `{"ok":true,"status":200,"headers":{"Content-Type":"…"},"body":"…"}`，请求用 `Content-Type: application/json; charset=utf-8`。**非 2xx 不是错误**：照常输出 `status` 和 `body`；只有连不上、超时、响应超过 4 MiB 才报错。`body` 经同一套口令、连接串擦除规则处理，命中就整个换成 `***`。

```json
{"op":"http.post","url":"http://127.0.0.1:8080/api/ping","headers":{"Authorization":"$token"},"body":"{\"a\":1}","var":"resp"}
```

`http.post` 按写步骤对待（同 `net.call`，见下节）：调试会话开着、两个快照都在、看门狗还有 5 分钟以上才执行，并受写入预算约束。

## 安全

- **只用测试账套。** 账套固定为配置里的测试账套，且必须在已安装的桥的 `allowedAccounts` 里；脚本里的 `acc` / `account` 只能是它或省略。
- **会改 U8 的步骤**（`call`、`trans.*`、`dom.set`、`net.new`、`net.call`、`net.set`、`http.post`）只有在调试会话开着、两个快照都在、看门狗至少还有 5 分钟时才执行；脚本含这类步骤时，`comprobe.exe` 还按看门狗剩余时间算一个写入预算（到点前 3 分钟为止，最多 900 秒），每个写步骤前核对，超出就停下。会话结束时测试账套照常还原，探针写进去的数据不会留下。
- **口令只走 stdin。** 口令从测试操作员凭据文件（`account.operator_file`，权限必须是 `0600`）读出，放在 stdin 的第一行，后面才是脚本；没有命令行口令参数，脚本里不能写口令，输出里的口令换成 `***`。
- **不输出连接串。** 脚本和输出里都不要打印登录所用的数据库连接串（含账号口令）。口令、登录连接串、`$sysconn` 的连接串、`ConnString4Dn` 和从连接串里拆出的数据库口令（都不分大小写），以及任何含 `Password=` / `Pwd=` / `User ID=` 的字符串，出现在结果（含字典的键）里都整串换成 `***`，出现在报错里就地换成 `***`；这类字符串（包括装在字符数组、数组、列表、字典里的）也不能存进变量（报 `secret_refused`）。
- **带密句柄只能当参数。** 带密的 .NET 对象（U8 的 `UserData`；公共字段、属性的名字像连接串、口令的类型；公共字段或公共字符串属性的值是口令、连接串或别的带密对象的 U8 对象；拿带密句柄当参数的 .NET 调用返回的对象。私有成员和普通方法不算，`BalanceRule` 之类服务对象照常能调）可以存成**不透明句柄**，只能当参数传给 COM 组件或 U8 自己的 .NET 类型（如把 `net.context` 的 `var` 交给门户代理的 `LoginEx`），输出只给 `{"type":…,"opaque":true}`。它不能当 `call` / `get` / `set` / `net.call` / `net.get` / `net.set` / `dict.*` 的目标（`net.methods` 只列签名，可以），也不能传给框架方法（mscorlib、`System.*`、`Microsoft.*`、`Newtonsoft.*`）。
- **反射、序列化类型不能用。** `System.Type`、`System.Reflection.*`、各种序列化器、`Marshal`、`Activator`、委托等不能当目标，也不能 `net.new`。
- **口令类成员一律不碰。** 名字含 conn / pwd / password / ufdbname / secret / credential 的属性、字段在任何对象上都不能 `get` / `set` / `net.get` / `net.set`，它们的 `get_` / `set_` 访问器也不能 `call` / `net.call`（普通方法名不管），`dict.get` 也不能取这样的键，`dict.rows` 里这样的键的值输出 `***`（token 不算：门户模拟要传用户令牌）。
- `sql` 步骤只打印查询结果。`net.context` 只把连接串写进 U8 的 `UserData`，不进变量表、不输出；`net.*` 输出里像连接串的字符串换成 `***`。
- 探针不写 U8 安装目录，也不在远程工作目录之外删文件。
- `build`、`session open`、`close` 等要独占通道锁，与 `run` 互斥；谁后到谁直接报错退出。

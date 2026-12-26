# 测试

本项目的测试分五层：

| 层 | 运行位置 | 是否连接 U8 |
| --- | --- | --- |
| 离线单元测试（各组件） | 开发机、CI | 否 |
| 模拟桥（`co/simbridge`，见[开发](development.md#simbridge)） | 开发机、CI | 否；不能证明在 U8 上可行 |
| 桥的自检：`--selftest`、`--check-signatures`、`--check-config` | U8 应用服务器（`--selftest` 也可在任何 Windows 上） | 否（只读注册表和本机配置） |
| 在测试账套上手工验证（第 3 节） | 测试环境 | 是，仅限测试账套 |
| 自动回归 `co/e2e`（第 4 节） | 开发机经 SSH 驱动 U8 测试服务器 | 是，仅限专用测试账套，结束时快照还原 |

贡献者在测试账套上按第 3 节的手工步骤或第 4 节的自动回归验证改动（`CONTRIBUTING.md`）；开发中的日常验证运行改动相关的单元测试（第 1 节），提交前或发版前运行自动回归；账套、操作员和数据由贡献者自行准备。自动回归所需的服务器条件较多（见 4.1），不具备时采用第 3 节。

## 1. 离线单元测试

在仓库根目录运行，均不连接任何服务器；`./dev.sh test`（Windows 为 `dev.ps1 test`）依次运行除桥以外的全部套件：

| 组件 | 命令 |
| --- | --- |
| API 服务 | `cd api && uv run pytest -n auto` |
| Python 客户端 | `uv run --no-project --python 3.12 --with cryptography python -m unittest discover -s co/client/tests -t .` |
| 模拟桥 | `uv run --no-project --python 3.12 --with cryptography python -m unittest discover -s co/simbridge/tests -t .` |
| MCP 服务 | `python3 -m unittest discover -s mcp/tests -t mcp`（只用标准库，Python 3.10 及以上） |
| 事件服务 | `cd events && uv run pytest`（假桥、假 Redis） |
| 桥 | Windows 上 `pwsh scripts/ci/build-cs.ps1`：编译并运行 `--selftest` |
| 仓库脚本（公开前扫描） | `python3 -m unittest discover -s scripts/tests` |

- API 测试数量较多，开发中可仅运行改动相关用例，提交前运行全量（CI 亦运行全量）：

  ```bash
  cd api
  uv run pytest tests/test_co_reports_work.py   # 指定文件；-k <关键字> 按名称筛选
  uv run pytest --lf                            # 只重跑上次失败的用例
  uv run pytest -n auto                         # 全量
  ```

- 客户端测试单进程较慢，可改用 pytest 并行：`uv run --no-project --python 3.12 --with cryptography --with pytest --with pytest-xdist python -m pytest -q -n auto co/client/tests`。
- API 测试中有一条核对 `mcp/u8co_mcp/routes.json` 与 API 路由表一致。
- 协议测试向量在 API、客户端和桥的 `--selftest` 中各有一份，修改时三处须同步（`architecture.md`「桥协议」）。

CI（`.github/workflows/ci.yml`）在每次推送和拉取请求上运行代码质量门禁、上述各组件的单元测试，以及桥在 Windows 上的编译和自检。

## 2. 桥的自检

在 U8 应用服务器上以管理员身份运行（路径按实际安装目录替换）：

```powershell
$exe = "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe"
& $exe --selftest
& $exe --check-config
& $exe --check-signatures
& $exe --check-signatures --strict   # 有不通过项时退出码 2
$root = "$env:ProgramData\U8Co\u8co"
& $exe --check-compat --root $root                # U8 兼容性自检（服务器侧各范围），输出 JSON；必须给 --root
& $exe --check-compat --root $root --strict       # 摘要不是 ok 时退出码 2
```

| 命令 | 检查内容 | 退出码 |
| --- | --- | --- |
| `--selftest` | 密钥派生、口令解密、签名的测试向量，以及桥内部各模块的自检。不连 U8、不读 `secret.hex` | 0 通过，1 失败 |
| `--check-config` | 加载 `config.json` 和密钥，做与服务启动相同的全部检查（运行目录与文件权限、白名单、各开关），并打印生效的取值 | 0 通过，1 失败 |
| `--check-compat` | U8 兼容性自检的服务器侧各范围（COM 签名、组件与程序集文件、EAI 报文文件、已装补丁）与已接受的基线比较，打印状态 JSON。只读：不登录 U8、不写注册表，不需要停服务；账套库结构探测要登录，用 `compat/check` | 0；带 `--strict` 且摘要不是 `ok` 时 2 |
| `--check-signatures` | 对桥用到的每个 ProgID 读取已注册的类型库，与桥内置的期望表对比成员、参数个数、可选尾参数和按引用位置。只读：不创建对象、不登录 U8、不写注册表，不需要停服务 | 0；带 `--strict` 且有不通过项时 2 |

输出格式、各状态的含义和服务启动后的后台自检见 [签名自检](manual-install.md#签名自检)。U8 升级或打补丁之后应先运行一次 `--check-signatures`，再检查兼容性自检（`--check-compat`，或经 API `compat/status`）；核对无误后使用 `--compat-accept` 接受新基线，步骤见 [configuration.md](configuration.md)「兼容性自检」。

## 3. 在你自己的 U8 测试账套上验证

写操作仅在专用测试账套上验证，切勿在正式账套上执行。

### 准备

1. 使用 U8 系统管理将一份账套备份引入为新的账套号（示例为 `801`），仅用于测试。改动前请 DBA 做完整备份，以便随时恢复。
2. 在测试账套中建一个测试操作员（示例 `op001`），授予被测模块的功能权限和数据权限。
3. 桥的 `allowedAccounts` 仅放测试账套；需要测试第二级写入时，再设置 `enableReplicatedWrites: true` 并将测试账套加入 `testAccounts`（`configuration.md`）。正式账套切勿加入 `testAccounts`。
4. 本机按 `configuration.md` 配置客户端（桥地址与共享密钥），本机 IP 须在桥的 `allowedClients` 中。

涉及字段权限、记录权限的改动，另备一个非账套主管的测试操作员（示例 `op002`）并在 U8 中配置相应的权限对象，用它和 `op001` 分别执行同一读取，核对 `masked_fields` 与返回值。

### 步骤

```bash
CLI="uv run --no-project --python 3.12 --with cryptography python -m co.client.u8co_client"
$CLI health
$CLI login-check --acc 801 --year 2026 --operator op001 --date 2026-01-31
$CLI meta
$CLI load --acc 801 --year 2026 --operator op001 --date 2026-01-31 --type sale_order --id 9000000003
```

口令只从终端读取。之后按下列顺序验证要使用的每一种写操作：

1. **健康检查。** `health` 的 `signatures` 应为 `ok`；不是时先处理 `--check-signatures` 报告的问题。
2. **读取。** 先读出要操作的单据，记下状态和来源单据的累计数（已领量、入库量、开票数、到货数等）。
3. **预演。** 对写命令加 `--dry-run`（或请求体 `dry_run: true`），核对返回的 `docs`，再读一次，确认单据和累计数均无变化。
4. **写入。** 去掉预演执行，带幂等键（`--idempotency-key`）；在 U8 客户端中核对结果（审核人、审核时间、累计数量、凭证）。
5. **反向操作。** 弃审、删除新建或生成的单据，确认来源累计数回到原值。
6. **拒绝路径。** 对已是目标状态、被下游引用或不满足门槛的单据重复操作，应返回 409 `state_mismatch` 或相应错误码，且 U8 中无变化。

测试结束后用备份恢复测试账套，或在 U8 中清理测试数据。切勿将测试账套的真实数据、截图或日志提交到仓库。

## 4. 自动回归（`co/e2e`）

`co/e2e` 将第 3 节的手工验证自动化：从开发机经 SSH 驱动 U8 测试服务器，对测试用桥服务按用例登记表执行全部路由（读取、预演、写入、反向操作、拒绝路径），结束时将测试账套还原至初始状态，并以逐表指纹核验。用例清单、用例写法和调试会话细节见 [`co/e2e/README.md`](../co/e2e/README.md)。

一轮回归依次执行：

1. 只读预检：SSH、桥服务、两个库的状态和权限、快照所在盘的空闲空间。
2. 为 `UFDATA_801_2024` 和 `UFMeta_801` 建数据库快照，并登记看门狗计划任务：到期仍未还原时，自动停止桥、从快照还原并重新启动桥。
3. 从快照中取两个库每个用户表的行数和校验和作为基线指纹（与下一步并行执行，在运行用例前完成）。
4. 将本机桥源码（`co/bridge/src`）上传至服务器编译、自检，替换服务的 exe；服务器上已是同一份源码时跳过。
5. 对桥执行用例。
6. 无论成败：停服务，从快照还原，在还原会话中取指纹与基线比对，删快照，启服务。

退出码 0 仅在每条用例均为 PASS 或 N/A、且还原后的指纹与基线一致时出现。账套中缺少用例所需单据时：必需挑单未命中记 SKIP（不计为通过，整轮退出码非 0）；可选用例记 N/A；通道配置了 `account.sparse_samples: true`（见 4.5）时，必需挑单未命中亦记 N/A。挑单均通过 SQL 实时查询，不硬编码单据号；固定编码取自测试数据文件，缺失时同样记 SKIP。

### 4.1 前提

以下各项均为必需前提；缺少任一项时，回归在预检阶段即中止（`--dry-run` 仅执行预检，不写入账套）。不具备上述条件（无 SQL Server 快照、无法 SSH 至 Windows、无法替换桥）时，采用第 3 节的手工步骤。

- [ ] **U8 服务器（Windows）**：U8 和桥已按 `manual-install.md` 安装完成，桥为 Windows 服务。回归会**替换该服务的 exe**（仅写入 `<bridge.root>\bin\` 下的 exe、exe.config 及其 `.prev`），因此必须是专用测试桥，不得指向正式桥。
- [ ] **OpenSSH 与权限**：OpenSSH Server 仅允许密钥登录。SSH 用户（`server.ssh_user`）必须是 Windows 服务器上的本地管理员（Administrators 组成员），须具备停启桥服务、登记最高权限计划任务及「作为批处理作业登录」权限（S4U 看门狗任务所需）。服务器须安装 PowerShell 7 和 `sqlcmd`。
- [ ] **SQL Server 权限**：版本支持数据库快照（Enterprise、Developer，或 2016 SP1 以上的 Standard）。运行回归的 Windows 身份（`server.windows_principal`，留空时使用 SSH 用户）须是两个测试库的所有者、有 `CREATE ANY DATABASE`、**不是** sysadmin，且对其他 U8 库（`UFDATA_*`、`UFMeta_*`、`UFSystem`、`UFModel`）无访问权；预检逐项核对。授权模板见 `co/e2e/remote/grant-lane.sql.example`，由 sysadmin 执行一次。快照所在盘至少 2 GiB 空闲。
- [ ] **签名还原过程（按需）**：U8 应用服务器以 `sa` 连接测试库时，连接池可能在 `SINGLE_USER` 之后抢占唯一连接，导致还原反复重试甚至失败。此类服务器由 sysadmin 安装一次 `scripts/lane/install-release-proc.sql`，见 [`scripts/lane/README.md`](../scripts/lane/README.md)；未安装亦可运行，预检仅输出警告。
- [ ] **专用测试账套**：例如 `801`，由 U8 系统管理引入，仅用于测试。桥的 `allowedAccounts` 仅包含该账套（预检核对），`testAccounts` 包含该账套并设置 `enableReplicatedWrites: true`（`configuration.md`）。账套须先通过体检 `reports/account_readiness`；空账套见 4.6。
- [ ] **测试操作员**：`op001`（账套主管或具备各被测模块的功能权限和数据权限，并关联人员，供审批用例使用）。字段权限和记录权限用例另需非主管操作员 `op002`；未配置时相关用例记 N/A。
- [ ] **本机**：Python 3.12 与 `uv`，到服务器的 SSH 私钥和 `known_hosts`，桥的共享密钥文件（`bridge.secret_file`）；凭据文件权限必须为 `0600`。
- [ ] **时间**：回归反复登录 U8，白天可能与业务用户争用许可点数；缺省的业务时间护栏会拒绝在业务时间内启动（见 4.7）。

### 4.2 配置

三个本机文件，路径均可在配置中修改；环境变量 `U8CO_E2E_CONFIG` 可切换配置文件，多通道即依赖该变量。配置中出现未识别的键（含拼写错误）时直接报错，不静默回退至缺省值。

| 文件 | 来源 | 内容 |
| --- | --- | --- |
| `~/.config/u8co/e2e.json` | 复制 `co/e2e/e2e.example.json` | 服务器、SSH、SQL、账套、快照、桥、报告目录、看门狗、业务时间 |
| 操作员凭据（`account.operator_file`） | 手动创建 | `{"acc": "801", "year": "2024", "operator": "op001", "password": "…"}`，`acc` 必须等于配置的测试账套；权限 `0600` |
| 测试数据（`testdata.file`） | 复制 `co/e2e/testdata.example.json` | 账套中的固定编码（科目、部门、收发类别、档案模板等）；缺少某个键时，依赖该键的用例记 SKIP |

配置键（缺省值见样例；带 * 的必填）：

| 键 | 含义 |
| --- | --- |
| `server.host`*、`ssh_user`、`windows_principal` | 服务器地址；SSH 用户；执行 SQL 与计划任务的 Windows 身份（留空则使用 SSH 用户） |
| `server.remote_root`、`u8_home`、`pwsh`、`timezone` | 服务器上的回归工作目录（脚本、快照、标记；由回归程序自动创建并收紧权限）；U8 安装目录（不作修改；与回归目录不在同一磁盘时，不触及该磁盘）；PowerShell 7 路径；业务时间所用时区 |
| `ssh.key`、`known_hosts`、`control_dir` | 私钥、已知主机文件、SSH 复用连接目录（留空则不复用） |
| `sql.server`、`port`、`service`、`sqlcmd` | SQL Server 实例、端口、Windows 服务名、服务器上的 `sqlcmd` 路径 |
| `account.code`*、`year`* | 测试账套号（3 位数字）和启用年度；库名默认 `UFDATA_<账套>_<年度>`、`UFMeta_<账套>`，可用 `data_db`、`meta_db` 覆盖 |
| `account.denied`* | 禁止访问的账套号数组；无限制时写 `[]`，测试账套本身出现在其中属配置错误 |
| `account.operator_file`、`perm_operator_file`、`perm_evaluator_file` | 测试操作员；字段权限用例所用非主管操作员；权限核对所用评估操作员（后两者留空时相关用例记 N/A） |
| `account.foreign_probe` | 「账套不在允许列表」用例所用账套号；留空则取 `denied` 的第一个 |
| `account.seedable`、`sparse_samples` | 允许 `close --keep` 和造数；未命中必需单据时记 N/A。两者均要求设置顶层 `lane` |
| `snapshot.suffix`、`task_prefix` | 快照库名后缀；看门狗和 S4U 探测计划任务的名字前缀 |
| `bridge.url`、`port`、`root`、`service_name`、`secret_file` | 桥地址（形如 `http://主机:端口/u8co`，端口等于 `port`）、端口、运行目录、服务名、共享密钥文件 |
| `report.dir` | 报告和会话标记的本机目录 |
| `watchdog.run_minutes`、`session_minutes` | 回归和调试会话的看门狗时长（10–120 分钟） |
| `business_hours`* | 业务时间护栏，见 4.7；写 `null` 才是不设护栏 |
| `lane`、`seed` | 通道名（4.5）；造数覆盖值（4.6） |

### 4.3 运行

```bash
RUN="uv run --no-project --python 3.12 --with cryptography python -m"
$RUN co.e2e.run_e2e --dry-run                      # 只读预检和指纹，不建快照、不登录 U8
$RUN co.e2e.run_e2e --cases health,login           # 先验证桥可达、签名正确、能登录
$RUN co.e2e.run_e2e                                # 完整回归
$RUN co.e2e.run_e2e --changed-since origin/main    # 只跑与改动相关的用例（开发自测）
```

先执行 `--dry-run`，再运行 `--cases health,login`，两者均通过后再运行完整回归。`--cases` 为逗号分隔的用例名，名称不在登记表中则直接退出；`--watchdog-min N` 修改看门狗时长（缺省 25 分钟）；`--serial` 串行执行，`--jobs N`（1–8）并行执行互不冲突的用例，属试验性选项，仅用于开发自测；`--force-deploy` 无论源码是否变化均重新编译、替换程序并重启桥。`--changed-since` 仅为过滤器，不能代替完整回归。

报告在 `report.dir` 下按时间命名的目录中：`report.md`、`report.json` 及每一步的日志，含每条用例耗时、指纹比对结论（`rollback_verified`）和失败原因；口令和共享密钥不会写入。

**调试会话。** 执行与回归相同的预检、快照、看门狗和快照指纹，随后暂停，供手工调用、执行 SQL 查询或在开发中反复验证同一批用例：

```bash
$RUN co.e2e.session open [--watchdog-min 120]
$RUN co.e2e.session call v1/login-check              # 补上测试凭据；call health 同理
$RUN co.e2e.session sql --query "SELECT TOP 1 ID FROM SO_SOMain"
$RUN co.e2e.session extend --minutes 60              # 延长看门狗，会话从打开起最长 240 分钟
$RUN co.e2e.session reset                            # 回到快照基线，会话保持打开
$RUN co.e2e.run_e2e --in-session --cases sale-order-cycle   # 在会话里跑用例，不快照、不还原
$RUN co.e2e.session close                            # 还原、核对指纹、删快照
```

`session` 另有 `status`、`deploy`、`audit`。`sql` 仅可连接测试账套的两个库；`sql`、`call`、`deploy` 执行前均会确认快照存在且看门狗剩余时间不少于 5 分钟。未执行 `close` 时，看门狗到期仍自动还原。`--in-session` 的结果不证明已还原，仅用于开发自测。

### 4.4 还原核对

还原结果以报告中的 `rollback_verified` 为准。指纹不一致时，须保留快照并按报告中的人工步骤处理，切勿先删除快照。`UFSystem` 不在快照内：登录记录、主键计数等不会被还原，仅留下主键断号。

### 4.5 多条通道

一条通道 = 一个测试账套 + 一个测试桥服务 + 一份配置文件。多条通道可在同一台服务器上并行开启会话或运行回归，使用 `U8CO_E2E_CONFIG=<配置文件>` 选定通道。

每条通道须具备独立的：账套（`802`）、Windows 登录（SSH 用户，如 `u8co-ops-802`，且仅可访问对应的两个库）、桥服务（运行目录、服务名、端口）、`remote_root`、`snapshot.suffix`、`snapshot.task_prefix`、`report.dir`。以 `co/e2e/lane.example.json` 为样本，顶层写 `"lane": "l802"`（通道标记，2–12 位小写字母或数字）。设置 `lane` 时，加载配置会检查上述名称不得沿用缺省值且须含账套号或通道名，端口不能是 18089，`ssh_user` 不能是缺省值，否则逐项报错。此项仅为防配置错误的启发式检查；开启会话前须用 `session status` 核对各通道输出的指纹（`lane_*`），同一台服务器上须两两不同。

**分片回归 `co.e2e.multi`。** 每条通道启动一个 `run_e2e` 子进程并行执行，将全量用例按分片表分配至各通道，最后合并报告：

```bash
$RUN co.e2e.multi --lane main=~/.config/u8co/e2e.json
$RUN co.e2e.multi --lane main=~/.config/u8co/e2e.json --lane lane2=~/.config/u8co/lanes/802.json
```

- `--lane 通道名=配置文件` 中的通道名（如 `main`、`lane2`）为分片表中的分片标签，由使用者命名，必须出现在分片表中；它与配置文件顶层 `lane` 的通道标记（如 `l802`）相互独立，不要求相同。无 `co/e2e/shards.json` 时使用 `co/e2e/shards.example.json`：仅含一条通道 `main`（同时为缺省通道），所有用例均分配至该通道，因此单通道可直接执行 `--lane main=…`。
- 使用其他通道名或多条通道时，须配置自定义分片表。先在每条通道各自运行一轮完整回归，再用各自报告生成：

  ```bash
  python -m co.e2e.shard_assign recompute --report main=<main 的 report.json> --report lane2=<lane2 的 report.json> --write
  ```

  不加 `--write` 仅输出差异。第一份 `--report` 的通道成为缺省通道；每条用例分配至报告中 PASS 的通道，多条均 PASS 的按耗时均衡。重新分配后需运行一轮分片回归确认结果。分片表中仅含用例名和通道名，不含账套号和路径；`--assign <文件>` 可指定其他分片表。
- 开始前先检查：各配置可加载、同一台服务器上的通道指纹互不相同、每条通道均分配到用例、不在业务时间内。`--dry-run`、`--watchdog-min`、`--force-deploy`、`--allow-daytime` 原样传给每条通道。
- 合并报告写在第一条 `--lane` 的报告目录下；仅当每条通道均为 PASS（或 N/A）、每个 `rollback_verified` 为 true、且登记表中每条用例至少在一条通道有结果时，结论方为 PASS。`multi` 不接受 `--in-session`。
- 仅有少数用例失败时，使用同一组 `--lane` 加 `--resume <上次合并报告的目录>` 续跑：沿用上次仍有效的结果，仅运行其余用例，合成一份可用于发布的报告。桥源码变更、存在未提交改动、跨天或超过 12 小时均拒绝续跑；条件见 `co/e2e/README.md`「多通道分片回归」。
- 同一台服务器上并行运行多条通道时，各桥的 `cleanOrphanTasks` 均保持缺省值 `false`；各通道快照共用一块盘，按每条通道至少 2 GiB 预留空间；U8 并发登录许可须充足。

`account.sparse_samples: true`（需要 `lane`）用于账套较小、本身缺少部分单据的通道：必需挑单未命中时记 N/A 而非 SKIP。仅放过「挑单查询正常但无结果」；挑单出错、缺少测试数据键、登录失败仍记 SKIP 或 FAIL。

**正式桥保护与发布。** 将正式服务器与正式桥的常规 e2e 配置写入 `~/.config/u8co/release.json`（可用环境变量 `U8CO_RELEASE_CONFIG` 覆盖；缺省文件不存在时不生效，显式设为空串禁用保护，显式设为不存在路径或格式错误时直接报错）后，凡与正式桥同服务器（含主机别名与解析地址）且服务名、桥目录、端口、`remote_root` 或 `task_prefix` 任一相同（或服务名与桥目录同时相同）的配置，均会被 `run_e2e`、`multi`、`session`、`comprobe build` 等入口拒绝。部署正式桥仅可凭多通道门禁报告（`overall == "PASS"`、每条通道 `rollback_verified` 为 true、当前桥源码哈希与门禁部署时一致）执行，并会先持独占锁确认远端空闲（忽略 `business_hours`）：

```bash
$RUN co.e2e.release --gate <合并 report.json> --dry-run   # 只核对门禁与配置，不接触远端
$RUN co.e2e.release --gate <合并 report.json>             # 校验通过后部署正式桥（已是该构建则跳过）
```

**通道池 `co.e2e.pool`。** 并行开调试会话时，可复制 `co/e2e/pool.example.json` 到 `~/.config/u8co/pool.json`（可用 `U8CO_E2E_POOL` 覆盖）按类列出可互换的通道配置，避免撞在忙通道上：

```bash
$RUN co.e2e.pool list                                    # 查看各类通道的本机状态（idle / session / busy），不连 SSH
eval "$($RUN co.e2e.pool open --class main)"             # 顺序挑第一条空闲通道执行 session open 并导出 U8CO_E2E_CONFIG
$RUN co.e2e.session call v1/login-check                  # 后续命令直接沿用该环境变量
$RUN co.e2e.session close                                # 结束时用 session close 还原并释放通道
```

没有空闲通道时立即以退出码 `3` 退出，不排队等待。

### 4.6 空账套造数

账套本身要先准备好（补丁、年度、日历、配置、系统启用、审批流），步骤见 `getting-started.md`「账套准备」和 [`scripts/account/README.md`](../scripts/account/README.md)，每一步用体检核对。之后可以用 `python -m co.e2e.seed` 经 API 补上回归用的基础档案（计量单位、收发类别、结算方式、分类、部门、仓库、人员、客户、供应商、存货等）和一批供用例挑选的单据（订单、出入库、检验单、生产订单、收付款等），并写出这条通道的测试数据文件。它只在满足下面全部条件时运行，否则拒绝，不连服务器：

- 配置里 `account.seedable` 为 `true`（要求写了顶层 `lane`）。
- 有一个由 `session open` 打开的会话。
- `testdata.file` 是这条通道自己的文件：路径里含通道名或账套号，不能是缺省路径。

```bash
$RUN co.e2e.session open
$RUN co.probe.comprobe build                   # 造数的 ato 步骤要用 comprobe.exe，先在服务器上编译好
$RUN co.e2e.seed plan                          # 只读：每一步已存在和待建的对象
$RUN co.e2e.seed run [--only customers,vendors] [--skip 步骤名,…]   # 步骤名由 plan 列出；已存在的跳过，可重跑
$RUN co.e2e.session close --keep               # 核对无误后保留造数结果作为新基线
```

**编码和科目。** 缺省编码为中性测试值，未必符合目标账套的编码方案与科目表。需要时在 e2e 配置的顶层写可选的 `seed` 对象，逐项覆盖（不认识的键拒绝；留空则全部使用缺省值）：

| 键 | 覆盖什么 |
| --- | --- |
| `seed.date` | 造数日期，`YYYY-MM-DD`，须落在账套已建的年度内 |
| `seed.codes` | 部门（5 个）、客户分类、供应商分类、存货分类（上下两级共 2 个）、收发类别（`rd_style`）、结算方式、地区分类、货位的编码 |
| `seed.cycle_codes` | 「新增-修改-删除」用例使用的客户、供应商、部门、仓库、分类、人员、存货编码（各 3 个，账套里必须不存在） |
| `seed.gl` | 费用科目 `expense_account`、应付科目 `payable_account`、银行科目 `bank_account`、现金流量项目 `cash_flow_item` |
| `seed.currency` | 账套本位币名称，缺省 `人民币` |
| `seed.fx_currency` | 外币单据用的币种名称，缺省 `美元`（没有时新建）；写别的币种时它要已在币种档案里 |
| `seed.tax_rate` | 造数单据和存货的税率（数值，0 到 100 以内），缺省 `13` |
| `seed.person` | 业务人员的人事字典值：在职状态 `employ_state`（缺省 `10`）、人员类别 `person_type`（`101`）、用工形式 `employment_form`（`001`） |

没写 `seed.codes.position` 时，货位编码按账套货位编码方案第一级的长度取（两位时为 `01`）。往来受控、银行等科目按科目档案的标志挑，标准科目编码（`1122`、`2202`、`1002` 等）只用来排序。回归用例用到的本位币、外币和缺省税率在每次运行时从账套读取，不需要配置。

**预检。** 写入之前，`seed` 先只读核对：每个编码的位数是否符合账套的编码方案（`GradeDef_Base`）、`seed.gl` 的科目在造数年度的科目表里存在且是末级、现金流量项目存在且未关闭、本位币和账套一致、配置的别的外币已在币种档案里。有不合的一次列出全部，并写明该改 `seed` 的哪个键；不通过时不写入任何数据。

未带 `--keep` 参数直接执行 `close` 时，所造数据随快照还原清除；执行 `close --keep` 后快照即已删除，请 DBA 立即执行一次 `COPY_ONLY` 完整备份。

### 4.7 业务时间和安全护栏

**业务时间。** `business_hours` 必须设置（设为 `null` 表示不设护栏）：

```json
"business_hours": {"days": "1-5", "start": "08:00", "end": "17:30"}
```

`days` 为 ISO 星期（1 星期一到 7 星期日，写成 `1-5`、`1,3,5`）；`start`、`end` 为 `HH:MM`，含开始不含结束，不跨午夜；`tz` 缺省取 `server.timezone`。回归和 `session open` 在该时段内或看门狗时长将进入该时段时拒绝启动；确需在业务时间内运行时须附加 `--allow-daytime`。`--dry-run` 和已打开会话中的 `call`、`sql`、`close` 不受限制。

**安全护栏。**

- 仅操作测试账套：允许的库仅包含测试账套的两个库及本次快照；本机先检查每条 SQL，拒绝其他库名、`EXEC`、`BACKUP`、`RESTORE`、`DROP`、`xp_` 等（防误操作的文本检查，非沙箱）；`account.denied` 必须显式写出。
- 桥侧仅放行测试账套：预检要求桥的 `allowedAccounts` 仅含该账套；非 `testAccounts` 的账套无法执行第二级写入。
- 快照还原是兜底：无论成功、失败或中断均会还原；还原失败时保留快照和看门狗，并在报告中写明人工步骤。
- 看门狗：到期仍未还原时，服务器上的计划任务自动停止桥、还原并重新启动桥；会话未执行 `close` 时亦然。
- 路径和权限：仅在 `server.remote_root` 之下写文件，不触及 U8 安装目录及其所在磁盘；不修改桥的 `config.json`、`secret.hex`，不删除审计日志；SSH 用户应为可信账户（其可修改回归脚本）。
- 同一时刻仅有一个所有者（`run` 或 `session`）持有一条通道；标记、快照或看门狗仍存在时，回归和 `session open` 均会拒绝。

### 4.8 兼容性自检用例 `compat`、`compat-drift`

`compat` 在登记表中紧跟 `login`，串行执行时先于其余用例；并行执行（`--jobs`）时与其他不冲突的用例同在 `login` 之后的一波，可能并行执行，其仅依赖 `login` 成功，不写入账套。对测试账套调用一次 `compat/check`（只读，登录一次，测试操作员须为账套主管），不修改账套、无需还原。

- 通过：调用成功，响应结构正确，且 `signatures`（COM 签名自检）范围不为 `drift`（无不匹配或缺失行）。签名不符表明桥与当前 U8 版本不匹配，必须先处理。
- 说明中记录 `summary`、各范围状态、自动记录条目数和差异总数，失败时另列签名行。组件、程序集、EAI 文件、补丁和账套库结构的差异仅作告警（`summary` 为 `drift`），不影响结果；新装通道无基线，各范围为 `new`，同样通过。
- 桥返回 404（旧版桥无此路由）记 N/A；其余 HTTP 错误（含操作员非账套主管的 403）记 FAIL。
- 所有通道均可运行，用例本身不依赖测试数据。分片表顶层的 `everywhere` 已列出该用例，每条通道均会执行，从而校验各通道桥的 COM 签名。显式选用例时（`--cases`）与所有需登录的用例一样须同时列 `health,login`（如 `--cases health,login,compat`），不会自动补全；仅列 `compat` 会因登录未成功而记 SKIP。
- 观察型用例：PASS 时报告中保留 `summary`、各范围状态、自动记录数和差异总数，不仅限于用例标题。`--changed-since` 在修改了桥的 `Compat*.cs`、`Sig*.cs`、客户端或 API 的兼容性自检文件时选中该用例。

`compat-drift` 在测试账套中修改库结构，核对 `compat/check` 准确报出变化后再恢复：

- 改动仅经会话 SQL 通道执行，服务器在每条 SQL 前核对快照和看门狗，缺失时拒绝。
- 通道的桥须有可比基线：部署后先运行一次 `compat/check`，再执行 `--compat-accept`。无基线时记 N/A。
- 分片表中仅在一条通道运行，独占执行。

### 4.9 挑单排除登记与单据一致性核对

挑单为避开某类业务数据而添加的过滤（例如仅挑选不带收付款协议的发货单），会导致回归静默跳过该类真实数据。每个此类过滤均在 `co/e2e/casespec/exclusions.py` 登记一次：过滤函数、调用该函数的挑单模块、原因，以及仍覆盖该类数据的用例；类别为 `covered`（有用例覆盖）、`u8_rule`（U8 本身不允许）或 `gap`（暂无用例，注明缺失项）。单测核对登记的用例名均存在，亦核对挑单模块与登记一致：新增挑单调用了已登记的过滤函数而登记中未列出时单测失败。新增或移除挑单过滤时须同步更新登记。

回归中每个步骤（含自定义步骤）新建或生成销售订单、发货单、退货单或销售发票后、清理前，均会调用桥的只读路由 `vouchers/parity` 复查这些单据；存在违规或新建单据出现在 `missing` 时即判该用例失败，说明以 `parity` 开头并列出规则、字段、行、应为值和实际值。预演不登记；桥无此路由（404）的通道跳过核对并在标准错误输出提示一次，不判失败。

### 4.10 每日设置监视

U8 中的设置（单据模板、参照视图的列、自定义项、选项、协议和银行档案）被修改后，桥的取值和生单可能随之变化。`python -m co.e2e.settings_watch` 每天夜间读取一次正式账套的设置指纹，检测到变更时，将生产当前全部可复制设置数据（不仅限于变更部分）复制至测试通道，重跑销售用例并将验证结果推送至监控，通道随后还原；结构类变化（视图、自定义项列）无法复制，报「需人工同步」并持续推送 down，直至人工同步后执行 `settings_watch ack`。读取生产使用桥的只读 GET 路由（无需操作员口令），不影响生产写入。配置了 `perm_check` 时，每轮另调用 `perm/check_operations` 检查已开放的写入操作与 `perm_check.operators` 清单，若存在操作员不存在、已停用、缺少 U8 功能权限、清单中的操作编号无登记依据或未检查到任何操作员，均推送 down。配置键、通道与正式账套的对应方法、systemd 定时器和监控的部署见 [`co/e2e/README.md`](../co/e2e/README.md)「每日设置监视」。

### 4.11 组合模式

`run_e2e` 和 `multi`（原样透传给每条通道）支持组合事务验证开关；均不传时回归行为、调用和报告逐字节不变：

- `--compose`：启动时从桥 `meta` 的 `features.compose` 读取一次准入登记表。用例发出的每一笔已准入、非预演、无幂等键的写调用 `W`（不含 `transactions` 自身）自动改包为 `[compose/probe, W]` 经 `/u8co/v1/transactions` 执行，再拆出 `steps[1].result` 或 `step == 1` 的错误（去掉 `step`、`path`、`rolled_back`）还给用例；探针步骤（`step == 0`）或非等价外层包装错误按框架错误 `500 compose_wrapper_error` 报告并记为码不符。非准入写、预演写（`dry_run: true`，因组合预演响应形状与单调用不同）和带幂等键写（`idempotency_key`，因幂等键按路由登记，避免影响 `idempotency/get`）仍独立调用并计为非组合；只读调用独立执行，仅记聚合计数不写入逐次写调用表。报告附逐次写调用是否走组合及按 `(route, type, op)` 的组合次数和失败码差异汇总；任何响应码不符都会使本次运行判定失败。
- `--compose-negative`（隐含 `--compose`，须串行，拒绝 `--jobs > 1`）：在每笔预期成功的准入写 `W` 之前先做回滚证明——第一轮执行 `[W, compose/fail]`，断言 409 `compose_test_fail` 且 `rolled_back: true`，取回非空的 `detail.written_tables`；第二轮经通道 SQL 核对所有列出的表并取 `COUNT_BIG(*)` 与 `CHECKSUM_AGG(BINARY_CHECKSUM(*))`，再次执行 `[W, compose/fail]` 后复核校验和必须完全一致，通过后再按 `--compose` 正常执行 `W`。若 `written_tables` 缺失或为空、任意表在库中未找到、或超过表行上限（缺省 `2000000`，可用 `--compose-row-cap N` 调高），用例直接判失败（`rollback_unproven`）；若前后校验和不一致，判失败（`rollback_leak` 并点出表名）。回滚泄漏、未证实或证明失败都会直接令本次运行以非零退出码失败。
- **已知限制与开销**：`--compose` 为每笔准入写多执行一步轻量临时表探针，总耗时与常规回归接近；`--compose-negative` 每笔预期成功的准入写多执行两轮写后回滚及受控表校验和，耗时显著增加且必须串行（避免并行写干扰共享表校验和），建议在发版或新增准入路由时专门运行。另需注意：`BINARY_CHECKSUM(*)` 忽略 `text`/`ntext`/`image`/`xml` 列且 `CHECKSUM_AGG` 理论上可能抵消（行数 `COUNT_BIG(*)` 可稳定捕获增删残留）；若桥在第一轮即发生回滚泄漏，`W` 会在第一轮与第二轮提交后才被 `rollback_leak` 拦停（最终仍由通道快照还原）。

## 5. 文档站点构建 {#docs-site}

文档站点由 `scripts/docs/build-api-site.sh [目录]` 生成，缺省 `dist/api-site/`：先离线导出 `openapi.json`，再由 `scripts/docs/build_site.py`（实现在 `scripts/docs/docsite/`）按 `docs/nav.json` 渲染页面；模板和样式在 `docs/site/`，全部本地，不用 Scalar 或其他前端框架。产物：每页的 `.html` 和 Markdown 原文、`llms.txt`、`catalog.json`、`search-index.json`、`404.html`、`robots.txt`。环境变量 `SITE_URL`（站点根地址）给出时另生成 `sitemap.xml` 并写入 canonical 等绝对地址，`REPO_URL`（仓库地址）给出时指向仓库文件的链接指向仓库；都不给时省略这些内容。页面不访问任何 CDN、字体或统计服务，CSP 只允许同源。页面里有坏链接、坏锚点、未知路由或生成器标记缺数据时构建失败。

`.github/workflows/api-docs.yml` 在 main 分支上 `api/`、`docs/`、`README.md`、`llms.txt`、`scripts/docs/` 有改动时（或手动触发）构建，上传工作流制品 `api-reference`（保留 30 天）。GitHub Pages 可选：仓库可见性为公开、且设置里 Pages 的来源选 GitHub Actions 时另行部署。

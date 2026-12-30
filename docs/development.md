# 开发

本文说明在本地计算机上运行、修改和测试本项目的方法，以及从 fork 构建的步骤。贡献的规则、质量上限和新增单据的步骤见 [贡献指南](../CONTRIBUTING.md)。

## 开始 {#start}

只需要 git 和 [uv](https://docs.astral.sh/uv/getting-started/installation/)（Python 由 uv 准备），不需要 U8：

```bash
git clone <仓库地址>
cd <仓库目录>
./dev.sh run
```

Windows：

```powershell
powershell -ExecutionPolicy Bypass -File .\dev.ps1 run
```

启动后终端会显示 API 地址、开发密钥和一条可以直接执行的 `curl` 示例。修改 `api/u8co_api/` 中的代码后 API 自动重新加载；按 Ctrl+C 停止。

| 命令 | 作用 |
| --- | --- |
| `run` | 启动 API 和[模拟桥](#simbridge)，仅监听本机。`--port`（缺省 8080）、`--bridge-port`（缺省 18090）可指定端口 |
| `run --bridge <连接文件>` | 不启动模拟桥，改为连接测试系统的真实桥，见[连接真实桥](#real-bridge) |
| `test [路径…]` | 运行离线测试；省略路径时运行全部套件。路径可以是文件、目录或 `文件::用例` |
| `check` | 代码质量门禁，参数同 `scripts/check-quality.sh`（如 `check --changed`） |
| `docs` | 生成文档站点到 `dist/api-site` |
| `build-bridge` | 编译桥并自检，仅 Windows，见[修改桥](#bridge) |
| `bridge up\|status\|logs\|down` | 桥的测试实例，仅 Windows，需要管理员，见[测试实例](#test-instance) |

- 两个脚本的子命令相同，由 `scripts/dev/dev.py` 处理；`bridge`、`build-bridge` 在 `dev.ps1` 里实现，只用 Windows PowerShell 5.1 和系统自带组件，不需要 uv。
- `check`、`docs` 需要 bash（Windows 上由 Git for Windows 提供）；`check` 另需 `python3`。
- 密钥等文件在仓库的 `.dev/` 目录，不进版本库；删除该目录即重新生成。
- 开发环境不读取本机已设置的 `U8CO_*` 环境变量。
- 用 VS Code 时，`.vscode/launch.json` 有「API + 模拟桥」和「当前测试文件」的调试配置；`.devcontainer` 提供带 Python 和 uv 的容器。

## 模拟桥 {#simbridge}

模拟桥（`co/simbridge/`）使用真实的[桥协议](architecture.md#3-桥协议)应答，数据在内存中，重启后复原。它**不按 U8 的规则计算，也不能证明某个写入在 U8 上可行**：价税、成本、库存数量、权限、会计期间、审批流和账套选项都不模拟。涉及 U8 行为的改动仍须在测试账套上验证（[测试](testing.md)）。

| 项 | 内容 |
| --- | --- |
| 账套、操作员 | `801`（有示例单据）、`802`（没有单据）；`op001`、`op002`，口令 `demo`。其他账套一律 403 |
| 单据 | `sale_order`、`dispatch`、`sale_invoice`、`purchase_order`、`purchase_in`：读取、批量读取、列表、查询、新增、修改、审核、弃审、删除 |
| 参照生单 | 销售订单 → 发货单 → 销售发票，采购订单 → 采购入库单 |
| 总账凭证 | 读取、列表、新增、修改、审核、取消审核、作废、取消作废、删除 |
| 档案（只读） | `customer`、`vendor`、`inventory`、`warehouse`、`department`、`person`、`account`、`voucher_sign` |
| 其他 | 健康检查、登录检查、`meta`（静态快照）、`meta/accounts`、预演、幂等键和 `idempotency/get` |
| 状态规则 | 已审核或已有下游的单据不能修改、删除；来源须已审核；生单数量不超过来源行的剩余数量；凭证借贷平衡 |

- 支持范围以外的路由、单据类型和字段返回 501 `not_simulated`。
- 健康检查带 `simulated: true`，API 的 `/v1/co/health` 同样显示。
- 只监听 `127.0.0.1`，没有修改监听地址的参数。
- 单独启动：`python -m co.simbridge --port 18090 --secret-file <文件>`（在仓库根目录，需要 `cryptography`）。命令行客户端和外部程序可直接连接。
- 路由的请求字段、可写字段和预演模式取自 `docs/ref/_data/meta.json`，示例数据在 `co/simbridge/data.json`。

## 连接真实桥 {#real-bridge}

```bash
./dev.sh run --bridge test.u8co-connect
```

连接文件（`*.u8co-connect`）含桥地址、共享密钥和账套名单，由[测试实例](#test-instance)的 `up` 生成，或在安装了 U8 连接服务的计算机上使用 `api/windows/export-connection.ps1` 导出（[使用连接文件](manual-install.md#connect-file)）。受口令保护的文件启动时询问口令。

- 写入操作会实际修改 U8 数据，仅可连接专用的测试系统。
- 开发计算机的地址须在桥的 `allowedClients` 和防火墙规则中。
- 文件含共享密钥，不要提交到仓库，用完删除。

## 修改 API {#api}

1. `./dev.sh run`，使用输出的密钥调用待修改的接口。
2. 修改 `api/u8co_api/`。路由、请求和响应模型、读写登记的位置见 [贡献指南](../CONTRIBUTING.md#6-新增单据类型或操作)第 3 步。
3. 运行相关测试：`./dev.sh test api/tests/test_co_routes.py`。
4. 更新 `docs/ref/` 中对应的接口页，运行 `./dev.sh check --changed`。

API 的单元测试使用进程内的假桥；`api/tests/test_simbridge.py` 是 API 经 HTTP 调模拟桥的端到端测试。

## 修改 Windows 宿主程序和离线包 {#windows-host}

API 服务和事件推送服务在 Windows 上各由一个宿主程序运行（`u8co-api-service.exe`、`u8co-events-service.exe`），源码都在 `api/windows/src/`：

- `ServiceSpec.cs` 说明每个服务的模块名、启动参数、健康检查和配置核对命令、停机时限；进程看护、日志、失败恢复和命令行是共用代码。两个程序用同一批源文件编译，只有入口类（`ApiSpec`、`EventsSpec`）不同。
- 用 .NET Framework 自带的 C# 5 编译器编译，约束同[桥](../CONTRIBUTING.md#5-c-约束)。

`api/windows/build-payload.ps1` 生成两个服务共用的离线包：一份 Python、两边的依赖、`u8co_api`、`u8co_events`、`co/client` 和两个宿主程序。`api/uv.lock` 与 `events/uv.lock` 中同一个包的版本不同时停止；升级双方共用的依赖时须同步更新两份锁文件。

在 Windows 上生成离线包后测试宿主程序（第二个脚本需要管理员，会登记一个临时服务，测完删除）：

```powershell
powershell -ExecutionPolicy Bypass -File .\api\windows\build-payload.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\ci\test-api-service.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\ci\test-events-service.ps1
```

事件服务的测试连接模拟桥和本机的推送接收端，不需要 U8。无 Windows 环境时推送至 fork，由 CI 执行相同脚本。

## 修改桥 {#bridge}

桥用 Windows 自带的 .NET Framework 编译器（`csc.exe`，C# 5）编译，不需要 Visual Studio 或 .NET SDK；Windows PowerShell 5.1 即可。

1. 修改 `co/bridge/src/`，遵守 [C# 约束](../CONTRIBUTING.md#5-c-约束)和 `co/bridge/CHECKLIST.md`。
2. 编译并运行内置自检，不需要安装 U8：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\dev.ps1 build-bridge
   ```

   程序在 `co\bridge\out\`。无 Windows 环境时推送至 fork，由 CI 的 Windows 任务编译和自检。
3. 在 U8 应用服务器上安装为[测试实例](#test-instance)运行，用测试账套验证。

### 测试实例 {#test-instance}

修改后的桥可安装为独立的测试实例，与在用实例并存，互不停止、互不覆盖。切勿使用未经验证的程序替换正式桥。在 U8 应用服务器上以管理员打开 PowerShell（5.1 或 7），在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\dev.ps1 bridge up -Accounts 998   # 编译、自检、安装或更新、启动
powershell -ExecutionPolicy Bypass -File .\dev.ps1 bridge status             # 服务状态与健康检查
powershell -ExecutionPolicy Bypass -File .\dev.ps1 bridge logs               # 审计日志和启动错误的末尾几行
powershell -ExecutionPolicy Bypass -File .\dev.ps1 bridge down -Purge        # 卸载，并删除测试实例的运行目录
```

`dev.ps1 bridge` 调用 `co/bridge/test-instance.ps1`，参数原样传递。

- 服务名 `u8co-dev`、运行目录 `%ProgramData%\U8Co\u8co-dev`、端口 18199 固定；被其他安装占用时拒绝执行。
- 账套必须用 `-Accounts` 指定，多个账套写成带引号的 `'998,999'`。在用实例可写的账套默认拒绝，确认后写进 `-ConfirmShared`；在用实例只读的账套，测试实例同样只读。
- 缺省仅本机可调用；其他计算机通过 `-Clients <IP,…>` 指定。
- `up` 生成连接文件 `connection.json`（含共享密钥，仅管理员可读），在管理员窗口执行 `.\dev.ps1 run --bridge <连接文件>` 连接；复制到其他计算机时，将 `bridge_url` 中的 `127.0.0.1` 改为本服务器地址。
- 第二级写入（月末结账、存货核算、期初等）只在给了 `-SecondLevelWrites` 时开放。
- 测试实例缺省不用幂等台账（`idemLedger` 为空串），不与在用实例共用；要验证台账时用 `-IdemLedger <库名>` 给它单独的库。
- 测试实例写的是真实账套数据，只用测试账套。它另占 U8 加密点数。

验证步骤见 [测试](testing.md#3-在你自己的-u8-测试账套上验证)。

## 从 fork 构建 {#fork-build}

安装包和镜像由 GitHub Actions 的 `release` 工作流构建：

1. fork 仓库，在 fork 的 **Actions** 页启用工作流（GitHub 对 fork 默认停用）。
2. 试构建：在 Actions 页手动运行 `release`。它构建全部内容，只作为工作流制品保存，不发布。
3. 正式构建：将根目录 `VERSION` 改为目标版本号，`CHANGELOG.md` 写上同一版本的一节，合并后推送同名标签：

   ```bash
   git tag v1.2.3
   git push origin v1.2.3
   ```

4. 结果：fork 的 **Releases** 页有 Windows 安装文件、amd64 和 arm64 的离线镜像包、`SHA256SUMS` 和组件清单（SBOM）；镜像在 `ghcr.io/<账号>/` 下，部署见 [Linux 部署](linux.md)。镜像包首次发布后是私有的，需要时在包的设置中改为公开。fork 为私有仓库时只构建、不发布。

自动随 fork 变化的内容：镜像地址中的账号、镜像标签里的源码地址、发布页、发布说明中的链接、文档站点地址。镜像名、Windows 服务名和安装目录不变；要与原版并存时，按测试实例的做法另设服务名和目录。安装文件没有代码签名，Windows 会提示发布者未知。

### 版本号 {#version}

版本号后缀标明程序来源：

| 版本号 | 来源 |
| --- | --- |
| `1.2.3` | `release` 工作流由标签构建 |
| `1.2.3+g1a2b3c4` | `release` 工作流手动试构建，后缀是提交号 |
| `1.2.3+local` | 本地编译、从源码运行或自行执行 `docker build` |

API 的版本号在 `/healthz` 的 `version` 和 `/v1/openapi.json`，桥的在健康检查的 `release`，诊断包（`--diagnose`）里的 `health.json` 也有。报告问题时请附上完整版本号。

## 跟上原仓库 {#upstream}

```bash
git remote add upstream <原仓库地址>
git fetch upstream --tags
git merge upstream/main        # 或合并某个发布标签
./dev.sh test
```

- 自定义改动保留在独立分支，尽量新增文件而不是改写已有文件，减少冲突。公司特有的规则放在调用方，不写进桥和 API（[通用层原则](../CONTRIBUTING.md#2-通用层原则)）。
- 合并后先读 `CHANGELOG.md` 的升级事项，再按「先桥、后 API」升级，先在测试实例上验证。
- 通用的修正欢迎提交拉取请求。

## 许可义务 {#license}

本项目按 Apache-2.0 授权，可以修改和商用；分发修改版时须附上 `LICENSE`、保留 `NOTICE` 和原有版权声明，并注明修改过的文件。许可不包含用友的软件和商标，U8 的使用授权由使用者自行取得。

## 文档站点 {#docs-site}

`docs/` 由 `docs/nav.json` 编排，执行 `bash scripts/docs/build-api-site.sh` 生成静态站点（输出到 `dist/api-site/`）。站点带全文搜索，每页另有 Markdown 原文，并生成 `llms.txt`、`catalog.json` 和 `openapi.json` 供程序读取。坏链接、缺失的图片和未知路由使构建失败。

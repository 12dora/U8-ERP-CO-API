# Windows 安装程序

`U8-ERP-CO-API-setup-<版本>.exe`，使用 Inno Setup 6.7 编译。安装程序负责复制文件、收集设置、调用 `co/bridge/` 和 `api/windows/` 下的脚本（`-Json`）并显示结果。服务、权限、防火墙和参数格式规则均在脚本中定义，此处不重复。

填写账套、地址、证书和密钥的页面在进入下一页前，通过 `install.ps1`、`install-api.ps1`、`install-events.ps1` 的 `-ValidateOnly` 核对已填内容；此时程序文件尚未复制，脚本先解压至临时目录（`code/validate.iss`）。无人值守安装在复制文件前执行相同核对。

| 文件 | 内容 |
| --- | --- |
| `setup.iss` | 打包内容、组件、向导文字 |
| `code/*.iss` | 读 JSON、参数、环境检查、页面、核对设置、事件推送（`push-*.iss`）、安装步骤、结果页、导出连接文件、卸载 |
| `build.ps1` | 准备文件目录并编译 |
| `read-connection.ps1`、`check-logins.ps1`、`remove-data.ps1` | 读连接文件；用本机的桥测试事件推送的操作员能否登录；卸载时删除设置或日志 |
| `images/` | 向导图片。`*.svg` 是源文件，改后按 100、125、150、200% 重新导出 PNG |
| `ChineseSimplified.isl` | Inno Setup 的简体中文文字，许可见 `ChineseSimplified.LICENSE.txt` |

## 编译

先分别生成桥、API 离线包和管理工具，再在 Windows 上运行 `installer/build.ps1`。参数 `-Version`、`-OutDir`、`-BridgeDir`、`-ApiDir`、`-ManagerDir` 由 `scripts/ci/build-windows.ps1` 传入，缺省取各部分各自的 `out`。未指定 `-Iscc` 时下载固定版本的官方 Inno Setup 并核对 SHA-256。

## 核对

| 命令 | 内容 |
| --- | --- |
| `tests/compile.sh` | Linux，容器内编译，用占位文件，不联网 |
| `tests/logic.sh` | Linux，在 Wine 上测试 JSON、应答文件、目录和端口的核对、事件推送的账套行、参数引号、环境检查结果的读取 |
| `tests/preview.sh 目录 [100 150]` | Linux，生成各页面的图片（示例数据，只核对布局） |
| `tests/smoke.ps1 -Setup <exe>` | 干净的 Windows，管理员：安装、健康检查、密钥、更新、添加事件推送服务、卸载；使用管理工具自身的类备份、保存写入规则和推送设置（`smoke-manager.ps1`） |

## 无人值守安装

参数和退出码见 [`docs/windows.md`](../docs/windows.md#unattended)。

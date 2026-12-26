# Windows 安装程序

`U8-ERP-CO-API-setup-<版本>.exe`，用 Inno Setup 6.7 编译。安装程序复制文件、收集设置、调用 `co/bridge/` 和 `api/windows/` 下的脚本（`-Json`），显示结果。服务、权限、防火墙和参数格式的规则都在脚本里，这里不重复。

填写账套、地址、证书和密钥的页面在进入下一页前，用 `install.ps1`、`install-api.ps1` 的 `-ValidateOnly` 核对已填内容，这时程序文件还没有复制，脚本先解到临时目录（`code/validate.iss`）。无人值守安装在复制文件前做同样的核对。

| 文件 | 内容 |
| --- | --- |
| `setup.iss` | 打包内容、组件、向导文字 |
| `code/*.iss` | 读 JSON、参数、环境检查、页面、核对设置、安装步骤、结果页、导出连接文件、卸载 |
| `build.ps1` | 准备文件目录并编译 |
| `read-connection.ps1`、`remove-data.ps1` | 读连接文件；卸载时删除设置或日志 |
| `images/` | 向导图片。`*.svg` 是源文件，改后按 100、125、150、200% 重新导出 PNG |
| `ChineseSimplified.isl` | Inno Setup 的简体中文文字，许可见 `ChineseSimplified.LICENSE.txt` |

## 编译

先分别生成桥、API 离线包和管理工具，再在 Windows 上运行 `installer/build.ps1`。参数 `-Version`、`-OutDir`、`-BridgeDir`、`-ApiDir`、`-ManagerDir` 由 `scripts/ci/build-windows.ps1` 传入，缺省取各部分自己的 `out`。没有给 `-Iscc` 时下载固定版本的官方 Inno Setup 并核对 SHA-256。

## 核对

| 命令 | 内容 |
| --- | --- |
| `tests/compile.sh` | Linux，容器内编译，用占位文件，不联网 |
| `tests/logic.sh` | Linux，在 Wine 上测试 JSON、应答文件、参数引号、环境检查结果的读取 |
| `tests/preview.sh 目录 [100 150]` | Linux，生成各页面的图片（示例数据，只核对布局） |
| `tests/smoke.ps1 -Setup <exe>` | 干净的 Windows，管理员：安装、健康检查、密钥、更新、卸载 |

## 无人值守安装

参数和退出码见 [`docs/windows.md`](../docs/windows.md#unattended)。

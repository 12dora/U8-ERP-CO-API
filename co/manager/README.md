# U8 接口管理工具

在安装了 U8 连接服务（桥）、API 服务或事件推送服务的 Windows 计算机上使用的管理程序 `u8co-manager.exe`。使用说明见 `docs/guide/manager.md`。

## 编译

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File build.ps1 -Version 0.2.0
```

输出 `out\u8co-manager.exe` 和 `out\u8co-manager.exe.config`，两个文件都要分发。只用 Windows 自带的 .NET Framework 4（MSBuild、C# 5 编译器、WPF），不需要 SDK、NuGet 和 U8。不给 `-Version` 时读仓库根目录的 `VERSION`；`-OutDir` 改输出目录。

程序在 .NET Framework 4.6.2 及以上能启动，不使用更新版本的接口；缺少 4.8 时在界面上提示。

## 开关

| 开关 | 作用 |
| --- | --- |
| 无 | 打开窗口，需要管理员身份 |
| `--installation <服务名>` | 打开窗口，有多套安装时选择对应安装（如 `u8co`）；未找到该名称时选择第一套 |
| `--guide [服务名]` | 打开窗口和「开始使用」；可以与 `--installation` 一起使用 |
| `--connect-linux [IP]` | 打开窗口和「连接 Linux 主机」；给出 IP 时预先填入。可以与 `--installation` 一起使用 |
| `--render <目录> [名称开头,…]` | 使用虚构数据将页面、对话框和状态绘制为 PNG，并生成图标 `app.ico`；缺省绘制全部画面。不读取、不修改本机的服务和配置 |
| `--selftest` | 检查纯逻辑，退出码 0 通过、1 有失败 |

## 结构

| 目录 | 内容 |
| --- | --- |
| `src/Core` | 数据、接口和纯函数（参数拼接、输出解析、授权码事件） |
| `src/Services` | 外部命令：`u8co-bridge.exe`、`u8co-api-service.exe`、`u8co-events-service.exe`、`api\windows` 下的脚本、服务控制管理器 |
| `src/ViewModels` | 页面和对话框的行为，经 `Backend` 调用外部命令 |
| `src/Views` | 界面；颜色、字体、间距、图标和控件样式只在 `Theme.xaml` |
| `src/Render` | 示例数据和画图 |

- 工具不重复校验规则，错误说明取自命令的返回；只有新建密钥的调用方名称在对话框里先核对一次。密码只经标准输入传递，新密钥只经标准输出读取，不进参数、日志和临时文件。
- 图标是主题里的矢量图形，不依赖图标字体。改动程序图标后用 `--render` 生成的 `app.ico` 替换本目录的同名文件；安装程序也用这个文件。
- 更改 U8 应用服务器（`--app-server`）与数据库连接（`--database`）直接调用 `u8co-bridge.exe`；保存访问设置和写入规则、导入证书、连接 Linux 主机、导出连接文件、更换连接密钥、备份和恢复、修改事件推送的设置运行 `api\windows` 下的 `set-access.ps1`、`set-policy.ps1`、`install-api.ps1`、`pair-connection.ps1`、`export-connection.ps1`、`rotate-secret.ps1`、`backup-config.ps1`、`restore-config.ps1`、`set-events.ps1`，从程序所在目录逐级向上（至多四级）查找。安装目录要保持仓库的相对位置；导入证书还需要 `api\windows\out\payload`。

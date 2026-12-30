# 版本兼容性

## 已知结果

本项目仅在 **U8+ V18.0** 完成开发与测试，其他版本暂无验证结论。

环境检查识别为其他版本或无法识别版本时仅提示，不阻止安装、启动和写入。其他版本的业务组件方法、参数和行为可能存在差异，使用前须完成两项检查：

1. 运行[签名自检](manual-install.md#签名自检)核对类型库签名（仅检测方法名、参数个数与传参方式，无类型库的 .NET 组件仅确认已注册）。
2. 在[测试账套上](testing.md#3-在你自己的-u8-测试账套上验证)逐一验证所需操作。

## 发送兼容报告 {#report}

欢迎反馈任意版本的验证结果，包括「全部正常」。

1. 在 U8 应用服务器上导出兼容报告，任选一种方式：
   - **管理工具**：打开「诊断」→「工具」→「兼容报告」→「导出」（[管理工具](guide/manager.md)）。
   - **命令行（管理员身份）**：缺省实例（`SERVICE=u8co`）的运行目录为 `%ProgramData%\U8Co\u8co`，其他实例将 `--root` 与程序路径替换为该实例的运行目录：

     ```powershell
     & "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --compat-report --out "$env:USERPROFILE\Desktop\u8co-compat-report.json" --root "$env:ProgramData\U8Co\u8co"
     ```

   - **尚未安装时**：可仅复制 `u8co-bridge.exe` 至 U8 应用服务器运行，省略 `--root`，无需管理员身份。
2. 用记事本检查报告文件，确认内容可公开。
3. 在公开仓库提交「[兼容性报告](https://github.com/12dora/U8-ERP-CO-API/issues/new?template=compatibility_report.yml)」议题，附上报告文件并说明在测试账套上验证的功能与结论。

报告不会自动发送。

## 报告内容

报告为带 BOM 的 UTF-8 JSON 文件，大小不超过 60 KB。

- **包含内容**：报告格式与生成时间（`format`、`generated_utc`），各组件版本（`programs`），Windows 与 .NET/PowerShell 版本（`windows`），U8 版本及官方补丁记录（`u8`），环境检查摘要（`checks`），COM 签名自检结果（`signatures`），指定 `--root` 时另含兼容性自检摘要（`compat_sections`）。超出上限时缩减问题行与补丁数，并记录略去条数。
- **不含内容**：账套号、账套库名、业务数据、计算机名、目录路径、网络地址、服务名、账号、口令、密钥和日志。生成时不连接数据库，不登录 U8。

排查故障时请使用管理工具导出[诊断包](guide/manager.md)；诊断包含服务日志，切勿附于公开议题。

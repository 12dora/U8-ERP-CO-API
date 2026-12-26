# 版本兼容性

## 已知结果

| U8 版本 | 状态 | 说明 |
| --- | --- | --- |
| U8+ V18.0 | 本项目验证 | 开发和测试所用版本 |
| U8+ V16.0、V16.1、V16.5 | 尚无报告 | |
| 其他版本 | 尚无报告 | |

环境检查认出其他版本或认不出版本时只给提示，不阻止安装、启动和写入。其他版本的业务组件方法、参数和行为可能不同，使用前：

1. 运行[签名自检](manual-install.md#签名自检)核对类型库签名。它只能发现方法名、参数个数和按引用方式的差异，发现不了行为变化；没有类型库的 .NET 组件只确认已注册。
2. 在[测试账套上](testing.md#3-在你自己的-u8-测试账套上验证)把要用的操作逐一验证。

## 发送兼容报告 {#report}

任何版本的结果都欢迎反馈，包括「全部正常」。

1. 在 U8 应用服务器上生成报告，任选一种：
   - [管理工具](guide/manager.md)：「诊断」→「工具」→「兼容报告」→「导出…」。
   - 命令行（管理员身份）：

     ```powershell
     & "$env:ProgramData\U8Co\u8co\bin\u8co-bridge.exe" --compat-report --out "$env:USERPROFILE\Desktop\u8co-compat-report.json" --root "$env:ProgramData\U8Co\u8co"
     ```

     还没有安装时可以只复制 `u8co-bridge.exe` 到服务器上运行，不带 `--root`，不需要管理员身份。
2. 用记事本打开报告，确认内容可以公开。
3. 在公开仓库新建议题，选择「[兼容性报告](https://github.com/12dora/U8-ERP-CO-API/issues/new?template=compatibility_report.yml)」，附上报告文件，并回答：在测试账套上试过哪些功能、结论、有没有异常。

报告不会自动发送。

## 报告内容

一个 UTF-8 的 JSON 文件，不超过 60 KB：

| 字段 | 内容 |
| --- | --- |
| `format`、`generated_utc` | 报告格式和生成时间 |
| `programs` | 桥、API 服务、管理工具的版本号；没有的为 `null`，写法不对的为 `unrecognized` |
| `windows` | Windows 版本号、是否 64 位、.NET Framework 的 `Release` 值、Windows PowerShell 版本 |
| `u8` | U8 版本、登录组件文件版本、是否找到安装目录、应用服务器是否在本机；`patches` 为名称符合官方写法（`CP-U8V…`、`KB-U8V…`、`U8ERP-…`）的安装记录（名称、版本、安装日期），其余记录只给条数 `other_patches` |
| `checks` | 环境检查各项的 `id` 和 `state` |
| `signatures` | COM 签名自检：总结论、各状态行数；每个功能通过的行数，不通过的行逐条列出（组件、成员、调用方式、参数个数、原因） |
| `compat_sections` | 给了 `--root` 时：兼容性自检服务器侧各节的状态、条数和差异条数 |

内容超过上限时少列一些问题行和补丁，略去的条数记在 `problems_omitted`、`patches_omitted`。

报告不含：账套号、账套库名、模块选项、业务数据、计算机名、目录、服务器和来源地址、服务名、账号、口令、密钥、检查项的说明文字、基线备注和日志。生成时不连接数据库，不登录 U8。

需要排查故障时用[诊断包](guide/manager.md)，它含服务日志，不要贴到公开议题里。

---
title: 用编码代理对接
summary: 使用 Claude Code、Cursor 等编码代理编写接口调用程序：安装技能、准备测试环境、核对结果。
---

本项目附带面向编码代理的技能 [`skills/u8co-api/`](../../skills/u8co-api/SKILL.md)：代理编写**调用接口的程序**时，将遵循其中的读写顺序、错误处理与示例代码。使用方无需熟悉 U8 字段名，但须回答代理提出的业务问题并核对结果。

让代理直接读写 U8（不写程序）用 [MCP 服务](../mcp.md)。

## 让代理部署 {#deploy}

编码代理可在 Linux 主机上无交互完成 API 服务部署，详见 [Linux 部署 — 由脚本或编码代理安装](../linux.md#agent)。

1. **管理员准备：** 提供 Linux 主机 IP 地址，在 U8 应用服务器上运行（或授权代理运行）`pair-connection.ps1 -ClientAddress <IP> -Json`，从输出中读取 `code` 字段（授权码）。该脚本须在后台保持运行，直至 Linux 主机使用授权码；脚本退出后授权码失效。镜像下载较慢时，先在 Linux 主机上取得镜像，再生成授权码。
2. **代理执行：** 在 Linux 主机上执行 `sudo sh install.sh --auth-code <授权码> --json`。无终端且未提供授权码时退出码为 2；授权码无效时退出码为 1，须重新生成授权码后再次执行。非终端输出时，调用方密钥自动保存至部署目录的 `app.key`，不在标准输出显示。
3. **验证结果：** 执行 `u8co status --json`，确认 `ok` 为 `true` 且 `bridge` 为 `ok`；异常时执行 `u8co check --json` 查看原因。

**代理约束：** 禁止在输出或对话中打印调用方密钥或连接密钥；未经明确要求，不得执行 `u8co open` 对外开放接口，不得启用写入或开放正式账套。

## 安装技能 {#install}

### Claude Code

在 Claude Code 里执行：

```text
/plugin marketplace add https://github.com/12dora/U8-ERP-CO-API.git
/plugin install u8co-api@u8co
```

命令行方式为 `claude plugin marketplace add https://github.com/12dora/U8-ERP-CO-API.git` 和 `claude plugin install u8co-api@u8co`。从自有 fork 安装时替换为对应 fork 的 `<所有者>/<仓库>`。格式见 [Claude Code 插件市场](https://code.claude.com/docs/en/plugins/create-marketplace)。

### Cursor

将仓库中的 `skills/u8co-api/` 整个目录复制至项目的 `.cursor/skills/u8co-api/`。需在代码对话中固定提醒时，另将其中的 `references/cursor-u8co.mdc` 复制为 `.cursor/rules/u8co-api.mdc`。格式见 [Cursor 技能](https://cursor.com/docs/skills)、[Cursor 规则](https://cursor.com/docs/context/rules)。

### 其他代理

将 `skills/u8co-api/` 复制至项目的 `.agents/skills/u8co-api/`，并在项目的 [`AGENTS.md`](https://agents.md/) 中添加：

```markdown
写调用 U8 CO API 的代码前，先读 `.agents/skills/u8co-api/SKILL.md` 并按它做。
```

手工复制的技能不会自动更新，升级接口部署后重新复制。

## 给代理一个测试环境 {#environment}

### 无 U8

克隆仓库执行 `./dev.sh run`（Windows 为 `dev.ps1`），将输出中的地址和密钥提供给程序，账套 `801`、操作员 `op001`、口令 `demo`。[模拟桥](../development.md#simbridge)仅模拟协议与少数单据，通过模拟测试不代表在 U8 上可行。

### 测试账套

1. 使用[测试账套](accounts.md)，切勿将正式账套提供给代理。
2. 在 U8 中为代理使用的操作员仅分配本次对接所需的功能权限和数据权限。
3. 单独创建一把仅含测试账套的调用方密钥：`u8co-api keys create --name agent-dev --accounts 801 --read --write`，见 [调用方认证](../authentication.md)。
4. 地址、账套、操作员通过环境变量提供；密钥和口令存放在仅本人可读的文件中，通过 `U8CO_TOKEN_FILE`、`U8CO_PASSWORD_FILE` 指定。切勿粘贴至对话，也勿让代理写入代码。

正式账套上线前，可先放入[只读账套](writes.md#read-only)验证读取逻辑。

## 检查结果 {#review}

代码完成后，逐项核对：

- [ ] 代码和仓库中不含密钥、口令；`.env`、密钥文件、状态文件已加入 `.gitignore`。
- [ ] 账套、地址来自配置，未硬编码。
- [ ] 名称经 `archives/resolve` 转换为编码，仅自动采用 `exact` 且命中方式与输入一致的结果（名称对名称，编码对编码）。
- [ ] 正式写入前包含预演与人工确认（无人值守程序须事先确认可自动写入的条件）。
- [ ] 每次写入携带 `Idempotency-Key`，键、正文、地址、账套、年度、操作员和发送时间在发送前落盘；程序重启后沿用，环境不一致时中止。
- [ ] 同一张订单不可并发执行两次（状态文件独占）。
- [ ] 超时、断线、504 走「查询首次结果」分支，无「任意异常均重试」逻辑；无法判断时中止并保留状态；程序重启后不再重发。
- [ ] 仅在 `retryable: true` 时自动重发，总等待时间有上限。
- [ ] 写入成功后先输出单号再回读核对；回读失败不被误报为写入失败。
- [ ] 读到 `masked_fields` 时不按空值或 0 处理。

可让代理演示一次应答丢失（写请求发出后断开连接），随后在 U8 客户端中核对单据数量应为一张，并打开核对客户、存货、数量、金额、部门与制单人。

---
title: 用编码代理对接
summary: 让 Claude Code、Cursor 等编码代理为你写调用接口的程序：安装技能、准备测试环境、检查结果。
---

项目带一份给编码代理的技能 [`skills/u8co-api/`](../../skills/u8co-api/SKILL.md)：代理为你写**调用接口的程序**时，按它的读写顺序、出错处理和示例代码做。你不需要熟悉 U8 的字段名，但要回答代理提出的业务问题，并核对结果。

让代理直接读写 U8（不写程序）用 [MCP 服务](../mcp.md)。

## 安装技能 {#install}

### Claude Code

在 Claude Code 里执行：

```text
/plugin marketplace add https://github.com/12dora/U8-ERP-CO-API.git
/plugin install u8co-api@u8co
```

命令行里是 `claude plugin marketplace add https://github.com/12dora/U8-ERP-CO-API.git` 和 `claude plugin install u8co-api@u8co`。从自己的 fork 安装时换成 fork 的 `<所有者>/<仓库>`。格式见 [Claude Code 插件市场](https://code.claude.com/docs/en/plugins/create-marketplace)。

### Cursor

把仓库里的 `skills/u8co-api/` 整个目录复制到你项目的 `.cursor/skills/u8co-api/`。要在代码对话里固定提醒，再把其中的 `references/cursor-u8co.mdc` 复制为 `.cursor/rules/u8co-api.mdc`。格式见 [Cursor 技能](https://cursor.com/docs/skills)、[Cursor 规则](https://cursor.com/docs/context/rules)。

### 其他代理

把 `skills/u8co-api/` 复制到你项目的 `.agents/skills/u8co-api/`，并在你项目的 [`AGENTS.md`](https://agents.md/) 里加一句：

```markdown
写调用 U8 CO API 的代码前，先读 `.agents/skills/u8co-api/SKILL.md` 并按它做。
```

手工复制的技能不会自动更新，升级接口部署后重新复制。

## 给代理一个测试环境 {#environment}

### 没有 U8

克隆仓库运行 `./dev.sh run`（Windows 为 `dev.ps1`），把输出里的地址和密钥交给程序，账套 `801`、操作员 `op001`、口令 `demo`。[模拟桥](../development.md#simbridge)只模拟协议和少数单据，通过了不代表 U8 上可行。

### 测试账套

1. 用[测试账套](accounts.md)，不要给代理正式账套。
2. 在 U8 里给代理用的操作员只分配这次对接需要的功能权限和数据权限。
3. 给它单独建一把调用方密钥，只含测试账套：`u8co-api keys create --name agent-dev --accounts 801 --read --write`，见 [调用方认证](../authentication.md)。
4. 地址、账套、操作员用环境变量给；密钥和口令放在只有你能读的文件里，用 `U8CO_TOKEN_FILE`、`U8CO_PASSWORD_FILE` 指过去。不要贴进对话，也不要让代理写进代码。

正式账套上线前，可先放进[只读账套](writes.md#read-only)，验证读取部分。

## 检查结果 {#review}

代码写完后，逐项看：

- [ ] 代码和仓库里没有密钥、口令；`.env`、密钥文件、状态文件在 `.gitignore` 里。
- [ ] 账套、地址来自配置，没有写死。
- [ ] 名称经 `archives/resolve` 换编码，只自动采用 `exact` 且命中方式与给的值相符的（名称对名称，编码对编码）。
- [ ] 正式写入前有预演和人工确认（无人值守的程序：确认过哪些情况可以自动写）。
- [ ] 每次写入有 `Idempotency-Key`，键、正文、地址、账套、年度、操作员和发送时间在发送前存盘；程序重启后沿用，环境不同就停下。
- [ ] 同一张订单不能同时跑两次（状态文件独占）。
- [ ] 超时、断线、504 走「查第一次结果」，没有「任何异常都重试」；判断不了就停下并保留状态；程序重新启动后不再发送。
- [ ] 只在 `retryable: true` 时自动重发，合计等待有上限。
- [ ] 写入成功后先给出单号再读回核对；读回失败不会被报成写入失败。
- [ ] 读到 `masked_fields` 时不当作空值或 0 处理。

让代理演示一次应答丢失（写请求发出后断开），再到 U8 客户端里数单据：应当只有一张。然后在 U8 客户端里打开它，核对客户、存货、数量、金额、部门和制单人。

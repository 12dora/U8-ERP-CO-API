# U8-ERP-CO-API

用友 U8+ ERP 的 REST API（OpenAPI 3.1），附 Python SDK / CLI、MCP 服务和单据事件流。
*An unofficial REST API for Yonyou U8+ ERP, with a Python SDK/CLI, an MCP server for AI agents and a document event stream.*

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml) [![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE) [![OpenAPI 3.1](https://img.shields.io/badge/OpenAPI-3.1-6BA539)](docs/guide/conventions.md#openapi) [![Python 3.12](https://img.shields.io/badge/python-3.12-3776AB)](docs/getting-started.md)

**[📖 接口文档 / API docs](https://12dora.github.io/U8-ERP-CO-API/)** · [快速开始](docs/getting-started.md) · [快速调用](docs/guide/quickstart.md) · [接口目录](docs/ref/) · [English](#english)

> **重要提示：U8 版本适用范围**
>
> 本项目仅在用友 U8+ V18.0 上开发和验证。其他版本（如 V13、V16）无测试环境，故无法验证，其业务组件接口和数据库结构可能不同。使用前，请先按下列步骤完成兼容性验证：
>
> 1. 运行 `u8co-bridge.exe --check-signatures --strict` 核对组件签名（[签名自检](docs/getting-started.md#25-签名自检)）。
> 2. 在测试账套上运行自动回归（[测试](docs/testing.md#3-在你自己的-u8-测试账套上验证)）。
> 3. 验证通过后接受兼容性基线；此后 U8 升级或打补丁，由兼容性自检提示差异（[兼容性自检](docs/ref/system/compat.md)）。

## 项目特点

- 将 U8 的业务组件（COM）包装为 HTTP 接口 `/v1/co/*`，供下游业务系统、集成平台和 AI 代理调用。
- 写操作经 U8 自身组件完成并由 U8 校验，最大程度避免直写 SQL 造成数据连锁问题。
- 读写权限由调用方 U8 操作员账号权限控制，只能读写该操作员账号已在 U8 授权数据。
- 提供预演能力（`dry_run`）、幂等键、只读账套和写入策略，便于安全接入。
- 项目代码均经过多轮 Code Review 与质量门禁检测后合入，架构整洁无常见 Code Smell 问题。

> ⚠️ 本项目会修改 U8 中的业务数据。先在测试账套验证，再按 [配置参考](docs/configuration.md) 逐步开放正式账套。

## CO 接口简介

U8+ 的保存、审核、生单等业务逻辑封装在一组 32 位 COM 业务组件中，U8 客户端即通过它们处理单据。组件名多含 `CO`（如销售 `VoucherCO_Sa`、采购 `VoucherCO_PU`、库存 `USERPCO.VoucherCO`），二次开发中通称「CO 接口」。

CO 接口只能在装有 U8 的 Windows 主机上以 COM 方式调用。本项目将其封装为 REST API，跨语言、跨平台的系统均可直接接入。

**一次写入的执行过程**

1. **鉴权**：API 服务校验令牌、账套范围与写入策略。
2. **登录**：桥以调用方指定的 U8 操作员登录，沿用该操作员的功能权限与数据权限。
3. **执行**：请求转换为组件所需的数据结构，由 U8 组件校验并保存，同步更新现存量、累计数等关联数据。
4. **核对**：提交前核对关联数据，不一致即回滚；提交后回读确认。自行提交的组件无法回滚，结果不明确时返回专用错误码。

少数操作没有可调用的组件，由受控 SQL 复现 U8 的处理，并分级管控，见 [写入分级](docs/limitations.md#2-写入分级)。

## 集成方式对比

| &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; | 官方 OpenAPI | EAI | **本项目 CO API** | 直写 SQL |
| :-- | :-- | :-- | :-- | :-- |
| **授权费用** | 需购买模块：标准产品 36,000 元，运营模式 3,000 元/年 ¹ | U8 自带，授权以合同为准 | 开源免费（Apache-2.0），调用占用 U8 许可点数 | 无接口费用 |
| **网络要求** | 需联网，经云端网关与企业侧客户端 | 内网可用 | 内网可用，无需外网 | 内网可用 |
| **接口形式** | REST / JSON | XML 报文 | REST / JSON（OpenAPI 3.1）、Python SDK、MCP、事件流 | 数据库连接 |
| **覆盖范围** | 基础档案、供应链、总账、应收应付、人力资源等，操作以官方目录为准 | 以基础档案、部分单据和凭证的导入导出为主 | 供应链、生产、质量、应收应付、总账、固定资产与基础档案 | 全部数据表 |
| **业务操作** | 增、查、审核、弃审等，因单据而异 | 增、删、改、查 | 增、删、改、查、审核、关闭、参照生单、核销、制单 | 自行实现 |
| **数据保障** | 由 U8 处理 | 由 U8 处理 | 由 U8 组件处理，并核对写入结果 | 无校验，易破坏关联数据 |
| **调用方式** | 默认异步，可选同步 | 同步 | 同步，支持预演、幂等键与多步原子提交 | 自行控制事务 |
| **增量同步** | 列表查询 | 按条件导出 | 行版本增量读取、单据事件推送 | 自行实现 |
| **下游集成** | 中等：标准单据便捷，受外网与调用限额影响 | 较低：适合主数据与凭证批量导入 | 高：WMS、MES 可直接完成领料、报检、入库、货位与盘点，并保留单据关联 | 低：仅建议只读查询 |
| **部署运维** | 安装客户端并配置 EAI，官方支持 | 配置 EAI，官方支持 | 自行部署桥与 API 服务，社区支持 | 无需部署，自行维护 |
| **适用版本** | 按接口标注，如销售订单新增需 V12.0 及以上 | 随 U8 版本 | V18.0 实测，其他版本须自行验证 | 依赖表结构，升级后须复核 |
| **适用场景** | 云端应用、跨企业集成 | 数据初始化、批量交换 | 内网 WMS、MES、CRM 及自建系统的实时集成 | 报表与数据分析 |

<sub>¹ 引自用友 U8 开放平台[收费标准](https://open.yonyouup.com/documentCenter/apiPayment)（2026-12 查阅），以官方最新公布为准。</sub>

## 架构

```
下游业务系统 / AI 代理 ─HTTPS+OIDC→ API 服务（容器） ─HTTP+HMAC→ 桥（U8 应用服务器） ─COM / SQL→ U8
```

| 组件 | 目录 | 说明 |
| --- | --- | --- |
| 桥 | `co/bridge` | 32 位 Windows 服务，以调用方的 U8 操作员登录并调用业务组件 |
| API 服务 | `api/` | FastAPI；OIDC 鉴权、读写分级、账套白名单、写入策略、限流 |
| 客户端 | `co/client` | Python SDK 与命令行 |
| MCP 服务 | `mcp/` | 让 Claude Code、Cursor 等 AI 客户端读写 U8 |
| 单据事件 | `events/` | 将单据、档案、票据、应收应付处理、总账凭证及现存量变化写入 Redis Streams，按账套选择数据源 |

## 功能

| 领域 | 能力 |
| --- | --- |
| 单据 | 销售、采购、库存、生产、质量、应收应付：读取、新增、修改、删除、审核、关闭、参照生单 |
| 生产制造 | 物料清单（含替代清单）、生产订单与子件、替代料、领料、退料与补料、产品检验、产成品入库、用料与缺料查询 |
| 采购与仓储 | 请购、调价、订货、到货、来料检验、入库、开票（含运费发票）、不合格品、货位调拨与盘点、批次与序列号、现存量及货位流水增量读取 |
| 总账 | 凭证读写、审核、出纳签字、记账、红字冲销 |
| 应收应付 | 核销、取消核销、制单、票据登记与处理 |
| 基础档案 | 客户、供应商、存货、部门、人员、仓库等的读写 |
| 列表与报表 | 增量同步、现存量、余额与账龄、收发存、折旧等只读报表 |
| 经营管理 | 最多 32 个账套的利润、毛利、账期、资金与存货，公司间对账与合并 |
| 审批流 | 质量单据的提交、审批、退回、弃审 |
| 面向 AI | 名称解析、字段说明、条件查询、批量读取、响应裁剪 |

结账、存货核算、期初等「第二级写入」缺省关闭，只对测试账套开放。详见 [已知限制](docs/limitations.md)。

## 快速开始

需要：已授权的 U8+（在 V18.0 上测试）及测试账套；装有 .NET Framework 4.8 和 PowerShell 7.4+ 的 Windows Server；Python 3.12 或 Docker；支持 client credentials 的 OIDC 身份提供方。

按 [快速开始](docs/getting-started.md) 安装桥和 API 服务，完成第一次调用。

## 文档

| 文档 | 内容 |
| --- | --- |
| [快速开始](docs/getting-started.md) | 安装、客户端、端到端示例、升级 |
| [快速调用](docs/guide/quickstart.md) · [采购、生产与仓储流程](docs/guide/flows.md) · [请求约定](docs/guide/conventions.md) · [错误码](docs/guide/errors.md) | 第一次调用、公共参数、错误码 |
| [接口目录](docs/ref/) | 按模块、单据组织的接口页，每个操作一张卡片：路由、参数、字段、示例 |
| [配置参考](docs/configuration.md) | 各组件配置、只读账套、写入策略 |
| [架构](docs/architecture.md) | 请求流程、事务、审计、桥协议 |
| [已知限制](docs/limitations.md) | 功能范围、写入分级、覆盖对照 |
| [U8 行为说明](docs/u8-notes.md) | 业务组件的调用方式与事务行为 |
| [MCP 服务](docs/mcp.md) · [单据事件](docs/events.md) · [测试](docs/testing.md) · [常见问题](docs/faq.md) | |

### 文档站点

`docs/` 由 `docs/nav.json` 编排，可生成静态站点，分五个部分：

- **入门**：快速开始、请求约定、认证、权限、写入（幂等、预演、开关）、错误码、单据通用规则、支持总览。
- **接口目录**：按模块、单据组织，每个操作一张卡片（路由、参数与字段表、示例）。
- **集成**：MCP 服务、单据事件、命令行。**部署运维**：安装、配置、架构、测试。**说明**：已知限制、U8 行为说明、常见问题。

站点带全文搜索，每页另有 Markdown 原文，并生成 `llms.txt`、`catalog.json` 和 `openapi.json` 供程序读取。构建命令：`bash scripts/docs/build-api-site.sh`（输出到 `dist/api-site/`）。

## English

U8-ERP-CO-API exposes Yonyou U8+ business components as an HTTP API (`/v1/co/*`, OpenAPI 3.1) for business systems, integration platforms and AI agents. Writes go through U8's own components and are checked by U8; every call runs with the caller's U8 operator permissions. It also ships a Python SDK/CLI, an MCP server and a Redis Streams event service.

**It changes business data in U8** — validate on a test account set first. Replicated writes (period close, inventory accounting, openings, etc.) are disabled by default.

Start with the [interactive API docs](https://12dora.github.io/U8-ERP-CO-API/) and [getting started](docs/getting-started.md). The docs are in Chinese; [`llms.txt`](llms.txt) indexes them.

## 声明与许可

本项目非用友官方项目，与用友网络科技股份有限公司无关联，也未获其认可。「用友」「U8」「U8+」是其商标，此处仅用于说明兼容对象。本项目不包含、不分发任何用友软件；使用者须自备已授权的 U8，并自行确认许可条款允许此类集成。

*Not affiliated with or endorsed by Yonyou Network Technology Co., Ltd. "Yonyou", "用友", "U8" and "U8+" are its trademarks, used only to describe compatibility. No Yonyou software is included; you need your own licensed U8 and must confirm your license permits this integration.*

[Apache License 2.0](LICENSE) · [NOTICE](NOTICE) · [贡献指南](CONTRIBUTING.md) · [安全](SECURITY.md) · [变更日志](CHANGELOG.md)

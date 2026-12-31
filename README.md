<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/brand/u8-api-mark-dark.svg">
    <img src="docs/images/brand/u8-api-mark.svg" alt="U8 API" width="300">
  </picture>
</p>

# U8-ERP-CO-API

用友 U8+ ERP 的 REST API（OpenAPI 3.1），附 Windows 安装程序与客户端、Python SDK / CLI、MCP 服务和单据事件流。
*An unofficial REST API for Yonyou U8+ ERP, with a Python SDK/CLI, an MCP server for AI agents and a document event stream.*

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml) [![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE) [![OpenAPI 3.1](https://img.shields.io/badge/OpenAPI-3.1-6BA539)](docs/guide/conventions.md#openapi) [![Python 3.12](https://img.shields.io/badge/python-3.12-3776AB)](docs/getting-started.md)

**[📖 接口文档 / API docs](https://12dora.github.io/U8-ERP-CO-API/)** · [Windows 客户端](#windows-客户端) · [部署](docs/getting-started.md) · [快速开始](docs/guide/quickstart.md) · [接口目录](docs/ref/) · [English](#english)

本项目将 U8 的业务组件（COM）封装为 HTTP 接口 `/v1/co/*`，供业务系统、集成平台和 AI 代理读写 U8 单据、凭证、档案和报表。

- 写入经 U8 自身的组件完成、校验，并核对写入结果。
- 每次调用以指定的 U8 操作员登录，沿用该操作员的功能权限和数据权限。
- 支持预演（`dry_run`）、幂等键、原子写、按单据、按操作放行等多种写入策略。
- 代码架构优秀，无常见 code smell 问题，所有代码均经 SOTA 模型多轮评审并在线上长期运行(线上 U8 为 V18.0)
- 本地运行，无需联网，完全免费（基于开源协议）
  
适合需要与 U8 实时交换数据的 WMS、MES、CRM 和自建系统。CO 接口的原理以及与官方 OpenAPI、EAI、直写 SQL 的比较见 [CO 接口与集成方式](docs/overview.md)。

> **适用范围**：仅在用友 U8+ V18.0 上开发和验证。其他版本的使用方法和反馈见[版本兼容性](docs/compatibility.md)。
>
> **本项目会修改 U8 中的业务数据。** 须先在测试账套上验证，再按 [配置参考](docs/configuration.md) 逐步开放正式账套。

## 快速开始

**Windows 安装程序**

1. 从发布页下载 `U8-ERP-CO-API-setup-<版本>.exe`，按 `SHA256SUMS` 核对。
2. 在 U8 应用服务器上以管理员身份运行，选择 U8 连接服务、API 服务和管理工具，填写测试账套并保存调用方密钥。
3. 按 [快速开始](docs/guide/quickstart.md) 发送第一个请求。

```bash
curl -H "Authorization: Bearer <调用方密钥>" http://127.0.0.1:18090/v1/co/health
```

![安装程序的环境检查页](docs/images/setup-check.png)

**Linux（Docker）**

U8 连接服务仍安装于 U8 应用服务器，API 服务运行在 Linux 主机上：

1. 在 Linux 主机上执行 `sudo sh install.sh`，等待提示输入授权码。
2. 在 U8 接口管理工具的「账套与访问」中单击「连接 Linux 主机」，填写 Linux 主机的 IP 地址，单击「生成授权码」。
3. 在 Linux 主机上输入授权码。管理工具显示「连接正常」即完成。

安装文件的获取、离线安装和命令行方式见 [Linux 部署](docs/linux.md)。

**无 U8**：安装 [uv](https://docs.astral.sh/uv/) 后执行 `./dev.sh run`（Windows 为 `dev.ps1`），启动 API 服务和模拟桥，见 [开发](docs/development.md)。

## Windows 客户端

<img src="docs/images/brand/u8-api-icon.svg" alt="Windows 客户端图标" width="72" align="right">

「U8 接口管理工具」是随安装程序提供的 Windows 图形客户端，用于部署后的配置、授权和运维，无需编辑配置文件或使用命令行。

- **服务管理**：查看各服务的状态、连接和近期错误，启动、停止和重新启动服务。
- **访问控制**：管理开放账套、调用方密钥、统一登录和允许访问的计算机。
- **写入控制**：按账套指定允许的单据、操作、上限和时段，支持暂停写入。
- **运维**：查看调用记录和事件推送状态，执行诊断检查，备份和恢复配置。

| 概览 | 账套与访问 |
| --- | --- |
| ![概览页：各服务的状态、连接和访问地址](docs/images/manager-overview.png) | ![账套与访问页：开放账套、监听范围和证书](docs/images/manager-access.png) |
| **写入控制** | **事件推送** |
| ![写入控制页：各账套允许的写入和上限](docs/images/manager-policy.png) | ![事件推送页：推送状态、推送地址和签名密钥](docs/images/manager-events.png) |

各页面的功能和操作说明见 **[Windows 客户端](https://12dora.github.io/U8-ERP-CO-API/guide/manager.html)**，安装步骤见 [Windows 安装与运维](docs/windows.md)。

## 组成

```
业务系统 / AI 代理 ─HTTPS + 令牌→ API 服务 ─HTTP + HMAC→ 桥（U8 应用服务器） ─COM / SQL→ U8
```

| 组件 | 目录 | 说明 |
| --- | --- | --- |
| 桥（U8 连接服务） | `co/bridge` | 32 位 Windows 服务，登录 U8 并调用业务组件 |
| API 服务 | `api/` | 调用方密钥或 OIDC 鉴权、读写分级、账套白名单、写入策略、限流 |
| 安装程序、[Windows 客户端](docs/guide/manager.md) | `installer/`、`co/manager` | Windows 安装向导和图形管理界面 |
| 客户端 | `co/client` | Python SDK 与命令行 |
| MCP 服务 | `mcp/` | 供 Claude Code、Cursor 等 AI 客户端读写 U8 |
| 单据事件 | `events/` | 将单据、票据、应收应付处理、总账凭证、基础档案和现存量的变化写入 Redis Streams 或以 HTTP 推送 |

## 功能

| 领域 | 能力 |
| --- | --- |
| [销售](docs/ref/sales/sale-order.md) | 报价、订单、发货、退货、发票、调价 |
| [采购](docs/ref/purchase/purchase-order.md) | 请购、调价、订货、到货与拒收、退货、发票（含运费发票）、结算（含外币发票） |
| [库存](docs/ref/stock/purchase-in.md) | 出入库、领料申请、限额领料、调拨、盘点、货位、批次、序列号、不合格品、现存量 |
| [生产](docs/ref/production/production-order.md)、[质量](docs/ref/quality/check.md) | 物料清单与替代料、生产订单、报检、检验、不良品处理、审批流 |
| [应收应付](docs/ref/arap/writeoff.md) | 收付款、应收应付单、票据、核销、制单、转账与对冲 |
| [总账](docs/ref/gl/vouchers.md) | 凭证读写、审核、出纳签字、记账、红字冲销、期末转账 |
| [基础档案](docs/ref/archives/overview.md) | 客户、供应商、存货、部门、人员、仓库等的读写 |
| [报表](docs/ref/reports/overview.md) | 余额与账龄、收发存、成本、固定资产，以及多账套经营分析和合并 |
| [程序与 AI](docs/guide/conventions.md) | 名称解析、字段说明、增量读取、批量读取、响应裁剪 |

各单据支持的操作见文档站点的「支持总览」。结账、存货核算、期初等第二级写入缺省关闭，只对测试账套开放，见 [已知限制](docs/limitations.md)。

## 文档

| 主题 | 文档 |
| --- | --- |
| 部署与运维 | [Windows 客户端](docs/guide/manager.md) · [部署](docs/getting-started.md) · [Windows 安装与运维](docs/windows.md) · [Linux 部署](docs/linux.md) · [手动安装](docs/manual-install.md) |
| 配置与安全 | [配置参考](docs/configuration.md) · [调用方认证](docs/authentication.md) · [U8 权限](docs/guide/permissions.md) · [安全](SECURITY.md) |
| 调用接口 | [快速开始](docs/guide/quickstart.md) · [请求约定](docs/guide/conventions.md) · [写入](docs/guide/writes.md) · [错误码](docs/guide/errors.md) · [业务流程](docs/guide/flows.md) · [接口目录](docs/ref/) |
| 集成 | [用编码代理对接](docs/guide/agents.md) · [Python 客户端](docs/client.md) · [MCP 服务](docs/mcp.md) · [单据事件](docs/events.md) |
| 说明 | [CO 接口与集成方式](docs/overview.md) · [版本兼容性](docs/compatibility.md) · [已知限制](docs/limitations.md) · [U8 行为说明](docs/u8-notes.md) · [架构](docs/architecture.md) · [大量查询与只读副本](docs/heavy-reads.md) · [常见问题](docs/faq.md) |
| 参与开发 | [开发](docs/development.md) · [测试](docs/testing.md) · [贡献指南](CONTRIBUTING.md) · [变更日志](CHANGELOG.md) |

## English

U8-ERP-CO-API exposes Yonyou U8+ business components as an HTTP API (`/v1/co/*`, OpenAPI 3.1) for business systems, integration platforms and AI agents. Writes go through U8's own components and are checked by U8; every call runs with the caller's U8 operator permissions. It ships with a Windows installer and management tool, Docker images, a Python SDK/CLI, an MCP server and an event service (Redis Streams or HTTP push). For Linux, run `install.sh` on the host and enter an authorization code generated in the management tool.

**It changes business data in U8** — validate on a test account set first. Replicated writes (period close, inventory accounting, openings, etc.) are disabled by default.

Start with the [interactive API docs](https://12dora.github.io/U8-ERP-CO-API/) and [getting started](docs/getting-started.md). The docs are in Chinese; [`llms.txt`](llms.txt) indexes them.

## 声明与许可

本项目非用友官方项目，与用友网络科技股份有限公司无关联，也未获其认可。「用友」「U8」「U8+」是其商标，此处仅用于说明兼容对象。本项目不包含、不分发任何用友软件；使用者须自备已授权的 U8，并自行确认许可条款允许此类集成。

*Not affiliated with or endorsed by Yonyou Network Technology Co., Ltd. "Yonyou", "用友", "U8" and "U8+" are its trademarks, used only to describe compatibility. No Yonyou software is included; you need your own licensed U8 and must confirm your license permits this integration.*

[Apache License 2.0](LICENSE) · [NOTICE](NOTICE) · [贡献指南](CONTRIBUTING.md) · [安全](SECURITY.md) · [变更日志](CHANGELOG.md)

"""按改动挑用例（coverage）的桥共享基础设施文件表：改了就全跑。从 coverage.py 拆出（模块行数上限），内容不变。"""

from __future__ import annotations

# 桥的共享基础设施：分派、HTTP、STA 线程池、事务、DOM 行、登录与权限、配置、读单。改了就全跑。
INFRA = (
    "AdoCreds.cs",
    "AdoXml.cs",
    "ApiResult.cs",
    "AppHost.cs",
    "Auth*.cs",
    "BillNo.cs",
    "CoRows.cs",
    "CoTrans.cs",
    "ComUtil.cs",
    "Config*.cs",
    "Crypto.cs",
    "Dispatch.cs",
    "DispatchRoutes.cs",  # 写闸门自检用的路由表访问器
    "DispatchMore.cs",  # Dispatch.Handle 的前段：每个请求都先经它（跨月检查闸门、按类型前段分派），返回 null 再走路由表
    "DispatchFixes.cs",  # Dispatch.Handle 路由表的受控 SQL 单据表头修正段（head_fix、so_defines 的登记）
    "DispatchViews.cs",  # Dispatch 路由表的显示模板段（vouchers/view、meta/view 的登记）
    "DispatchLedger.cs",  # Dispatch 路由表的账务处理段（坏账、期初、月末结账、存货核算、自动转账的登记）
    "DocLocks.cs",
    "DocMonthGate.cs",  # 写入策略 sameMonth 闸门：每个写任务在处理函数之前都经过它
    "DomRows*.cs",
    # 预演：每个写任务都经 DryRunRun.Run、DryRunReq（ParseNew）、DryRun.End，不只是预演时。其余 DryRun* 只在预演时起作用。
    "DryRun.cs",
    "DryRunReq.cs",
    "DryRunRun.cs",
    "FileAcl.cs",
    "HttpServer.cs",
    "IdemReq.cs",  # 全部写路由都经 IdemReq.Take（ParseNew），不只是带幂等键时
    "LicenseRetry.cs",  # U8Session.Open 里的登录重试，每次登录都走
    "LicenseState.cs",
    "LineCap*.cs",  # 单据行数上限配置、等待缩放与自检（多族解析与 meta 共用）
    "LoginCache*.cs",  # 登录复用：每个要登录的请求都经 LoginCache.Acquire / Release
    "MetaAccess.cs",  # 其实是 StockDom、PuArr、Requests、SaleGen、StockGen 的 partial class
    "Json.cs",
    "NestedFields.cs",  # Json.CheckMap 的数组字段登记（检验单表头 items、物料清单行替代料 / 定位符），每个写请求都经过
    "Kinds.cs",
    "Paths.cs",
    "Perm*.cs",
    "Program.cs",
    "Requests*.cs",
    "RouteClass.cs",
    "WedgedChainSelfTest.cs",  # 「登录状态不是 0」自愈的失败计数链自检，只在 --selftest 跑
    "WedgedLoginSelfTest.cs",  # 同上，登录换线与探测的自检，只在 --selftest 跑
    "Wedged*.cs",  # 「登录状态不是 0」自愈：登录失败计数、换写线、请求重启；每个要登录的请求都经 WedgedLogin
    "ReadLeakSelfTest.cs",  # 读权限收紧的自检（GL、FA、经营管理、幂等查询），只在 --selftest 跑
    "TestAccountRouteSelfTest.cs",  # 第二级写入总开关的路由矩阵自检，只在 --selftest 跑
    "ReadOnlyGate*.cs",  # 只读账套：所有写路由登录前、出队后都经过它
    "ReadOnlyException*.cs",  # 只读例外的用例(从 ReadOnlyGateSelfTest 拆出)
    "ReadOnlyVoucherOps*.cs",  # 只读例外 type=vouchers 的 (op, voucher) 登记表：只读账套上的单据写都经过它
    "ReadOnlyWorkflowOps.cs",  # 只读例外 type=workflow 的 (op, voucher)：只读账套上的审批同意 / 不同意经过它
    "ReadOnlyArapOps.cs",  # 只读例外 type=arap 的 (op, voucher)：只读账套上的手工核销经过它
    "ReadOnlyArapVoucherSelfTest.cs",  # 只读例外 type=arap op=voucher 的自检，只在 --selftest 跑
    "ReadOnlyArapDeleteSelfTest.cs",  # 只读例外 type=arap op=voucher_delete 的自检，只在 --selftest 跑
    "ReadOnlyTaxFixOpsSelfTest.cs",  # 只读例外 op=tax_fix / arap_verify 的自检，只在 --selftest 跑
    "AsciiIgnoreCase.cs",  # 只读例外的操作员比较规则（与 API 一致）
    "Rows*.cs",
    "SqlRead.cs",
    "Sta*.cs",
    "OperatorPin*.cs",  # 写线程按操作员固定，每个要登录的任务都经它
    "Tpl*.cs",
    "U8*.cs",
    "VoucherAttach.cs",  # 单据附件列表，还没有用例
    "VoucherRead.cs",
    "Watchdog.cs",  # 每个请求登记忙闲，健康检查按它回 503
    "StopGuard.cs",  # 服务停止限时退出（OnStop、看门狗强制结束前报告已停止）
    "WorkContext.cs",
    "WorkItem.cs",
    "WorkRun.cs",
    "WriteGate*.cs",  # 全局写闸门：所有写路由都经过它
    "WriteClass*.cs",  # 写入分类：所有写路由登录前、出队后都经过它
    "WriteImplied.cs",  # 复合写入连带项：写入策略、只读例外、跨月检查共用的连带写入表
    "WriteQuota*.cs",  # 账套写入限额：策略开着时每个写任务都占、结算名额
)

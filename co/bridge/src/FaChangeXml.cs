using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // 固定资产变动单的 EAI 报文与组件调用（EAIFaCards.clsFaVouchers.Transact，直接调用，不经 ProcessEx）。纯函数 Build，--selftest 覆盖。
    // 报文形状取自实测：表头带模板的全部节点（没用到的留空）；表体是平铺的 <deptscale> 元素（每个使用部门一个，
    // 字段 assetno、deptno、deptscale、depreciationitemno、depreciationitemname、relativeprojectno、relativeprojectname、
    // relativecItemclsId），后面跟 <sourcescale>（资金来源，没有来源比例时一个空 sourcenum、比例 1）。
    // 不能用模板里的 <entry> 包一层：U8 回「传入的XML没有body节点:deptscale」；没有 sourcescale 回「未设置对象变量」。
    // 工作量信息 worktotal、accwork、workunit 只在 7 改为工作量法、8 工作总量调整时有值（FaChangeWork），其余留空。
    internal static class FaChangeXml
    {
        internal const string Root = "capitalvouchers";

        // 一个资金来源行：来源编码、比例（已规范文本）。
        internal sealed class Source
        {
            public string Num = "";
            public string Scale = "1";
        }

        // 报文：now.AssetNo 是卡片的资产编号（EAI 的 assetno，不是卡片编号），now.Sources 是资金来源比例，
        // date 是变动日期，period 是固定资产当前期间，depts 是变动后的使用部门。
        internal static string Build(FaChangeAsk ask, FaCardNow now, string currency, string date, int period, List<FaDeptRow> depts)
        {
            string asset = now.AssetNo;
            StringBuilder sb = Begin(Root, "add");
            sb.Append("<header>");
            ArcPartnerXml.Tag(sb, "vouchertype", FaChangeReq.Int(ask.Type));
            ArcPartnerXml.Tag(sb, "assetno", asset);
            ArcPartnerXml.Tag(sb, "voucherdata", ask.Value);
            ArcPartnerXml.Tag(sb, "currency", currency);
            ArcPartnerXml.Tag(sb, "exchangerate", ask.Rate.Length > 0 ? ask.Rate : "1");
            ArcPartnerXml.Tag(sb, "memreason", ask.Reason);
            ArcPartnerXml.Tag(sb, "siteafter", ask.SiteAfter);
            ArcPartnerXml.Tag(sb, "worktotal", ask.WorkTotal);
            ArcPartnerXml.Tag(sb, "accwork", ask.WorkDone);
            ArcPartnerXml.Tag(sb, "workunit", ask.WorkUnit);
            ArcPartnerXml.Tag(sb, "transdate", date);
            ArcPartnerXml.Tag(sb, "transperiod", FaChangeReq.Int(period));
            ArcPartnerXml.Tag(sb, "operator", ask.Handler);
            sb.Append("</header><body>");
            for (int i = 0; i < depts.Count; i++)
            {
                Dept(sb, asset, depts[i]);
            }
            Sources(sb, now.Sources);
            sb.Append("</body>");
            return End(sb, Root);
        }

        static void Dept(StringBuilder sb, string asset, FaDeptRow row)
        {
            sb.Append("<deptscale>");
            ArcPartnerXml.Tag(sb, "assetno", asset);
            ArcPartnerXml.Tag(sb, "deptno", row.Dept);
            ArcPartnerXml.Tag(sb, "deptscale", row.Scale);
            ArcPartnerXml.Tag(sb, "depreciationitemno", row.DeprAccount);
            ArcPartnerXml.Tag(sb, "depreciationitemname", row.DeprName);
            ArcPartnerXml.Tag(sb, "relativeprojectno", row.Project);
            ArcPartnerXml.Tag(sb, "relativeprojectname", row.ProjectName);
            ArcPartnerXml.Tag(sb, "relativecItemclsId", row.ProjectClass);
            sb.Append("</deptscale>");
        }

        // 没有资金来源比例的卡片发一个空来源、比例 1（实测必须有 sourcescale 节点）。
        static void Sources(StringBuilder sb, List<Source> sources)
        {
            if (sources == null || sources.Count == 0)
            {
                sb.Append("<sourcescale>");
                ArcPartnerXml.Tag(sb, "sourcenum", "");
                ArcPartnerXml.Tag(sb, "sourcescale", "1");
                sb.Append("</sourcescale>");
                return;
            }
            for (int i = 0; i < sources.Count; i++)
            {
                sb.Append("<sourcescale>");
                ArcPartnerXml.Tag(sb, "sourcenum", sources[i].Num);
                ArcPartnerXml.Tag(sb, "sourcescale", sources[i].Scale);
                sb.Append("</sourcescale>");
            }
        }

        // 调用组件：每次调用新建一个 clsFaVouchers 对象，用完释放（实测同一对象成功 Transact 之后再调用回 3705
        // 「对象打开时，不允许操作。」）。登录 by-ref 交给自己提交的导入组件，本次登录不放回缓存（LoginCache）。组件没注册 503。
        // 返回 U8 的应答原文；组件抛 COM 异常时：调用方式不符（成员缺失、参数个数或类型不对）503，其余把异常消息当应答，
        // 由回读判断（组件可能已提交）。
        internal static string Call(WorkContext ctx, string xml)
        {
            if (ctx.Session == null || ctx.Session.Login == null)
            {
                throw new BridgeException(500, "internal", "固定资产变动单缺少 U8 登录");
            }
            object eai = ComUtil.Create(FaChangeReq.ProgId);
            if (eai == null)
            {
                throw new BridgeException(503, "com_unavailable", FaChangeReq.ProgId + " 未注册");
            }
            try
            {
                ctx.DropLogin();
                object[] args = new object[] { xml, ctx.Session.Login };
                return Values.Text(ComUtil.CallRef(eai, FaChangeReq.Method, args, new int[] { 1 }));
            }
            catch (COMException ex)
            {
                Mismatch(ex);
                return ex.Message;
            }
            finally
            {
                ComUtil.Final(eai);
            }
        }

        // 组件没有这个成员、参数个数或类型不对：环境问题，不当 U8 拒绝。
        static void Mismatch(COMException ex)
        {
            int hr = ex.ErrorCode;
            if (hr == unchecked((int)0x80020006) || hr == unchecked((int)0x8002000E) || hr == unchecked((int)0x80020005))
            {
                throw new BridgeException(503, "com_unavailable", "U8 组件的调用方式不符：" + ex.Message);
            }
        }

        // 报文头：<ufinterface roottag='…' … proc='…' …><根标签>。调用方接着写字段和结束标签。
        static StringBuilder Begin(string root, string proc)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<ufinterface roottag='").Append(root).Append("' billtype='' docid='").Append(Guid.NewGuid().ToString("N"))
                .Append("' receiver='u8' sender='' proc='").Append(proc)
                .Append("' codeexchanged='N' exportneedexch='N' version='2.0'><").Append(root).Append('>');
            return sb;
        }

        static string End(StringBuilder sb, string root)
        {
            return sb.Append("</").Append(root).Append("></ufinterface>").ToString();
        }
    }
}

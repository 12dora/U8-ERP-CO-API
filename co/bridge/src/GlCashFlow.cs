using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 现金流量录入 gl/vouchers/cash_flow：整张替换一张已有总账凭证的现金流量（GL_CashTable），同 U8「现金流量录入修改」。
    // 走 U8 组件 U8CashFlow.VoucherProvider，方法在非缺省接口 _IGlVoucherProvider 上（ComIface）：
    //   set objLogin → GetCashFlowColFromDB 取 U8 的集合 → 集合的 _IXmlSerializable.Save 得到结构和原有行 →
    //   按请求拼 rows（GlCashFlowXml）→ SaveCashFlowColFromXml(…, blnCheckCF=true)。
    // 组件认调用方事务（实测），全部放在桥自己的事务里；U8 自己核对现金流量合计与凭证金额，不符时抛错（409 u8_rejected）。
    // U8 不查期间和记账：桥拒绝总账已结账月份（409 period_closed）和作废凭证，已审核、已记账的凭证照常改（D10）。
    // 保存后在同一事务里回读核对，再提交；预演（rollback）走到提交点由钩子回滚。
    internal static class GlCashFlow
    {
        public const string ProgId = "U8CashFlow.VoucherProvider";
        public const string Iface = "_IGlVoucherProvider";
        public const string XmlIface = "_IXmlSerializable";
        public const string Table = "GL_accvouch";

        public static ApiResult Run(WorkContext ctx)
        {
            GlCfAsk ask = GlCashFlowReq.Parse(ctx.Item.Body, GlState.LoginYear(ctx));
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(GlCashFlowReq.RuleKey);
            PermCheck.RequireRule(perm, rule);
            if (ctx.Session == null || ctx.Session.Login == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录对象");
            }
            object conn = ctx.Conn;
            // 读取在事务之外：GetCashFlowColFromDB 在同一连接上嵌套打开记录集，ADO 手动事务下会报
            // 「不能在手动或分布事务方式下创建新的连接」（实测）。闸门与读取先做，事务里只保存和回读；锁键是凭证键。
            GlCfVoucher v = GlCashFlowGate.Load(conn, ask, perm, rule);
            object provider = null;
            bool open = false;
            try
            {
                provider = Open(ctx);
                string next = Rows(ctx, provider, ask, v);
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                Write(ctx, provider, v, next);
                StockCall.AfterCheck(ctx, delegate(object c) { GlCashFlowGate.Confirm(c, ask, v); }, Label(ask.Key));
                ctx.Item.TranAfter = CoTrans.Count(conn);
                Preview(ask);
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            finally
            {
                ComUtil.Final(provider);
            }
            CoRows.Note(ctx.Item, Op(ask));
            return ApiResult.Ok(Body(ask));
        }

        static object Open(WorkContext ctx)
        {
            object provider = ComUtil.Create(ProgId);
            if (provider == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 组件未注册");
            }
            try
            {
                ComIface.Set(provider, Iface, "objLogin", ctx.Session.Login);
            }
            catch (COMException ex)
            {
                ComUtil.Final(provider);
                throw Internal(ctx, ex, "U8 现金流量组件初始化失败");
            }
            return provider;
        }

        // 读出 U8 的现金流量集合并序列化（结构与原有行），按请求重排成要保存的 XML。
        static string Rows(WorkContext ctx, object provider, GlCfAsk ask, GlCfVoucher v)
        {
            object col = null;
            try
            {
                col = ComIface.Call(provider, Iface, "GetCashFlowColFromDB", Key(ctx.Conn, v, null));
                string xml = Values.Text(ComIface.Call(col, XmlIface, "Save", new object[0]));
                return GlCashFlowXml.Build(GlCashFlowXml.Parse(xml), v, ask);
            }
            catch (COMException ex)
            {
                throw Internal(ctx, ex, "读取 U8 现金流量失败");
            }
            finally
            {
                ComUtil.Final(col);
            }
        }

        // 组件保存。U8 的校验错误（如「你能录入的现金流量合计金额…」）以 COM 异常抛出，原文作 409 u8_rejected 的说明。
        static void Write(WorkContext ctx, object provider, GlCfVoucher v, string next)
        {
            object done;
            try
            {
                done = ComIface.Call(provider, Iface, "SaveCashFlowColFromXml", Key(ctx.Conn, v, next));
            }
            catch (COMException ex)
            {
                throw Com(ctx, ex);
            }
            if (!Values.Flag(done))
            {
                CoRows.Note(ctx.Item, "SaveCashFlowColFromXml false");
                throw GlCashFlowXml.Rejected("U8 未保存现金流量");
            }
        }

        // 组件建立、接口、读取阶段的 COM 错误是服务端问题（500），不是 U8 对请求的拒绝。
        static BridgeException Internal(WorkContext ctx, COMException ex, string what)
        {
            CoRows.Note(ctx.Item, "U8CashFlow " + ex.ErrorCode.ToString("X8", CultureInfo.InvariantCulture) + " " + what);
            return new BridgeException(500, "internal", what);
        }

        static BridgeException Com(WorkContext ctx, COMException ex)
        {
            CoRows.Note(ctx.Item, "U8CashFlow " + ex.ErrorCode.ToString("X8", CultureInfo.InvariantCulture));
            return GlCashFlowXml.Rejected(Text(ex));
        }

        // 参数同实测：(conn, "GL_accvouch", 期间 int, 类别序号 short, 凭证号 int, …)；读取末位是制单日期，保存末两位是 XML 与 blnCheckCF。
        internal static object[] Key(object conn, GlCfVoucher v, string xml)
        {
            if (xml == null)
            {
                DateTime day = DateTime.ParseExact(v.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                return new object[] { conn, Table, v.Key.Period, (short)v.Seq, v.Key.No, day };
            }
            return new object[] { conn, Table, v.Key.Period, (short)v.Seq, v.Key.No, xml, true };
        }

        static string Text(COMException ex)
        {
            string text = (ex.Message ?? "").Replace("\r\n", "；").Replace("\n", "；").Trim();
            return text.Length > 0 ? "U8 拒绝保存现金流量：" + text : "U8 拒绝保存现金流量";
        }

        static void Preview(GlCfAsk ask)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["voucher"] = Label(ask.Key);
            info["entries"] = ask.Lines.Count;
            info["rows"] = ask.Rows();
            DryRun.Set("cash_flow", info);
        }

        static string Label(GlKey key)
        {
            return key.Period.ToString(CultureInfo.InvariantCulture) + "-" + key.Sign + "-" + key.No.ToString(CultureInfo.InvariantCulture);
        }

        static string Op(GlCfAsk ask)
        {
            return GlCashFlowReq.Op + " " + Label(ask.Key) + " rows " + ask.Rows().ToString(CultureInfo.InvariantCulture);
        }

        internal static Dictionary<string, object> Body(GlCfAsk ask)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["period"] = ask.Key.Period;
            body["sign"] = ask.Key.Sign;
            body["no"] = ask.Key.No;
            body["entries"] = ask.Lines.Count;
            body["rows"] = ask.Rows();
            return body;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.Common;

namespace U8Co
{
    // 报表组件要在报表自己的子系统（UAP_Report.SubID）登录上运行。请求的登录子系统（登录前按报表号推出）不同时，
    // 在同一请求里按 SubID 另开一次登录，用完即关；同一子系统且属于稀缺产品包时，本次登录用完即关、不放回登录缓存。
    internal static class UapLogin
    {
        // 返回另开的登录（调用方 Dispose）；用请求自己的登录时返回 null。
        public static U8Session ForReport(WorkContext ctx, string reportSub)
        {
            string current = WorkRun.SubOf(ctx.Item);
            string sub = reportSub == null || reportSub.Trim().Length == 0 ? current : reportSub.Trim().ToUpperInvariant();
            if (string.Equals(sub, current, StringComparison.OrdinalIgnoreCase))
            {
                if (UapGuard.IsScarce(sub))
                {
                    ctx.DropLogin();
                }
                return null;
            }
            U8Open ask = WorkRun.LoginAsk(ctx.Item);
            ask.SubId = sub;
            // 嵌套登录算在本请求原登录的许可名额里（同 StockOpening.WithLogin）；许可点数已满时照常 503 u8_license_full。
            LicenseHold.BeginNested();
            try
            {
                return U8Session.Open(ctx.Config, ask);
            }
            finally
            {
                LicenseHold.EndNested();
            }
        }
    }

    // 报表引擎要的 SqlClient 连接串（NetMetaConnString / NetDataConnString），由登录对象的 UfDbName（OLE DB）在内存里改写。
    // 结果含口令，只交给组件，不记日志、不进异常和响应。
    internal static class UapConn
    {
        // 引号里的分号、引号按连接串规则解析和转义（DbConnectionStringBuilder）。
        public static string NetString(string ole, string catalog)
        {
            DbConnectionStringBuilder src = Parse(ole);
            string server = Pick(src, "data source", "server");
            string user = Pick(src, "user id", "uid");
            string db = catalog ?? Pick(src, "initial catalog", "database");
            if (server == null || db == null)
            {
                throw new BridgeException(500, "internal", "登录对象的连接串缺少服务器或数据库");
            }
            DbConnectionStringBuilder dst = new DbConnectionStringBuilder();
            dst["Data Source"] = server;
            dst["Initial Catalog"] = db;
            if (user != null)
            {
                dst["User ID"] = user;
                dst["Password"] = PasswordOf(ole) ?? "";
            }
            else
            {
                dst["Integrated Security"] = "SSPI";
            }
            return dst.ConnectionString;
        }

        public static string PasswordOf(string ole)
        {
            return Pick(Parse(ole), "password", "pwd");
        }

        // 解析失败时的异常文本可能带连接串片段，不外传。
        static DbConnectionStringBuilder Parse(string ole)
        {
            DbConnectionStringBuilder b = new DbConnectionStringBuilder();
            try
            {
                b.ConnectionString = ole ?? "";
            }
            catch (ArgumentException)
            {
                throw new BridgeException(500, "internal", "登录对象的连接串无法解析");
            }
            return b;
        }

        static string Pick(DbConnectionStringBuilder b, string first, string second)
        {
            object v;
            if (b.TryGetValue(first, out v) && Convert.ToString(v).Length > 0)
            {
                return Convert.ToString(v);
            }
            return b.TryGetValue(second, out v) && Convert.ToString(v).Length > 0 ? Convert.ToString(v) : null;
        }
    }
}

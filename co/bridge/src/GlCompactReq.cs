using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 凭证整理的一个凭证类别：Base 是已记账的最大凭证号（整理从 Base+1 起连续编号），Count 是要参与整理的未记账凭证张数，
    // Moved 是号码会变的张数，Max 是这些凭证当前的最大号。
    internal sealed class GlCompactSign
    {
        public string Sign = "";
        public int Seq;
        public int Base;
        public int Count;
        public int Moved;
        public int Max;

        public int LastNo
        {
            get { return Base + Count; }
        }
    }

    // gl/vouchers/compact 的请求。Order：number | date | audit，对应 U8 的 sortType 0 / 1 / 2。
    internal sealed class GlCompactAsk
    {
        public int Year;
        public int Period;
        public string Order = GlCompactReq.Orders[0];
        public List<GlCompactSign> Signs = new List<GlCompactSign>();

        public int SortType
        {
            get { return Array.IndexOf(GlCompactReq.Orders, Order); }
        }

        public int Moved()
        {
            int n = 0;
            foreach (GlCompactSign s in Signs)
            {
                n += s.Moved;
            }
            return n;
        }

        public string Summary()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Year.ToString(CultureInfo.InvariantCulture)).Append("年").Append(Period.ToString(CultureInfo.InvariantCulture))
                .Append("期 按").Append(GlCompactReq.OrderText(Order));
            return sb.ToString();
        }
    }

    // 登录前的字段校验（只抛 400）、锁键和常量。处理在 GlCompact。第二级写入：只对测试账套开放（TestAccountGate）。
    internal static class GlCompactReq
    {
        public const string Op = "compact";
        public const string Path = Requests.GlRoot + Op;
        // 权限规则键（PermRegistryGlNet）：功能号同 U8「凭证整理」GL0202，与删除凭证的检查分开登记。
        public const string Rule = "write:gl:compact";
        public const string TestOnly = "凭证整理只对配置为测试账套的账套开放";
        internal static readonly string[] Orders = new string[] { "number", "date", "audit" };
        // 一次整理改号的凭证张数上限（U8 的整理在自己的事务里做完，缺省 60 秒）；更多请在 U8 客户端整理。
        public const int MaxMoved = 2000;

        public const string SerialText = "凭证整理需要开启写入串行（serializeWrites）";

        // 单张凭证的修改、删除、作废、审核等按凭证键锁，与整理的锁不相交；serializeWrites 开着（全局或按账套）时
        // 同一账套的写入本来就串行，整理期间不会有桥的其他总账写入。关着时不整理（含预演），409。
        public static void RequireSerial(WorkItem item)
        {
            if (!WriteGate.Enabled(item))
            {
                throw GlState.Refuse(SerialText);
            }
        }

        // loginYear 为 0 时只校验形状（登录前）；fiscal_year 省略取登录日期的年份，给了必须是它。
        public static GlCompactAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlCompactAsk ask = new GlCompactAsk();
            object year = GlReq.Field(body, "fiscal_year");
            ask.Year = year == null ? loginYear : GlReq.IntIn(year, "fiscal_year", 1900, 9999);
            object period = GlReq.Field(body, "period");
            if (period == null)
            {
                throw GlReq.Bad("缺少 period", "period");
            }
            ask.Period = GlReq.IntIn(period, "period", 1, 12);
            object order = GlReq.Field(body, "order");
            if (order != null)
            {
                string text = order as string;
                if (text == null || Array.IndexOf(Orders, text) < 0)
                {
                    throw GlReq.Bad("order 只能是 number、date 或 audit", "order");
                }
                ask.Order = text;
            }
            if (loginYear > 0 && ask.Year != loginYear)
            {
                throw GlReq.Bad("fiscal_year 必须是登录日期 date 的年份 " + loginYear.ToString(CultureInfo.InvariantCulture), "fiscal_year");
            }
            return ask;
        }

        public static string OrderText(string order)
        {
            if (order == "date")
            {
                return "制单日期";
            }
            return order == "audit" ? "审核日期" : "凭证号";
        }

        // 锁键："gl:compact:<年度>-<期间>"，加记账 / 取消记账 / 红字冲销的 "gl:post"、结账的 "period:gl"、
        // 结转的 "gl:transfer:<年度>-<期间>" 和常见类别的新凭证编号 "new:gl:<类别>"（与 gl/vouchers/create 互斥）。
        // 单张凭证的修改、删除按凭证键锁，不在这里：由写入串行（serializeWrites，RequireSerial）排开；整理前查 GL_mvcontrol。
        public static string[] LockKeys(Dictionary<string, object> body, string loginYear)
        {
            object fiscal = Requests.Field(body, "fiscal_year");
            string year = fiscal == null ? loginYear : Requests.KeyPart(fiscal);
            string month = year + "-" + Requests.KeyPart(Requests.Field(body, "period"));
            List<string> keys = new List<string>();
            keys.Add("gl:compact:" + month);
            keys.Add("gl:post");
            keys.Add("period:gl");
            keys.Add("gl:transfer:" + month);
            foreach (string sign in GlTransferReq.Signs)
            {
                keys.Add("new:gl:" + sign);
            }
            return keys.ToArray();
        }
    }
}

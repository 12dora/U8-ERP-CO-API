using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 变动单的工作量信息（报文表头 worktotal 工作总量、accwork 累计工作量、workunit 工作量单位；请求的 work_total、work_done、work_unit）：
    //   7 折旧方法调整：目标折旧方法用工作量信息（fa_Depreciations.bNeedWorkInfo=1）时必须给 work_total、work_unit（400），
    //     work_done 缺省 0；目标不用工作量信息时三者都不能给（400），表头留空。卡片当前方法用工作量信息时 409：
    //     改出工作量法时表头该留空还是带卡片现值没有实测过，请在 U8 客户端处理。
    //   8 工作总量调整：value 是变动后的工作总量；卡片当前方法不用工作量信息 409，与卡片现值相同 409；
    //     表头工作总量取 value，工作量单位、累计工作量取卡片现值（只改总量）；不收 work_*（400）。
    //   其余类型不收 work_*（400）。
    // 实测（2026-11-29 测试账套）：7 改工作量法 worktotal 1000、accwork 0、workunit 小时成功，卡片新版本 dblCanWork 1000、
    // sWorkUnit 小时；workunit 为空 U8 回「<工作量单位>不能为空」。之后 8 给 1001 成功，变动单前后 1000 → 1001。
    // 纯判断 Method、Total --selftest 覆盖（FaChangeValueSelfTest）。
    internal static class FaChangeWork
    {
        public const string NotWork = "该资产的折旧方法不按工作量计提，不能调整工作总量";
        public const string FromWork = "卡片当前的折旧方法按工作量计提，改为其他折旧方法请在 U8 客户端处理";
        // fa_Cards.sWorkUnit nvarchar(10)。
        public const int UnitMax = 10;
        const int TextMax = 50;
        // 整数部分最多 12 位（U8 另有「变动后工作总量整数位超长」的检查，按账套的卡片项目长度），最多 2 位小数。
        static readonly Regex QuantityRe = new Regex("^[0-9]{1,12}(\\.[0-9]{1,2})?\\z", RegexOptions.CultureInvariant);

        // 登录前：只有 7 收 work_*（形状校验）；其余类型给了就 400。
        internal static void Parse(FaChangeAsk ask, Dictionary<string, object> body)
        {
            object total = Requests.Field(body, "work_total");
            object unit = Requests.Field(body, "work_unit");
            object done = Requests.Field(body, "work_done");
            if (ask.Type != 7)
            {
                string given = Given(total != null, unit != null, done != null);
                if (given != null)
                {
                    throw FaChangeReq.Bad(given + " 只用于折旧方法调整（7）改为按工作量计提的方法"
                        + (ask.Type == 8 ? "；工作总量调整的新总量放在 value" : ""), given);
                }
                return;
            }
            ask.WorkTotal = total == null ? "" : Quantity(Plain(total, "work_total"), "work_total", false);
            ask.WorkUnit = FaChangeReq.Text(unit, "work_unit", UnitMax, false);
            ask.WorkDone = done == null ? "" : Quantity(Plain(done, "work_done"), "work_done", true);
        }

        // 给了的第一个 work_* 字段名，都没给 null。
        static string Given(bool total, bool unit, bool done)
        {
            if (total)
            {
                return "work_total";
            }
            if (unit)
            {
                return "work_unit";
            }
            return done ? "work_done" : null;
        }

        // 8 的 value（文本，同其他类型）：变动后的工作总量，大于 0。
        internal static string Value(object value)
        {
            return Quantity(FaChangeReq.Text(value, "value", TextMax, true), "value", false);
        }

        static string Plain(object value, string at)
        {
            string text = value as string;
            return text != null ? text.Trim() : FaChangeReq.Plain(FaChangeReq.Number(value, at));
        }

        static string Quantity(string text, string at, bool zeroAllowed)
        {
            decimal n;
            if (!QuantityRe.IsMatch(text) || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n)
                || (!zeroAllowed && n <= 0m))
            {
                throw FaChangeReq.Bad(at + " 必须是" + (zeroAllowed ? "不小于 0" : "大于 0") + " 的数，整数最多 12 位、最多 2 位小数", at);
            }
            return text;
        }

        // 调用 U8 之前（档案核对、相同值之后）：7 按变动前后的方法，8 按卡片当前方法和工作量现值；通过时填好报文表头的工作量信息。
        internal static void Check(object conn, FaChangeAsk ask, FaCardNow now, FaPeriod period)
        {
            BridgeException refusal = null;
            if (ask.Type == 7)
            {
                refusal = Method(ask, FaChangeSql.NeedsWork(conn, now.Method), FaChangeSql.NeedsWork(conn, ask.Value));
            }
            else if (ask.Type == 8)
            {
                bool work = FaChangeSql.NeedsWork(conn, now.Method);
                if (work)
                {
                    FaChangeSql.Work(conn, now, period);
                }
                refusal = Total(ask, now, work);
            }
            if (refusal != null)
            {
                throw refusal;
            }
        }

        // 纯判断（7）：fromWork、toWork 是变动前、后的方法用工作量信息。返回拒绝（409 或 400），null 放行并补 work_done 缺省 0。
        internal static BridgeException Method(FaChangeAsk ask, bool fromWork, bool toWork)
        {
            if (fromWork)
            {
                return ArcGuard.State(FromWork);
            }
            if (!toWork)
            {
                string given = Given(ask.WorkTotal.Length > 0, ask.WorkUnit.Length > 0, ask.WorkDone.Length > 0);
                return given == null ? null : FaChangeReq.Bad(given + " 只在改为按工作量计提的折旧方法时给", given);
            }
            if (ask.WorkTotal.Length == 0)
            {
                return FaChangeReq.Bad("改为按工作量计提的折旧方法要给 work_total（工作总量）", "work_total");
            }
            if (ask.WorkUnit.Length == 0)
            {
                return FaChangeReq.Bad("改为按工作量计提的折旧方法要给 work_unit（工作量单位）", "work_unit");
            }
            if (ask.WorkDone.Length == 0)
            {
                ask.WorkDone = "0";
            }
            return null;
        }

        // 纯判断（8）：work 是卡片当前方法用工作量信息，now 带工作量现值（FaChangeSql.Work）。返回拒绝（409），null 放行并填表头。
        internal static BridgeException Total(FaChangeAsk ask, FaCardNow now, bool work)
        {
            if (!work)
            {
                return ArcGuard.State(NotWork);
            }
            if (Same(ask.Value, now.WorkTotal))
            {
                return ArcGuard.State(FaChangeValue.Same);
            }
            ask.WorkTotal = ask.Value;
            ask.WorkUnit = now.WorkUnit;
            ask.WorkDone = now.WorkDone.Length > 0 ? now.WorkDone : "0";
            return null;
        }

        static bool Same(string a, string b)
        {
            decimal x, y;
            return decimal.TryParse(a, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out x)
                && decimal.TryParse(b, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out y) && x == y;
        }

        // 预演 detail 与审计备注：给了（或 8 填好了）工作总量时列出三项。
        internal static void Preview(FaChangeAsk ask, Dictionary<string, object> d)
        {
            if (ask.WorkTotal.Length == 0)
            {
                return;
            }
            d["work_total"] = ask.WorkTotal;
            d["work_unit"] = ask.WorkUnit;
            d["work_done"] = ask.WorkDone;
        }

        internal static string Note(FaChangeAsk ask)
        {
            return ask.WorkTotal.Length == 0 ? "" : " work_total=" + ask.WorkTotal + " work_done=" + ask.WorkDone;
        }
    }
}

using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 变动内容（请求的 value，报文的 voucherdata）按变动类型的规则：登录前的形状校验（400，field=value）、调用 U8 之前的
    // 档案核对（400）、与卡片现值相同（4、6、7、10，409）、折旧方法调整的限制（409）。U8 自己的检查仍在组件里（拒绝 409 u8_rejected）。
    // 纯判断 --selftest 覆盖（FaChangeValueSelfTest）。
    //   1、2、11：变动金额，大于 0。5：变动后的累计折旧；9：变动后的净残值金额（不是净残值率）；两者不小于 0，只校验格式：
    //     累计折旧在 fa_DeprTransactions 和变动单里，桥读不准；净残值 U8 按换算出的净残值率比较。是否相同、是否超限都由 U8 判断。
    //   6：变动后的使用年限（月）1 到 999。4、7、10：变动后的使用状况、折旧方法、资产类别编码。
    internal static class FaChangeValue
    {
        public const string Same = "变动后内容与变动前相同";
        public const string WorkLoad = "工作量法的折旧方法调整请在 U8 客户端处理";
        public const int CodeMax = 20;
        const int TextMax = 50;
        static readonly Regex AmountRe = new Regex("^[0-9]{1,12}(\\.[0-9]{1,2})?\\z", RegexOptions.CultureInvariant);
        static readonly Regex CodeRe = new Regex("^[0-9A-Za-z_.-]+\\z", RegexOptions.CultureInvariant);
        static readonly Regex MonthsRe = new Regex("^[1-9][0-9]{0,2}\\z", RegexOptions.CultureInvariant);

        // 档案核对（FaCardSql.Leaf 的格式）：{ 表, 编码列, 标签, 字段名, 是否要求末级 }。
        static readonly string[] StatusRef = new string[] { "fa_Status", "sID", "使用状况", "value", "1" };
        static readonly string[] MethodRef = new string[] { "fa_Depreciations", "sID", "折旧方法", "value", "" };
        static readonly string[] TypeRef = new string[] { "fa_AssetTypes", "sNum", "资产类别", "value", "1" };
        // 使用状况树的根（实测不能选作使用状况，按前缀判断不出它不是末级）。
        const string StatusRoot = "0";

        // 审计备注里的字段名（同档案 fa_card 的字段名），下标是类型减 1；9 的变动单记的是净残值率。
        static readonly string[] Fields = new string[]
        {
            "original_value", "original_value", "depts", "status_code", "accumulated_depreciation", "useful_life_months",
            "depreciation_method_code", "work_total", "net_salvage_rate", "type_code", "impairment", "impairment", "impairment"
        };

        internal static bool IsCode(int type)
        {
            return type == 4 || type == 7 || type == 10;
        }

        internal static string Field(int type)
        {
            return Fields[type - 1];
        }

        // 登录前：按类型校验 value 的形状，返回报文里用的文本。type 是支持的类型。
        internal static string Parse(int type, object value)
        {
            if (IsCode(type))
            {
                return Code(value);
            }
            if (type == 6)
            {
                return Months(value);
            }
            return Amount(value, type == 5 || type == 9);
        }

        static string Code(object value)
        {
            string text = FaChangeReq.Text(value, "value", CodeMax, true);
            if (!CodeRe.IsMatch(text))
            {
                throw FaChangeReq.Bad("value 必须是编码：只含数字、字母、下划线、点和连字符", "value");
            }
            return text;
        }

        static string Months(object value)
        {
            string text = FaChangeReq.Text(value, "value", TextMax, true);
            if (!MonthsRe.IsMatch(text))
            {
                throw FaChangeReq.Bad("value 必须是 1 到 999 的整数（变动后的使用年限，月）", "value");
            }
            return text;
        }

        static string Amount(object value, bool zeroAllowed)
        {
            string text = FaChangeReq.Text(value, "value", TextMax, true);
            decimal n;
            if (!AmountRe.IsMatch(text) || !Number(text, out n) || (!zeroAllowed && n <= 0m))
            {
                throw FaChangeReq.Bad("value 必须是" + (zeroAllowed ? "不小于 0" : "大于 0") + " 的金额，最多 2 位小数", "value");
            }
            return text;
        }

        // 调用 U8 之前（预演停点之前）：编码类核对档案存在、末级（400，并把 value 换成库里的写法）；
        // 与卡片现值相同、变动前后有工作量法的折旧方法调整 409（不计提折旧资产等其余规则由 U8 判断）。
        internal static void Check(object conn, FaChangeAsk ask, FaCardNow now)
        {
            Lookup(conn, ask);
            string refusal = Judge(ask.Type, ask.Value, Current(ask.Type, now));
            if (refusal == null && ask.Type == 7)
            {
                refusal = MethodRefusal(FaChangeSql.UsesWork(conn, now.Method, ask.Value));
            }
            if (refusal != null)
            {
                throw ArcGuard.State(refusal);
            }
        }

        static void Lookup(object conn, FaChangeAsk ask)
        {
            if (!IsCode(ask.Type))
            {
                return;
            }
            string[] spec = ask.Type == 4 ? StatusRef : (ask.Type == 7 ? MethodRef : TypeRef);
            ask.Value = FaCardSql.Leaf(conn, spec, ask.Value, spec[3]);
            if (ask.Type == 4 && ask.Value == StatusRoot)
            {
                throw FaChangeReq.Bad("使用状况 " + StatusRoot + " 不是末级", "value");
            }
        }

        // 卡片当前版本上的变动前值；其余类型不比较（金额增减类没有变动前值，5、9 交给 U8）。
        internal static string Current(int type, FaCardNow now)
        {
            switch (type)
            {
                case 4: return now.Status;
                case 6: return now.Life;
                case 7: return now.Method;
                case 10: return now.TypeCode;
                default: return null;
            }
        }

        // 纯判断：与变动前相同返回拒绝原因（编码不分大小写），null 放行；current 为 null 时不比较。
        internal static string Judge(int type, string value, string current)
        {
            return current != null && string.Equals(value, current.Trim(), StringComparison.OrdinalIgnoreCase) ? Same : null;
        }

        // 纯判断（折旧方法调整）：workLoad 是变动前后有工作量法（接口不传工作总量，没有实测过）。返回拒绝原因，null 放行。
        // 不计提折旧资产的拒绝交给 U8：资产类别的计提属性可能盖过使用状况，桥判断会误拒。
        internal static string MethodRefusal(bool workLoad)
        {
            return workLoad ? WorkLoad : null;
        }

        static bool Number(string text, out decimal n)
        {
            return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n);
        }
    }
}

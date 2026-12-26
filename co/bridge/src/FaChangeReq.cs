using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 卡片当前版本的一个使用部门（沿用到变动单的表体；科目、项目名称取卡片上已有的）。Scale 是去尾零的比例文本。
    internal sealed class FaDeptRow
    {
        public string Dept = "";
        public string Scale = "";
        public string DeprAccount = "";
        public string DeprName = "";
        public string ProjectClass = "";
        public string Project = "";
        public string ProjectName = "";
    }

    // fa/changes/create 的请求。
    internal sealed class FaChangeAsk
    {
        public string Card = "";
        public string AssetNo = "";
        public int Type;
        public string Value = "";
        public string Reason = "";
        public string SiteAfter = "";
        public string Handler = "";
        public string Currency = "";
        public string Rate = "";
        // 工作量信息（报文表头 worktotal、workunit、accwork）：7 改为工作量法时请求给，8 由 FaChangeWork 按 value 和卡片现值填；其余为空。
        public string WorkTotal = "";
        public string WorkUnit = "";
        public string WorkDone = "";
    }

    // 固定资产变动单新增 fa/changes/create 在登录前的校验（400、不支持的变动类型 409）、锁键和常量。处理在 FaChange，报文在 FaChangeXml。
    // 经 U8 官方 EAI 组件 EAIFaCards.clsFaVouchers.Transact 直接调用（ImOperation 没有 capitalvouchers，不能走 ProcessEx）；
    // 登录子系统与固定资产卡片写入一致取 AS（实测探查用 FA 也成功，要改只改 Sub）。
    // 只收现场实测通过的变动类型（Supported）：其余类型一律 409，请在 U8 客户端办理（3 部门转移被组件回 BOF/EOF，
    // 12 转回减值准备回「未设置对象变量」，13 减值准备期初实测被 U8 记成计提减值准备）；某个类型实测通过后往 Supported 里加，
    // value 的规则在 FaChangeValue，工作量信息（7、8）在 FaChangeWork。
    internal static class FaChangeReq
    {
        public const string Path = "/u8co/v1/fa/changes/create";
        public const string Action = "fa_change_create";
        public const string RuleKey = "write:fa:change";
        // 写入分类：type 与固定资产卡片的新增、撤销同为 fa_card，op 单列 fa_change。
        public const string Op = "fa_change";
        public const string Sub = "AS";
        public const string ProgId = "EAIFaCards.clsFaVouchers";
        public const string Method = "Transact";
        public const int ReasonMax = 200;
        public const int Types = 13;
        // 现场实测通过的变动类型。
        internal static readonly int[] Supported = new int[] { 1, 2, 4, 5, 6, 7, 8, 9, 10, 11 };
        // 暂不支持的变动类型的 409 消息（同 12f4f11）。
        public const string Unsupported = "该变动类型暂不支持经接口办理，请在 U8 客户端操作";

        // 登录前的字段名单（RequestsSpecs 的 ExtraSpecs）：dry_run、幂等键在字段校验前已取走。
        internal static readonly string[] Spec = new string[]
        {
            Path, "card", "asset_no", "change_type", "value", "reason", "site_after", "handler", "currency", "exchange_rate",
            "work_total", "work_unit", "work_done"
        };

        public static bool IsPath(string path)
        {
            return path == Path;
        }

        internal static bool IsSupported(int type)
        {
            return Array.IndexOf(Supported, type) >= 0;
        }

        public static FaChangeAsk Parse(Dictionary<string, object> body)
        {
            FaChangeAsk ask = new FaChangeAsk();
            object card = Requests.Field(body, "card");
            object asset = Requests.Field(body, "asset_no");
            if ((card == null) == (asset == null))
            {
                throw Bad("card（卡片编号）与 asset_no（资产编号）必须给且只能给一个", card == null ? "asset_no" : "card");
            }
            if (card != null)
            {
                ask.Card = Text(card, "card", 20, true);
            }
            else
            {
                ask.AssetNo = Text(asset, "asset_no", 37, true);
            }
            ask.Type = TypeOf(Requests.Field(body, "change_type"));
            if (!IsSupported(ask.Type))
            {
                throw ArcGuard.State(Unsupported);
            }
            ask.Reason = Text(Requests.Field(body, "reason"), "reason", ReasonMax, true);
            ask.SiteAfter = Text(Requests.Field(body, "site_after"), "site_after", 50, false);
            ask.Handler = Text(Requests.Field(body, "handler"), "handler", 20, false);
            ask.Currency = Text(Requests.Field(body, "currency"), "currency", 8, false);
            ask.Rate = Rate(Requests.Field(body, "exchange_rate"), ask.Currency);
            ask.Value = FaChangeValue.Parse(ask.Type, Requests.Field(body, "value"));
            FaChangeWork.Parse(ask, body);
            return ask;
        }

        // 变动类型 1 到 13。
        static int TypeOf(object value)
        {
            long n = value is int ? (int)value : (value is long ? (long)value : 0);
            if (n < 1 || n > Types)
            {
                throw Bad("change_type 必须是 1 到 13 的整数（1 原值增加、2 原值减少、3 部门转移、4 使用状况调整、5 累计折旧调整、"
                    + "6 可使用月份调整、7 折旧方法调整、8 工作总量调整、9 净残值调整、10 类别调整、11 计提减值准备、12 转回减值准备、13 减值准备期初）",
                    "change_type");
            }
            return (int)n;
        }

        // 汇率：给了币种才有意义；没给币种时不能单给汇率。
        static string Rate(object value, string currency)
        {
            if (value == null)
            {
                return "";
            }
            decimal rate = Number(value, "exchange_rate");
            if (rate <= 0m || rate > 1000000m)
            {
                throw Bad("exchange_rate 必须大于 0", "exchange_rate");
            }
            if (currency.Length == 0)
            {
                throw Bad("指定 exchange_rate 时须同时提供 currency", "exchange_rate");
            }
            return Plain(rate);
        }

        // 字符串字段：去首尾空白，不含控制字符；required 为 false 时没给返回空串。
        internal static string Text(object value, string at, int max, bool required)
        {
            if (value == null)
            {
                if (required)
                {
                    throw Bad("缺少 " + Last(at), at);
                }
                return "";
            }
            string text = value as string;
            text = text == null ? null : text.Trim();
            if (text == null || text.Length == 0 || text.Length > max || HasControl(text))
            {
                throw Bad(Last(at) + " 必须是 1 到 " + Int(max) + " 个字符的文本，不含控制字符", at);
            }
            return text;
        }

        static bool HasControl(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    return true;
                }
            }
            return false;
        }

        // 数字：JSON 数字或数字文本。
        internal static decimal Number(object value, string at)
        {
            decimal n;
            if (value is int)
            {
                return (int)value;
            }
            if (value is long)
            {
                return (long)value;
            }
            if (value is decimal)
            {
                return (decimal)value;
            }
            if (value is double)
            {
                return FromDouble((double)value, at);
            }
            string text = value as string;
            if (text != null && decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n))
            {
                return n;
            }
            throw Bad(Last(at) + " 必须是数字", at);
        }

        // JSON 的浮点数：NaN、无穷、超出 decimal 范围 400。
        static decimal FromDouble(double d, string at)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                throw Bad(Last(at) + " 必须是数字", at);
            }
            try
            {
                return (decimal)d;
            }
            catch (OverflowException)
            {
                throw Bad(Last(at) + " 必须是数字", at);
            }
        }

        // 去尾零的十进制文本（1.0 → 1）。
        internal static string Plain(decimal value)
        {
            string text = value.ToString(CultureInfo.InvariantCulture);
            return text.IndexOf('.') < 0 ? text : text.TrimEnd('0').TrimEnd('.');
        }

        // 错误消息里的字段名：路径最后一段。
        static string Last(string at)
        {
            int dot = at.LastIndexOf('.');
            return dot < 0 ? at : at.Substring(dot + 1);
        }

        // 锁键：卡片（或资产编号）与固定资产卡片档案写入同一把 "arc:fa_card:<编码>"，另持档案 EAI 写的全局键 "arc:write"
        // （同 DocLocks 档案写入：几个 STA 工人同时做 EAI 写会一起卡住）。请求体不合法时返回空。
        public static string[] LockKeys(Dictionary<string, object> body)
        {
            try
            {
                FaChangeAsk ask = Parse(body);
                string code = (ask.Card.Length > 0 ? ask.Card : ask.AssetNo).ToUpperInvariant();
                return new string[] { "arc:fa_card:" + code, "arc:write" };
            }
            catch (BridgeException)
            {
                return new string[0];
            }
        }

        // 审计备注。
        public static string Title(FaChangeAsk ask)
        {
            return "固定资产变动单 " + Int(ask.Type) + " " + (ask.Card.Length > 0 ? ask.Card : ask.AssetNo);
        }

        internal static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        internal static BridgeException Bad(string message, string field)
        {
            return new BridgeException(400, "bad_request", message, field);
        }
    }
}

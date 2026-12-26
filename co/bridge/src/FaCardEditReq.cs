using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 卡片修改可写的一个字段：API 字段名、fa_Cards 列、最长字符数（取自 U8 的字段定义 fa_Items）、是否必填、清空时写 NULL（否则写空串）。
    internal sealed class FaEditField
    {
        public string Tag;
        public string Column;
        public int Max;
        public bool Required;
        public bool NullWhenBlank;
        public string Kind = "t";

        public FaEditField(string tag, string column, int max, bool required, bool nullWhenBlank)
        {
            Tag = tag;
            Column = column;
            Max = max;
            Required = required;
            NullWhenBlank = nullWhenBlank;
        }

        public FaEditField As(string kind)
        {
            Kind = kind;
            return this;
        }
    }

    // 一次卡片修改：要改的字段（按请求顺序）和新值（去首尾空白，空串表示清空）、可选的当前值核对 expect（同一批字段）。
    internal sealed class FaEditPlan
    {
        public List<FaEditField> Fields = new List<FaEditField>();
        public Dictionary<string, string> Want = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Expect;
        // 修改前卡片的版本行数（写后、回读时核对行数没变）。
        public int Versions;
    }

    // 固定资产卡片修改（archives/update fa_card）的请求规则，登录前在 ArcReq.Parse 的 KindChecks 里调用。
    // 只收不需要变动单的可直改字段（fa_Items bEdit=1，共 12 项）；其余（原值、类别、状况、折旧方法等）仍是 400，原有的变动单说明。
    // U8 的 EAI 不提供卡片修改（710），改走受控 SQL（FaCardEdit）。
    internal static class FaCardEditReq
    {
        // 长度与可直改项照 fa_Items（bEdit=1）：名称 255、规格型号 255、存放地点 50、保管人 20、
        // 序列号 400、商品码 400、供应商编码 20、采购日期、建筑面积、间（座）数、电机数量、电机功率。
        internal static readonly FaEditField[] Allowed = new FaEditField[]
        {
            new FaEditField("name", "sAssetName", 255, true, false),
            new FaEditField("spec", "sStyle", 255, false, true),
            new FaEditField("location", "sSite", 50, false, true),
            new FaEditField("keeper", "sKeeper", 20, false, false),
            new FaEditField("series_num", "sSeriesNum", 400, false, true),
            new FaEditField("commodity_code", "sCommodityCode", 400, false, true),
            new FaEditField("vendor_code", "cVenCode", 20, false, true),
            new FaEditField("pur_date", "dPurDate", 10, false, true).As("d"),
            new FaEditField("build_area", "dblBuildArea", 20, false, true).As("n"),
            new FaEditField("build_num", "lBuildNum", 9, false, true).As("i"),
            new FaEditField("machin_num", "lMachinNum", 5, false, true).As("i"),
            new FaEditField("machin_w", "dblMachinW", 20, false, true).As("n")
        };

        internal static FaEditField Find(string tag)
        {
            for (int i = 0; i < Allowed.Length; i++)
            {
                if (string.Equals(Allowed[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                {
                    return Allowed[i];
                }
            }
            return null;
        }

        // 登录前：字段名、长度、必填（name 不能清空）、控制字符；不认识的卡片字段 400（变动单说明）。
        internal static FaEditPlan Plan(ArcReq req)
        {
            FaEditPlan plan = new FaEditPlan();
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                FaEditField field = Find(tags[i]);
                if (field == null)
                {
                    throw ArcReq.Bad(FaCardReq.UpdateText + "；本接口只改卡片可直改字段（name、spec、location、keeper、series_num、commodity_code、vendor_code、pur_date、build_area、build_num、machin_num、machin_w）", FieldPath.Join("fields", tags[i]));
                }
                plan.Fields.Add(field);
                plan.Want[field.Tag] = Text(req.Fields.Get(tags[i]), field, "fields");
            }
            plan.Expect = Expect(req, plan);
            return plan;
        }

        // 新值：去首尾空白；name 不能空；不超长、不含换行和制表符。空串（非必填）表示清空。
        static string Text(string raw, FaEditField field, string root)
        {
            string text = (raw ?? "").Trim();
            string at = FieldPath.Join(root, field.Tag);
            if (field.Required && text.Length == 0)
            {
                throw ArcReq.Bad("字段 " + field.Tag + " 不能为空", at);
            }
            if (text.Length > field.Max)
            {
                throw ArcReq.Bad("字段 " + field.Tag + " 最长 " + field.Max.ToString(CultureInfo.InvariantCulture) + " 个字符", at);
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < ' ' || text[i] == '\x7f')
                {
                    throw ArcReq.Bad("字段 " + field.Tag + " 不能含换行、制表符等控制字符", at);
                }
            }
            return Typed(text, field, at);
        }

        static string Typed(string text, FaEditField field, string at)
        {
            if (text.Length == 0 || field.Kind == "t")
            {
                return text;
            }
            if (field.Kind == "d")
            {
                return CheckDate(text, field, at);
            }
            if (field.Kind == "i")
            {
                int n;
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 0)
                {
                    throw ArcReq.Bad("字段 " + field.Tag + " 必须是不小于 0 的整数", at);
                }
                return n.ToString(CultureInfo.InvariantCulture);
            }
            decimal v;
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v) || v < 0m)
            {
                throw ArcReq.Bad("字段 " + field.Tag + " 必须是不小于 0 的数", at);
            }
            return v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        static string CheckDate(string text, FaEditField field, string at)
        {
            DateTime day;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                || day.Year < 1900 || day.Year > 9999)
            {
                throw ArcReq.Bad("字段 " + field.Tag + " 必须是 1900-01-01 到 9999-12-31 的 yyyy-MM-dd 日期", at);
            }
            return text;
        }

        // expect：{字段名: 修改前的值}，键必须是 fields 里要改的字段；值是字符串（空串或 null 表示当前为空）。
        // 请求体里没有 expect 返回 null；只有 fa_card 的修改接受 expect。
        internal static Dictionary<string, string> Parse(ArcReq req, object raw)
        {
            if (raw == null)
            {
                return null;
            }
            if (req.Op != "update" || !ArcFa.Is(req.Kind))
            {
                throw ArcReq.Bad("只有 fa_card 的修改支持 expect", "expect");
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw ArcReq.Bad("expect 必须是对象", "expect");
            }
            Dictionary<string, string> expect = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> pair in map)
            {
                FaEditField field = Find(pair.Key);
                if (field == null)
                {
                    throw ArcReq.Bad("expect 包含无法识别的字段 " + pair.Key + "，可用字段见 fa_card 可直改字段", FieldPath.Join("expect", pair.Key));
                }
                string value = pair.Value as string;
                if (pair.Value != null && value == null)
                {
                    throw ArcReq.Bad("expect." + field.Tag + " 必须是字符串", FieldPath.Join("expect", field.Tag));
                }
                expect[field.Tag] = (value ?? "").Trim();
            }
            return expect;
        }

        // 登记在请求上的 expect 必须是 fields 里的字段（核对的是「我要改的这一项现在是什么」）。
        static Dictionary<string, string> Expect(ArcReq req, FaEditPlan plan)
        {
            if (req.Expect == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, string> pair in req.Expect)
            {
                if (!plan.Want.ContainsKey(pair.Key))
                {
                    throw ArcReq.Bad("expect 的 " + pair.Key + " 不在 fields 里", FieldPath.Join("expect", pair.Key));
                }
            }
            return req.Expect;
        }

        // 登录前（ArcReq.Parse → FaCardReq.Check）：修改的请求整体校验一遍。
        internal static void Check(ArcReq req)
        {
            Plan(req);
        }
    }
}

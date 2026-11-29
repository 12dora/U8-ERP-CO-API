using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // U8 总账 VoucherDto / VoucherDetailDto（UFIDA.U8.GL.Dto）的晚绑定读写：属性按名字从派生类往基类找（DeclaredOnly，
    // 避免同名属性的二义性），写入时按属性类型转换（short、byte、int? 等）。缺属性抛 503 u8_unavailable。
    internal static class GlFxDto
    {
        // GetVouchDefualtValue 给的、U8 新增凭证时抄到结转凭证上的表头字段（X2：FrmVoucher.AddVoucher）。
        internal static readonly string[] HeadCopy = new string[]
        {
            "isignseq", "csign", "ino_id", "iperiod", "iyear", "dbill_date", "cbill", "csigntext"
        };

        public static PropertyInfo Prop(GlNet net, object target, string name)
        {
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null)
                {
                    return p;
                }
            }
            throw net.Unavailable(target.GetType().Name + " 没有属性 " + name);
        }

        // 有没有这个公共实例属性（不抛异常）。
        public static bool Has(object target, string name)
        {
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                if (t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) != null)
                {
                    return true;
                }
            }
            return false;
        }

        public static object Get(GlNet net, object target, string name)
        {
            return Prop(net, target, name).GetValue(target, null);
        }

        public static void Set(GlNet net, object target, string name, object value)
        {
            PropertyInfo p = Prop(net, target, name);
            p.SetValue(target, Convert(p.PropertyType, value), null);
        }

        // 转成属性类型；可空类型按基础类型转，null 原样。
        internal static object Convert(Type type, object value)
        {
            if (value == null)
            {
                return null;
            }
            Type basic = Nullable.GetUnderlyingType(type) ?? type;
            if (basic.IsInstanceOfType(value))
            {
                return value;
            }
            return System.Convert.ChangeType(value, basic, CultureInfo.InvariantCulture);
        }

        public static IList Details(GlNet net, object dto)
        {
            return Get(net, dto, "details") as IList;
        }

        // 照 U8 客户端保存新凭证：抄默认值、id 置空、_status=Insert；分录 inid 重排为 1..n、_status=Insert。
        // 手工编号（manual）时 ino_id 用桥给的号 no。汇兑损益、期间损益结转共用。
        public static void Fill(GlNet net, object dto, object defaults, bool manual, int no)
        {
            foreach (string name in HeadCopy)
            {
                Set(net, dto, name, Get(net, defaults, name));
            }
            if (manual)
            {
                Set(net, dto, "ino_id", no);
            }
            Set(net, dto, "id", null);
            Set(net, dto, "_status", "Insert");
            IList details = Details(net, dto);
            for (int i = 0; details != null && i < details.Count; i++)
            {
                Set(net, details[i], "inid", i + 1);
                Set(net, details[i], "_status", "Insert");
            }
        }

        public static List<GlFxLine> Lines(GlNet net, object dto)
        {
            List<GlFxLine> lines = new List<GlFxLine>();
            IList details = Details(net, dto);
            for (int i = 0; details != null && i < details.Count; i++)
            {
                object d = details[i];
                GlFxLine line = new GlFxLine();
                line.Entry = (int)Num(Get(net, d, "inid"));
                line.Account = Text(Get(net, d, "ccode"));
                line.Currency = Text(Get(net, d, "cexch_name"));
                line.Debit = Num(Get(net, d, "md"));
                line.Credit = Num(Get(net, d, "mc"));
                decimal fd = Num(Get(net, d, "md_f"));
                line.Fc = fd != 0 ? fd : Num(Get(net, d, "mc_f"));
                line.Rate = Num(Get(net, d, "nfrat"));
                for (int k = 0; k < GlTransferBal.AuxCols.Length; k++)
                {
                    line.Aux[k] = Text(Get(net, d, GlTransferBal.AuxCols[k]));
                }
                lines.Add(line);
            }
            return lines;
        }

        internal static string Text(object value)
        {
            return value == null ? "" : System.Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }

        internal static decimal Num(object value)
        {
            if (value == null || value is DBNull)
            {
                return 0m;
            }
            try
            {
                return System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return 0m;
            }
            catch (OverflowException)
            {
                return 0m;
            }
        }

        // 用 U8 自己的 Newtonsoft.Json（u8Home\Framework）序列化，空值不写（NullValueHandling.Ignore，同 U8 客户端
        // HttpClientHelper）。
        public static string Serialize(GlNet net, object dto)
        {
            Assembly asm = net.Need("Framework", "Newtonsoft.Json");
            Type convert = net.NeedType(asm, "Newtonsoft.Json.JsonConvert");
            Type settingsType = net.NeedType(asm, "Newtonsoft.Json.JsonSerializerSettings");
            Type nulls = net.NeedType(asm, "Newtonsoft.Json.NullValueHandling");
            MethodInfo method = convert.GetMethod("SerializeObject", BindingFlags.Public | BindingFlags.Static, null,
                new Type[] { typeof(object), settingsType }, null);
            PropertyInfo handling = settingsType.GetProperty("NullValueHandling", BindingFlags.Public | BindingFlags.Instance);
            if (method == null || handling == null)
            {
                throw net.Unavailable("Newtonsoft.Json 的 SerializeObject(object, JsonSerializerSettings) 与预期不符");
            }
            object settings = GlNet.Create(settingsType);
            handling.SetValue(settings, Enum.Parse(nulls, "Ignore"), null);
            string json = GlNet.Call(method, null, new object[] { dto, settings }) as string;
            if (json == null || json.Length == 0)
            {
                throw net.Unavailable("凭证序列化结果为空");
            }
            return json;
        }
    }
}

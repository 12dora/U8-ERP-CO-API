using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8CoManager
{
    /// <summary>「开始使用」可以读取的单据类型。DateKey、PartnerKey 是读取结果表头里的键。</summary>
    public sealed class GuideType
    {
        GuideType(string type, string name, string partnerKey, string dateKey)
        {
            Type = type;
            Name = name;
            PartnerKey = partnerKey;
            DateKey = dateKey;
        }

        public string Type { get; private set; }
        public string Name { get; private set; }
        public string PartnerKey { get; private set; }
        public string DateKey { get; private set; }

        public static GuideType[] All()
        {
            return new GuideType[]
            {
                new GuideType("sale_order", "销售订单", "ccuscode", "ddate"), new GuideType("dispatch", "发货单", "ccuscode", "ddate"),
                new GuideType("sale_invoice", "销售发票", "ccuscode", "ddate"), new GuideType("purchase_order", "采购订单", "cvencode", "dpodate"),
                new GuideType("purchase_in", "采购入库单", "cvencode", "ddate")
            };
        }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>对 API 服务的一次调用。实际调用和调用示例都由它生成，内容相同。</summary>
    public sealed class GuideCall
    {
        const string Root = "/v1/co/vouchers/";

        GuideCall(string url, string open)
        {
            Url = url;
            Open = open;
        }

        public string Url { get; private set; }

        /// <summary>请求体中密码之前的部分，只含 ASCII 字符。后面接 JSON 字符串形式的密码和右花括号。</summary>
        public string Open { get; private set; }

        public string Body(string password)
        {
            return Open + Quote(password ?? "") + "}";
        }

        /// <summary>按单据日期查最近一张单据的主键和往来单位名称。</summary>
        public static GuideCall Newest(string address, LoginRequest login, GuideType type)
        {
            return Create(address, "search?fields=items.id,items.partner_name", login, type, "\"order\":\"desc\",\"limit\":1");
        }

        /// <summary>按主键读取一张单据。</summary>
        public static GuideCall Load(string address, LoginRequest login, GuideType type, long id)
        {
            string fields = "head." + type.DateKey + ",head." + type.PartnerKey + ",lines.cinvcode,lines.iquantity";
            return Create(address, "load?fields=" + fields, login, type, "\"id\":" + id.ToString(CultureInfo.InvariantCulture));
        }

        static GuideCall Create(string address, string route, LoginRequest login, GuideType type, string rest)
        {
            StringBuilder open = new StringBuilder("{");
            Add(open, "acc", login.Account);
            Add(open, "year", login.Year);
            Add(open, "date", login.Date);
            Add(open, "operator", login.Operator);
            Add(open, "type", type.Type);
            return new GuideCall(Address(address) + Root + route, open.Append(rest).Append(",\"password\":").ToString());
        }

        static void Add(StringBuilder text, string key, string value)
        {
            text.Append(Quote(key)).Append(':').Append(Quote((value ?? "").Trim())).Append(',');
        }

        /// <summary>核对并整理 API 服务地址，去掉末尾的斜杠。</summary>
        public static string Address(string text)
        {
            Uri uri;
            if (!Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            {
                throw new ToolException("API 服务地址须以 http:// 或 https:// 开头，例如 https://u8co.example.com。");
            }
            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }

        /// <summary>本机 API 服务的地址：使用 HTTPS 且证书上有主机名时用主机名；只监听本机时不换。</summary>
        public static string Suggested(ListenInfo listen)
        {
            Uri uri;
            if (listen.CertificateHost == null || !Uri.TryCreate(listen.Address, UriKind.Absolute, out uri) || uri.IsLoopback)
            {
                return listen.Address;
            }
            return new UriBuilder(uri) { Host = listen.CertificateHost }.Uri.GetLeftPart(UriPartial.Authority);
        }

        // 非 ASCII 字符写成 \u 形式：示例存成文件后，不受文件编码影响。
        static string Quote(string value)
        {
            StringBuilder text = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"' || c == '\\')
                {
                    text.Append('\\').Append(c);
                }
                else if (c < ' ' || c > '~')
                {
                    text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    text.Append(c);
                }
            }
            return text.Append('"').ToString();
        }
    }
}

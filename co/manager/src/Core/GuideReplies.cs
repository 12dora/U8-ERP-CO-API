using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    public sealed class ApiReply
    {
        public int Status { get; set; }
        public string Body { get; set; }
    }

    /// <summary>「开始使用」读到的单据。</summary>
    public sealed class GuideDocument
    {
        public string Number { get; set; }
        public string Date { get; set; }
        public string Partner { get; set; }
        public string Lines { get; set; }
    }

    /// <summary>查询结果里的一张单据。</summary>
    public sealed class GuideFound
    {
        public long Id { get; set; }
        public string PartnerName { get; set; }
    }

    /// <summary>解读 API 服务的应答，纯函数。</summary>
    public static class GuideReplies
    {
        const string Nothing = "—";
        const int DayLength = 10;

        static readonly Dictionary<string, string> Hints = new Dictionary<string, string>
        {
            { "unauthorized", "请核对密钥是否完整，是否已停用、已过期，或只允许其他计算机使用。" },
            { "account_not_allowed", "请在「账套与访问」中开放这个账套，并确认密钥可以使用它。" },
            { "unavailable", "请确认 U8 连接服务正在运行，API 服务的连接地址和连接密钥正确。" }
        };

        public static GuideFound Found(ApiReply reply, GuideType type)
        {
            JsonMap map = Good(reply);
            List<JsonMap> items = map.Objects("items");
            if (items == null)
            {
                throw Malformed();
            }
            // 较早的 U8 连接服务不认识排序，返回的是最早的一张。
            if (!map.Flag("order_applied"))
            {
                throw new ToolException("U8 连接服务的版本低于 API 服务，不能按日期查最近一张。请先更新 U8 连接服务。");
            }
            if (items.Count == 0)
            {
                throw new ToolException("没有读到" + type.Name + "：账套中没有，或操作员没有查看这些单据的数据权限。请选择其他单据类型。");
            }
            long? id = items[0].Integer("id");
            if (id == null)
            {
                throw Malformed();
            }
            return new GuideFound { Id = id.Value, PartnerName = items[0].Text("partner_name") };
        }

        public static GuideDocument Document(ApiReply reply, GuideType type, GuideFound found)
        {
            JsonMap map = Good(reply);
            JsonMap head = map.Map("head");
            List<JsonMap> lines = map.Objects("lines");
            if (head == null || lines == null || map.Integer("id") != found.Id)
            {
                throw Malformed();
            }
            string partner = ((head.Text(type.PartnerKey) ?? "") + " " + (found.PartnerName ?? "")).Trim();
            return new GuideDocument
            {
                Number = map.Text("code") ?? Nothing,
                Date = Day(head.Text(type.DateKey)),
                Partner = partner.Length == 0 ? Nothing : partner,
                Lines = lines.Count.ToString(CultureInfo.InvariantCulture) + (map.Flag("lines_truncated") ? " 行以上" : " 行")
            };
        }

        static string Day(string date)
        {
            return date == null ? Nothing : date.Length > DayLength ? date.Substring(0, DayLength) : date;
        }

        static JsonMap Good(ApiReply reply)
        {
            JsonMap map = JsonMap.Parse(reply.Body);
            if (reply.Status == 200 && map != null && map.Flag("ok"))
            {
                return map;
            }
            JsonMap error = map == null ? null : map.Map("error");
            string code = error == null ? null : error.Text("code");
            if (code == null)
            {
                throw Foreign(reply);
            }
            string hint;
            if (!Hints.TryGetValue(code, out hint))
            {
                hint = error.Text("hint");
            }
            throw new ToolException((error.Text("message") ?? "").TrimEnd('。') + "（" + code + "）。" + hint, code);
        }

        static ToolException Malformed()
        {
            return new ToolException("应答格式不符，请核对 API 服务地址。");
        }

        static ToolException Foreign(ApiReply reply)
        {
            return new ToolException("这个地址返回的不是 API 服务的应答（HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture) + "），请核对地址。");
        }
    }
}

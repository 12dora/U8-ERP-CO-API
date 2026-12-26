using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8CoManager
{
    /// <summary>推送状态的一句话。</summary>
    public sealed class EventState
    {
        public EventState(Level level, string name, string text)
        {
            Level = level;
            Name = name;
            Text = text;
        }

        public Level Level { get; private set; }
        public string Name { get; private set; }
        public string Text { get; private set; }
    }

    /// <summary>事件推送页的说明文字，纯函数。</summary>
    public static class EventTexts
    {
        public const string RestartEffect = "重新启动期间暂停推送，启动后继续发送。";
        const string ArchivePrefix = "archive:";
        static readonly Regex Status = new Regex("状态码 ([0-9]{3})", RegexOptions.CultureInvariant);
        static readonly Regex Network = new Regex("HTTP 推送失败：([A-Za-z_]+)", RegexOptions.CultureInvariant);
        static readonly Regex ErrorClass = new Regex("^[A-Za-z_][A-Za-z0-9_.]*: ", RegexOptions.CultureInvariant);

        // 与 API 的单据类型名称一致；没有收录的显示代码。
        static readonly Dictionary<string, string> Types = new Dictionary<string, string>
        {
            { "sale_quote", "销售报价单" }, { "sale_order", "销售订单" }, { "dispatch", "发货单" }, { "sale_return_apply", "退货申请单" }, { "sale_return", "退货单" },
            { "sale_out", "销售出库单" }, { "sale_invoice", "销售发票" }, { "purchase_requisition", "请购单" }, { "purchase_order", "采购订单" }, { "arrival", "到货单" },
            { "arrival_reject", "到货拒收单" }, { "purchase_return", "采购退货单" }, { "purchase_in", "采购入库单" }, { "purchase_invoice", "采购发票" },
            { "purchase_settle", "采购结算单" }, { "vendor_price_adjust", "供应商存货调价单" }, { "other_in", "其他入库单" }, { "other_out", "其他出库单" },
            { "transfer_request", "调拨申请单" }, { "transfer", "调拨单" }, { "stock_check", "盘点单" }, { "assembly", "组装单" }, { "disassembly", "拆卸单" },
            { "shape_change", "形态转换单" }, { "position_adjust", "货位调整单" }, { "scrap_record", "不合格品记录单" }, { "scrap_disposal", "不合格品处理单" },
            { "limit_issue", "限额领料单" }, { "stock_opening", "库存期初结存单" }, { "bom", "物料清单" }, { "production_order", "生产订单" }, { "material_app", "领料申请单" },
            { "material_out", "材料出库单" }, { "product_in", "产成品入库单" }, { "ar_bill", "应收单" }, { "ar_receipt", "收款单" }, { "ar_refund", "应收退款单" },
            { "ap_bill", "应付单" }, { "ap_payment", "付款单" }, { "ap_refund", "应付退款单" }, { "qm_incoming_inspect", "来料报检单" }, { "qm_incoming_check", "来料检验单" },
            { "qm_incoming_reject", "来料不良品处理单" }, { "qm_product_inspect", "产品报检单" }, { "qm_product_check", "产品检验单" },
            { "qm_product_reject", "产品不良品处理单" }, { "qm_other_inspect", "其他报检单" }, { "qm_other_check", "其他检验单" }, { "ar_note", "应收票据" },
            { "ap_note", "应付票据" }, { "ar_process", "应收处理" }, { "ap_process", "应付处理" }, { "gl_voucher", "总账凭证" }, { "current_stock", "现存量" }
        };

        static readonly Dictionary<string, string> Kinds = new Dictionary<string, string>
        {
            { "created", "新增" }, { "modified", "修改" }, { "verified", "审核" }, { "unverified", "弃审" }, { "closed", "关闭" }, { "opened", "打开" },
            { "workflow", "审批" }, { "deleted", "删除" }
        };

        // 错误类别来自服务的 HTTP 客户端：原因，请接收方检查什么。
        static readonly Dictionary<string, string[]> NetworkErrors = new Dictionary<string, string[]>
        {
            { "TimeoutError", new string[] { "接收方未在规定时间内应答", "接收方是否正在运行，以及两台计算机之间的网络和防火墙配置；接收方应先保存事件并立即应答，再进行业务处理" } },
            { "ConnectionRefusedError", new string[] { "接收方拒绝连接", "接收方是否正在运行，以及推送地址中的端口是否正确" } },
            { "gaierror", new string[] { "无法解析推送地址中的主机名", "推送地址中的主机名是否正确，以及本机是否能够解析该名称" } },
            { "SSLCertVerificationError", new string[] { "接收方的 HTTPS 证书未通过验证", "证书是否过期、主机名是否一致，以及本机是否信任该颁发机构" } },
            { "SSLError", new string[] { "无法与接收方建立 HTTPS 连接", "推送地址的协议（http 或 https）是否正确，以及接收方的证书和 TLS 配置" } },
            { "ConnectionResetError", new string[] { "接收方中断了连接", "接收方程序及其前置代理是否正常，并查看其日志" } },
            { "RemoteDisconnected", new string[] { "接收方未应答即断开连接", "接收方程序是否正常，并查看其日志" } }
        };

        static readonly string[] OtherNetwork = new string[] { "无法连接接收方", "推送地址是否正确、接收方是否正在运行，以及两台计算机之间的网络和防火墙配置" };
        static readonly string[] OtherError = new string[] { null, "本服务的日志，以及 config.json 中发布目标的配置" };

        public static string Type(string code)
        {
            string name;
            if (code == null)
            {
                return "";
            }
            if (code.StartsWith(ArchivePrefix, StringComparison.Ordinal))
            {
                return "基础档案 " + code.Substring(ArchivePrefix.Length);
            }
            return Types.TryGetValue(code, out name) ? name : code;
        }

        public static string Time(DateTime? utc)
        {
            return utc == null ? null : utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>读取 U8 失败的原文去掉开头的错误类名。</summary>
        public static string ReadError(string error)
        {
            string text = ErrorClass.Replace(error, "", 1);
            return ErrorTexts.Code(text) ?? text;
        }

        /// <summary>推送失败的原因。</summary>
        public static string Reason(string error)
        {
            return Explain(error)[0] ?? ReadError(error);
        }

        /// <summary>请接收方检查什么。</summary>
        public static string Advice(string error)
        {
            return Explain(error)[1] + "。";
        }

        /// <summary>push-test 的结果。送达时为 null，没有送达（退出码 1）时为原因；不能确定是否送达（退出码 7）或命令没有执行成时抛出 ToolException。</summary>
        public static string TestResult(int exitCode, string error)
        {
            const int Failed = 1;
            const int Unknown = 7;
            if (exitCode == 0)
            {
                return null;
            }
            if (exitCode == Failed)
            {
                return Undelivered(error);
            }
            throw new ToolException(exitCode == Unknown ? "接收方可能已收到：" + Reason(error) + "。请在接收方核对。" : error);
        }

        /// <summary>测试事件没有送达时的说明。</summary>
        public static string Undelivered(string error)
        {
            return "未送达：" + Reason(error) + "。请检查" + Advice(error);
        }

        static string[] Explain(string error)
        {
            Match status = Status.Match(error);
            if (status.Success)
            {
                return Answer(int.Parse(status.Groups[1].Value, CultureInfo.InvariantCulture));
            }
            Match network = Network.Match(error);
            string[] found;
            return !network.Success ? OtherError : NetworkErrors.TryGetValue(network.Groups[1].Value, out found) ? found : OtherNetwork;
        }

        static string[] Answer(int status)
        {
            string suffix = "（状态码 " + status + "）";
            if (status == 401 || status == 403)
            {
                return new string[] { "接收方拒绝了请求" + suffix, "接收方使用的签名密钥是否与本机一致，以及两台计算机的时间是否同步" };
            }
            if (status == 404 || status == 405)
            {
                return new string[] { "接收方不存在该地址" + suffix, "推送地址的路径是否正确，以及接收方是否接受 POST 请求" };
            }
            if (status >= 300 && status < 400)
            {
                return new string[] { "接收方要求重定向至其他地址" + suffix, "推送地址是否为最终地址（服务不跟随跳转）" };
            }
            if (status >= 500)
            {
                return new string[] { "接收方处理出错" + suffix, "接收方日志及其数据库等依赖项是否正常" };
            }
            return new string[] { "接收方未接受该事件" + suffix, "接收方日志中拒绝该事件的原因" };
        }

        /// <summary>推送状态。先看服务是否运行，再看发送，最后看读取。</summary>
        public static EventState State(RunState run, EventReport report)
        {
            string queue = Queue(report);
            string waiting = report.Waiting > 0 ? queue : "";
            if (run == RunState.Changing)
            {
                return new EventState(Level.Neutral, "正在切换", "服务正在启动或停止，请稍后刷新。");
            }
            if (run != RunState.Running)
            {
                return new EventState(Level.Bad, "已停止", "服务未运行，当前不读取 U8，也不推送事件。" + waiting);
            }
            if (report.Failure != null)
            {
                return new EventState(Level.Bad, "状态未知", report.Failure);
            }
            if (report.LiveFailure != null)
            {
                return new EventState(Level.Warn, "需要处理", report.LiveFailure.TrimEnd('。') + "。" + queue);
            }
            if (report.PushError != null)
            {
                return new EventState(Level.Bad, "推送失败", Reason(report.PushError) + "。" + waiting);
            }
            if (report.HasProblems)
            {
                return new EventState(Level.Warn, "需要处理", "服务报告了异常，详见下方「最近的错误」。" + waiting);
            }
            return waiting.Length > 0 ? new EventState(Level.Neutral, "等待发送", queue) : new EventState(Level.Good, "正常", queue);
        }

        static string Queue(EventReport report)
        {
            return (report.Waiting > 0 ? "有 " + report.Waiting + " 个事件等待发送" + Since(report.Head) : "暂无等待发送的事件")
                + (report.Stored == null ? "。" : "（状态库中的记录，截至 " + Time(report.Stored) + "）。");
        }

        static string Since(EventHead head)
        {
            return head == null || head.Since == null ? "" : "，最早一条发现于 " + Time(head.Since);
        }

        /// <summary>推送失败时的说明：哪张单据、从什么时候起、检查什么、后面的事件怎样。没有失败时为空。</summary>
        public static List<KeyValuePair<string, string>> Blocked(EventReport report)
        {
            List<KeyValuePair<string, string>> lines = new List<KeyValuePair<string, string>>();
            if (report.PushError == null)
            {
                return lines;
            }
            if (report.Head != null)
            {
                lines.Add(Line("未送达的事件", Document(report.Head)));
                lines.Add(Line("发现时间", Time(report.Head.Since) ?? "未知"));
            }
            lines.Add(Line("请检查", Advice(report.PushError)));
            string behind = report.Waiting > 1 ? "后续仍有 " + (report.Waiting - 1) + " 个事件，须待该事件送达后依次发送。" : "后续事件须待该事件送达后方可发送。";
            lines.Add(Line("后续事件", behind + "服务将持续重试，不跳过、不丢弃；接收方恢复后自动继续。"));
            return lines;
        }

        static KeyValuePair<string, string> Line(string name, string text)
        {
            return new KeyValuePair<string, string>(name, text);
        }

        static string Document(EventHead head)
        {
            string kind;
            string number = !string.IsNullOrEmpty(head.Code) ? " " + head.Code : string.IsNullOrEmpty(head.Id) ? "" : "（ID " + head.Id + "）";
            Kinds.TryGetValue(head.Kind ?? "", out kind);
            return "账套 " + head.Account + "，" + Type(head.Type) + number + "，" + (kind ?? head.Kind);
        }

        /// <summary>页面上显示的推送地址；路径和查询串里可能有令牌，只显示协议、主机和端口。</summary>
        public static string ShownUrl(string url)
        {
            Uri address;
            if (string.IsNullOrEmpty(url))
            {
                return "未设置";
            }
            return !Uri.TryCreate(url, UriKind.Absolute, out address) ? "地址格式不正确"
                : address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + (address.PathAndQuery == "/" ? "" : "/…");
        }
    }
}

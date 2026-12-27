using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    internal sealed class AuditDraft
    {
        public DateTime Start;
        public string Ip;
        public string Path;
        public string Acc;
        public string Year;
        public string Operator;
        public bool HasId;
        public int Id;
        // 多来源生单（请求体 sources）的全部来源 id，按请求顺序（GenSources.AuditIds）；其他请求为 null，审计行不写 source_ids。
        public object[] SourceIds;
        public string Action;
        public bool Audited;
        public bool Responded;
        public string TranBefore;
        public string TranAfter;
        public string TypeName;
        public string Route;
        public string Detail;
        // 写预演的模式 rollback / validate；不是预演为空，审计行不写 dry_run。与 detail 分开，不会被截断或覆盖。
        public string DryRun;
        // 请求体的 caller（调用方）、写入分类的 op（WriteClass）、写入策略的判定（allow 或拒绝的错误码；未配置策略为空）。
        public string Caller;
        // 请求体的 caller_trust（API 已验签的信任项 name，IdemReq.TrustField）：只读例外 callers 规则按它比较；不进审计行。
        public string Trust;
        public string Op;
        public string Policy;
        // 只读例外命中的种类：operator / caller（ReadOnlyGate）；没命中为空，审计行不写 read_only_match。
        public string ReadOnlyMatch;
        // 写入前的功能权限检查只记录时（writePermission 为 log）操作员缺的权限组；不缺为 null，审计行不写 perm_missing。
        public string[] PermMissing;
        // 签名检查的结论（AuthCheck）、与调用方的时间差（秒）、调用方自报的程序名（Auth.ClientName）。
        // 请求没带签名头时 Auth 为空，签名不对时 Skew 为 null；为空的审计行都不写。
        public string Auth;
        public long? Skew;
        public string Client;
        // 组合写入的步骤审计摘要（[{path, type, op, status, ms}]）；非组合请求为 null，审计行不写 steps。
        public List<object> ComposeSteps;
    }

    // 签名检查的结论随任务带到工作线程（WorkItem.Signed）：排队的请求由工作线程写审计行。
    internal sealed class AuditSigned
    {
        public string Auth;
        public long? Skew;
        public string Client;

        public static AuditSigned Of(AuditDraft draft)
        {
            AuditSigned signed = new AuditSigned();
            signed.Auth = draft.Auth;
            signed.Skew = draft.Skew;
            signed.Client = draft.Client;
            return signed;
        }

        public void Stamp(AuditDraft draft)
        {
            draft.Auth = Auth;
            draft.Skew = Skew;
            draft.Client = Client;
        }
    }

    internal static class AuditLog
    {
        const int MessageLimit = 300;
        static readonly object Gate = new object();

        public static void Write(
            BridgeConfig cfg,
            AuditDraft draft,
            string outcome,
            string message,
            string secret)
        {
            if (cfg == null || draft == null || draft.Audited)
            {
                return;
            }
            draft.Audited = true;
            int duration = (int)(DateTime.UtcNow - draft.Start).TotalMilliseconds;
            if (duration < 0)
            {
                duration = 0;
            }
            Append(cfg.AuditLog, Row(cfg, draft, outcome, message, secret, duration));
        }

        internal static Dictionary<string, object> Row(
            BridgeConfig cfg,
            AuditDraft draft,
            string outcome,
            string message,
            string secret,
            int duration)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ts"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            row["ip"] = Text(draft.Ip);
            row["path"] = Text(draft.Path);
            row["acc"] = Text(draft.Acc);
            row["year"] = Text(draft.Year);
            row["operator"] = Text(draft.Operator);
            row["id"] = draft.HasId ? (object)draft.Id : null;
            if (draft.SourceIds != null)
            {
                row["source_ids"] = draft.SourceIds;
            }
            row["action"] = Text(draft.Action);
            row["outcome"] = Text(outcome);
            string maintSecret = cfg.AccountOps != null ? cfg.AccountOps.SecretHex : null;
            row["message"] = Scrub(message, secret, cfg.SqlPassword, maintSecret);
            row["duration_ms"] = duration;
            row["trancount_before"] = Text(draft.TranBefore);
            row["trancount_after"] = Text(draft.TranAfter);
            row["type"] = Text(draft.TypeName);
            row["route"] = Text(draft.Route);
            row["detail"] = Scrub(draft.Detail, secret, cfg.SqlPassword, maintSecret);
            row["caller"] = Scrub(draft.Caller, secret, cfg.SqlPassword, maintSecret);
            row["op"] = Text(draft.Op);
            row["policy"] = Text(draft.Policy);
            if (!string.IsNullOrEmpty(draft.ReadOnlyMatch))
            {
                row["read_only_match"] = draft.ReadOnlyMatch;
            }
            if (draft.PermMissing != null)
            {
                row["perm_missing"] = draft.PermMissing;
            }
            if (!string.IsNullOrEmpty(draft.DryRun))
            {
                row["dry_run"] = draft.DryRun;
            }
            AddAuth(row, draft);
            if (draft.ComposeSteps != null)
            {
                row["steps"] = draft.ComposeSteps;
            }
            return row;
        }

        internal static void AddAuth(Dictionary<string, object> row, AuditDraft draft)
        {
            if (!string.IsNullOrEmpty(draft.Auth))
            {
                row["auth"] = draft.Auth;
            }
            if (draft.Skew != null)
            {
                row["skew"] = draft.Skew.Value;
            }
            if (!string.IsNullOrEmpty(draft.Client))
            {
                row["client"] = draft.Client;
            }
        }

        static string Text(string value)
        {
            return value ?? "";
        }

        public static void Fail(BridgeConfig cfg, AuditDraft draft, Exception ex, string secret)
        {
            BridgeException bridge = ex as BridgeException;
            if (bridge == null && ex != null)
            {
                bridge = ex.InnerException as BridgeException;
            }
            if (bridge != null)
            {
                Write(cfg, draft, bridge.Code, bridge.Message, secret);
                return;
            }
            string detail = ex == null ? "" : ex.Message;
            Write(cfg, draft, "internal", detail, secret);
        }

        internal static void Append(string dir, Dictionary<string, object> row)
        {
            if (dir == null || dir.Length == 0)
            {
                return;
            }
            try
            {
                string full = Paths.UnderRoot(dir);
                Directory.CreateDirectory(full);
                string name = "u8co-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";
                string path = Paths.UnderRoot(Path.Combine(full, name));
                string line = new JavaScriptSerializer().Serialize(row) + "\n";
                byte[] buf = Encoding.UTF8.GetBytes(line);
                lock (Gate)
                {
                    bool fresh = !File.Exists(path);
                    using (FileStream fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        if (fresh)
                        {
                            byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF };
                            fs.Write(bom, 0, bom.Length);
                        }
                        fs.Write(buf, 0, buf.Length);
                    }
                }
            }
            catch (Exception)
            {
                // 审计写失败不能把已经完成的 U8 操作变成服务崩溃。
            }
        }

        // 口令和签名不在字段里。这里再擦一遍，防止 OLE DB / SqlClient 把连接串或密钥写进异常文本。
        static string Scrub(string text, string secret, string sqlPassword, string maintSecret)
        {
            if (text == null)
            {
                return "";
            }
            text = Mask(text, secret);
            text = Mask(text, sqlPassword);
            text = Mask(text, maintSecret);
            text = Regex.Replace(text, "(?i)(Password|Pwd)\\s*=\\s*[^;\\r\\n]*", "$1=***");
            if (text.Length > MessageLimit)
            {
                return text.Substring(0, MessageLimit);
            }
            return text;
        }

        static string Mask(string text, string secret)
        {
            return string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "***");
        }
    }
}

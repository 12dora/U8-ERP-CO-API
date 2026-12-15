using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    internal interface ICardRow
    {
        bool HasField(string name);
        string Get(string name);
        void Set(string name, string value);
    }

    internal interface ICardDb
    {
        Dictionary<string, string> QueryOne(string sql, List<string> args, out string error);
        HashSet<string> ResolveColumns(string objectName);
    }

    internal sealed class CardDefaultItem
    {
        public string Section = "";
        public string Field = "";
        public string Expr = "";
    }

    internal sealed class CardReferMap
    {
        public string Section = "";
        public string Field = "";
        public string SourceCol = "";
        public string DestCol = "";
    }

    internal sealed class CardCellRule
    {
        public string TriggerSection = "";
        public string TriggerField = "";
        public int CheckIndex;
        public string TargetSection = "";
        public string TargetField = "";
        public string CheckType = "";
        public string Condition = "";
        public string Expr = "";
    }

    internal sealed class CardMeta
    {
        public List<CardDefaultItem> Defaults = new List<CardDefaultItem>();
        public Dictionary<string, string> ReferSqls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<CardReferMap>> ReferMaps = new Dictionary<string, List<CardReferMap>>(StringComparer.OrdinalIgnoreCase);
        public List<CardCellRule> Rules = new List<CardCellRule>();
        public List<string> LoadErrors = new List<string>();
        public List<string> Truncated = new List<string>();

        public static string Key(string section, string field)
        {
            return (section ?? "").Trim().ToUpperInvariant() + ":" + (field ?? "").Trim().ToLowerInvariant();
        }
    }

    internal sealed class CardContext
    {
        public string LoginDate = "";
        public string OperatorName = "";
        public string SalePriceTaxed = "";
    }

    internal sealed class CardDefaultPlan
    {
        // value / sql / skip
        public string Kind = "skip";
        public string Value = "";
        public string Sql = "";
        public string Reason = "";
    }

    internal sealed class CardDocState
    {
        public ICardRow Head;
        public HashSet<string> CallerHead = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<ICardRow> Lines = new List<ICardRow>();
        public List<HashSet<string>> CallerLines = new List<HashSet<string>>();
    }

    internal sealed class CardReport
    {
        public List<string> Filled = new List<string>();
        public List<string> Skipped = new List<string>();
        readonly HashSet<string> filledSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> skippedSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public void NoteFilled(string section, string field)
        {
            string tag = section + "." + field.ToLowerInvariant();
            if (filledSeen.Add(tag))
            {
                Filled.Add(tag);
            }
        }

        public void NoteSkipped(string kind, string field, string reason)
        {
            string tag = kind + ":" + (field ?? "").ToLowerInvariant() + ":" + (reason ?? "");
            if (skippedSeen.Add(tag))
            {
                Skipped.Add(tag);
            }
        }

        public string Summary(string card)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("card_defaults card=").Append(card ?? "");
            sb.Append(" filled=").Append(Filled.Count);
            if (Filled.Count > 0)
            {
                sb.Append(" [").Append(JoinCap(Filled, 16)).Append(']');
            }
            sb.Append(" skipped=").Append(Skipped.Count);
            if (Skipped.Count > 0)
            {
                sb.Append(" [").Append(JoinCap(Skipped, 8)).Append(']');
            }
            return sb.ToString();
        }

        static string JoinCap(List<string> items, int cap)
        {
            int n = items.Count < cap ? items.Count : cap;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }
                sb.Append(items[i]);
            }
            if (items.Count > cap)
            {
                sb.Append(",...");
            }
            return sb.ToString();
        }
    }

    // 请求内只读查询与表结构解析的记忆化包装（不跨请求缓存，同请求内相同对象/键只查一次）。
    internal sealed class CardMemoDb : ICardDb
    {
        sealed class RowCache
        {
            public Dictionary<string, string> Row;
            public string Error = "";
        }

        readonly ICardDb inner;
        // 键含参数值与 SQL 字面量（查询会回显参数），必须区分大小写，否则大小写不同的行会共用首行结果。
        readonly Dictionary<string, RowCache> rowCache =
            new Dictionary<string, RowCache>(StringComparer.Ordinal);
        readonly Dictionary<string, HashSet<string>> colCache =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        internal CardMemoDb(ICardDb inner)
        {
            this.inner = inner;
        }

        public Dictionary<string, string> QueryOne(string sql, List<string> args, out string error)
        {
            error = "";
            if (inner == null)
            {
                return null;
            }
            string key = BuildKey(sql, args);
            RowCache hit;
            if (rowCache.TryGetValue(key, out hit))
            {
                error = hit.Error;
                return hit.Row;
            }
            string err;
            Dictionary<string, string> row = inner.QueryOne(sql, args, out err);
            RowCache entry = new RowCache();
            entry.Row = row;
            entry.Error = err ?? "";
            rowCache[key] = entry;
            error = entry.Error;
            return row;
        }

        public HashSet<string> ResolveColumns(string objectName)
        {
            if (inner == null || string.IsNullOrEmpty(objectName))
            {
                return null;
            }
            string key = objectName.Trim();
            HashSet<string> hit;
            if (colCache.TryGetValue(key, out hit))
            {
                return hit;
            }
            HashSet<string> cols = inner.ResolveColumns(key);
            colCache[key] = cols;
            return cols;
        }

        static string BuildKey(string sql, List<string> args)
        {
            string s = sql ?? "";
            StringBuilder sb = new StringBuilder(s.Length + 32);
            sb.Append(s.Length).Append(':').Append(s);
            int n = args == null ? 0 : args.Count;
            for (int i = 0; i < n; i++)
            {
                string a = args[i];
                sb.Append(';');
                if (a == null)
                {
                    sb.Append("-1");
                }
                else
                {
                    sb.Append(a.Length).Append(':').Append(a);
                }
            }
            return sb.ToString();
        }
    }

    // 元数据语句前后的 @@TRANCOUNT 核对（对齐 StockCall.AfterCheck 语义：事务仍在但计数变化报 409，事务丢失或不可读报 504）。
    internal static class CardTranGuard
    {
        internal static BridgeException DriftError(string before, string after)
        {
            string b = before == null ? "" : before.Trim();
            string a = after == null ? "" : after.Trim();
            if (a.Length > 0 && a == b)
            {
                return null;
            }
            if (a.Length == 0 || (b != "0" && a == "0"))
            {
                return new BridgeException(504, "outcome_unknown",
                    "元数据查询后数据库事务状态异常，请求已中止，请核对事务状态");
            }
            return new BridgeException(409, "state_mismatch",
                "元数据查询改变了数据库事务状态，请求已中止");
        }

        internal static string SafeRead(Func<string> readTran)
        {
            if (readTran == null)
            {
                return "";
            }
            try
            {
                string v = readTran();
                return v == null ? "" : v.Trim();
            }
            catch (Exception)
            {
                return "";
            }
        }

        // 执行只读元数据语句并核对 @@TRANCOUNT；事务未变时的 SQL 错误按跳过返回，事务变化或丢失一律抛出 409/504。
        internal static T Run<T>(Func<string> readTran, Func<T> work,
            Action<string, string, Exception> onDrift, out string error)
        {
            error = "";
            string before = readTran == null ? "0" : (readTran() ?? "").Trim();
            try
            {
                T res = work();
                CheckAfter(before, SafeRead(readTran), null, onDrift);
                return res;
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CheckAfter(before, SafeRead(readTran), ex, onDrift);
                error = "查询执行失败";
                return default(T);
            }
        }

        static void CheckAfter(string before, string after, Exception cause,
            Action<string, string, Exception> onDrift)
        {
            BridgeException drift = DriftError(before, after);
            if (drift == null)
            {
                return;
            }
            if (onDrift != null)
            {
                onDrift(before, after, cause);
            }
            throw drift;
        }
    }
}

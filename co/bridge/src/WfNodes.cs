using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 待办所在节点的显示名和「移动审批」标记（workflow/state 的 pending、workflow/tasks 的 tasks）。
    // 实例 → WF_ActiveFlow（PDID、Version）→ 流程定义 XML。实测 WF_ActiveFlow.Version 对应发布表的
    // DesignVersion（不是发布表的 Version）：先找当前发布表同 PDID + DesignVersion，再找历史发布表，
    // 都没有（或 XML 为空）时用该 PDID 当前发布的定义。只读 SQL，用调用方的连接。
    internal static class WfNodes
    {
        // 实例上没有版本（WF_ActiveFlow.Version 为空）：跳过同版本查找，只用当前发布的定义。
        internal const int NoVersion = -1;
        const int CacheMax = 256;
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
        static readonly object Gate = new object();
        // 键：账套/年度|PDID|DesignVersion。每条 10 分钟过期：同一 DesignVersion 重新发布（改节点名、
        // 移动审批）时不重启也能跟上。
        static readonly Dictionary<string, CacheEntry> Cache =
            new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        sealed class CacheEntry
        {
            public Dictionary<string, WfNode> Map;
            public DateTime Expires;
        }

        public static string AccKey(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Acc == null) return "";
            string acc = ctx.Item.Acc.Trim();
            if (acc.Length == 0) return "";
            return acc + "/" + (ctx.Item.Year ?? "").Trim();
        }

        // 给一条待办写 node_name、mobile。找不到节点时 node_name 为 null，mobile 为 false。
        public static void Fill(Dictionary<string, object> item, WfNode node)
        {
            item["node_name"] = node == null ? null : node.Name;
            item["mobile"] = node != null && node.Mobile;
        }

        // 节点名只是附加信息：查不到或出错都按没找到处理，不影响审批状态和审批动作的回读。
        public static Dictionary<string, WfNode> Definition(object conn, string acc, string pdid, int version)
        {
            try
            {
                return Resolve(conn, acc ?? "", pdid, version);
            }
            catch (Exception)
            {
                return new Dictionary<string, WfNode>();
            }
        }

        static Dictionary<string, WfNode> Resolve(object conn, string acc, string pdid, int version)
        {
            Dictionary<string, WfNode> map = version == NoVersion ? null : Cached(acc, pdid, version);
            if (map != null) return map;
            Dictionary<string, object> where = Rows.One(conn, LocateSql(), new object[] { pdid, version, pdid, version, pdid });
            if (where == null) return new Dictionary<string, WfNode>();
            int src = WfText.Num(where, "src");
            // 当前发布的 DesignVersion 可能为空：这时不按版本缓存。
            string design = WfText.Cell(where, "design_version").Trim();
            bool known = design.Length > 0;
            int found = WfText.Num(design);
            map = known ? Cached(acc, pdid, found) : null;
            if (map != null) return map;
            string xml = src == 2
                ? Rows.Scalar(conn, CurrentXmlSql(), new object[] { pdid })
                : Rows.Scalar(conn, XmlSql(src == 1), new object[] { pdid, found });
            map = WfNodeXml.Parse(xml);
            // 定位和取 XML 之间定义被重新发布时 xml 为空：这次按没找到，不缓存。
            if (xml != null && known) Remember(acc, pdid, found, map);
            return map;
        }

        // src：0 当前发布同版本，1 历史发布同版本，2 当前发布（版本不同或实例没有版本，退而求其次）。
        internal static string LocateSql()
        {
            return "SELECT TOP 1 d.src AS src, d.design_version AS design_version FROM ("
                + "SELECT 0 AS src, DesignVersion AS design_version FROM Table_WorkFlowRelease "
                + "WHERE PDID=? AND DesignVersion=? AND [XML] IS NOT NULL "
                + "UNION ALL SELECT 1, DesignVersion FROM Table_WorkFlowReleaseHistory "
                + "WHERE PDID=? AND DesignVersion=? AND [XML] IS NOT NULL "
                + "UNION ALL SELECT 2, DesignVersion FROM Table_WorkFlowRelease "
                + "WHERE PDID=? AND [XML] IS NOT NULL) d ORDER BY d.src";
        }

        internal static string XmlSql(bool history)
        {
            if (history)
            {
                return "SELECT TOP 1 [XML] AS def_xml FROM Table_WorkFlowReleaseHistory "
                    + "WHERE PDID=? AND DesignVersion=? AND [XML] IS NOT NULL ORDER BY UniqueKey DESC";
            }
            return "SELECT TOP 1 [XML] AS def_xml FROM Table_WorkFlowRelease "
                + "WHERE PDID=? AND DesignVersion=? AND [XML] IS NOT NULL";
        }

        // 当前发布的定义只按 PDID 取（DesignVersion 可能为空），取最新发布的一条。
        internal static string CurrentXmlSql()
        {
            return "SELECT TOP 1 [XML] AS def_xml FROM Table_WorkFlowRelease "
                + "WHERE PDID=? AND [XML] IS NOT NULL ORDER BY ReleaseTime DESC";
        }

        static string CacheKey(string acc, string pdid, int version)
        {
            return acc + "|" + pdid.Trim().ToLowerInvariant() + "|" + version.ToString(CultureInfo.InvariantCulture);
        }

        static Dictionary<string, WfNode> Cached(string acc, string pdid, int version)
        {
            if (acc.Length == 0) return null;
            string key = CacheKey(acc, pdid, version);
            lock (Gate)
            {
                CacheEntry entry;
                if (!Cache.TryGetValue(key, out entry)) return null;
                if (entry.Expires > DateTime.UtcNow) return entry.Map;
                Cache.Remove(key);
                return null;
            }
        }

        static void Remember(string acc, string pdid, int version, Dictionary<string, WfNode> map)
        {
            if (acc.Length == 0) return;
            CacheEntry entry = new CacheEntry();
            entry.Map = map;
            entry.Expires = DateTime.UtcNow + CacheTtl;
            lock (Gate)
            {
                if (Cache.Count >= CacheMax) Evict(DateTime.UtcNow);
                Cache[CacheKey(acc, pdid, version)] = entry;
            }
        }

        // 调用方持有 Gate。先丢过期的，还满就全清。
        static void Evict(DateTime now)
        {
            List<string> expired = new List<string>();
            foreach (KeyValuePair<string, CacheEntry> pair in Cache)
            {
                if (pair.Value.Expires <= now) expired.Add(pair.Key);
            }
            foreach (string key in expired) Cache.Remove(key);
            if (Cache.Count >= CacheMax) Cache.Clear();
        }
    }

    // 一次请求内的节点查找：同一 PDID + 版本只解析一次。行要带 pdid、wf_version、activity_id 三列。
    // 实例没有版本时仍按 PDID 找当前发布的定义；没有 PDID 才算找不到。
    internal sealed class WfNodeLookup
    {
        readonly Func<string, int, Dictionary<string, WfNode>> _definition;
        readonly Dictionary<string, Dictionary<string, WfNode>> _seen =
            new Dictionary<string, Dictionary<string, WfNode>>(StringComparer.OrdinalIgnoreCase);

        public WfNodeLookup(object conn, string acc)
        {
            string key = acc ?? "";
            _definition = delegate(string pdid, int version) { return WfNodes.Definition(conn, key, pdid, version); };
        }

        // 自测用：换掉取定义的方法，不连库。
        internal WfNodeLookup(Func<string, int, Dictionary<string, WfNode>> definition)
        {
            _definition = definition;
        }

        public void Apply(Dictionary<string, object> item, Dictionary<string, object> row)
        {
            string pdid = WfText.Cell(row, "pdid").Trim();
            string version = WfText.Cell(row, "wf_version").Trim();
            WfNodes.Fill(item, Find(pdid, version, WfText.Cell(row, "activity_id")));
        }

        WfNode Find(string pdid, string version, string activity)
        {
            if (pdid.Length == 0) return null;
            string key = pdid + "|" + version;
            Dictionary<string, WfNode> map;
            if (!_seen.TryGetValue(key, out map))
            {
                map = _definition(pdid, version.Length == 0 ? WfNodes.NoVersion : WfText.Num(version));
                _seen[key] = map;
            }
            WfNode node;
            return map.TryGetValue(WfNodeXml.Key(activity), out node) ? node : null;
        }
    }
}

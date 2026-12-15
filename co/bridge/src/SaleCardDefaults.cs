using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售单据新增的 U8 元数据缺省与单元格联动属主：每次请求现读账套里的 sa_voucherfieldconfig、
    // SA_ReferFillConfig 与 SA_VoucherCellCheck（每表每请求只读一次，不跨请求缓存），
    // 先按新增缺省填未传入的字段，再按调用方传入的字段顺序（表头 → 表体）执行可确定解释的参照回填与计算联动。
    // 注：SA_GridCellCheck 的 ckey 是网格名（实测账套仅含 pushpurchase）而非卡片号，销售订单卡片无对应行，故不查询。
    // 调用方显式传入的值始终优先；无法确定解释的缺省形式、规则或未通过严格语法/对象列校验的 SQL 一律跳过并记入审计。
    internal static class SaleCardDefaults
    {
        const string FieldCfgSql = "select cardsection, fieldname, addnewdefaultvalue, fillselectsql "
            + "from sa_voucherfieldconfig where cardnumber=? and ("
            + "(addnewdefaultvalue is not null and ltrim(rtrim(addnewdefaultvalue))<>N'') or "
            + "(fillselectsql is not null and ltrim(rtrim(fillselectsql))<>N'')) order by cardsection, autoid";

        const string ReferMapSql = "select cardsection, fieldname, sourcefieldname, destfieldname "
            + "from SA_ReferFillConfig where cardnumber=? and isnull(bcellcheckfill, 0)=1 "
            + "order by cardsection, fieldname, autoid";

        const string CellCheckSql = "select fldcardsection, fieldname, isnull(checkindex, 0) as checkindex, "
            + "cardsection, desfldname, checktype, checkcondition, cellcheck "
            + "from SA_VoucherCellCheck where cardnum=? and isnull([checkpoint], N'after')=N'after' "
            + "order by fldcardsection, fieldname, checkindex, autoid";

        const string ColsSql = "select c.name from sys.objects o join sys.columns c on c.object_id=o.object_id "
            + "where o.schema_id=schema_id(N'dbo') and o.type in ('U','V') and o.name=?";

        // 元数据与对象列语句的命令超时（秒）与元数据表读取行数上限；超过上限的表照常使用前 MetaRowCap 行并记审计。
        const int MetaTimeoutSeconds = 5;
        const int MetaRowCap = 2000;
        const int ColumnRowCap = 1000;

        // 单一入口：销售订单新增在 SoDom.Apply 之后、SaleCalc 之前调用一次。
        public static void Apply(WorkContext ctx, string card, object[] doms,
            Dictionary<string, object> callerHead, object[] callerLines)
        {
            if (ctx == null || doms == null || doms.Length < 2 || string.IsNullOrEmpty(card))
            {
                return;
            }
            CardMeta meta = LoadMeta(ctx.Conn, ctx.Item, card);
            CardContext runCtx = BuildContext(ctx);
            List<object> headRows = DomRows.RowsOf(doms[0]);
            List<object> bodyRows = DomRows.RowsOf(doms[1]);
            try
            {
                if (headRows.Count == 0)
                {
                    return;
                }
                CardDocState doc = BuildDocState(doms, headRows[0], bodyRows, callerHead, callerLines);
                ICardDb db = new AdoCardDb(ctx.Conn, ctx.Item);
                CardReport report = SaleCardDefaultsRules.ApplyPure(meta, runCtx, db, doc);
                CoRows.Note(ctx.Item, report.Summary(card));
            }
            finally
            {
                ReleaseRows(headRows);
                ReleaseRows(bodyRows);
            }
        }

        // 可测的元数据加载核心（每表一次，事务仍完好时的缺表/缺列/权限异常跳过并记审计，事务变化或丢失一律中止）。
        internal static CardMeta LoadMetaWith(Func<string, List<Dictionary<string, object>>> queryTable,
            Func<string> readTran, Action<string, string, Exception> onDrift, Action<string> note)
        {
            CardMeta meta = new CardMeta();
            ParseFieldConfig(SafeLoadTable("sa_voucherfieldconfig", queryTable, readTran, onDrift, note, meta), meta);
            ParseReferMaps(SafeLoadTable("SA_ReferFillConfig", queryTable, readTran, onDrift, note, meta), meta);
            ParseRules(SafeLoadTable("SA_VoucherCellCheck", queryTable, readTran, onDrift, note, meta), meta);
            return meta;
        }

        static CardMeta LoadMeta(object conn, WorkItem item, string card)
        {
            Func<string, List<Dictionary<string, object>>> queryTable = delegate(string table)
            {
                return ReadRows(conn, SqlForMetaTable(table), new object[] { card }, MetaRowCap + 1);
            };
            Func<string> readTran = delegate() { return CoTrans.Count(conn); };
            Action<string, string, Exception> onDrift = delegate(string before, string after, Exception ex)
            {
                HandleTranDrift(conn, item, before, after, ex);
            };
            Action<string> note = delegate(string text) { CoRows.Note(item, text); };
            return LoadMetaWith(queryTable, readTran, onDrift, note);
        }

        // 带短超时的只读查询，最多取 maxRows 行（超出的行不入内存结构）。
        static List<Dictionary<string, object>> ReadRows(object conn, string sql, object[] args, int maxRows)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            Rows.Each(conn, sql, args, MetaTimeoutSeconds, delegate(Dictionary<string, object> row)
            {
                if (rows.Count < maxRows)
                {
                    rows.Add(row);
                }
            });
            return rows;
        }

        static string SqlForMetaTable(string table)
        {
            if (table == "sa_voucherfieldconfig") { return FieldCfgSql; }
            if (table == "SA_ReferFillConfig") { return ReferMapSql; }
            return CellCheckSql;
        }

        static List<Dictionary<string, object>> SafeLoadTable(string table,
            Func<string, List<Dictionary<string, object>>> queryTable, Func<string> readTran,
            Action<string, string, Exception> onDrift, Action<string> note, CardMeta meta)
        {
            string err;
            List<Dictionary<string, object>> rows = CardTranGuard.Run<List<Dictionary<string, object>>>(
                readTran,
                delegate() { return queryTable(table); },
                onDrift,
                out err);
            if (!string.IsNullOrEmpty(err) || rows == null)
            {
                meta.LoadErrors.Add(table);
                if (note != null)
                {
                    note("card_defaults meta=" + table + " unavailable");
                }
                return new List<Dictionary<string, object>>();
            }
            if (rows.Count > MetaRowCap)
            {
                rows.RemoveRange(MetaRowCap, rows.Count - MetaRowCap);
                meta.Truncated.Add(table);
                if (note != null)
                {
                    note("card_defaults meta=" + table + " truncated cap=" + MetaRowCap.ToString(CultureInfo.InvariantCulture));
                }
            }
            return rows;
        }

        static void HandleTranDrift(object conn, WorkItem item, string before, string after, Exception cause)
        {
            string b = before ?? "";
            string a = string.IsNullOrEmpty(after) ? "?" : after;
            string tail = (cause != null && !string.IsNullOrEmpty(cause.Message)) ? " (" + cause.Message + ")" : "";
            CoRows.Note(item, "card_defaults trancount drift " + b + "->" + a + tail);
            FixConnAfterDrift(conn, b, after);
        }

        internal static void FixConnAfterDrift(object conn, string before, string after)
        {
            if (conn == null)
            {
                return;
            }
            bool lost = string.IsNullOrEmpty(after) || after == "0";
            if (before != "0" && lost)
            {
                // 元数据只读语句期间事务被结束：提交还是回滚未知，台账记 claimed（outcome_unknown），不当作已执行。
                IdemMark.LostTran(conn);
                return;
            }
            if (before == "0" && !lost)
            {
                QuietRollback(conn);
            }
        }

        static void QuietRollback(object conn)
        {
            try
            {
                CoTrans.Rollback(conn);
            }
            catch (Exception)
            {
            }
        }

        static CardDocState BuildDocState(object[] doms, object headRow, List<object> bodyRows,
            Dictionary<string, object> callerHead, object[] callerLines)
        {
            List<string> headSchema = DomRows.Schema(doms[0]);
            List<string> bodySchema = DomRows.Schema(doms[1]);
            HashSet<string> headSet = ToSet(headSchema);
            HashSet<string> bodySet = ToSet(bodySchema);
            CardDocState doc = new CardDocState();
            doc.Head = new DomCardRow(doms[0], headRow, headSchema, headSet);
            doc.CallerHead = CallerKeysOf(callerHead);
            for (int i = 0; i < bodyRows.Count; i++)
            {
                doc.Lines.Add(new DomCardRow(doms[1], bodyRows[i], bodySchema, bodySet));
                Dictionary<string, object> rawLine = callerLines != null && i < callerLines.Length
                    ? callerLines[i] as Dictionary<string, object>
                    : null;
                doc.CallerLines.Add(CallerKeysOf(rawLine));
            }
            return doc;
        }

        static CardContext BuildContext(WorkContext ctx)
        {
            CardContext c = new CardContext();
            string date = ctx.Item != null && ctx.Item.Date != null ? ctx.Item.Date.Trim() : "";
            c.LoginDate = date.Length > 0 ? date : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            c.OperatorName = ctx.OperatorName == null ? "" : ctx.OperatorName.Trim();
            c.SalePriceTaxed = ctx.SalePriceTaxed ?? "";
            return c;
        }

        static void ParseFieldConfig(List<Dictionary<string, object>> rows, CardMeta meta)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                string sec = Col(rows[i], "cardsection").ToUpperInvariant();
                string field = Col(rows[i], "fieldname");
                if (sec.Length == 0 || field.Length == 0)
                {
                    continue;
                }
                string def = Col(rows[i], "addnewdefaultvalue");
                if (def.Length > 0)
                {
                    CardDefaultItem item = new CardDefaultItem();
                    item.Section = sec;
                    item.Field = field;
                    item.Expr = def;
                    meta.Defaults.Add(item);
                }
                string sql = Col(rows[i], "fillselectsql");
                if (sql.Length > 0)
                {
                    meta.ReferSqls[CardMeta.Key(sec, field)] = sql;
                }
            }
        }

        static void ParseReferMaps(List<Dictionary<string, object>> rows, CardMeta meta)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                string sec = Col(rows[i], "cardsection").ToUpperInvariant();
                string field = Col(rows[i], "fieldname");
                string src = Col(rows[i], "sourcefieldname");
                string dst = Col(rows[i], "destfieldname");
                if (sec.Length == 0 || field.Length == 0 || src.Length == 0 || dst.Length == 0 || src == "''")
                {
                    continue;
                }
                AddReferMap(meta, sec, field, src, dst);
            }
        }

        static void AddReferMap(CardMeta meta, string sec, string field, string src, string dst)
        {
            string key = CardMeta.Key(sec, field);
            List<CardReferMap> list;
            if (!meta.ReferMaps.TryGetValue(key, out list))
            {
                list = new List<CardReferMap>();
                meta.ReferMaps[key] = list;
            }
            CardReferMap m = new CardReferMap();
            m.Section = sec;
            m.Field = field;
            m.SourceCol = src;
            m.DestCol = dst;
            list.Add(m);
        }

        static void ParseRules(List<Dictionary<string, object>> rows, CardMeta meta)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                CardCellRule r = new CardCellRule();
                r.TriggerSection = Col(rows[i], "fldcardsection").ToUpperInvariant();
                r.TriggerField = Col(rows[i], "fieldname");
                r.CheckIndex = IntCol(rows[i], "checkindex");
                r.TargetSection = Col(rows[i], "cardsection").ToUpperInvariant();
                r.TargetField = Col(rows[i], "desfldname");
                r.CheckType = Col(rows[i], "checktype");
                r.Condition = Col(rows[i], "checkcondition");
                r.Expr = Col(rows[i], "cellcheck");
                if (r.TriggerSection.Length > 0 && r.TriggerField.Length > 0)
                {
                    meta.Rules.Add(r);
                }
            }
        }

        internal static HashSet<string> CallerKeysOf(Dictionary<string, object> raw)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (raw == null)
            {
                return set;
            }
            foreach (KeyValuePair<string, object> pair in raw)
            {
                if (HasCallerValue(pair.Value))
                {
                    set.Add(pair.Key);
                }
            }
            return set;
        }

        static bool HasCallerValue(object value)
        {
            if (value == null || value is DBNull)
            {
                return false;
            }
            string text = value as string;
            return text == null || text.Trim().Length > 0;
        }

        static HashSet<string> ToSet(List<string> schema)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                set.Add(schema[i]);
            }
            return set;
        }

        static string Col(Dictionary<string, object> row, string name)
        {
            return CoRows.Col(row, name).Trim();
        }

        static int IntCol(Dictionary<string, object> row, string name)
        {
            int n;
            return int.TryParse(Col(row, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        static void ReleaseRows(List<object> rows)
        {
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                ComUtil.ReleaseOne(rows[i]);
            }
        }

        sealed class DomCardRow : ICardRow
        {
            readonly object dom;
            readonly object row;
            readonly List<string> schema;
            readonly HashSet<string> schemaSet;

            internal DomCardRow(object dom, object row, List<string> schema, HashSet<string> schemaSet)
            {
                this.dom = dom;
                this.row = row;
                this.schema = schema;
                this.schemaSet = schemaSet;
            }

            public bool HasField(string name) { return name != null && schemaSet.Contains(name); }
            public string Get(string name) { return DomRows.Get(row, name); }
            public void Set(string name, string value) { DomRows.Set(dom, row, name, value, schema); }
        }

        sealed class AdoCardDb : ICardDb
        {
            readonly object conn;
            readonly WorkItem item;

            internal AdoCardDb(object conn, WorkItem item)
            {
                this.conn = conn;
                this.item = item;
            }

            public Dictionary<string, string> QueryOne(string sql, List<string> args, out string error)
            {
                return CardTranGuard.Run<Dictionary<string, string>>(
                    ReadTran,
                    delegate() { return QueryOneRaw(sql, args); },
                    OnDrift,
                    out error);
            }

            public HashSet<string> ResolveColumns(string objectName)
            {
                string err;
                HashSet<string> cols = CardTranGuard.Run<HashSet<string>>(
                    ReadTran,
                    delegate() { return ResolveColumnsRaw(objectName); },
                    OnDrift,
                    out err);
                return string.IsNullOrEmpty(err) ? cols : null;
            }

            string ReadTran() { return CoTrans.Count(conn); }

            void OnDrift(string before, string after, Exception ex)
            {
                HandleTranDrift(conn, item, before, after, ex);
            }

            Dictionary<string, string> QueryOneRaw(string sql, List<string> args)
            {
                object[] boxed = new object[args == null ? 0 : args.Count];
                for (int i = 0; i < boxed.Length; i++)
                {
                    boxed[i] = args[i];
                }
                List<Dictionary<string, object>> found = ReadRows(conn, sql, boxed, 1);
                if (found.Count == 0)
                {
                    return null;
                }
                Dictionary<string, object> raw = found[0];
                Dictionary<string, string> copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, object> pair in raw)
                {
                    copy[pair.Key] = Values.Text(pair.Value);
                }
                return copy;
            }

            HashSet<string> ResolveColumnsRaw(string objectName)
            {
                List<Dictionary<string, object>> rows = ReadRows(conn, ColsSql, new object[] { objectName }, ColumnRowCap);
                if (rows.Count == 0)
                {
                    return null;
                }
                HashSet<string> cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < rows.Count; i++)
                {
                    string name = Col(rows[i], "name");
                    if (name.Length > 0)
                    {
                        cols.Add(name);
                    }
                }
                return cols;
            }
        }
    }
}

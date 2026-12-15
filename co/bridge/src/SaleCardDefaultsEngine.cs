using System;
using System.Collections.Generic;

namespace U8Co
{
    // U8 单据卡片元数据缺省与单元格联动遍历状态机（与 SaleCardDefaultsRules.cs 同属一个 partial 类）。
    internal static partial class SaleCardDefaultsRules
    {
        sealed class TargetScope
        {
            public string Section = "";
            public ICardRow Row;
            public HashSet<string> Caller;
            public ICardRow Line;
            public HashSet<string> Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        sealed class Engine
        {
            readonly CardMeta meta;
            readonly CardContext ctx;
            readonly ICardDb db;
            readonly CardDocState doc;
            readonly CardReport report;
            readonly List<string> headTriggers;

            internal Engine(CardMeta meta, CardContext ctx, ICardDb db, CardDocState doc, CardReport report)
            {
                this.meta = meta;
                this.ctx = ctx;
                this.db = db;
                this.doc = doc;
                this.report = report;
                this.headTriggers = OrderHeadTriggers(doc.CallerHead);
            }

            internal void RecordMetaErrors()
            {
                for (int i = 0; i < meta.LoadErrors.Count; i++)
                {
                    report.NoteSkipped("meta", meta.LoadErrors[i], "不可用");
                }
                for (int i = 0; i < meta.Truncated.Count; i++)
                {
                    report.NoteSkipped("meta", meta.Truncated[i], "超出读取上限");
                }
            }

            internal void RunHead()
            {
                TargetScope scope = MakeScope("T", doc.Head, doc.CallerHead, null);
                ApplyDefaults(scope);
                for (int i = 0; i < headTriggers.Count; i++)
                {
                    string trig = headTriggers[i];
                    RunReferFill(scope, trig, true);
                    RunRulesFor("T", trig, scope);
                }
                ClampDatePair(doc.Head, doc.CallerHead, "dpremodatebt", "dpredatebt");
            }

            internal void RunLines()
            {
                for (int i = 0; i < doc.Lines.Count; i++)
                {
                    ICardRow line = doc.Lines[i];
                    HashSet<string> caller = i < doc.CallerLines.Count
                        ? doc.CallerLines[i]
                        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    RunOneLine(line, caller);
                }
            }

            void RunOneLine(ICardRow line, HashSet<string> caller)
            {
                TargetScope scope = MakeScope("B", line, caller, line);
                ApplyDefaults(scope);
                for (int i = 0; i < headTriggers.Count; i++)
                {
                    RunRulesFor("T", headTriggers[i], scope);
                }
                List<string> lineTriggers = OrderLineTriggers(caller);
                for (int i = 0; i < lineTriggers.Count; i++)
                {
                    string trig = lineTriggers[i];
                    RunReferFill(scope, trig, true);
                    RunRulesFor("B", trig, scope);
                }
                ClampDatePair(line, caller, "dpremodate", "dpredate");
            }

            static TargetScope MakeScope(string section, ICardRow row, HashSet<string> caller, ICardRow line)
            {
                TargetScope scope = new TargetScope();
                scope.Section = section;
                scope.Row = row;
                scope.Caller = caller;
                scope.Line = line;
                return scope;
            }

            void ApplyDefaults(TargetScope scope)
            {
                Func<string, string, string> lookup = LookupOf(scope.Line);
                for (int i = 0; i < meta.Defaults.Count; i++)
                {
                    CardDefaultItem item = meta.Defaults[i];
                    if (!EqualsCi(item.Section, scope.Section))
                    {
                        continue;
                    }
                    bool overwrite = scope.Section == "B"
                        && (EqualsCi(item.Field, "dpredate") || EqualsCi(item.Field, "dpremodate"));
                    if (!CanWrite(scope.Section, item.Field, scope.Caller, scope.Row, overwrite, ""))
                    {
                        continue;
                    }
                    ApplyOneDefault(item, scope.Row, lookup);
                }
            }

            void ApplyOneDefault(CardDefaultItem item, ICardRow row, Func<string, string, string> lookup)
            {
                CardDefaultPlan plan = ParseDefault(item.Expr, ctx, lookup);
                if (plan.Kind == "skip")
                {
                    report.NoteSkipped("default", item.Field, plan.Reason);
                    return;
                }
                string val = plan.Kind == "sql" ? RunScalarSql(plan.Sql, item.Field) : plan.Value;
                if (val.Length > 0)
                {
                    row.Set(item.Field, val);
                    report.NoteFilled(item.Section, item.Field);
                }
            }

            string RunScalarSql(string sql, string field)
            {
                if (db == null)
                {
                    return "";
                }
                CardSqlPlan plan = SaleCardDefaultsExpr.ParseSelectSql(sql, false, null);
                if (!plan.Safe)
                {
                    report.NoteSkipped("default_sql", field, plan.Reason);
                    return "";
                }
                string schemaErr;
                if (!SaleCardDefaultsExpr.VerifySqlSchema(plan, db, out schemaErr))
                {
                    report.NoteSkipped("default_sql", field, schemaErr);
                    return "";
                }
                string err;
                Dictionary<string, string> row = db.QueryOne(plan.Sql, new List<string>(), out err);
                if (err != null && err.Length > 0)
                {
                    report.NoteSkipped("default_sql", field, err);
                    return "";
                }
                return PickColumn(row, field);
            }

            void RunReferFill(TargetScope scope, string field, bool overwrite)
            {
                string key = CardMeta.Key(scope.Section, field);
                string rawSql;
                List<CardReferMap> maps;
                if (!TryGetReferDef(key, out rawSql, out maps))
                {
                    return;
                }
                if (!overwrite && !scope.Visited.Add(key))
                {
                    return;
                }
                scope.Visited.Add(key);
                Dictionary<string, string> found = QueryReferRow(rawSql, field, scope.Line);
                if (found != null)
                {
                    ApplyReferMaps(scope, field, maps, found, overwrite);
                }
            }

            bool TryGetReferDef(string key, out string rawSql, out List<CardReferMap> maps)
            {
                maps = null;
                return meta.ReferSqls.TryGetValue(key, out rawSql)
                    && meta.ReferMaps.TryGetValue(key, out maps)
                    && maps.Count > 0;
            }

            Dictionary<string, string> QueryReferRow(string rawSql, string field, ICardRow line)
            {
                CardSqlPlan plan = SaleCardDefaultsExpr.PrepareReferSql(rawSql, LookupOf(line));
                if (!plan.Safe)
                {
                    report.NoteSkipped("refer", field, plan.Reason);
                    return null;
                }
                if (db == null)
                {
                    return null;
                }
                string schemaErr;
                if (!SaleCardDefaultsExpr.VerifySqlSchema(plan, db, out schemaErr))
                {
                    report.NoteSkipped("refer", field, schemaErr);
                    return null;
                }
                string err;
                Dictionary<string, string> found = db.QueryOne(plan.Sql, plan.Params, out err);
                if (!string.IsNullOrEmpty(err))
                {
                    report.NoteSkipped("refer", field, err);
                    return null;
                }
                return found;
            }

            void ApplyReferMaps(TargetScope scope, string trigger, List<CardReferMap> maps,
                Dictionary<string, string> found, bool overwrite)
            {
                for (int i = 0; i < maps.Count; i++)
                {
                    CardReferMap m = maps[i];
                    string val = ReadCol(found, m.SourceCol);
                    if (val.Length == 0 || !CanWrite(scope.Section, m.DestCol, scope.Caller, scope.Row, overwrite, trigger))
                    {
                        continue;
                    }
                    scope.Row.Set(m.DestCol, val);
                    report.NoteFilled(scope.Section, m.DestCol);
                }
            }

            void RunRulesFor(string trigSec, string trigField, TargetScope scope)
            {
                Func<string, string, string> lookup = LookupOf(scope.Line);
                for (int i = 0; i < meta.Rules.Count; i++)
                {
                    CardCellRule r = meta.Rules[i];
                    if (!EqualsCi(r.TriggerSection, trigSec) || !EqualsCi(r.TriggerField, trigField)
                        || !EqualsCi(r.TargetSection, scope.Section))
                    {
                        continue;
                    }
                    RunOneRule(r, scope, lookup);
                }
            }

            void RunOneRule(CardCellRule r, TargetScope scope, Func<string, string, string> lookup)
            {
                string reason;
                string kind = ClassifyCellRule(r, out reason);
                if (kind == "skip")
                {
                    report.NoteSkipped("rule", r.TargetField.Length > 0 ? r.TargetField : r.TriggerField, reason);
                    return;
                }
                bool matched;
                if (!SaleCardDefaultsExpr.EvalCondition(r.Condition, lookup, out matched, out reason))
                {
                    report.NoteSkipped("cond", r.TargetField, reason);
                    return;
                }
                if (!matched)
                {
                    return;
                }
                if (kind == "refer")
                {
                    RunReferFill(scope, r.TargetField, false);
                    return;
                }
                ApplyCalcRule(r, scope, lookup);
            }

            void ApplyCalcRule(CardCellRule r, TargetScope scope, Func<string, string, string> lookup)
            {
                string val;
                string reason;
                if (!SaleCardDefaultsExpr.EvalCalcExpr(r.Expr, lookup, out val, out reason))
                {
                    report.NoteSkipped("calc", r.TargetField, reason);
                    return;
                }
                val = val == null ? "" : val.Trim();
                if (val.Length == 0 || !CanWrite(r.TargetSection, r.TargetField, scope.Caller, scope.Row, true, r.TriggerField))
                {
                    return;
                }
                scope.Row.Set(r.TargetField, val);
                report.NoteFilled(r.TargetSection, r.TargetField);
            }

            static void ClampDatePair(ICardRow row, HashSet<string> caller, string moField, string preField)
            {
                string mo = (row.Get(moField) ?? "").Trim();
                string pre = (row.Get(preField) ?? "").Trim();
                if (!SaleCardDefaultsExpr.DateLater(mo, pre))
                {
                    return;
                }
                if (caller == null || !caller.Contains(moField))
                {
                    row.Set(moField, pre);
                }
                else if (!caller.Contains(preField))
                {
                    row.Set(preField, mo);
                }
            }

            Func<string, string, string> LookupOf(ICardRow line)
            {
                return delegate(string sec, string col)
                {
                    ICardRow src = EqualsCi(sec, "B") ? line : doc.Head;
                    return src == null ? "" : (src.Get(col) ?? "").Trim();
                };
            }

            static string PickColumn(Dictionary<string, string> row, string field)
            {
                if (row == null || row.Count == 0) { return ""; }
                string hit = ReadCol(row, field);
                if (hit.Length > 0) { return hit; }
                foreach (KeyValuePair<string, string> pair in row)
                {
                    string v = pair.Value == null ? "" : pair.Value.Trim();
                    if (v.Length > 0) { return v; }
                }
                return "";
            }

            static string ReadCol(Dictionary<string, string> row, string col)
            {
                if (row == null || col == null || col.Length == 0) { return ""; }
                foreach (KeyValuePair<string, string> pair in row)
                {
                    if (EqualsCi(pair.Key, col))
                    {
                        return pair.Value == null ? "" : pair.Value.Trim();
                    }
                }
                return "";
            }
        }
    }
}

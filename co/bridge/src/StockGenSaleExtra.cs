using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库参照发货单生单（source=dispatch）时，复制来源发货行扩展自定义项（DispatchLists_extradefine）
    // 到出库行扩展表（rdrecords32_extradefine）——凡两张表同时存在的 cbdefineN 列按列类型与目标容量校验后复制，不写死列含义；
    // 请求行上显式给了 cbdefineN 的以请求为准（调用 U8 前按列目录校验，不合法 400）；
    // 复制来源列时若目标列类型或长度 / 范围放不下来源值，跳过该列并在响应 skipped_extras 中报告，不阻塞整笔生单。
    internal static partial class StockGen
    {
        const string ExtraColsSql = "SELECT LOWER(COLUMN_NAME) AS c, DATA_TYPE AS ty, "
            + "CHARACTER_MAXIMUM_LENGTH AS len, NUMERIC_PRECISION AS prec, NUMERIC_SCALE AS sc "
            + "FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA='dbo' AND TABLE_NAME=?";
        const string OutExtraRowsSql = "SELECT AutoID, ISNULL(iDLsID,0) AS dl, ISNULL(cBatch,'') AS batch, "
            + "ISNULL(cPosition,'') AS pos FROM rdrecords32 WHERE ID=? ORDER BY AutoID";
        const string DispExtraRowSql = "SELECT * FROM [DispatchLists_extradefine] WHERE [iDLsID]=?";

        sealed class OutExtraState
        {
            public OutPart Job;
            public List<string> Common;
            public Dictionary<string, SaleCol> DlCols;
            public Dictionary<string, SaleCol> RdCols;
            public Dictionary<int, Dictionary<string, object>> DlCache = new Dictionary<int, Dictionary<string, object>>();
        }

        static void SettleOutLineExtras(OutPart job, List<int> kept)
        {
            object conn = job.Ctx.Conn;
            if (!SaleExtraRead.Exists(conn, "rdrecords32_extradefine"))
            {
                return;
            }
            OutExtraState st = BuildExtraState(job, conn);
            if (st.Common.Count == 0 && !HasExplicitExtras(job.Ask))
            {
                return;
            }
            for (int i = 0; i < kept.Count; i++)
            {
                SettleOneOutExtras(st, kept[i]);
            }
        }

        static OutExtraState BuildExtraState(OutPart job, object conn)
        {
            OutExtraState st = new OutExtraState();
            st.Job = job;
            st.RdCols = ExtraCatalog(conn, "rdrecords32_extradefine", "cbdefine");
            st.DlCols = job.Sign > 0 && SaleExtraRead.Exists(conn, "DispatchLists_extradefine")
                ? ExtraCatalog(conn, "DispatchLists_extradefine", "cbdefine")
                : new Dictionary<string, SaleCol>(StringComparer.OrdinalIgnoreCase);
            st.Common = CommonExtras(st.DlCols, st.RdCols);
            return st;
        }

        static void SettleOneOutExtras(OutExtraState st, int outId)
        {
            object conn = st.Job.Ctx.Conn;
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OutExtraRowsSql, new object[] { outId });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int autoId = CoRows.AsId(CoRows.Col(rows[i], "AutoID"));
                int dlLine = CoRows.AsId(CoRows.Col(rows[i], "dl"));
                Dictionary<string, string> want = BuildWantedExtras(st, rows[i], autoId, dlLine);
                ApplyAndVerifyOutRowExtras(st, autoId, want);
            }
        }

        static Dictionary<string, string> BuildWantedExtras(OutExtraState st, Dictionary<string, object> rdRow, int autoId, int dlLine)
        {
            Dictionary<string, string> want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            OverlayExplicitExtras(st, rdRow, dlLine, want);
            CopyDispExtras(st, autoId, dlLine, want);
            return want;
        }

        static void CopyDispExtras(OutExtraState st, int autoId, int dlLine, Dictionary<string, string> want)
        {
            Dictionary<string, object> dlRow = ReadDispExtra(st, dlLine);
            if (dlRow == null)
            {
                return;
            }
            for (int i = 0; i < st.Common.Count; i++)
            {
                string col = st.Common[i];
                if (want.ContainsKey(col))
                {
                    continue;
                }
                string raw = ExtraRawValue(dlRow, col);
                if (raw.Length == 0)
                {
                    continue;
                }
                string fitted;
                string reason;
                if (TryFitExtra(col, st.DlCols[col], st.RdCols[col], raw, out fitted, out reason))
                {
                    want[col] = fitted;
                }
                else
                {
                    RecordSkippedExtra(st.Job, dlLine, autoId, col, reason);
                }
            }
        }

        // 纯函数（--selftest 用）：按来源列与目标列类型及目标列容量（SalePins.CheckValue）判断能否复制该来源值。
        internal static bool TryFitExtra(string colName, SaleCol src, SaleCol dst, string rawValue,
            out string fitted, out string reason)
        {
            fitted = "";
            reason = "";
            if (src == null || dst == null || dst.Kind.Length == 0 || src.Kind != dst.Kind)
            {
                string st = src == null ? "" : src.Type;
                string dt = dst == null ? "" : dst.Type;
                reason = "列类型不兼容（来源 " + st + "，目标 " + dt + "）";
                return false;
            }
            string candidate = NormalizeExtraCandidate(rawValue, src.Type, dst.Kind);
            SalePin test = new SalePin();
            test.Path = "lines." + colName;
            test.Field = colName;
            test.Col = dst;
            test.Value = candidate;
            try
            {
                SalePins.CheckValue(test);
            }
            catch (BridgeException ex)
            {
                reason = ex.Message;
                return false;
            }
            fitted = test.Value;
            return true;
        }

        static string NormalizeExtraCandidate(string rawValue, string srcType, string targetKind)
        {
            string candidate = SaleExtraRead.Clean(rawValue ?? "", srcType).Trim();
            if (targetKind == "date")
            {
                DateTime dt;
                if (SalePins.ParseDate(candidate, out dt))
                {
                    return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
            }
            return candidate;
        }

        static void RecordSkippedExtra(OutPart job, int dlLine, int autoId, string col, string reason)
        {
            CoRows.Note(job.Ctx.Item, "销售出库扩展自定义项跳过 " + col + "（来源行 "
                + dlLine.ToString(CultureInfo.InvariantCulture) + " → 出库行 "
                + autoId.ToString(CultureInfo.InvariantCulture) + "）：" + reason);
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["source_line_id"] = dlLine;
            item["line_id"] = autoId;
            item["column"] = col;
            item["reason"] = reason;
            job.SkippedExtras.Add(item);
        }

        static void OverlayExplicitExtras(OutExtraState st, Dictionary<string, object> rdRow, int dlLine, Dictionary<string, string> want)
        {
            OutSpec matched = MatchOutSpec(st.Job.Ask, dlLine, CoRows.Col(rdRow, "batch"), CoRows.Col(rdRow, "pos"));
            if (matched == null || matched.Extra == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in matched.Extra)
            {
                string val = ExtraCell(kv.Value);
                if (val.Length == 0)
                {
                    continue;
                }
                SaleCol dst;
                if (st.RdCols.TryGetValue(kv.Key, out dst))
                {
                    SalePin pin = NewOutExtraPin(0, kv.Key, val, dst);
                    SalePins.CheckValue(pin);
                    val = pin.Value;
                }
                want[kv.Key] = val;
            }
        }

        static void ApplyAndVerifyOutRowExtras(OutExtraState st, int autoId, Dictionary<string, string> want)
        {
            object conn = st.Job.Ctx.Conn;
            WorkItem item = st.Job.Ctx.Item;
            foreach (KeyValuePair<string, string> kv in want)
            {
                SaleCol col;
                if (!st.RdCols.TryGetValue(kv.Key, out col))
                {
                    continue;
                }
                SalePin pin = NewOutExtraPin(autoId, kv.Key, kv.Value, col);
                WriteAndVerifyOutExtra(conn, item, pin, col);
            }
        }

        static void WriteAndVerifyOutExtra(object conn, WorkItem item, SalePin pin, SaleCol col)
        {
            string cleanWant = SaleExtraRead.Clean(pin.Value, col.Type);
            string cur = ReadOutExtra(conn, pin, col.Type);
            if (!SalePins.Same(col.Kind, cleanWant, cur))
            {
                if (CoTrans.Count(conn) == "0")
                {
                    IdemMark.SelfCommitted(conn);
                    throw new BridgeException(504, "outcome_unknown", "U8 已自行提交，销售出库表体扩展自定义项未能核对");
                }
                GlSql.Exec(conn, SalePins.WriteSql(pin), SalePins.WriteArgs(pin));
                cur = ReadOutExtra(conn, pin, col.Type);
            }
            if (!SalePins.Same(col.Kind, cleanWant, cur))
            {
                CoRows.Note(item, "销售出库扩展自定义项回读 " + pin.Path + " [" + pin.Value + "] → [" + cur + "]");
                throw new BridgeException(409, "u8_rejected",
                    "销售出库行扩展自定义项 " + pin.Column + " 回读与预期不一致，已回滚");
            }
        }

        static SalePin NewOutExtraPin(int autoId, string colName, string value, SaleCol col)
        {
            SalePin pin = new SalePin();
            pin.Path = "lines." + colName;
            pin.Field = colName;
            pin.Table = "rdrecords32_extradefine";
            pin.Column = colName;
            pin.KeyColumn = "AutoID";
            pin.Key = autoId;
            pin.Value = value;
            pin.Col = col;
            return pin;
        }

        static string ReadOutExtra(object conn, SalePin pin, string type)
        {
            Dictionary<string, object> row = Rows.One(conn, SalePins.ReadSql(pin), new object[] { pin.Key });
            return SaleExtraRead.Clean(row == null ? "" : CoRows.Col(row, "v"), type);
        }

        static Dictionary<string, SaleCol> ExtraCatalog(object conn, string table, string prefix)
        {
            Dictionary<string, SaleCol> map = new Dictionary<string, SaleCol>(StringComparer.OrdinalIgnoreCase);
            List<Dictionary<string, object>> rows = Rows.Query(conn, ExtraColsSql, new object[] { table }, 200);
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                string col = CoRows.Col(rows[i], "c").ToLowerInvariant();
                if (SalePins.DefineNo(col, prefix, 99) > 0)
                {
                    map[col] = SalePins.ColOf(rows[i]);
                }
            }
            return map;
        }

        static List<string> CommonExtras(Dictionary<string, SaleCol> dlCols, Dictionary<string, SaleCol> rdCols)
        {
            List<string> list = new List<string>();
            foreach (string col in dlCols.Keys)
            {
                if (rdCols.ContainsKey(col))
                {
                    list.Add(col);
                }
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        static Dictionary<string, object> ReadDispExtra(OutExtraState st, int dlLine)
        {
            if (st.Common.Count == 0 || dlLine <= 0)
            {
                return null;
            }
            Dictionary<string, object> row;
            if (!st.DlCache.TryGetValue(dlLine, out row))
            {
                row = Rows.One(st.Job.Ctx.Conn, DispExtraRowSql, new object[] { dlLine });
                st.DlCache[dlLine] = row;
            }
            return row;
        }

        static string ExtraRawValue(Dictionary<string, object> row, string col)
        {
            foreach (KeyValuePair<string, object> kv in row)
            {
                if (string.Equals(kv.Key, col, StringComparison.OrdinalIgnoreCase))
                {
                    if (kv.Value == null || kv.Value is DBNull)
                    {
                        return "";
                    }
                    return Convert.ToString(kv.Value, CultureInfo.InvariantCulture).Trim();
                }
            }
            return "";
        }

        static string ExtraCell(object value)
        {
            if (value == null || value is DBNull)
            {
                return "";
            }
            string s = value as string;
            if (s != null)
            {
                return s.Trim();
            }
            IFormattable fmt = value as IFormattable;
            return fmt != null ? fmt.ToString(null, CultureInfo.InvariantCulture).Trim()
                : Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }

        static OutSpec MatchOutSpec(OutAsk ask, int dlLine, string batch, string pos)
        {
            List<OutSpec> specs;
            if (ask == null || !ask.ByLine.TryGetValue(dlLine, out specs) || specs.Count == 0)
            {
                return null;
            }
            if (specs.Count == 1)
            {
                return specs[0];
            }
            for (int i = 0; i < specs.Count; i++)
            {
                bool sameB = specs[i].Batch.Length == 0 || string.Equals(specs[i].Batch, batch, StringComparison.OrdinalIgnoreCase);
                bool sameP = specs[i].Pos.Length == 0 || string.Equals(specs[i].Pos, pos, StringComparison.OrdinalIgnoreCase);
                if (sameB && sameP)
                {
                    return specs[i];
                }
            }
            return specs[0];
        }

        static bool HasExplicitExtras(OutAsk ask)
        {
            if (ask == null)
            {
                return false;
            }
            foreach (List<OutSpec> list in ask.ByLine.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Extra != null && list[i].Extra.Count > 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // 待制单清单里个别处理方式另需的明细：计提坏账 9F 是坏账准备参数行（逐行，不归并），票据处理是往来明细行和票据处理行。
    // 查询语句和读出方式用 arap/process/voucher 自己的（不加锁）；整页批量查询，票据处理行按处理类型各查一次。
    internal sealed class PendDetail
    {
        const int MaxRows = 100000;

        public readonly List<ProcVoucherRow> Lines = new List<ProcVoucherRow>();
        public readonly List<ProcNoteSub> Subs = new List<ProcNoteSub>();

        // open 是本页可能制单的批次；返回按批次号归组的明细，没有这两类批次时不查库。
        internal static Dictionary<string, PendDetail> Load(object conn, List<PendEntry> open)
        {
            Dictionary<string, PendDetail> map = new Dictionary<string, PendDetail>(StringComparer.OrdinalIgnoreCase);
            Provision(conn, open, map);
            Dictionary<string, List<string>> notes = NoteNos(open);
            NoteLines(conn, notes, map);
            foreach (KeyValuePair<string, List<string>> one in notes)
            {
                NoteSubs(conn, one.Key, one.Value, map);
            }
            return map;
        }

        // 批次号对应的明细；没有时返回空明细。
        internal static PendDetail Of(Dictionary<string, PendDetail> map, string no)
        {
            PendDetail found;
            return map.TryGetValue(no, out found) ? found : new PendDetail();
        }

        static void Provision(object conn, List<PendEntry> open, Dictionary<string, PendDetail> map)
        {
            List<string> nos = new List<string>();
            foreach (PendEntry e in open)
            {
                if (e.Style == "9F")
                {
                    nos.Add(e.Code);
                }
            }
            if (nos.Count == 0)
            {
                return;
            }
            string sql = ArapProcVoucherBad.ParaSql(nos.Count, false);
            foreach (Dictionary<string, object> r in Rows.Query(conn, sql, nos.ToArray(), MaxRows))
            {
                ProcVoucherRow row = ArapProcVoucherBad.ParaRow(r);
                Slot(map, row.CancelNo).Lines.Add(row);
            }
        }

        // 本页票据处理批次：处理类型 → 批次号。
        static Dictionary<string, List<string>> NoteNos(List<PendEntry> open)
        {
            Dictionary<string, List<string>> map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (PendEntry e in open)
            {
                if (!ArapProcVoucherReq.IsNoteStyle(e.Style))
                {
                    continue;
                }
                List<string> list;
                if (!map.TryGetValue(e.Style, out list))
                {
                    list = new List<string>();
                    map.Add(e.Style, list);
                }
                list.Add(e.Code);
            }
            return map;
        }

        static void NoteLines(object conn, Dictionary<string, List<string>> notes, Dictionary<string, PendDetail> map)
        {
            List<string> all = new List<string>();
            foreach (List<string> list in notes.Values)
            {
                all.AddRange(list);
            }
            if (all.Count == 0)
            {
                return;
            }
            object[] nos = all.ToArray();
            string sql = ArapProcVoucherLoad.RowSql(nos.Length, false);
            foreach (Dictionary<string, object> r in Rows.Query(conn, sql, GlSql.With(nos, nos), MaxRows))
            {
                ProcVoucherRow row = ProcVoucherRow.Of(r);
                Slot(map, row.CancelNo).Lines.Add(row);
            }
        }

        static void NoteSubs(object conn, string style, List<string> nos, Dictionary<string, PendDetail> map)
        {
            string sql = ArapProcVoucherNotes.SubSql(nos.Count, false);
            object[] args = GlSql.With(new object[] { style }, nos.ToArray());
            foreach (Dictionary<string, object> r in Rows.Query(conn, sql, args, MaxRows))
            {
                ProcNoteSub sub = ArapProcVoucherNotes.SubOf(r);
                Slot(map, sub.CancelNo).Subs.Add(sub);
            }
        }

        static PendDetail Slot(Dictionary<string, PendDetail> map, string no)
        {
            PendDetail found;
            if (!map.TryGetValue(no, out found))
            {
                found = new PendDetail();
                map.Add(no, found);
            }
            return found;
        }
    }
}

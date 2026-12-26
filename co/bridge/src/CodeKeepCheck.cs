using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 改单号（CodeKeep）的 SQL、DOM 写入和提交前回读。SQL 按类型写全表名、列名，调用方的值只进 ADO 参数（销售发票的在 CodeKeepInvoice）。
    internal static partial class CodeKeep
    {
        // 各类型的 SQL（表名、列名写全，不拼接），按下标取：现在的单号和表头条码、别的单据占用、加锁查占用、表体条码。
        internal const int CurrentSql = 0;
        internal const int TakenSql = 1;
        internal const int LockSql = 2;
        internal const int LineBarSql = 3;
        internal const int SnapSql = 4;
        static readonly string[] SaleOutSql = new string[]
        {
            "select cCode as code, isnull(csysbarcode,N'') as bar from rdrecord32 where ID=?",
            "select top 1 convert(varchar(20), ID) from rdrecord32 where cCode=? and ID<>?",
            "select top 1 convert(varchar(20), ID) from rdrecord32 with (updlock, holdlock) where cCode=? and ID<>?",
            "select convert(varchar(20), AutoID) as k, isnull(cbsysbarcode,N'') as bar from rdrecords32 where ID=?",
            "select convert(varchar(20), r.AutoID) as k, isnull(convert(varchar(40), r.iQuantity),N'') + N'|'"
                + " + isnull(convert(varchar(40), r.iNum),N'') + N'|' + isnull(convert(varchar(40), r.iUnitCost),N'') + N'|'"
                + " + isnull(convert(varchar(40), r.iPrice),N'') + N'|' + isnull(r.cBatch,N'') + N'|' + isnull(r.cPosition,N'')"
                + " + N'|' + isnull(convert(varchar(20), r.iDLsID),N'') + N'|' + convert(varchar(20), (select count(*)"
                + " from InvPosition p where p.RdID=r.ID and p.RdsID=r.AutoID and p.cvouchtype='32')) as v"
                + " from rdrecords32 r where r.ID=?"
        };
        static readonly string[] DispatchSql = new string[]
        {
            "select cDLCode as code, isnull(csysbarcode,N'') as bar from DispatchList where DLID=?",
            "select top 1 convert(varchar(20), DLID) from DispatchList where cDLCode=? and DLID<>?",
            "select top 1 convert(varchar(20), DLID) from DispatchList with (updlock, holdlock) where cDLCode=? and DLID<>?",
            "select convert(varchar(20), iDLsID) as k, isnull(cbsysbarcode,N'') as bar from DispatchLists where DLID=?",
            "select convert(varchar(20), d.iDLsID) as k, isnull(convert(varchar(40), d.iQuantity),N'') + N'|'"
                + " + isnull(convert(varchar(40), d.iNum),N'') + N'|' + isnull(convert(varchar(40), d.iMoney),N'') + N'|'"
                + " + isnull(convert(varchar(40), d.iTax),N'') + N'|' + isnull(convert(varchar(40), d.iSum),N'') + N'|'"
                + " + isnull(convert(varchar(40), d.iTaxUnitPrice),N'') + N'|' + isnull(d.cWhCode,N'') + N'|'"
                + " + isnull(d.cBatch,N'') + N'|' + isnull(convert(varchar(20), d.iSOsID),N'') as v"
                + " from DispatchLists d where d.DLID=?"
        };

        internal static string Sql(CodeKeepAsk ask, int which)
        {
            switch (ask.Kind.Name)
            {
                case "sale_out":
                    return SaleOutSql[which];
                case InvoiceName:
                    return InvoiceSql[which];
            }
            return DispatchSql[which];
        }

        // 逐行读本单的全部明细，不设行数上限（漏读的行会留着原单号的条码）。
        static void EachLine(object conn, CodeKeepAsk ask, int which, Action<Dictionary<string, object>> each)
        {
            Rows.Each(conn, Sql(ask, which), new object[] { ask.Id }, 45, each);
        }

        static void ReadLineBars(object conn, CodeKeepAsk ask)
        {
            EachLine(conn, ask, LineBarSql, delegate(Dictionary<string, object> row)
            {
                string bar = Swap(CoRows.Col(row, "bar"), ask.Old, ask.Code);
                string key = Key(CoRows.Col(row, "k"));
                if (bar != null && key.Length > 0)
                {
                    ask.LineBars[key] = bar;
                }
            });
        }

        // 行主键统一成整数文本（DOM 里可能是 "123" 或 "123.0"）。
        static string Key(string text)
        {
            decimal num;
            if (!StockUnits.Dec(text, out num))
            {
                return "";
            }
            return decimal.Truncate(num).ToString(CultureInfo.InvariantCulture);
        }

        // 在各类型自己的 DOM 写入之后调用：表头单号列和条码；表体条码，行 editprop 为空的改成 M（删除、新增的行不动）。
        internal static void ApplyDom(CodeKeepAsk ask, object head, object body)
        {
            if (!Active(ask))
            {
                return;
            }
            List<string> schema = DomRows.Schema(head);
            string code = Match(schema, ask.Kind.CodeColumn);
            if (code.Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "未能读取单据的单号，不能修改单号");
            }
            List<object> heads = DomRows.RowsOf(head);
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                DomRows.Set(head, heads[0], code, ask.Code, schema);
                SetIf(head, heads[0], schema, Bar, ask.HeadBar);
            }
            finally
            {
                Release(heads);
            }
            if (body != null && ask.LineBars.Count > 0)
            {
                ApplyLines(ask, body);
            }
        }

        static void Release(List<object> nodes)
        {
            for (int i = 0; nodes != null && i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }

        static void ApplyLines(CodeKeepAsk ask, object body)
        {
            List<string> schema = DomRows.Schema(body);
            if (Match(schema, LineBar).Length == 0)
            {
                return;
            }
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ApplyLine(ask, body, rows[i], schema);
                }
            }
            finally
            {
                Release(rows);
            }
        }

        static void ApplyLine(CodeKeepAsk ask, object body, object row, List<string> schema)
        {
            string bar;
            string prop = DomRows.Get(row, "editprop").Trim().ToUpperInvariant();
            if (prop == "D" || prop == "A" || !ask.LineBars.TryGetValue(Key(DomRows.Get(row, ask.Spec[3])), out bar))
            {
                return;
            }
            SetIf(body, row, schema, LineBar, bar);
            if (prop.Length == 0)
            {
                DomRows.Set(body, row, "editprop", "M", schema);
                ask.Marked.Add(Key(DomRows.Get(row, ask.Spec[3])));
            }
        }

        static void SetIf(object dom, object row, List<string> schema, string name, string value)
        {
            string actual = Match(schema, name);
            if (value != null && actual.Length > 0)
            {
                DomRows.Set(dom, row, actual, value, schema);
            }
        }

        static string Match(List<string> schema, string name)
        {
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return schema[i];
                }
            }
            return "";
        }

        // 提交之前（同一事务）：单号等于请求，条码与预期一致，单号仍只有本单一张。不符 409，前后值记审计。
        internal static void Verify(object conn, WorkItem item, CodeKeepAsk ask)
        {
            if (!Active(ask))
            {
                return;
            }
            Dictionary<string, object> now = Rows.One(conn, Sql(ask, CurrentSql), new object[] { ask.Id });
            string got = now == null ? "无" : CoRows.Col(now, "code");
            if (!string.Equals(got, ask.Code, StringComparison.Ordinal))
            {
                Fail(item, "改单号 " + ask.Old + "→" + got + " 应为 " + ask.Code, "U8 未按请求修改单号");
            }
            string bar = CoRows.Col(now, "bar");
            if (ask.HeadBar != null && !string.Equals(bar, ask.HeadBar, StringComparison.Ordinal))
            {
                Fail(item, "改单号 表头条码 " + bar + " 应为 " + ask.HeadBar, "U8 改单号后条码与单号不一致");
            }
            VerifyLines(conn, item, ask);
            ReadInvoice(ask, now);
            RefuseInvoice(conn, ask, false);
            RefuseTaken(conn, ask, TakenSql);
            VerifyKept(conn, item, ask);
        }

        // 每一行（含本次新增的行）的条码都不能再有原单号那一段；改了条码的行等于预期。
        static void VerifyLines(object conn, WorkItem item, CodeKeepAsk ask)
        {
            EachLine(conn, ask, LineBarSql, delegate(Dictionary<string, object> row)
            {
                string key = Key(CoRows.Col(row, "k"));
                string want;
                string got = CoRows.Col(row, "bar");
                bool listed = ask.LineBars.TryGetValue(key, out want);
                if ((listed && !string.Equals(got, want, StringComparison.Ordinal)) || Swap(got, ask.Old, ask.Code) != null)
                {
                    Fail(item, "改单号 行" + key + " 条码 " + got + " 应为 " + (want ?? "不含原单号"), "U8 改单号后条码与单号不一致");
                }
            });
        }

        static void Fail(WorkItem item, string note, string message)
        {
            CoRows.Note(item, note);
            throw new BridgeException(409, "u8_rejected", message);
        }

        // 事务里调用 U8 之前的核对：先锁单号再跑原有的 Before。没有改单号时原样返回。
        internal static StockCheck Before(CodeKeepAsk ask, StockCheck inner)
        {
            if (!Active(ask))
            {
                return inner;
            }
            return delegate(object conn)
            {
                Lock(conn, ask);
                if (inner != null)
                {
                    inner(conn);
                }
            };
        }

        // 提交之前的核对：先回读单号和条码，再跑原有的 After。没有改单号时原样返回。
        internal static StockCheck After(WorkItem item, CodeKeepAsk ask, StockCheck inner)
        {
            if (!Active(ask))
            {
                return inner;
            }
            return delegate(object conn)
            {
                Verify(conn, item, ask);
                if (inner != null)
                {
                    inner(conn);
                }
            };
        }
    }
}

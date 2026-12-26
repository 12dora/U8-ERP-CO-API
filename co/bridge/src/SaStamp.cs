using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 表头行集：行上现有的属性名与行集 schema 的列名分开看（销售 DOM 可能只在行上有、也可能只在 schema 里有）。
    internal interface IStampDom
    {
        // 首行上该属性的实际写法，没有为 null（不分大小写）。
        string RowAttr(string name);
        // 行集 schema 里该列的实际写法，没有为 null（不分大小写）。
        string SchemaName(string name);
        void Put(string actual, string value);
        void Drop(string actual);
    }

    // 销售类单据（销售订单、发货单、退货单、销售发票、退货申请单）表头的系统戳记：创建 / 修改 / 复核 / 关闭的系统时间，
    // 修改日期与修改人。U8 销售组件按 DOM 里给的值原样落库，所以所有构造 DOM 的路径共用这一个定义：
    // 从来源行 / 参照视图复制时不带这些列（SaStamp.Cols 进各复制路径的跳过列表）；新建时（SoSave.Stamp 是所有新建路径的公共一步）
    // 先清掉目标行上已有的非创建戳记（模板种子行或红字 DOM 带来的），再把 dcreatesystime 写成数据库服务器当前时间；
    // 修改时 dmodifysystime 写数据库服务器当前时间，创建时间保持原样；复核类戳记留给复核组件。
    internal static class SaStamp
    {
        internal const string CreateCol = "dcreatesystime";
        internal const string ModifyCol = "dmodifysystime";
        internal const string Cols = CreateCol + "," + ModifyCol + ",dverifysystime,dArverifysystime,dhclosesystime,"
            + "dclosesystime,dmoddate,cmodifier";
        const string NowSql = "select convert(varchar(23), getdate(), 121) as t";
        // SQL Server style 121 的固定写法（只用于解析读到的时钟）与写进 DOM 的写法（只改这一处即可换成别的形状）。
        const string SqlFormat = "yyyy-MM-dd HH:mm:ss.fff";
        const string DomFormat = "yyyy-MM-dd HH:mm:ss.fff";

        internal static readonly string[] Names = Cols.Split(new char[] { ',' });

        // 数据库服务器当前时间，已按 DOM 写法格式化。
        internal static string Now(object conn)
        {
            return Format(ParseSql(Rows.Scalar(conn, NowSql, new object[0])));
        }

        // 纯函数：只接受 style 121 的 yyyy-MM-dd HH:mm:ss.fff。
        internal static DateTime ParseSql(string raw)
        {
            string text = raw == null ? "" : raw.Trim();
            DateTime at;
            if (!DateTime.TryParseExact(text, SqlFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
            {
                throw new BridgeException(500, "internal", "未能读取数据库服务器时间");
            }
            return at;
        }

        internal static string Format(DateTime at)
        {
            return at.ToString(DomFormat, CultureInfo.InvariantCulture);
        }

        // 新建：所有系统时间戳（含创建时间）在目标行上有就删（不分大小写），由 U8 保存时自己写服务器时间。
        // 实测（测试账套）：DOM 里带了创建时间，U8 原样保存并截成日期；不带时 U8 写入带时分秒的服务器时间。
        // 返回 true = 行上原有创建时间、已删掉。
        internal static bool ApplyCreate(IStampDom dom)
        {
            bool had = false;
            for (int i = 0; i < Names.Length; i++)
            {
                string actual = dom.RowAttr(Names[i]);
                if (actual != null)
                {
                    had |= string.Equals(Names[i], CreateCol, StringComparison.OrdinalIgnoreCase);
                    dom.Drop(actual);
                }
            }
            return had;
        }

        // 修改：修改时间在行上或 schema 里有就写成 now()，创建时间等不动。force：两处都没有时也按标准名写（销售订单修改的既有行为）。
        // 返回 false = 没写（force 为 false 且 DOM 没有这一列）。
        internal static bool ApplyModify(IStampDom dom, Func<string> now, bool force)
        {
            return Write(dom, ModifyCol, now, force);
        }

        static bool Write(IStampDom dom, string name, Func<string> now, bool force)
        {
            string actual = dom.RowAttr(name) ?? dom.SchemaName(name);
            if (actual == null)
            {
                if (!force)
                {
                    return false;
                }
                actual = name;
            }
            dom.Put(actual, now());
            return true;
        }

        // 新建路径公共一步（SoSave.Stamp）。
        internal static void Created(WorkContext ctx, object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            if (rows.Count < 1)
            {
                throw new BridgeException(500, "internal", "模板没有字段");
            }
            ApplyCreate(new DomStampTarget(dom, rows[0], DomRows.Schema(dom)));
        }

        // 修改路径：修改人、修改日期由各路径自己写。force 见 ApplyModify。
        internal static void Modified(WorkContext ctx, object dom, object row, List<string> schema, bool force)
        {
            DomStampTarget target = new DomStampTarget(dom, row, schema);
            ApplyModify(target, delegate { return Now(ctx.Conn); }, force);
        }

        // 真实 DOM 上的 IStampDom。
        sealed class DomStampTarget : IStampDom
        {
            readonly object dom;
            readonly object row;
            readonly List<string> schema;

            internal DomStampTarget(object dom, object row, List<string> schema)
            {
                this.dom = dom;
                this.row = row;
                this.schema = schema ?? new List<string>();
            }

            public string RowAttr(string name)
            {
                return DomRows.AttrOf(row, name);
            }

            public string SchemaName(string name)
            {
                for (int i = 0; i < schema.Count; i++)
                {
                    if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        return schema[i];
                    }
                }
                return null;
            }

            public void Put(string actual, string value)
            {
                DomRows.Set(dom, row, actual, value, schema);
            }

            public void Drop(string actual)
            {
                DomRows.Set(dom, row, actual, null, schema);
            }
        }
    }
}

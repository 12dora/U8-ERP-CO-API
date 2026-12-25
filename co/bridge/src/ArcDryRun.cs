using System;
using System.Collections.Generic;

namespace U8Co
{
    // 档案写入的预演。EAI / U8PzInsert / U8CRMEAINew 的 Transact 自己提交：检查做完后在调用前停下（validate）。
    // 桥自己的 SQL（项目、客户供应商银行、币种和凭证类别的修改删除）照常执行，提交钩子回滚（rollback），这里只交 detail。
    internal static class ArcDryRun
    {
        // validate：调用自提交组件之前。what 写组件名，如 U8SrvTrans.IClsCommon.Transact。
        public static void Stop(WorkContext ctx, string archive, string code, string op, string what)
        {
            if (!DryRun.Active)
            {
                return;
            }
            DryRun.Set("archive", Head(archive, code, op));
            DryRun.Stop(ctx, what);
        }

        // rollback：提交之前交出事务内读到的行（after 可为 null；删除时传 null 并记 deleted）。
        public static void Set(string archive, string code, string op, object after)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> head = Head(archive, code, op);
            if (op == "delete")
            {
                head["deleted"] = true;
            }
            else if (after != null)
            {
                head["after"] = after;
            }
            DryRun.Set("archive", head);
        }

        // 请求连接上（事务内）读一行档案，读不到或出错都回 null：预演的附加信息，不影响写入。
        public static object Row(object conn, ArcKind kind, string code)
        {
            return Preview(delegate { return ArcRead.Row(conn, kind, code); });
        }

        // 预演的附加信息：读失败不影响预演，detail 里不带 after，另记 preview_error。不在预演时不读。
        internal static object Preview(Func<object> read)
        {
            if (!DryRun.Active)
            {
                return null;
            }
            try
            {
                return read();
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception)
            {
                DryRun.Set("preview_error", true);
                return null;
            }
        }

        // 项目档案（fitemss<大类>）：事务内读到的行交 detail，cells 是本次写的列（删除时为 null）。
        public static void Project(object conn, ArcReq req, string table, string item, List<ArcProjectCell> cells)
        {
            object after = req.Op == "delete" ? null : Preview(delegate { return ProjectImage(conn, table, item, cells); });
            Set(req.Kind.Name, req.Code, req.Op, after);
        }

        // 固定列加上写过的额外栏目（清空的给空串）。
        static object ProjectImage(object conn, string table, string item, List<ArcProjectCell> cells)
        {
            Dictionary<string, string> image = ArcGl.Texts(ArcProjectSql.Read(conn, table, item));
            if (image == null)
            {
                return null;
            }
            Dictionary<string, object> written = ArcProjectSql.ReadCells(conn, table, item, cells);
            for (int i = 0; i < cells.Count; i++)
            {
                string column = cells[i].Def.Col.Column;
                if (!image.ContainsKey(column))
                {
                    image[column] = ArcRead.Cell(written, "c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? "";
                }
            }
            return image;
        }

        static Dictionary<string, object> Head(string archive, string code, string op)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["archive"] = archive;
            head["code"] = code;
            head["op"] = op;
            return head;
        }
    }
}

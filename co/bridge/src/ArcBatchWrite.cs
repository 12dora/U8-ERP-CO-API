using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // 批次档案修改：与 U8「批次档案」界面走同一组件 U8SrvTrans.IClsCommon（InitNew → Modify，按 cBatchPropertyGUID 定位），
    // 修改记录（AA_BatchProperty_Log）由组件按账套的日志设置写。组件自己提交：调用前查完，调用后在新连接上回读核对十个属性。
    // 报文只带 cBatchPropertyGUID 和请求的属性，组件不改没发的列（实测）。
    // 可写字段是文本批次属性（cBatchProperty6..9）：组件对数值、日期列回成功但不写入，这两类在字段解析时拒绝（ArcKind.Block）。
    // 只限存货启用了的属性（Inventory_Sub.bBatchPropertyN），长度、必输和合法性检查按自定义项设置
    //（UserDef_Base 类别「批次属性」）。空串清空。
    internal static class ArcBatchWrite
    {
        internal const string Prefix = "cBatchProperty";
        internal const int Count = 10;
        const string Table = "aa_batchproperty";
        const string KeyColumn = "cbatchpropertyguid";
        const string UserDefClass = "批次属性";
        const string Source = "sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.AA_BatchProperty', N'U')"
            + " AND c.name LIKE N'cBatchProperty%'";
        const string EnabledSql = "SELECT * FROM Inventory_Sub WHERE cInvSubCode=?";

        // 登录前：只能修改。
        internal static void Check(ArcReq req)
        {
            if (req.Op != "update")
            {
                throw ArcReq.Bad("批次档案只能修改：批次属性行由 U8 在单据保存时生成");
            }
        }

        internal static string[] Tags()
        {
            string[] pairs = new string[Count * 2];
            for (int i = 0; i < Count; i++)
            {
                pairs[i * 2] = pairs[i * 2 + 1] = Prefix + (i + 1).ToString(CultureInfo.InvariantCulture);
            }
            return pairs;
        }

        // 不可写的属性：数值 1..5 和日期 10。
        internal static string[] ReadOnlyTags()
        {
            return new string[] { Prefix + "1", Prefix + "2", Prefix + "3", Prefix + "4", Prefix + "5", Prefix + "10" };
        }

        public static ApiResult Update(WorkContext ctx, ArcReq req)
        {
            PermCheck.Require(ctx, ArcGuard.RuleKey(req.Kind.Name, req.Op));
            string[] parts = ArcBatch.Split(req.Code, "code");
            // 写路由上按存货的记录权限判断（与读取一致）。
            if (!PermHook.AllowsCode(ctx, PermCheck.Of(ctx), PermObj.Inventory, parts[0], null))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            object conn = ctx.Conn;
            List<ArcProjectCell> cells = Cells(conn, req, parts[0]);
            Dictionary<string, object> row = Current(conn, parts);
            ArcDryRun.Stop(ctx, req.Kind.Name, req.Code, req.Op, "U8SrvTrans.IClsCommon.Modify");
            string refusal = Modify(ctx, req.Code, Xml(row, cells));
            if (refusal != null)
            {
                throw new BridgeException(409, "u8_rejected", refusal.Length > 0 ? ArcXml.Short(refusal) : "U8 拒绝修改批次档案");
            }
            string wrong = Verify(ctx, req, parts, cells);
            if (wrong == null)
            {
                return ApiResult.Ok(ArcRead.Head(req));
            }
            CoRows.Note(ctx.Item, "批次档案回读不一致 " + wrong);
            throw new BridgeException(504, "outcome_unknown", "批次档案 " + req.Code + " 的修改结果未知：" + wrong + " 与预期不一致");
        }

        // 编码对应的行；没有 404，多于一行 409。
        static Dictionary<string, object> Current(object conn, string[] parts)
        {
            List<object> args = new List<object>();
            StringBuilder sql = new StringBuilder("SELECT TOP 2 h.* FROM AA_BatchProperty h WHERE 1=1");
            ArcBatch.KeyWhere(sql, args, parts);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql.ToString(), args.ToArray(), 2);
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            if (rows.Count > 1)
            {
                throw new BridgeException(409, "state_mismatch", "该编码对应多行批次属性，请在 U8 客户端处理");
            }
            return rows[0];
        }

        static List<ArcProjectCell> Cells(object conn, ArcReq req, string inventory)
        {
            Dictionary<string, object> enabled = Rows.One(conn, EnabledSql, new object[] { inventory });
            Dictionary<string, ArcColDef> columns = Columns(conn);
            List<ArcProjectCell> cells = new List<ArcProjectCell>();
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string column = req.Map.Column(tags[i]);
                string path = FieldPath.Join("fields", column);
                ArcColDef def;
                if (!columns.TryGetValue(column, out def))
                {
                    throw ArcReq.Bad("账套没有批次属性列 " + column, path);
                }
                string value = req.Fields.Get(tags[i]);
                if (value.Length > 0 && !Enabled(enabled, column))
                {
                    throw ArcReq.Bad("存货没有启用批次属性 " + column, path);
                }
                string parsed = ArcColType.Parse(def, value) ?? "";
                cells.Add(ArcProjectCols.Cell(def, ArcCusDefine.Check(conn, def.Col, parsed, UserDefClass)));
            }
            return cells;
        }

        // Inventory_Sub 上的启用标志 bBatchProperty<n>。
        internal static bool Enabled(Dictionary<string, object> row, string column)
        {
            return row != null && CoRows.FlagOf(row, "bBatchProperty" + column.Substring(Prefix.Length));
        }

        static Dictionary<string, ArcColDef> Columns(object conn)
        {
            string sql = string.Format(CultureInfo.InvariantCulture, ArcColType.Select, Source);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, null, 100);
            Dictionary<string, ArcColDef> columns = new Dictionary<string, ArcColDef>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                string column = CoRows.Col(rows[i], "col");
                ArcColDef def = ArcColType.Of(rows[i], column);
                if (def != null)
                {
                    columns[column] = def;
                }
            }
            return columns;
        }

        // 报文只带行标识和请求的属性：组件只改发来的列。标签一律小写。
        internal static string Xml(Dictionary<string, object> row, List<ArcProjectCell> cells)
        {
            StringBuilder xml = new StringBuilder("<data><").Append(Table).Append('>');
            ArcXml.Tag(xml, KeyColumn, CoRows.Col(row, KeyColumn));
            for (int i = 0; i < cells.Count; i++)
            {
                ArcXml.Tag(xml, cells[i].Def.Col.Column.ToLowerInvariant(), cells[i].Value ?? "");
            }
            return xml.Append("</").Append(Table).Append("></data>").ToString();
        }

        // 返回 null 表示组件报成功，否则是 U8 拒绝的原文（可能为空）。
        // 调用 Modify 之前的失败没有写入（503）；Modify 执行中出错时可能已提交（504）。
        static string Modify(WorkContext ctx, string code, string xml)
        {
            if (ctx.Session == null || ctx.Session.Login == null)
            {
                throw new BridgeException(500, "internal", "档案写入缺少 U8 登录");
            }
            object cc = null;
            bool sent = false;
            try
            {
                cc = ComUtil.Create("U8SrvTrans.IClsCommon");
                if (cc == null)
                {
                    throw new BridgeException(503, "com_unavailable", "U8SrvTrans.IClsCommon 未注册");
                }
                ctx.DropLogin();
                object[] login = new object[] { ctx.Session.Login };
                if (!Values.Flag(ComUtil.CallRef(cc, "InitNew", login, new int[] { 0 })))
                {
                    throw new BridgeException(503, "u8_unavailable", "U8SrvTrans.IClsCommon 初始化失败");
                }
                // 报文已按 XML 转义，关掉组件自己的 & 替换。
                ComUtil.CallRef(cc, "SetbConvertStr", new object[] { false }, new int[] { 0 });
                object[] args = new object[] { xml, Table, "" };
                sent = true;
                bool ok = Values.Flag(ComUtil.CallRef(cc, "Modify", args, new int[] { 0, 1, 2 }));
                return ok ? null : Values.Text(args[2]) ?? "";
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "批次档案组件 " + ex.Message);
                if (!sent)
                {
                    throw new BridgeException(503, "u8_unavailable", "U8SrvTrans.IClsCommon 初始化失败");
                }
                throw new BridgeException(504, "outcome_unknown", "批次档案 " + code + " 的修改结果未知：U8 组件执行出错");
            }
            finally
            {
                ComUtil.Final(cc);
            }
        }

        // 新连接上回读；返回与写入值不一致的列名，全部一致返回 null。
        static string Verify(WorkContext ctx, ArcReq req, string[] parts, List<ArcProjectCell> cells)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                CoTrans.LockWait(conn);
                return Differs(cells, Current(conn, parts));
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "批次档案回读 " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "批次档案 " + req.Code + " 回读失败，结果未知");
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        // 只核对请求写的列；其余列组件不写，别处的改动不算不一致。
        internal static string Differs(List<ArcProjectCell> cells, Dictionary<string, object> after)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                string column = cells[i].Def.Col.Column;
                if (!ArcColType.Same(cells[i].Def, ArcRead.Cell(after, column) ?? "", cells[i].Value))
                {
                    return column;
                }
            }
            return null;
        }
    }
}

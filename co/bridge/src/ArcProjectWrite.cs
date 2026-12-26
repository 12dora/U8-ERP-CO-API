using System;
using System.Collections.Generic;

namespace U8Co
{
    // 项目档案新增、修改：U8 没有单个项目的写入组件（EAI 的 IFitem 只导入大类），
    // 所以桥用受控 SQL 在一个事务里写 fitemss<大类>：先带 UPDLOCK, HOLDLOCK 锁住大类、所属分类和编码再写，
    // 提交后在新连接上回读核对。删除见 ArcProjectDel（同一套锁和回读，另查引用）。
    // 可写字段：name（citemname）、bclose、citemccode（所属分类，须是末级）和项目结构定义的额外栏目（ArcProjectCols）；编码不能改。
    // fitem.crule 是项目分类的编码规则（如 22 → 分类 01、0101），不约束项目编码（账上有 8 位项目编码），桥不检查。
    // 新行的 iotherused 与 U8 客户端建的行一样留 NULL；必填又没有缺省值的栏目新增时须给值；
    // 有子表的大类（fitemstructure）一律 409。
    internal static class ArcProjectWrite
    {
        const int MaxName = 255;
        const int MaxClassCode = 22;

        // 登录前：字段值格式。新增必须有 name、citemccode；不收 template。
        internal static void Check(ArcReq req)
        {
            if (req.Template != null)
            {
                throw ArcReq.Bad("项目档案不支持 template", "template");
            }
            string[] parts = ArcProject.Split(req.Code, "code");
            if (string.Equals(parts[0], "ch", StringComparison.OrdinalIgnoreCase))
            {
                throw ArcReq.Bad("项目大类 ch（存货核算）借用存货档案，不能经此接口维护", "code");
            }
            if (req.Op == "create" && !req.Fields.Has("citemccode"))
            {
                throw ArcReq.Bad("缺少字段 citemccode（所属分类）", "fields.citemccode");
            }
            Text(req, "name", MaxName);
            Text(req, "citemccode", MaxClassCode);
            string close = req.Fields.Get("bclose");
            if (close != null && close != "0" && close != "1")
            {
                throw ArcReq.Bad("bclose 必须是布尔或 0 / 1", "fields.bclose");
            }
        }

        public static ApiResult Create(WorkContext ctx, ArcReq req)
        {
            Permit(ctx, req);
            string item = ArcProject.Split(req.Code, "code")[1];
            object conn = ctx.Conn;
            string table;
            List<ArcProjectCell> cells;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                table = ArcProjectSql.LockClass(conn, req.Code);
                ArcProjectSql.RequireNoSubTable(conn, table);
                cells = ArcProjectCols.Resolve(conn, table, req);
                if (!req.Fields.Has("bclose"))
                {
                    cells.Add(ArcProjectCols.Fixed("bclose", "0"));
                }
                ArcProjectSql.RequireDefaults(conn, table, cells);
                ArcProjectSql.RequireLeaf(conn, table, req.Fields.Get("citemccode"));
                if (ArcProjectSql.Lock(conn, table, item) != null)
                {
                    throw new BridgeException(409, "state_mismatch", "档案编码已存在：" + req.Code);
                }
                ArcProjectSql.Insert(conn, table, item, cells);
                ArcProjectSql.RequireStored(conn, table, item, cells);
                ArcDryRun.Project(conn, req, table, item, cells);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.Commit(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            CoRows.Note(ctx.Item, "项目 insert " + table + " " + item);
            return Readback(ctx, req, table, item, cells);
        }

        public static ApiResult Update(WorkContext ctx, ArcReq req)
        {
            Permit(ctx, req);
            string item = ArcProject.Split(req.Code, "code")[1];
            object conn = ctx.Conn;
            string table;
            List<ArcProjectCell> cells;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                table = ArcProjectSql.LockClass(conn, req.Code);
                ArcProjectSql.RequireNoSubTable(conn, table);
                if (ArcProjectSql.Lock(conn, table, item) == null)
                {
                    throw new BridgeException(404, "not_found", "档案不存在");
                }
                if (req.Fields.Has("citemccode"))
                {
                    ArcProjectSql.RequireLeaf(conn, table, req.Fields.Get("citemccode"));
                }
                cells = ArcProjectCols.Resolve(conn, table, req);
                ArcProjectSql.Update(conn, table, item, cells);
                ArcProjectSql.RequireStored(conn, table, item, cells);
                ArcDryRun.Project(conn, req, table, item, cells);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.Commit(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            CoRows.Note(ctx.Item, "项目 update " + table + " " + item);
            return Readback(ctx, req, table, item, cells);
        }

        // 已提交；在新连接上回读。读不到、读失败或值不一致都是 504 outcome_unknown（事务已提交，先 get 核对，不要直接重发）。
        static ApiResult Readback(WorkContext ctx, ArcReq req, string table, string item, List<ArcProjectCell> cells)
        {
            Dictionary<string, object> row;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                CoTrans.LockWait(conn);
                row = ArcProjectSql.ReadCells(conn, table, item, cells);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "项目回读 " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "项目 " + req.Code + " 已提交，但回读失败，结果未知");
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (row == null)
            {
                throw new BridgeException(504, "outcome_unknown", "项目 " + req.Code + " 已提交，但回读未找到，结果未知");
            }
            string wrong = ArcProjectSql.Mismatch(row, cells);
            if (wrong != null)
            {
                CoRows.Note(ctx.Item, "项目回读不一致 " + wrong);
                throw new BridgeException(504, "outcome_unknown", "项目 " + req.Code + " 已提交，但回读的 " + wrong + " 与写入不一致，结果未知");
            }
            return ApiResult.Ok(ArcRead.Head(req));
        }

        // 受控 SQL 不经 U8 组件，功能权限由桥查（PermRegistryDocWrite）。
        internal static void Permit(WorkContext ctx, ArcReq req)
        {
            PermCheck.Require(ctx, ArcGuard.RuleKey(req.Kind.Name, req.Op));
        }

        // 给了就必须非空白、不超长、不含控制字符（含换行、制表符）。
        static void Text(ArcReq req, string tag, int max)
        {
            string value = req.Fields.Get(tag);
            if (value == null)
            {
                return;
            }
            if (value.Trim().Length == 0 || value.Length > max)
            {
                throw ArcReq.Bad(tag + " 长度必须在 1 到 " + max.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 之间且不能全是空白", FieldPath.Join("fields", tag));
            }
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < ' ' || value[i] == '\x7f')
                {
                    throw ArcReq.Bad(tag + " 含有控制字符", FieldPath.Join("fields", tag));
                }
            }
        }
    }
}

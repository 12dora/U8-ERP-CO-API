using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购退货单 / 到货拒收单修改（PuEditMore 分派）。Init 同读取和删除：Open(generate=false) 的红字参数（OpPositive / OpBill）。
    // 请求里的数量是正数；退货单可改价、增减数量和参照已有来源新增行，到货拒收单仍只减不增、不改价、不新增行。
    // 写回 U8 取负，金额按生单公式重算（负数）；保存后按 PuMoves 核对来源回写。
    internal static partial class PuRet
    {
        internal static ApiResult EditUpdate(WorkContext ctx, VoucherKind kind, int id, PuEditReq req)
        {
            Dictionary<string, object> row = CoRows.HeadRow(ctx.Conn, kind, id);
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RequireRed(kind, row);
            PuEditMore.GateArrival(ctx, kind, id, row);
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                PuSession.UseStored(ctx, kind, id);
                Open(ctx, kind.Name, false, false, out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PurchaseCo.ReadPu(co, doms, id, ctx.Item);
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                PuEditMore.ApplyHead(ctx, doms[0], req.Head);
                PuEditShape shape = PuArr.EditShape(ctx.Conn, doms[0], -1);
                shape.ShrinkOnly = Reject(kind);
                shape.AddLines = delegate(object body, List<string> schema, int startNo)
                {
                    RetAddRun run = new RetAddRun();
                    run.Ctx = ctx;
                    run.Kind = kind;
                    run.RetId = id;
                    run.Head = doms[0];
                    run.Body = body;
                    run.Req = req;
                    run.Schema = schema;
                    run.StartRowNo = startNo;
                    ApplyRetAdds(run);
                };
                PuEditMore.ApplyLines(doms[1], req, shape);
                PuEditMore.SaveTran(ctx, co, doms, id, EditCheck(ctx, kind, id, doms[1]));
                return PuEditMore.AfterSaved(ctx, kind, id);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
                ComUtil.Final(co);
                ComUtil.Final(info);
            }
        }

        // 保存前核对可退（可拒收）数量，保存后核对回写。
        static PuEditCheck EditCheck(WorkContext ctx, VoucherKind kind, int id, object body)
        {
            PuMoves moves = PuMoves.Of(kind, PuMoves.Saved(ctx.Conn, id), body);
            return moves.Check(ctx.Item, "修改" + kind.Title + " " + id.ToString(CultureInfo.InvariantCulture),
                delegate(object conn, List<PuMoves.Cell> cells) { CheckRetCaps(conn, kind, cells); });
        }
    }
}

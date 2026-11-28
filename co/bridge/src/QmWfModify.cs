using System;

namespace U8Co
{
    // 检验单审批中修改的 U8 组件步骤（接在 QmCo 已 Init 的检验单组件上）：
    // GetTheVoucher(login, VO, id) {0,1} 载入 → UFQMCo.clsCommon.bVerifyCanModify(login, 类型, VO, err, 功能 id) {0,2,3}
    // → ReEditVoucher(login, VO) {0,1}；之后保存仍是 QmEdit 的 VoucherOperate("update")。前两步不写库，预演在 ReEdit 之前停。
    // U8 的 bVerifyCanModify 无界面下不核对待办人（见 QmWfEdit），拒绝时 409 u8_rejected 带 U8 原文。
    internal sealed class QmWfModify : IDisposable
    {
        const string VoProgId = "UFQMVOCom.clsVoucherVO";
        const string CommonProgId = "UFQMCo.clsCommon";

        readonly WorkContext _ctx;
        readonly object _co;
        object _vo;
        object _common;

        QmWfModify(WorkContext ctx, object co)
        {
            _ctx = ctx;
            _co = co;
        }

        public static QmWfModify Load(WorkContext ctx, QmCo co, int id)
        {
            QmWfModify made = new QmWfModify(ctx, co.Com);
            try
            {
                made._vo = Need(ComUtil.Create(VoProgId), VoProgId);
                made._common = Need(ComUtil.Create(CommonProgId), CommonProgId);
                object[] args = new object[] { ctx.Session.Login, made._vo, id };
                Refuse(made.Call(made._co, "GetTheVoucher", args, 1, "U8 无法载入单据"), "");
                return made;
            }
            catch
            {
                made.Dispose();
                throw;
            }
        }

        // bVerifyCanModify 返回 False 时 err 是 U8 的原因。
        public void VerifyCanModify(string vouchType, string auth)
        {
            object[] args = new object[] { _ctx.Session.Login, vouchType, _vo, "", auth };
            object ret = Call(_common, "bVerifyCanModify", args, 2, "U8 不允许审核中修改");
            if (!Values.Flag(ret))
            {
                string err = QmCo.ListText(Values.Text(args[3]));
                throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 不允许审核中修改该单据");
            }
        }

        public void ReEdit()
        {
            object[] args = new object[] { _ctx.Session.Login, _vo };
            Refuse(Call(_co, "ReEditVoucher", args, 1, "U8 不允许重新编辑单据"), "U8 不允许重新编辑单据");
        }

        // 调用一次：ErrBag 转 409 u8_rejected；登录、VO 按引用交出，返回后换回。
        object Call(object target, string method, object[] args, int voSlot, string what)
        {
            int[] refs = voSlot == 2 ? new int[] { 0, 2, 3 } : new int[] { 0, 1 };
            object ret;
            try
            {
                ret = ComUtil.CallRef(target, method, args, refs);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string bag = QmCo.BagText(ex.Message);
                if (bag.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", bag);
                }
                CoRows.Note(_ctx.Item, method + " " + what + "：" + ex.Message);
                throw;
            }
            CoRows.LoginBack(_ctx, _ctx.Session.Login, args[0]);
            object back = args[voSlot];
            if (back != null && !(back is DBNull) && !object.ReferenceEquals(back, _vo))
            {
                ComUtil.Final(_vo);
                _vo = back;
            }
            return ret;
        }

        static void Refuse(object ret, string text)
        {
            if (ret is bool && !(bool)ret)
            {
                throw new BridgeException(409, "u8_rejected", text.Length > 0 ? text : "U8 无法载入单据");
            }
        }

        static object Need(object com, string progId)
        {
            if (com == null)
            {
                throw new BridgeException(503, "com_unavailable", "组件无法创建 " + progId);
            }
            return com;
        }

        public void Dispose()
        {
            object vo = _vo;
            object common = _common;
            _vo = null;
            _common = null;
            ComUtil.Final(vo);
            ComUtil.Final(common);
        }
    }
}

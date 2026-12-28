using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 新增与修改：先把能查的都查完，再经本机 U8 应用服务保存（GlSaveSvc，自行提交，不包 CoTrans）。
    internal static class GlSave
    {
        public static ApiResult Create(WorkContext ctx, GlDraft draft)
        {
            object conn = ctx.Conn;
            GlKey key = new GlKey();
            key.Year = GlState.LoginYear(ctx);
            key.Sign = draft.Sign;
            string date = draft.Date.Length > 0 ? draft.Date : GlState.LoginDate(ctx);
            key.Period = PeriodOf(date, key.Year);
            int seq = GlState.SignSeq(conn, key.Sign);
            GlState.PeriodOpen(conn, key.Year, key.Period);
            GlCheck.Validate(conn, key.Year, draft);
            GlCheck.Order(conn, key, date, false);
            string maker = GlState.Operator(ctx);
            GlState.Permit(ctx, "create");
            GlDryRun.Voucher(ctx, key, draft, date, maker, "create");
            return GlSaveSvc.Create(ctx, GlSaveAsk.Of(key, seq, draft, new string[] { date, maker }, null));
        }

        public static ApiResult Update(WorkContext ctx, GlKey key, GlDraft draft)
        {
            object conn = ctx.Conn;
            if (draft.Sign != key.Sign)
            {
                throw GlReq.Bad("不能修改凭证类别，head.sign 必须与 sign 相同");
            }
            int seq = GlState.SignSeq(conn, key.Sign);
            GlHead head = GlState.Need(conn, key, false);
            GlState.WritableForUpdate(conn, key, head);
            GlState.Permit(ctx, "update");
            GuardUpdate(conn, head, GlState.Operator(ctx));
            GlCarry carry = GlCarry.Read(conn, key);
            carry.Match(draft);
            string date = draft.Date.Length > 0 ? draft.Date : head.Date;
            if (PeriodOf(date, key.Year) != key.Period)
            {
                throw GlReq.Bad("凭证日期必须在第 " + Int(key.Period) + " 期内");
            }
            List<string> roles = GlCheck.ValidateWithRoles(conn, key.Year, draft, carry);
            if (!GlState.IsArap(head) || date != head.Date)
            {
                GlCheck.Order(conn, key, date, true);
            }
            // 修改是整张替换；制单人沿用原凭证的（U8 修改凭证也不改 cbill）。
            string maker = head.Maker.Length > 0 ? head.Maker : GlState.Operator(ctx);
            GlDryRun.Voucher(ctx, key, draft, date, maker, "update");
            GlSaveAsk ask = GlSaveAsk.Of(key, seq, draft, new string[] { date, maker }, carry);
            ask.OutNo = head.OutNo;
            ask.Roles = roles;
            return GlSaveSvc.Update(ctx, ask);
        }

        static void GuardUpdate(object conn, GlHead head, string user)
        {
            if (head.Flag == 1)
            {
                throw GlState.Refuse("凭证已作废");
            }
            if (head.Checker.Length > 0)
            {
                throw GlState.Refuse("凭证已审核，请先取消审核");
            }
            if (head.Cashier.Length > 0)
            {
                throw GlState.Refuse("凭证已出纳签字，请先取消签字");
            }
            // 重插会丢掉 iflagbank / iflagPerson。
            if (head.Marks != 0)
            {
                throw GlState.Refuse("凭证已做银行对账或往来两清");
            }
            GlState.NotReversed(conn, head);
            GlState.OwnOrAllowed(conn, head, user);
        }

        // 期间取日期的月份，只收登录年度内的日期。
        internal static int PeriodOf(string date, int year)
        {
            DateTime parsed = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (parsed.Year != year)
            {
                throw GlReq.Bad("凭证日期必须在登录年度 " + Int(year) + " 内");
            }
            return parsed.Month;
        }

        internal static string Unknown(GlKey key, string why)
        {
            string at = Int(key.Year) + "年" + Int(key.Period) + "期 " + key.Sign
                + (key.No > 0 ? "-" + Int(key.No) : " 字");
            return "凭证可能已保存（" + at + "），" + why + "；请先查询再决定是否重试";
        }

        // U8 已回应保存成功：凭证已保存，凭证号已知。
        internal static string Saved(GlKey key, string why)
        {
            return "凭证已保存（" + key.Text() + "），" + why + "；请先查询，不要重复提交";
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}

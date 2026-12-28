using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 应收 / 应付凭证分录上由原凭证带过去的来源、编辑标志与原值列（经 U8 应用服务修改时保留并按锁校验）。
    internal sealed class GlCarryLine
    {
        public string BillType = "";
        public string BillId = "";
        public string Op = "";
        public string OutBillDate = "";
        public string OutDate = "";
        public bool ValueEdit = true;
        public bool CodeEdit = true;
        public bool VouchEdit = true;
        public bool PcsEdit = true;
        public bool CusSupInput = true;
        public string CodeControl = "";
        public decimal Debit;
        public decimal Credit;
        public string Currency = "";
        public decimal Rate;
        public decimal DebitFc;
        public decimal CreditFc;
        public decimal DebitQty;
        public decimal CreditQty;
        public string Customer = "";
        public string Supplier = "";

        public bool IsControlled
        {
            get
            {
                return CodeControl.Length > 0
                    && !CodeControl.Equals(ArapVoucherParity.Uncontrolled, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // 修改凭证时从原凭证原样带过去、调用方不能填的列：
    // ctext1/ctext2（memo1/memo2）、coutsign（reserve1），按分录号抄 coutbillsign/coutid（bill_type/bill_id）和 cname（业务员）；
    // 应收 / 应付凭证（coutsysname 为 AR / AP）另带来源表头列与分录编辑标志列，并按原行的 bvalueedit / bcodeedit / bvouchAddordele /
    // 受控分录位置强制加锁（与 U8 客户端一致），确保总账与往来明细不脱钩。
    // 抄不回去的（红字冲销关联 cblueoutno_id、自定义项）一律拒绝修改。GL_CodeRemark 只有键列，没有内容可丢。
    internal sealed class GlCarry
    {
        internal static readonly string[] Empty = new string[] { "", "", "" };

        // 自定义项都为空时 0，否则 1（列别名 defs）。红字冲销（GlReverseSrc）也用它拒绝带自定义项的原凭证。
        internal const string DefsCol = " CASE WHEN ISNULL(cDefine1,'')='' AND ISNULL(cDefine2,'')='' AND ISNULL(cDefine3,'')='' AND cDefine4 IS NULL"
            + " AND cDefine5 IS NULL AND cDefine6 IS NULL AND cDefine7 IS NULL AND ISNULL(cDefine8,'')=''"
            + " AND ISNULL(cDefine9,'')='' AND ISNULL(cDefine10,'')='' AND ISNULL(cDefine11,'')='' AND ISNULL(cDefine12,'')=''"
            + " AND ISNULL(cDefine13,'')='' AND ISNULL(cDefine14,'')='' AND cDefine15 IS NULL AND cDefine16 IS NULL"
            + " THEN 0 ELSE 1 END defs";

        const string CarrySql = "SELECT inid, ISNULL(ccode,'') ccode, ISNULL(coutsysname,'') outsys, ISNULL(coutsign,'') outsign,"
            + " ISNULL(coutaccset,'') outacc, ISNULL(ioutyear,0) outy, ISNULL(ioutperiod,0) outp,"
            + " CONVERT(int, ISNULL(bvouchAddordele,1)) addordele, CONVERT(int, ISNULL(bvouchmoneyhold,1)) moneyhold,"
            + " ISNULL(ctext1,'') t1, ISNULL(ctext2,'') t2, ISNULL(coutbillsign,'') bt, ISNULL(coutid,'') bid, ISNULL(cname,'') op,"
            + " CONVERT(varchar(10), doutbilldate, 23) dbd, CONVERT(varchar(10), doutdate, 23) dd,"
            + " CONVERT(int, ISNULL(bvalueedit,1)) ve, CONVERT(int, ISNULL(bcodeedit,1)) ce, CONVERT(int, ISNULL(bvouchedit,1)) voe,"
            + " CONVERT(int, ISNULL(bPCSedit,1)) pe, CONVERT(int, ISNULL(bCusSupInput,1)) csi, ISNULL(ccodecontrol,'') cc,"
            + " CONVERT(varchar(40), ISNULL(md,0)) md, CONVERT(varchar(40), ISNULL(mc,0)) mc,"
            + " ISNULL(cexch_name,'') exch, CONVERT(varchar(40), CONVERT(decimal(28,10), ISNULL(nfrat,0))) rate,"
            + " CONVERT(varchar(40), ISNULL(md_f,0)) md_f, CONVERT(varchar(40), ISNULL(mc_f,0)) mc_f,"
            + " CONVERT(varchar(40), CONVERT(decimal(28,6), ISNULL(nd_s,0))) nd, CONVERT(varchar(40), CONVERT(decimal(28,6), ISNULL(nc_s,0))) nc,"
            + " ISNULL(ccus_id,'') cus, ISNULL(csup_id,'') sup,"
            + " ISNULL(cblueoutno_id,'') blue," + DefsCol + " FROM GL_accvouch" + GlState.KeyWhere + " ORDER BY inid";

        public string OutSys = "";
        public string OutSign = "";
        public string OutAccSet = "";
        public int OutYear;
        public int OutPeriod;
        public bool AddOrDele = true;
        public bool MoneyHold = true;
        public string Memo1 = "";
        public string Memo2 = "";
        public string DefaultOutBillDate = "";
        public string DefaultOutDate = "";
        public string DefaultBillType = "";
        public string DefaultBillId = "";
        readonly Dictionary<int, string[]> _lines = new Dictionary<int, string[]>();
        readonly Dictionary<int, string> _accounts = new Dictionary<int, string>();
        readonly Dictionary<int, GlCarryLine> _details = new Dictionary<int, GlCarryLine>();

        public bool IsArap
        {
            get { return GlState.IsArapSys(OutSys); }
        }

        // 由应收、应付或存货核算生成的凭证：保存时带来源表头列和逐行的编辑标志。
        public bool FromModule
        {
            get { return IsArap || string.Equals(OutSys, IaVoucherSave.System, StringComparison.OrdinalIgnoreCase); }
        }

        public string[] At(int entry)
        {
            string[] old;
            return _lines.TryGetValue(entry, out old) ? old : Empty;
        }

        // 原凭证该分录号是否本就是这个科目（用于 AR/AP 凭证修改区分已有受控行与新增/换科目行）。
        public bool HasSameAccount(int entry, string account)
        {
            string oldAcct;
            return _accounts.TryGetValue(entry, out oldAcct)
                && oldAcct.Equals(account ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // 模块凭证的分录来源与编辑标志：同分录号且同科目沿用原行；改了科目或新增行保留单据号 / 日期，按 ArapVoucherParity 定标志。
        public GlCarryLine DetailAt(int entry, string account, string cother)
        {
            if (!FromModule)
            {
                return null;
            }
            GlCarryLine old;
            if (_details.TryGetValue(entry, out old) && HasSameAccount(entry, account))
            {
                return old;
            }
            return BuildDetail(old, cother);
        }

        GlCarryLine BuildDetail(GlCarryLine old, string cother)
        {
            GlCarryLine line = new GlCarryLine();
            line.BillType = PickOr(old != null ? old.BillType : "", DefaultBillType);
            line.BillId = PickOr(old != null ? old.BillId : "", DefaultBillId);
            line.Op = old != null ? old.Op : "";
            line.OutBillDate = PickOr(old != null ? old.OutBillDate : "", DefaultOutBillDate);
            line.OutDate = PickOr(old != null ? old.OutDate : "", DefaultOutDate);
            object[] role = ArapVoucherParity.Role(cother);
            line.ValueEdit = (int)role[0] != 0;
            line.CodeControl = (string)role[1];
            line.PcsEdit = (int)role[2] != 0;
            line.CusSupInput = (int)role[3] != 0;
            return line;
        }

        static string PickOr(string preferred, string fallback)
        {
            return preferred.Length > 0 ? preferred : fallback;
        }

        // 红字冲销（GlReverseSrc）逐行登记原凭证同一分录号的 [原始单据类型, 原始单据号, 业务员]。
        internal void Put(int entry, string account, string[] old)
        {
            _accounts[entry] = account;
            _lines[entry] = old;
        }

        internal void PutDetail(int entry, string account, GlCarryLine detail)
        {
            _accounts[entry] = account;
            _details[entry] = detail;
            _lines[entry] = new string[] { detail.BillType, detail.BillId, detail.Op };
        }

        // 总账手工凭证：带着原始单据或业务员的分录，新报文同一分录号必须还是同一科目。
        // 应收 / 应付凭证：按原凭证行级锁校验（bvouchAddordele=0 禁增删、bvalueedit=0 锁金额/原币/数量/往来单位/科目、
        // bcodeedit=0 锁科目、受控分录不可删除或调换顺序）。
        public void Match(GlDraft draft)
        {
            if (IsArap)
            {
                MatchArap(draft);
                return;
            }
            foreach (KeyValuePair<int, string[]> pair in _lines)
            {
                string[] old = pair.Value;
                if (old[0].Length == 0 && old[1].Length == 0 && old[2].Length == 0)
                {
                    continue;
                }
                int index = pair.Key - 1;
                if (index < 0 || index >= draft.Lines.Count
                    || !draft.Lines[index].Account.Equals(_accounts[pair.Key], StringComparison.OrdinalIgnoreCase))
                {
                    throw GlState.Refuse("修改不能改动分录的科目顺序（第 " + Int(pair.Key)
                        + " 行原科目 " + _accounts[pair.Key] + " 带有原始单据或业务员）");
                }
            }
        }

        void MatchArap(GlDraft draft)
        {
            if (!AddOrDele && draft.Lines.Count != _details.Count)
            {
                throw GlState.Refuse("该应收 / 应付凭证禁止增删分录（bvouchAddordele=0，原 " + Int(_details.Count) + " 行）");
            }
            List<int> entries = new List<int>(_details.Keys);
            entries.Sort();
            foreach (int entry in entries)
            {
                CheckArapLine(entry, _details[entry], _accounts[entry], draft.Lines);
            }
        }

        static void CheckArapLine(int entry, GlCarryLine old, string oldAcct, List<GlLine> lines)
        {
            GlLine now = entry >= 1 && entry <= lines.Count ? lines[entry - 1] : null;
            bool sameAcct = now != null && now.Account.Equals(oldAcct, StringComparison.OrdinalIgnoreCase);
            if (!old.ValueEdit)
            {
                RequireValueUnchanged(entry, old, now, sameAcct);
                return;
            }
            if (!old.CodeEdit && !sameAcct)
            {
                throw GlState.Refuse("第 " + Int(entry) + " 行分录禁止修改科目（bcodeedit=0）");
            }
            if (old.IsControlled && !sameAcct)
            {
                throw GlState.Refuse("第 " + Int(entry) + " 行受控分录不可删除或调整顺序（原科目 " + oldAcct + "）");
            }
        }

        static void RequireValueUnchanged(int entry, GlCarryLine old, GlLine now, bool sameAcct)
        {
            if (now == null || !sameAcct || !SameLockedValues(old, now))
            {
                throw GlState.Refuse("第 " + Int(entry) + " 行分录禁止修改金额、原币、数量、往来单位或科目（bvalueedit=0）");
            }
        }

        static bool SameLockedValues(GlCarryLine old, GlLine now)
        {
            decimal[] sides = GlSaveDto.Sides(now);
            if (sides[0] != old.Debit || sides[1] != old.Credit)
            {
                return false;
            }
            if (!SameLockedMeta(old, now))
            {
                return false;
            }
            return SameLockedFcQty(old, now, sides);
        }

        static bool SameLockedMeta(GlCarryLine old, GlLine now)
        {
            return SameText(now.Customer, old.Customer) && SameText(now.Supplier, old.Supplier)
                && SameText(now.Currency, old.Currency) && now.Rate == old.Rate;
        }

        static bool SameLockedFcQty(GlCarryLine old, GlLine now, decimal[] sides)
        {
            bool debit = now.Debit != 0;
            decimal amount = debit ? sides[0] : sides[1];
            decimal fc = LockedFc(now, amount);
            decimal nowMdF = debit ? fc : 0m;
            decimal nowMcF = debit ? 0m : fc;
            decimal nowNd = debit ? now.Qty : 0m;
            decimal nowNc = debit ? 0m : now.Qty;
            return nowMdF == old.DebitFc && nowMcF == old.CreditFc && nowNd == old.DebitQty && nowNc == old.CreditQty;
        }

        static decimal LockedFc(GlLine now, decimal amount)
        {
            if (now.Rate <= 0)
            {
                return 0m;
            }
            decimal raw = now.HasFc || now.Fc != 0 ? now.Fc : amount / now.Rate;
            return decimal.Round(raw, 2, MidpointRounding.AwayFromZero);
        }

        static bool SameText(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public static GlCarry Read(object conn, GlKey key)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, CarrySql, GlSql.KeyArgs(key), 10000);
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "凭证不存在：" + key.Text());
            }
            GlCarry carry = InitHead(rows[0]);
            foreach (Dictionary<string, object> row in rows)
            {
                ReadRow(carry, row);
            }
            return carry;
        }

        static GlCarry InitHead(Dictionary<string, object> first)
        {
            GlCarry carry = new GlCarry();
            carry.OutSys = GlSql.Col(first, "outsys");
            carry.OutSign = GlSql.Col(first, "outsign");
            carry.OutAccSet = GlSql.Col(first, "outacc");
            carry.OutYear = GlSql.Int(first, "outy");
            carry.OutPeriod = GlSql.Int(first, "outp");
            carry.AddOrDele = GlSql.Int(first, "addordele") != 0;
            carry.MoneyHold = GlSql.Int(first, "moneyhold") != 0;
            carry.Memo1 = GlSql.Col(first, "t1");
            carry.Memo2 = GlSql.Col(first, "t2");
            carry.DefaultOutBillDate = GlSql.Col(first, "dbd");
            carry.DefaultOutDate = GlSql.Col(first, "dd");
            carry.DefaultBillType = GlSql.Col(first, "bt");
            carry.DefaultBillId = GlSql.Col(first, "bid");
            return carry;
        }

        static void ReadRow(GlCarry carry, Dictionary<string, object> row)
        {
            if (GlSql.Col(row, "blue").Length > 0)
            {
                throw GlState.Refuse("凭证是红字冲销凭证，不能修改");
            }
            if (GlSql.Int(row, "defs") != 0)
            {
                throw GlState.Refuse("凭证带自定义项，修改会丢失，请在 U8 客户端修改");
            }
            int inid = GlSql.Int(row, "inid");
            string account = GlSql.Col(row, "ccode");
            GlCarryLine detail = new GlCarryLine();
            detail.BillType = GlSql.Col(row, "bt");
            detail.BillId = GlSql.Col(row, "bid");
            detail.Op = GlSql.Col(row, "op");
            detail.OutBillDate = GlSql.Col(row, "dbd");
            detail.OutDate = GlSql.Col(row, "dd");
            detail.ValueEdit = GlSql.Int(row, "ve") != 0;
            detail.CodeEdit = GlSql.Int(row, "ce") != 0;
            detail.VouchEdit = GlSql.Int(row, "voe") != 0;
            detail.PcsEdit = GlSql.Int(row, "pe") != 0;
            detail.CusSupInput = GlSql.Int(row, "csi") != 0;
            detail.CodeControl = GlSql.Col(row, "cc");
            detail.Debit = GlSql.Money(row, "md");
            detail.Credit = GlSql.Money(row, "mc");
            detail.Currency = GlSql.Col(row, "exch");
            detail.Rate = GlReverseSrc.Dec(row, "rate");
            detail.DebitFc = GlSql.Money(row, "md_f");
            detail.CreditFc = GlSql.Money(row, "mc_f");
            detail.DebitQty = GlReverseSrc.Dec(row, "nd");
            detail.CreditQty = GlReverseSrc.Dec(row, "nc");
            detail.Customer = GlSql.Col(row, "cus");
            detail.Supplier = GlSql.Col(row, "sup");
            carry.PutDetail(inid, account, detail);
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}

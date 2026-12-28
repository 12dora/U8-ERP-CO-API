using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 固定资产账套选项（AccInformation cSysID='FA'）：自动编号、卡片号长度、起始号、年度开始日、特殊核算模式。
    internal sealed class FaCardOptions
    {
        public bool AutoFillNumber;
        public int CardNumLen;
        public int BeginCardNum;
        public bool DeprBySource;
        public bool DeprByProject;
        public bool DeprSubjectByType;
        public string CardNumType;
        public string CardNumAutoType;
        public DateTime YearStart;

        // 纯解析（--selftest 覆盖）：读取不到时取 U8 缺省（自动补空号、长度 5、起始 1、当年 1 月 1 日）。
        internal static FaCardOptions Parse(Dictionary<string, string> raw, int fiscalYear)
        {
            FaCardOptions o = new FaCardOptions();
            o.AutoFillNumber = AccOption.ParseBool(Get(raw, "bAutoFillNumber"), true);
            int len = FaCardCalc.ParsePositiveInt(Get(raw, "iCardNumLen"), 5);
            o.CardNumLen = len > ArcFa.CodeMax ? ArcFa.CodeMax : len;
            o.BeginCardNum = FaCardCalc.ParsePositiveInt(Get(raw, "sBeginCardNum"), 1);
            o.DeprBySource = AccOption.ParseBool(Get(raw, "bDeprBySource"), false);
            o.DeprByProject = AccOption.ParseBool(Get(raw, "bDeprByProject"), false);
            o.DeprSubjectByType = AccOption.ParseBool(Get(raw, "bGetDeprSubjectByType"), false);
            o.CardNumType = (Get(raw, "iCardNumType") ?? "").Trim();
            o.CardNumAutoType = (Get(raw, "iCardNumAutoType") ?? "").Trim();
            o.YearStart = ParseDate(Get(raw, "dStartDate"), new DateTime(fiscalYear, 1, 1));
            return o;
        }

        // 受控 SQL 仅覆盖标准核算模式与纯数字流水号；特殊模式拒绝（409），不静默漏写表或编错号。
        internal void CheckSupported(bool checkCardNumMode)
        {
            if (DeprBySource)
            {
                throw ArcGuard.State("账套启用了按资金来源计提折旧，暂不支持新增或撤销固定资产卡片");
            }
            if (DeprByProject)
            {
                throw ArcGuard.State("账套启用了按项目计提折旧，暂不支持新增或撤销固定资产卡片");
            }
            if (!checkCardNumMode)
            {
                return;
            }
            if (CardNumType.Length > 0 && CardNumType != "1")
            {
                throw ArcGuard.State("账套固定资产卡片编号方式不是纯数字流水号，暂不支持新增卡片");
            }
            if (CardNumAutoType.Length > 0 && CardNumAutoType != "1")
            {
                throw ArcGuard.State("账套固定资产卡片自动编号规则不是纯数字流水号，暂不支持新增卡片");
            }
        }

        static string Get(Dictionary<string, string> map, string key)
        {
            string value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        static DateTime ParseDate(string text, DateTime fallback)
        {
            if (text == null || text.Trim().Length == 0)
            {
                return fallback;
            }
            DateTime d;
            return DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                ? d.Date : fallback;
        }
    }

    // 新增卡片前从基础档案读出的属性（资产类别、使用状况、折旧方法、使用部门、本位币）。
    internal sealed class FaCardAddLookups
    {
        public string Currency;
        public int TypeLife;
        public decimal TypeBvRate;
        public int TypeDeprType;
        public bool StatusNeedDepr;
        public bool MethodNeedDepr;
        public bool MethodNeedWork;
        public string DeptName;
        public string DeprSubjectNum;
        public string DeprSubjectName;
    }

    // 经 U8 业务规则校验与推算后的待落库值。
    internal sealed class FaCardResolved
    {
        public decimal Value;
        public decimal Bv;
        public decimal BvRate;
        public decimal DeprTotal;
        public int Life;
        public int UsedMonths;
        public decimal PeriodValue;
        public decimal PeriodDeprTotal;
        public string Spec;
        public string Location;
        public string Keeper;
    }

    // fa_Total 一行汇总快照（全部 22 个数值列），用于撤销清零判定与事务内对账。
    internal sealed class FaTotalRow
    {
        public decimal MonthCount;
        public decimal Count;
        public decimal MonthValue;
        public decimal Value;
        public decimal AddValue;
        public decimal DecValue;
        public decimal MonthDeprTotal;
        public decimal DeprTotal;
        public decimal Depr;
        public decimal TransInDeprTotal;
        public decimal TransOutDeprTotal;
        public decimal YearValue;
        public decimal YearDeprTotal;
        public decimal LastAccrualValue;
        public decimal LastDepr;
        public decimal LastAddValue;
        public decimal LastDecValue;
        public decimal LastWork;
        public decimal LastWorkTotal;
        public decimal Work;
        public decimal WorkT;
        public decimal AccrualValue;
    }

    // 固定资产卡片新增与撤销的纯计算与校验（无数据库调用，--selftest 覆盖）。
    internal static class FaCardCalc
    {
        // 金额与数量按会计精度核对（仅容忍浮点误差，不接受整分偏差）。
        internal const decimal MoneyTol = 0.0001m;
        const decimal CountTol = 0.0001m;

        // 按 U8 规则核对并补全原值、净残值/率、累计折旧、使用年限、已使用月份、期初年度汇总口径。
        internal static FaCardResolved Resolve(FaCardPlan plan, FaCardAddLookups refs, FaPeriod period, FaCardOptions opts)
        {
            FaCardResolved r = new FaCardResolved();
            r.Value = Round2(plan.Value);
            if (r.Value <= 0m)
            {
                throw ArcReq.Bad("原值 original_value 保留两位小数后必须大于 0", "fields.original_value");
            }
            if (refs.MethodNeedWork)
            {
                throw ArcReq.Bad("工作量法折旧需要工作总量和工作量单位，当前接口暂不支持", "fields.depreciation_method_code");
            }
            decimal impairment = TagDec(plan, "decvalue", 0m);
            if (impairment > 0m)
            {
                throw ArcGuard.State("暂不支持在新增卡片时写入期初减值准备，请在 U8 客户端处理");
            }
            ResolveBv(plan, refs, r);
            r.DeprTotal = Round2(TagDec(plan, "accdepr", 0m));
            if (r.DeprTotal > r.Value - r.Bv)
            {
                throw ArcReq.Bad("累计折旧 accumulated_depreciation 不能大于原值减净残值", "fields.accumulated_depreciation");
            }
            ResolveLifeAndUsed(plan, refs, period, r);
            bool beforeYear = plan.Start.Date < opts.YearStart.Date;
            r.PeriodValue = beforeYear ? r.Value : 0m;
            r.PeriodDeprTotal = beforeYear ? r.DeprTotal : 0m;
            r.Spec = TagText(plan, "style");
            r.Location = TagText(plan, "reservesite");
            r.Keeper = TagText(plan, "skeeper") ?? "";
            return r;
        }

        static void ResolveBv(FaCardPlan plan, FaCardAddLookups refs, FaCardResolved r)
        {
            string bvText;
            string rateText;
            bool hasBv = plan.Tags.TryGetValue("netleftvalue", out bvText);
            bool hasRate = plan.Tags.TryGetValue("netleftvaluerate", out rateText);
            if (hasBv && hasRate)
            {
                r.Bv = Round2(FaCardReq.Dec(bvText));
                r.BvRate = FaCardReq.Dec(rateText);
                // 净残值率由净残值反算（六位小数）的一组也相符。
                if (Math.Abs(r.Bv - Round2(r.Value * r.BvRate)) > MoneyTol && RateOf(r) != r.BvRate)
                {
                    throw ArcReq.Bad("净残值 net_salvage 必须等于原值与净残值率之积", "fields.net_salvage");
                }
                return;
            }
            if (hasRate)
            {
                r.BvRate = FaCardReq.Dec(rateText);
                r.Bv = Round2(r.Value * r.BvRate);
                return;
            }
            if (hasBv)
            {
                r.Bv = Round2(FaCardReq.Dec(bvText));
                r.BvRate = RateOf(r);
                if (r.BvRate >= 1m)
                {
                    throw ArcReq.Bad("净残值 net_salvage 必须小于原值", "fields.net_salvage");
                }
                return;
            }
            r.BvRate = refs.TypeBvRate < 0m ? 0m : refs.TypeBvRate;
            r.Bv = Round2(r.Value * r.BvRate);
        }

        static decimal RateOf(FaCardResolved r)
        {
            return decimal.Round(r.Bv / r.Value, 6, MidpointRounding.AwayFromZero);
        }

        static void ResolveLifeAndUsed(FaCardPlan plan, FaCardAddLookups refs, FaPeriod period, FaCardResolved r)
        {
            string lifeText;
            r.Life = plan.Tags.TryGetValue("life", out lifeText)
                ? int.Parse(lifeText, CultureInfo.InvariantCulture) : (refs.TypeLife > 0 ? refs.TypeLife : 0);
            bool needDepr = refs.MethodNeedDepr && refs.StatusNeedDepr && refs.TypeDeprType != 0;
            if (needDepr && r.Life <= 0)
            {
                throw ArcReq.Bad("计提折旧资产的可使用月份 useful_life_months 必须大于 0", "fields.useful_life_months");
            }
            string usedText;
            r.UsedMonths = plan.Tags.TryGetValue("usedmonths", out usedText)
                ? int.Parse(usedText, CultureInfo.InvariantCulture) : 0;
            int maxUsed = (period.Year - plan.Start.Year) * 12 + (period.Period - plan.Start.Month) - 1;
            if (maxUsed < 0)
            {
                maxUsed = 0;
            }
            if (r.UsedMonths > maxUsed)
            {
                throw ArcReq.Bad("已使用月份 used_months 不能大于当前期间与开始使用期间之差减 1（"
                    + maxUsed.ToString(CultureInfo.InvariantCulture) + "）", "fields.used_months");
            }
        }

        // 卡片编号格式化：按 iCardNumLen 左侧补 0；超出长度时保持完整数字，最长 20 位。
        internal static string FormatCardNum(int num, int len)
        {
            if (num <= 0)
            {
                throw new BridgeException(500, "internal", "固定资产卡片编号生成无效");
            }
            string raw = num.ToString(CultureInfo.InvariantCulture);
            int width = len < 1 ? 5 : len;
            string formatted = raw.Length >= width ? raw : raw.PadLeft(width, '0');
            if (formatted.Length > ArcFa.CodeMax)
            {
                throw ArcGuard.State("固定资产卡片编号超出最大长度限制");
            }
            return formatted;
        }

        internal static int ParsePositiveInt(string text, int fallback)
        {
            int n;
            return text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0
                ? n : fallback;
        }

        // 顺序分配卡片号起点：不低于账套起始卡片号 sBeginCardNum。
        internal static int NextCardStart(int beginCardNum, int currentMax)
        {
            int begin = beginCardNum < 1 ? 1 : beginCardNum;
            int next = currentMax < 0 ? 1 : currentMax + 1;
            return Math.Max(begin, next);
        }

        // 撤销最大卡片号后的计数器回退值：保留 sBeginCardNum - 1 下界。
        internal static int RollbackCounter(int beginCardNum, int prevMax)
        {
            int floor = beginCardNum > 1 ? beginCardNum - 1 : 0;
            int prev = prevMax < 0 ? 0 : prevMax;
            return Math.Max(floor, prev);
        }

        // 撤销后 fa_Total 该行全部 22 个数值列均为 0 时方可删除该行（同 U8 行为）。
        internal static bool TotalEmpty(FaTotalRow t)
        {
            if (t == null || !Zero(t.MonthCount, CountTol) || !Zero(t.Count, CountTol))
            {
                return false;
            }
            decimal[] values = new decimal[]
            {
                t.MonthValue, t.Value, t.AddValue, t.DecValue,
                t.MonthDeprTotal, t.DeprTotal, t.Depr,
                t.TransInDeprTotal, t.TransOutDeprTotal, t.YearValue, t.YearDeprTotal,
                t.LastAccrualValue, t.LastDepr, t.LastAddValue, t.LastDecValue,
                t.LastWork, t.LastWorkTotal, t.Work, t.WorkT, t.AccrualValue
            };
            for (int i = 0; i < values.Length; i++)
            {
                if (!Zero(values[i], MoneyTol))
                {
                    return false;
                }
            }
            return true;
        }

        // 事务内对账：fa_Total 与该部门、类别在役卡片明细合计一致，且自身原值、累计折旧恒等式成立。
        internal static bool TotalMatches(FaTotalRow t, decimal cardCount, decimal cardValue, decimal cardDeprTotal)
        {
            if (t == null)
            {
                return Zero(cardCount, CountTol) && Zero(cardValue, MoneyTol) && Zero(cardDeprTotal, MoneyTol);
            }
            bool sumsOk = Zero(t.Count - cardCount, CountTol)
                && Zero(t.Value - cardValue, MoneyTol)
                && Zero(t.DeprTotal - cardDeprTotal, MoneyTol);
            if (!sumsOk)
            {
                return false;
            }
            decimal valEq = t.MonthValue + t.AddValue - t.DecValue;
            decimal deprEq = t.MonthDeprTotal + t.Depr + t.TransInDeprTotal - t.TransOutDeprTotal;
            return Zero(t.Value - valEq, MoneyTol) && Zero(t.DeprTotal - deprEq, MoneyTol);
        }

        static bool Zero(decimal v, decimal tol)
        {
            return Math.Abs(v) < tol;
        }

        internal static decimal Round2(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        static decimal TagDec(FaCardPlan plan, string tag, decimal fallback)
        {
            string text;
            return plan.Tags.TryGetValue(tag, out text) ? FaCardReq.Dec(text) : fallback;
        }

        static string TagText(FaCardPlan plan, string tag)
        {
            string text;
            if (!plan.Tags.TryGetValue(tag, out text) || text == null || text.Trim().Length == 0)
            {
                return null;
            }
            return text.Trim();
        }
    }
}

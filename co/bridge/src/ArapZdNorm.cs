using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 科目表（code）的规范化元数据（纯数据结构，--selftest 可直接构造，不连库）。
    internal sealed class ZdCodeMeta
    {
        public string Code = "";
        public string Name = "";
        public bool End;
        public bool Closed;
        public bool Cus;
        public bool Sup;
        public bool Dept;
        public bool Person;
        public bool Item;
        public string ItemClass = "";
        public bool Bank;
        public bool Cash;
        public bool CashItem;
        public string Control = "";
        public string Currency = "";
        public string Measure = "";
    }

    // U8ApVoucher.AP_ZD 输出的纯规范化与校验：
    // 1. 临时表名白名单正则（防 SQL 注入）；
    // 2. 剥离 WbTableName.coutid 尾部拼上的 cmergeno；
    // 3. 按 code 表清理多余辅助核算、非外币科目的误带外币列、无计量单位的数量列、非现金银行科目的结算列；
    // 4. 校验分录行数、唯一外部业务号、借贷平衡与 TmpZD1/TmpZD2 映射。
    internal static class ArapZdNorm
    {
        internal const int Tmp1Cap = 5000;
        internal const string DerivedDetailText = "U8 需要为该批次补记往来明细，桥暂未实现，请在 U8 客户端制单";

        static readonly Regex WbPattern = new Regex(
            "^(\\[tempdb\\]\\.\\.\\[tmpuf_[A-Za-z0-9_@\\-]{8,160}\\]|tempdb\\.\\.tmpuf_[A-Za-z0-9_@\\-]{8,160})\\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        static readonly Regex TmpPattern = new Regex(
            "^tempdb\\.\\.U8CO_[0-9a-f]{6}_TmpZD[12]_[0-9a-fA-F]{12}(_fl)?\\z",
            RegexOptions.CultureInvariant);

        internal static bool IsValidWbTable(string name)
        {
            return name != null && WbPattern.IsMatch(name);
        }

        internal static bool IsValidTmpTable(string name)
        {
            return name != null && TmpPattern.IsMatch(name);
        }

        // U8 行为：WbTableName.coutid 是 30 字符补空格的原始单号后接 cmergeno。
        // 仅当存在空格且空格后去空白部分等于本行 cmergeno 时截去尾部；否则仅去首尾空白（保留无空格长单号）。
        internal static string StripOutId(string rawOutId, string mergeNo)
        {
            if (string.IsNullOrEmpty(rawOutId))
            {
                return "";
            }
            int sp = rawOutId.IndexOf(' ');
            if (sp > 0 && !string.IsNullOrEmpty(mergeNo))
            {
                string tail = rawOutId.Substring(sp).Trim();
                if (string.Equals(tail, mergeNo.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return rawOutId.Substring(0, sp).TrimEnd();
                }
            }
            return rawOutId.Trim();
        }

        // 入口：将 WbTableName / TmpZD1 / TmpZD2 的查询行规范化为 ZdOutput（含 VoucherPlan）。
        public static ZdOutput Build(
            object conn, ZdRequest req,
            List<Dictionary<string, object>> wbRows,
            List<Dictionary<string, object>> tmp1Rows,
            List<Dictionary<string, object>> tmp2Rows)
        {
            return ArapZdPlan.Build(conn, req, wbRows, tmp1Rows, tmp2Rows);
        }

        internal static void CheckRowCount(List<Dictionary<string, object>> wbRows)
        {
            if (wbRows == null || wbRows.Count == 0)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎未生成任何凭证分录（金额可能为 0 或配置缺失）");
            }
            if (wbRows.Count < 2 || wbRows.Count > ArapVoucherPlan.MaxEntries)
            {
                throw ArapVoucherDoc.Refuse("凭证分录必须是 2 到 "
                    + ArapVoucherPlan.MaxEntries.ToString(CultureInfo.InvariantCulture)
                    + " 行（实际 " + wbRows.Count.ToString(CultureInfo.InvariantCulture) + " 行）");
            }
        }

        internal static void RequireTempRows(bool wbHasRows, bool tableExists, int rowCount)
        {
            if (wbHasRows && (!tableExists || rowCount <= 0))
            {
                throw new BridgeException(500, "internal", ArapZdEngine.MissingTempText);
            }
        }

        internal static void CheckTempCaps(
            List<Dictionary<string, object>> tmp1Rows, List<Dictionary<string, object>> tmp2Rows)
        {
            if (tmp1Rows != null && tmp1Rows.Count > Tmp1Cap)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎生成的来源明细（TmpZD1）超过 "
                    + Tmp1Cap.ToString(CultureInfo.InvariantCulture) + " 行上限，请拆分批次制单");
            }
            if (tmp2Rows != null && tmp2Rows.Count > ArapVoucherPlan.MaxEntries)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎生成的汇总分录（TmpZD2）超过 "
                    + ArapVoucherPlan.MaxEntries.ToString(CultureInfo.InvariantCulture) + " 行上限，请拆分批次制单");
            }
        }

        internal static bool IsArApControl(string control)
        {
            return string.Equals(control, "AR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(control, "AP", StringComparison.OrdinalIgnoreCase);
        }

        // U8 保存时对 (iLink=3 或 iLink=6) 且 (ccodecontrol='AR' 或 'AP') 的分录行会向往来明细补插 iFlag=3 派生行；
        // 桥暂未在 9P / 9G / 9H / XJ 上实现该补插，命中时在保存前拒绝 409。
        internal static void CheckDerivedRows(ZdOutput output, List<ZdItem> items)
        {
            bool reqMatches = HasDerivedStyle(items);
            for (int i = 0; i < output.BackRows.Count; i++)
            {
                ZdBackRow br = output.BackRows[i];
                if (br.Entry <= 0 || (br.Link != 3 && br.Link != 6))
                {
                    continue;
                }
                if (!reqMatches && !IsDerivedStyle(br.ProcStyle))
                {
                    continue;
                }
                string lineCtl = br.Entry <= output.Lines.Count ? output.Lines[br.Entry - 1].Control : "";
                if (IsArApControl(br.Control) || IsArApControl(lineCtl))
                {
                    throw ArapVoucherDoc.Refuse(DerivedDetailText);
                }
            }
        }

        static bool HasDerivedStyle(List<ZdItem> items)
        {
            if (items == null)
            {
                return false;
            }
            for (int i = 0; i < items.Count; i++)
            {
                if (IsDerivedStyle(items[i].ProcStyle))
                {
                    return true;
                }
            }
            return false;
        }

        static bool IsDerivedStyle(string style)
        {
            return style == "9P" || style == "9G" || style == "9H" || style == "XJ";
        }

        internal static string ResolvePzId(List<Dictionary<string, object>> wbRows)
        {
            string pzId = "";
            for (int i = 0; i < wbRows.Count; i++)
            {
                string one = CoRows.Col(wbRows[i], "coutno_id").Trim();
                if (one.Length == 0)
                {
                    throw ArapVoucherDoc.Refuse("U8 制单引擎未分配外部业务号（coutno_id 为空）");
                }
                if (pzId.Length == 0)
                {
                    pzId = one;
                }
                else if (!string.Equals(pzId, one, StringComparison.Ordinal))
                {
                    throw ArapVoucherDoc.Refuse("U8 制单引擎生成了多个外部业务号（" + pzId + " / " + one + "），不支持一次拆多张凭证");
                }
            }
            return pzId;
        }

        internal static string ResolveOutSign(List<Dictionary<string, object>> wbRows, string fallback)
        {
            string got = CoRows.Col(wbRows[0], "coutsign").Trim();
            return got.Length > 0 ? got : fallback;
        }

        internal static int ResolveAttachments(List<Dictionary<string, object>> wbRows, int itemCount)
        {
            int idoc = CoRows.AsId(CoRows.Col(wbRows[0], "idoc"));
            return idoc > 0 ? idoc : Math.Max(1, itemCount);
        }

        internal static Dictionary<int, string> BuildInidToMerge(List<Dictionary<string, object>> tmp2Rows)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            if (tmp2Rows == null)
            {
                return map;
            }
            for (int i = 0; i < tmp2Rows.Count; i++)
            {
                int inid = CoRows.AsId(CoRows.Col(tmp2Rows[i], "inid"));
                string merge = CoRows.Col(tmp2Rows[i], "m").Trim();
                if (inid > 0 && merge.Length > 0 && !map.ContainsKey(inid))
                {
                    map[inid] = merge;
                }
            }
            return map;
        }

        internal static Dictionary<string, int> BuildMergeToEntry(
            List<Dictionary<string, object>> tmp2Rows, Dictionary<int, int> rawToEntry)
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (tmp2Rows == null)
            {
                return map;
            }
            for (int i = 0; i < tmp2Rows.Count; i++)
            {
                string merge = CoRows.Col(tmp2Rows[i], "m").Trim();
                int rawInId = CoRows.AsId(CoRows.Col(tmp2Rows[i], "inid"));
                int entry;
                if (merge.Length > 0 && rawToEntry.TryGetValue(rawInId, out entry) && !map.ContainsKey(merge))
                {
                    map[merge] = entry;
                }
            }
            return map;
        }

        // 纯函数：按 code 表元数据规范化一行 WbTableName 分录（--selftest 直接覆盖）。
        internal static ZdLineInfo NormalizeLine(
            Dictionary<string, object> row, int entry, int rawInId, string mergeNo, ZdCodeMeta meta, string overrideDigest)
        {
            RequireMeta(meta);
            decimal md = WriteoffSql.Num(CoRows.Col(row, "md"));
            decimal mc = WriteoffSql.Num(CoRows.Col(row, "mc"));
            bool debit = md != 0m;
            GlLine line = new GlLine();
            line.Account = meta.Code;
            line.Debit = debit ? md : 0m;
            line.Credit = debit ? 0m : mc;
            string rawDigest = CoRows.Col(row, "cdigest").Trim();
            line.Digest = !string.IsNullOrEmpty(overrideDigest) ? overrideDigest : (rawDigest.Length > 0 ? rawDigest : "制单");
            NormalizeAux(row, meta, line);
            NormalizeFxAndQty(row, meta, debit, line);
            NormalizeSettle(row, meta, line);
            return BuildInfo(row, entry, rawInId, mergeNo, meta, line);
        }

        static ZdLineInfo BuildInfo(
            Dictionary<string, object> row, int entry, int rawInId, string mergeNo, ZdCodeMeta meta, GlLine line)
        {
            ZdLineInfo info = new ZdLineInfo();
            info.Entry = entry;
            info.RawInId = rawInId;
            info.MergeNo = mergeNo ?? "";
            info.OutSign = CoRows.Col(row, "coutsign").Trim();
            info.OutBillSign = CoRows.Col(row, "coutbillsign").Trim();
            info.OutId = StripOutId(CoRows.Col(row, "coutid"), mergeNo);
            info.OutDate = CoRows.Col(row, "doutdate").Trim();
            info.AccountName = meta.Name;
            info.Control = meta.Control;
            info.Controlled = meta.Control.Length > 0;
            info.CashBank = meta.Bank || meta.Cash;
            info.CashItem = meta.CashItem;
            string op = CoRows.Col(row, "cname").Trim();
            info.Operator = (meta.Cus || meta.Sup) ? (op.Length > 0 ? op : "-") : "";
            info.Line = line;
            return info;
        }

        static void RequireMeta(ZdCodeMeta meta)
        {
            if (meta == null || meta.Code.Length == 0)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎生成的科目不存在");
            }
            if (!meta.End)
            {
                throw ArapVoucherDoc.Refuse("科目 " + meta.Code + " 不是末级科目");
            }
            if (meta.Closed)
            {
                throw ArapVoucherDoc.Refuse("科目 " + meta.Code + " 已封存");
            }
        }

        // U8 行为：按 code 辅助标志保留必填项、清空多余项。
        static void NormalizeAux(Dictionary<string, object> row, ZdCodeMeta meta, GlLine line)
        {
            line.Customer = meta.Cus ? NeedAux(CoRows.Col(row, "ccus_id"), meta.Code, "客户") : "";
            line.Supplier = meta.Sup ? NeedAux(CoRows.Col(row, "csup_id"), meta.Code, "供应商") : "";
            line.Person = meta.Person ? NeedAux(CoRows.Col(row, "cperson_id"), meta.Code, "个人") : "";
            string dept = CoRows.Col(row, "cdept_id").Trim();
            line.Dept = (meta.Dept || meta.Person) ? dept : "";
            if (meta.Dept && line.Dept.Length == 0)
            {
                throw ArapVoucherDoc.Refuse("科目 " + meta.Code + " 核算部门，但分录缺少部门");
            }
            NormalizeItem(row, meta, line);
        }

        static void NormalizeItem(Dictionary<string, object> row, ZdCodeMeta meta, GlLine line)
        {
            if (meta.Item && meta.ItemClass.Length > 0)
            {
                string cls = CoRows.Col(row, "citem_class").Trim();
                line.ItemClass = cls.Length > 0 ? cls : meta.ItemClass;
                line.Item = NeedAux(CoRows.Col(row, "citem_id"), meta.Code, "项目");
                return;
            }
            line.ItemClass = "";
            line.Item = "";
        }

        // 外币列与数量列：AP_ZD 会把外币/汇率带到非外币科目（如坏账准备、资产减值损失类科目），仅在 code.cexch_name 非空时保留。
        static void NormalizeFxAndQty(Dictionary<string, object> row, ZdCodeMeta meta, bool debit, GlLine line)
        {
            if (meta.Currency.Length > 0)
            {
                string cur = CoRows.Col(row, "cur").Trim();
                line.Currency = cur.Length > 0 ? cur : meta.Currency;
                line.Rate = WriteoffSql.Num(CoRows.Col(row, "nfrat"));
                line.Fc = WriteoffSql.Num(CoRows.Col(row, debit ? "md_f" : "mc_f"));
                if (line.Rate <= 0m)
                {
                    throw ArapVoucherDoc.Refuse("外币科目 " + meta.Code + " 缺少有效汇率");
                }
            }
            else
            {
                line.Currency = "";
                line.Rate = 0m;
                line.Fc = 0m;
            }
            line.Qty = meta.Measure.Length > 0 ? WriteoffSql.Num(CoRows.Col(row, debit ? "nd_s" : "nc_s")) : 0m;
        }

        // 结算列：AP_ZD 现结会把 csettle 带到发票收入/税金行（coutbillsign 26/27/01/02），仅在银行/现金/现金流量科目或收付款单（48/49）结算行上保留。
        static void NormalizeSettle(Dictionary<string, object> row, ZdCodeMeta meta, GlLine line)
        {
            string bt = CoRows.Col(row, "coutbillsign").Trim();
            if (meta.Bank || meta.Cash || meta.CashItem || bt == "48" || bt == "49")
            {
                line.Settle = CoRows.Col(row, "csettle").Trim();
                line.DocNo = CoRows.Col(row, "cn_id").Trim();
                line.DocDate = CoRows.Col(row, "dt_date").Trim();
                return;
            }
            line.Settle = "";
            line.DocNo = "";
            line.DocDate = "";
        }

        static string NeedAux(string raw, string code, string label)
        {
            string value = (raw ?? "").Trim();
            if (value.Length == 0)
            {
                throw ArapVoucherDoc.Refuse("科目 " + code + " 核算" + label + "，但分录缺少" + label);
            }
            return value;
        }

        // 纯函数：检查分录借贷平衡且总发生额非 0（允许同方向正负冲抵，如 9P 核销）。
        internal static void CheckBalance(List<ZdLineInfo> lines)
        {
            decimal debit = 0m;
            decimal credit = 0m;
            decimal gross = 0m;
            for (int i = 0; i < lines.Count; i++)
            {
                GlLine l = lines[i].Line;
                debit += l.Debit;
                credit += l.Credit;
                gross += Math.Abs(l.Debit) + Math.Abs(l.Credit);
            }
            if (gross == 0m)
            {
                throw Reasons.State("凭证合计为 0，无需制单", Reasons.ZeroTotal);
            }
            if (debit != credit)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎生成的凭证借贷不平（借 " + ArapVoucherAcct.Text(debit)
                    + "，贷 " + ArapVoucherAcct.Text(credit) + "），请核对单据明细或科目设置");
            }
        }

        internal static List<ZdBackRow> MapBackRows(
            List<Dictionary<string, object>> tmp1Rows, Dictionary<string, int> mergeToEntry)
        {
            List<ZdBackRow> list = new List<ZdBackRow>();
            if (tmp1Rows == null)
            {
                return list;
            }
            for (int i = 0; i < tmp1Rows.Count; i++)
            {
                Dictionary<string, object> r = tmp1Rows[i];
                string merge = CoRows.Col(r, "m").Trim();
                int entry;
                mergeToEntry.TryGetValue(merge, out entry);
                ZdBackRow row = new ZdBackRow();
                row.TableName = CoRows.Col(r, "tbl").Trim();
                row.BillNoId = CoRows.Col(r, "bid").Trim();
                row.ProcStyle = CoRows.Col(r, "ps").Trim();
                row.CancelNo = CoRows.Col(r, "cno").Trim();
                row.OutBillSign = CoRows.Col(r, "bt").Trim();
                row.OutId = StripOutId(CoRows.Col(r, "oid"), merge);
                row.Code = CoRows.Col(r, "ccode").Trim();
                row.Control = CoRows.Col(r, "ctl").Trim();
                row.Link = CoRows.AsId(CoRows.Col(r, "ilink"));
                row.Entry = entry;
                list.Add(row);
            }
            return list;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的凭证重做（arap/voucher/redo）第二部分：没给的收入科目、摘要沿用现在的（ArapVoucherRedoKeep：按存货、按金额、
    // 不核算存货的科目、合并凭证按来源单据号、认不出列进 reset），中断状态的识别（总账客户端录入的凭证不算），补回前的往来分录核对
    // （导入总账的凭证标记分不开，同一凭证键上的总账凭证靠这项核对挡住，不会被补成这张发票的凭证），导入前能否补回（Reproduces）。不连库、不建 COM。
    internal static class ArapVoucherRedoKeepSelfTest
    {
        const string Pz = "AR0000000000012";
        const string Day = "2026-09-30";

        public static void Run()
        {
            CheckByItem();
            CheckByAmount();
            CheckSplit();
            CheckNoItem();
            CheckNoItemFill();
            CheckPooledFill();
            CheckPooledProducts();
            CheckPooledItem();
            CheckMixedFill();
            CheckMerged();
            CheckSameNumber();
            CheckDigests();
            CheckOverrides();
            CheckStripped();
            CheckReceivables();
            CheckReproduces();
        }

        // 一张发票两行不同存货：各自按项目对上现在的科目（含改写过的）；税额行不算收入行。
        static void CheckByItem()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "600101", 0m, 60m, "A", "SV001"),
                Row(3, "600109", 0m, 40m, "B", "SV001"), Row(4, "222101", 0m, 13m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 60m), Line(0, 12, "B", 40m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk item", map.Count == 2 && map[11] == "600101" && map[12] == "600109");
        }

        // 同一存货的两行改到了两个科目（上一次重做改写了其中一行）：按金额分得开就各自沿用；金额、数量都相同的两行可互换，
        // 按表体顺序对分录顺序；金额相同、数量不同分不开就认不出。
        static void CheckByAmount()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "600109", 0m, 60m, "A", "SV001"),
                Row(3, "600101", 0m, 40m, "A", "SV001"), Row(4, "222101", 0m, 13m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 60m), Line(0, 12, "A", 40m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk amount", map.Count == 2 && map[11] == "600109" && map[12] == "600101");
            before[1].Credit = 50m;
            before[2].Credit = 50m;
            lines = new List<RedoLine> { Line(0, 11, "A", 50m), Line(0, 12, "A", 50m) };
            map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk amount twins", map.Count == 2 && map[11] == "600109" && map[12] == "600101");
            lines[1].Qty = 2m;
            Expect("rk amount tie", ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()).Count == 0);
            string[] found = ArapVoucherRedoKeep.Solve(new decimal[] { 30m, 30m, 40m }, new int[] { 0, 1, 2 }, new decimal[] { 60m, 40m },
                new string[] { "X", "Y" });
            Expect("rk solve", found[0] == "X" && found[1] == "X" && found[2] == "Y");
            found = ArapVoucherRedoKeep.Solve(new decimal[] { 30m }, new int[] { 0 }, new decimal[] { 60m }, new string[] { "X" });
            Expect("rk solve none", found[0] == null);
        }

        // 同一存货的两行，一行在核算存货的科目上，另一行被改到不核算存货的科目（行上没有项目）：项目是该存货的收入行只装得下
        // 其中一行，不能把两行都认成那个科目（否则只改摘要的重做会把另一行悄悄挪过去），两行都认不出、进 reset_lines。
        // 没对上存货的收入行合计少于没对上存货的发票行合计时，也不认成那个科目。
        static void CheckSplit()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 169.5m, 0m, "", "SV001"), Row(2, "600101", 0m, 100m, "X", "SV001"),
                Row(3, "605102", 0m, 50m, "", "SV001"), Row(4, "222101", 0m, 19.5m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "X", 100m), Line(0, 12, "X", 50m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            List<int> reset = new List<int>();
            ArapVoucherRedoKeep.Overrides(new Dictionary<int, string>(), map, new List<int[]>(), lines, reset);
            Expect("rk split", map.Count == 0 && reset.Count == 2 && reset.Contains(11) && reset.Contains(12));
            before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "600101", 0m, 70m, "B", "SV001"),
                Row(3, "605102", 0m, 30m, "", "SV001"), Row(4, "222101", 0m, 13m, "", "SV001")
            };
            lines = new List<RedoLine> { Line(0, 11, "A", 60m), Line(0, 12, "B", 40m) };
            Expect("rk loose over", ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()).Count == 0);
        }

        // 科目不核算存货（行上没有项目）：该发票没对上存货的收入行只有一个科目就是它；两个科目认不出。
        static void CheckNoItem()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "605102", 0m, 100m, "", "SV001"),
                Row(3, "222101", 0m, 13m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 60m), Line(0, 12, "B", 40m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk no item", map.Count == 2 && map[11] == "605102" && map[12] == "605102");
            before.Insert(2, Row(3, "605104", 0m, 10m, "", "SV001"));
            before[1].Credit = 90m;
            Expect("rk no item two", ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()).Count == 0);
        }

        // 科目不核算存货、收入行在两个科目上（改写过其中一行）：按金额正好分满就各自沿用；同存货、金额、数量都相同的两行可互换，
        // 按表体顺序对分录顺序；分不满（50+50 对 60+40）、或金额相同数量不同（分法不唯一）认不出，两行都进 reset_lines。
        static void CheckNoItemFill()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "600101", 0m, 50m, "", "SV001"),
                Row(3, "600102", 0m, 50m, "", "SV001"), Row(4, "222101", 0m, 13m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 50m), Line(0, 12, "A", 50m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk fill twins", map.Count == 2 && map[11] == "600101" && map[12] == "600102");
            lines[1].Qty = 2m;
            List<int> reset = new List<int>();
            ArapVoucherRedoKeep.Overrides(new Dictionary<int, string>(), ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()), new List<int[]>(),
                lines, reset);
            Expect("rk fill tie", reset.Count == 2);
            before[1].Credit = 60m;
            before[2].Credit = 40m;
            lines = new List<RedoLine> { Line(0, 11, "A", 40m), Line(0, 12, "B", 60m) };
            map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk fill amounts", map.Count == 2 && map[11] == "600102" && map[12] == "600101");
            lines = new List<RedoLine> { Line(0, 11, "A", 50m), Line(0, 12, "A", 50m) };
            reset = new List<int>();
            ArapVoucherRedoKeep.Overrides(new Dictionary<int, string>(), ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()), new List<int[]>(),
                lines, reset);
            Expect("rk fill none", reset.Count == 2 && reset.Contains(11) && reset.Contains(12));
            before[2].Item = "Z";
            lines = new List<RedoLine> { Line(0, 11, "A", 40m), Line(0, 12, "B", 60m) };
            Expect("rk fill item row", ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()).Count == 0);
        }

        // 不核算存货、合并开：三行不同存货各 50（数量 1），上次重做把第二行改到 T，凭证是 D 100（第一、三行合并）、T 50。
        // 按表体顺序配对是 第一、二行 D、第三行 T，与凭证上的（第二行 T）不同：这三行记成一组，不放进 current_accounts，
        // pooled_accounts 给 [D, D, T]；都不改时按配对沿用（凭证不变），改第二行时第一、三行进 reset，不会把 50 挪到 T。
        static void CheckPooledFill()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 169.5m, 0m, "", "SV001"), Row(2, "600101", 0m, 100m, "", "SV001"),
                Row(3, "600109", 0m, 50m, "", "SV001"), Row(4, "222101", 0m, 19.5m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 50m), Line(0, 12, "B", 50m), Line(0, 13, "C", 50m) };
            RedoCurrent found = ArapVoucherRedoKeep.Find(before, docs, lines, Taxes());
            Expect("rk pooled fill", found.Map.Count == 3 && found.Pooled.Count == 1 && found.Pooled[0].Length == 3
                && ArapVoucherRedoKeep.CurrentView(found.Map, found.Pooled).Count == 0 && PooledText(found) == "11,12,13:600101,600101,600109");
            List<int> reset = new List<int>();
            Dictionary<int, string> merged = ArapVoucherRedoKeep.Overrides(new Dictionary<int, string>(), found.Map, found.Pooled, lines, reset);
            Expect("rk pooled keep", reset.Count == 0 && merged.Count == 3);
            Dictionary<int, string> given = new Dictionary<int, string> { { 12, "600102" } };
            merged = ArapVoucherRedoKeep.Overrides(given, found.Map, found.Pooled, lines, reset);
            Expect("rk pooled given", merged.Count == 1 && merged[12] == "600102" && reset.Count == 2 && reset.Contains(11) && reset.Contains(13));
        }

        // 两行不同存货、金额数量相同、在两个不核算存货的科目上：同样成组。
        static void CheckPooledProducts()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "600101", 0m, 50m, "", "SV001"),
                Row(3, "600109", 0m, 50m, "", "SV001"), Row(4, "222101", 0m, 13m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 50m), Line(0, 12, "B", 50m) };
            RedoCurrent found = ArapVoucherRedoKeep.Find(before, docs, lines, Taxes());
            Expect("rk pooled products", found.Pooled.Count == 1 && ArapVoucherRedoKeep.CurrentView(found.Map, found.Pooled).Count == 0
                && PooledText(found) == "11,12:600101,600109");
        }

        // 同一存货三行各 50 合并成 D 100、T 50（核算存货）：同样成组；改其中一行时其余两行进 reset。同组都在一个科目上不成组。
        static void CheckPooledItem()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 169.5m, 0m, "", "SV001"), Row(2, "600101", 0m, 100m, "X", "SV001"),
                Row(3, "600109", 0m, 50m, "X", "SV001"), Row(4, "222101", 0m, 19.5m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "X", 50m), Line(0, 12, "X", 50m), Line(0, 13, "X", 50m) };
            RedoCurrent found = ArapVoucherRedoKeep.Find(before, docs, lines, Taxes());
            Expect("rk pooled item", found.Map.Count == 3 && PooledText(found) == "11,12,13:600101,600101,600109");
            List<int> reset = new List<int>();
            Dictionary<int, string> given = new Dictionary<int, string> { { 13, "600102" } };
            ArapVoucherRedoKeep.Overrides(given, found.Map, found.Pooled, lines, reset);
            Expect("rk pooled item given", reset.Count == 2 && reset.Contains(11) && reset.Contains(12));
            before[2].Account = "600101";
            found = ArapVoucherRedoKeep.Find(before, docs, lines, Taxes());
            Expect("rk pooled one account", found.Map.Count == 3 && found.Pooled.Count == 0);
            string[] none = ArapVoucherRedoKeep.Solve(new decimal[] { 20m, -10m, 20m }, new int[] { 0, 1, 2 }, new decimal[] { 10m, 20m },
                new string[] { "X", "Y" });
            Expect("rk solve negative", none[0] == null && none[1] == null && none[2] == null);
        }

        // 一张发票里按存货对上的行（核算存货的科目）和存货对不上的行（不核算存货的两个科目）：前者按项目，后者按金额分满。
        static void CheckMixedFill()
        {
            List<VoucherDoc> docs = Docs("SV001");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 169.5m, 0m, "", "SV001"), Row(2, "600101", 0m, 60m, "A", "SV001"),
                Row(3, "605102", 0m, 50m, "", "SV001"), Row(4, "605104", 0m, 40m, "", "SV001"), Row(5, "222101", 0m, 19.5m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 60m), Line(0, 12, "B", 50m), Line(0, 13, "C", 40m) };
            RedoCurrent found = ArapVoucherRedoKeep.Find(before, docs, lines, Taxes());
            Expect("rk mixed fill", found.Map.Count == 3 && found.Pooled.Count == 0 && found.Map[11] == "600101"
                && found.Map[12] == "605102" && found.Map[13] == "605104");
        }

        // 成组的行号和科目：「行号,…:科目,…」（PooledView 的形状）。
        static string PooledText(RedoCurrent found)
        {
            List<string> parts = new List<string>();
            foreach (object one in ArapVoucherRedoKeep.PooledView(found.Map, found.Pooled))
            {
                Dictionary<string, object> pool = (Dictionary<string, object>)one;
                List<string> ids = ((List<object>)pool["lines"]).ConvertAll<string>(
                    delegate(object o) { return Convert.ToString(o, CultureInfo.InvariantCulture); });
                List<string> accounts = ((List<object>)pool["accounts"]).ConvertAll<string>(delegate(object o) { return (string)o; });
                parts.Add(string.Join(",", ids.ToArray()) + ":" + string.Join(",", accounts.ToArray()));
            }
            return string.Join(";", parts.ToArray());
        }

        // 合并的凭证：按来源单据号（含 U8 客户端改过的「单号 分录号」）分到各发票，同一存货在两张发票上各自沿用。
        static void CheckMerged()
        {
            List<VoucherDoc> docs = Docs("SV001", "SV002");
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "1122", 226m, 0m, "", "SV002"),
                Row(3, "600101", 0m, 100m, "A", "SV001"), Row(4, "600109", 0m, 200m, "A", "SV002 4"),
                Row(5, "222101", 0m, 39m, "", "SV001")
            };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 100m), Line(1, 21, "A", 200m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk merged", map.Count == 2 && map[11] == "600101" && map[21] == "600109");
            RedoRow loose = Row(6, "600101", 0m, 1m, "A", "");
            Expect("rk belongs", !ArapVoucherRedoKeep.Belongs(loose, docs, 0) && ArapVoucherRedoKeep.Belongs(loose, Docs("SV001"), 0)
                && ArapVoucherRedoKeep.Belongs(before[3], docs, 1) && !ArapVoucherRedoKeep.Belongs(before[3], docs, 0));
        }

        // 类型 26、27 的两张发票同号合并：分录按来源单据号和类型归属，红字行不认成蓝字发票的科目（进 reset）；
        // 类型相同、单号不同的合并照旧；行上没有类型时只看单号，单号不唯一就不认；类型不进行摘要。
        static void CheckSameNumber()
        {
            List<VoucherDoc> docs = Docs("SV001", "SV001");
            docs[0].VType = "26";
            docs[1].VType = "27";
            List<RedoRow> before = new List<RedoRow>
            {
                Row(1, "600101", 0m, 100m, "", "SV001"), Row(2, "600109", 0m, -30m, "", "SV001")
            };
            before[0].BillType = "26";
            before[1].BillType = "27";
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 100m), Line(1, 21, "A", -30m) };
            Dictionary<int, string> map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            List<int> reset = new List<int>();
            ArapVoucherRedoKeep.Overrides(new Dictionary<int, string>(), map, new List<int[]>(), lines, reset);
            Expect("rk same number", map.Count == 1 && map[11] == "600101" && reset.Count == 1 && reset[0] == 21);
            string hash = ArapVoucherRedoRows.Hash(before, 2);
            before[1].BillType = "";
            Expect("rk untyped", !ArapVoucherRedoKeep.Belongs(before[1], docs, 0) && !ArapVoucherRedoKeep.Belongs(before[1], docs, 1)
                && ArapVoucherRedoKeep.Belongs(before[1], Docs("SV001", "SV002"), 0) && ArapVoucherRedoRows.Hash(before, 2) == hash);
            Expect("rk untyped none", ArapVoucherRedoKeep.Current(before, docs, lines, Taxes()).Count == 0);
            docs = Docs("SV001", "SV002");
            docs[0].VType = "26";
            docs[1].VType = "26";
            before = new List<RedoRow>
            {
                Row(1, "600101", 0m, 100m, "A", "SV001"), Row(2, "600109", 0m, 200m, "A", "SV002")
            };
            before[0].BillType = "26";
            before[1].BillType = "26";
            lines = new List<RedoLine> { Line(0, 11, "A", 100m), Line(1, 21, "A", 200m) };
            map = ArapVoucherRedoKeep.Current(before, docs, lines, Taxes());
            Expect("rk one type", map.Count == 2 && map[11] == "600101" && map[21] == "600109");
        }

        // 没给摘要：每张发票沿用自己往来行的摘要。
        static void CheckDigests()
        {
            List<VoucherDoc> docs = Docs("SV001", "SV002");
            RedoRow a = Row(1, "1122", 113m, 0m, "", "SV001");
            RedoRow b = Row(2, "1122", 226m, 0m, "", "SV002");
            RedoRow c = Row(3, "600101", 0m, 339m, "", "SV001");
            a.Digest = "销售客户甲";
            b.Digest = "销售客户乙";
            c.Digest = "别的";
            List<string> list = ArapVoucherRedoKeep.Digests(new List<RedoRow> { a, b, c }, docs);
            Expect("rk digests", list.Count == 2 && list[0] == "销售客户甲" && list[1] == "销售客户乙");
        }

        // 给的优先、没给的沿用现在的、认不出的进 reset。
        static void CheckOverrides()
        {
            Dictionary<int, string> given = new Dictionary<int, string> { { 11, "600102" } };
            Dictionary<int, string> current = new Dictionary<int, string> { { 11, "600101" }, { 12, "600109" } };
            List<RedoLine> lines = new List<RedoLine> { Line(0, 11, "A", 1m), Line(0, 12, "A", 1m), Line(0, 13, "B", 1m) };
            List<int> reset = new List<int>();
            Dictionary<int, string> merged = ArapVoucherRedoKeep.Overrides(given, current, new List<int[]>(), lines, reset);
            Expect("rk overrides", merged.Count == 2 && merged[11] == "600102" && merged[12] == "600109" && reset.Count == 1 && reset[0] == 13
                && given.Count == 1);
        }

        // 中断状态：导入器改过的行（coutsysname 空、GL 外部业务号、制单标记都在）才算；总账客户端录入的凭证（bvouchAddordele=0、
        // ioutperiod 空）、制单日期不同、来源是 AR、几个期间都不算。导入总账的凭证同样带标记，由 CheckReceivables 的核对挡住。
        static void CheckStripped()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>> { Strip("9", "", "GL0000000004245", "1", "9", Day) };
            rows.Add(Strip("9", "", "GL0000000004245", "1", "9", Day));
            Expect("rk stripped", ArapVoucherRedoFind.IsStripped(rows, Day));
            Expect("rk gl native", !ArapVoucherRedoFind.IsStripped(One(Strip("9", "", "GL0000000000088", "0", "", Day)), Day)
                && !ArapVoucherRedoFind.IsStripped(One(Strip("9", "", "GL0000000000088", "1", "", Day)), Day)
                && !ArapVoucherRedoFind.IsStripped(One(Strip("9", "", "GL0000000000088", "0", "9", Day)), Day));
            Expect("rk stripped other", !ArapVoucherRedoFind.IsStripped(One(Strip("9", "", "GL0000000004245", "1", "9", "2026-09-29")), Day)
                && !ArapVoucherRedoFind.IsStripped(One(Strip("9", "AR", Pz, "1", "9", Day)), Day)
                && !ArapVoucherRedoFind.IsStripped(new List<Dictionary<string, object>>(), Day));
            rows.Add(Strip("10", "", "GL0000000004245", "1", "10", Day));
            Expect("rk stripped periods", !ArapVoucherRedoFind.IsStripped(rows, Day));
        }

        // 补回前的往来分录核对：总账自己做的一张转账凭证（同一凭证键，借 1122 113、客户不同或金额不同）不会被补成这张发票的凭证。
        static void CheckReceivables()
        {
            List<VoucherDoc> docs = new List<VoucherDoc> { Doc("SV001", new string[] { "31" }, new decimal[] { 113m }) };
            List<int> bills = new List<int> { 0, 0, 0 };
            List<RedoRow> rows = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", ""), Row(2, "6001", 0m, 100m, "", ""), Row(3, "2221", 0m, 13m, "", "")
            };
            rows[0].Customer = "C900001";
            Expect("rk receivables ok", ArapVoucherRedoNorm.Receivables(rows, bills, docs) == null);
            rows[0].Customer = "C900002";
            Expect("rk receivables customer", ArapVoucherRedoNorm.Receivables(rows, bills, docs) != null);
            rows[0].Customer = "C900001";
            rows[0].Account = "1221";
            Expect("rk receivables account", ArapVoucherRedoNorm.Receivables(rows, bills, docs) != null);
            rows[0].Account = "1122";
            rows[0].Other = "";
            Expect("rk receivables none", ArapVoucherRedoNorm.Receivables(rows, bills, docs) != null);
            docs = new List<VoucherDoc> { Doc("SV001", new string[] { "31", "32" }, new decimal[] { 100m, 13m }) };
            rows = new List<RedoRow> { Row(1, "1122", 13m, 0m, "", ""), Row(2, "1122", 100m, 0m, "", ""), Row(3, "6001", 0m, 113m, "", "") };
            rows[0].Customer = "C900001";
            rows[1].Customer = "C900001";
            VoucherPlan shell = new VoucherPlan();
            shell.Docs = docs;
            shell.Bills = bills;
            Expect("rk receivables order", ArapVoucherRedoNorm.Paired(shell, rows) != null);
        }

        // 导入前：拼好的分录按补回的算法还原得出同样的归属、通过往来分录核对、还原得出同样的明细对应；往来行的客户不是发票往来
        // 明细上的、往来行没有对应全部明细（零金额明细行）时还原不出。
        static void CheckReproduces()
        {
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.Add(Doc("SV001", new string[] { "31" }, new decimal[] { 113m }));
            plan.Bills = new List<int> { 0, 0, 0 };
            plan.Controlled.Add(1);
            plan.Entries["31"] = 1;
            List<RedoRow> after = new List<RedoRow>
            {
                Row(1, "1122", 113m, 0m, "", "SV001"), Row(2, "6001", 0m, 100m, "", "SV001"), Row(3, "2221", 0m, 13m, "", "SV001")
            };
            // 拼好的分录（FromPlan）不带受控标记：按计划的受控行认往来分录，不改调用方的行。
            after[0].Other = "";
            after[0].Customer = "C900001";
            Expect("rk reproduces", ArapVoucherRedoNorm.Reproduces(plan, after) == null && after[0].Other == "");
            after[0].Customer = "C900002";
            Expect("rk reproduces receivables", ArapVoucherRedoNorm.Reproduces(plan, after) != null);
            after[0].Customer = "C900001";
            plan.Docs[0] = Doc("SV001", new string[] { "31", "32", "33" }, new decimal[] { 113m, 0m, 0m });
            plan.Controlled.Add(2);
            plan.Entries["32"] = 0;
            Expect("rk reproduces lost", ArapVoucherRedoNorm.Reproduces(plan, after) != null);
            plan = new VoucherPlan();
            plan.Docs.Add(Doc("SV001", new string[] { "31" }, new decimal[] { 120m }));
            plan.Bills = new List<int> { 0, 0, 0 };
            Expect("rk reproduces amount", ArapVoucherRedoNorm.Reproduces(plan, after) != null);
        }

        static HashSet<string> Taxes()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "222101" };
        }

        static List<VoucherDoc> Docs(params string[] codes)
        {
            List<VoucherDoc> docs = new List<VoucherDoc>();
            foreach (string code in codes)
            {
                VoucherDoc doc = new VoucherDoc();
                doc.Code = code;
                doc.VType = "26";
                docs.Add(doc);
            }
            return docs;
        }

        // 一张发票，往来明细每行：Auto_ID、金额、科目 1122、客户 C900001。
        static VoucherDoc Doc(string code, string[] aids, decimal[] amounts)
        {
            VoucherDoc doc = Docs(code)[0];
            for (int i = 0; i < aids.Length; i++)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["aid"] = aids[i];
                row["dm"] = amounts[i].ToString(CultureInfo.InvariantCulture);
                row["cCode"] = "1122";
                row["cDwCode"] = "C900001";
                doc.Rows.Add(row);
            }
            return doc;
        }

        static RedoLine Line(int bill, int id, string inv, decimal amount)
        {
            RedoLine line = new RedoLine();
            line.Bill = bill;
            line.Id = id;
            line.Inv = inv;
            line.Amount = amount;
            return line;
        }

        // 1122（应收账款）行是受控科目行，Other 为 AR；其余为空。
        static RedoRow Row(int entry, string account, decimal debit, decimal credit, string item, string bill)
        {
            RedoRow row = new RedoRow();
            row.Entry = entry;
            row.Account = account;
            row.Debit = debit;
            row.Credit = credit;
            row.Item = item;
            row.BillCode = bill;
            row.Other = account == "1122" ? "AR" : "";
            row.OutSys = "AR";
            row.OutNo = Pz;
            return row;
        }

        static Dictionary<string, object> Strip(string period, string sys, string outNo, string addord, string outPeriod, string billDate)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["p"] = period;
            row["sys"] = sys;
            row["outno"] = outNo;
            row["addord"] = addord;
            row["op"] = outPeriod;
            row["obd"] = billDate;
            return row;
        }

        static List<Dictionary<string, object>> One(Dictionary<string, object> row)
        {
            return new List<Dictionary<string, object>> { row };
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}

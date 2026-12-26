using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的到货单、采购退货单、到货拒收单来源回写计划（PuMoves）部分。不连库、不建 COM。
    internal static class PuMovesSelfTest
    {
        public static void Run()
        {
            Rounded();
            Lost();
            Reversed();
            Shared();
            Rejected();
            Untouched();
            Capped();
        }

        // 到货单保存：每行先按账套小数位舍入再合计（数量 2 位、件数 4 位），累计数原有的零头随结果一起舍入。
        static void Rounded()
        {
            List<PuMoves.Cell> cells = Plan("arrival", 2, 4, New(0, 7, 1.111111m, 2.142857m), New(0, 7, 1.005m, 0m));
            Expect("arrival cells", cells.Count == 4);
            Expect("qty rounded per line", Moves(cells, "iArrQTY", 7, 0m, 2.12m) && Moves(cells, "iArrNum", 7, 0m, 2.1429m));
            Expect("total rounded", Moves(cells, "iArrQTY", 7, 5.005m, 7.13m) && Moves(cells, "iArrNum", 7, 0.000033m, 2.1429m));
            cells = Plan("arrival", 2, 4, Line(0, 7, 1.004m, 1.005m, 0.333333m, 0.233333m));
            Expect("edit", Moves(cells, "iArrQTY", 7, 1m, 1.01m) && Moves(cells, "iArrNum", 7, 0.3333m, 0.2333m));
            cells = Plan("arrival", 2, 4, Line(0, 7, 2m, 2m, 0.9m, 0.9m));
            Expect("memo", Moves(cells, "iArrQTY", 7, 6.003m, 6m) && Moves(cells, "iArrNum", 7, 2.600033m, 2.6m));
        }

        // 能按账套小数位表示的数都算进去：小数位 0 时的 1 件、小数位 4 时的 0.0001。
        static void Lost()
        {
            Expect("one unit", Moves(Plan("arrival", 2, 0, New(0, 7, 5m, 1m)), "iArrNum", 7, 0m, 1m));
            Expect("last digit", Moves(Plan("arrival", 2, 4, New(0, 7, 5m, 0.0001m)), "iArrNum", 7, 0m, 0.0001m));
        }

        // 删除整单按 6 位减回，不舍入。
        static void Reversed()
        {
            PuMoves gone = new PuMoves("arrival", new List<PuMoveLine> { Line(0, 7, 1.025m, 0m, 1.666667m, 0m) }, true);
            List<PuMoves.Cell> cells = gone.Plan(2, 4);
            Expect("six back", Moves(cells, "iArrQTY", 7, 1.03m, 0.005m) && Moves(cells, "iArrNum", 7, 1.6667m, 0.000033m));
        }

        // 同一订单行被到货来源和订单来源的退货行引用：每个累计列只有一项，应变数是各行之和；到货单行另算。
        static void Shared()
        {
            List<PuMoves.Cell> cells = Plan("purchase_return", 2, 4, Line(0, 7, -2m, 0m, -1m, 0m), Line(5, 7, -3m, 0m, -1.5m, 0m));
            Expect("return cells", cells.Count == 6);
            Expect("return shared", Moves(cells, "fPoRetQuantity", 7, 5m, 0m) && Moves(cells, "iArrQTY", 7, 5m, 10m)
                && Moves(cells, "fPoRetNum", 7, 2.5m, 0m));
            Expect("return arrival", Moves(cells, "fRetQuantity", 5, 3m, 0m) && Moves(cells, "fRetNum", 5, 1.5m, 0m));
        }

        // 拒收：到货单行和订单行的累计拒收加，订单行累计到货减，都按 6 位；修改、删除反向。
        static void Rejected()
        {
            List<PuMoves.Cell> cells = Plan("arrival_reject", 2, 4, New(5, 7, -1.111111m, -0.333333m));
            Expect("reject new", Moves(cells, "fRefuseQuantity", 5, 0m, 1.111111m) && Moves(cells, "fPoRefuseQuantity", 7, 0m, 1.111111m)
                && Moves(cells, "iArrQTY", 7, 5.005m, 3.893889m) && Moves(cells, "fRefuseNum", 5, 0m, 0.333333m)
                && Moves(cells, "fPoRefuseNum", 7, 0m, 0.333333m) && Moves(cells, "iArrNum", 7, 1.6667m, 1.333367m));
            cells = Plan("arrival_reject", 2, 4, Line(5, 7, -1.111111m, -1.025m, 0m, 0m));
            Expect("reject edit", Moves(cells, "iArrQTY", 7, 3.893889m, 3.98m) && Moves(cells, "fPoRefuseQuantity", 7, 1.111111m, 1.025m));
        }

        // 没有改动的行：累计数不变，零头也不舍入；没有来源的行不核对。上限只看净增加；加锁先到货单行后订单行。
        static void Untouched()
        {
            PuMoveLine kept = Line(5, 7, -1m, 0m, -0.333333m, 0m);
            kept.Touched = false;
            PuMoves moves = new PuMoves("purchase_return", new List<PuMoveLine> { New(6, 3, -2m, 0m), kept, New(0, 0, -9m, 0m) }, false);
            Expect("kept", Moves(moves.Plan(2, 4), "fRetNum", 5, 0.300033m, 0.300033m));
            List<PuMoves.Cell> cells = moves.Plan(2, 4);
            Dictionary<int, decimal> net = PuMoves.Net(cells, true);
            Expect("net", net.Count == 1 && net[6] == -2m && PuMoves.Net(cells, false)[3] == -2m);
            string arr = PuSrcLock.Arrival + ":";
            string po = PuSrcLock.Order + ":";
            Expect("locks", string.Join(",", moves.Locks().Plan().ToArray()) == arr + "5," + arr + "6," + po + "3," + po + "7");
        }

        // 上限按舍入后的回写核对：订单行现值 2，两行各由 1 改 1.005，账套 2 位小数时净增 0.02。
        static void Capped()
        {
            List<PuMoves.Cell> cells = Plan("arrival", 2, 4, Line(1, 7, 1m, 1.005m, 0m, 0m), Line(2, 7, 1m, 1.005m, 0m, 0m));
            Of(cells, "iArrQTY", 7).Before = 2m;
            Expect("rounded net", PuMoves.Net(cells, false)[7] == 0.02m && PuMoves.Net(cells, true).Count == 0);
            // 生单退货：两行各退 1.005（不同到货行、同一订单行），订单行现值 2.01；按回写的 2 位小数净减 2.02，超过可退。
            cells = Plan("purchase_return", 2, 4, New(1, 7, -1.005m, 0m), New(2, 7, -1.005m, 0m));
            Of(cells, "iArrQTY", 7).Before = 2.01m;
            Of(cells, "fRetQuantity", 1).Before = 0m;
            decimal net = PuMoves.Net(cells, false)[7];
            Expect("generate net", net == -2.02m && StockUnits.QtyOver(-net, 2.01m) && PuMoves.Net(cells, true)[1] == -1.01m);
        }

        static List<PuMoves.Cell> Plan(string kind, int qtyDigits, int numDigits, params PuMoveLine[] lines)
        {
            return new PuMoves(kind, new List<PuMoveLine>(lines), false).Plan(qtyDigits, numDigits);
        }

        static bool Moves(List<PuMoves.Cell> cells, string column, int line, decimal before, decimal after)
        {
            PuMoves.Cell cell = Of(cells, column, line);
            cell.Before = before;
            return cell.After() == after;
        }

        static PuMoves.Cell Of(List<PuMoves.Cell> cells, string column, int line)
        {
            List<PuMoves.Cell> hits = cells.FindAll(delegate(PuMoves.Cell cell) { return cell.Col.Name == column && cell.Line == line; });
            Expect("one cell " + column + " " + line, hits.Count == 1);
            return hits[0];
        }

        static PuMoveLine New(int arr, int po, decimal qty, decimal num)
        {
            return Line(arr, po, 0m, qty, 0m, num);
        }

        static PuMoveLine Line(int arr, int po, decimal qtyWas, decimal qtyNow, decimal numWas, decimal numNow)
        {
            PuMoveLine line = new PuMoveLine();
            line.Arr = arr;
            line.Po = po;
            line.QtyWas = qtyWas;
            line.QtyNow = qtyNow;
            line.NumWas = numWas;
            line.NumNow = numNow;
            line.Touched = true;
            return line;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("pu_moves " + name);
            }
        }
    }
}

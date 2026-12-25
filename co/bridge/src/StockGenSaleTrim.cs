using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库生成的第 2 步（StockGenSalePart，同一事务内）：把 MakeOutVouch 生成的出库单改回应出数量。
    // 数量都按出库方向比较（红字取反，OutQty），写回 DOM 时再带上符号。
    // 在同一事务的请求连接上构造可更新 DOM（StockDomLoad.Load，不调另开连接的 USERPCO.Load），
    // 再经 RunIn 调 Update("32") 改数量 / editprop=D 删行，一行都不要的整张 Delete（有货位记录时另经 BinnedDropCheck 核对 InvPositionSum / CurrentStock）；提交前核对发货行 fOutQuantity。
    // 任何失败直接抛出由外层 CoTrans 整笔回滚，无需补偿删除。
    internal static partial class StockGen
    {
        sealed class OutPart
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public int DlId;
            // 1 蓝字（参照发货单），−1 红字（参照退货单）；来源单据类型跟着走（dispatch / sale_return）。
            public int Sign;
            public VoucherKind Src;
            public int Floor;
            public bool Whole;
            public Dictionary<int, decimal[]> Before;
            public Dictionary<int, decimal> Want;
            public List<int> Made;
            // 请求带了批号 / 货位 / 拆行时非空，数量改好之后在同一事务里继续写（StockGenSaleBatchApply）。
            public OutBatch Batch;
            // 请求行列表（含显式 cbdefineN）。
            public OutAsk Ask;
            // 生单表头覆盖（ddate、cmemo、cdefine1–16、chdefine1–99，StockGenSaleHead；单号，StockGenSaleCode）。
            public OutHeadAsk Head;
            // 复制来源发货行扩展自定义项时，目标列类型或长度不兼容而跳过的项。
            public List<Dictionary<string, object>> SkippedExtras = new List<Dictionary<string, object>>();
            // 出库单 → 从发货单带来、改单据前清掉的序列号（StockGenSaleSn）。
            public readonly Dictionary<int, StockSnEditPlan> Serials = new Dictionary<int, StockSnEditPlan>();
            Dictionary<int, decimal> target;
            List<TrimPlan> plans;
            object trimCo;

            // 返回保留下来的出库单 id（升序）。全程在调用方事务里执行，失败直接抛给外层回滚。
            public List<int> SettleIn(object co)
            {
                trimCo = co;
                try
                {
                    LiftSerials(this);
                    List<int> kept = NeedTrim(MadeOf(Ctx.Conn, Made, Sign)) ? TrimIn() : Untrimmed();
                    if (Batch != null)
                    {
                        Batch.ApplyIn(this, kept, co);
                        SaveBins(this, kept, co);
                    }
                    ApplyOutHeadIn(this, kept, co);
                    SettleOutLineExtras(this, kept);
                    SaveSerials(this, kept);
                    return kept;
                }
                finally
                {
                    trimCo = null;
                }
            }

            internal void VerifyTargetAfterHead()
            {
                StockCall.AfterCheck(Ctx, CheckTarget, Label());
            }

            // 不用改数量时：红字另核对来源行 fOutQuantity 正好比生成前多出本次生成的数量（蓝字不加这条检查）。
            List<int> Untrimmed()
            {
                if (Sign < 0)
                {
                    CheckLines(Ctx.Conn, target, "的累计出库数量与生成的出库数量不符");
                }
                return Made;
            }

            // 应出 = min(生成, 请求或剩余)。部分出库时生成不足请求数量就失败；整单的口径见下。
            internal bool NeedTrim(Dictionary<int, decimal> made)
            {
                target = new Dictionary<int, decimal>();
                bool excess = false;
                foreach (KeyValuePair<int, decimal> kv in made)
                {
                    decimal want;
                    Want.TryGetValue(kv.Key, out want);
                    excess = excess || StockUnits.QtyOver(kv.Value, want);
                    target[kv.Key] = kv.Value < want ? kv.Value : want;
                }
                // 蓝字整单照旧接受 U8 生成的数量；红字整单的应出行是预检时算好的有效行，每一行都要达到目标。
                if (Whole && Sign > 0)
                {
                    return excess;
                }
                foreach (KeyValuePair<int, decimal> kv in Want)
                {
                    decimal got;
                    made.TryGetValue(kv.Key, out got);
                    if (StockUnits.QtyOver(kv.Value, got))
                    {
                        throw new BridgeException(409, "u8_rejected",
                            Whole ? "U8 生成的销售出库单不足应出数量" : "U8 生成的销售出库单不足请求数量");
                    }
                }
                return excess;
            }

            List<int> TrimIn()
            {
                plans = new List<TrimPlan>();
                try
                {
                    Dictionary<int, decimal> left = new Dictionary<int, decimal>(target);
                    for (int i = 0; i < Made.Count; i++)
                    {
                        TrimPlan plan = new TrimPlan();
                        plan.Id = Made[i];
                        plans.Add(plan);
                        LoadOne(plan, left);
                    }
                    foreach (decimal rest in left.Values)
                    {
                        if (StockUnits.QtyOver(rest, 0m))
                        {
                            throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单与回读数量不符");
                        }
                    }
                    ApplyTrim();
                    return KeptOf(plans);
                }
                finally
                {
                    ReleasePlans(plans);
                }
            }

            // 事务内 SQL 装载（请求连接），按 left 标记。要改数量的单据有货位记录时不改（实测有货位时缩减数量会被 U8 拒绝），409 回滚。
            void LoadOne(TrimPlan plan, Dictionary<int, decimal> left)
            {
                StockLoaded loaded = new StockLoaded();
                plan.Loaded = loaded;
                StockDomLoad.Load(Ctx.Conn, Kind, plan.Id, loaded);
                if (loaded.Pos == null)
                {
                    loaded.Pos = Rows.NewDom();
                }
                plan.State = Mark(loaded, left);
                if (plan.State == 2 && StockPosGuard.BinnedLines(Ctx.Conn, Kind, plan.Id).Count > 0)
                {
                    throw new BridgeException(409, "u8_rejected", "生成的销售出库单有货位记录，桥暂不支持按数量调整");
                }
            }

            // 同一事务内先改后删（有货位记录的整张删除由 DropIn 经 BinnedDropCheck 核对 InvPositionSum 与 CurrentStock），核对每个发货行 fOutQuantity = 基线 + 应出。
            void ApplyTrim()
            {
                for (int i = 0; i < plans.Count; i++)
                {
                    if (plans[i].State == 2)
                    {
                        UpdateIn(plans[i]);
                    }
                }
                for (int i = 0; i < plans.Count; i++)
                {
                    if (plans[i].State == 0)
                    {
                        DropIn(Ctx, trimCo, Kind, plans[i].Id);
                    }
                }
                StockCall.AfterCheck(Ctx, CheckTarget, Label());
            }

            void UpdateIn(TrimPlan plan)
            {
                object msg = Rows.NewDom();
                try
                {
                    int[] refs;
                    object[] args = StockCall.UpdateArgs(Kind, StockCall.Forms(plan.Loaded.Head, plan.Loaded.Body,
                        plan.Loaded.Pos, Ctx.Conn, msg), out refs);
                    StockCall.RunIn(Ctx, trimCo, StockCall.AtFor("Update", args, refs, null));
                }
                finally
                {
                    ComUtil.Final(msg);
                }
            }

            void CheckTarget(object conn)
            {
                CheckLines(conn, target, "的累计出库数量与请求不符");
            }

            // 每个基线发货行：带符号的 fOutQuantity = 基线 + 方向 × add（没有的行 +0；红字方向为 −1，OutMoved）。
            void CheckLines(object conn, Dictionary<int, decimal> add, string what)
            {
                Dictionary<int, decimal[]> now = OpenLines(conn, DlId, Sign);
                foreach (KeyValuePair<int, decimal[]> kv in Before)
                {
                    decimal plus;
                    add.TryGetValue(kv.Key, out plus);
                    decimal[] cur;
                    if (!now.TryGetValue(kv.Key, out cur) || !OutMoved(cur, kv.Value, plus, Sign))
                    {
                        throw new BridgeException(409, "u8_rejected",
                            Title() + "行 " + kv.Key.ToString(CultureInfo.InvariantCulture) + what);
                    }
                }
            }

            string Label()
            {
                return Title() + " " + DlId.ToString(CultureInfo.InvariantCulture) + " 出库单 " + IdList(Made);
            }

            // 消息里的来源单据名：发货单 / 退货单。
            public string Title()
            {
                return SrcTitle(Sign);
            }

            static List<int> KeptOf(List<TrimPlan> all)
            {
                List<int> kept = new List<int>();
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].State != 0)
                    {
                        kept.Add(all[i].Id);
                    }
                }
                return kept;
            }

            static void ReleasePlans(List<TrimPlan> all)
            {
                for (int i = 0; all != null && i < all.Count; i++)
                {
                    StockLoaded loaded = all[i].Loaded;
                    if (loaded == null)
                    {
                        continue;
                    }
                    ComUtil.Final(loaded.Pos);
                    ComUtil.Final(loaded.Body);
                    ComUtil.Final(loaded.Head);
                }
            }

            // 0：没有保留的行；1：全部保留、数量不变；2：有改动。
            int Mark(StockLoaded loaded, Dictionary<int, decimal> left)
            {
                List<object> heads = DomRows.RowsOf(loaded.Head);
                List<object> rows = DomRows.RowsOf(loaded.Body);
                try
                {
                    List<string> names = DomRows.Schema(loaded.Body);
                    int kept = 0;
                    bool changed = false;
                    for (int i = 0; i < rows.Count; i++)
                    {
                        string mark = MarkRow(loaded.Body, rows[i], left, names);
                        kept += mark == "D" ? 0 : 1;
                        changed = changed || mark.Length > 0;
                    }
                    if (kept == 0 || !changed)
                    {
                        return kept == 0 ? 0 : 1;
                    }
                    if (heads.Count == 0)
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单没有表头");
                    }
                    StockDom.SetCell(loaded.Head, heads[0], "editprop", "M");
                    return 2;
                }
                finally
                {
                    ReleaseAll(heads);
                    ReleaseAll(rows);
                }
            }

            // 同一发货行拆成多行时按顺序分配应出数量。改了数量的行重算辅数量（按换算率）和金额（有单位成本时）。
            string MarkRow(object dom, object row, Dictionary<int, decimal> left, List<string> names)
            {
                int line = CoRows.AsId(DomRows.Get(row, "iDLsID"));
                decimal rest;
                if (!left.TryGetValue(line, out rest) || rest <= 0m)
                {
                    StockDom.SetCell(dom, row, "editprop", "D", names);
                    return "D";
                }
                decimal raw;
                if (!StockUnits.Dec(DomRows.Get(row, "iQuantity"), out raw) || OutQty(raw, Sign) <= 0m)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单行数量无法识别");
                }
                decimal have = OutQty(raw, Sign);
                decimal take = have < rest ? have : rest;
                left[line] = rest - take;
                if (take == have)
                {
                    StockDom.SetCell(dom, row, "editprop", "", names);
                    return "";
                }
                StockUnits.UnitJob job = new StockUnits.UnitJob();
                job.Before = StockUnits.Before(row);
                StockDom.SetCell(dom, row, "iQuantity", StockUnits.Price(OutQty(take, Sign)), names);
                StockDom.SetCell(dom, row, "editprop", "M", names);
                job.QtyName = "iQuantity";
                job.NumName = "iNum";
                job.Force = true;
                job.Schema = names;
                StockUnits.ApplyDom(Ctx.Conn, dom, row, job);
                StockUnits.FixPriceSent(dom, row, false, false, true, names);
                return "M";
            }
        }

        sealed class TrimPlan
        {
            public int Id;
            public StockLoaded Loaded;
            public int State;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库生单的来源分派和登录前校验；多张来源（GenSources）逐张校验。
    internal static partial class StockGen
    {
        // 采购入库生单按来源分派（从 Dispatch.GeneratePu 移来，圈复杂度上限）：来料检验单（StockGenQm）、来料不良品处理单（StockGenRej）、
        // 采购退货单生成红字（StockGenRed）、到货单（本文件），其余参照采购订单（StockGen）。
        internal static ApiResult PurchaseInFrom(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            string source = ctx.Item.Source == null ? "" : ctx.Item.Source.Name ?? "";
            if (source == "qm_incoming_check")
            {
                return PurchaseInQm(ctx, kind, sourceId, head, lines);
            }
            if (source == RejSrc.Incoming.Source)
            {
                return PurchaseInRej(ctx, kind, sourceId, head, lines);
            }
            if (source == "purchase_return")
            {
                return PurchaseInReturn(ctx, kind, sourceId, head, lines);
            }
            if (source == ArrSourceName)
            {
                return PurchaseInArrival(ctx, kind, sourceId, head, lines);
            }
            return PurchaseIn(ctx, kind, sourceId, head, lines);
        }

        // 登录前校验采购入库生单：参照来料检验单（CheckQm）、来料不良品处理单（CheckRej）、参照到货单（CheckArr）；其余来源在登录后校验。
        internal static void CheckGenerateIn(WorkItem item)
        {
            string source = item.Source == null ? "" : item.Source.Name ?? "";
            GenSource[] sources = GenSources.Of(item, item.Id, item.Lines);
            if (source == RejSrc.Incoming.Source)
            {
                CheckRej(item, item.Head, sources);
            }
            else if (source == "qm_incoming_check")
            {
                CheckQm(item, item.Head, sources);
            }
            else if (source == ArrSourceName)
            {
                CheckArr(item, item.Head, sources);
            }
        }

        internal static bool FromArrival(WorkItem item)
        {
            return item != null && item.Type != null && item.Type.Name == "purchase_in"
                && item.Source != null && item.Source.Name == ArrSourceName;
        }

        // 登录前校验：表头见 CheckInHead；普通检验单 1 行，合并检验一个合并来源一行（登录后再核对），只收 source_line_id、quantity、cbatch、cbmemo、cposition。
        internal static void CheckQm(WorkItem item, Dictionary<string, object> head, GenSource[] sources)
        {
            CheckInHead(head);
            GenSources.Each(item, sources, delegate(GenSource one)
            {
                if (one.Lines == null || one.Lines.Length < 1 || one.Lines.Length > MfgReq.CheckLinesMax)
                {
                    throw BridgeException.BadField("lines", "参照来料检验单的表体须为 1 到 "
                        + MfgReq.CheckLinesMax.ToString(CultureInfo.InvariantCulture) + " 行");
                }
                for (int i = 0; i < one.Lines.Length; i++)
                {
                    CheckQmLine(one.Lines[i], i);
                }
            });
        }

        static void CheckQmLine(object raw, int index)
        {
            try
            {
                Dictionary<string, object> line = MfgReq.LineOf(raw, true, StockLotDates.ReceivedKey);
                MfgReq.LineId(line);
                MfgReq.LineQty(line);
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Index(ex, "lines", index);
            }
        }

        // 登录前校验：表头同参照采购订单的白名单，单据日期 yyyy-MM-dd；每张到货单的表体行数以内
        // （重复、数量由 Json.OneGenerate 核过）；必须能定出唯一的仓库。
        internal static void CheckArr(WorkItem item, Dictionary<string, object> head, GenSource[] sources)
        {
            Dictionary<string, object> map = head ?? new Dictionary<string, object>();
            CheckKeys(map, true);
            string date = Text(map, "ddate");
            DateTime day;
            if (date.Length > 0 && !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.ddate", "单据日期必须是 yyyy-MM-dd");
            }
            GenSources.Each(item, sources, delegate(GenSource one) { CheckArrLines(one.Lines); });
            OneWarehouse(item, map, sources);
        }

        static void CheckArrLines(object[] lines)
        {
            if (lines != null && lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(0));
            }
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    throw FieldPath.Index(BridgeException.BadField("", "表体行不是对象"), "lines", i);
                }
                try
                {
                    CheckBlueKeys(line);
                    PuPriceOverride.Check(line, true);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 一张采购入库单只有一个仓库：表头 cwhcode 优先，否则取各行的 cwhcode；所有来源行上给的必须与之相同。
        internal static string OneWarehouse(WorkItem item, Dictionary<string, object> head, GenSource[] sources)
        {
            string wh = head == null ? "" : Text(head, "cwhcode");
            GenSources.Each(item, sources, delegate(GenSource one) { wh = LineWarehouse(wh, one.Lines); });
            if (wh.Length == 0)
            {
                throw BridgeException.BadField("head.cwhcode", "必须指定仓库");
            }
            return wh;
        }

        static string LineWarehouse(string wh, object[] lines)
        {
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                string own = line == null ? "" : Text(line, "cwhcode");
                if (own.Length == 0)
                {
                    continue;
                }
                if (wh.Length == 0)
                {
                    wh = own;
                }
                else if (!string.Equals(wh, own, StringComparison.OrdinalIgnoreCase))
                {
                    throw FieldPath.Index(BridgeException.BadField("cwhcode", "一张采购入库单只能有一个仓库"), "lines", i);
                }
            }
            return wh;
        }
    }
}

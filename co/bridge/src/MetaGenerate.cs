using System;
using System.Collections.Generic;

namespace U8Co
{
    // vouchers/generate 按（目标类型, 来源类型）的可写字段，与 Dispatch.GenerateOf / GeneratePu 的分派一致。
    // 表体一律必带 source_line_id、quantity（Json.OneGenerate），这两个列在 line_control 里；销售出库的表体可以不带。
    internal static class MetaGenerate
    {
        internal static Dictionary<string, object> Of(string target, string source)
        {
            // 红字销售发票参照退货单：lines 可省，另收表头 chdefineN 与表体 cbdefineN（SaleGen.RedInvoice）。
            if (target == "sale_invoice" && source == SaleReturn.KindName)
            {
                return SaleGen.MetaRedReturnInvoice();
            }
            // 红冲蓝字销售发票：lines 可省，另收表头 chdefineN、表体 cbdefineN 和 isum（SaleGen.BlueRedInvoice）。
            if (target == "sale_invoice" && source == SaleGen.BlueSourceName)
            {
                return SaleGen.MetaRedInvoice();
            }
            Dictionary<string, object> spec = Sales(target, source);
            if (spec == null)
            {
                spec = Supply(target, source);
            }
            if (spec == null)
            {
                spec = Quality(target);
            }
            if (spec == null)
            {
                spec = Stock(target);
            }
            if (spec == null)
            {
                spec = MetaWritable.Spec(null, null, 0, 0, new string[0]);
                spec["required"] = MetaWritable.Required(new string[0], new string[0]);
            }
            return spec;
        }

        // 调拨单参照调拨申请单（StockGenTr）：表头不收仓库，表体只收 source_line_id、quantity、cbmemo。
        // 领料申请单参照生产订单（MfgGen.CheckAppRequest）：表头字段同材料出库但都可省，表体不收货位。
        static Dictionary<string, object> Stock(string target)
        {
            if (target == "transfer")
            {
                return Make(StockGen.TrHeadKey, StockGen.TrLineKey, LineCap.MaxLines, None());
            }
            // 采购订单参照请购单（PuAppGen）：表头同新增，表体不收存货和自由项。
            if (target == "purchase_order")
            {
                return Make(delegate(string low) { return PuFields.Allowed(low, true); }, PuAppGen.LineKey, LineCap.MaxLines,
                    new string[] { "cvencode" });
            }
            if (target == MaterialApp.KindName)
            {
                return Make(MfgReq.HeadKey,
                    MetaFields.RowCheck(delegate(Dictionary<string, object> row) { MfgReq.LineOf(row, false); }), LineCap.MaxLines, None());
            }
            return null;
        }

        // SaleGen：发货单表体带自由项，销售发票不带；销售出库表头不收，表体可选按行部分生成（StockGen.SaleOutLines）。
        static Dictionary<string, object> Sales(string target, string source)
        {
            if (target == "dispatch")
            {
                return Make(
                    delegate(string low) { return SaleGen.MetaDispatch(low, true); },
                    delegate(string low) { return SaleGen.MetaDispatch(low, false); }, LineCap.MaxLines, None());
            }
            if (target == "sale_invoice")
            {
                return Make(
                    delegate(string low) { return SaleGen.MetaInvoice(low, true); },
                    delegate(string low) { return SaleGen.MetaInvoice(low, false); }, LineCap.MaxLines, None());
            }
            // 退货单参照蓝字发货单（SaleGen.CheckReturn）：表体不带自由项。
            if (target == "sale_return")
            {
                return Make(
                    delegate(string low) { return SaleGen.MetaReturn(low, true); },
                    delegate(string low) { return SaleGen.MetaReturn(low, false); }, LineCap.MaxLines, None());
            }
            // 销售订单参照报价单（SaleGenQuote）：lines 可选（0..LineCap.MaxLines 行），不带 lines 按各行可订货数量整单生成。
            if (target == "sale_order")
            {
                Dictionary<string, object> quote = MetaWritable.Spec(
                    delegate(string low) { return SaleGen.MetaQuote(low, true); },
                    delegate(string low) { return SaleGen.MetaQuote(low, false); }, 0, LineCap.MaxLines, MetaWritable.Control());
                quote["required"] = MetaWritable.Required(new string[0], new string[0]);
                return quote;
            }
            return target == "sale_out" ? SaleOut(source) : null;
        }

        static Dictionary<string, object> SaleOut(string source)
        {
            // 销售出库（StockGen.SaleOutLines）：表头收 ddate、cmemo、cdefine1–16、chdefine1–99（StockGenSaleHead），参照发货单另收 ccode（StockGenSaleCode）；
            // lines 可选（0..LineCap.MaxLines 行，收 source_line_id、quantity，另收 cbatch、cposition、dmadedate、dvdate 与表体扩展自定义项 cbdefine1–99，同一发货行可按批号 / 货位拆成多行），不带 lines 整张发货单生成。
            Dictionary<string, object> spec = MetaWritable.Spec(
                delegate(string low) { return StockGen.MetaSaleOutHead(low, source == SaleReturn.KindName); },
                delegate(string low) { return low == "cwhcode" || low == "cbatch" || low == "cposition" || low == "dmadedate" || low == "dvdate"
                    || SalePins.LineEditExtra("sale_out", low); },
                0, LineCap.MaxLines, MetaWritable.Control());
            spec["required"] = MetaWritable.Required(new string[0], new string[0]);
            return spec;
        }

        // 采购入库（StockGen、StockGenQm）、采购发票（PuInvReq）、到货单（PuArr）、材料出库 / 产成品入库（MfgReq）。
        static Dictionary<string, object> Supply(string target, string source)
        {
            // 参照来料检验单的采购入库、材料出库、产成品入库表体另收货位 cposition（MfgReq.LineOf 的 pos）。
            Func<string, bool> posLine = MetaFields.RowCheck(delegate(Dictionary<string, object> row) { MfgReq.LineOf(row, true); });
            Func<string, bool> puLine = MetaFields.RowCheck(delegate(Dictionary<string, object> row) { PuInvReq.RedLineOf(row); });
            if (target == "purchase_in")
            {
                return PurchaseIn(source, posLine);
            }
            if (target == "purchase_invoice")
            {
                return PurchaseInvoice(source);
            }
            // 采购结算单参照采购发票：表头只收 settle_date，没有表体（PuSettleReq）。
            if (target == PuSettleRead.KindName)
            {
                return PuSettleReq.Meta();
            }
            if (target == "arrival")
            {
                return Make(PuArr.GenHeadKey, delegate(string low) { return PuInvReq.GenLineKey(low, true); }, LineCap.MaxLines, None());
            }
            // 采购退货单（PuRet）：两种来源规则相同，表头只收 PuArr.MetaHeadKeys。
            if (target == "purchase_return" || target == PuRet.RejectKind)
            {
                return Make(MetaFields.InList(PuArr.MetaHeadKeys()), puLine, LineCap.MaxLines, None());
            }
            // 生产订单参照销售订单（MoGenReq）：表头 mo_type 必填，表体另收 dept_code。
            if (target == "production_order")
            {
                return Make(MetaFields.InList(MoGenReq.HeadNames()), MetaFields.InList(MoGenReq.LineNames()),
                    MoGenReq.LinesMax, MoGenReq.RequiredHead);
            }
            return Produce(target, source, posLine);
        }

        // 材料出库、产成品入库（MfgReq）。
        static Dictionary<string, object> Produce(string target, string source, Func<string, bool> posLine)
        {
            // 材料出库参照限额领料单（LimitIssueReq）：不收表头。
            if (target == "material_out" && source == StockLimit.KindName)
            {
                return Make(null, LimitIssueReq.LineKey, LineCap.MaxLines, None());
            }
            if (target == "material_out" || target == "product_in")
            {
                return Mfg(target, source, posLine);
            }
            return null;
        }

        // 采购发票（PuInvReq）：参照采购订单时表头另收 red。
        static Dictionary<string, object> PurchaseInvoice(string source)
        {
            Dictionary<string, object> spec = Make(
                delegate(string low) { return PuInvReq.HeadKey(low, false); },
                delegate(string low) { return PuInvReq.GenLineKey(low, false); },
                LineCap.MaxLines, new string[] { "cpbvcode" });
            if (source == PuInvReq.PoSource)
            {
                StockCo.RedMeta(spec);
            }
            return spec;
        }

        // 材料出库、产成品入库（MfgReq）：行数上限按每张来源；可退回的来源表头另收 red，可补料的另收 biscomplement，参照生产订单的材料出库行另收替代料 cinvcode、free1–free10，材料出库行另收 dmadedate、dvdate（MfgReq.MoreKeys）。
        static Dictionary<string, object> Mfg(string target, string source, Func<string, bool> posLine)
        {
            Predicate<string> more = MfgReq.MoreKeys(target, source);
            Dictionary<string, object> spec = Make(MfgReq.HeadKey,
                delegate(string low) { return (more != null && more(low)) || posLine(low); },
                MfgReq.MaxLines(target, source), new string[] { "cwhcode", "crdcode" });
            if (MfgReq.AllowsRed(target, source))
            {
                StockCo.RedMeta(spec);
            }
            if (MfgReq.AllowsSupplement(target, source))
            {
                StockCo.ControlMeta(spec, MfgReq.SupplementKey);
            }
            return spec;
        }

        // 采购入库：参照来料检验单表体 1 到 MfgReq.CheckLinesLimit() 行（合并检验一个来源一行）、参照来料不良品处理单 1 到 LineCap.MaxLines 行（两者另收货位和收货时录入的批次日期）；参照到货单字段同参照采购订单，lines 可省（整单按剩余），
        // 仓库取表头或各行一致的 cwhcode（StockGenArr）；参照采购退货单的红字入库（StockGenRed）与参照采购订单同一套字段。
        static Dictionary<string, object> PurchaseIn(string source, Func<string, bool> posLine)
        {
            // posLine 对不认识的键抛错，另收的键要先判断。
            Func<string, bool> qmLine = delegate(string low) { return StockLotDates.ReceivedKey(low) || posLine(low); };
            if (source == "qm_incoming_check")
            {
                return Make(StockGen.MetaHeadKey, qmLine, MfgReq.CheckLinesLimit(), Warehouse());
            }
            if (source == RejSrc.Incoming.Source)
            {
                return Make(StockGen.MetaHeadKey, qmLine, LineCap.MaxLines, Warehouse());
            }
            if (source == StockGen.ArrSourceName)
            {
                Dictionary<string, object> arr = MetaWritable.Spec(StockGen.MetaHeadKey, StockGen.MetaBlueLineKey, 0, LineCap.MaxLines,
                    MetaWritable.Control());
                arr["required"] = MetaWritable.Required(None(), MetaWritable.Control());
                return arr;
            }
            Func<string, bool> line = source == "purchase_return" ? new Func<string, bool>(StockGen.MetaLineKey) : StockGen.MetaBlueLineKey;
            return Make(StockGen.MetaHeadKey, line, LineCap.MaxLines, Warehouse());
        }

        // 质量单据（QmReq）：报检单表体 1 到 200 行，检验单恰好 1 行（表头必输项看账套的单据模板，这里不列）；检验单表头 items 是数组
        // （每项 cchkitemcode、cchkguidecode、ccheckvalue、ctargetqjug），meta 里只列出字段名 items。
        static Dictionary<string, object> Quality(string target)
        {
            QmSpec spec = QmSpec.Find(target);
            // 不良品处理单（QmRejReq）：表体 1 到 200 行，每行必须有处理方式、不良原因。
            if (spec == null && QmRejSpec.Find(target) != null)
            {
                Dictionary<string, object> rej = MetaWritable.Spec(QmRejReq.HeadKey, QmRejReq.LineKey, 1, QmRejReq.LinesMax,
                    MetaWritable.Control());
                List<string> need = new List<string>(MetaWritable.Control());
                need.Add("cscrapdiscode");
                need.Add("creasoncode");
                rej["required"] = MetaWritable.Required(None(), need.ToArray());
                return rej;
            }
            // 其他检验单参照其他报检单：请求规则同来料检验单（QmReq，替身 QmOthSpec.CheckAsk）。
            if (spec == null && target == QmOthSpec.CheckKind)
            {
                spec = QmOthSpec.CheckAsk;
            }
            if (spec == null)
            {
                return null;
            }
            return Make(delegate(string low) { return QmReq.HeadKey(spec, low); },
                delegate(string low) { return QmReq.LineKey(spec, low); }, spec.Inspect ? LineCap.MaxLines : 1, None());
        }

        static Dictionary<string, object> Make(Func<string, bool> head, Func<string, bool> line, int linesMax, string[] required)
        {
            Dictionary<string, object> spec = MetaWritable.Spec(head, line, 1, linesMax, MetaWritable.Control());
            spec["required"] = MetaWritable.Required(required, MetaWritable.Control());
            return spec;
        }

        static string[] Warehouse()
        {
            return new string[] { "cwhcode" };
        }

        static string[] None()
        {
            return new string[0];
        }
    }
}

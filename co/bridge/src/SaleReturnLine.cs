using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 退货单的红字 DOM。实测：自己拼的红字行（拷原发货行或订单参照行、挂 isosid）U8 Save 报
    // 「第1行存货…退货数量不能大于应发货数量!」；VT 10 的 GetNegaVouchData 做出的红字行不挂订单行，
    // 表体 autoid / autoid2 / dlid 是原发货单的主键，数量是原行的全数（负）。
    internal static partial class SaleGen
    {
        // 实测（XE 跟踪）：挂上 isosid / csocode / cordercode / iorderrowno 后 U8 回写订单行 fretquantity、iFHQuantity。
        // false 时不挂订单行（同 GetNegaVouchData 的原样），此时不核对订单行回写。
        static readonly bool RetLinkSo = true;
        // 实测保存成功的 DOM 上这三列写 0（原行的累计不能带到新行）。
        static readonly string[] RetLineZero = new string[] { "iretquantity", "fretqtywkp", "fretqtyykp" };
        // 系统戳记（SaStamp.Names）不在这里：新建的公共一步 SoSave.Stamp 统一清。
        static readonly string[] RetHeadClear = new string[] {
            "ufts", "cverifier", "dverifydate", "ccloser", "dhclosedate", "sbvid", "csbvcode", "iprintcount",
            "ccurrentauditor", "iverifystate", "ireturncount", "cchanger", "cchangememo", "caccounter",
            "csysbarcode", "outid", "iflowid", "cflowname"
        };
        // 原单主键、时间戳和各种累计（出库、开票、退货、签收、质检、收款）。
        static readonly string[] RetLineClear = new string[] {
            "autoid", "autoid2", "idlsid", "dlid", "ufts", "corufts", "cbsysbarcode", "cbarcode", "body_outid",
            "isettlequantity", "isettlenum", "foutquantity", "foutnum", "iretquantity", "fsumsignquantity",
            "fsumsignnum", "fensettlequan", "fensettlesum", "fretqtywkp", "fretqtyykp", "fretsum", "fretykpsum",
            "iqaquantity", "iqanum", "cconfirmer", "dconfirmdate", "isaleoutid", "icoridlsid", "fxjquantity",
            "fretqtywkp", "fretqtyykp",
            "fxjnum", "imoneysum", "iexchsum", "fsumpaymoney", "cscloser", "dsclosedate", "dsclosesystime"
        };
        static readonly string[] RetSoLink = new string[] { "isosid", "csocode", "cordercode", "iorderrowno" };
        // 按数量比例缩放的列（原行全数 → 本次退货数）。未覆盖：funsign* 是否由 U8 自己重算。
        static readonly string[] RetScaled = new string[] {
            "inum", "imoney", "itax", "isum", "inatmoney", "inattax", "inatsum", "idiscount", "inatdiscount",
            "funsignquantity", "funsignnum"
        };
        // 原行主键可能出现在这些列上，按顺序找。
        static readonly string[] RetOrigKeys = new string[] { "autoid2", "idlsid", "autoid" };

        static void NegaDoms(WorkContext ctx, object co, object[] doms, int sourceId)
        {
            object[] args = new object[] { "05", doms[0], doms[1], sourceId, "", true };
            object ret = ComUtil.CallRef(co, "GetNegaVouchData", args, new int[] { 0, 1, 2, 3, 4, 5 });
            CoRows.Swap(doms, 0, args[1]);
            CoRows.Swap(doms, 1, args[2]);
            string err = Values.Text(args[4]).Trim();
            CoRows.Note(ctx.Item, "GetNegaVouchData " + Values.Text(ret) + " " + err);
            if (!Values.Flag(ret))
            {
                throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 没有生成红字发货单");
            }
            if (DomRows.RowsOf(doms[0]).Count < 1)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有生成红字发货单");
            }
        }

        // 只留请求的行（按原发货行主键）；同一发货行请求多行时复制模板行。
        static void FillReturnLines(RetJob job, object co, object[] doms)
        {
            List<RetLine> order = KeepRequested(doms[1], job.Lines);
            for (int i = 0; i < order.Count; i++)
            {
                FillReturnLine(job, co, doms, order[i], i);
            }
        }

        // 返回值与表体行一一对应。
        static List<RetLine> KeepRequested(object body, List<RetLine> lines)
        {
            Dictionary<int, List<RetLine>> want = BySource(lines);
            List<RetLine> order = new List<RetLine>();
            List<object> kept = new List<object>();
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                List<RetLine> group = MatchLine(rows[i], want);
                if (group == null || order.Contains(group[0]))
                {
                    DomRows.RemoveRow(rows[i]);
                    continue;
                }
                order.Add(group[0]);
                kept.Add(rows[i]);
            }
            if (order.Count != want.Count)
            {
                throw new BridgeException(409, "u8_rejected", "U8 生成的红字发货单缺少请求的发货行");
            }
            CopyRepeated(body, kept, want, order);
            return order;
        }

        static Dictionary<int, List<RetLine>> BySource(List<RetLine> lines)
        {
            Dictionary<int, List<RetLine>> map = new Dictionary<int, List<RetLine>>();
            for (int i = 0; i < lines.Count; i++)
            {
                List<RetLine> group;
                if (!map.TryGetValue(lines[i].LineId, out group))
                {
                    group = new List<RetLine>();
                    map[lines[i].LineId] = group;
                }
                group.Add(lines[i]);
            }
            return map;
        }

        // 必须在改写模板行之前复制。
        static void CopyRepeated(object body, List<object> kept, Dictionary<int, List<RetLine>> want, List<RetLine> order)
        {
            for (int i = 0; i < kept.Count; i++)
            {
                List<RetLine> group = want[order[i].LineId];
                for (int k = 1; k < group.Count; k++)
                {
                    DomRows.CopyInto(body, DomRows.AddRow(body), kept[i], "");
                    order.Add(group[k]);
                }
            }
        }

        static int OrigLineIdOf(object row)
        {
            for (int k = 0; k < RetOrigKeys.Length; k++)
            {
                int id = CoRows.AsId(DomRows.Get(row, RetOrigKeys[k]));
                if (id > 0)
                {
                    return id;
                }
            }
            return 0;
        }

        static List<RetLine> MatchLine(object row, Dictionary<int, List<RetLine>> want)
        {
            for (int k = 0; k < RetOrigKeys.Length; k++)
            {
                List<RetLine> group;
                if (want.TryGetValue(CoRows.AsId(DomRows.Get(row, RetOrigKeys[k])), out group))
                {
                    return group;
                }
            }
            return null;
        }

        // 从来源蓝字发货单的 GetNegaVouchData 红字模板 DOM 中提取指定原发货行并追加到 doms[1]（退货单修改 op=add 用）。
        internal static int AppendNegaReturnRow(WorkContext ctx, object co, object[] doms, int origDocId, int origLineId)
        {
            object[] nega = new object[2];
            try
            {
                nega[0] = Rows.NewDom();
                nega[1] = Rows.NewDom();
                NegaDoms(ctx, co, nega, origDocId);
                object srcRow = FindNegaRow(nega[1], origLineId);
                if (srcRow == null)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 生成的红字发货单缺少请求的发货行");
                }
                object dst = DomRows.AddRow(doms[1]);
                int at = DomRows.RowsOf(doms[1]).Count - 1;
                DomRows.CopyInto(doms[1], dst, srcRow, "");
                return at;
            }
            finally
            {
                ComUtil.Final(nega[1]);
                ComUtil.Final(nega[0]);
            }
        }

        static object FindNegaRow(object negaBody, int origLineId)
        {
            List<object> rows = DomRows.RowsOf(negaBody);
            for (int i = 0; i < rows.Count; i++)
            {
                if (OrigLineIdOf(rows[i]) == origLineId)
                {
                    return rows[i];
                }
            }
            return null;
        }

        static void FillReturnLine(RetJob job, object co, object[] doms, RetLine line, int index)
        {
            List<string> schema = DomRows.Schema(doms[1]);
            object row = At(doms[1], index);
            PrepareReturnRow(job.Ctx, co, doms, row, line.Qty, schema);
            row = At(doms[1], index);
            ApplyFields(doms[1], row, line.Fields, false);
            PinReturnLine(job, doms[1], row, line, index);
        }

        // 退货行构造的唯一属主（退货单生单与修改 op=add 共用）：清原单累计 / 关联、三列置 0、按数量取负缩放、BodyCheck。
        internal static void PrepareReturnRow(WorkContext ctx, object co, object[] doms, object row, decimal absQty, List<string> schema)
        {
            ClearAttrs(doms[1], row, RetLineClear, schema);
            ClearAttrs(doms[1], row, RetSoLink, schema);
            for (int i = 0; i < RetLineZero.Length; i++)
            {
                DomRows.Set(doms[1], row, RetLineZero[i], "0", schema);
            }
            ScaleNega(doms[1], row, absQty, schema);
            SaleTaxFlag.Keep(ctx, doms[1], row, schema);
            SaleCalc.RecalcScaled(ctx, co, doms, row);
        }

        internal sealed class RetLinkPin
        {
            internal int OrigLineId;
            internal string OrigCode;
            internal int SoLine;
            internal string SoCode;
            internal string SoRow;
            internal int RowNo;
        }

        // 退货行挂原发货行与订单行的唯一属主（退货单生单与修改 op=add 共用）：
        // icorid = 原 iDLsID、ccorcode = 原单号，挂订单时 isosid / csocode / cordercode / iorderrowno，写行号与 editprop=A。
        internal static void PinReturnLink(object body, object row, RetLinkPin spec, List<string> schema)
        {
            DomRows.Set(body, row, "icorid", Id(spec.OrigLineId), schema);
            if (!string.IsNullOrEmpty(spec.OrigCode))
            {
                DomRows.Set(body, row, "ccorcode", spec.OrigCode, schema);
            }
            if (RetLinkSo && spec.SoLine > 0)
            {
                DomRows.Set(body, row, "isosid", Id(spec.SoLine), schema);
                PinSoText(body, row, "csocode", spec.SoCode, schema);
                PinSoText(body, row, "cordercode", spec.SoCode, schema);
                PinSoText(body, row, "iorderrowno", spec.SoRow, schema);
            }
            DomRows.Set(body, row, "irowno", spec.RowNo.ToString(CultureInfo.InvariantCulture), schema);
            DomRows.Set(body, row, "editprop", "A", schema);
        }

        static void ClearAttrs(object dom, object row, string[] names, List<string> schema)
        {
            for (int i = 0; i < names.Length; i++)
            {
                DomRows.Set(dom, row, names[i], null, schema);
            }
        }

        // 原行全数（GetNegaVouchData 为负，原蓝字行则为正）→ 本次 −qty：
        // ratio = -qty / full（负源为正比例，正源为负比例），金额、件数、未签收数同号转负（数量 6 位、金额 2 位）。
        // 霰弹豁免：退货单参照发货单，来源行正负都可能，比例带符号，件数按来源行同比例；退货单参照销售订单走 SaleGen.Scale，按换算率重算件数；改单（ScaleTo）比例取绝对值。
        static void ScaleNega(object body, object row, decimal qty, List<string> schema)
        {
            decimal full = Dec(DomRows.Get(row, "iquantity"));
            DomRows.Set(body, row, "iquantity", QtyText(-qty), schema);
            if (full == 0m)
            {
                return;
            }
            decimal ratio = -qty / full;
            for (int i = 0; i < RetScaled.Length; i++)
            {
                decimal value;
                if (!TryDec(DomRows.Get(row, RetScaled[i]), out value))
                {
                    continue;
                }
                int places = RetScaled[i].StartsWith("i", StringComparison.Ordinal) && RetScaled[i] != "inum" ? 2 : 6;
                decimal scaled = Math.Round(value * ratio, places, MidpointRounding.AwayFromZero);
                DomRows.Set(body, row, RetScaled[i], scaled.ToString(places == 2 ? "0.00" : "0.######",
                    CultureInfo.InvariantCulture), schema);
            }
        }

        // 退货单生单表体挂接：先挂退货申请行，再委托给唯一属主 PinReturnLink。
        static void PinReturnLine(RetJob job, object body, object row, RetLine line, int index)
        {
            List<string> schema = DomRows.Schema(body);
            // 参照退货申请单时挂 irtnappid / crtnappcode（SaleGenApplyRet.cs）。
            PinApply(body, row, line, schema);
            RetLinkPin pin = new RetLinkPin();
            pin.OrigLineId = line.LineId;
            pin.OrigCode = job.DlCode;
            pin.SoLine = line.SoLine;
            pin.SoCode = line.SoCode;
            pin.SoRow = line.SoRow;
            pin.RowNo = index + 1;
            PinReturnLink(body, row, pin, schema);
        }

        static bool Linked(RetLine line)
        {
            return RetLinkSo && line.SoLine > 0;
        }

        static void PinSoText(object body, object row, string name, string value, List<string> schema)
        {
            if (value != null && value.Length > 0)
            {
                DomRows.Set(body, row, name, value, schema);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改时改单号（保持原号）：未审核的销售出库单表头 ccode、发货单表头 cdlcode、未复核的蓝字销售发票表头 csbvcode。删掉旧单据、重新生成之后，
    // 调用方把新单据的单号改回旧单号（同 U8 客户端里手工改单号）。只有这三类在 vouchers/update 收；
    // 参照发货单生成销售出库单时表头也收 ccode（StockGenSaleCode，生成之后同一事务里走同样的步骤）。新增、其他生单、变更照旧拒绝。
    // 调用 U8 之前：该单据的编号规则（VoucherNumber，卡片 0303 / 01，专用发票 07、普通发票 13）允许手工改动（完全手工编号，或「手工改动，重号时自动重取」），
    // 否则 409 code_auto_only；该单号没有被同表别的单据占用（单号列没有唯一索引，事务里带 UPDLOCK, HOLDLOCK 再查一次），
    // 否则 409 code_taken（销售发票的单号按发票类型唯一，另有往来明细等条件，见 CodeKeepInvoice）。请求的单号等于现在的单号时什么都不查、不改。
    // 写进 DOM：表头单号列；系统条码（表头 csysbarcode、表体 cbsysbarcode）里以「|」分隔、等于旧单号的那一段换成新单号，
    // 改了条码的行 editprop 标 M。提交之前回读：单号、条码与请求一致，单号仍只有本单一张，不符回滚 409（CodeKeepCheck）。
    // 实测与未实测的见 docs/u8-notes.md「改单号」。
    internal static partial class CodeKeep
    {
        internal const int MaxLength = 30;
        const string Bar = "csysbarcode";
        const string LineBar = "cbsysbarcode";
        const int BarCodeAt = 3;
        const string RuleSql = "select convert(varchar(5), isnull(bAllowHandWork,0)) as hand,"
            + " convert(varchar(5), isnull(bRepeatReDo,0)) as redo from VoucherNumber where CardNumber=?";

        // 类型、单号字段（小写）、编号规则卡片（销售发票按发票类型在 Peek 里定）、表体行主键列、标题。SQL 见 CodeKeepCheck。
        static readonly string[][] Specs = new string[][]
        {
            new string[] { "sale_out", "ccode", "0303", "AutoID", "销售出库单" },
            new string[] { "dispatch", "cdlcode", "01", "iDLsID", "发货单" },
            new string[] { "sale_invoice", "csbvcode", InvoiceCard26, "AutoID", "销售发票" }
        };

        static string[] SpecOf(VoucherKind kind)
        {
            string name = kind == null ? "" : kind.Name;
            for (int i = 0; i < Specs.Length; i++)
            {
                if (Specs[i][0] == name)
                {
                    return Specs[i];
                }
            }
            return null;
        }

        // 该类型修改时收的单号字段（小写）；不收时 null。
        internal static string FieldOf(VoucherKind kind)
        {
            string[] spec = SpecOf(kind);
            return spec == null ? null : spec[1];
        }

        internal static bool Is(VoucherKind kind, string key)
        {
            string field = FieldOf(kind);
            return field != null && key != null && string.Equals(key.Trim(), field, StringComparison.OrdinalIgnoreCase);
        }

        internal static string[] MetaNames()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < Specs.Length; i++)
            {
                names.Add(Specs[i][1]);
            }
            return names.ToArray();
        }

        // 从表头拆出单号字段：rest 是去掉它的副本（原表头不动）。没有时返回 null，rest 等于原表头。
        // 值必须是字符串，去首尾空白后 1 到 30 个字符，不含空白、控制字符和「|」（条码的分隔符）；不分大小写重复的键 400。
        internal static CodeKeepAsk Take(VoucherKind kind, int id, Dictionary<string, object> head,
            out Dictionary<string, object> rest)
        {
            rest = head;
            string field = FieldOf(kind);
            if (field == null || head == null)
            {
                return null;
            }
            CodeKeepAsk ask = null;
            Dictionary<string, object> left = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in head)
            {
                if (!Is(kind, pair.Key))
                {
                    left[pair.Key] = pair.Value;
                    continue;
                }
                string path = FieldPath.Join(FieldPath.Side(true), field);
                if (ask != null)
                {
                    throw BridgeException.BadField(path, "字段重复 " + pair.Key);
                }
                ask = NewAsk(kind, id, Clean(pair.Value, path));
            }
            if (ask != null)
            {
                rest = left;
            }
            return ask;
        }

        static CodeKeepAsk NewAsk(VoucherKind kind, int id, string code)
        {
            CodeKeepAsk ask = new CodeKeepAsk();
            ask.Kind = kind;
            ask.Id = id;
            ask.Code = code;
            ask.Spec = SpecOf(kind);
            ask.Card = ask.Spec[2];
            return ask;
        }

        internal static string Clean(object value, string path)
        {
            string text = value as string;
            if (text == null)
            {
                throw BridgeException.BadField(path, "单号必须是字符串");
            }
            string code = text.Trim();
            if (code.Length == 0 || code.Length > MaxLength)
            {
                throw BridgeException.BadField(path, "单号必须是 1 到 30 个字符");
            }
            for (int i = 0; i < code.Length; i++)
            {
                if (char.IsWhiteSpace(code[i]) || char.IsControl(code[i]) || code[i] == '|')
                {
                    throw BridgeException.BadField(path, "单号不能含空白、控制字符或「|」");
                }
            }
            return code;
        }

        // 读现在的单号和表头条码；与请求相同时标 Same（之后各步都跳过）。在单据闸门之前调用，好让「同号、别的都不改」直接回读。
        internal static void Peek(object conn, CodeKeepAsk ask)
        {
            if (ask == null || ask.Old != null)
            {
                return;
            }
            Dictionary<string, object> now = Rows.One(conn, Sql(ask, CurrentSql), new object[] { ask.Id });
            if (now == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            ask.Old = CoRows.Col(now, "code");
            ask.BarNow = CoRows.Col(now, "bar");
            ReadInvoice(ask, now);
            ask.Same = string.Equals(ask.Old, ask.Code, StringComparison.Ordinal);
        }

        // 请求只给了与现在相同的单号、别的都不改：不调用 U8，直接回读（已审核的单据同样 200）。
        internal static bool NoOp(CodeKeepAsk ask, bool other)
        {
            return ask != null && ask.Same && !other;
        }

        // 登录之后、调用 U8 之前，单据闸门（未审核等）之后调用：编号规则、占用、流水号是否已取过，再算出改后的条码。
        internal static void Gate(object conn, CodeKeepAsk ask)
        {
            if (ask == null)
            {
                return;
            }
            Peek(conn, ask);
            if (ask.Same)
            {
                return;
            }
            RefuseInvoice(conn, ask, false);
            RequireManual(conn, ask);
            RefuseTaken(conn, ask, TakenSql);
            RefuseOrphans(conn, ask);
            RefuseUnissued(conn, ask);
            ask.HeadBar = Swap(ask.BarNow, ask.Old, ask.Code);
            ReadLineBars(conn, ask);
        }

        // 编号规则：bAllowHandWork=1 完全手工编号，否则 bRepeatReDo=1 手工改动、重号时自动重取；两者都为 0 是完全自动。
        static void RequireManual(object conn, CodeKeepAsk ask)
        {
            Dictionary<string, object> rule = Rows.One(conn, RuleSql, new object[] { ask.Card });
            if (rule == null)
            {
                throw new BridgeException(409, "code_auto_only", "未能读取" + ask.Spec[4] + "的编号规则，不能指定单号");
            }
            if (!Manual(CoRows.Col(rule, "hand"), CoRows.Col(rule, "redo")))
            {
                throw new BridgeException(409, "code_auto_only", ask.Spec[4] + "的编号规则为完全自动编号，不能指定单号")
                    .WithField(FieldPath.Join(FieldPath.Side(true), ask.Spec[1]));
            }
        }

        internal static bool Manual(string hand, string redo)
        {
            return Values.Flag(hand) || Values.Flag(redo);
        }

        static void RefuseTaken(object conn, CodeKeepAsk ask, int which)
        {
            string other = Rows.Scalar(conn, Sql(ask, which), new object[] { ask.Code, ask.Id });
            if (other != null)
            {
                throw Taken(ask, "单号已被别的单据使用：");
            }
            RefuseArTaken(conn, ask, which == LockSql);
        }

        static BridgeException Taken(CodeKeepAsk ask, string text)
        {
            return new BridgeException(409, "code_taken", ask.Spec[4] + text + ask.Code)
                .WithField(FieldPath.Join(FieldPath.Side(true), ask.Spec[1]));
        }

        // 事务里、调用 U8 之前：带 UPDLOCK, HOLDLOCK 再查一次占用（销售出库单没有唯一索引，锁住该单号的范围），
        // 再记下编号历史（VoucherHistory）和各行的数量、金额、成本、批号、货位，提交前核对没变（CodeKeepSerial）。
        internal static void Lock(object conn, CodeKeepAsk ask)
        {
            if (!Active(ask))
            {
                return;
            }
            HoldInvoice(conn, ask);
            RefuseInvoice(conn, ask, true);
            RefuseTaken(conn, ask, LockSql);
            ask.History = HistoryText(conn, ask.Card);
            ask.Snap = Snapshot(conn, ask);
        }

        // 新单直接用给定单号保存（没有旧单号），保存前在事务里调用：编号规则、占用、流水号，并锁住该单号的范围。
        internal static void ForNew(object conn, CodeKeepAsk ask)
        {
            if (ask == null)
            {
                return;
            }
            ask.Old = "";
            ask.BarNow = "";
            Gate(conn, ask);
            Lock(conn, ask);
        }

        // 新单保存后：单号被占用时 U8 自己另取一个号，与给定的不同就是没保住。
        internal static void RequireSaved(CodeKeepAsk ask, string saved)
        {
            if (ask != null && !string.Equals(saved, ask.Code, StringComparison.Ordinal))
            {
                throw Taken(ask, "单号没有保住，U8 保存成了 " + saved + "，要求的是 ");
            }
        }

        internal static bool Active(CodeKeepAsk ask)
        {
            return ask != null && !ask.Same;
        }

        // 条码的单号段（按「|」分隔的第四段：表头「||st32|单号」、表体「||st32|单号|行号」）等于旧单号时换成新单号，前缀和行号不动。
        // 没有这一段（含条码为空）或不等于旧单号时 null：不改、不核对。
        internal static string Swap(string bar, string old, string code)
        {
            if (string.IsNullOrEmpty(bar) || string.IsNullOrEmpty(old))
            {
                return null;
            }
            string[] parts = bar.Split('|');
            if (parts.Length <= BarCodeAt || !string.Equals(parts[BarCodeAt], old, StringComparison.Ordinal))
            {
                return null;
            }
            parts[BarCodeAt] = code;
            return string.Join("|", parts);
        }
    }

    // 一次改单号：Old 是改之前的单号；HeadBar、LineBars 是改之后应有的系统条码（null / 不在表里的行不核对）。
    internal sealed class CodeKeepAsk
    {
        public VoucherKind Kind;
        public int Id;
        public string Code;
        public string Old;
        public bool Same;
        public string[] Spec;
        // 编号规则卡片；销售发票的发票类型（26 / 27）、是否红字、是否现结（只有销售发票读）。
        public string Card;
        public string InvoiceType;
        public bool Red;
        public bool Paid;
        public string HeadBar;
        // 改之前的表头条码；Lock 时的编号历史和各行快照；CodeKeep 标成 M 的行（只改条码的行）。
        public string BarNow;
        public string History;
        public Dictionary<string, string> Snap;
        public HashSet<string> Marked = new HashSet<string>(StringComparer.Ordinal);
        public Dictionary<string, string> LineBars = new Dictionary<string, string>(StringComparer.Ordinal);
    }
}

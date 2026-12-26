using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>写入控制页的虚构数据。</summary>
    public sealed partial class Sample
    {
        const string TypeNames = "gl=总账;archives=基础档案;arap=应收应付处理;notes=应收应付票据;openings=期初;periods=月末结账;ia=存货核算;fa_card=固定资产卡片;ap_bill=应付单;ap_payment=付款单;"
            + "ap_refund=供应商退款单;ar_bill=应收单;ar_receipt=收款单;ar_refund=客户退款单;arrival=到货单;arrival_reject=到货拒收单;assembly=组装单;bom=物料清单;"
            + "dispatch=发货单;disassembly=拆卸单;material_app=领料申请单;material_out=材料出库单;other_in=其他入库单;other_out=其他出库单;position_adjust=货位调整单;"
            + "product_in=产成品入库单;production_order=生产订单;purchase_in=采购入库单;purchase_invoice=采购发票;purchase_order=采购订单;"
            + "purchase_requisition=请购单;purchase_return=采购退货单;purchase_settle=采购结算单;qm_incoming_check=来料检验单;qm_incoming_inspect=来料报检单;"
            + "qm_incoming_reject=来料不良品处理单;qm_other_check=其他检验单;qm_other_inspect=其他报检单;qm_product_check=产品检验单;qm_product_inspect=产品报检单;"
            + "qm_product_reject=产品不良品处理单;sale_invoice=销售发票;sale_order=销售订单;sale_out=销售出库单;sale_quote=销售报价单;sale_return=退货单;"
            + "sale_return_apply=退货申请单;scrap_disposal=不合格品处理单;scrap_record=不合格品记录单;shape_change=形态转换单;stock_check=盘点单;"
            + "stock_opening=库存期初结存单;transfer=调拨单;transfer_request=调拨申请单;vendor_price_adjust=供应商存货调价单";

        const string OpNames = "create=新增;update=修改;delete=删除;verify=审核;unverify=弃审;close=关闭;open=打开;generate=生单;lock=锁定;unlock=解锁;workflow=审批流操作;"
            + "writeoff=核销;voucher=制单;post=记账;process=应收应付处理;other=其他操作（取消、作废、签字等）;customer_person=客户专管业务员;customer_fields=客户字段;"
            + "customer_address=客户收货地址修改;customer_address_add=客户收货地址新增;customer_address_delete=客户收货地址删除;"
            + "customer_invoice_company_add=开票单位新增;customer_invoice_company_delete=开票单位删除;customer_invoice_company=开票单位设置;"
            + "head_fix=表头修正;so_defines=订单表头自定义项;position_clear=取消货位;copy=复制凭证;person_salesperson=人员业务员设置;person_operator=人员对应操作员;"
            + "change=变更;cash_flow=现金流量录入;fa_change=固定资产变动单;compact=凭证整理;options=总账选项修改;estimate_cost=暂估成本录入;tax_fix=发票税额拆分修正;"
            + "writeoff_cancel=取消核销;voucher_redo=凭证重做;voucher_delete=取消制单";

        // 类型（空格分隔）:操作；与命令返回的目录一致。
        const string TypeOps = "gl:create update delete verify unverify voucher post other copy cash_flow compact options;"
            + "archives:create update delete customer_person customer_fields customer_address customer_address_add customer_address_delete customer_invoice_company_add customer_invoice_company_delete customer_invoice_company person_salesperson person_operator;"
            + "arap:writeoff voucher process other writeoff_cancel voucher_redo voucher_delete;"
            + "notes:create delete process;"
            + "openings:create delete verify unverify post other;"
            + "periods:close open;"
            + "ia:close open voucher post other estimate_cost;"
            + "fa_card:create update delete fa_change;"
            + "ap_bill ap_payment ap_refund ar_bill ar_receipt ar_refund assembly bom disassembly position_adjust qm_other_inspect scrap_disposal scrap_record shape_change stock_check stock_opening vendor_price_adjust:create update delete verify unverify;"
            + "arrival purchase_order:create update delete verify unverify close open generate change;"
            + "arrival_reject qm_other_check:update delete verify unverify generate;"
            + "dispatch:create update delete verify unverify close open generate head_fix change;"
            + "material_app production_order purchase_return sale_return:create update delete verify unverify close open generate;"
            + "material_out product_in purchase_in sale_out:create update delete verify unverify generate position_clear;"
            + "other_in other_out:create update delete verify unverify position_clear;"
            + "purchase_invoice transfer:create update delete verify unverify generate;"
            + "purchase_requisition sale_quote sale_return_apply transfer_request:create update delete verify unverify close open;"
            + "purchase_settle:create delete generate;"
            + "qm_incoming_check qm_product_check:update delete generate workflow;"
            + "qm_incoming_inspect qm_product_inspect:delete unverify generate;"
            + "qm_incoming_reject qm_product_reject:update delete verify unverify generate workflow;"
            + "sale_invoice:create update delete verify unverify generate tax_fix;"
            + "sale_order:create update delete verify unverify close open generate lock unlock so_defines change";

        const string Granted = "sale_order:create,update,verify,unverify,so_defines;dispatch:create,update,verify,unverify,delete,generate,close,open;"
            + "sale_return:create,verify;sale_out:create,verify;purchase_in:create,verify;ar_receipt:*;ap_payment:create,update,verify;gl:create,copy;qm_incoming_check:workflow";

        public PolicyState Policy = PolicyState.On;
        public bool PausedAll;
        public bool PausedSome;
        public bool LongNumbers;

        PolicyView IPolicyCommands.Show()
        {
            Check();
            PolicyView view = new PolicyView
            {
                State = Policy, Document = PolicyDocument.Open, ReadOnly = LongNumbers, HasPrevious = Policy != PolicyState.Off, WindowOpen = true, FrozenAll = PausedAll,
                Error = Policy == PolicyState.Invalid ? "write-policy.json 第 12 行：无法识别的键 opss。" : null
            };
            if (PausedAll || PausedSome)
            {
                view.FreezeReason = "月末结账";
            }
            if (PausedSome)
            {
                view.FrozenAccounts = new string[] { "801" };
            }
            Names(TypeNames, view.Types);
            Names(OpNames, view.Ops);
            foreach (string group in TypeOps.Split(';'))
            {
                string[] parts = group.Split(':');
                foreach (string type in parts[0].Split(' '))
                {
                    view.TypeOps[type] = parts[1].Split(' ');
                }
            }
            if (Empty)
            {
                return view;
            }
            view.Windows.Add(new PolicyWindow { Days = "1-6", Start = "08:00", End = "20:00" });
            PolicyAccount first = new PolicyAccount
            {
                Account = "801", Frozen = PausedAll || PausedSome, UsedToday = 126, Limits = new PolicyLimits { PerDay = 500, Amount = 500000 }, DenyOperators = new string[] { "op002" }
            };
            foreach (string rule in Granted.Split(';'))
            {
                foreach (string op in rule.Split(':')[1].Split(','))
                {
                    first.Allow.Add(new Grant(rule.Split(':')[0], op));
                }
            }
            view.Accounts.Add(first);
            view.Accounts.Add(new PolicyAccount { Account = "802", ReadOnly = true, UsedToday = 0, Frozen = PausedAll });
            PolicyAccount open = new PolicyAccount { Account = "998", UsedToday = 8, Frozen = PausedAll };
            open.Allow.Add(new Grant(Grant.Any, Grant.Any));
            view.Accounts.Add(open);
            return view;
        }

        static void Names(string text, List<Named> target)
        {
            foreach (string item in text.Split(';'))
            {
                target.Add(new Named(item.Split('=')[0], item.Split('=')[1]));
            }
        }

        public string Previous()
        {
            Check();
            return PolicyDocument.Open;
        }

        IList<PolicyChange> IPolicyCommands.Check(string document)
        {
            Check();
            return new PolicyChange[]
            {
                new PolicyChange("801.add.sale_invoice.create", true, "账套 801 新放行：销售发票（新增）"),
                new PolicyChange("801.add.sale_invoice.verify", true, "账套 801 新放行：销售发票（审核）"),
                new PolicyChange("801.add.sale_return.unverify", true, "账套 801 新放行：退货单（弃审）"),
                new PolicyChange("801.remove.gl.copy", false, "账套 801 不再放行：总账（复制凭证）"),
                new PolicyChange("801.quota.writesPerDay", true, "账套 801 每天写入次数上限由 500 改为 800"),
                new PolicyChange("801.quota.maxAmount", false, "账套 801 单张金额上限由 500,000 改为 200,000")
            };
        }

        public void Save(string document, string revision, IList<string> confirmed)
        {
            Check();
        }

        public void Undo(string revision, IList<string> confirmed)
        {
            Check();
        }

        public void Pause(IList<string> accounts, string reason)
        {
            Check();
            PausedAll = accounts == null;
        }

        public void Resume()
        {
            Check();
            PausedAll = false;
            PausedSome = false;
        }
    }
}

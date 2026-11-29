using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的结转凭证 DTO 晚绑定部分（GlFxDto.Fill / Has、GlPnlNet.Dated）：用仿 U8 VoucherDto / VoucherDetailDto 的
    // 假类型（可空数值、DateTime、基类上的属性、没有 dbill_date 的分录），不加载 U8 组件。由 GlPnlSelfTest 调用。
    internal static class GlFxDtoSelfTest
    {
        public static void Run()
        {
            CheckFill(false);
            CheckFill(true);
            CheckDated();
            CheckMissing();
        }

        // 抄表头默认值、id 置空、_status=Insert；分录 inid 重排为 1..n；手工编号时 ino_id 用桥给的号。
        static void CheckFill(bool manual)
        {
            FakeVoucher dto = Voucher();
            GlFxDto.Fill(new GlNet("自检："), dto, Defaults(), manual, 31);
            FakeDetail first = (FakeDetail)dto.details[0];
            FakeBareDetail second = (FakeBareDetail)dto.details[1];
            string name = manual ? "manual" : "auto";
            Expect("fill head " + name, All(dto.isignseq == 3, dto.csign == "转", dto.iperiod == 9, dto.iyear == 2026,
                dto.cbill == "张三", dto.csigntext == "转账凭证", dto.dbill_date == new DateTime(2026, 9, 15)));
            Expect("fill no " + name, dto.ino_id == (manual ? 31 : 198));
            Expect("fill status " + name, All(dto.id == null, dto._status == "Insert"));
            Expect("fill lines " + name, All(first.inid == 1, second.inid == 2, first._status == "Insert", second._status == "Insert"));
        }

        // 凭证日期：表头和带 dbill_date 的分录改成 yyyy-MM-dd 转成的 DateTime；没有这个属性的分录不动。
        static void CheckDated()
        {
            FakeVoucher dto = Voucher();
            GlPnlNet.Dated(dto, "2026-09-30");
            FakeDetail first = (FakeDetail)dto.details[0];
            Expect("dated", All(dto.dbill_date == new DateTime(2026, 9, 30), first.dbill_date == new DateTime(2026, 9, 30)));
            Expect("has", All(GlFxDto.Has(dto, "id"), GlFxDto.Has(dto, "dbill_date"), !GlFxDto.Has(dto.details[1], "dbill_date"),
                !GlFxDto.Has(dto, "nothing")));
        }

        static void CheckMissing()
        {
            int status = 0;
            try
            {
                GlFxDto.Set(new GlNet("自检："), new FakeBareDetail(), "dbill_date", "2026-09-30");
            }
            catch (BridgeException ex)
            {
                status = ex.Status;
            }
            Expect("missing", status == 503);
        }

        static FakeVoucher Voucher()
        {
            FakeVoucher dto = new FakeVoucher();
            dto.id = "x1";
            dto._status = "Unchanged";
            dto.ino_id = 7;
            dto.dbill_date = new DateTime(2026, 9, 1);
            FakeDetail first = new FakeDetail();
            first.inid = 5;
            first.dbill_date = new DateTime(2026, 9, 1);
            FakeBareDetail second = new FakeBareDetail();
            second.inid = 9;
            dto.details.Add(first);
            dto.details.Add(second);
            return dto;
        }

        static FakeVoucher Defaults()
        {
            FakeVoucher def = new FakeVoucher();
            def.isignseq = 3;
            def.csign = "转";
            def.ino_id = 198;
            def.iperiod = 9;
            def.iyear = 2026;
            def.dbill_date = new DateTime(2026, 9, 15);
            def.cbill = "张三";
            def.csigntext = "转账凭证";
            return def;
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glfxdto " + name);
            }
        }
    }

    // 假 DTO：id、_status 在基类上（GlFxDto.Prop 从派生类往基类找）；属性类型仿 U8（可空数值、DateTime）。
    internal class FakeDtoBase
    {
        public string id { get; set; }
        public string _status { get; set; }
    }

    internal sealed class FakeVoucher : FakeDtoBase
    {
        public FakeVoucher()
        {
            details = new List<object>();
        }

        public int? isignseq { get; set; }
        public string csign { get; set; }
        public int? ino_id { get; set; }
        public byte? iperiod { get; set; }
        public short? iyear { get; set; }
        public DateTime? dbill_date { get; set; }
        public string cbill { get; set; }
        public string csigntext { get; set; }
        public List<object> details { get; set; }
    }

    internal sealed class FakeDetail : FakeDtoBase
    {
        public short? inid { get; set; }
        public DateTime dbill_date { get; set; }
    }

    internal sealed class FakeBareDetail : FakeDtoBase
    {
        public short? inid { get; set; }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的缺省凭证类别（GlSign.Pick）与凭证编号锁（GlLocks）部分。不连库。
    internal static class GlSignSelfTest
    {
        public static void Run()
        {
            CheckPick();
            CheckLocks();
        }

        static void CheckPick()
        {
            List<string> three = new List<string>(new string[] { "收", "付", "转" });
            List<string> one = new List<string>(new string[] { "记" });
            List<string> five = new List<string>(new string[] { "现收", "现付", "银收", "银付", "转账" });
            Expect("preferred", GlSign.Pick(three, "", "收") == "收" && GlSign.Pick(three, "", "转") == "转");
            Expect("only one", GlSign.Pick(one, "", "收") == "记");
            Expect("last used first", GlSign.Pick(five, "", "转账", "转") == "转账");
            Expect("skip blank", GlSign.Pick(three, "", "", "转") == "转");
            Expect("asked", GlSign.Pick(five, "银收", "转") == "银收");
            string message = Refusal(five, "");
            Expect("ambiguous", message.Contains("sign") && message.Contains("现收、现付、银收、银付、转账"));
            Expect("asked unknown", Refusal(three, "记").Contains("凭证类别 记 不存在或是调整期凭证类别"));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row("转", "0"));
            rows.Add(Row("调", "1"));
            Expect("usable rows", string.Join("|", GlSign.Usable(rows).ToArray()) == "转");
            Expect("none usable", Refusal(new List<string>(), "").Length > 0);
        }

        static Dictionary<string, object> Row(string sign, string adjust)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["csign"] = sign;
            row["adj"] = adjust;
            return row;
        }

        static string Refusal(List<string> usable, string asked)
        {
            try
            {
                GlSign.Pick(usable, asked, "转");
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 && ex.Code == "state_mismatch" ? ex.Message : "";
            }
        }

        // 不同类别的新增之间、新增与生成凭证的写入之间都因同一把键互斥。
        static void CheckLocks()
        {
            string[] first = DocLocks.DocKeys(Create("银收"));
            string[] second = DocLocks.DocKeys(Create("转账"));
            DocLocks locks = new DocLocks();
            locks.Hold(first);
            Expect("create any sign", !locks.Free(second));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = 2026;
            body["period"] = 9;
            Expect("create and transfer", !locks.Free(GlTransferReq.LockKeys(body)));
            Expect("create and compact", !locks.Free(GlCompactReq.LockKeys(body, "2026")));
            locks.Release(first);
            Expect("released", locks.Free(second));
            Expect("voucher key", GlLocks.Voucher("2026", 9, " 转 ", 3) == "gl:2026:9:转:3");
        }

        static WorkItem Create(string sign)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["sign"] = sign;
            WorkItem item = new WorkItem();
            item.Path = Requests.GlRoot + "create";
            item.Date = "2026-09-30";
            item.Body = new Dictionary<string, object>();
            item.Body["head"] = head;
            return item;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gl sign " + name);
            }
        }
    }
}

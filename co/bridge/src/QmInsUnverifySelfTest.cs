using System;

namespace U8Co
{
    // --selftest 的报检单单独弃审部分（来料、产品）：类型登记、预演模式、写规则与功能 id、登录前的 action 校验；
    // 报检单不开放修改。不连库、不建 COM。
    internal static class QmInsUnverifySelfTest
    {
        public static void Run()
        {
            CheckWiring(QmInsUnverify.ProductKind, "QM02020107");
            CheckWiring(QmInsUnverify.IncomingKind, "QM02010107");
            CheckPreLogin(QmInsUnverify.ProductKind, QmInsUnverify.OnlyUnverify);
            CheckPreLogin(QmInsUnverify.IncomingKind, QmVerify.NoInspectVerify);
        }

        static void CheckWiring(string name, string auth)
        {
            VoucherKind k = Kinds.Find(name);
            True("ins unverify kind " + name, k != null && k.Verifiable && k.VerifySub == QmCo.LoginSub
                && QmInsUnverify.Handles(k));
            True("ins no update " + name, !k.Updatable && !QmEditReq.Handles(k)
                && PermRegistry.ForKey("write:" + name + ":update") == null);
            Expect("ins verify dry " + name, "validate", DryRunModes.Lookup("vouchers/verify", name, "unverify", ""));
            True("ins rules " + name, PermRegistry.ForKey("write:" + name + ":unverify") != null
                && PermRegistry.ForKey("write:" + name + ":verify") == null);
            Expect("ins unverify auth " + name, auth, QmSpec.Find(name).UnverifyAuth);
        }

        // 报检单 vouchers/verify 只收 unverify（登录前）；别的路由不管。
        static void CheckPreLogin(string name, string refusal)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find(name);
            item.Action = "unverify";
            QmInsUnverify.PreLogin(item, "/u8co/v1/vouchers/verify");
            item.Action = "verify";
            QmInsUnverify.PreLogin(item, "/u8co/v1/vouchers/delete");
            try
            {
                QmInsUnverify.PreLogin(item, "/u8co/v1/vouchers/verify");
            }
            catch (BridgeException ex)
            {
                True("ins prelogin verify " + name, ex.Status == 400 && ex.Field == "action" && ex.Message == refusal);
                return;
            }
            throw new InvalidOperationException("ins prelogin verify " + name + ": no error");
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }

        static void Expect(string name, string want, string got)
        {
            if (!string.Equals(want, got, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(name + ": " + got);
            }
        }
    }
}

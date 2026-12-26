using System;

namespace U8Co
{
    // --selftest 的密钥文件访问掩码判定（FileAcl.ReadReachable）部分。不读文件。
    internal static class FileAclSelfTest
    {
        public static void Run()
        {
            Expect("read data", FileAcl.ReadReachable(0x1));
            Expect("read control", FileAcl.ReadReachable(0x20000));
            Expect("generic read", FileAcl.ReadReachable(unchecked((int)0x80000000)));
            Expect("generic all", FileAcl.ReadReachable(0x10000000));
            Expect("change permissions", FileAcl.ReadReachable(0x40000));
            Expect("take ownership", FileAcl.ReadReachable(0x80000));
            Expect("write only", !FileAcl.ReadReachable(0x100116));
            Expect("synchronize", !FileAcl.ReadReachable(0x100000));
        }

        static void Expect(string what, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("FileAcl " + what);
            }
        }
    }
}

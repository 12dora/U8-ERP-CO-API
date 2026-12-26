using System;
using System.IO;
using System.Security.AccessControl;
using System.Text;
using System.Threading;

namespace U8Co
{
    // 管理命令改写运行目录里的文件：同目录临时文件带上原文件的访问权限，再原子替换。
    internal static class AdminFile
    {
        // 上一版的后缀。
        public const string Previous = ".prev";
        const int LockSeconds = 10;

        // 同一文件的修改一个接一个来（从重读到替换）。锁文件是 <path>.lock，留在原处。
        public static FileStream Lock(string path)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(LockSeconds);
            while (true)
            {
                try
                {
                    return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (DirectoryNotFoundException)
                {
                    throw new AdminRefusal("write_failed", "目录不存在，原文件未改");
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        throw new AdminRefusal("locked", "另一个命令正在修改写入策略，稍后重试");
                    }
                    Thread.Sleep(50);
                }
            }
        }

        // backup 不为 null 时原文件留在那里；已有的 backup 只会被覆盖，不删除。
        public static void Replace(string path, string text, bool bom, string backup)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
            try
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(tmp, text, new UTF8Encoding(bom));
                    File.Move(tmp, path);
                    return;
                }
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew))
                {
                }
                FileSecurity acl = new FileSecurity();
                acl.SetSecurityDescriptorBinaryForm(
                    File.GetAccessControl(path, AccessControlSections.Access).GetSecurityDescriptorBinaryForm(),
                    AccessControlSections.Access);
                File.SetAccessControl(tmp, acl);
                File.WriteAllText(tmp, text, new UTF8Encoding(bom));
                File.Replace(tmp, path, backup);
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("write_failed",
                    Path.GetFileName(path) + " 写入失败（" + ex.GetType().Name + "），原文件未改");
            }
            finally
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
        }
    }
}

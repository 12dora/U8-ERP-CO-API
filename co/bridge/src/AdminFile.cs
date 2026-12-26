using System;
using System.IO;
using System.Security.AccessControl;
using System.Text;
using System.Text.RegularExpressions;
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
                    throw new AdminRefusal("write_failed", "目录不存在，原文件未修改");
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        throw new AdminRefusal("locked", "另一命令正在修改同一文件，请稍后重试");
                    }
                    Thread.Sleep(50);
                }
            }
        }

        // backup 不为 null 时原文件留在那里；已有的 backup 只会被覆盖，不删除。
        public static void Replace(string path, string text, bool bom, string backup)
        {
            FileSecurity acl = null;
            if (File.Exists(path))
            {
                acl = new FileSecurity();
                acl.SetSecurityDescriptorBinaryForm(
                    File.GetAccessControl(path, AccessControlSections.Access).GetSecurityDescriptorBinaryForm(),
                    AccessControlSections.Access);
            }
            Publish(path, Bytes(text, bom), backup, delegate(string tmp)
            {
                new FileStream(tmp, FileMode.CreateNew).Dispose();
                if (acl != null)
                {
                    File.SetAccessControl(tmp, acl);
                }
                return new FileStream(tmp, FileMode.Open, FileAccess.Write);
            });
        }

        // 含密码的文件：临时文件建立时就带着收紧的权限（FileAcl.Private），不留上一版。
        // FileSecurity 设到一个文件上之后不会再设到下一个，所以每个文件取一个新的。
        public static void ReplacePrivate(string path, string text)
        {
            if (File.Exists(path))
            {
                // File.Replace 保留被替换文件的权限，所以原文件也要收紧。
                File.SetAccessControl(path, FileAcl.Private());
            }
            Publish(path, Bytes(text, false), null, CreatePrivate);
        }

        // 建立时就带收紧的权限。
        internal static FileStream CreatePrivate(string path)
        {
            return new FileStream(path, FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None,
                FileAcl.Private());
        }

        // 写到一半进程被终止时留下的临时文件。调用方持有 Lock(path)。
        public static void RemoveAbandoned(string path)
        {
            string name = Path.GetFileName(path);
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(path), name + ".*.tmp"))
            {
                if (IsTemp(name, Path.GetFileName(file)))
                {
                    File.Delete(file);
                }
            }
        }

        // Publish 的临时文件名：<文件名>.<32 位十六进制>.tmp。
        static string TempName(string path)
        {
            return path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        }

        internal static bool IsTemp(string name, string candidate)
        {
            return Regex.IsMatch(candidate, "^" + Regex.Escape(name) + @"\.[0-9a-f]{32}\.tmp$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static byte[] Bytes(string text, bool bom)
        {
            UTF8Encoding encoding = new UTF8Encoding(bom);
            byte[] head = encoding.GetPreamble();
            byte[] body = encoding.GetBytes(text);
            byte[] all = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(body, 0, all, head.Length, body.Length);
            return all;
        }

        // create 建立临时文件并按需要设好权限，返回可写的流。
        static void Publish(string path, byte[] bytes, string backup, Func<string, FileStream> create)
        {
            string tmp = TempName(path);
            try
            {
                using (FileStream fs = create(tmp))
                {
                    fs.Write(bytes, 0, bytes.Length);
                }
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, backup);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("write_failed",
                    Path.GetFileName(path) + " 写入失败（" + ex.GetType().Name + "），原文件未修改");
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

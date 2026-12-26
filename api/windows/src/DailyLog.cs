using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace U8Co.ServiceHost
{
    // logs\service-yyyyMMdd.log：Python 的输出和本程序自己的记录，每行前加时刻。换日时删掉过期文件。
    // 写不进去（磁盘满、目录没有权限）只丢日志，不影响服务。
    internal sealed class DailyLog : IDisposable
    {
        const string Prefix = "service-";
        const string Suffix = ".log";
        const string DayFormat = "yyyyMMdd";

        readonly object _gate = new object();
        readonly string _dir;
        readonly int _days;
        readonly bool _echo;
        StreamWriter _writer;
        DateTime _day;

        public DailyLog(string dir, int days, bool echo)
        {
            _dir = dir;
            _days = days;
            _echo = echo;
        }

        public static string FileName(DateTime day)
        {
            return Prefix + day.ToString(DayFormat, CultureInfo.InvariantCulture) + Suffix;
        }

        // 保留最近 days 天（含当天）。名字不符的文件不动。
        public static bool Expired(string name, DateTime today, int days)
        {
            if (name.Length != Prefix.Length + DayFormat.Length + Suffix.Length || !name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Suffix, StringComparison.Ordinal))
            {
                return false;
            }
            DateTime day;
            string text = name.Substring(Prefix.Length, DayFormat.Length);
            return DateTime.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day <= today.Date.AddDays(-days);
        }

        public void Host(string message)
        {
            Write("[host] " + message);
        }

        public void Write(string line)
        {
            lock (_gate)
            {
                DateTime now = DateTime.Now;
                try
                {
                    Roll(now);
                    _writer.WriteLine(now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture) + line);
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException))
                    {
                        throw;
                    }
                    Close();
                }
            }
            if (_echo)
            {
                Console.WriteLine(line);
            }
        }

        void Roll(DateTime now)
        {
            if (_writer != null && _day == now.Date)
            {
                return;
            }
            Close();
            FileStream file = new FileStream(Path.Combine(_dir, FileName(now)), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(file, new UTF8Encoding(false));
            _writer.AutoFlush = true;
            _day = now.Date;
            Prune(now);
        }

        void Prune(DateTime now)
        {
            foreach (string path in Directory.GetFiles(_dir, Prefix + "*" + Suffix))
            {
                if (!Expired(Path.GetFileName(path), now, _days))
                {
                    continue;
                }
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // 正被别的程序打开，下次换日再删。
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        void Close()
        {
            StreamWriter old = _writer;
            _writer = null;
            if (old == null)
            {
                return;
            }
            try
            {
                old.Dispose();
            }
            catch (IOException)
            {
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                Close();
            }
        }
    }
}

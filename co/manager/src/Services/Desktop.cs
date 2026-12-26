using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace U8CoManager
{
    public sealed class Desktop : IDesktop
    {
        // 远程桌面会话里剪贴板可能被其他程序占用，失败由界面提示重试。
        public bool Copy(string text)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (ExternalException)
            {
                return false;
            }
        }

        public string AskSave(string title, string filter, string name)
        {
            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = title, Filter = filter, DefaultExt = Path.GetExtension(name), FileName = name,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
        }

        public string AskOpen(string title, string filter)
        {
            OpenFileDialog dialog = new OpenFileDialog { Title = title, Filter = filter };
            return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
        }

        public void OpenFolder(string file)
        {
            Explore("/select,\"" + file + "\"");
        }

        // .json 在服务器系统上常常没有关联程序，固定用记事本。
        public bool OpenText(string file)
        {
            try
            {
                string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
                Process.Start(new ProcessStartInfo(notepad, "\"" + file + "\"") { UseShellExecute = false });
                return true;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        public bool OpenDirectory(string path)
        {
            if (!Directory.Exists(path))
            {
                return false;
            }
            Explore("\"" + path.TrimEnd('\\') + "\"");
            return true;
        }

        // 经资源管理器打开，浏览器不会以管理员身份运行。
        public bool OpenPage(string url)
        {
            try
            {
                Explore("\"" + url + "\"");
                return true;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        static void Explore(string arguments)
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
        }
    }
}

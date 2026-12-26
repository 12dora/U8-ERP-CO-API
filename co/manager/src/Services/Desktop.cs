using System;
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
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, "/select,\"" + file + "\"") { UseShellExecute = false });
        }
    }
}

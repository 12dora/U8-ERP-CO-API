using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace U8CoManager
{
    public sealed class MainWindow : Window
    {
        public const double InitialWidth = 1080;
        public const double InitialHeight = 720;
        public const double LeastWidth = 900;
        public const double LeastHeight = 600;

        readonly ShellViewModel _shell;
        readonly ShellView _view;

        /// <summary>按启动开关打开主窗口和初始对话框。</summary>
        public MainWindow(ShellViewModel shell, WindowOptions options)
        {
            _shell = shell;
            Title = Texts.Product;
            // 远程桌面等小屏幕上不超出工作区。
            Width = Math.Min(InitialWidth, SystemParameters.WorkArea.Width);
            Height = Math.Min(InitialHeight, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(LeastWidth, Width);
            MinHeight = Math.Min(LeastHeight, Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _view = new ShellView { DataContext = shell };
            _view.WatchDialog(shell);
            Content = _view;
            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate
            {
                shell.Tick();
                if (shell.Page != null && WindowState != WindowState.Minimized)
                {
                    shell.Page.Tick();
                }
            };
            timer.Start();
            Loaded += delegate
            {
                shell.Page = shell.Pages[0];
                if (options == null || shell.Backend == null)
                {
                    return;
                }
                if (options.Guide)
                {
                    shell.Open(new GuideDialog(shell));
                }
                else if (options.ConnectLinux && shell.Backend.Installation.HasBridge)
                {
                    shell.Show<AccessViewModel>().OpenLinuxConnect(options.ConnectAddress);
                }
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _view.UseScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            _view.UseScale(newDpi.DpiScaleX);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_shell.Busy)
            {
                MessageBox.Show(this, _shell.Activity + "，请等待完成后再关闭。", Texts.Product, MessageBoxButton.OK, MessageBoxImage.Information);
                e.Cancel = true;
            }
            else if (_shell.Dialog != null && !_shell.Dialog.CancelCommand.CanExecute(null))
            {
                MessageBox.Show(this, "操作正在进行，请等待完成后再关闭。", Texts.Product, MessageBoxButton.OK, MessageBoxImage.Information);
                e.Cancel = true;
            }
            else
            {
                _shell.CloseDialog();
            }
            base.OnClosing(e);
        }
    }
}

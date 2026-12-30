using System;
using System.Windows;

namespace U8CoManager
{
    public static class Program
    {
        /// <summary>
        /// 不带参数打开窗口。--installation 服务名：有多套安装时选择这一套。--guide [服务名]：同时打开「开始使用」。
        /// --connect-linux [IP]：同时打开「连接 Linux 主机」。--render 目录 [名称开头,…]：用示例数据画出页面和对话框，缺省全部；--selftest：检查纯逻辑。
        /// 后两种不读取也不改动本机的服务和配置。
        /// </summary>
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--selftest")
            {
                return SelfTest.Run(Console.Out);
            }
            if ((args.Length == 2 || args.Length == 3) && args[0] == "--render")
            {
                return Renderer.Run(LoadApplication(), args[1], args.Length == 3 ? args[2].Split(',') : new string[] { "" });
            }
            WindowOptions options = CommandLine.Window(args);
            if (options == null)
            {
                Console.Error.WriteLine("用法：u8co-manager.exe [--installation <服务名>] [--guide [服务名] | --connect-linux [IP]] | [--render <目录> [名称开头,…] | --selftest]");
                return 2;
            }
            Application app = LoadApplication();
            app.DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                MessageBox.Show("程序出现意外错误：" + e.Exception.Message, Texts.Product, MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            ShellViewModel shell = new ShellViewModel(new MachineSource(), new ThreadJobs(), new Desktop());
            if (options.Service != null)
            {
                shell.Select(options.Service);
            }
            return app.Run(new MainWindow(shell, options));
        }

        static Application LoadApplication()
        {
            Application app = new Application();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/u8co-manager;component/src/Views/Theme.xaml")
            });
            return app;
        }
    }
}

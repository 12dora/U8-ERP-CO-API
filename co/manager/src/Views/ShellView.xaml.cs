using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace U8CoManager
{
    public partial class ShellView : UserControl
    {
        public ShellView()
        {
            InitializeComponent();
        }

        /// <summary>100% 时文字对齐像素更清晰；放大后这种方式会切掉笔画，改用按比例排版。</summary>
        public void UseScale(double scale)
        {
            TextOptions.SetTextFormattingMode(this, scale > 1 ? TextFormattingMode.Ideal : TextFormattingMode.Display);
        }

        // 对话框打开时焦点进入第一个输入项，关闭后回到原处。
        public void WatchDialog(ShellViewModel shell)
        {
            IInputElement before = null;
            shell.PropertyChanged += delegate(object sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName != "Dialog")
                {
                    return;
                }
                if (shell.HasDialog)
                {
                    before = before ?? Keyboard.FocusedElement;
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusDialog));
                }
                else
                {
                    Keyboard.Focus(before);
                    before = null;
                }
            };
        }

        void FocusDialog()
        {
            DialogViewModel dialog = DialogHost.Content as DialogViewModel;
            FocusNavigationDirection where = dialog != null && dialog.Danger ? FocusNavigationDirection.Last : FocusNavigationDirection.First;
            DialogHost.MoveFocus(new TraversalRequest(where));
        }
    }
}

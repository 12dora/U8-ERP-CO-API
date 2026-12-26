using System.Windows;
using System.Windows.Controls;

namespace U8CoManager
{
    public partial class DiagnosticsView : UserControl
    {
        public DiagnosticsView()
        {
            InitializeComponent();
        }

        void OnToggle(object sender, RoutedEventArgs e)
        {
            CheckRow row = (CheckRow)((FrameworkElement)sender).DataContext;
            row.Open = !row.Open;
        }
    }
}

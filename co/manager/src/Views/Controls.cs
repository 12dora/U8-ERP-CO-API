using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace U8CoManager
{
    /// <summary>线条图标。图形在主题里，键名为 Icon.名称，画在 16×16 的格子上。</summary>
    public sealed class Icon : FrameworkElement
    {
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
            "Kind", typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty =
            TextBlock.ForegroundProperty.AddOwner(typeof(Icon), new FrameworkPropertyMetadata(
                Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

        const double Grid16 = 16;
        const double Stroke = 1.25;

        public string Kind
        {
            get { return (string)GetValue(KindProperty); }
            set { SetValue(KindProperty, value); }
        }

        public Brush Foreground
        {
            get { return (Brush)GetValue(ForegroundProperty); }
            set { SetValue(ForegroundProperty, value); }
        }

        protected override void OnRender(DrawingContext drawing)
        {
            Geometry shape = Kind == null ? null : TryFindResource("Icon." + Kind) as Geometry;
            if (shape == null || ActualWidth <= 0)
            {
                return;
            }
            Pen pen = new Pen(Foreground, Stroke);
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
            double scale = ActualWidth / Grid16;
            drawing.PushTransform(new ScaleTransform(scale, scale));
            drawing.DrawGeometry(null, pen, shape);
            drawing.Pop();
        }
    }

    /// <summary>状态标签：圆点加文字，颜色只表示状态。</summary>
    public sealed class Badge : Control
    {
        public static readonly DependencyProperty LevelProperty =
            DependencyProperty.Register("Level", typeof(Level), typeof(Badge), new PropertyMetadata(Level.Neutral));

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register("Text", typeof(string), typeof(Badge));

        public Level Level
        {
            get { return (Level)GetValue(LevelProperty); }
            set { SetValue(LevelProperty, value); }
        }

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }
    }

    /// <summary>页面框架：标题、右上角按钮、提示条和内容。边距、宽度和整页状态只在这里定。</summary>
    public sealed class PageFrame : ContentControl
    {
        public static readonly DependencyProperty ActionsProperty =
            DependencyProperty.Register("Actions", typeof(object), typeof(PageFrame));

        public object Actions
        {
            get { return GetValue(ActionsProperty); }
            set { SetValue(ActionsProperty, value); }
        }
    }

    /// <summary>一组内容：标题、右侧按钮和白色底板。</summary>
    public sealed class Section : HeaderedContentControl
    {
        public static readonly DependencyProperty ActionsProperty =
            DependencyProperty.Register("Actions", typeof(object), typeof(Section));

        public object Actions
        {
            get { return GetValue(ActionsProperty); }
            set { SetValue(ActionsProperty, value); }
        }
    }

    /// <summary>底板里的一行：图标、名称、说明，右侧为内容。</summary>
    public sealed class SettingRow : ContentControl
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register("Icon", typeof(string), typeof(SettingRow));
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register("Title", typeof(string), typeof(SettingRow));
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register("Text", typeof(string), typeof(SettingRow));

        public string Icon
        {
            get { return (string)GetValue(IconProperty); }
            set { SetValue(IconProperty, value); }
        }

        public string Title
        {
            get { return (string)GetValue(TitleProperty); }
            set { SetValue(TitleProperty, value); }
        }

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }
    }

    /// <summary>表单的一行：左侧名称，右侧输入，下面可有一句说明。名称列宽只在主题里定。</summary>
    public sealed class Field : ContentControl
    {
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register("Label", typeof(string), typeof(Field));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register("Hint", typeof(string), typeof(Field));

        public string Label
        {
            get { return (string)GetValue(LabelProperty); }
            set { SetValue(LabelProperty, value); }
        }

        public string Hint
        {
            get { return (string)GetValue(HintProperty); }
            set { SetValue(HintProperty, value); }
        }
    }

    /// <summary>密码框的内容不能直接绑定，经这个附加属性写进视图模型；不从视图模型读回。</summary>
    public static class Secret
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(Secret), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnAttached));

        public static string GetText(DependencyObject box)
        {
            return (string)box.GetValue(TextProperty);
        }

        public static void SetText(DependencyObject box, string value)
        {
            box.SetValue(TextProperty, value);
        }

        static void OnAttached(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            PasswordBox box = (PasswordBox)sender;
            box.PasswordChanged -= OnChanged;
            box.PasswordChanged += OnChanged;
        }

        static void OnChanged(object sender, RoutedEventArgs e)
        {
            PasswordBox box = (PasswordBox)sender;
            box.SetCurrentValue(TextProperty, box.Password);
        }
    }

    /// <summary>表格不接管滚轮，页面整体滚动。</summary>
    public sealed class PlainGrid : DataGrid
    {
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            UIElement parent = VisualTreeHelper.GetParent(this) as UIElement;
            if (parent == null || e.Handled)
            {
                return;
            }
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        }
    }
}

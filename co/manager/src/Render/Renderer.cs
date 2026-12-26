using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace U8CoManager
{
    /// <summary>把每个画面画成 PNG：文件名为 画面-宽x高-比例.png；另写出程序图标 app.ico。</summary>
    public static class Renderer
    {
        const double BaseDpi = 96;
        // 标题栏和边框占掉的大小，画的是窗口里的内容。
        const double FrameWidth = 16;
        const double FrameHeight = 39;
        static readonly int[] Scales = new int[] { 100, 150, 200 };
        const int SmallIconBelow = 32;
        static readonly int[] IconSizes = new int[] { 16, 20, 24, 32, 48, 256 };

        /// <summary>只画名称以 prefixes 之一开头的画面；空串表示全部。</summary>
        public static int Run(Application app, string directory, string[] prefixes)
        {
            Directory.CreateDirectory(directory);
            Size wide = new Size(MainWindow.InitialWidth, MainWindow.InitialHeight);
            Size narrow = new Size(MainWindow.LeastWidth, MainWindow.LeastHeight);
            Size laptop = new Size(1366, 768);
            foreach (Scene scene in Scenes.All())
            {
                if (!Array.Exists(prefixes, delegate(string prefix) { return scene.Name.StartsWith(prefix, StringComparison.Ordinal); }))
                {
                    continue;
                }
                foreach (int scale in Scales)
                {
                    Draw(scene, wide, scale, directory);
                }
                Draw(scene, narrow, Scales[0], directory);
                Draw(scene, laptop, Scales[0], directory);
            }
            WriteIcon((ImageSource)app.FindResource("AppIcon"), (ImageSource)app.FindResource("AppIconSmall"), Path.Combine(directory, "app.ico"));
            return 0;
        }

        static void Draw(Scene scene, Size window, int scale, string directory)
        {
            double factor = scale / 100.0;
            Size size = new Size(window.Width - FrameWidth, window.Height - FrameHeight);
            ShellView view = new ShellView();
            VisualTreeHelper.SetRootDpi(view, new DpiScale(factor, factor));
            view.UseScale(factor);
            view.DataContext = scene.Build();
            for (int pass = 0; pass < 3; pass++)
            {
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                if (scene.Bottom)
                {
                    ScrollDown(view);
                }
                view.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(delegate { }));
            }
            RenderTargetBitmap bitmap = new RenderTargetBitmap(
                (int)Math.Round(size.Width * factor), (int)Math.Round(size.Height * factor), BaseDpi * factor, BaseDpi * factor, PixelFormats.Pbgra32);
            bitmap.Render(view);
            string name = scene.Name + "-" + window.Width + "x" + window.Height + "-" + scale + ".png";
            using (FileStream file = File.Create(Path.Combine(directory, name)))
            {
                Png(bitmap).WriteTo(file);
            }
        }

        static void ScrollDown(DependencyObject parent)
        {
            ScrollViewer viewer = parent as ScrollViewer;
            if (viewer != null)
            {
                viewer.ScrollToEnd();
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                ScrollDown(VisualTreeHelper.GetChild(parent, i));
            }
        }

        static MemoryStream Png(BitmapSource bitmap)
        {
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            MemoryStream memory = new MemoryStream();
            encoder.Save(memory);
            return memory;
        }

        // ICO：文件头、每个尺寸一条目录、随后是各尺寸的 PNG。
        static void WriteIcon(ImageSource source, ImageSource small, string path)
        {
            List<byte[]> images = new List<byte[]>();
            foreach (int size in IconSizes)
            {
                DrawingVisual visual = new DrawingVisual();
                using (DrawingContext drawing = visual.RenderOpen())
                {
                    drawing.DrawImage(size < SmallIconBelow ? small : source, new Rect(0, 0, size, size));
                }
                RenderTargetBitmap bitmap = new RenderTargetBitmap(size, size, BaseDpi, BaseDpi, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                images.Add(Png(bitmap).ToArray());
            }
            using (BinaryWriter writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)images.Count);
                int offset = 6 + 16 * images.Count;
                for (int i = 0; i < images.Count; i++)
                {
                    byte side = (byte)(IconSizes[i] % 256);
                    writer.Write(side);
                    writer.Write(side);
                    writer.Write((short)0);
                    writer.Write((short)1);
                    writer.Write((short)32);
                    writer.Write(images[i].Length);
                    writer.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] image in images)
                {
                    writer.Write(image);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CharmsBarPort
{
    internal sealed class TaskWindowEntry
    {
        public IntPtr Handle { get; init; }
        public string Title { get; init; }
        public bool Minimized { get; init; }
        public ImageSource Icon { get; init; }
    }

    internal sealed class TaskViewWindow : Window
    {
        private sealed class Card
        {
            public TaskWindowEntry Entry;
            public Border Frame;
            public Grid Preview;
            public IntPtr Thumbnail;
        }

        private readonly List<TaskWindowEntry> windows;
        private readonly List<Card> cards = new();
        private readonly UniformGrid grid = new();
        private readonly TextBlock pageLabel = new();
        private readonly TextBlock previousPage = new() { Text = "‹", FontSize = 30 };
        private readonly TextBlock nextPage = new() { Text = "›", FontSize = 30 };
        private readonly DispatcherTimer pointerTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
        private readonly System.Drawing.Rectangle workArea;
        private readonly double monitorScale;
        private readonly int columns;
        private readonly int pageSize;
        private int page;
        private Card highlighted;
        private int pageHover;
        private long pageHoverStarted;
        private bool released;

        public event EventHandler CancellationRequested;
        public event EventHandler ReleaseRequested;

        internal TaskViewWindow(Point screenPoint)
        {
            windows = TaskViewNative.EnumerateWindows();
            workArea = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPoint.X, (int)screenPoint.Y)).WorkingArea;
            monitorScale = TaskViewNative.GetMonitorScale(screenPoint);
            Width = Math.Min(1180, workArea.Width / monitorScale - 48);
            Height = Math.Min(740, workArea.Height / monitorScale - 48);
            columns = Math.Min(Math.Max(1, windows.Count), Width >= 960 ? 4 : Width >= 700 ? 3 : 2);
            pageSize = columns * 3;
            Title = "Task View";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = new SolidColorBrush(Color.FromRgb(23, 25, 30));
            Foreground = Brushes.White;
            FontFamily = (FontFamily)Application.Current.FindResource("InterfaceFont");
            UseLayoutRounding = true;

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(66) });
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            var header = new DockPanel();
            var paging = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            previousPage.Margin = new Thickness(12, 0, 12, 0);
            nextPage.Margin = new Thickness(12, 0, 12, 0);
            pageLabel.VerticalAlignment = VerticalAlignment.Center;
            paging.Children.Add(previousPage);
            paging.Children.Add(pageLabel);
            paging.Children.Add(nextPage);
            DockPanel.SetDock(paging, Dock.Right);
            header.Children.Add(paging);
            var heading = new StackPanel();
            heading.Children.Add(new TextBlock { Text = "Task View", FontSize = 23 });
            heading.Children.Add(new TextBlock { Text = "Hold and drag to a window, then release to switch", FontSize = 13, Foreground = Brushes.LightGray, Margin = new Thickness(0, 5, 0, 0) });
            header.Children.Add(heading);
            root.Children.Add(header);
            grid.Columns = columns;
            Grid.SetRow(grid, 1);
            root.Children.Add(grid);
            var footer = new TextBlock { Text = "Release on empty space to cancel · Esc to cancel · Scroll for more windows", FontSize = 12, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);
            Content = root;
            SourceInitialized += (_, _) =>
            {
                IntPtr handle = new WindowInteropHelper(this).Handle;
                TaskViewNative.MakeNonActivating(handle);
                int width = (int)Math.Round(Width * monitorScale);
                int height = (int)Math.Round(Height * monitorScale);
                TaskViewNative.Position(handle, workArea.Left + (workArea.Width - width) / 2, workArea.Top + (workArea.Height - height) / 2, width, height);
            };
            Loaded += (_, _) => { ShowPage(); pointerTimer.Start(); };
            SizeChanged += (_, _) => RefreshThumbnails();
            pointerTimer.Tick += (_, _) =>
            {
                if (TaskViewNative.IsKeyDown(0x1B))
                {
                    CancellationRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }
                UpdatePointer(TaskViewNative.CursorPosition());
                if (!released && !TaskViewNative.IsKeyDown(0x01))
                {
                    released = true;
                    ReleaseRequested?.Invoke(this, EventArgs.Empty);
                }
            };
        }

        private void ShowPage()
        {
            UnregisterThumbnails();
            cards.Clear();
            highlighted = null;
            grid.Children.Clear();
            var visible = windows.Skip(page * pageSize).Take(pageSize).ToList();
            grid.Rows = Math.Max(1, (int)Math.Ceiling(visible.Count / (double)columns));
            int pages = Math.Max(1, (int)Math.Ceiling(windows.Count / (double)pageSize));
            pageLabel.Text = $"{page + 1} / {pages}";
            previousPage.Opacity = page > 0 ? 1 : .25;
            nextPage.Opacity = page + 1 < pages ? 1 : .25;
            if (visible.Count == 0)
            {
                grid.Children.Add(new TextBlock { Text = "No open windows", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            foreach (TaskWindowEntry entry in visible)
            {
                var preview = new Grid { Background = new SolidColorBrush(Color.FromRgb(14, 16, 20)), Margin = new Thickness(6, 6, 6, 0) };
                var placeholder = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (entry.Icon != null) placeholder.Children.Add(new Image { Source = entry.Icon, Width = 40, Height = 40 });
                if (entry.Minimized) placeholder.Children.Add(new TextBlock { Text = "Minimized", Foreground = Brushes.Gray, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
                preview.Children.Add(placeholder);
                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition());
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
                body.Children.Add(preview);
                var title = new TextBlock { Text = entry.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(title, 1);
                body.Children.Add(title);
                var frame = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(59, 62, 70)), BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromRgb(32, 35, 42)), CornerRadius = new CornerRadius(7), Margin = new Thickness(5), Child = body };
                grid.Children.Add(frame);
                cards.Add(new Card { Entry = entry, Frame = frame, Preview = preview });
            }
            UpdateLayout();
            IntPtr destination = new WindowInteropHelper(this).Handle;
            foreach (Card card in cards)
            {
                if (!card.Entry.Minimized && TaskViewNative.RegisterThumbnail(destination, card.Entry.Handle, out IntPtr thumbnail))
                {
                    card.Thumbnail = thumbnail;
                }
            }
            RefreshThumbnails();
        }

        private void RefreshThumbnails()
        {
            if (!IsLoaded || PresentationSource.FromVisual(this)?.CompositionTarget == null) return;
            Matrix transform = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
            foreach (Card card in cards)
            {
                if (card.Thumbnail == IntPtr.Zero || card.Preview.ActualWidth <= 0 || card.Preview.ActualHeight <= 0) continue;
                Point origin = card.Preview.TranslatePoint(new Point(0, 0), this);
                TaskViewNative.UpdateThumbnail(card.Thumbnail, origin.X * transform.M11, origin.Y * transform.M22, card.Preview.ActualWidth * transform.M11, card.Preview.ActualHeight * transform.M22);
            }
        }

        internal IntPtr WindowAt(Point screenPoint)
        {
            if (!IsLoaded) return IntPtr.Zero;
            Point point = PointFromScreen(screenPoint);
            foreach (Card card in cards)
            {
                Point origin = card.Frame.TranslatePoint(new Point(0, 0), this);
                if (new Rect(origin, card.Frame.RenderSize).Contains(point)) return card.Entry.Handle;
            }
            return IntPtr.Zero;
        }

        internal void UpdatePointer(Point screenPoint)
        {
            if (!IsLoaded) return;
            IntPtr handle = WindowAt(screenPoint);
            Card selected = cards.FirstOrDefault(card => card.Entry.Handle == handle);
            if (highlighted != selected)
            {
                if (highlighted != null) highlighted.Frame.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 62, 70));
                highlighted = selected;
                if (highlighted != null) highlighted.Frame.BorderBrush = new SolidColorBrush(Color.FromRgb(131, 189, 255));
            }
            Point point = PointFromScreen(screenPoint);
            int direction = Contains(previousPage, point) && page > 0 ? -1 : Contains(nextPage, point) && (page + 1) * pageSize < windows.Count ? 1 : 0;
            if (direction != pageHover)
            {
                pageHover = direction;
                pageHoverStarted = Environment.TickCount64;
            }
            else if (direction != 0 && Environment.TickCount64 - pageHoverStarted >= 600)
            {
                ChangePage(direction);
                pageHoverStarted = Environment.TickCount64;
            }
        }

        private bool Contains(FrameworkElement element, Point point) => new Rect(element.TranslatePoint(new Point(0, 0), this), element.RenderSize).Contains(point);

        internal void ChangePage(int direction)
        {
            int next = Math.Clamp(page + direction, 0, Math.Max(0, (windows.Count - 1) / pageSize));
            if (page == next) return;
            page = next;
            ShowPage();
        }

        private void UnregisterThumbnails()
        {
            foreach (Card card in cards)
            {
                if (card.Thumbnail != IntPtr.Zero) TaskViewNative.UnregisterThumbnail(card.Thumbnail);
                card.Thumbnail = IntPtr.Zero;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            pointerTimer.Stop();
            UnregisterThumbnails();
            base.OnClosed(e);
        }
    }

    internal static class TaskViewNative
    {
        private delegate bool EnumCallback(IntPtr window, IntPtr param);
        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Width; public int Height; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct ThumbnailProperties
        {
            public uint Flags;
            public NativeRect Destination;
            public NativeRect Source;
            public byte Opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool Visible;
            [MarshalAs(UnmanagedType.Bool)] public bool SourceClientOnly;
        }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr param);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out NativeSize size);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);

        internal static List<TaskWindowEntry> EnumerateWindows()
        {
            var result = new List<TaskWindowEntry>();
            int ownProcess = Environment.ProcessId;
            EnumWindows((window, _) =>
            {
                if (!IsWindowVisible(window)) return true;
                GetWindowThreadProcessId(window, out uint process);
                if (process == ownProcess) return true;
                long style = GetWindowLongPtr(window, -20).ToInt64();
                if ((style & 0x80) != 0 || (GetWindow(window, 4) != IntPtr.Zero && (style & 0x40000) == 0)) return true;
                if (DwmGetWindowAttribute(window, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
                var title = new StringBuilder(512);
                GetWindowText(window, title, title.Capacity);
                if (title.Length == 0) return true;
                var className = new StringBuilder(128);
                GetClassName(window, className, className.Capacity);
                if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
                ImageSource icon = null;
                SendMessageTimeout(window, 0x007F, new UIntPtr(2), IntPtr.Zero, 2, 40, out IntPtr iconHandle);
                if (iconHandle == IntPtr.Zero) iconHandle = GetClassLongPtr(window, -14);
                if (iconHandle != IntPtr.Zero)
                {
                    try
                    {
                        BitmapSource bitmap = Imaging.CreateBitmapSourceFromHIcon(iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(40, 40));
                        bitmap.Freeze();
                        icon = bitmap;
                    }
                    catch (Exception exception) when (exception is ArgumentException or System.ComponentModel.Win32Exception or ExternalException) { }
                }
                result.Add(new TaskWindowEntry { Handle = window, Title = title.ToString(), Minimized = IsIconic(window), Icon = icon });
                return true;
            }, IntPtr.Zero);
            return result;
        }

        internal static Point CursorPosition() { GetCursorPos(out NativePoint point); return new Point(point.X, point.Y); }
        internal static bool IsKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
        internal static double GetMonitorScale(Point point)
        {
            IntPtr monitor = MonitorFromPoint(new NativePoint { X = (int)point.X, Y = (int)point.Y }, 2);
            return GetDpiForMonitor(monitor, 0, out uint x, out _) == 0 ? x / 96.0 : 1;
        }
        internal static void MakeNonActivating(IntPtr window)
        {
            SetWindowLongPtr(window, -20, new IntPtr(GetWindowLongPtr(window, -20).ToInt64() | 0x08000080));
            int corner = 2;
            DwmSetWindowAttribute(window, 33, ref corner, 4);
        }
        internal static void Position(IntPtr window, int x, int y, int width, int height) => SetWindowPos(window, IntPtr.Zero, x, y, width, height, 0x0014);
        internal static bool RegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail) => DwmRegisterThumbnail(destination, source, out thumbnail) == 0;
        internal static void UnregisterThumbnail(IntPtr thumbnail) => DwmUnregisterThumbnail(thumbnail);
        internal static void UpdateThumbnail(IntPtr thumbnail, double x, double y, double width, double height)
        {
            if (DwmQueryThumbnailSourceSize(thumbnail, out NativeSize source) != 0 || source.Width <= 0 || source.Height <= 0) return;
            double scale = Math.Min(width / source.Width, height / source.Height);
            double fittedWidth = source.Width * scale;
            double fittedHeight = source.Height * scale;
            int left = (int)Math.Round(x + (width - fittedWidth) / 2);
            int top = (int)Math.Round(y + (height - fittedHeight) / 2);
            var properties = new ThumbnailProperties
            {
                Flags = 0x1 | 0x4 | 0x8 | 0x10,
                Destination = new NativeRect { Left = left, Top = top, Right = left + (int)Math.Round(fittedWidth), Bottom = top + (int)Math.Round(fittedHeight) },
                Opacity = 255,
                Visible = true,
                SourceClientOnly = false
            };
            DwmUpdateThumbnailProperties(thumbnail, ref properties);
        }
        internal static async Task<bool> ActivateAsync(IntPtr window)
        {
            if (!IsWindow(window)) return false;
            if (IsIconic(window)) { ShowWindowAsync(window, 9); await Task.Delay(80); }
            return SetForegroundWindow(window);
        }
    }
}

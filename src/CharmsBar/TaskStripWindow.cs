using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CharmsBarPort
{
    /// <summary>
    /// A narrow vertical strip of live window thumbnails that docks just left of the
    /// charms bar and appears on hover. No text, no paging chrome: thumbnails only.
    /// </summary>
    internal sealed class TaskStripWindow : Window
    {
        private sealed class Card
        {
            public TaskWindowEntry Entry;
            public Grid Slot;
            public TaskTileSurface Surface;
            public long LastCapture;
            public bool Capturing;
            public bool HasFrame;
            public bool TriedMinimizedCapture;
            public int RetryMs = 900;
            public Rect ScreenRect;
        }

        private const double BarWidth = 86;   // charms bar width in DIP
        private const double GapToBar = 8;
        private const double CardWidth = 260;
        private const double CardGap = 6;
        private const double Pad = 8;
        private const double MinCardHeight = 52;
        private const double MaxCardHeight = 116;
        private const int MaxCards = 12;
        private const int MaxConcurrentCaptures = 2;
        private const int MaxCachedFrames = 64;
        private const double HoverFadeMs = 140;

        private static readonly Brush CardBack = new SolidColorBrush(Color.FromRgb(14, 16, 20));

        private readonly List<Card> cards = new();
        private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(40) };
        private readonly System.Drawing.Rectangle workArea;
        private readonly double scale;
        private Rect screenRect;
        private int windowX;
        private int windowY;
        private int outside;
        private bool pressed;
        private bool closing;
        private Card hovered;
        // All cache bookkeeping stays on the UI dispatcher; only capture runs on worker threads.
        private static readonly HashSet<(IntPtr, uint)> pendingCaptures = new();
        private static readonly Dictionary<(IntPtr, uint), (BitmapSource Frame, long Updated)> frameCache = new();
        private static readonly Dictionary<(IntPtr, uint), long> backgroundFailures = new();
        private int nextCapture;
        private long hoverStarted;

        internal bool IsEmpty => cards.Count == 0;

        internal TaskStripWindow(Point screenPoint)
        {
            List<TaskWindowEntry> windows = TaskViewNative.EnumerateWindows().Take(MaxCards).ToList();
            workArea = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point((int)screenPoint.X, (int)screenPoint.Y)).WorkingArea;
            scale = TaskViewNative.GetMonitorScale(screenPoint);

            double cardHeight = GetCardHeight(workArea.Height / scale, windows.Count);

            Width = CardWidth + Pad * 2;
            Height = windows.Count == 0 ? 24 : Pad * 2 + cardHeight * windows.Count + CardGap * (windows.Count - 1);

            Title = "Task View";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            AllowsTransparency = false;
            Background = new SolidColorBrush(Color.FromRgb(23, 25, 30));

            var stack = new StackPanel { Margin = new Thickness(Pad) };
            foreach (TaskWindowEntry entry in windows)
            {
                var surface = new TaskTileSurface(entry.Icon);
                var tile = new Border { Margin = new Thickness(8, 3, 8, 3), Background = CardBack, Child = surface };
                // The slot stays still so the sway never moves the click target.
                var slot = new Grid { Height = cardHeight, Margin = new Thickness(0, 0, 0, CardGap) };
                slot.Children.Add(tile);
                stack.Children.Add(slot);
                var card = new Card { Entry = entry, Slot = slot, Surface = surface };
                if (frameCache.TryGetValue((entry.Handle, entry.ProcessId), out var cached))
                {
                    surface.SetFrame(cached.Frame);
                    card.HasFrame = true;
                }
                cards.Add(card);
            }
            Content = stack;

            SourceInitialized += (_, _) => Place();
            watch.Tick += (_, _) => Tick();
            Loaded += (_, _) =>
            {
                MeasureCards();
                RefreshNextFrame();
                watch.Start();
            };
            SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsLoaded && !closing) MeasureCards();
            }));
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsLoaded && !closing) MeasureCards();
            }));
            Opacity = 0;
        }

        private void Place()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            TaskViewNative.MakeNonActivating(handle);
            windowX = workArea.Right - (int)Math.Round((BarWidth + GapToBar) * scale) - (int)Math.Round(Width * scale);
            int width = (int)Math.Round(Width * scale);
            int height = (int)Math.Round(Height * scale);
            windowY = workArea.Top + (workArea.Height - height) / 2;
            TaskViewNative.Position(handle, windowX, windowY, width, height);
            screenRect = new Rect(windowX, windowY, width, height);
        }

        private void MeasureCards()
        {
            screenRect = new Rect(PointToScreen(new Point(0, 0)), PointToScreen(new Point(ActualWidth, ActualHeight)));
            foreach (Card card in cards)
            {
                card.ScreenRect = new Rect(card.Slot.PointToScreen(new Point(0, 0)),
                    card.Slot.PointToScreen(new Point(card.Slot.ActualWidth, card.Slot.ActualHeight)));
            }
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            MeasureCards();
        }

        private bool InBar(Point cursor) => cursor.X >= workArea.Right - BarWidth * scale;

        private Card CardAt(Point cursor) => cards.FirstOrDefault(card => card.ScreenRect.Contains(cursor));

        private void Highlight(Card card)
        {
            if (ReferenceEquals(hovered, card)) return;
            if (hovered != null)
            {
                CompositionTarget.Rendering -= TrackHover;
                hovered.Surface.Track(0.5, 0.5, false, 0);
            }
            hovered = card;
            if (card == null) return;
            hoverStarted = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += TrackHover;
        }

        private void TrackHover(object sender, EventArgs e)
        {
            Card card = hovered;
            if (closing || card == null || card.Surface.ActualWidth <= 0 || card.Surface.ActualHeight <= 0) return;
            Point local = card.Surface.PointFromScreen(TaskViewNative.CursorPosition());
            double t = Math.Clamp(Stopwatch.GetElapsedTime(hoverStarted).TotalMilliseconds / HoverFadeMs, 0, 1);
            card.Surface.Track(Math.Clamp(local.X / card.Surface.ActualWidth, 0, 1),
                Math.Clamp(local.Y / card.Surface.ActualHeight, 0, 1), SystemParameters.ClientAreaAnimation,
                t * t * (3 - 2 * t));
        }

        private static double GetCardHeight(double workHeightDip, int windowCount)
        {
            int count = Math.Clamp(windowCount, 1, MaxCards);
            return Math.Clamp((workHeightDip - 32 - Pad * 2 - CardGap * (count - 1)) / count, MinCardHeight, MaxCardHeight);
        }

        internal static void CacheMissingPreview(Dispatcher dispatcher)
        {
            foreach (var key in frameCache.Keys.Concat(backgroundFailures.Keys).Distinct().ToArray())
            {
                if (TaskViewNative.MatchesWindow(key.Item1, key.Item2)) continue;
                frameCache.Remove(key);
                backgroundFailures.Remove(key);
            }
            // At most one background capture, with no periodic recapture of windows already cached.
            if (pendingCaptures.Count != 0 || frameCache.Count >= MaxCachedFrames) return;
            var windows = TaskViewNative.EnumerateWindows(includeIcons: false);
            var cursor = TaskViewNative.CursorPosition();
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)cursor.X, (int)cursor.Y));
            double height = GetCardHeight(screen.WorkingArea.Height / TaskViewNative.GetMonitorScale(cursor), windows.Count);
            double aspect = (CardWidth - 16) / (height - 6);
            foreach (var entry in windows)
            {
                var key = (entry.Handle, entry.ProcessId);
                if (entry.Minimized || frameCache.ContainsKey(key) ||
                    (backgroundFailures.TryGetValue(key, out long failed) && Stopwatch.GetElapsedTime(failed) < TimeSpan.FromSeconds(30))) continue;
                StartCapture(entry, aspect, dispatcher, frame =>
                {
                    if (frame == null) backgroundFailures[key] = Stopwatch.GetTimestamp();
                });
                break;
            }
        }

        private void RefreshNextFrame()
        {
            if (closing || pendingCaptures.Count >= MaxConcurrentCaptures) return;
            for (int i = 0; i < cards.Count; i++)
            {
                int index = (nextCapture + i) % cards.Count;
                Card card = cards[index];
                if (card.Capturing || card.Surface.ActualWidth <= 0 || card.Surface.ActualHeight <= 0 ||
                    (card.LastCapture != 0 && Stopwatch.GetElapsedTime(card.LastCapture).TotalMilliseconds < card.RetryMs)) continue;
                bool minimized = TaskTileCapture.IsMinimized(card.Entry.Handle);
                if (minimized && (card.HasFrame || card.TriedMinimizedCapture)) continue;
                if (minimized && frameCache.TryGetValue((card.Entry.Handle, card.Entry.ProcessId), out var cached))
                {
                    card.Surface.SetFrame(cached.Frame);
                    card.HasFrame = true;
                    continue;
                }
                double aspect = card.Surface.ActualWidth / card.Surface.ActualHeight;
                if (!StartCapture(card.Entry, aspect, Dispatcher, frame =>
                {
                    if (closing) return;
                    card.LastCapture = Stopwatch.GetTimestamp();
                    card.RetryMs = frame == null ? 2500 : 900;
                    card.Capturing = false;
                    if (frame != null)
                    {
                        card.HasFrame = true;
                        card.Surface.SetFrame(frame);
                    }
                })) continue;
                card.Capturing = true;
                card.TriedMinimizedCapture = minimized;
                nextCapture = (index + 1) % cards.Count;
                return;
            }
        }

        private static bool StartCapture(TaskWindowEntry entry, double aspect, Dispatcher dispatcher, Action<BitmapSource> completed)
        {
            var key = (entry.Handle, entry.ProcessId);
            if (pendingCaptures.Count >= MaxConcurrentCaptures || !pendingCaptures.Add(key)) return false;
            _ = CaptureAsync();
            return true;

            async Task CaptureAsync()
            {
                BitmapSource frame = null;
                try { frame = await Task.Run(() => TaskTileCapture.CaptureCrop(entry.Handle, aspect)).ConfigureAwait(false); }
                catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException
                    or InvalidOperationException or OutOfMemoryException) { }

                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        pendingCaptures.Remove(key);
                        if (!TaskViewNative.MatchesWindow(key.Item1, key.Item2)) frame = null;
                        if (frame != null)
                        {
                            if (!frameCache.ContainsKey(key) && frameCache.Count >= MaxCachedFrames)
                                frameCache.Remove(frameCache.MinBy(pair => pair.Value.Updated).Key);
                            frameCache[key] = (frame, Stopwatch.GetTimestamp());
                            backgroundFailures.Remove(key);
                        }
                        completed(frame);
                    });
                }
                catch (OperationCanceledException) { } // The application is shutting down.
            }
        }

        private void Tick()
        {
            if (closing) return;
            if (TaskViewNative.IsKeyDown(0x1B))
            {
                Close();
                return;
            }

            Point cursor = TaskViewNative.CursorPosition();
            bool inside = screenRect.Contains(cursor) || InBar(cursor);
            outside = inside ? 0 : outside + 1;
            if (outside >= 6)
            {
                Close();
                return;
            }

            Card card = screenRect.Contains(cursor) ? CardAt(cursor) : null;
            Highlight(card);
            RefreshNextFrame();

            bool down = TaskViewNative.IsKeyDown(0x01);
            if (down)
            {
                pressed = true;
            }
            else if (pressed)
            {
                pressed = false;
                if (card != null) Select(card);
            }
        }

        private void Select(Card card)
        {
            closing = true;
            IntPtr handle = card.Entry.Handle;
            Close();
            _ = TaskViewNative.ActivateAsync(handle);
        }

        protected override void OnClosed(EventArgs e)
        {
            closing = true;
            watch.Stop();
            CompositionTarget.Rendering -= TrackHover;
            hovered = null;
            base.OnClosed(e);
        }
    }
}
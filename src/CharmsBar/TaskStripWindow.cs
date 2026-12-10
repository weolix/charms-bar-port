using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
            public Border Frame;
            public Grid Preview;
            public IntPtr Thumbnail;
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

        private static readonly Brush CardBorder = new SolidColorBrush(Color.FromRgb(44, 48, 56));
        private static readonly Brush CardHover = new SolidColorBrush(Color.FromRgb(131, 189, 255));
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

        internal bool IsEmpty => cards.Count == 0;

        internal TaskStripWindow(Point screenPoint)
        {
            List<TaskWindowEntry> windows = TaskViewNative.EnumerateWindows().Take(MaxCards).ToList();
            workArea = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point((int)screenPoint.X, (int)screenPoint.Y)).WorkingArea;
            scale = TaskViewNative.GetMonitorScale(screenPoint);

            double available = workArea.Height / scale - 32;
            int count = Math.Max(1, windows.Count);
            double cardHeight = Math.Clamp(
                (available - Pad * 2 - CardGap * (count - 1)) / count, MinCardHeight, MaxCardHeight);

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
                var preview = new Grid { Background = CardBack };
                if (entry.Minimized && entry.Icon != null)
                {
                    preview.Children.Add(new Image
                    {
                        Source = entry.Icon,
                        Width = 32,
                        Height = 32,
                        Opacity = 0.85,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                var frame = new Border
                {
                    Height = cardHeight,
                    Margin = new Thickness(0, 0, 0, CardGap),
                    Background = CardBack,
                    BorderBrush = CardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    ClipToBounds = true,
                    Child = preview
                };
                stack.Children.Add(frame);
                cards.Add(new Card { Entry = entry, Frame = frame, Preview = preview });
            }
            Content = stack;

            SourceInitialized += (_, _) => Place();
            watch.Tick += (_, _) => Tick();
            Loaded += (_, _) =>
            {
                IntPtr destination = new WindowInteropHelper(this).Handle;
                foreach (Card card in cards)
                {
                    if (TaskViewNative.RegisterThumbnail(destination, card.Entry.Handle, out IntPtr thumbnail))
                    {
                        card.Thumbnail = thumbnail;
                    }
                }
                RefreshThumbnails();
                MeasureCards();
                watch.Start();
            };
            SizeChanged += (_, _) => RefreshThumbnails();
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
            foreach (Card card in cards)
            {
                Point origin = card.Frame.TranslatePoint(new Point(0, 0), this);
                card.ScreenRect = new Rect(
                    windowX + origin.X * scale,
                    windowY + origin.Y * scale,
                    card.Frame.ActualWidth * scale,
                    card.Frame.ActualHeight * scale);
            }
        }

        private void RefreshThumbnails()
        {
            if (!IsLoaded || PresentationSource.FromVisual(this)?.CompositionTarget == null) return;
            Matrix transform = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
            foreach (Card card in cards)
            {
                if (card.Thumbnail == IntPtr.Zero || card.Preview.ActualWidth <= 0 || card.Preview.ActualHeight <= 0) continue;
                Point origin = card.Preview.TranslatePoint(new Point(0, 0), this);
                TaskViewNative.UpdateThumbnail(card.Thumbnail, origin.X * transform.M11, origin.Y * transform.M22,
                    card.Preview.ActualWidth * transform.M11, card.Preview.ActualHeight * transform.M22);
            }
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            RefreshThumbnails();
            MeasureCards();
        }

        private bool InBar(Point cursor) => cursor.X >= workArea.Right - BarWidth * scale;

        private Card CardAt(Point cursor) => cards.FirstOrDefault(card => card.ScreenRect.Contains(cursor));

        private void Highlight(Card card)
        {
            if (ReferenceEquals(hovered, card)) return;
            if (hovered != null) hovered.Frame.BorderBrush = CardBorder;
            hovered = card;
            if (hovered != null) hovered.Frame.BorderBrush = CardHover;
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
            foreach (Card card in cards)
            {
                if (card.Thumbnail != IntPtr.Zero)
                {
                    TaskViewNative.UnregisterThumbnail(card.Thumbnail);
                    card.Thumbnail = IntPtr.Zero;
                }
            }
            base.OnClosed(e);
        }
    }
}
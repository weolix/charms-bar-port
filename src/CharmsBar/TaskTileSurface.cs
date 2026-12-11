using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Drawing = System.Drawing;

namespace CharmsBarPort
{
    // Render the preview and the glow onto the same plane so both tilt together.
    internal sealed class TaskTileSurface : Grid
    {
        private static readonly Brush PreviewBackground = MakeBrush(Color.FromRgb(14, 16, 20));
        private static readonly Color FallbackBase = Color.FromRgb(31, 33, 38); // #1F2126
        private static readonly Brush NeutralFallbackBackground = MakeBrush(FallbackBase);
        private const double IconTint = 0.18;

        private readonly Grid texture = new();
        private readonly Brush fallbackBackground;
        private readonly Image image = new() { Stretch = Stretch.Fill };
        private readonly Image icon = new() { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly RadialGradientBrush light = new() { MappingMode = BrushMappingMode.Absolute, Opacity = 0 };
        private readonly MeshGeometry3D quad = new();
        private readonly AxisAngleRotation3D pitch = new(new Vector3D(1, 0, 0), 0);
        private readonly AxisAngleRotation3D yaw = new(new Vector3D(0, 1, 0), 0);
        private readonly TranslateTransform3D depth = new();
        private readonly Transform3DGroup transforms = new();
        private readonly PerspectiveCamera camera = new() { LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), FieldOfView = 38 };

        internal TaskTileSurface(ImageSource fallback)
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            icon.Source = fallback;
            fallbackBackground = GetFallbackBackground(fallback);
            texture.Background = fallbackBackground;
            texture.Children.Add(image);
            texture.Children.Add(icon);
            for (int i = 0; i <= 16; i++)
            {
                double r = i / 16.0;
                double opacity = i == 16 ? 0 : 0.42 * Math.Exp(-0.5 * Math.Pow(3 * r, 2));
                light.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(opacity * 255), 255, 255, 255), r));
            }
            texture.Children.Add(new Border { Background = light });

            quad.TextureCoordinates = new PointCollection { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
            quad.TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 };
            var paint = new DiffuseMaterial();
            Viewport2DVisual3D.SetIsVisualHostMaterial(paint, true);
            transforms.Children.Add(new RotateTransform3D(pitch));
            transforms.Children.Add(new RotateTransform3D(yaw));
            transforms.Children.Add(depth);
            var plane = new Viewport2DVisual3D { Geometry = quad, Material = paint, Visual = texture, Transform = transforms };
            var viewport = new Viewport3D { Camera = camera };
            viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
            viewport.Children.Add(plane);
            Children.Add(viewport);
            SizeChanged += (_, _) => LayoutPlane();
        }

        internal void SetFrame(ImageSource frame)
        {
            image.Source = frame;
            texture.Background = frame == null ? fallbackBackground : PreviewBackground;
            icon.Visibility = frame == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Brush MakeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static Brush GetFallbackBackground(ImageSource source)
        {
            if (source is not BitmapSource bitmap) return NeutralFallbackBackground;
            if (bitmap.Format != PixelFormats.Bgra32)
                bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

            // The icon is already decoded at thumbnail size. Group nearby colors so a gradient
            // contributes to the dominant tone, without letting transparent or neutral pixels win.
            int stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            var buckets = new (int Weight, int Red, int Green, int Blue)[512];
            int visibleWeight = 0, colorWeight = 0, dominant = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], alpha = pixels[i + 3];
                if (alpha < 64) continue;
                visibleWeight += alpha;
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 24) continue;
                colorWeight += alpha;
                int index = ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5);
                ref var bucket = ref buckets[index];
                bucket.Weight += alpha;
                bucket.Red += r * alpha;
                bucket.Green += g * alpha;
                bucket.Blue += b * alpha;
                if (bucket.Weight > buckets[dominant].Weight) dominant = index;
            }

            // Small accent marks on otherwise monochrome icons should not tint the whole tile.
            var tone = buckets[dominant];
            if (tone.Weight == 0 || colorWeight < visibleWeight * 0.10) return NeutralFallbackBackground;
            byte Blend(byte neutral, int sum) => (byte)Math.Round(neutral + (sum / (double)tone.Weight - neutral) * IconTint);
            return MakeBrush(Color.FromRgb(Blend(FallbackBase.R, tone.Red), Blend(FallbackBase.G, tone.Green), Blend(FallbackBase.B, tone.Blue)));
        }

        private void LayoutPlane()
        {
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            texture.Width = width;
            texture.Height = height;
            quad.Positions = new Point3DCollection { new(-width / 2, height / 2, 0), new(-width / 2, -height / 2, 0),
                new(width / 2, -height / 2, 0), new(width / 2, height / 2, 0) };
            camera.Position = new Point3D(0, 0, width / (2 * Math.Tan(camera.FieldOfView * Math.PI / 360)));
        }

        internal void Track(double x, double y, bool animate, double reveal = 1)
        {
            double width = ActualWidth, height = ActualHeight;
            pitch.Angle = animate ? (y - 0.5) * 13 * reveal : 0;
            yaw.Angle = animate ? (x - 0.5) * 13 * reveal : 0;
            depth.OffsetZ = animate ? -width * 0.035 * reveal : 0;

            // Unproject the pointer onto the tilted plane to keep the glow under it.
            var inverse = transforms.Inverse;
            if (inverse != null)
            {
                Point3D eye = inverse.Transform(camera.Position);
                Point3D target = inverse.Transform(new Point3D((x - 0.5) * width, (0.5 - y) * height, 0));
                Vector3D ray = target - eye;
                if (Math.Abs(ray.Z) > 1e-6)
                {
                    Point3D hit = eye - (eye.Z / ray.Z) * ray;
                    x = Math.Clamp(0.5 + hit.X / width, 0, 1);
                    y = Math.Clamp(0.5 - hit.Y / height, 0, 1);
                }
            }
            var center = new Point(x * width, y * height);
            if (light.Center != center) light.Center = light.GradientOrigin = center;
            light.Opacity = reveal;
            light.RadiusX = light.RadiusY = Math.Clamp(height, 45, 108) * 0.90;
        }
    }

    internal static class TaskTileCrop
    {
        internal static Drawing.Size GetSize(int width, int height, double tileAspect)
        {
            // Anchor at the top-left. Measure a third along the source's shorter axis.
            // If an extreme aspect ratio needs more than the longer axis has, use all of it.
            if (width >= height)
            {
                int shortSide = Math.Max(1, height / 3);
                return new Drawing.Size((int)Math.Round(Math.Clamp(shortSide * tileAspect, 1, width)), shortSide);
            }

            int shortWidth = Math.Max(1, width / 3);
            return new Drawing.Size(shortWidth, (int)Math.Round(Math.Clamp(shortWidth / tileAspect, 1, height)));
        }
    }

    internal static class TaskTileCapture
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacement
        {
            public int Length, Flags, ShowCommand;
            public int MinX, MinY, MaxX, MaxY;
            public NativeRect NormalPosition;
        }

        private const uint RenderFullContent = 2;
        private const int ExtendedFrameBounds = 9;

        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);
        internal static bool IsMinimized(IntPtr window) => IsIconic(window);

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect rect, int size);

        internal static int FindBlackLeftInset(Drawing.Bitmap bitmap, int captureHeight, int frameInset)
        {
            // Only strip a narrow, nearly black run followed by a clear edge. Dark app content stays intact.
            int limit = Math.Min(Math.Clamp(frameInset + 6, 6, 32), Math.Min(bitmap.Width / 20, bitmap.Width - 3));
            int samples = Math.Min(32, captureHeight);
            if (limit < 1 || samples < 8) return 0;
            int BlackPixels(int x)
            {
                int count = 0;
                for (int i = 0; i < samples; i++)
                {
                    int y = (int)((captureHeight - 1) * (0.12 + 0.76 * i / (samples - 1)));
                    var pixel = bitmap.GetPixel(x, y);
                    if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) <= 12) count++;
                }
                return count;
            }

            for (int x = 0; x <= limit; x++)
            {
                if (BlackPixels(x) * 100 >= samples * 92) continue;
                if (x == 0) return 0;
                for (int k = x; k < x + 3; k++)
                    if (BlackPixels(k) * 100 > samples * 25) return 0;
                return x;
            }
            return 0;
        }

        internal static BitmapSource CaptureCrop(IntPtr window, double tileAspect)
        {
            if (IsHungAppWindow(window) || !GetWindowRect(window, out var rect)) return null;
            bool minimized = IsMinimized(window);
            if (minimized)
            {
                // A minimized HWND can report icon-sized bounds. Capture at its normal size without restoring it.
                var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
                if (!GetWindowPlacement(window, ref placement)) return null;
                rect = placement.NormalPosition;
            }
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || (long)width * height > 33_554_432) return null;

            // Called off the UI thread: the source app owns rendering its window.
            using var full = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var graphics = Drawing.Graphics.FromImage(full))
            {
                IntPtr dc = graphics.GetHdc();
                try { if (!PrintWindow(window, dc, RenderFullContent)) return null; }
                finally { graphics.ReleaseHdc(dc); }
            }

            int frameInset = !minimized && DwmGetWindowAttribute(window, ExtendedFrameBounds, out var visible, Marshal.SizeOf<NativeRect>()) == 0
                ? Math.Clamp(visible.Left - rect.Left, 0, 32) : 0;
            int cropHeight = TaskTileCrop.GetSize(width, height, tileAspect).Height;
            int left = FindBlackLeftInset(full, cropHeight, frameInset);
            var region = new Drawing.Rectangle(new Drawing.Point(left, 0), TaskTileCrop.GetSize(width - left, height, tileAspect));
            // Some hardware-rendered apps report success without painting anything.
            bool painted = false;
            for (int y = 1; y <= 4 && !painted; y++)
                for (int x = 1; x <= 4 && !painted; x++)
                    painted = (full.GetPixel(region.Left + (region.Width - 1) * x / 5, (region.Height - 1) * y / 5).ToArgb() & 0xffffff) != 0;
            if (!painted) return null;

            // Bound the memory retained by the in-process frame cache, including for very large source windows.
            var format = Drawing.Imaging.PixelFormat.Format32bppRgb;
            double factor = Math.Min(1, Math.Min(768.0 / region.Width, 384.0 / region.Height));
            var size = new Drawing.Size(Math.Max(1, (int)Math.Round(region.Width * factor)), Math.Max(1, (int)Math.Round(region.Height * factor)));
            var bounds = new Drawing.Rectangle(Drawing.Point.Empty, size);
            using var crop = factor == 1 ? full.Clone(region, format) : new Drawing.Bitmap(size.Width, size.Height, format);
            if (factor < 1)
            {
                using var graphics = Drawing.Graphics.FromImage(crop);
                graphics.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                graphics.DrawImage(full, bounds, region, Drawing.GraphicsUnit.Pixel);
            }
            var bits = crop.LockBits(bounds, Drawing.Imaging.ImageLockMode.ReadOnly, format);
            try
            {
                var bitmap = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null,
                    bits.Scan0, checked(bits.Stride * size.Height), bits.Stride);
                bitmap.Freeze();
                return bitmap;
            }
            finally { crop.UnlockBits(bits); }
        }
    }
}

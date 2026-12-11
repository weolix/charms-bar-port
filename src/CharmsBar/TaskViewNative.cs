using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CharmsBarPort
{
    internal sealed class TaskWindowEntry
    {
        public IntPtr Handle { get; init; }
        public bool Minimized { get; init; }
        public uint ProcessId { get; init; }
        public ImageSource Icon { get; init; }
    }

    internal static class TaskViewNative
    {
        private delegate bool EnumCallback(IntPtr window, IntPtr param);
        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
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
        internal static List<TaskWindowEntry> EnumerateWindows(bool includeIcons = true)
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
                if (includeIcons)
                {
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
                }
                result.Add(new TaskWindowEntry { Handle = window, ProcessId = process, Minimized = IsIconic(window), Icon = icon });
                return true;
            }, IntPtr.Zero);
            return result;
        }

        internal static bool MatchesWindow(IntPtr window, uint process) =>
            IsWindow(window) && GetWindowThreadProcessId(window, out uint owner) != 0 && owner == process;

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
        internal static async Task<bool> ActivateAsync(IntPtr window)
        {
            if (!IsWindow(window)) return false;
            if (IsIconic(window)) { ShowWindowAsync(window, 9); await Task.Delay(80); }
            return SetForegroundWindow(window);
        }
    }
}

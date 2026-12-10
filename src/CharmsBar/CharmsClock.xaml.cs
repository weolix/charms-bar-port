using System;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CharmsBarPort
{
    public partial class CharmsClock : Window
    {
        public bool useTransparency = true;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        public CharmsClock()
        {
            InitializeComponent();
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 51;
            Top = SystemParameters.PrimaryScreenHeight - 220;

            System.Windows.Forms.Application.ThreadException += Form1_UIThreadException;
            timer.Interval = 1000;
            timer.Tick += OnTimedEvent;
            OnTimedEvent(this, EventArgs.Empty);
            timer.Start();
        }

        private void OnTimedEvent(object sender, EventArgs e)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                string transparency = key?.GetValue("EnableTransparency", 1)?.ToString();
                useTransparency = transparency == null || transparency == "-1" || transparency == "1";
            }

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\ImmersiveShell\EdgeUi"))
            {
                noClocks.Content = key?.GetValue("DisableCharmsClock", 0)?.ToString() ?? "0";
            }

            string disabled = noClocks.Content.ToString();
            if (disabled != "-1" && disabled != "0")
            {
                return;
            }

            UpdateClock(DateTime.Now);

            if (SystemParameters.HighContrast)
            {
                Background = SystemColors.WindowBrush;
                ClockBorder.Visibility = Visibility.Visible;
                ClockBorder.Background = SystemColors.WindowBrush;
                ClockBorder.BorderBrush = SystemColors.WindowTextBrush;
                Clocks.Foreground = SystemColors.WindowTextBrush;
                Week.Foreground = SystemColors.WindowTextBrush;
                Date.Foreground = SystemColors.WindowTextBrush;
            }
            else
            {
                Background = new SolidColorBrush(Color.FromArgb(useTransparency ? (byte)240 : (byte)255, 17, 17, 17));
                ClockBorder.Visibility = Visibility.Hidden;
                Clocks.Foreground = Brushes.White;
                Week.Foreground = Brushes.White;
                Date.Foreground = Brushes.White;
            }
        }

        private void UpdateClock(DateTime now)
        {
            Clocks.Content = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            Week.Content = now.ToString("dddd", CultureInfo.CurrentCulture);
            Date.Content = now.ToString("MM/dd", CultureInfo.InvariantCulture);
        }

        protected override void OnClosed(EventArgs e)
        {
            timer.Stop();
            timer.Dispose();
            System.Windows.Forms.Application.ThreadException -= Form1_UIThreadException;
            base.OnClosed(e);
        }

        private static void Form1_UIThreadException(object sender, ThreadExceptionEventArgs e)
        {
            System.Windows.Forms.Application.Restart();
        }
    }
}

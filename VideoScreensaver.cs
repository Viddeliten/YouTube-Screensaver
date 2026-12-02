// Simple Video Screensaver
// Plays one local video file, looped and muted, fullscreen on every monitor.
// Uses Windows' built-in media pipeline (hardware video decoding), no browser.
//
// Screensaver arguments (sent by Windows):
//   /s        run the screensaver
//   /c        settings (pick the video file)  - also used when run with no args
//   /p <hwnd> small preview in the Settings dialog (we just show nothing)

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms = System.Windows.Forms;

static class Program
{
    public static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SimpleVideoScreensaver");
    static readonly string SettingsFile = Path.Combine(SettingsDir, "video.txt");

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware(); // make screen coordinates consistent before anything else

        string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "/c";
        if (mode.Length > 2) mode = mode.Substring(0, 2);

        if (mode == "/p" || mode == "-p") return 0;
        if (mode == "/s" || mode == "-s") { Run(); return 0; }
        Configure();
        return 0;
    }

    public static string ReadVideoPath()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                string p = File.ReadAllText(SettingsFile).Trim();
                if (p.Length > 0) return p;
            }
        }
        catch { }
        return null;
    }

    public static void SaveVideoPath(string path)
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsFile, path);
    }

    static void Configure()
    {
        Forms.Application.EnableVisualStyles();
        Forms.Application.Run(new SettingsForm());
    }

    static void Run()
    {
        var app = new Application();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        string video = ReadVideoPath();
        double dpi;
        using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX;
        double scale = 96.0 / dpi;

        foreach (var screen in Forms.Screen.AllScreens)
            new SaverWindow(screen.Bounds, scale, video).Show();

        app.Run();
    }
}

class SaverWindow : Window
{
    Point? firstMouse;

    public SaverWindow(System.Drawing.Rectangle bounds, double scale, string video)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.None;

        // Place a small window in the middle of the target monitor, then maximize:
        // a borderless maximized window covers that whole monitor exactly.
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 100; Height = 100;
        Left = (bounds.Left + bounds.Width / 2) * scale - 50;
        Top = (bounds.Top + bounds.Height / 2) * scale - 50;
        Loaded += delegate { WindowState = WindowState.Maximized; Activate(); };

        if (video == null || !File.Exists(video))
        {
            Content = Message(video == null
                ? "No video chosen yet.\nOpen the screensaver's Settings to pick one."
                : "Video file not found:\n" + video);
        }
        else
        {
            var player = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.UniformToFill,
                IsMuted = true,
                Source = new Uri(video)
            };
            player.MediaEnded += delegate { player.Position = TimeSpan.Zero; player.Play(); };
            player.MediaFailed += delegate(object s, ExceptionRoutedEventArgs e)
            {
                Content = Message("Could not play the video:\n" + e.ErrorException.Message);
            };
            Content = player;
            Loaded += delegate { player.Play(); };
        }

        PreviewKeyDown += delegate { Quit(); };
        PreviewMouseDown += delegate { Quit(); };
        PreviewMouseWheel += delegate { Quit(); };
        PreviewMouseMove += delegate(object s, MouseEventArgs e)
        {
            Point p = PointToScreen(e.GetPosition(this));
            if (firstMouse == null) { firstMouse = p; return; }
            if (Math.Abs(p.X - firstMouse.Value.X) > 10 || Math.Abs(p.Y - firstMouse.Value.Y) > 10) Quit();
        };
    }

    static UIElement Message(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = Brushes.Gray,
            FontSize = 24,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    static void Quit()
    {
        Application.Current.Shutdown();
    }
}

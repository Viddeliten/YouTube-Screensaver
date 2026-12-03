// Simple Video Screensaver
// Fullscreen on every monitor, muted, using the graphics card's low-power video decoder.
// Plays a local video file (looped) or a YouTube live stream (live), both through mpv.
//
// Screensaver arguments (sent by Windows):
//   /s        run the screensaver
//   /c        settings  (also used when run with no args)
//   /p <hwnd> small preview inside the Screen Saver Settings dialog

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Program
{
    public static readonly string AppDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SimpleVideoScreensaver");
    static readonly string SettingsFile = Path.Combine(AppDir, "video.txt");
    public static readonly string YtDlpPath = Path.Combine(AppDir, "yt-dlp.exe");
    public static readonly string MpvDir = Path.Combine(AppDir, "mpv");
    public static readonly string MpvPath = Path.Combine(MpvDir, "mpv.exe");

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware(); // screen coordinates in real pixels

        string arg = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "/c";
        string mode = arg.Length > 2 ? arg.Substring(0, 2) : arg;

        if (mode == "/p" || mode == "-p")
        {
            string h = arg.Length > 3 ? arg.Substring(3) : (args.Length > 1 ? args[1] : "");
            long hwnd;
            if (long.TryParse(h.Trim(), out hwnd)) Preview(new IntPtr(hwnd));
            return 0;
        }
        if (mode == "/s" || mode == "-s")
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            AppDomain.CurrentDomain.UnhandledException += delegate { BailOut(); };
            Run();
            return 0;
        }

        Application.EnableVisualStyles();
        Application.Run(new SettingsForm());
        return 0;
    }

    // ---- settings: line 1 = video file path or live stream link, line 2 = title (optional) ----

    static string[] ReadSettings()
    {
        try { if (File.Exists(SettingsFile)) return File.ReadAllLines(SettingsFile); } catch { }
        return new string[0];
    }

    public static string ReadSource()
    {
        string[] l = ReadSettings();
        return l.Length > 0 && l[0].Trim().Length > 0 ? l[0].Trim() : null;
    }

    public static string ReadTitle()
    {
        string[] l = ReadSettings();
        return l.Length > 1 && l[1].Trim().Length > 0 ? l[1].Trim() : null;
    }

    public static void SaveSource(string source, string title)
    {
        Directory.CreateDirectory(AppDir);
        File.WriteAllText(SettingsFile, source + (title != null ? "\r\n" + title : ""));
    }

    public static bool IsLink(string s)
    {
        return s != null && (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             s.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    // Why the source can't be played, or null if it can.
    public static string Problem(string source)
    {
        if (source == null) return "No video chosen yet.\nOpen the screensaver's Settings to pick one.";
        if (!IsLink(source) && !File.Exists(source)) return "Video file not found:\n" + source;
        if (!File.Exists(MpvPath)) return "The mpv player is missing.\nOpen the screensaver's Settings and choose the video again.";
        return null;
    }

    static void Run()
    {
        string source = ReadSource();
        var ctx = new ApplicationContext();
        foreach (var screen in Screen.AllScreens)
            new SaverForm(source, screen.Bounds).Show();
        // Kept in a static field: if the watcher were garbage collected, Windows would call
        // into freed hook code on the next mouse move and the screensaver would crash and freeze.
        watcher = new InputWatcher(delegate { ctx.ExitThread(); });
        watcher.Start();
        Application.Run(ctx);
        MpvRunner.StopAll();
    }

    static InputWatcher watcher;

    // Safety net: whatever goes wrong, never leave frozen fullscreen windows behind.
    static void BailOut()
    {
        try { MpvRunner.StopAll(); } catch { }
        Environment.Exit(1);
    }

    // Small preview in the Screen Saver Settings dialog: mpv draws straight into the dialog's box.
    static void Preview(IntPtr parent)
    {
        string source = ReadSource();
        if (Problem(source) != null) return;
        var ctx = new ApplicationContext();
        new MpvRunner(source, parent, 360, null).Start();
        var t = new System.Windows.Forms.Timer { Interval = 500 };
        t.Tick += delegate { if (!IsWindow(parent)) ctx.ExitThread(); };
        t.Start();
        Application.Run(ctx);
        MpvRunner.StopAll();
    }
}

// Quits on a key press, mouse click, scroll, or a mouse move of more than a few pixels, no matter
// which window has focus (mpv's video windows take the input otherwise). Uses Windows'
// low-level input hooks. Input during the first second is ignored, because starting the
// screensaver itself can produce a tiny bogus mouse movement.
class InputWatcher
{
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x200;

    readonly Action onInput;
    readonly HookProc keyProc, mouseProc; // kept in fields so they aren't garbage collected
    readonly DateTime started = DateTime.UtcNow;
    IntPtr keyHook, mouseHook;
    Point origin;
    bool haveOrigin, fired;

    public InputWatcher(Action onInput)
    {
        this.onInput = onInput;
        keyProc = OnKey;
        mouseProc = OnMouse;
    }

    public void Start()
    {
        IntPtr module = GetModuleHandle(null);
        keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, module, 0);
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, module, 0);
    }

    bool Armed { get { return (DateTime.UtcNow - started).TotalMilliseconds >= 1000; } }

    IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Armed) Fire();
        return CallNextHookEx(keyHook, code, wParam, lParam);
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Armed)
        {
            if (wParam.ToInt32() != WM_MOUSEMOVE) Fire(); // click or scroll
            else
            {
                Point p = new Point(Marshal.ReadInt32(lParam), Marshal.ReadInt32(lParam, 4));
                if (!haveOrigin) { GetCursorPos(out origin); haveOrigin = true; }
                if (Math.Abs(p.X - origin.X) > 10 || Math.Abs(p.Y - origin.Y) > 10) Fire();
            }
        }
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    void Fire()
    {
        if (fired) return;
        fired = true;
        UnhookWindowsHookEx(keyHook);
        UnhookWindowsHookEx(mouseHook);
        // Quit after the hook returns (hooks must answer quickly).
        var t = new System.Windows.Forms.Timer { Interval = 1 };
        t.Tick += delegate { t.Stop(); onInput(); };
        t.Start();
    }
}

// One black fullscreen window per monitor; mpv draws the video inside it.
class SaverForm : Form
{
    string status;
    MpvRunner runner;

    public SaverForm(string source, Rectangle bounds)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        BackColor = Color.Black;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        status = Program.Problem(source) ?? (Program.IsLink(source) ? "Connecting to the live stream..." : "");

        Shown += delegate
        {
            Cursor.Hide();
            if (Program.Problem(source) != null) return;
            runner = new MpvRunner(source, Handle, 1080, SetStatus);
            runner.Start();
        };
        FormClosed += delegate { if (runner != null) runner.Stop(); };
    }

    void SetStatus(string text)
    {
        if (IsDisposed) return;
        try { BeginInvoke(new Action(delegate { status = text; Invalidate(); })); } catch { }
    }

    // Text is painted on the form itself (not a child control), so mpv's video window always covers it.
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (status.Length == 0) return;
        using (var font = new Font("Segoe UI", 18f))
            TextRenderer.DrawText(e.Graphics, status, font, ClientRectangle, Color.Gray,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }
}

// Runs mpv inside a window. Restarts it if it stops (live stream links expire after some hours,
// and the network can drop).
class MpvRunner
{
    readonly string source;
    readonly IntPtr window;
    readonly int maxHeight;
    readonly Action<string> status;
    Process proc;
    System.Threading.Timer retry;
    volatile bool stopped;
    static readonly List<MpvRunner> all = new List<MpvRunner>();

    public MpvRunner(string source, IntPtr window, int maxHeight, Action<string> status)
    {
        this.source = source; this.window = window; this.maxHeight = maxHeight; this.status = status;
        lock (all) all.Add(this);
    }

    public static void StopAll()
    {
        lock (all) foreach (var r in all) r.Stop();
    }

    public void Start() { Launch(); }

    void Launch()
    {
        if (stopped) return;
        bool live = Program.IsLink(source);
        string args =
            "--no-config --wid=" + window.ToInt64() +
            " --hwdec=auto-safe --aid=no --mute=yes --osc=no --osd-level=0" +
            " --no-input-default-bindings --input-vo-keyboard=no --input-cursor=no --cursor-autohide=always" +
            " --panscan=1.0 --keep-open=no --idle=no --really-quiet";
        if (live)
        {
            string fmt = "bv[vcodec^=avc1][height<=" + maxHeight + "]/b[height<=" + maxHeight + "]";
            args += " --cache=yes --demuxer-max-bytes=32MiB --demuxer-max-back-bytes=0" +
                    " \"--ytdl-format=" + fmt + "\"" +
                    " \"--script-opts=ytdl_hook-ytdl_path=" + Program.YtDlpPath + "\"";
        }
        else args += " --ytdl=no --loop-file=inf";
        args += " -- \"" + source.Replace("\"", "") + "\"";

        try
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(Program.MpvPath, args) { UseShellExecute = false, CreateNoWindow = true },
                EnableRaisingEvents = true
            };
            p.Exited += delegate
            {
                if (stopped) return;
                if (status != null)
                    status(live ? "The live stream isn't reachable right now.\nTrying again..."
                                : "Could not play the video.\nTrying again...");
                retry = new System.Threading.Timer(delegate { Launch(); }, null, 10000, Timeout.Infinite);
            };
            p.Start();
            KillWithUs.Add(p);
            proc = p;
        }
        catch (Exception ex)
        {
            if (status != null) status("Could not start mpv:\n" + ex.Message);
        }
    }

    public void Stop()
    {
        stopped = true;
        try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
    }
}

// A Windows "job object": every process added to it is killed automatically when this
// screensaver process ends, even if Windows terminates it abruptly. No orphaned mpv players.
static class KillWithUs
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    static readonly object gate = new object();
    static IntPtr job;

    public static void Add(Process p)
    {
        lock (gate)
        {
            if (job == IntPtr.Zero)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var info = new ExtendedLimits { LimitFlags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9, ref info, Marshal.SizeOf(typeof(ExtendedLimits)));
            }
            AssignProcessToJobObject(job, p.Handle);
        }
    }
}

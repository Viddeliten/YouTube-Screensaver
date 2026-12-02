// Settings window: paste a YouTube link, or pick a video file.
//  - A normal video is downloaded once as H.264 MP4 (hardware-decoded at low power) and looped.
//  - A live stream is saved as a link and played live when the screensaver runs.
// The screensaver plays everything with mpv. yt-dlp and mpv are fetched automatically
// the first time they're needed.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class SettingsForm : Form
{
    static readonly string AppDir = Program.AppDir;            // %APPDATA%\SimpleVideoScreensaver
    static readonly string VideoDir = Path.Combine(AppDir, "videos");
    static readonly string YtDlp = Program.YtDlpPath;

    // H.264 video only, max 1080p (YouTube offers H.264 up to 1080p). No audio: the screensaver is muted.
    const string Format = "bv[vcodec^=avc1][height<=1080][ext=mp4]/b[vcodec^=avc1][ext=mp4]";

    TextBox urlBox;
    Button goBtn, fileBtn, closeBtn;
    Label currentLabel, statusLabel;
    ProgressBar bar;
    Process proc;

    public SettingsForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Simple Video Screensaver - Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 250);
        Font = new Font("Segoe UI", 9F);

        Controls.Add(new Label { Text = "YouTube link (a video, or a live stream to show live):", Location = new Point(16, 18), AutoSize = true });
        urlBox = new TextBox { Location = new Point(16, 40), Width = 420 };
        goBtn = new Button { Text = "Use link", Location = new Point(446, 38), Size = new Size(98, 27) };
        goBtn.Click += delegate { StartWork(); };
        urlBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; StartWork(); } };

        bar = new ProgressBar { Location = new Point(16, 76), Size = new Size(528, 14), Visible = false };
        statusLabel = new Label { Location = new Point(16, 94), Size = new Size(528, 36), ForeColor = Color.DimGray };

        Controls.Add(new Label { Text = "Current video:", Location = new Point(16, 136), AutoSize = true });
        currentLabel = new Label { Location = new Point(16, 156), Size = new Size(528, 36), AutoEllipsis = true };

        fileBtn = new Button { Text = "Choose a file instead...", Location = new Point(16, 208), Size = new Size(170, 27) };
        fileBtn.Click += delegate { ChooseFile(); };
        closeBtn = new Button { Text = "Close", Location = new Point(446, 208), Size = new Size(98, 27) };
        closeBtn.Click += delegate { Close(); };

        Controls.AddRange(new Control[] { urlBox, goBtn, bar, statusLabel, currentLabel, fileBtn, closeBtn });
        CancelButton = closeBtn;
        ResumeLayout(false);

        RemovePartialDownloads();
        ShowCurrent();
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            if (!goBtn.Enabled)
            {
                if (MessageBox.Show(this, "A download is still running. Stop it and close?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
                try { if (proc != null && !proc.HasExited) { proc.Kill(); proc.WaitForExit(3000); } } catch { }
                RemovePartialDownloads();
            }
        };
    }

    // Leftovers from a download that was stopped part-way.
    static void RemovePartialDownloads()
    {
        try
        {
            if (!Directory.Exists(VideoDir)) return;
            foreach (string f in Directory.GetFiles(VideoDir))
                if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }

    void ShowCurrent()
    {
        string src = Program.ReadSource();
        if (src == null) { currentLabel.Text = "(none chosen yet)"; return; }
        if (Program.IsLink(src)) currentLabel.Text = "Live stream: " + (Program.ReadTitle() ?? src);
        else currentLabel.Text = File.Exists(src) ? Path.GetFileName(src) : "(missing) " + src;
        if (!File.Exists(Program.MpvPath)) currentLabel.Text += "\n(video player missing - choose the video again)";
    }

    void ChooseFile()
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Title = "Choose the video for the screensaver";
            dlg.Filter = "Video files|*.mp4;*.m4v;*.mov;*.wmv;*.mkv;*.webm;*.avi|All files|*.*";
            string current = Program.ReadSource();
            if (current != null && !Program.IsLink(current) && File.Exists(current))
            {
                dlg.InitialDirectory = Path.GetDirectoryName(current);
                dlg.FileName = Path.GetFileName(current);
            }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetVideo(dlg.FileName, null);
            statusLabel.Text = "Video set.";
        }
        if (File.Exists(Program.MpvPath)) return;

        // The screensaver plays files with mpv too, so fetch it if this is the first time.
        SetBusy(true);
        var t = new Thread(delegate()
        {
            string error = null;
            try { EnsureMpv(); } catch (Exception ex) { error = ex.Message; }
            BeginInvoke(new Action(delegate
            {
                SetBusy(false);
                ShowCurrent();
                statusLabel.Text = error == null ? "Video set." : "Couldn't download the mpv player: " + error;
            }));
        });
        t.IsBackground = true;
        t.Start();
    }

    // Saves the new choice, and removes the previous video if it was one we downloaded.
    void SetVideo(string source, string title)
    {
        string old = Program.ReadSource();
        Program.SaveSource(source, title);
        if (old != null && !string.Equals(old, source, StringComparison.OrdinalIgnoreCase) &&
            old.StartsWith(VideoDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(old); } catch { }
        }
        ShowCurrent();
    }

    void SetBusy(bool busy)
    {
        goBtn.Enabled = fileBtn.Enabled = urlBox.Enabled = !busy;
        bar.Visible = busy;
        bar.Style = ProgressBarStyle.Marquee;
        bar.Value = 0;
    }

    void Status(string text)
    {
        if (InvokeRequired) { BeginInvoke(new Action<string>(Status), text); return; }
        statusLabel.Text = text;
    }

    void Progress(int pct)
    {
        if (InvokeRequired) { BeginInvoke(new Action<int>(Progress), pct); return; }
        bar.Style = ProgressBarStyle.Continuous;
        bar.Value = Math.Max(0, Math.Min(100, pct));
    }

    void StartWork()
    {
        string url = urlBox.Text.Trim();
        if (!Regex.IsMatch(url, @"^https?://(www\.|m\.|music\.)?(youtube\.com|youtu\.be)/", RegexOptions.IgnoreCase))
        {
            statusLabel.Text = "Paste a YouTube link, like https://www.youtube.com/watch?v=...";
            return;
        }
        SetBusy(true);
        Status("Getting ready...");
        var t = new Thread(delegate() { Worker(url); });
        t.IsBackground = true;
        t.Start();
    }

    void Worker(string url)
    {
        string done = null, error = null;
        string source = null, title = null;
        try
        {
            EnsureYtDlp();
            EnsureMpv();
            Status("Looking up the video...");
            List<string> info = RunCapture("--no-playlist --skip-download --no-warnings --encoding utf-8 " +
                                           "--print live_status --print title \"" + url.Replace("\"", "") + "\"", out error);
            if (info.Count < 2) throw new Exception(error ?? "couldn't read the video's details");
            string live = info[0].Trim();
            title = info[1].Trim();

            if (live == "is_live" || live == "is_upcoming")
            {
                source = url;
                done = live == "is_live"
                    ? "Done. The screensaver will show this live stream live."
                    : "Saved. This stream hasn't started yet; the screensaver will show it once it's live.";
            }
            else
            {
                Directory.CreateDirectory(VideoDir);
                source = Download(url, out error);
                title = null;
                if (source != null) done = "Done. The screensaver will play this video.";
            }
        }
        catch (Exception ex) { error = ex.Message; source = null; }

        BeginInvoke(new Action(delegate
        {
            SetBusy(false);
            if (source != null)
            {
                SetVideo(source, title);
                urlBox.Text = "";
                statusLabel.Text = done;
            }
            else statusLabel.Text = "Failed: " + (error ?? "unknown error");
        }));
    }

    void EnsureYtDlp()
    {
        if (File.Exists(YtDlp))
        {
            // YouTube changes often; keeping yt-dlp current avoids most failures.
            Status("Checking yt-dlp for updates...");
            string ignored;
            RunCapture("-U", out ignored);
            return;
        }
        Status("Downloading yt-dlp (one time only)...");
        Directory.CreateDirectory(AppDir);
        DownloadFile("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", YtDlp + ".part");
        File.Move(YtDlp + ".part", YtDlp);
    }

    // mpv plays live streams (Windows' own player can't). Official Windows builds by shinchiro, linked from mpv.io.
    void EnsureMpv()
    {
        if (File.Exists(Program.MpvPath)) return;
        Status("Finding the mpv video player...");
        string json;
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "SimpleVideoScreensaver");
            json = wc.DownloadString("https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest");
        }
        Match m = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"(https://[^\"]+/mpv-x86_64-\\d{8}-git-[0-9a-f]+\\.7z)\"");
        if (!m.Success) throw new Exception("couldn't find an mpv download on GitHub");

        Status("Downloading the mpv video player (one time only, about 35 MB)...");
        string archive = Path.Combine(AppDir, "mpv-download.7z");
        string tmpDir = Path.Combine(AppDir, "mpv.tmp");
        DownloadFile(m.Groups[1].Value, archive);

        Status("Unpacking mpv...");
        if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        Directory.CreateDirectory(tmpDir);
        var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"),
            "-xf \"" + archive + "\" -C \"" + tmpDir + "\"") { UseShellExecute = false, CreateNoWindow = true });
        p.WaitForExit();
        File.Delete(archive);
        if (!File.Exists(Path.Combine(tmpDir, "mpv.exe"))) throw new Exception("unpacking mpv failed");
        if (Directory.Exists(Program.MpvDir)) Directory.Delete(Program.MpvDir, true);
        Directory.Move(tmpDir, Program.MpvDir);
    }

    void DownloadFile(string url, string target)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "SimpleVideoScreensaver");
            wc.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e) { Progress(e.ProgressPercentage); };
            wc.DownloadFileTaskAsync(new Uri(url), target).Wait();
        }
    }

    // Runs yt-dlp and returns its normal output lines; error gets the last "ERROR:" line, if any.
    List<string> RunCapture(string args, out string error)
    {
        var lines = new List<string>();
        string err = null;
        var p = Process.Start(new ProcessStartInfo(YtDlp, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        });
        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
        {
            if (e.Data != null && e.Data.StartsWith("ERROR:")) err = e.Data.Substring(6).Trim();
        };
        p.BeginErrorReadLine();
        string line;
        while ((line = p.StandardOutput.ReadLine()) != null) lines.Add(line);
        p.WaitForExit();
        error = err;
        return lines;
    }

    string Download(string url, out string error)
    {
        string outTemplate = Path.Combine(VideoDir, "%(title).80B [%(id)s].%(ext)s");
        string args = "--no-playlist --newline --progress --encoding utf-8 " +
                      "-f \"" + Format + "\" -o \"" + outTemplate + "\" " +
                      "--print after_move:filepath \"" + url.Replace("\"", "") + "\"";

        var psi = new ProcessStartInfo(YtDlp, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        string path = null, lastError = null;
        var progress = new Regex(@"\[download\]\s+([\d.]+)%");

        DataReceivedEventHandler onLine = delegate(object s, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            string line = e.Data.Trim();
            Match m = progress.Match(line);
            if (m.Success)
            {
                double pct;
                if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out pct))
                {
                    Progress((int)pct);
                    Status("Downloading... " + line.Substring(line.IndexOf(']') + 1).Trim());
                }
            }
            else if (line.StartsWith("ERROR:")) lastError = line.Substring(6).Trim();
            else if (line.Length > 3 && line[1] == ':' && File.Exists(line)) path = line;
        };

        proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += onLine;
        proc.ErrorDataReceived += onLine;
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.WaitForExit();
        proc.WaitForExit(); // second call waits for the output readers to finish

        if (path == null && lastError == null)
            lastError = proc.ExitCode == 0 ? "no file was produced" : "yt-dlp exit code " + proc.ExitCode;
        error = lastError;
        return path;
    }
}

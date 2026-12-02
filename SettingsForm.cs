// Settings window: paste a YouTube link and download it once, or pick a video file.
// Downloads use yt-dlp (fetched automatically on first use) and are saved as H.264 MP4,
// which the graphics card decodes in its low-power video engine.

using System;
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
    static readonly string AppDir = Program.SettingsDir;            // %APPDATA%\SimpleVideoScreensaver
    static readonly string VideoDir = Path.Combine(AppDir, "videos");
    static readonly string YtDlp = Path.Combine(AppDir, "yt-dlp.exe");

    // H.264 video only, max 1080p (YouTube offers H.264 up to 1080p). No audio: the screensaver is muted.
    const string Format = "bv[vcodec^=avc1][height<=1080][ext=mp4]/b[vcodec^=avc1][ext=mp4]";

    TextBox urlBox;
    Button downloadBtn, fileBtn, closeBtn;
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

        Controls.Add(new Label { Text = "YouTube link:", Location = new Point(16, 18), AutoSize = true });
        urlBox = new TextBox { Location = new Point(16, 40), Width = 420 };
        downloadBtn = new Button { Text = "Download", Location = new Point(446, 38), Size = new Size(98, 27) };
        downloadBtn.Click += delegate { StartDownload(); };
        urlBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; StartDownload(); } };

        bar = new ProgressBar { Location = new Point(16, 76), Size = new Size(528, 14), Visible = false };
        statusLabel = new Label { Location = new Point(16, 94), Size = new Size(528, 36), ForeColor = Color.DimGray };

        Controls.Add(new Label { Text = "Current video:", Location = new Point(16, 136), AutoSize = true });
        currentLabel = new Label { Location = new Point(16, 156), Size = new Size(528, 36), AutoEllipsis = true };

        fileBtn = new Button { Text = "Choose a file instead...", Location = new Point(16, 208), Size = new Size(170, 27) };
        fileBtn.Click += delegate { ChooseFile(); };
        closeBtn = new Button { Text = "Close", Location = new Point(446, 208), Size = new Size(98, 27) };
        closeBtn.Click += delegate { Close(); };

        Controls.AddRange(new Control[] { urlBox, downloadBtn, bar, statusLabel, currentLabel, fileBtn, closeBtn });
        AcceptButton = null;
        CancelButton = closeBtn;
        ResumeLayout(false);

        ShowCurrent();
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            if (proc != null && !proc.HasExited)
            {
                if (MessageBox.Show(this, "A download is still running. Stop it and close?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
                try { proc.Kill(); } catch { }
            }
        };
    }

    void ShowCurrent()
    {
        string p = Program.ReadVideoPath();
        currentLabel.Text = p == null ? "(none chosen yet)" : (File.Exists(p) ? Path.GetFileName(p) : "(missing) " + p);
    }

    void ChooseFile()
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Title = "Choose the video for the screensaver";
            dlg.Filter = "Video files|*.mp4;*.m4v;*.mov;*.wmv;*.mkv;*.webm;*.avi|All files|*.*";
            string current = Program.ReadVideoPath();
            if (current != null && File.Exists(current))
            {
                dlg.InitialDirectory = Path.GetDirectoryName(current);
                dlg.FileName = Path.GetFileName(current);
            }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetVideo(dlg.FileName);
            statusLabel.Text = "Video set.";
        }
    }

    // Saves the new choice, and removes the previous video if it was one we downloaded.
    void SetVideo(string path)
    {
        string old = Program.ReadVideoPath();
        Program.SaveVideoPath(path);
        if (old != null && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase) &&
            old.StartsWith(VideoDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(old); } catch { }
        }
        ShowCurrent();
    }

    void SetBusy(bool busy)
    {
        downloadBtn.Enabled = fileBtn.Enabled = urlBox.Enabled = !busy;
        bar.Visible = busy;
        bar.Style = ProgressBarStyle.Marquee;
        bar.Value = 0;
    }

    void Status(string text)
    {
        if (InvokeRequired) { BeginInvoke(new Action<string>(Status), text); return; }
        statusLabel.Text = text;
    }

    void StartDownload()
    {
        string url = urlBox.Text.Trim();
        if (!Regex.IsMatch(url, @"^https?://(www\.|m\.|music\.)?(youtube\.com|youtu\.be)/", RegexOptions.IgnoreCase))
        {
            statusLabel.Text = "Paste a YouTube link, like https://www.youtube.com/watch?v=...";
            return;
        }
        SetBusy(true);
        Status("Getting ready...");
        var t = new Thread(delegate() { DownloadWorker(url); });
        t.IsBackground = true;
        t.Start();
    }

    void DownloadWorker(string url)
    {
        string result = null, error = null;
        try
        {
            Directory.CreateDirectory(VideoDir);
            EnsureYtDlp();
            result = RunYtDlp(url, out error);
        }
        catch (Exception ex) { error = ex.Message; }

        BeginInvoke(new Action(delegate
        {
            SetBusy(false);
            if (result != null)
            {
                SetVideo(result);
                urlBox.Text = "";
                statusLabel.Text = "Done. The screensaver will play this video.";
            }
            else
            {
                statusLabel.Text = "Download failed: " + (error ?? "unknown error");
            }
        }));
    }

    void EnsureYtDlp()
    {
        if (File.Exists(YtDlp))
        {
            // YouTube changes often; keeping yt-dlp current avoids most download failures.
            Status("Checking downloader for updates...");
            RunQuiet("-U");
            return;
        }
        Status("Downloading yt-dlp (one time only)...");
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        string tmp = YtDlp + ".part";
        using (var wc = new WebClient())
            wc.DownloadFile("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", tmp);
        File.Move(tmp, YtDlp);
    }

    void RunQuiet(string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(YtDlp, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
        }
        catch { }
    }

    string RunYtDlp(string url, out string error)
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
                    BeginInvoke(new Action(delegate
                    {
                        bar.Style = ProgressBarStyle.Continuous;
                        bar.Value = Math.Max(0, Math.Min(100, (int)pct));
                    }));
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
        Status("Looking up the video...");
        proc.WaitForExit();
        proc.WaitForExit(); // second call waits for the output readers to finish

        if (path == null && lastError == null)
            lastError = proc.ExitCode == 0 ? "no file was produced" : "yt-dlp exit code " + proc.ExitCode;
        error = lastError;
        return path;
    }
}

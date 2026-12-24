using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.8.0.0")]
[assembly: AssemblyFileVersion("1.8.0.0")]

internal sealed class ReleaseInfo
{
    internal string TagName;
    internal Version ParsedVersion;
    internal string Title;
    internal string ReleaseNotes;
    internal string HtmlUrl;
    internal string AssetName;
    internal string DownloadUrl;
    internal long AssetSize;
}

internal static class AppUpdater
{
    internal const string CurrentVersion = "1.8.0";
    internal const string RepoConfigFileName = "update-repo.txt";
    // 发布者可直接改成自己的 "用户名/仓库名"，或在程序同目录的 update-repo.txt 中填写
    internal const string DefaultGitHubRepo = "ITZhuang-shiy/Jing-Hua-Login";

    private const string UserAgent = "MCC-Multi-Updater/" + CurrentVersion;
    private static readonly Regex RepoPattern = new Regex(@"\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);

    static AppUpdater()
    {
        // Enable TLS 1.2 (3072) and TLS 1.3 (12288) if supported by the OS for GitHub HTTPS.
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
        catch (NotSupportedException) { }
    }

    internal static string GetConfiguredRepo()
    {
        return GetConfiguredRepo(AppDomain.CurrentDomain.BaseDirectory);
    }

    internal static string GetConfiguredRepo(string baseDir)
    {
        string configPath = Path.Combine(baseDir, RepoConfigFileName);
        if (File.Exists(configPath))
        {
            try
            {
                foreach (string raw in File.ReadAllLines(configPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    string normalized = NormalizeRepo(line);
                    if (normalized != null) return normalized;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return NormalizeRepo(DefaultGitHubRepo);
    }

    internal static string NormalizeRepo(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        trimmed = Regex.Replace(trimmed, @"\Ahttps?://github\.com/", "", RegexOptions.IgnoreCase);
        trimmed = Regex.Replace(trimmed, @"\.git\z", "", RegexOptions.IgnoreCase);
        trimmed = trimmed.Trim('/');
        int slash = trimmed.IndexOf('/');
        if (slash > 0)
        {
            int second = trimmed.IndexOf('/', slash + 1);
            if (second > 0) trimmed = trimmed.Substring(0, second);
        }
        return RepoPattern.IsMatch(trimmed) ? trimmed : null;
    }

    internal static Version ParseVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s.Substring(0, dash);
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s.Substring(0, plus);
        var parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return null;
        int major, minor, build = 0, revision = 0;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major)) return null;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor)) return null;
        if (parts.Length >= 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out build)) return null;
        if (parts.Length >= 4 && !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out revision)) return null;
        return new Version(major, minor, build, revision);
    }

    internal static bool IsNewerVersion(Version remote, Version current)
    {
        if (remote == null || current == null) return false;
        return remote > current;
    }

    internal static ReleaseInfo ParseGitHubReleaseJson(string json)
    {
        var serializer = new JavaScriptSerializer();
        var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
        if (root == null) return null;

        string tag = GetString(root, "tag_name");
        Version parsed = ParseVersion(tag);
        if (parsed == null) return null;

        var info = new ReleaseInfo {
            TagName = tag,
            ParsedVersion = parsed,
            Title = GetString(root, "name"),
            ReleaseNotes = GetString(root, "body"),
            HtmlUrl = GetString(root, "html_url")
        };
        if (string.IsNullOrWhiteSpace(info.Title)) info.Title = tag;

        var assets = root.ContainsKey("assets") ? root["assets"] as IEnumerable : null;
        if (assets != null)
        {
            Dictionary<string, object> best = null;
            int bestRank = -1;
            foreach (object item in assets)
            {
                var asset = item as Dictionary<string, object>;
                if (asset == null) continue;
                string name = GetString(asset, "name");
                string url = GetString(asset, "browser_download_url");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;

                int rank = RankAsset(name);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = asset;
                }
            }
            if (best != null)
            {
                info.AssetName = GetString(best, "name");
                info.DownloadUrl = GetString(best, "browser_download_url");
                info.AssetSize = GetLong(best, "size");
            }
        }
        return info;
    }

    private static int RankAsset(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            if (lower.Contains("update") || lower.Contains("patch")) return 30;
            return 20;
        }
        if (lower == "mcc-multi-proxydiagnostics.exe") return 15;
        if (lower.EndsWith(".exe", StringComparison.Ordinal)) return 10;
        return -1;
    }

    private static string GetString(Dictionary<string, object> map, string key)
    {
        object val;
        return map.TryGetValue(key, out val) && val != null ? Convert.ToString(val, CultureInfo.InvariantCulture) : "";
    }

    private static long GetLong(Dictionary<string, object> map, string key)
    {
        object val;
        if (!map.TryGetValue(key, out val) || val == null) return 0;
        try { return Convert.ToInt64(val, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    internal static ReleaseInfo FetchLatestRelease(string repo, string apiUrlOverride = null)
    {
        string url = apiUrlOverride ?? ("https://api.github.com/repos/" + repo + "/releases/latest");
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = "GET";
        request.UserAgent = UserAgent;
        request.Accept = "application/vnd.github+json";
        request.Timeout = 15000;
        request.ReadWriteTimeout = 15000;
        request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

        using (var response = (HttpWebResponse)request.GetResponse())
        using (var stream = response.GetResponseStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            string json = reader.ReadToEnd();
            return ParseGitHubReleaseJson(json);
        }
    }

    internal static void DownloadFile(string url, string destinationPath, long expectedSize,
        Action<long, long> onProgress, CancellationToken token)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = "GET";
        request.UserAgent = UserAgent;
        request.Timeout = 20000;
        request.ReadWriteTimeout = 30000;
        request.AllowAutoRedirect = true;

        using (var response = (HttpWebResponse)request.GetResponse())
        using (var source = response.GetResponseStream())
        using (var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            long total = response.ContentLength > 0 ? response.ContentLength : expectedSize;
            byte[] buffer = new byte[65536];
            long received = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                target.Write(buffer, 0, read);
                received += read;
                if (onProgress != null) onProgress(received, total);
            }
        }
    }

    internal static void StageDownloadedAsset(string downloadedFile, string assetName, string payloadDir)
    {
        Directory.CreateDirectory(payloadDir);
        byte[] header = new byte[2];
        using (var fs = new FileStream(downloadedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (fs.Read(header, 0, 2) < 2)
                throw new InvalidDataException("下载的更新文件为空或已损坏。");
        }

        string lower = (assetName ?? Path.GetFileName(downloadedFile)).ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            if (header[0] != (byte)'P' || header[1] != (byte)'K')
                throw new InvalidDataException("下载的更新压缩包格式无效。");
            ExtractZipSmart(downloadedFile, payloadDir);
        }
        else if (lower.EndsWith(".exe", StringComparison.Ordinal))
        {
            if (header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new InvalidDataException("下载的可执行文件格式无效。");
            string exeName = Path.GetFileName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(exeName)) exeName = "MCC-Multi-ProxyDiagnostics.exe";
            File.Copy(downloadedFile, Path.Combine(payloadDir, exeName), true);
        }
        else
        {
            throw new InvalidDataException("不支持的更新包类型：" + assetName);
        }
    }

    internal static void ExtractZipSmart(string zipPath, string destinationDir)
    {
        string fullDest = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            string commonRoot = DetectSingleRootFolder(archive);
            int extracted = 0;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string rel = entry.FullName.Replace('/', '\\').TrimStart('\\');
                if (commonRoot != null && rel.StartsWith(commonRoot, StringComparison.OrdinalIgnoreCase))
                    rel = rel.Substring(commonRoot.Length);
                if (string.IsNullOrEmpty(rel)) continue;

                string outPath = Path.GetFullPath(Path.Combine(destinationDir, rel));
                if (!outPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新压缩包包含非法路径：" + entry.FullName);

                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                entry.ExtractToFile(outPath, true);
                extracted++;
            }
            if (extracted == 0)
                throw new InvalidDataException("更新压缩包中未包含可安装文件。");
        }
    }

    private static string DetectSingleRootFolder(ZipArchive archive)
    {
        string root = null;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            string rel = entry.FullName.Replace('/', '\\').TrimStart('\\');
            int slash = rel.IndexOf('\\');
            if (slash <= 0) return null;
            string candidate = rel.Substring(0, slash + 1);
            if (root == null) root = candidate;
            else if (!string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return root;
    }

    internal static void LaunchApplyScript(string stagingDir, string payloadDir, string targetDir, string restartExePath)
    {
        int pid = Process.GetCurrentProcess().Id;
        string scriptPath = Path.Combine(stagingDir, "apply-update.ps1");
        string script =
            "$ErrorActionPreference = 'Stop'\r\n" +
            "$parentPid = " + pid + "\r\n" +
            "$payload = '" + EscapePs(payloadDir) + "'\r\n" +
            "$target = '" + EscapePs(targetDir) + "'\r\n" +
            "$exe = '" + EscapePs(restartExePath) + "'\r\n" +
            "$staging = '" + EscapePs(stagingDir) + "'\r\n" +
            "for ($i = 0; $i -lt 60; $i++) {\r\n" +
            "    if (-not (Get-Process -Id $parentPid -ErrorAction SilentlyContinue)) { break }\r\n" +
            "    Start-Sleep -Milliseconds 250\r\n" +
            "}\r\n" +
            "Start-Sleep -Milliseconds 300\r\n" +
            "$files = Get-ChildItem -Path $payload -Recurse -File\r\n" +
            "foreach ($f in $files) {\r\n" +
            "    $rel = $f.FullName.Substring($payload.Length).TrimStart('\\')\r\n" +
            "    $dest = Join-Path $target $rel\r\n" +
            "    $destDir = Split-Path -Parent $dest\r\n" +
            "    if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Path $destDir -Force | Out-Null }\r\n" +
            "    $copied = $false\r\n" +
            "    for ($attempt = 0; $attempt -lt 10; $attempt++) {\r\n" +
            "        try {\r\n" +
            "            Copy-Item -LiteralPath $f.FullName -Destination $dest -Force\r\n" +
            "            $copied = $true\r\n" +
            "            break\r\n" +
            "        } catch {\r\n" +
            "            Start-Sleep -Milliseconds 500\r\n" +
            "        }\r\n" +
            "    }\r\n" +
            "    if (-not $copied) { throw ('无法覆盖文件: ' + $dest) }\r\n" +
            "}\r\n" +
            "if (Test-Path $exe) { Start-Process -FilePath $exe -WorkingDirectory $target }\r\n" +
            "Start-Sleep -Milliseconds 500\r\n" +
            "Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue\r\n";

        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));

        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + scriptPath + "\"") {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };
        Process.Start(psi);
    }

    private static string EscapePs(string value)
    {
        return (value ?? "").Replace("'", "''");
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        if (bytes >= 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return bytes + " B";
    }
}

internal sealed class UpdateDialog : Form
{
    private readonly ReleaseInfo release;
    private readonly Func<int> activeCountProvider;
    private readonly Action closeAllSessions;
    private readonly ProgressBar progress = new ProgressBar();
    private readonly Label statusLabel = new Label();
    private readonly Button installBtn = WorkspaceTheme.Button("立即更新并重启", true);
    private readonly Button cancelBtn = WorkspaceTheme.Button("稍后再说", false);
    private CancellationTokenSource cts;
    private bool installing;

    internal bool UpdateLaunched { get; private set; }

    internal UpdateDialog(ReleaseInfo release, Func<int> activeCountProvider, Action closeAllSessions)
    {
        this.release = release;
        this.activeCountProvider = activeCountProvider;
        this.closeAllSessions = closeAllSessions;

        Text = "发现新版本 · " + release.TagName;
        StartPosition = FormStartPosition.CenterParent;
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(540, 440);
        MinimumSize = new Size(460, 380);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;

        var form = new TableLayoutPanel { Padding = new Padding(22), RowCount = 6, ColumnCount = 1, Margin = Padding.Empty };
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        form.Controls.Add(new Label {
            Text = "发现新版本：" + release.Title, AutoSize = true,
            Font = WorkspaceTheme.Font(13, FontStyle.Bold), Margin = Padding.Empty
        }, 0, 0);

        string sizeInfo = release.AssetSize > 0 ? "   ·   大小：" + AppUpdater.FormatSize(release.AssetSize) : "";
        form.Controls.Add(new Label {
            Text = "当前版本：v" + AppUpdater.CurrentVersion + "   →   最新版本：" + release.TagName + sizeInfo,
            AutoSize = true, ForeColor = WorkspaceTheme.Muted, Margin = Padding.Empty
        }, 0, 1);

        var notes = new TextBox {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = WorkspaceTheme.Surface, ForeColor = WorkspaceTheme.Ink, BorderStyle = BorderStyle.FixedSingle,
            Text = string.IsNullOrWhiteSpace(release.ReleaseNotes) ? "本次发布未填写更新说明。" : release.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
        };
        form.Controls.Add(notes, 0, 2);

        progress.Dock = DockStyle.Fill;
        progress.Minimum = 0;
        progress.Maximum = 100;
        progress.Visible = false;
        form.Controls.Add(progress, 0, 3);

        statusLabel.Dock = DockStyle.Fill;
        statusLabel.ForeColor = WorkspaceTheme.Muted;
        statusLabel.Text = string.IsNullOrEmpty(release.DownloadUrl)
            ? "该 Release 未附带可安装的 .zip 或 .exe 文件。"
            : "点击「立即更新并重启」将自动下载、覆盖并重启启动器。";
        form.Controls.Add(statusLabel, 0, 4);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        installBtn.Enabled = !string.IsNullOrEmpty(release.DownloadUrl);
        installBtn.Click += StartInstall;
        cancelBtn.Click += delegate {
            if (installing && cts != null) cts.Cancel();
            else { DialogResult = DialogResult.Cancel; Close(); }
        };
        actions.Controls.Add(installBtn);
        actions.Controls.Add(cancelBtn);
        if (!string.IsNullOrEmpty(release.HtmlUrl))
        {
            var openPage = WorkspaceTheme.Button("查看发布页", false);
            openPage.Click += delegate {
                try { Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true }); }
                catch { }
            };
            actions.Controls.Add(openPage);
        }
        form.Controls.Add(actions, 0, 5);

        Controls.Add(WorkspaceTheme.Card(form));
        AcceptButton = installBtn;
        CancelButton = cancelBtn;
    }

    private async void StartInstall(object sender, EventArgs args)
    {
        if (installing) return;
        int running = activeCountProvider != null ? activeCountProvider() : 0;
        if (running > 0)
        {
            var confirm = MessageBox.Show(this,
                "当前有 " + running + " 个账号正在运行或等待重连。\n安装更新将先关闭所有会话并重启程序，是否继续？",
                "确认更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;
        }

        installing = true;
        installBtn.Enabled = false;
        cancelBtn.Text = "取消下载";
        progress.Visible = true;
        progress.Style = ProgressBarStyle.Continuous;
        progress.Value = 0;
        statusLabel.ForeColor = WorkspaceTheme.Accent;
        statusLabel.Text = "正在下载 " + release.AssetName + "…";
        cts = new CancellationTokenSource();

        string stagingDir = Path.Combine(Path.GetTempPath(), "MccMultiUpdate-" + Guid.NewGuid().ToString("N"));
        string downloadPath = Path.Combine(stagingDir, release.AssetName);
        string payloadDir = Path.Combine(stagingDir, "payload");

        try
        {
            Directory.CreateDirectory(stagingDir);
            await Task.Run(delegate {
                AppUpdater.DownloadFile(release.DownloadUrl, downloadPath, release.AssetSize, delegate(long received, long total) {
                    if (IsDisposed || Disposing) return;
                    try
                    {
                        BeginInvoke(new Action(delegate {
                            if (total > 0)
                            {
                                int pct = (int)Math.Min(100, received * 100 / total);
                                progress.Style = ProgressBarStyle.Continuous;
                                progress.Value = pct;
                                statusLabel.Text = "正在下载…" + pct + "% (" + AppUpdater.FormatSize(received) + " / " + AppUpdater.FormatSize(total) + ")";
                            }
                            else
                            {
                                progress.Style = ProgressBarStyle.Marquee;
                                statusLabel.Text = "正在下载…" + AppUpdater.FormatSize(received);
                            }
                        }));
                    }
                    catch (InvalidOperationException) { }
                }, cts.Token);

                if (!IsDisposed && !Disposing)
                {
                    try
                    {
                        BeginInvoke(new Action(delegate {
                            progress.Style = ProgressBarStyle.Marquee;
                            statusLabel.Text = "正在校验并解压更新包…";
                        }));
                    }
                    catch (InvalidOperationException) { }
                }
                AppUpdater.StageDownloadedAsset(downloadPath, release.AssetName, payloadDir);
            });

            if (closeAllSessions != null) closeAllSessions();
            string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string exePath = Assembly.GetExecutingAssembly().Location;
            AppUpdater.LaunchApplyScript(stagingDir, payloadDir, appDir, exePath);
            UpdateLaunched = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            CleanupStaging(stagingDir);
            statusLabel.ForeColor = WorkspaceTheme.Muted;
            statusLabel.Text = "已取消下载。";
            ResetUi();
        }
        catch (Exception ex)
        {
            CleanupStaging(stagingDir);
            statusLabel.ForeColor = WorkspaceTheme.Alert;
            statusLabel.Text = "更新失败：" + ex.Message;
            ResetUi();
        }
    }

    private void ResetUi()
    {
        installing = false;
        installBtn.Enabled = true;
        cancelBtn.Text = "稍后再说";
        progress.Visible = false;
        if (cts != null) { cts.Dispose(); cts = null; }
    }

    private static void CleanupStaging(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (installing && !UpdateLaunched)
        {
            if (cts != null) cts.Cancel();
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }
}

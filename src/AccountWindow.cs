using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

sealed class AccountWindow : Form
{
    private const string ClientFile = "MinecraftClient-Movement.exe";
    internal const string ServerHost = "jhsy.mcone.cc";
    internal const int ServerPort = 25565;
    internal const string LoginMarker = "[MCC] [DragonCoreTransfer] DC_TRANSFER_WAIT_LOGIN";
    internal static readonly TimeSpan DefaultReconnectDelay = TimeSpan.FromMinutes(5);
    private readonly RichTextBox log = new RichTextBox();
    private readonly Label status = new Label();
    private readonly bool autoWalkEnabled;
    private readonly bool autoReconnectEnabled;
    private readonly Timer startupTimer = new Timer();
    private readonly Timer reconnectTimer = new Timer();
    private readonly Timer statusRestoreTimer = new Timer();
    private string steadyStatus = "已登录 · 考古二区";
    private Process child;
    private string temp;
    private string control;
    private bool walkRequested;
    private bool mailing;
    private bool compressing;
    private string loginPassword;
    private string pendingPassword;
    private TextWriter input;
    private bool duplicate;
    private bool authFailed;
    private bool transportConnected;
    private bool joined;
    private bool forceShutdown;
    private bool closing;
    private string startupFailure;
    private string disconnectReason;
    private DateTime reconnectAt;
    private bool started;
    internal bool Ended { get; private set; }
    internal bool IsInTargetServer { get; private set; }
    internal bool WaitingReconnect { get { return reconnectAt != DateTime.MinValue; } }
    internal string AccountName { get; private set; }
    internal string SessionStatus { get { return status.Text; } }
    internal event EventHandler SessionChanged;

    public AccountWindow(string accountName, string password, bool walk, bool reconnect = true)
    {
        AccountName = accountName;
        loginPassword = password;
        pendingPassword = password;
        autoWalkEnabled = walk;
        autoReconnectEnabled = reconnect;
        Text = "MCC · " + accountName;
        Width = 880;
        Height = 620;
        MinimumSize = new Size(560, 380);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;
        Font = WorkspaceTheme.Font(10);

        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 2
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        var heading = new Label {
            Text = accountName, AutoSize = true, Font = WorkspaceTheme.Font(21, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 5)
        };
        header.Controls.Add(heading);
        header.SetFlowBreak(heading, true);

        status.AutoSize = true;
        status.Margin = new Padding(0, 0, 16, 12);
        status.ForeColor = WorkspaceTheme.Muted;
        status.Text = "正在启动 MCC…";
        header.Controls.Add(status);

        var hint = new Label {
            Text = "关闭此窗口仅隐藏日志，账号继续在后台运行", AutoSize = true,
            Font = WorkspaceTheme.Font(9), ForeColor = WorkspaceTheme.Muted,
            Margin = new Padding(0, 2, 0, 12)
        };
        header.Controls.Add(hint);
        layout.Controls.Add(header, 0, 0);

        log.ReadOnly = true;
        log.TabStop = false;
        log.Dock = DockStyle.Fill;
        log.BackColor = WorkspaceTheme.Surface;
        log.ForeColor = ForeColor;
        log.BorderStyle = BorderStyle.None;
        log.Font = WorkspaceTheme.Font(10);
        log.AccessibleName = "会话日志";
        var logBody = new TableLayoutPanel { BackColor = Color.Transparent, Padding = new Padding(16), ColumnCount = 1, RowCount = 2 };
        logBody.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        logBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        logBody.Controls.Add(new Label {
            Text = "会话日志", AutoSize = true, ForeColor = WorkspaceTheme.Muted, Margin = Padding.Empty
        }, 0, 0);
        logBody.Controls.Add(log, 0, 1);
        layout.Controls.Add(WorkspaceTheme.Card(logBody), 0, 1);
        Controls.Add(layout);

        Shown += delegate { StartMcc(); };
        startupTimer.Interval = 35000;
        startupTimer.Tick += delegate { HandleStartupTimeout(); };
        reconnectTimer.Interval = 1000;
        reconnectTimer.Tick += delegate { TickReconnect(); };
        statusRestoreTimer.Interval = 8000;
        statusRestoreTimer.Tick += delegate { RestoreSteadyStatus(); };
    }

    internal static bool ShouldAutoReconnect(bool autoReconnectEnabled, bool isClosing, bool isDuplicate, bool isAuthFailed)
    {
        return autoReconnectEnabled && !isClosing && !isDuplicate && !isAuthFailed;
    }

    internal static string FormatReconnectCountdown(TimeSpan remaining)
    {
        int totalSeconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
        int minutes = totalSeconds / 60;
        int seconds = totalSeconds % 60;
        return minutes > 0
            ? minutes + "分" + seconds.ToString("00") + "秒"
            : seconds + "秒";
    }

    private static string ShortDisconnectLabel(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return "已断开";
        int split = reason.IndexOf(" · ", StringComparison.Ordinal);
        return split < 0 ? reason : reason.Substring(0, split);
    }

    internal void ShowSession(Form owner)
    {
        if (IsDisposed) return;
        if (!Visible)
        {
            if (Owner == null) Show(owner);
            else Show();
        }
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
        Activate();
    }

    internal void Shutdown()
    {
        forceShutdown = true;
        if (!IsDisposed) Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!forceShutdown && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    private void ScheduleReconnect(string reason)
    {
        disconnectReason = reason;
        Ended = false;
        reconnectAt = DateTime.UtcNow + DefaultReconnectDelay;
        AddLine("[自动重连] " + reason + "，将于 5 分钟后自动重连。");
        UpdateReconnectStatus();
        reconnectTimer.Start();
    }

    private void UpdateReconnectStatus()
    {
        if (!WaitingReconnect) return;
        TimeSpan remaining = reconnectAt - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            ReconnectNow();
            return;
        }
        SetStatus(ShortDisconnectLabel(disconnectReason) + " · " + FormatReconnectCountdown(remaining) + "后重连");
    }

    private void TickReconnect()
    {
        if (closing || !WaitingReconnect)
        {
            reconnectTimer.Stop();
            return;
        }
        UpdateReconnectStatus();
    }

    internal void ReconnectNow()
    {
        if (closing || string.IsNullOrEmpty(loginPassword)) return;
        reconnectTimer.Stop();
        statusRestoreTimer.Stop();
        reconnectAt = DateTime.MinValue;
        steadyStatus = "已登录 · 考古二区";
        CleanupChildAndTemp();
        pendingPassword = loginPassword;
        duplicate = false;
        authFailed = false;
        transportConnected = false;
        joined = false;
        IsInTargetServer = false;
        mailing = false;
        compressing = false;
        walkRequested = false;
        startupFailure = null;
        disconnectReason = null;
        Ended = false;
        started = false;
        AddLine("[自动重连] 正在重新连接服务器…");
        StartMcc();
    }

    private void StartMcc()
    {
        if (started) return;
        started = true;
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ClientFile);

        try
        {
            temp = Path.Combine(Path.GetTempPath(), "MccWasd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DragonCoreTransfer.cs"),
                Path.Combine(temp, "DragonCoreTransfer.cs"));
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ArchaeologyWalk.cs"),
                Path.Combine(temp, "ArchaeologyWalk.cs"));
            string mailScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MailItems.cs");
            if (File.Exists(mailScript))
                File.Copy(mailScript, Path.Combine(temp, "MailItems.cs"));
            string compressScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CompressOre.cs");
            if (File.Exists(compressScript))
                File.Copy(compressScript, Path.Combine(temp, "CompressOre.cs"));
            File.WriteAllText(Path.Combine(temp, "MinecraftClient.ini"), BuildConfiguration(AccountName), new UTF8Encoding(false));
            control = Path.Combine(temp, "keys.txt");
            File.WriteAllText(control, "0", Encoding.ASCII);

            var start = new ProcessStartInfo(exe, "BasicIO-NoColor") {
                WorkingDirectory = temp, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables["MCC_MANUAL_MOVEMENT_FILE"] = control;
            start.EnvironmentVariables.Remove("MCC_SOCKS5_HOST");
            start.EnvironmentVariables.Remove("MCC_SOCKS5_PORT");
            start.EnvironmentVariables.Remove("MCC_SOCKS5_USERNAME");
            start.EnvironmentVariables.Remove("MCC_SOCKS5_PASSWORD");
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            child = process;
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args) {
                if (ReferenceEquals(child, process)) Receive(args.Data);
            };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args) {
                if (ReferenceEquals(child, process)) Receive(args.Data);
            };
            process.Exited += delegate { OnUi(delegate {
                if (!ReferenceEquals(child, process)) return;
                process.WaitForExit();
                BeginInvoke(new Action(delegate {
                    if (!ReferenceEquals(child, process)) return;
                    pendingPassword = null;
                    IsInTargetServer = false;
                    mailing = false;
                    compressing = false;
                    startupTimer.Stop();
                    statusRestoreTimer.Stop();
                    steadyStatus = "已登录 · 考古二区";
                    string reason = duplicate ? "此账号已登录" :
                        startupFailure ?? (status.Text.StartsWith("登录失败") ? status.Text : "已断开");
                    disconnectReason = reason;
                    if (ShouldAutoReconnect(autoReconnectEnabled, closing, duplicate, authFailed))
                    {
                        ScheduleReconnect(reason);
                    }
                    else
                    {
                        Ended = true;
                        SetStatus(reason, true);
                    }
                }));
            }); };
            process.Start();
            input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
            SetStatus("正在连接游戏服务器…");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            startupTimer.Start();
        }
        catch (Exception ex)
        {
            pendingPassword = null;
            Ended = true;
            startupTimer.Stop();
            SetStatus("启动失败", true);
            AddLine(ex.Message);
        }
    }

    private void HandleStartupTimeout()
    {
        startupTimer.Stop();
        if (joined || Ended || child == null || child.HasExited) return;
        pendingPassword = null;
        startupFailure = transportConnected ? "登录超时 · 游戏服务器未完成握手" : "连接超时 · 游戏服务器无响应";
        AddLine(startupFailure);
        SetStatus(startupFailure);
        try { child.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal void StartInBackground(Form owner)
    {
        Owner = owner;
        // The window handle receives process events while the session stays hidden.
        CreateHandle();
        StartMcc();
    }

    internal static string BuildConfiguration(string username)
    {
        if (!AccountManager.IsValidUsername(username))
            throw new ArgumentException("无效用户名", "username");
        return "[Main.General]\nAccount = { Login = \"" + username + "\", Password = \"-\" }\n"
            + "Server = { Host = \"" + ServerHost + "\", Port = " + ServerPort + " }\n"
            + "[Main.Advanced]\nMinecraftVersion = \"1.12.2\"\nTerrainAndMovements = false\nInventoryHandling = true\nEntityHandling = true\n"
            + "ExitOnFailure = true\nEnableSentry = false\nSessionCache = \"none\"\n"
            + "[ChatBot.ScriptScheduler]\nEnabled = true\n"
            + "[[ChatBot.ScriptScheduler.TaskList]]\nTask_Name = \"DragonCoreTransfer\"\n"
            + "Trigger_On_Login = true\nAction = \"script DragonCoreTransfer.cs\"\n";
    }

    internal bool TriggerCompressOre(out string error)
    {
        error = null;
        if (Ended || WaitingReconnect || child == null || child.HasExited)
        {
            error = "账号当前未在线。";
            return false;
        }
        if (!IsInTargetServer)
        {
            error = "账号尚未进入考古二区。";
            return false;
        }
        if (compressing || mailing)
        {
            error = "当前账号正在执行换矿或邮寄，请稍候。";
            return false;
        }
        if (string.IsNullOrEmpty(temp) || !File.Exists(Path.Combine(temp, "CompressOre.cs")))
        {
            error = "缺少换矿脚本 CompressOre.cs，请检查程序目录。";
            return false;
        }

        compressing = true;
        SetStatus("已登录 · 正在回城换矿…");
        WriteInput("/script CompressOre.cs");
        return true;
    }

    internal bool TriggerMail(string recipient, string itemKeywords, out string error)
    {
        error = null;
        if (Ended || WaitingReconnect || child == null || child.HasExited)
        {
            error = "账号当前未在线。";
            return false;
        }
        if (!IsInTargetServer)
        {
            error = "账号尚未进入考古二区。";
            return false;
        }
        if (mailing || compressing)
        {
            error = "当前账号正在执行邮寄或换矿，请稍候。";
            return false;
        }
        if (string.Equals(recipient, AccountName, StringComparison.OrdinalIgnoreCase))
        {
            error = "不能给当前账号自己发邮件。";
            return false;
        }
        if (string.IsNullOrEmpty(temp) || !File.Exists(Path.Combine(temp, "MailItems.cs")))
        {
            error = "缺少邮寄脚本 MailItems.cs，请检查程序目录。";
            return false;
        }

        try
        {
            string payload = recipient.Trim() + "\n" + (string.IsNullOrWhiteSpace(itemKeywords) ? "红铭碎末" : itemKeywords.Trim());
            File.WriteAllText(Path.Combine(temp, "mail-request.txt"), payload, new UTF8Encoding(false));
        }
        catch (IOException ex)
        {
            error = "写入邮寄参数失败：" + ex.Message;
            return false;
        }

        mailing = true;
        SetStatus("已登录 · 正在邮寄给 " + recipient.Trim() + "…");
        WriteInput("/script MailItems.cs");
        return true;
    }

    private void ScheduleStatusRestore()
    {
        if (closing || Ended || WaitingReconnect || !IsInTargetServer) return;
        statusRestoreTimer.Stop();
        statusRestoreTimer.Start();
    }

    private void RestoreSteadyStatus()
    {
        statusRestoreTimer.Stop();
        if (closing || Ended || WaitingReconnect || !IsInTargetServer || mailing || compressing) return;
        SetStatus(steadyStatus);
    }

    private void SetStatus(string value, bool notifyUnchanged = false)
    {
        statusRestoreTimer.Stop();
        if (status.Text == value && !notifyUnchanged) return;
        status.Text = value;
        if (SessionChanged != null) SessionChanged(this, EventArgs.Empty);
    }

    private void OnUi(Action action)
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private void Receive(string line)
    {
        if (line == null) return;
        OnUi(delegate {
            AddLine(line);
            string message = Regex.Replace(line, @"§[0-9A-FK-ORa-fk-or]", "").Trim();
            if (message == "[MCC] Version is supported.")
            {
                transportConnected = true;
                SetStatus("服务器已连通 · 等待游戏登录…");
            }
            if (!joined && transportConnected && message.StartsWith("[ERROR] SocketException:", StringComparison.Ordinal))
            {
                startupFailure = "连接中断 · 游戏登录握手未完成";
                SetStatus(startupFailure);
            }
            if (message == "[MCC] Server was successfully joined.")
            {
                joined = true;
                startupTimer.Stop();
                SetStatus("已连接 · 等待服务器登录验证…");
            }
            if (Regex.IsMatch(message, @"(?i)^(?:\[MCC\]\s*)?(?:multiplayer\.disconnect\.duplicate_login|you (?:logged in from another location|are already (?:connected|online|logged in))|already connected|(?:\[玩家系统\]\s*)?(?:该|此|这个)?(?:账号|帳號|玩家).{0,16}(?:已经在线|已在线|已经登录|已登入))"))
            {
                duplicate = true;
                SetStatus("此账号已登录");
            }
            if (message == LoginMarker)
            {
                joined = true;
                startupTimer.Stop();
                walkRequested = false;
                if (pendingPassword != null)
                {
                    string login = pendingPassword;
                    pendingPassword = null;
                    SetStatus("正在验证服务器密码…");
                    WriteInput("/send /login " + login);
                }
            }
            if (message.StartsWith("[玩家系统] 已成功登录", StringComparison.Ordinal) ||
                message.StartsWith("[玩家系统] 你已经登陆过了", StringComparison.Ordinal))
                SetStatus("已登录 · 正在选择考古二区");
            if (message.StartsWith("[玩家系统]", StringComparison.Ordinal) &&
                Regex.IsMatch(message, "密码(?:错误|不正确|不匹配)|错误的密码|密码有误|未注册"))
            {
                authFailed = true;
                SetStatus("登录失败 · 请检查密码或注册状态");
            }
            if (message == "[MCC] [DragonCoreTransfer] DC_TRANSFER_NO_LOGIN_CONFIRMATION" &&
                !duplicate && !status.Text.StartsWith("登录失败"))
                SetStatus("登录失败 · 服务器未确认");
            if (message == "[MCC] [DragonCoreTransfer] DC_TRANSFER_NO_CONFIRMATION" ||
                message == "[MCC] [DragonCoreTransfer] DC_TRANSFER_SEND_FAILED")
                SetStatus("已登录 · 未能进入考古二区");
            if (line.Contains("DC_TRANSFER_CONFIRMED"))
            {
                IsInTargetServer = true;
                steadyStatus = "已登录 · 考古二区";
                SetStatus(steadyStatus);
                if (autoWalkEnabled && !walkRequested)
                {
                    if (File.Exists(Path.Combine(temp, "ArchaeologyWalk.cs")))
                    {
                        walkRequested = true;
                        SetStatus("已登录 · 等待考古二区地形");
                        WriteInput("/script ArchaeologyWalk.cs");
                    }
                }
            }
            if (line.Contains("MCC_ORE_STARTED") || line.Contains("MCC_ORE_RETURNING_SPAWN"))
            {
                compressing = true;
                SetStatus("已登录 · 正在回城换矿…");
            }
            if (line.Contains("MCC_ORE_WALKING_NPC")) SetStatus("已登录 · 正在前往压缩NPC…");
            if (line.Contains("MCC_ORE_EXCHANGE_CLICKED")) SetStatus("已登录 · 正在智能兑换红铭碎末…");
            if (line.Contains("MCC_ORE_DONE"))
            {
                compressing = false;
                int idx = line.IndexOf("MCC_ORE_DONE", StringComparison.Ordinal);
                string summary = line.Substring(idx + "MCC_ORE_DONE".Length).Trim();
                SetStatus(summary.Length > 0 ? "已登录 · " + summary : "已登录 · 换矿完成");
                ScheduleStatusRestore();
                if (autoWalkEnabled && File.Exists(Path.Combine(temp, "ArchaeologyWalk.cs")))
                {
                    walkRequested = true;
                    WriteInput("/script ArchaeologyWalk.cs");
                }
            }
            if (line.Contains("MCC_ORE_FAILED"))
            {
                compressing = false;
                int idx = line.IndexOf("MCC_ORE_FAILED", StringComparison.Ordinal);
                string detail = line.Substring(idx + "MCC_ORE_FAILED".Length).Trim();
                SetStatus(detail.Length > 0 ? "已登录 · 换矿失败(" + detail + ")" : "已登录 · 换矿失败");
                ScheduleStatusRestore();
            }
            if (line.Contains("MCC_MAIL_STARTED"))
            {
                mailing = true;
                SetStatus("已登录 · 正在邮寄…");
            }
            if (line.Contains("MCC_MAIL_WITHDRAWING"))
                SetStatus("已登录 · 正在从储物空间取出物品…");
            if (line.Contains("MCC_MAIL_DONE"))
            {
                mailing = false;
                var m = Regex.Match(line, @"mails=(\d+)\s+items=(\d+)");
                SetStatus(m.Success
                    ? "已登录 · 已邮寄 " + m.Groups[1].Value + " 封 (" + m.Groups[2].Value + " 个)"
                    : "已登录 · 邮寄完成");
                ScheduleStatusRestore();
            }
            if (line.Contains("MCC_MAIL_NO_ITEMS"))
            {
                mailing = false;
                SetStatus("已登录 · 储物空间与背包均无匹配物品");
                ScheduleStatusRestore();
            }
            if (line.Contains("MCC_MAIL_SKIP_SELF"))
            {
                mailing = false;
                SetStatus("已登录 · 跳过收件人本人");
                ScheduleStatusRestore();
            }
            if (line.Contains("MCC_MAIL_FAILED"))
            {
                mailing = false;
                int idx = line.IndexOf("MCC_MAIL_FAILED", StringComparison.Ordinal);
                string detail = line.Substring(idx + "MCC_MAIL_FAILED".Length).Trim();
                SetStatus(detail.Length > 0 ? "已登录 · 邮寄失败(" + detail + ")" : "已登录 · 邮寄失败");
                ScheduleStatusRestore();
            }
            if (line.Contains("MCC_AUTO_WALK_STARTED")) SetStatus("已登录 · 正在前往 48 / 70 / 102");
            if (line.Contains("MCC_AUTO_WALK_ARRIVED"))
            {
                steadyStatus = "已登录 · 已到达挂机点";
                SetStatus(steadyStatus);
            }
            if (line.Contains("MCC_AUTO_WALK_SPECTATOR_CONTINUING")) SetStatus("已登录 · 旁观模式续走");
            if (line.Contains("MCC_AUTO_WALK_STOPPED")) SetStatus("已登录 · 自动走路已停止");
            if (line.Contains("MCC_AUTO_WALK_NO_PATH")) SetStatus("已登录 · 未找到可步行路线");
            if (line.Contains("MCC_AUTO_WALK_NO_TERRAIN")) SetStatus("已登录 · 等待区块超时");
        });
    }

    private void AddLine(string line)
    {
        line = Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]", "");
        line = Regex.Replace(line, @"(?i)/(login|register)\s+\S+", "/$1 [已隐藏]");
        if (log.TextLength > 150000)
        {
            log.Select(0, 70000);
            log.SelectedText = "";
        }
        log.AppendText(line + Environment.NewLine);
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
    }

    private void WriteInput(string value)
    {
        if (child == null || input == null || child.HasExited) return;
        try { input.WriteLine(value); input.Flush(); }
        catch (IOException) { SetStatus("与 MCC 的连接已关闭"); }
    }

    private void CleanupChildAndTemp()
    {
        if (child != null)
        {
            var oldChild = child;
            child = null;
            try
            {
                if (input != null && !oldChild.HasExited)
                {
                    input.WriteLine("/quit");
                    input.Flush();
                }
                if (!oldChild.WaitForExit(900)) oldChild.Kill();
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            finally { oldChild.Dispose(); }
        }
        input = null;
        control = null;
        if (temp != null)
        {
            string oldTemp = temp;
            temp = null;
            try
            {
                string path = Path.GetFullPath(oldTemp);
                string root = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(path).StartsWith("MccWasd-", StringComparison.Ordinal) && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        closing = true;
        reconnectTimer.Stop();
        reconnectTimer.Dispose();
        statusRestoreTimer.Stop();
        statusRestoreTimer.Dispose();
        reconnectAt = DateTime.MinValue;
        startupTimer.Dispose();
        pendingPassword = null;
        loginPassword = null;
        CleanupChildAndTemp();
        base.OnFormClosed(e);
    }
}

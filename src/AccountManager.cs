using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class AccountManager : Form
{
    private readonly Label sessionCount = new Label();
    private readonly Label empty = new Label();
    private readonly ImageList rowHeight = new ImageList();
    private readonly TextBox username = new TextBox();
    private readonly TextBox password = new TextBox();
    private readonly TextBox mailRecipient = new TextBox();
    private readonly TextBox mailItems = new TextBox();
    private readonly CheckBox autoWalk = new CheckBox();
    private readonly CheckBox autoReconnect = new CheckBox();
    private readonly CheckBox remember = new CheckBox();
    private readonly ListView sessions = new ListView();
    private readonly ListView savedList = new ListView();
    private readonly Label savedEmpty = new Label();
    private readonly TabControl views = new TabControl();
    private readonly Label feedback = new Label();
    private readonly Dictionary<string, AccountWindow> accounts =
        new Dictionary<string, AccountWindow>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<AccountWindow> checkedAccounts = new HashSet<AccountWindow>();
    private readonly Queue<string> zoneBag = new Queue<string>();
    private readonly Random zoneRng = new Random();
    private Button showSessionBtn;
    private Button logoutSessionBtn;
    private LinkLabel selectAllSessionsLink;
    private LinkLabel invertSessionsLink;
    private readonly CredentialStore vault;
    private readonly ProtectedSettingsFile mailSettingsFile;
    private Dictionary<string, string> savedAccounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private bool vaultUnavailable;
    private bool checkingUpdate;
    private static int cleanedOrphansOnStart;

    [STAThread]
    private static void Main()
    {
        bool acquired;
        using (var mutex = new Mutex(true, @"Local\MCC-MultiAccount-jhsy", out acquired))
        {
            if (!acquired)
            {
                MessageBox.Show("多账号登录窗口已打开，请使用已经打开的窗口。", "MCC 多账号",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) {
                LogCrash("UIThreadException", e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) {
                LogCrash("UnhandledException(terminating=" + e.IsTerminating + ")", e.ExceptionObject as Exception);
                if (e.IsTerminating) ChildProcessJob.Shared.Dispose();
            };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e) {
                LogCrash("UnobservedTaskException", e.Exception);
                e.SetObserved();
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!EnsureDisclaimerAccepted(UserFile("disclaimer-accepted.txt")))
            {
                mutex.ReleaseMutex();
                return;
            }

            cleanedOrphansOnStart = ChildProcessJob.CleanupOrphanClients(AppDomain.CurrentDomain.BaseDirectory);

            try
            {
                Application.Run(new AccountManager());
            }
            finally
            {
                ChildProcessJob.Shared.Dispose();
                mutex.ReleaseMutex();
            }
        }
    }

    internal static bool EnsureDisclaimerAccepted(string markerPath)
    {
        try
        {
            if (File.Exists(markerPath)) return true;
        }
        catch { }

        using (var dialog = CreateDisclaimerDialog())
        {
            if (dialog.ShowDialog() != DialogResult.OK)
                return false;
        }

        try
        {
            string dir = Path.GetDirectoryName(markerPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(markerPath,
                "accepted=1\r\ntime=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n",
                new System.Text.UTF8Encoding(false));
        }
        catch { }
        return true;
    }

    internal static Form CreateDisclaimerDialog()
    {
        var dialog = new Form {
            Text = "使用免责声明",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true,
            ClientSize = new Size(490, 290),
            BackColor = WorkspaceTheme.Canvas,
            ForeColor = WorkspaceTheme.Ink,
            Font = WorkspaceTheme.Font(10)
        };

        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(22, 18, 22, 18), ColumnCount = 1, RowCount = 3
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

        var heading = new Label {
            Text = "使用免责声明", AutoSize = true, Font = WorkspaceTheme.Font(15, FontStyle.Bold),
            ForeColor = WorkspaceTheme.Ink, Margin = Padding.Empty
        };
        layout.Controls.Add(heading, 0, 0);

        var bodyPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 12), BackColor = Color.Transparent };
        var body = new Label {
            Dock = DockStyle.Fill,
            ForeColor = WorkspaceTheme.Ink,
            Font = WorkspaceTheme.Font(9.5f),
            Text = "本工具免费仅供学习交流，账号密码仅加密保存在你本地电脑，不上传任何数据。\r\n\r\n"
                 + "使用本工具产生的任何后果（包括但不限于封号、封 IP、掉线、物品/邮件误寄损失、电脑环境异常等）均由使用者自行承担，与作者无关。\r\n\r\n"
                 + "严禁倒卖或恶意破坏服务器。点击「我已阅读并同意」后方可进入软件，如不同意请关闭并删除本工具。"
        };
        bodyPanel.Controls.Add(body);
        layout.Controls.Add(WorkspaceTheme.Card(bodyPanel), 0, 1);

        var actions = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = new Padding(0, 10, 0, 0), Padding = Padding.Empty
        };
        var accept = WorkspaceTheme.Button("我已阅读并同意", true);
        accept.DialogResult = DialogResult.OK;
        accept.Margin = Padding.Empty;
        var decline = WorkspaceTheme.Button("拒绝并退出", false);
        decline.DialogResult = DialogResult.Cancel;
        decline.Margin = new Padding(0, 0, 10, 0);
        actions.Controls.Add(accept);
        actions.Controls.Add(decline);
        layout.Controls.Add(actions, 0, 2);

        dialog.Controls.Add(layout);
        dialog.AcceptButton = accept;
        dialog.CancelButton = decline;
        return dialog;
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            string path = UserFile("crash.log");
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                File.Delete(path);
            string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + source + Environment.NewLine
                + (ex != null ? ex.ToString() : "(no exception object)") + Environment.NewLine
                + "----------------------------------------" + Environment.NewLine;
            File.AppendAllText(path, entry, new System.Text.UTF8Encoding(false));
        }
        catch { }
    }

    internal AccountManager() : this(new CredentialStore(UserFile("accounts.dat")))
    {
    }

    private static string UserFile(string name)
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MccMulti", name);
    }

    internal AccountManager(CredentialStore vault)
    {
        this.vault = vault;
        this.mailSettingsFile = new ProtectedSettingsFile(UserFile("mail-settings.dat"), "MCC.MultiAccount.MailSettings.v1");
        LoadMailSettings();
        Text = "MCC 多账号 · 镜花水月";
        StartPosition = FormStartPosition.CenterScreen;
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(980, 620);
        MinimumSize = new Size(805, 600);
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(30, 18, 30, 24), RowCount = 2, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 102));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 16) };
        header.Paint += delegate(object sender, PaintEventArgs e) {
            var bounds = new Rectangle(0, 0, header.Width - 1, header.Height - 1);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = WorkspaceTheme.Rounded(bounds, 15))
            using (var wash = new LinearGradientBrush(bounds, Color.FromArgb(250, 252, 255), Color.FromArgb(228, 230, 255), 14f))
                e.Graphics.FillPath(wash, path);
        };
        var heading = Caption("MCC 多账号", 24, FontStyle.Bold, WorkspaceTheme.Ink);
        heading.Location = new Point(20, 9);
        heading.BackColor = Color.Transparent;
        header.Controls.Add(heading);
        var server = Caption("镜花水月   ·   " + AccountWindow.ServerHost + "   ·   v" + AppUpdater.CurrentVersion, 9, FontStyle.Regular, WorkspaceTheme.Muted);
        server.Location = new Point(22, 55);
        server.BackColor = Color.Transparent;
        header.Controls.Add(server);
        var connectionPanel = new FlowLayoutPanel {
            Dock = DockStyle.Right, Width = 180, Padding = new Padding(0, 23, 16, 0),
            BackColor = Color.Transparent, FlowDirection = FlowDirection.RightToLeft, WrapContents = false
        };
        var checkUpdate = WorkspaceTheme.Button("检查更新", false);
        checkUpdate.Click += delegate { CheckForUpdatesAsync(false); };
        connectionPanel.Controls.Add(checkUpdate);
        header.Controls.Add(connectionPanel);
        layout.Controls.Add(header, 0, 0);

        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 314));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(columns, 0, 1);
        columns.Controls.Add(BuildLoginPanel(), 0, 0);
        var savedPage = new TabPage("已保存账号") { BackColor = WorkspaceTheme.Canvas, Padding = new Padding(0, 8, 0, 0) };
        var sessionsPage = new TabPage("运行会话") { BackColor = WorkspaceTheme.Canvas, Padding = new Padding(0, 8, 0, 0) };
        savedPage.Controls.Add(BuildSavedPanel());
        sessionsPage.Controls.Add(BuildSessionsPanel());
        views.Dock = DockStyle.Fill;
        views.Margin = Padding.Empty;
        views.TabPages.Add(savedPage);
        views.TabPages.Add(sessionsPage);
        columns.Controls.Add(views, 2, 0);
        try { savedAccounts = vault.Load(); }
        catch (Exception error)
        {
            if (!IsStoreError(error)) throw;
            vaultUnavailable = true;
            remember.Checked = false;
            remember.Enabled = false;
            ShowFeedback("无法读取本地账号列表，仍可手动登录。", true);
        }
        RefreshSavedAccounts();
        Shown += delegate {
            username.Focus();
            if (cleanedOrphansOnStart > 0)
            {
                ShowFeedback("已自动清理 " + cleanedOrphansOnStart + " 个上次异常残留的后台客户端，可直接重新登录。", false);
                cleanedOrphansOnStart = 0;
            }
            CheckForUpdatesAsync(true);
        };
    }

    private async void CheckForUpdatesAsync(bool silent)
    {
        if (checkingUpdate) return;
        string repo = AppUpdater.GetConfiguredRepo();
        if (string.IsNullOrEmpty(repo))
        {
            if (!silent)
                ShowFeedback("未配置更新仓库，请在程序同目录的 " + AppUpdater.RepoConfigFileName + " 中填写 用户名/仓库名。", true);
            return;
        }

        checkingUpdate = true;
        if (!silent) ShowFeedback("正在检查 GitHub 最新版本…", false);
        try
        {
            var release = await Task.Run(() => AppUpdater.FetchLatestRelease(repo));
            if (IsDisposed || Disposing) return;
            var current = AppUpdater.ParseVersion(AppUpdater.CurrentVersion);
            if (release != null && AppUpdater.IsNewerVersion(release.ParsedVersion, current))
            {
                ShowFeedback("发现新版本 " + release.TagName + "。", false);
                using (var dialog = new UpdateDialog(release, CountActiveAccounts, CloseAllSessions))
                {
                    dialog.ShowDialog(this);
                    if (dialog.UpdateLaunched)
                    {
                        Application.Exit();
                        return;
                    }
                }
            }
            else if (!silent)
            {
                ShowFeedback("当前已是最新版本 (v" + AppUpdater.CurrentVersion + ")。", false);
            }
        }
        catch (Exception error)
        {
            if (!silent && !IsDisposed && !Disposing)
                ShowFeedback("检查更新失败：" + error.Message, true);
        }
        finally
        {
            checkingUpdate = false;
        }
    }

    private void CloseAllSessions()
    {
        foreach (var window in new List<AccountWindow>(accounts.Values))
            window.Shutdown();
    }

    private Control BuildLoginPanel()
    {
        var form = SurfaceTable(10);
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        form.Controls.Add(Caption("登录账号", 16, FontStyle.Bold, WorkspaceTheme.Ink), 0, 0);
        form.Controls.Add(Caption("用户名", 10, FontStyle.Regular, WorkspaceTheme.Muted), 0, 1);
        username.MaxLength = 0;
        username.AccessibleName = "用户名";
        form.Controls.Add(WorkspaceTheme.Input(username), 0, 2);
        form.Controls.Add(Caption("服务器密码  /login", 10, FontStyle.Regular, WorkspaceTheme.Muted), 0, 3);
        password.AccessibleName = "服务器登录密码";
        password.UseSystemPasswordChar = true;
        form.Controls.Add(WorkspaceTheme.Input(password), 0, 4);

        autoWalk.Text = "进入考古2/3/4区后自动前往挂机点";
        autoWalk.Checked = true;
        autoWalk.AutoSize = true;
        autoWalk.ForeColor = WorkspaceTheme.Ink;
        autoWalk.Margin = new Padding(0, 3, 0, 0);
        form.Controls.Add(autoWalk, 0, 5);
        autoReconnect.Text = "意外断开后 5 分钟自动重连";
        autoReconnect.Checked = true;
        autoReconnect.AutoSize = true;
        autoReconnect.ForeColor = WorkspaceTheme.Ink;
        autoReconnect.Margin = new Padding(0, 3, 0, 0);
        form.Controls.Add(autoReconnect, 0, 6);
        remember.Text = "记住此账号和密码";
        remember.AutoSize = true;
        remember.Checked = true;
        remember.Margin = new Padding(0, 3, 0, 0);
        form.Controls.Add(remember, 0, 7);
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
        var login = WorkspaceTheme.Button("登录", true);
        login.Dock = DockStyle.Top;
        login.Click += delegate { OpenAccount(); };
        actions.Controls.Add(login, 0, 0);
        var save = WorkspaceTheme.Button("仅保存", false);
        save.Dock = DockStyle.Top;
        save.Margin = Padding.Empty;
        save.Click += delegate {
            string name, secret;
            if (ReadForm(out name, out secret) && TrySaveAccount(name, secret))
            {
                password.Clear();
                views.SelectedIndex = 0;
                ShowFeedback(name + " 已保存。", false);
            }
        };
        actions.Controls.Add(save, 1, 0);
        form.Controls.Add(actions, 0, 8);
        AcceptButton = login;

        feedback.Dock = DockStyle.Fill;
        feedback.Margin = new Padding(0, 6, 0, 0);
        feedback.ForeColor = WorkspaceTheme.Muted;
        feedback.AccessibleName = "登录提示";
        form.Controls.Add(feedback, 0, 9);
        return WorkspaceTheme.Card(form);
    }

    private Control BuildSavedPanel()
    {
        var panel = SurfaceTable(3);
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        panel.Controls.Add(Caption("勾选账号，一键登录", 14, FontStyle.Bold, WorkspaceTheme.Ink), 0, 0);

        savedList.Dock = DockStyle.Fill;
        savedList.View = View.Details;
        savedList.CheckBoxes = true;
        savedList.FullRowSelect = true;
        savedList.HideSelection = false;
        savedList.MultiSelect = false;
        savedList.HeaderStyle = ColumnHeaderStyle.None;
        savedList.BorderStyle = BorderStyle.None;
        savedList.BackColor = WorkspaceTheme.Canvas;
        savedList.ForeColor = WorkspaceTheme.Ink;
        savedList.AccessibleName = "已保存账号";
        savedList.Columns.Add("用户名", 250);
        savedList.Resize += delegate { ResizeSavedColumn(); };
        var savedContent = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = WorkspaceTheme.Canvas };
        savedContent.Controls.Add(savedList);
        savedEmpty.Dock = DockStyle.Fill;
        savedEmpty.TextAlign = ContentAlignment.MiddleCenter;
        savedEmpty.ForeColor = WorkspaceTheme.Muted;
        savedEmpty.Text = "还没有已保存的账号";
        savedContent.Controls.Add(savedEmpty);
        panel.Controls.Add(savedContent, 0, 1);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0), WrapContents = false };
        var launch = WorkspaceTheme.Button("一键登录", true);
        var edit = WorkspaceTheme.Button("填写", false);
        var remove = WorkspaceTheme.Button("移除", false);
        launch.Click += delegate { StartCheckedAccounts(); };
        edit.Click += delegate { FillSavedAccount(); };
        savedList.DoubleClick += delegate { FillSavedAccount(); };
        remove.Click += delegate { RemoveSavedAccount(); };
        savedList.SelectedIndexChanged += delegate { edit.Enabled = remove.Enabled = savedList.SelectedItems.Count != 0; };
        edit.Enabled = remove.Enabled = false;
        actions.Controls.Add(launch);
        actions.Controls.Add(edit);
        actions.Controls.Add(remove);
        panel.Controls.Add(actions, 0, 2);
        return WorkspaceTheme.Card(panel);
    }

    private Control BuildSessionsPanel()
    {
        var panel = SurfaceTable(4);
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        var title = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        title.Controls.Add(Caption("账号会话", 16, FontStyle.Bold, WorkspaceTheme.Ink));
        var titleRight = new FlowLayoutPanel {
            Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 5, 0, 0),
            BackColor = Color.Transparent
        };
        sessionCount.AutoSize = true;
        sessionCount.Margin = new Padding(10, 0, 0, 0);
        sessionCount.ForeColor = WorkspaceTheme.Muted;
        invertSessionsLink = new LinkLabel {
            Text = "反选", AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline,
            LinkColor = WorkspaceTheme.Accent, ActiveLinkColor = WorkspaceTheme.Ink,
            Margin = new Padding(8, 0, 0, 0)
        };
        invertSessionsLink.Click += delegate { InvertSessionsChecked(); };
        selectAllSessionsLink = new LinkLabel {
            Text = "全选", AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline,
            LinkColor = WorkspaceTheme.Accent, ActiveLinkColor = WorkspaceTheme.Ink,
            Margin = new Padding(0)
        };
        selectAllSessionsLink.Click += delegate { ToggleSelectAllSessions(); };
        titleRight.Controls.Add(sessionCount);
        titleRight.Controls.Add(invertSessionsLink);
        titleRight.Controls.Add(selectAllSessionsLink);
        title.Controls.Add(titleRight);
        panel.Controls.Add(title, 0, 0);

        var content = new Panel { Dock = DockStyle.Fill, BackColor = WorkspaceTheme.Canvas, Margin = Padding.Empty };
        content.Controls.Add(sessions);
        empty.Dock = DockStyle.Fill;
        empty.Text = "暂无账号会话";
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.ForeColor = WorkspaceTheme.Muted;
        empty.BackColor = WorkspaceTheme.Canvas;
        content.Controls.Add(empty);
        empty.BringToFront();
        panel.Controls.Add(content, 0, 1);

        sessions.Dock = DockStyle.Fill;
        sessions.View = View.Details;
        sessions.FullRowSelect = true;
        sessions.MultiSelect = false;
        sessions.HideSelection = false;
        sessions.ShowItemToolTips = true;
        sessions.BorderStyle = BorderStyle.None;
        sessions.HeaderStyle = ColumnHeaderStyle.Clickable;
        sessions.AccessibleName = "账号会话";
        sessions.BackColor = WorkspaceTheme.Canvas;
        sessions.ForeColor = WorkspaceTheme.Ink;
        sessions.Columns.Add("用户名", 160);
        sessions.Columns.Add("登录状态", 255);
        rowHeight.ImageSize = new Size(1, 38);
        sessions.SmallImageList = rowHeight;
        sessions.OwnerDraw = true;
        sessions.DrawColumnHeader += DrawSessionHeader;
        sessions.DrawSubItem += DrawSessionCell;
        sessions.Resize += delegate { ResizeSessionColumns(); };
        sessions.ColumnClick += delegate(object sender, ColumnClickEventArgs e) {
            if (e.Column == 0) ToggleSelectAllSessions();
        };
        sessions.MouseDown += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && e.X <= 34)
            {
                var hit = sessions.HitTest(e.Location);
                if (hit.Item != null && hit.Item.Tag is AccountWindow)
                    ToggleAccountChecked((AccountWindow)hit.Item.Tag);
            }
        };
        sessions.DoubleClick += delegate {
            if (sessions.PointToClient(Cursor.Position).X > 34)
                ShowSelected();
        };
        sessions.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter && sessions.SelectedItems.Count != 0)
            {
                e.SuppressKeyPress = true;
                ShowSelected();
            }
            else if (e.KeyCode == Keys.Space && sessions.SelectedItems.Count != 0)
            {
                e.SuppressKeyPress = true;
                ToggleAccountChecked(SelectedAccount());
            }
            else if (e.Control && e.KeyCode == Keys.A && sessions.Items.Count > 0)
            {
                e.SuppressKeyPress = true;
                SetAllSessionsChecked(true);
            }
        };

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0), WrapContents = false };
        showSessionBtn = WorkspaceTheme.Button("打开会话", false);
        logoutSessionBtn = WorkspaceTheme.Button("退出账号", false);
        var compressAll = WorkspaceTheme.Button("一键换矿", true);
        showSessionBtn.Enabled = logoutSessionBtn.Enabled = false;
        sessions.SelectedIndexChanged += delegate { UpdateSessionSelectionUi(); };
        showSessionBtn.Click += delegate { ShowSelected(); };
        logoutSessionBtn.Click += delegate { LogoutSelectedOrCheckedAccounts(); };
        compressAll.Click += delegate { CompressOreAllAccounts(); };
        actions.Controls.Add(showSessionBtn);
        actions.Controls.Add(logoutSessionBtn);
        actions.Controls.Add(compressAll);
        panel.Controls.Add(actions, 0, 2);

        var mailBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Margin = new Padding(0, 6, 0, 0) };
        mailBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        mailBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        mailBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        mailBar.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        mailBar.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        mailBar.Controls.Add(Caption("收件人 ID（游戏内邮箱）", 9, FontStyle.Regular, WorkspaceTheme.Muted), 0, 0);
        mailBar.Controls.Add(Caption("邮寄物品（多个用逗号分隔）", 9, FontStyle.Regular, WorkspaceTheme.Muted), 1, 0);
        mailRecipient.AccessibleName = "收件人ID";
        var recipientInput = WorkspaceTheme.Input(mailRecipient);
        recipientInput.Margin = new Padding(0, 2, 10, 0);
        mailBar.Controls.Add(recipientInput, 0, 1);
        mailItems.AccessibleName = "邮寄物品名称";
        if (string.IsNullOrWhiteSpace(mailItems.Text)) mailItems.Text = "红铭碎末";
        var itemsInput = WorkspaceTheme.Input(mailItems);
        itemsInput.Margin = new Padding(0, 2, 10, 0);
        mailBar.Controls.Add(itemsInput, 1, 1);
        var mailAll = WorkspaceTheme.Button("一键邮寄", true);
        mailAll.Margin = new Padding(0, 3, 0, 0);
        mailAll.Click += delegate { MailAllAccounts(); };
        mailBar.Controls.Add(mailAll, 2, 1);
        panel.Controls.Add(mailBar, 0, 3);

        RefreshSessions();
        return WorkspaceTheme.Card(panel);
    }

    private void LoadMailSettings()
    {
        mailItems.Text = "红铭碎末";
        try
        {
            mailSettingsFile.Read(delegate(BinaryReader reader) {
                if (reader.ReadInt32() != 1) throw new InvalidDataException();
                mailRecipient.Text = reader.ReadString();
                string savedItems = reader.ReadString();
                if (!string.IsNullOrWhiteSpace(savedItems)) mailItems.Text = savedItems;
            });
        }
        catch { }
    }

    private void SaveMailSettings(string recipient, string items)
    {
        try
        {
            mailSettingsFile.Write(delegate(BinaryWriter writer) {
                writer.Write(1);
                writer.Write(recipient ?? "");
                writer.Write(items ?? "红铭碎末");
            });
        }
        catch { }
    }

    private List<AccountWindow> GetCheckedAccounts()
    {
        var list = new List<AccountWindow>();
        foreach (ListViewItem row in sessions.Items)
        {
            var window = row.Tag as AccountWindow;
            if (window != null && checkedAccounts.Contains(window))
                list.Add(window);
        }
        return list;
    }

    private void InvalidateSessions()
    {
        sessions.Invalidate(true);
        if (sessions.Columns.Count > 0)
            sessions.Columns[0].Text = "用户名";
    }

    private void ToggleAccountChecked(AccountWindow window)
    {
        if (window == null) return;
        if (!checkedAccounts.Add(window))
            checkedAccounts.Remove(window);
        UpdateSessionSelectionUi();
        InvalidateSessions();
    }

    private void SetAllSessionsChecked(bool isChecked)
    {
        checkedAccounts.Clear();
        if (isChecked)
        {
            foreach (ListViewItem row in sessions.Items)
            {
                var window = row.Tag as AccountWindow;
                if (window != null) checkedAccounts.Add(window);
            }
        }
        UpdateSessionSelectionUi();
        InvalidateSessions();
    }

    private void ToggleSelectAllSessions()
    {
        if (sessions.Items.Count == 0) return;
        bool allChecked = checkedAccounts.Count == sessions.Items.Count;
        SetAllSessionsChecked(!allChecked);
    }

    private void InvertSessionsChecked()
    {
        if (sessions.Items.Count == 0) return;
        foreach (ListViewItem row in sessions.Items)
        {
            var window = row.Tag as AccountWindow;
            if (window == null) continue;
            if (!checkedAccounts.Add(window))
                checkedAccounts.Remove(window);
        }
        UpdateSessionSelectionUi();
        InvalidateSessions();
    }

    private void UpdateSessionSelectionUi()
    {
        int total = sessions.Items.Count;
        int checkedCount = 0;
        foreach (ListViewItem row in sessions.Items)
        {
            var window = row.Tag as AccountWindow;
            if (window != null && checkedAccounts.Contains(window))
                checkedCount++;
        }
        sessionCount.Text = total == 0
            ? "0 个运行中"
            : "已选 " + checkedCount + "/" + total + " · " + CountActiveAccounts() + " 个运行中";
        if (selectAllSessionsLink != null)
        {
            selectAllSessionsLink.Visible = total > 0;
            selectAllSessionsLink.Text = (total > 0 && checkedCount == total) ? "全不选" : "全选";
        }
        if (invertSessionsLink != null)
            invertSessionsLink.Visible = total > 0;
        if (showSessionBtn != null)
            showSessionBtn.Enabled = sessions.SelectedItems.Count != 0 || checkedCount > 0;
        if (logoutSessionBtn != null)
            logoutSessionBtn.Enabled = sessions.SelectedItems.Count != 0 || checkedCount > 0;
    }

    private void LogoutSelectedOrCheckedAccounts()
    {
        var targets = GetCheckedAccounts();
        if (targets.Count == 0)
        {
            var selected = SelectedAccount();
            if (selected != null) targets.Add(selected);
        }
        if (targets.Count == 0) return;

        if (targets.Count > 1)
        {
            var confirm = MessageBox.Show(this,
                "确定要退出已勾选的 " + targets.Count + " 个账号吗？",
                "退出账号", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;
        }

        foreach (var window in targets)
            window.Shutdown();
    }

    private void CompressOreAllAccounts()
    {
        var targets = GetCheckedAccounts();
        if (targets.Count == 0)
        {
            ShowFeedback("请先在运行会话列表中勾选要换矿的账号。", true);
            return;
        }

        int triggered = 0;
        int notReady = 0;
        foreach (var window in targets)
        {
            if (window.Ended || window.WaitingReconnect || !window.IsInTargetServer)
            {
                notReady++;
                continue;
            }
            string err;
            if (window.TriggerCompressOre(out err)) triggered++;
            else notReady++;
        }

        if (triggered == 0)
        {
            ShowFeedback("勾选的账号中没有可执行换矿的在线考古区账号（需先进入考古区）。", true);
            return;
        }
        string msg = "已触发 " + triggered + " 个勾选账号回城并智能兑换「红铭碎末」";
        if (notReady > 0) msg += "，" + notReady + " 个未就绪已跳过";
        ShowFeedback(msg + "。", false);
    }

    private void MailAllAccounts()
    {
        string recipient = mailRecipient.Text.Trim();
        if (!IsValidUsername(recipient))
        {
            ShowFeedback("请输入有效的收件人游戏 ID（英文字母、数字或下划线）。", true);
            mailRecipient.Focus();
            return;
        }
        string items = mailItems.Text.Trim();
        if (items.Length == 0)
        {
            items = "红铭碎末";
            mailItems.Text = items;
        }
        SaveMailSettings(recipient, items);

        var targets = GetCheckedAccounts();
        if (targets.Count == 0)
        {
            ShowFeedback("请先在运行会话列表中勾选要邮寄的账号。", true);
            return;
        }

        int triggered = 0;
        int selfSkipped = 0;
        int notReady = 0;
        foreach (var window in targets)
        {
            if (window.Ended || window.WaitingReconnect || !window.IsInTargetServer)
            {
                notReady++;
                continue;
            }
            if (string.Equals(window.AccountName, recipient, StringComparison.OrdinalIgnoreCase))
            {
                selfSkipped++;
                continue;
            }
            string err;
            if (window.TriggerMail(recipient, items, out err)) triggered++;
            else notReady++;
        }

        if (triggered == 0)
        {
            ShowFeedback("勾选的账号中没有可邮寄的在线考古区账号（需先进入考古区且不能寄给收件人本人）。", true);
            return;
        }
        string msg = "已触发 " + triggered + " 个勾选账号向 " + recipient + " 邮寄「" + items + "」";
        if (selfSkipped > 0) msg += "（跳过收件人本人）";
        if (notReady > 0) msg += "，" + notReady + " 个未就绪已跳过";
        ShowFeedback(msg + "。", false);
    }

    private static TableLayoutPanel SurfaceTable(int rows)
    {
        return new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows, Margin = Padding.Empty,
            Padding = new Padding(20), BackColor = Color.Transparent
        };
    }

    private Label Caption(string value, float size, FontStyle style, Color color)
    {
        return new Label {
            Text = value, AutoSize = true, Font = new Font(Font.FontFamily, size, style),
            ForeColor = color, Margin = Padding.Empty
        };
    }

    private static void DrawCheckBox(Graphics g, Rectangle box, bool isChecked, bool isPartial)
    {
        Color fill = (isChecked || isPartial) ? WorkspaceTheme.Accent : WorkspaceTheme.Surface;
        Color border = (isChecked || isPartial) ? WorkspaceTheme.Accent : Color.FromArgb(182, 190, 210);
        WorkspaceTheme.PaintShape(g, box, 4, fill, border);
        if (!isChecked && !isPartial) return;

        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.White, 2f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            if (isChecked)
            {
                g.DrawLines(pen, new[] {
                    new Point(box.Left + 3, box.Top + 8),
                    new Point(box.Left + 6, box.Top + 11),
                    new Point(box.Left + 12, box.Top + 5)
                });
            }
            else
            {
                int midY = box.Top + box.Height / 2;
                g.DrawLine(pen, box.Left + 4, midY, box.Right - 4, midY);
            }
        }
        g.SmoothingMode = previous;
    }

    private void DrawSessionHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var brush = new SolidBrush(WorkspaceTheme.Header)) e.Graphics.FillRectangle(brush, e.Bounds);
        using (var pen = new Pen(WorkspaceTheme.Edge))
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var bounds = Rectangle.Inflate(e.Bounds, -12, 0);
        if (e.ColumnIndex == 0)
        {
            int total = sessions.Items.Count;
            int checkedCount = 0;
            foreach (ListViewItem row in sessions.Items)
            {
                var window = row.Tag as AccountWindow;
                if (window != null && checkedAccounts.Contains(window)) checkedCount++;
            }
            bool allChecked = total > 0 && checkedCount == total;
            bool isPartial = checkedCount > 0 && checkedCount < total;
            var box = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + (e.Bounds.Height - 16) / 2, 16, 16);
            DrawCheckBox(e.Graphics, box, allChecked, isPartial);
            bounds = new Rectangle(e.Bounds.Left + 34, e.Bounds.Top, Math.Max(0, e.Bounds.Width - 40), e.Bounds.Height);
        }
        TextRenderer.DrawText(e.Graphics, e.Header.Text, Font, bounds, WorkspaceTheme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void DrawSessionCell(object sender, DrawListViewSubItemEventArgs e)
    {
        using (var brush = new SolidBrush(e.Item.Selected ? WorkspaceTheme.Selected : WorkspaceTheme.Canvas)) e.Graphics.FillRectangle(brush, e.Bounds);
        using (var pen = new Pen(WorkspaceTheme.Edge))
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var bounds = Rectangle.Inflate(e.Bounds, -12, 0);
        string value = e.SubItem.Text;
        Color textColor = WorkspaceTheme.Ink;
        if (e.ColumnIndex == 0)
        {
            var window = e.Item.Tag as AccountWindow;
            bool isChecked = window != null && checkedAccounts.Contains(window);
            var box = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + (e.Bounds.Height - 16) / 2, 16, 16);
            DrawCheckBox(e.Graphics, box, isChecked, false);
            bounds = new Rectangle(e.Bounds.Left + 34, e.Bounds.Top, Math.Max(0, e.Bounds.Width - 40), e.Bounds.Height);
        }
        else if (e.ColumnIndex == 1)
        {
            int split = value.IndexOf(" · ", StringComparison.Ordinal);
            string label = split < 0 ? value : value.Substring(0, split);
            int chipWidth = Math.Min(bounds.Width, TextRenderer.MeasureText(label, Font).Width + 13);
            var chip = new Rectangle(bounds.X, bounds.Y + (bounds.Height - 25) / 2, chipWidth, 25);
            Color tint, color;
            StatusColors(value, out tint, out color);
            WorkspaceTheme.PaintShape(e.Graphics, chip, 7, tint, Color.Transparent);
            TextRenderer.DrawText(e.Graphics, label, Font, Rectangle.Inflate(chip, -5, 0), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            if (split < 0) return;
            value = value.Substring(split + 3);
            bounds.X += chipWidth + 8;
            bounds.Width -= chipWidth + 8;
            if (bounds.Width <= 0) return;
            textColor = WorkspaceTheme.Muted;
        }
        TextRenderer.DrawText(e.Graphics, value, Font, bounds, textColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (e.ColumnIndex == 0 && e.Item.Focused && sessions.Focused)
        {
            using (var pen = new Pen(WorkspaceTheme.Accent))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Top + 1, e.Bounds.Left, e.Bounds.Bottom - 2);
        }
    }

    private static void StatusColors(string status, out Color background, out Color foreground)
    {
        if (status.StartsWith("已登录", StringComparison.Ordinal))
        {
            background = Color.FromArgb(227, 247, 238);
            foreground = Color.FromArgb(14, 91, 64);
        }
        else if (status.Contains("失败") || status.Contains("已登录"))
        {
            background = Color.FromArgb(253, 234, 238);
            foreground = WorkspaceTheme.Alert;
        }
        else if (status.Contains("断开"))
        {
            background = WorkspaceTheme.Header;
            foreground = WorkspaceTheme.Muted;
        }
        else
        {
            background = Color.FromArgb(235, 235, 254);
            foreground = WorkspaceTheme.Accent;
        }
    }

    private void RefreshSessions()
    {
        bool hasSessions = sessions.Items.Count != 0;
        sessions.Visible = hasSessions;
        empty.Visible = !hasSessions;
        sessions.TabStop = hasSessions;
        UpdateSessionSelectionUi();
        ResizeSessionColumns();
        InvalidateSessions();
    }

    private void ResizeSessionColumns()
    {
        int width = sessions.Width;
        if (sessions.Items.Count * rowHeight.ImageSize.Height + 24 > sessions.Height)
            width -= SystemInformation.VerticalScrollBarWidth;
        int usernameWidth = Math.Max(130, width / 3);
        sessions.BeginUpdate();
        sessions.Columns[0].Width = usernameWidth;
        sessions.Columns[1].Width = Math.Max(0, width - usernameWidth);
        sessions.EndUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) rowHeight.Dispose();
        base.Dispose(disposing);
    }


    internal static bool IsValidUsername(string value)
    {
        return Regex.IsMatch(value ?? "", @"\A[A-Za-z0-9_]+\z", RegexOptions.CultureInvariant);
    }

    internal static bool IsValidPassword(string value)
    {
        return !string.IsNullOrEmpty(value) && value.Length <= 249 &&
            !Regex.IsMatch(value, @"[\s\p{Cc}]");
    }

    private void OpenAccount()
    {
        string name = username.Text.Trim();
        if (!IsValidUsername(name))
        {
            ShowFeedback("请输入用户名，只能使用英文字母、数字或下划线。", true);
            username.Focus();
            return;
        }

        AccountWindow existing;
        if (accounts.TryGetValue(name, out existing))
        {
            if (!existing.Ended)
            {
                ShowFeedback(name + " 已启动 · " + (existing.SessionStatus.StartsWith("已登录") ? "此账号已登录" : existing.SessionStatus), true);
                foreach (ListViewItem row in sessions.Items)
                    if (ReferenceEquals(row.Tag, existing)) row.Selected = true;
                return;
            }
        }

        string secret;
        if (!ReadForm(out name, out secret)) return;

        password.Clear();
        if (StartAccount(name, secret, true, remember.Checked))
            ShowFeedback(name + " 正在连接", false);
    }

    private bool ReadForm(out string name, out string secret)
    {
        name = username.Text.Trim();
        secret = password.Text;
        if (!IsValidUsername(name))
        {
            ShowFeedback("请输入用户名，只能使用英文字母、数字或下划线。", true);
            username.Focus();
            return false;
        }
        if (!IsValidPassword(secret))
        {
            ShowFeedback("请输入服务器 /login 密码，密码中不能有空格或换行。", true);
            password.Focus();
            return false;
        }
        return true;
    }

    private string NextRandomZone()
    {
        if (zoneBag.Count == 0)
        {
            var list = new List<string>(AccountWindow.TargetZones);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = zoneRng.Next(i + 1);
                string tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
            foreach (string z in list) zoneBag.Enqueue(z);
        }
        return zoneBag.Dequeue();
    }

    private bool StartAccount(string name, string secret, bool show, bool saveOnSuccess)
    {
        AccountWindow existing;
        if (accounts.TryGetValue(name, out existing))
        {
            if (!existing.Ended) return false;
            existing.Shutdown();
        }
        string pendingSave = saveOnSuccess ? secret : null;
        var window = new AccountWindow(name, secret, autoWalk.Checked, autoReconnect.Checked, NextRandomZone);
        var item = new ListViewItem(new[] { name, window.SessionStatus }) { Tag = window };
        item.ToolTipText = window.SessionStatus;
        accounts.Add(name, window);
        checkedAccounts.Add(window);
        sessions.Items.Add(item);
        item.Selected = true;
        RefreshSessions();
        window.SessionChanged += delegate {
            if (IsDisposed || Disposing || item.ListView == null) return;
            item.SubItems[1].Text = window.SessionStatus;
            item.ToolTipText = window.SessionStatus;
            sessions.Invalidate();
            if (window.Ended) RefreshSessions();
            if (pendingSave != null && window.SessionStatus.StartsWith("已登录", StringComparison.Ordinal))
            {
                string verifiedPassword = pendingSave;
                pendingSave = null;
                if (TrySaveAccount(name, verifiedPassword) &&
                    string.Equals(username.Text.Trim(), name, StringComparison.OrdinalIgnoreCase))
                    ShowFeedback(name + " 已登录并保存。", false);
            }
            if (window.Ended) pendingSave = null;
            if (window.SessionStatus == "此账号已登录" &&
                string.Equals(username.Text.Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                feedback.ForeColor = WorkspaceTheme.Alert;
                feedback.Text = name + " · 此账号已登录";
            }
        };
        window.FormClosed += delegate {
            pendingSave = null;
            checkedAccounts.Remove(window);
            accounts.Remove(name);
            sessions.Items.Remove(item);
            RefreshSessions();
        };
        if (show)
        {
            views.SelectedIndex = 1;
            window.ShowSession(this);
        }
        else window.StartInBackground(this);
        return true;
    }

    private void StartCheckedAccounts()
    {
        var selected = new List<string>();
        foreach (ListViewItem row in savedList.CheckedItems) selected.Add((string)row.Tag);
        if (selected.Count == 0)
        {
            ShowFeedback("请先勾选要登录的账号。", true);
            return;
        }

        int started = 0;
        int active = 0;
        foreach (string name in selected)
        {
            AccountWindow existing;
            if (accounts.TryGetValue(name, out existing) && !existing.Ended) active++;
            else if (StartAccount(name, savedAccounts[name], false, false)) started++;
        }

        string result = "已启动 " + started + " 个账号";
        if (active > 0) result += "，跳过 " + active + " 个运行中的账号";
        ShowFeedback(result + "。", started == 0);
        if (started > 0) views.SelectedIndex = 1;
    }

    private int CountActiveAccounts()
    {
        int count = 0;
        foreach (var account in accounts.Values)
            if (!account.Ended) count++;
        return count;
    }

    private void FillSavedAccount()
    {
        if (savedList.SelectedItems.Count == 0) return;
        string name = (string)savedList.SelectedItems[0].Tag;
        username.Text = name;
        password.Text = savedAccounts[name];
        remember.Checked = true;
        password.Focus();
    }

    private void RemoveSavedAccount()
    {
        if (savedList.SelectedItems.Count == 0) return;
        string name = (string)savedList.SelectedItems[0].Tag;
        var updated = new Dictionary<string, string>(savedAccounts, StringComparer.OrdinalIgnoreCase);
        updated.Remove(name);
        if (CommitAccounts(updated))
        {
            if (string.Equals(username.Text.Trim(), name, StringComparison.OrdinalIgnoreCase)) password.Clear();
            ShowFeedback(name + " 已从本地列表移除。", false);
        }
    }

    private bool TrySaveAccount(string name, string secret)
    {
        var updated = new Dictionary<string, string>(savedAccounts, StringComparer.OrdinalIgnoreCase);
        updated[name] = secret;
        return CommitAccounts(updated);
    }

    private bool CommitAccounts(Dictionary<string, string> updated)
    {
        if (vaultUnavailable)
        {
            ShowFeedback("本地账号列表无法读取，暂时无法保存。", true);
            return false;
        }
        try { vault.Save(updated); }
        catch (Exception error)
        {
            if (!IsStoreError(error)) throw;
            ShowFeedback("无法更新账号列表，请检查 Windows 本地存储权限。", true);
            return false;
        }
        savedAccounts = updated;
        RefreshSavedAccounts();
        return true;
    }

    private static bool IsStoreError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException ||
            error is CryptographicException || error is InvalidDataException;
    }

    private void RefreshSavedAccounts()
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ListViewItem row in savedList.CheckedItems) selected.Add((string)row.Tag);
        var names = new List<string>(savedAccounts.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        savedList.BeginUpdate();
        savedList.Items.Clear();
        foreach (string name in names)
            savedList.Items.Add(new ListViewItem(name) { Tag = name, Checked = selected.Contains(name) });
        savedList.EndUpdate();
        savedList.Visible = names.Count != 0;
        savedEmpty.Visible = names.Count == 0;
        ResizeSavedColumn();
    }

    private void ResizeSavedColumn()
    {
        int width = savedList.Width - 2;
        if (savedList.Items.Count * (Font.Height + 6) > savedList.Height)
            width -= SystemInformation.VerticalScrollBarWidth;
        savedList.Columns[0].Width = Math.Max(0, width);
    }

    private void ShowFeedback(string message, bool problem)
    {
        feedback.ForeColor = problem ? WorkspaceTheme.Alert : WorkspaceTheme.Accent;
        feedback.Text = message;
    }

    private AccountWindow SelectedAccount()
    {
        return sessions.SelectedItems.Count == 0 ? null : (AccountWindow)sessions.SelectedItems[0].Tag;
    }

    private void ShowSelected()
    {
        var window = SelectedAccount();
        if (window == null)
        {
            var checkedList = GetCheckedAccounts();
            if (checkedList.Count > 0) window = checkedList[0];
        }
        if (window == null) return;
        window.ShowSession(this);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
            foreach (var window in new List<AccountWindow>(accounts.Values)) window.Shutdown();
    }
}

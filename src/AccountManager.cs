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
    internal const int MaximumAccountsPerRoute = 3;
    internal const int MaximumActiveAccounts = MaximumAccountsPerRoute;
    private readonly Label sessionCount = new Label();
    private readonly Label empty = new Label();
    private readonly ImageList rowHeight = new ImageList();
    private readonly TextBox username = new TextBox();
    private readonly TextBox password = new TextBox();
    private readonly CheckBox autoWalk = new CheckBox();
    private readonly CheckBox autoReconnect = new CheckBox();
    private readonly CheckBox remember = new CheckBox();
    private readonly ListView sessions = new ListView();
    private readonly ListView savedList = new ListView();
    private readonly Label savedEmpty = new Label();
    private readonly TabControl views = new TabControl();
    private readonly Label feedback = new Label();
    private readonly Label proxyState = new Label();
    private readonly Dictionary<string, AccountWindow> accounts =
        new Dictionary<string, AccountWindow>(StringComparer.OrdinalIgnoreCase);
    private readonly CredentialStore vault;
    private Dictionary<string, string> savedAccounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private bool vaultUnavailable;
    private readonly ProtectedSettingsFile proxyFile;
    private readonly ProtectedSettingsFile localIpFile;
    private readonly LocalIpRelay localIpRelay = new LocalIpRelay();
    private readonly ComboBox routeModeSelector = new ComboBox();
    private Button configureRouteButton;
    private bool updatingModeSelector;
    private Socks5Profiles proxyProfiles;
    private Socks5Settings socks5;
    private LocalIpConfig localIpConfig = LocalIpConfig.Default;
    private bool checkingUpdate;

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

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new AccountManager());
            mutex.ReleaseMutex();
        }
    }

    internal AccountManager() : this(new CredentialStore(UserFile("accounts.dat")))
    {
    }

    private static string UserFile(string name)
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MccMulti", name);
    }

    internal AccountManager(CredentialStore vault, ProtectedSettingsFile proxyFile = null)
    {
        this.vault = vault;
        this.proxyFile = proxyFile ?? new ProtectedSettingsFile(UserFile("socks5-list.dat"), "MCC.MultiAccount.Socks5List.v1");
        this.localIpFile = proxyFile == null ? new ProtectedSettingsFile(UserFile("local-ip-mode.dat"), "MCC.MultiAccount.LocalIpMode.v1") : null;
        var legacy = proxyFile == null ? new ProtectedSettingsFile(UserFile("socks5.dat"), "MCC.MultiAccount.Socks5.v1") : null;
        try
        {
            proxyProfiles = Socks5Profiles.Load(this.proxyFile, legacy);
            socks5 = proxyProfiles.Active;
        }
        catch (Exception error)
        {
            if (!IsStoreError(error)) throw;
        }
        try
        {
            if (localIpFile != null) localIpConfig = LocalIpConfig.Load(localIpFile);
        }
        catch (Exception error)
        {
            if (!IsStoreError(error)) throw;
            localIpConfig = LocalIpConfig.Default;
        }
        Text = "MCC 多账号 · 镜花水月";
        StartPosition = FormStartPosition.CenterScreen;
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(1020, 620);
        MinimumSize = new Size(880, 600);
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
            Dock = DockStyle.Right, Width = 590, Padding = new Padding(0, 23, 16, 0),
            BackColor = Color.Transparent, FlowDirection = FlowDirection.RightToLeft, WrapContents = false
        };
        var checkUpdate = WorkspaceTheme.Button("检查更新", false);
        checkUpdate.Click += delegate { CheckForUpdatesAsync(false); };
        connectionPanel.Controls.Add(checkUpdate);
        configureRouteButton = WorkspaceTheme.Button("SOCKS5 列表", false);
        configureRouteButton.Click += delegate { ConfigureRoutes(); };
        connectionPanel.Controls.Add(configureRouteButton);
        routeModeSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        routeModeSelector.Width = 122;
        routeModeSelector.Font = WorkspaceTheme.Font(9.5f);
        routeModeSelector.Margin = new Padding(0, 7, 8, 0);
        routeModeSelector.AccessibleName = "出口模式切换";
        routeModeSelector.Items.Add("外来代理模式");
        routeModeSelector.Items.Add("本地多IP模式");
        updatingModeSelector = true;
        routeModeSelector.SelectedIndex = localIpConfig.Mode == NetworkRouteMode.LocalMultiIp ? 1 : 0;
        updatingModeSelector = false;
        routeModeSelector.SelectedIndexChanged += delegate { OnRouteModeChanged(); };
        connectionPanel.Controls.Add(routeModeSelector);
        proxyState.AutoSize = true;
        proxyState.ForeColor = WorkspaceTheme.Muted;
        proxyState.Margin = new Padding(0, 10, 8, 0);
        connectionPanel.Controls.Add(proxyState);
        header.Controls.Add(connectionPanel);
        RefreshProxyState();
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
        Shown += delegate { username.Focus(); CheckForUpdatesAsync(true); };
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
            window.Close();
    }

    private void RefreshProxyState()
    {
        bool isLocal = localIpConfig.Mode == NetworkRouteMode.LocalMultiIp;
        if (configureRouteButton != null)
            configureRouteButton.Text = isLocal ? "本地 IP 列表" : "SOCKS5 列表";

        if (isLocal)
        {
            int ipCount = localIpConfig.GetEffectiveLocalIps().Count;
            int capacity = ipCount * MaximumAccountsPerRoute;
            proxyState.Text = ipCount > 0
                ? "本地 " + ipCount + " IP（上限 " + capacity + "）"
                : "未检测到本机 IP";
            return;
        }

        if (proxyProfiles == null || socks5 == null)
        {
            proxyState.Text = "请检查设置";
            return;
        }
        var pool = proxyProfiles.GetPoolRoutes();
        int proxyCount = Math.Max(0, pool.Count - 1);
        int cap = pool.Count * MaximumAccountsPerRoute;
        proxyState.Text = proxyCount > 0
            ? "直连+" + proxyCount + "代理（上限 " + cap + "）"
            : "直连（上限 " + cap + "）";
    }

    private void OnRouteModeChanged()
    {
        if (updatingModeSelector) return;
        var targetMode = routeModeSelector.SelectedIndex == 1
            ? NetworkRouteMode.LocalMultiIp
            : NetworkRouteMode.ExternalProxy;
        if (targetMode == localIpConfig.Mode) return;

        var updated = localIpConfig.WithMode(targetMode);
        if (targetMode == NetworkRouteMode.LocalMultiIp && updated.LocalIps.Count == 0)
            updated = updated.WithLocalIps(updated.GetEffectiveLocalIps());

        try { updated.Save(localIpFile); }
        catch (Exception error)
        {
            if (!IsStoreError(error)) throw;
        }
        localIpConfig = updated;
        RefreshProxyState();
        RefreshSessions();

        if (targetMode == NetworkRouteMode.LocalMultiIp)
        {
            int count = localIpConfig.GetEffectiveLocalIps().Count;
            ShowFeedback("已切换为「本地多IP模式」：当前共 " + count + " 个本机 IP（每 IP 限 " + MaximumAccountsPerRoute + " 个，总上限 " + (count * MaximumAccountsPerRoute) + " 个）。", count == 0);
        }
        else
        {
            int cap = TotalCapacity();
            ShowFeedback("已切换为「外来代理模式」：前 " + MaximumAccountsPerRoute + " 个直连，后续走 SOCKS5 代理池（总上限 " + cap + " 个）。", false);
        }
    }

    private void ConfigureRoutes()
    {
        if (localIpConfig.Mode == NetworkRouteMode.LocalMultiIp) EditLocalIps();
        else EditProxy();
    }

    private void EditLocalIps()
    {
        using (var dialog = new LocalIpListDialog(localIpConfig))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var updated = localIpConfig.WithLocalIps(dialog.ResultIps);
            try { updated.Save(localIpFile); }
            catch (Exception error)
            {
                if (!IsStoreError(error)) throw;
                ShowFeedback("无法保存本地 IP 列表，请检查本机存储权限。", true);
                return;
            }
            localIpConfig = updated;
            RefreshProxyState();
            RefreshSessions();
            int count = localIpConfig.LocalIps.Count;
            ShowFeedback("已保存本地 IP 列表：共 " + count + " 个本机 IP（每 IP 限 " + MaximumAccountsPerRoute + " 个，总上限 " + (count * MaximumAccountsPerRoute) + " 个）。", false);
        }
    }

    private void EditProxy()
    {
        using (var dialog = new Socks5ListDialog(proxyProfiles))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { dialog.Result.Save(proxyFile); }
            catch (Exception error)
            {
                if (!IsStoreError(error)) throw;
                ShowFeedback("无法保存 SOCKS5 设置，请检查本机存储权限。", true);
                return;
            }
            proxyProfiles = dialog.Result;
            socks5 = proxyProfiles.Active;
            RefreshProxyState();
            RefreshSessions();
            var pool = proxyProfiles.GetPoolRoutes();
            int proxyCount = Math.Max(0, pool.Count - 1);
            int capacity = pool.Count * MaximumAccountsPerRoute;
            ShowFeedback("已保存 IP 池：前 " + MaximumAccountsPerRoute + " 个账号直连，后续自动分配 " +
                proxyCount + " 条代理（每 IP 限 " + MaximumAccountsPerRoute + " 个，总上限 " + capacity + " 个）。", false);
        }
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

        autoWalk.Text = "进入考古二区后自动前往挂机点";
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
        var panel = SurfaceTable(3);
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        var title = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        title.Controls.Add(Caption("账号会话", 16, FontStyle.Bold, WorkspaceTheme.Ink));
        sessionCount.Dock = DockStyle.Right;
        sessionCount.Width = 150;
        sessionCount.TextAlign = ContentAlignment.TopRight;
        sessionCount.Padding = new Padding(0, 5, 0, 0);
        sessionCount.ForeColor = WorkspaceTheme.Muted;
        title.Controls.Add(sessionCount);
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
        sessions.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        sessions.AccessibleName = "账号会话";
        sessions.BackColor = WorkspaceTheme.Canvas;
        sessions.ForeColor = WorkspaceTheme.Ink;
        sessions.Columns.Add("用户名", 120);
        sessions.Columns.Add("出口线路", 150);
        sessions.Columns.Add("登录状态", 210);
        rowHeight.ImageSize = new Size(1, 38);
        sessions.SmallImageList = rowHeight;
        sessions.OwnerDraw = true;
        sessions.DrawColumnHeader += DrawSessionHeader;
        sessions.DrawSubItem += DrawSessionCell;
        sessions.Resize += delegate { ResizeSessionColumns(); };
        sessions.DoubleClick += delegate { ShowSelected(); };
        sessions.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter && sessions.SelectedItems.Count != 0)
            {
                e.SuppressKeyPress = true;
                ShowSelected();
            }
        };

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0), WrapContents = false };
        var show = WorkspaceTheme.Button("打开会话", false);
        var logout = WorkspaceTheme.Button("退出账号", false);
        show.Enabled = logout.Enabled = false;
        sessions.SelectedIndexChanged += delegate { show.Enabled = logout.Enabled = sessions.SelectedItems.Count != 0; };
        show.Click += delegate { ShowSelected(); };
        logout.Click += delegate { var selected = SelectedAccount(); if (selected != null) selected.Close(); };
        actions.Controls.Add(show);
        actions.Controls.Add(logout);
        panel.Controls.Add(actions, 0, 2);
        RefreshSessions();
        return WorkspaceTheme.Card(panel);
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

    private void DrawSessionHeader(object sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var brush = new SolidBrush(WorkspaceTheme.Header)) e.Graphics.FillRectangle(brush, e.Bounds);
        using (var pen = new Pen(WorkspaceTheme.Edge))
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var bounds = Rectangle.Inflate(e.Bounds, -12, 0);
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
        Color textColor = e.ColumnIndex == 1 ? WorkspaceTheme.Muted : WorkspaceTheme.Ink;
        if (e.ColumnIndex == 2)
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
        sessionCount.Text = CountActiveAccounts() + " / " + TotalCapacity() + " 个运行中";
        ResizeSessionColumns();
        sessions.Invalidate();
    }

    private void ResizeSessionColumns()
    {
        int width = sessions.Width;
        if (sessions.Items.Count * rowHeight.ImageSize.Height + 24 > sessions.Height)
            width -= SystemInformation.VerticalScrollBarWidth;
        int usernameWidth = Math.Max(96, width / 4);
        int routeWidth = Math.Max(110, width * 3 / 10);
        sessions.BeginUpdate();
        sessions.Columns[0].Width = usernameWidth;
        sessions.Columns[1].Width = routeWidth;
        sessions.Columns[2].Width = Math.Max(0, width - usernameWidth - routeWidth);
        sessions.EndUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            rowHeight.Dispose();
            localIpRelay.Dispose();
        }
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
        if (!CanStartAccount()) return;

        password.Clear();
        if (StartAccount(name, secret, true, remember.Checked))
            ShowFeedback(name + " 正在连接 · " + accounts[name].Route.DisplayName, false);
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

    private bool StartAccount(string name, string secret, bool show, bool saveOnSuccess)
    {
        AccountWindow existing;
        if (accounts.TryGetValue(name, out existing))
        {
            if (!existing.Ended) return false;
            existing.Close();
        }
        var assignedRoute = AllocateRoute();
        if (assignedRoute == null) return false;
        string pendingSave = saveOnSuccess ? secret : null;
        var window = new AccountWindow(name, secret, autoWalk.Checked, assignedRoute, autoReconnect.Checked);
        var item = new ListViewItem(new[] { name, assignedRoute.DisplayName, window.SessionStatus }) { Tag = window };
        item.ToolTipText = assignedRoute.DisplayName + " · " + window.SessionStatus;
        accounts.Add(name, window);
        sessions.Items.Add(item);
        item.Selected = true;
        RefreshSessions();
        window.SessionChanged += delegate {
            item.SubItems[2].Text = window.SessionStatus;
            item.ToolTipText = assignedRoute.DisplayName + " · " + window.SessionStatus;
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
            accounts.Remove(name);
            sessions.Items.Remove(item);
            RefreshSessions();
        };
        if (show)
        {
            views.SelectedIndex = 1;
            window.Show(this);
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
        if (localIpConfig.Mode == NetworkRouteMode.ExternalProxy && socks5 == null)
        {
            ShowFeedback("无法读取代理列表，请在 SOCKS5 列表中重新保存。", true);
            return;
        }
        if (localIpConfig.Mode == NetworkRouteMode.LocalMultiIp && localIpConfig.GetEffectiveLocalIps().Count == 0)
        {
            ShowFeedback("未检测到可用本机 IPv4 地址，请点击「本地 IP 列表」检查或添加。", true);
            return;
        }

        int started = 0;
        int active = 0;
        int overLimit = 0;
        foreach (string name in selected)
        {
            AccountWindow existing;
            if (accounts.TryGetValue(name, out existing) && !existing.Ended) active++;
            else if (AllocateRoute() == null) overLimit++;
            else if (StartAccount(name, savedAccounts[name], false, false)) started++;
        }

        string result = "已启动 " + started + " 个账号";
        if (active > 0) result += "，跳过 " + active + " 个运行中的账号";
        if (overLimit > 0) result += "，" + overLimit + " 个账号未启动（每 IP 最多 " + MaximumAccountsPerRoute + " 个，当前总上限 " + TotalCapacity() + " 个）";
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

    private List<Socks5Settings> GetCurrentPoolRoutes()
    {
        if (localIpConfig.Mode == NetworkRouteMode.LocalMultiIp)
            return localIpConfig.GetPoolRoutes(localIpRelay);
        return proxyProfiles == null ? new List<Socks5Settings>() : proxyProfiles.GetPoolRoutes();
    }

    private int TotalCapacity()
    {
        if (localIpConfig.Mode == NetworkRouteMode.LocalMultiIp)
            return localIpConfig.GetEffectiveLocalIps().Count * MaximumAccountsPerRoute;
        return proxyProfiles == null ? 0 : proxyProfiles.GetPoolRoutes().Count * MaximumAccountsPerRoute;
    }

    private IEnumerable<Socks5Settings> ActiveRoutes()
    {
        foreach (var account in accounts.Values)
            if (!account.Ended) yield return account.Route;
    }

    private Socks5Settings AllocateRoute()
    {
        return SelectRouteFromPool(GetCurrentPoolRoutes(), ActiveRoutes());
    }

    internal static Socks5Settings SelectRoute(Socks5Profiles profiles, IEnumerable<Socks5Settings> activeRoutes)
    {
        if (profiles == null) return null;
        return SelectRouteFromPool(profiles.GetPoolRoutes(), activeRoutes);
    }

    internal static Socks5Settings SelectRouteFromPool(IList<Socks5Settings> poolRoutes, IEnumerable<Socks5Settings> activeRoutes)
    {
        if (poolRoutes == null || poolRoutes.Count == 0) return null;
        var usage = new Dictionary<string, int>(StringComparer.Ordinal);
        if (activeRoutes != null)
        {
            foreach (var active in activeRoutes)
            {
                if (active == null) continue;
                int used;
                usage.TryGetValue(active.RouteKey, out used);
                usage[active.RouteKey] = used + 1;
            }
        }
        foreach (var route in poolRoutes)
        {
            if (route == null) continue;
            int used;
            usage.TryGetValue(route.RouteKey, out used);
            if (used < MaximumAccountsPerRoute) return route;
        }
        return null;
    }

    private bool CanStartAccount()
    {
        if (localIpConfig.Mode == NetworkRouteMode.LocalMultiIp)
        {
            if (localIpConfig.GetEffectiveLocalIps().Count == 0)
                ShowFeedback("未检测到可用本机 IPv4 地址，请点击「本地 IP 列表」检查或添加。", true);
            else if (AllocateRoute() == null)
                ShowFeedback("当前本地 IP 均已达单 IP " + MaximumAccountsPerRoute + " 个上限（总上限 " + TotalCapacity() + " 个）。请在「本地 IP 列表」中添加更多本机 IP，或切换至「外来代理模式」。", true);
            else
                return true;
            return false;
        }

        if (proxyProfiles == null || socks5 == null)
            ShowFeedback("无法读取代理列表，请在 SOCKS5 列表中重新保存。", true);
        else if (AllocateRoute() == null)
            ShowFeedback("可用线路均已达单 IP " + MaximumAccountsPerRoute + " 个上限（当前总上限 " + TotalCapacity() + " 个）。请在「SOCKS5 列表」中添加更多代理，或切换至「本地多IP模式」。", true);
        else
            return true;
        return false;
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
        if (window == null) return;
        if (!window.Visible) window.Show(this);
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
            foreach (var window in new List<AccountWindow>(accounts.Values)) window.Close();
    }
}

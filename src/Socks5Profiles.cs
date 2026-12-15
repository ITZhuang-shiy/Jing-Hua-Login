using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Socks5Profiles
{
    internal const int MaximumSaved = 100;
    internal readonly IList<Socks5Settings> Saved;
    internal readonly int ActiveIndex;

    internal Socks5Profiles(IEnumerable<Socks5Settings> entries, int activeIndex)
    {
        var list = new List<Socks5Settings>(entries);
        if (list.Count > MaximumSaved || activeIndex < -1 || activeIndex >= list.Count)
            throw new InvalidDataException();
        foreach (var entry in list)
            if (!entry.Enabled || !entry.IsValid) throw new InvalidDataException();
        Saved = list.AsReadOnly();
        ActiveIndex = activeIndex;
    }

    internal Socks5Settings Active
    {
        get { return ActiveIndex < 0 ? Socks5Settings.Direct : Saved[ActiveIndex]; }
    }

    internal List<Socks5Settings> GetPoolRoutes()
    {
        var result = new List<Socks5Settings>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Action<Socks5Settings> addUnique = delegate(Socks5Settings route) {
            if (route != null && seen.Add(route.RouteKey))
                result.Add(route);
        };

        // Always use local direct IP for the first 3 accounts, then overflow to the SOCKS5 pool.
        addUnique(Socks5Settings.Direct);
        if (ActiveIndex >= 0 && ActiveIndex < Saved.Count)
            addUnique(Saved[ActiveIndex]);
        for (int i = 0; i < Saved.Count; i++)
            addUnique(Saved[i]);
        return result;
    }

    private static Socks5Profiles Migrate(Socks5Settings previous)
    {
        var entry = new Socks5Settings(true, previous.Host, previous.Port, previous.Username, previous.Password);
        return entry.IsValid
            ? new Socks5Profiles(new[] { entry }, previous.Enabled ? 0 : -1)
            : new Socks5Profiles(new Socks5Settings[0], -1);
    }

    internal static Socks5Profiles Load(ProtectedSettingsFile file, ProtectedSettingsFile legacy)
    {
        Socks5Profiles result = null;
        bool restored = file.Read(delegate(BinaryReader reader) {
            int version = reader.ReadInt32();
            if (version == 1)
            {
                var previous = Socks5Settings.Read(reader);
                if (!previous.IsValid) throw new InvalidDataException();
                result = Migrate(previous);
                return;
            }
            if (version != 2) throw new InvalidDataException();
            int active = reader.ReadInt32();
            int count = reader.ReadInt32();
            if (count < 0 || count > MaximumSaved) throw new InvalidDataException();
            var entries = new List<Socks5Settings>(count);
            for (int i = 0; i < count; i++) entries.Add(Socks5Settings.Read(reader));
            result = new Socks5Profiles(entries, active);
        });
        if (!restored) result = Migrate(legacy == null ? Socks5Settings.Direct : Socks5Settings.Load(legacy));
        return result;
    }

    internal void Save(ProtectedSettingsFile file)
    {
        file.Write(delegate(BinaryWriter writer) {
            writer.Write(2);
            writer.Write(ActiveIndex);
            writer.Write(Saved.Count);
            foreach (var entry in Saved) entry.Write(writer);
        });
    }
}

internal sealed class Socks5ListDialog : Form
{
    private readonly ListBox routes = new ListBox();
    private readonly List<Socks5Settings> entries;
    private readonly Button add = WorkspaceTheme.Button("添加", false);
    private readonly Button edit = WorkspaceTheme.Button("编辑", false);
    private readonly Button remove = WorkspaceTheme.Button("移除", false);
    private readonly Button probe = WorkspaceTheme.Button("测试连接", false);
    private readonly Label testResult = new Label();
    private int routeRevision;
    private bool testing;

    internal Socks5Profiles Result { get; private set; }

    internal Socks5ListDialog(Socks5Profiles current)
    {
        entries = current == null ? new List<Socks5Settings>() : new List<Socks5Settings>(current.Saved);
        Text = "SOCKS5 代理列表";
        StartPosition = FormStartPosition.CenterParent;
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(560, 438);
        MinimumSize = new Size(480, 390);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;

        var form = new TableLayoutPanel { Padding = new Padding(22), RowCount = 5, ColumnCount = 1, Margin = Padding.Empty };
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        form.Controls.Add(new Label {
            Text = "前 3 个账号默认直连，超出后自动分配下方 IP 池代理（每 IP 限 3 个）", AutoSize = true,
            Font = WorkspaceTheme.Font(11, FontStyle.Bold), Margin = Padding.Empty
        }, 0, 0);
        routes.Dock = DockStyle.Fill;
        routes.IntegralHeight = false;
        routes.AccessibleName = "共用线路";
        routes.ForeColor = WorkspaceTheme.Ink;
        routes.BackColor = WorkspaceTheme.Canvas;
        routes.BorderStyle = BorderStyle.None;
        routes.SelectedIndexChanged += delegate {
            edit.Enabled = remove.Enabled = routes.SelectedIndex > 0;
            probe.Enabled = !testing && routes.SelectedIndex >= 0;
            routeRevision++;
            testResult.Text = "";
        };
        routes.DoubleClick += delegate { if (routes.SelectedIndex > 0) EditRoute(routes.SelectedIndex - 1); };
        form.Controls.Add(routes, 0, 1);

        var manage = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 0), WrapContents = false };
        add.Click += delegate { EditRoute(-1); };
        edit.Click += delegate { if (routes.SelectedIndex > 0) EditRoute(routes.SelectedIndex - 1); };
        remove.Click += delegate {
            if (routes.SelectedIndex <= 0) return;
            entries.RemoveAt(routes.SelectedIndex - 1);
            RefreshRoutes(0);
        };
        manage.Controls.Add(add);
        manage.Controls.Add(edit);
        manage.Controls.Add(remove);
        probe.Click += TestConnection;
        manage.Controls.Add(probe);
        form.Controls.Add(manage, 0, 2);

        testResult.Dock = DockStyle.Fill;
        testResult.ForeColor = WorkspaceTheme.Muted;
        testResult.Margin = new Padding(0, 1, 0, 0);
        testResult.AccessibleName = "服务器连接测试结果";
        form.Controls.Add(testResult, 0, 3);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        var apply = WorkspaceTheme.Button("保存并使用", true);
        var cancel = WorkspaceTheme.Button("取消", false);
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(apply);
        actions.Controls.Add(cancel);
        form.Controls.Add(actions, 0, 4);
        apply.Click += delegate {
            Result = new Socks5Profiles(entries, routes.SelectedIndex - 1);
            DialogResult = DialogResult.OK;
        };
        AcceptButton = apply;
        CancelButton = cancel;
        Controls.Add(WorkspaceTheme.Card(form));
        RefreshRoutes(current == null ? 0 : current.ActiveIndex + 1);
    }

    private async void TestConnection(object sender, EventArgs args)
    {
        int index = routes.SelectedIndex;
        if (testing || index < 0) return;
        var route = index == 0 ? Socks5Settings.Direct : entries[index - 1];
        int revision = routeRevision;
        testing = true;
        probe.Enabled = false;
        testResult.ForeColor = WorkspaceTheme.Muted;
        testResult.Text = "正在测试到游戏服务器的连接…";
        try
        {
            string report = await Task.Run(() => MinecraftConnectionTest.Run(route, AccountWindow.ServerHost, AccountWindow.ServerPort));
            if (IsDisposed || Disposing || revision != routeRevision) return;
            testResult.ForeColor = report.StartsWith("服务器可达", StringComparison.Ordinal) ? WorkspaceTheme.Accent : WorkspaceTheme.Alert;
            testResult.Text = report;
        }
        finally
        {
            testing = false;
            if (!IsDisposed && !Disposing)
                probe.Enabled = routes.SelectedIndex >= 0;
        }
    }

    private void RefreshRoutes(int selected)
    {
        routes.BeginUpdate();
        routes.Items.Clear();
        routes.Items.Add("直连");
        foreach (var entry in entries) routes.Items.Add(entry.Address);
        routes.SelectedIndex = selected;
        routes.EndUpdate();
        add.Enabled = entries.Count < Socks5Profiles.MaximumSaved;
    }

    private void EditRoute(int index)
    {
        if (index < 0 && entries.Count >= Socks5Profiles.MaximumSaved) return;
        using (var dialog = new Socks5Dialog(index < 0 ? null : entries[index]))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (index < 0)
            {
                index = entries.Count;
                entries.Add(dialog.Result);
            }
            else entries[index] = dialog.Result;
            RefreshRoutes(index + 1);
        }
    }
}

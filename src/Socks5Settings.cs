using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal sealed class Socks5Settings
{
    internal static readonly Socks5Settings Direct = new Socks5Settings(false, "", 1080, "", "");
    internal readonly bool Enabled;
    internal readonly string Host;
    internal readonly ushort Port;
    internal readonly string Username;
    internal readonly string Password;
    internal readonly string LocalBindIp;

    internal Socks5Settings(bool enabled, string host, ushort port, string username, string password, string localBindIp = "")
    {
        Enabled = enabled;
        Host = host;
        Port = port;
        Username = username;
        Password = password;
        LocalBindIp = localBindIp ?? "";
    }

    internal bool IsLocalBind
    {
        get { return LocalBindIp.Length != 0; }
    }

    internal static Socks5Settings ForLocalIp(string localIp, ushort relayPort, string relayPassword)
    {
        return new Socks5Settings(true, "127.0.0.1", relayPort, localIp, relayPassword, localIp);
    }

    internal bool IsValid
    {
        get
        {
            if (!Enabled) return true;
            bool anonymous = Username.Length == 0 && Password.Length == 0;
            return Uri.CheckHostName(Host) != UriHostNameType.Unknown && Port != 0 &&
                (anonymous || (IsProxyCredential(Username) && IsProxyCredential(Password)));
        }
    }

    private static bool IsProxyCredential(string value)
    {
        return Regex.IsMatch(value, @"\A[\x21-\x7e]{1,255}\z");
    }

    internal string Address
    {
        get { return (Host.Contains(":") ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture); }
    }

    internal string DisplayName
    {
        get { return IsLocalBind ? "本机 " + LocalBindIp : (Enabled ? Address : "直连"); }
    }

    internal string RouteKey
    {
        get
        {
            if (IsLocalBind) return "LOCAL:" + LocalBindIp;
            return Enabled ? Address.ToLowerInvariant() + "\0" + Username : "DIRECT";
        }
    }

    internal static Socks5Settings Read(BinaryReader reader)
    {
        return new Socks5Settings(reader.ReadBoolean(), reader.ReadString(), reader.ReadUInt16(),
            reader.ReadString(), reader.ReadString());
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write(Enabled);
        writer.Write(Host);
        writer.Write(Port);
        writer.Write(Username);
        writer.Write(Password);
    }

    internal void ConfigureProcess(ProcessStartInfo process)
    {
        Set(process, "HOST", Host);
        Set(process, "PORT", Port.ToString(CultureInfo.InvariantCulture));
        Set(process, "USERNAME", Username);
        Set(process, "PASSWORD", Password);
    }

    private void Set(ProcessStartInfo process, string key, string value)
    {
        string variable = "MCC_SOCKS5_" + key;
        if (Enabled && value.Length != 0) process.EnvironmentVariables[variable] = value;
        else process.EnvironmentVariables.Remove(variable);
    }

    internal static Socks5Settings Load(ProtectedSettingsFile file)
    {
        Socks5Settings settings = Direct;
        file.Read(delegate(BinaryReader reader) {
            if (reader.ReadInt32() != 1) throw new InvalidDataException();
            settings = Read(reader);
            if (!settings.IsValid) throw new InvalidDataException();
        });
        return settings;
    }

    internal void Save(ProtectedSettingsFile file)
    {
        file.Write(delegate(BinaryWriter writer) {
            writer.Write(1);
            Write(writer);
        });
    }
}

internal sealed class Socks5Dialog : Form
{
    internal Socks5Settings Result { get; private set; }

    internal Socks5Dialog(Socks5Settings settings)
    {
        Text = "编辑 SOCKS5 代理";
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 438);
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;

        settings = settings ?? Socks5Settings.Direct;
        var host = new TextBox { Text = settings.Host, MaxLength = 253, AccessibleName = "代理地址" };
        var port = new TextBox { Text = settings.Port.ToString(CultureInfo.InvariantCulture), MaxLength = 5, AccessibleName = "代理端口" };
        var user = new TextBox { Text = settings.Username, MaxLength = 255, AccessibleName = "代理用户名" };
        var password = new TextBox { Text = settings.Password, MaxLength = 255, UseSystemPasswordChar = true, AccessibleName = "代理密码" };
        var feedback = new Label { Dock = DockStyle.Fill, ForeColor = WorkspaceTheme.Alert, Margin = Padding.Empty };
        var form = new TableLayoutPanel { Padding = new Padding(22), RowCount = 10, ColumnCount = 1, Margin = Padding.Empty };
        for (int i = 0; i < 4; i++)
        {
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        }
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        AddField(form, host, "代理地址（IP 或域名）", 0);
        AddField(form, port, "端口", 2);
        AddField(form, user, "代理用户名（可空）", 4);
        AddField(form, password, "代理密码（可空）", 6);
        form.Controls.Add(feedback, 0, 8);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        var save = WorkspaceTheme.Button("保存", true);
        var cancel = WorkspaceTheme.Button("取消", false);
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        actions.Controls.Add(save);
        actions.Controls.Add(cancel);
        form.Controls.Add(actions, 0, 9);
        Controls.Add(WorkspaceTheme.Card(form));
        save.Click += delegate {
            ushort portNumber;
            if (!ushort.TryParse(port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out portNumber) || portNumber == 0)
            {
                feedback.Text = "端口应为 1–65535。";
                port.Focus();
                return;
            }

            string address = host.Text.Trim();
            if (address.StartsWith("[", StringComparison.Ordinal) && address.EndsWith("]", StringComparison.Ordinal))
                address = address.Substring(1, address.Length - 2);
            var proposed = new Socks5Settings(true, address, portNumber, user.Text, password.Text);
            if (!proposed.IsValid)
            {
                feedback.Text = "请填有效的 IP 或域名。代理账号和密码需要都填或都留空，并使用可见的 ASCII 字符。";
                return;
            }
            Result = proposed;
            DialogResult = DialogResult.OK;
        };
    }

    private static void AddField(TableLayoutPanel form, TextBox input, string label, int row)
    {
        form.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = WorkspaceTheme.Muted, Margin = Padding.Empty }, 0, row);
        form.Controls.Add(WorkspaceTheme.Input(input), 0, row + 1);
    }
}

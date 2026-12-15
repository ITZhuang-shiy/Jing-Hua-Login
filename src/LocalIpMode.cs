using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum NetworkRouteMode
{
    ExternalProxy = 0,
    LocalMultiIp = 1
}

internal sealed class LocalIpAdapterEntry
{
    internal readonly string Ip;
    internal readonly string AdapterName;

    internal LocalIpAdapterEntry(string ip, string adapterName)
    {
        Ip = ip;
        AdapterName = adapterName ?? "";
    }
}

internal sealed class LocalIpConfig
{
    internal const int MaximumSaved = 100;
    internal readonly NetworkRouteMode Mode;
    internal readonly IList<string> LocalIps;

    internal LocalIpConfig(NetworkRouteMode mode, IEnumerable<string> localIps)
    {
        Mode = mode;
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (localIps != null)
        {
            foreach (string raw in localIps)
            {
                string normalized = NormalizeIPv4(raw);
                if (normalized != null && seen.Add(normalized) && list.Count < MaximumSaved)
                    list.Add(normalized);
            }
        }
        LocalIps = list.AsReadOnly();
    }

    internal static LocalIpConfig Default
    {
        get { return new LocalIpConfig(NetworkRouteMode.ExternalProxy, new string[0]); }
    }

    internal LocalIpConfig WithMode(NetworkRouteMode mode)
    {
        return new LocalIpConfig(mode, LocalIps);
    }

    internal LocalIpConfig WithLocalIps(IEnumerable<string> ips)
    {
        return new LocalIpConfig(Mode, ips);
    }

    internal static string NormalizeIPv4(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        IPAddress parsed;
        if (!IPAddress.TryParse(value.Trim(), out parsed)) return null;
        if (parsed.AddressFamily != AddressFamily.InterNetwork) return null;
        if (IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any)) return null;
        return parsed.ToString();
    }

    internal static List<LocalIpAdapterEntry> DetectLocalIPv4Addresses()
    {
        var result = new List<LocalIpAdapterEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); }
                catch { continue; }
                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address == null || uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] bytes = uni.Address.GetAddressBytes();
                    // Skip loopback (127.x.x.x) and APIPA link-local (169.254.x.x)
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254)) continue;
                    string ip = uni.Address.ToString();
                    if (seen.Add(ip))
                        result.Add(new LocalIpAdapterEntry(ip, nic.Name));
                }
            }
        }
        catch { }
        return result;
    }

    internal List<string> GetEffectiveLocalIps()
    {
        if (LocalIps.Count > 0) return new List<string>(LocalIps);
        var detected = new List<string>();
        foreach (var entry in DetectLocalIPv4Addresses())
            detected.Add(entry.Ip);
        return detected;
    }

    internal List<Socks5Settings> GetPoolRoutes(LocalIpRelay relay)
    {
        var routes = new List<Socks5Settings>();
        if (relay == null) return routes;
        var ips = GetEffectiveLocalIps();
        if (ips.Count == 0) return routes;
        relay.EnsureStarted();
        foreach (string ip in ips)
            routes.Add(Socks5Settings.ForLocalIp(ip, relay.Port, relay.Password));
        return routes;
    }

    internal static LocalIpConfig Load(ProtectedSettingsFile file)
    {
        LocalIpConfig result = Default;
        if (file == null) return result;
        file.Read(delegate(BinaryReader reader) {
            int version = reader.ReadInt32();
            if (version != 1) throw new InvalidDataException();
            int modeValue = reader.ReadInt32();
            if (modeValue != (int)NetworkRouteMode.ExternalProxy &&
                modeValue != (int)NetworkRouteMode.LocalMultiIp)
                throw new InvalidDataException();
            int count = reader.ReadInt32();
            if (count < 0 || count > MaximumSaved) throw new InvalidDataException();
            var ips = new List<string>(count);
            for (int i = 0; i < count; i++) ips.Add(reader.ReadString());
            result = new LocalIpConfig((NetworkRouteMode)modeValue, ips);
        });
        return result;
    }

    internal void Save(ProtectedSettingsFile file)
    {
        if (file == null) return;
        file.Write(delegate(BinaryWriter writer) {
            writer.Write(1);
            writer.Write((int)Mode);
            writer.Write(LocalIps.Count);
            foreach (string ip in LocalIps) writer.Write(ip);
        });
    }
}

/// <summary>
/// Loopback-only SOCKS5 relay that binds each outbound TCP connection to the
/// local IPv4 address passed in the SOCKS5 username field.
/// </summary>
internal sealed class LocalIpRelay : IDisposable
{
    private readonly object gate = new object();
    private TcpListener listener;
    private volatile bool disposed;

    internal ushort Port { get; private set; }
    internal string Password { get; private set; }

    internal LocalIpRelay()
    {
        Password = Guid.NewGuid().ToString("N");
    }

    internal void EnsureStarted()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("LocalIpRelay");
            if (listener != null) return;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            var active = listener;
            Task.Run(delegate { return AcceptLoop(active); });
        }
    }

    private async Task AcceptLoop(TcpListener activeListener)
    {
        while (!disposed)
        {
            TcpClient client;
            try { client = await activeListener.AcceptTcpClientAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (disposed) break; continue; }
            catch { if (disposed) break; continue; }

            var accepted = client;
            var ignored = Task.Run(delegate { return HandleClientAsync(accepted); });
            if (ignored == null) break;
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using (var clientStream = client.GetStream())
                {
                    // 1. SOCKS5 Greeting
                    byte[] header = await ReadExactAsync(clientStream, 2).ConfigureAwait(false);
                    if (header == null || header[0] != 5 || header[1] == 0) return;
                    byte[] methods = await ReadExactAsync(clientStream, header[1]).ConfigureAwait(false);
                    if (methods == null) return;

                    bool supportsUserPass = false;
                    for (int i = 0; i < methods.Length; i++)
                        if (methods[i] == 2) { supportsUserPass = true; break; }

                    if (!supportsUserPass)
                    {
                        await clientStream.WriteAsync(new byte[] { 5, 0xFF }, 0, 2).ConfigureAwait(false);
                        return;
                    }
                    await clientStream.WriteAsync(new byte[] { 5, 2 }, 0, 2).ConfigureAwait(false);

                    // 2. RFC 1929 Username/Password Authentication
                    byte[] authHead = await ReadExactAsync(clientStream, 2).ConfigureAwait(false);
                    if (authHead == null || authHead[0] != 1) return;
                    byte[] userBytes = await ReadExactAsync(clientStream, authHead[1]).ConfigureAwait(false);
                    if (userBytes == null) return;
                    byte[] passLenBuf = await ReadExactAsync(clientStream, 1).ConfigureAwait(false);
                    if (passLenBuf == null) return;
                    byte[] passBytes = await ReadExactAsync(clientStream, passLenBuf[0]).ConfigureAwait(false);
                    if (passBytes == null) return;

                    string requestedIp = Encoding.ASCII.GetString(userBytes);
                    string providedPass = Encoding.ASCII.GetString(passBytes);
                    IPAddress bindIp;
                    if (!string.Equals(providedPass, Password, StringComparison.Ordinal) ||
                        !IPAddress.TryParse(requestedIp, out bindIp) ||
                        bindIp.AddressFamily != AddressFamily.InterNetwork)
                    {
                        await clientStream.WriteAsync(new byte[] { 1, 1 }, 0, 2).ConfigureAwait(false);
                        return;
                    }
                    await clientStream.WriteAsync(new byte[] { 1, 0 }, 0, 2).ConfigureAwait(false);

                    // 3. SOCKS5 Connect Request
                    byte[] reqHead = await ReadExactAsync(clientStream, 4).ConfigureAwait(false);
                    if (reqHead == null || reqHead[0] != 5) return;
                    if (reqHead[1] != 1)
                    {
                        await SendReplyAsync(clientStream, 7, IPAddress.Any, 0).ConfigureAwait(false);
                        return;
                    }

                    string destHost = null;
                    IPAddress destIp = null;
                    if (reqHead[3] == 1)
                    {
                        byte[] addr = await ReadExactAsync(clientStream, 4).ConfigureAwait(false);
                        if (addr == null) return;
                        destIp = new IPAddress(addr);
                    }
                    else if (reqHead[3] == 3)
                    {
                        byte[] lenBuf = await ReadExactAsync(clientStream, 1).ConfigureAwait(false);
                        if (lenBuf == null) return;
                        byte[] nameBytes = await ReadExactAsync(clientStream, lenBuf[0]).ConfigureAwait(false);
                        if (nameBytes == null) return;
                        destHost = Encoding.ASCII.GetString(nameBytes);
                    }
                    else if (reqHead[3] == 4)
                    {
                        byte[] addr = await ReadExactAsync(clientStream, 16).ConfigureAwait(false);
                        if (addr == null) return;
                        destIp = new IPAddress(addr);
                    }
                    else
                    {
                        await SendReplyAsync(clientStream, 8, IPAddress.Any, 0).ConfigureAwait(false);
                        return;
                    }

                    byte[] portBytes = await ReadExactAsync(clientStream, 2).ConfigureAwait(false);
                    if (portBytes == null) return;
                    int destPort = (portBytes[0] << 8) | portBytes[1];

                    if (destIp == null && destHost != null)
                    {
                        IPAddress parsed;
                        if (IPAddress.TryParse(destHost, out parsed))
                        {
                            destIp = parsed;
                        }
                        else
                        {
                            bool dnsFailed = false;
                            try
                            {
                                var addrs = await Dns.GetHostAddressesAsync(destHost).ConfigureAwait(false);
                                foreach (var a in addrs)
                                    if (a.AddressFamily == bindIp.AddressFamily) { destIp = a; break; }
                            }
                            catch
                            {
                                dnsFailed = true;
                            }
                            if (dnsFailed)
                            {
                                await SendReplyAsync(clientStream, 4, IPAddress.Any, 0).ConfigureAwait(false);
                                return;
                            }
                        }
                    }

                    if (destIp == null || destIp.AddressFamily != bindIp.AddressFamily)
                    {
                        await SendReplyAsync(clientStream, 4, IPAddress.Any, 0).ConfigureAwait(false);
                        return;
                    }

                    // 4. Bind outbound socket to the requested local IPv4 and connect
                    TcpClient upstream = null;
                    byte connectError = 0;
                    try
                    {
                        upstream = new TcpClient(new IPEndPoint(bindIp, 0));
                        upstream.NoDelay = true;
                        var connectTask = upstream.ConnectAsync(destIp, destPort);
                        var completed = await Task.WhenAny(connectTask, Task.Delay(15000)).ConfigureAwait(false);
                        if (completed != connectTask)
                        {
                            connectError = 4;
                        }
                        else
                        {
                            await connectTask.ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        connectError = 5;
                    }
                    if (connectError != 0)
                    {
                        if (upstream != null) upstream.Dispose();
                        await SendReplyAsync(clientStream, connectError, IPAddress.Any, 0).ConfigureAwait(false);
                        return;
                    }

                    using (upstream)
                    using (var upstreamStream = upstream.GetStream())
                    {
                        var localEp = upstream.Client.LocalEndPoint as IPEndPoint;
                        await SendReplyAsync(clientStream, 0,
                            localEp != null ? localEp.Address : bindIp,
                            localEp != null ? localEp.Port : 0).ConfigureAwait(false);

                        // 5. Bidirectional TCP relay
                        var t1 = RelayStreamAsync(clientStream, upstreamStream);
                        var t2 = RelayStreamAsync(upstreamStream, clientStream);
                        await Task.WhenAny(t1, t2).ConfigureAwait(false);
                        try { client.Client.Shutdown(SocketShutdown.Both); } catch { }
                        try { upstream.Client.Shutdown(SocketShutdown.Both); } catch { }
                        await Task.WhenAll(t1, t2).ConfigureAwait(false);
                    }
                }
            }
            catch { }
        }
    }

    private static async Task RelayStreamAsync(Stream source, Stream destination)
    {
        byte[] buffer = new byte[16384];
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                await destination.WriteAsync(buffer, 0, read).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int length)
    {
        byte[] buf = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = await stream.ReadAsync(buf, offset, length - offset).ConfigureAwait(false);
            if (read <= 0) return null;
            offset += read;
        }
        return buf;
    }

    private static Task SendReplyAsync(Stream stream, byte rep, IPAddress boundAddr, int boundPort)
    {
        byte[] ipBytes = boundAddr.AddressFamily == AddressFamily.InterNetwork
            ? boundAddr.GetAddressBytes()
            : new byte[] { 0, 0, 0, 0 };
        byte[] reply = new byte[] {
            5, rep, 0, 1,
            ipBytes[0], ipBytes[1], ipBytes[2], ipBytes[3],
            (byte)((boundPort >> 8) & 0xFF), (byte)(boundPort & 0xFF)
        };
        return stream.WriteAsync(reply, 0, reply.Length);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (listener != null)
            {
                try { listener.Stop(); } catch { }
                listener = null;
            }
        }
    }
}

internal sealed class LocalIpListDialog : Form
{
    private readonly ListBox ipList = new ListBox();
    private readonly List<string> entries;
    private readonly Dictionary<string, string> adapterMap = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Button scanBtn = WorkspaceTheme.Button("自动扫描本机 IP", false);
    private readonly Button addBtn = WorkspaceTheme.Button("手动添加", false);
    private readonly Button removeBtn = WorkspaceTheme.Button("移除", false);
    private readonly Button probeBtn = WorkspaceTheme.Button("测试连接", false);
    private readonly Label testResult = new Label();
    private int listRevision;
    private bool testing;

    internal List<string> ResultIps { get; private set; }

    internal LocalIpListDialog(LocalIpConfig current)
    {
        RefreshAdapterMap();
        entries = current != null && current.LocalIps.Count > 0
            ? new List<string>(current.LocalIps)
            : (current != null ? current.GetEffectiveLocalIps() : new List<string>());

        Text = "本地多 IP 列表";
        StartPosition = FormStartPosition.CenterParent;
        Font = WorkspaceTheme.Font(10);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(590, 468);
        MinimumSize = new Size(510, 410);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;

        var form = new TableLayoutPanel { Padding = new Padding(22), RowCount = 6, ColumnCount = 1, Margin = Padding.Empty };
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));

        form.Controls.Add(new Label {
            Text = "每 3 个账号自动切换 1 个本机局域网 IP（支持单网卡多 IP / 多网卡）",
            AutoSize = true, Font = WorkspaceTheme.Font(11, FontStyle.Bold), Margin = Padding.Empty
        }, 0, 0);

        ipList.Dock = DockStyle.Fill;
        ipList.IntegralHeight = false;
        ipList.AccessibleName = "本地 IP 列表";
        ipList.ForeColor = WorkspaceTheme.Ink;
        ipList.BackColor = WorkspaceTheme.Canvas;
        ipList.BorderStyle = BorderStyle.None;
        ipList.SelectedIndexChanged += delegate {
            bool hasSel = ipList.SelectedIndex >= 0 && ipList.SelectedIndex < entries.Count;
            removeBtn.Enabled = hasSel;
            probeBtn.Enabled = !testing && hasSel;
            listRevision++;
            testResult.Text = "";
        };
        form.Controls.Add(ipList, 0, 1);

        var manage = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 0), WrapContents = false };
        scanBtn.Click += delegate { ScanLocalIps(); };
        addBtn.Click += delegate { AddManualIp(); };
        removeBtn.Click += delegate {
            int idx = ipList.SelectedIndex;
            if (idx < 0 || idx >= entries.Count) return;
            entries.RemoveAt(idx);
            RefreshList(Math.Min(idx, entries.Count - 1));
        };
        probeBtn.Click += TestSelectedIp;
        manage.Controls.Add(scanBtn);
        manage.Controls.Add(addBtn);
        manage.Controls.Add(removeBtn);
        manage.Controls.Add(probeBtn);
        form.Controls.Add(manage, 0, 2);

        testResult.Dock = DockStyle.Fill;
        testResult.ForeColor = WorkspaceTheme.Muted;
        testResult.Margin = new Padding(0, 1, 0, 0);
        form.Controls.Add(testResult, 0, 3);

        form.Controls.Add(new Label {
            Text = "提示：可在 Windows 网卡「IPv4 属性 → 高级」里添加多个同网段空闲 IP，再点「自动扫描本机 IP」。",
            Dock = DockStyle.Fill, ForeColor = WorkspaceTheme.Muted, Margin = Padding.Empty
        }, 0, 4);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        var apply = WorkspaceTheme.Button("保存并使用", true);
        var cancel = WorkspaceTheme.Button("取消", false);
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(apply);
        actions.Controls.Add(cancel);
        form.Controls.Add(actions, 0, 5);

        apply.Click += delegate {
            if (entries.Count == 0)
            {
                testResult.ForeColor = WorkspaceTheme.Alert;
                testResult.Text = "请至少保留或扫描 1 个本机 IPv4 地址。";
                return;
            }
            ResultIps = new List<string>(entries);
            DialogResult = DialogResult.OK;
        };

        AcceptButton = apply;
        CancelButton = cancel;
        Controls.Add(WorkspaceTheme.Card(form));
        RefreshList(entries.Count > 0 ? 0 : -1);
    }

    private void RefreshAdapterMap()
    {
        adapterMap.Clear();
        foreach (var item in LocalIpConfig.DetectLocalIPv4Addresses())
            adapterMap[item.Ip] = item.AdapterName;
    }

    private void ScanLocalIps()
    {
        RefreshAdapterMap();
        var existing = new HashSet<string>(entries, StringComparer.Ordinal);
        int added = 0;
        foreach (var item in LocalIpConfig.DetectLocalIPv4Addresses())
        {
            if (existing.Add(item.Ip) && entries.Count < LocalIpConfig.MaximumSaved)
            {
                entries.Add(item.Ip);
                added++;
            }
        }
        RefreshList(entries.Count > 0 ? Math.Max(0, ipList.SelectedIndex) : -1);
        testResult.ForeColor = WorkspaceTheme.Accent;
        testResult.Text = added > 0
            ? "已扫描并新增 " + added + " 个本机 IP（当前共 " + entries.Count + " 个，上限 " + (entries.Count * AccountManager.MaximumAccountsPerRoute) + " 账号）。"
            : "扫描完成，当前网卡共有 " + adapterMap.Count + " 个可用 IPv4 地址，无新增项。";
    }

    private void AddManualIp()
    {
        if (entries.Count >= LocalIpConfig.MaximumSaved) return;
        using (var prompt = new Form())
        {
            prompt.Text = "手动添加本机 IP";
            prompt.Font = WorkspaceTheme.Font(10);
            prompt.AutoScaleMode = AutoScaleMode.Font;
            prompt.StartPosition = FormStartPosition.CenterParent;
            prompt.FormBorderStyle = FormBorderStyle.FixedDialog;
            prompt.MinimizeBox = prompt.MaximizeBox = false;
            prompt.ShowInTaskbar = false;
            prompt.ClientSize = new Size(380, 190);
            prompt.BackColor = WorkspaceTheme.Canvas;
            prompt.ForeColor = WorkspaceTheme.Ink;

            var box = new TextBox { MaxLength = 15, AccessibleName = "本机 IPv4 地址" };
            var err = new Label { Dock = DockStyle.Fill, ForeColor = WorkspaceTheme.Alert, Margin = Padding.Empty };
            var layout = new TableLayoutPanel { Padding = new Padding(20), RowCount = 4, ColumnCount = 1, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(new Label { Text = "请输入本机网卡已配置的 IPv4 地址（如 192.168.1.102）", AutoSize = true, ForeColor = WorkspaceTheme.Muted, Margin = Padding.Empty }, 0, 0);
            layout.Controls.Add(WorkspaceTheme.Input(box), 0, 1);
            layout.Controls.Add(err, 0, 2);
            var btns = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
            var ok = WorkspaceTheme.Button("添加", true);
            var cancel = WorkspaceTheme.Button("取消", false);
            cancel.DialogResult = DialogResult.Cancel;
            btns.Controls.Add(ok);
            btns.Controls.Add(cancel);
            layout.Controls.Add(btns, 0, 3);
            prompt.Controls.Add(WorkspaceTheme.Card(layout));
            prompt.AcceptButton = ok;
            prompt.CancelButton = cancel;

            string acceptedIp = null;
            ok.Click += delegate {
                string normalized = LocalIpConfig.NormalizeIPv4(box.Text);
                if (normalized == null)
                {
                    err.Text = "请输入有效的局域网/公网 IPv4 地址（不能为 127.0.0.1）。";
                    box.Focus();
                    return;
                }
                if (entries.Contains(normalized))
                {
                    err.Text = "该 IP 已在列表中。";
                    box.Focus();
                    return;
                }
                acceptedIp = normalized;
                prompt.DialogResult = DialogResult.OK;
            };

            if (prompt.ShowDialog(this) == DialogResult.OK && acceptedIp != null)
            {
                RefreshAdapterMap();
                entries.Add(acceptedIp);
                RefreshList(entries.Count - 1);
            }
        }
    }

    private async void TestSelectedIp(object sender, EventArgs args)
    {
        int idx = ipList.SelectedIndex;
        if (testing || idx < 0 || idx >= entries.Count) return;
        string ip = entries[idx];
        var route = new Socks5Settings(false, "", 0, "", "", ip);
        int revision = listRevision;
        testing = true;
        probeBtn.Enabled = false;
        testResult.ForeColor = WorkspaceTheme.Muted;
        testResult.Text = "正在通过本机 IP " + ip + " 测试连接游戏服务器…";
        try
        {
            string report = await Task.Run(() => MinecraftConnectionTest.Run(route, AccountWindow.ServerHost, AccountWindow.ServerPort));
            if (IsDisposed || Disposing || revision != listRevision) return;
            testResult.ForeColor = report.StartsWith("服务器可达", StringComparison.Ordinal) ? WorkspaceTheme.Accent : WorkspaceTheme.Alert;
            testResult.Text = report;
        }
        finally
        {
            testing = false;
            if (!IsDisposed && !Disposing)
                probeBtn.Enabled = ipList.SelectedIndex >= 0 && ipList.SelectedIndex < entries.Count;
        }
    }

    private void RefreshList(int selectedIndex)
    {
        ipList.BeginUpdate();
        ipList.Items.Clear();
        foreach (string ip in entries)
        {
            string adapter;
            string label = adapterMap.TryGetValue(ip, out adapter)
                ? ip + "   (" + adapter + ")"
                : ip + "   (当前未在网卡检测到)";
            ipList.Items.Add(label);
        }
        if (selectedIndex >= 0 && selectedIndex < ipList.Items.Count)
            ipList.SelectedIndex = selectedIndex;
        ipList.EndUpdate();
        bool hasSel = ipList.SelectedIndex >= 0;
        removeBtn.Enabled = hasSel;
        probeBtn.Enabled = !testing && hasSel;
        addBtn.Enabled = entries.Count < LocalIpConfig.MaximumSaved;
    }
}

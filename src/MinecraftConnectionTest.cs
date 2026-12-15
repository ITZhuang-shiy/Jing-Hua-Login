using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class MinecraftConnectionTest
{
    private const int TimeoutMilliseconds = 7000;
    private const int MaximumPacketBytes = 1024 * 1024;
    private const int ProtocolVersion = 340; // Java 1.12.2.

    internal static string Run(Socks5Settings route, string server, int port)
    {
        var elapsed = Stopwatch.StartNew();
        bool useSocks5 = route.Enabled && !route.IsLocalBind;
        string phase = route.IsLocalBind ? "通过本机 IP 连接服务器" : (useSocks5 ? "连接代理" : "连接服务器");
        bool tunnelReady = false;
        try
        {
            TcpClient client;
            if (route.IsLocalBind)
            {
                IPAddress bindIp;
                if (!IPAddress.TryParse(route.LocalBindIp, out bindIp))
                    return "本机 IP 格式无效：" + route.LocalBindIp;
                try
                {
                    client = new TcpClient(new IPEndPoint(bindIp, 0));
                }
                catch (SocketException)
                {
                    return "本机网卡未配置该 IP（" + route.LocalBindIp + "），请先在 Windows 网络设置中添加。";
                }
            }
            else
            {
                client = new TcpClient();
            }

            using (client)
            {
                if (route.IsLocalBind)
                {
                    IPAddress targetIp = ResolveTargetAddress(server, IPAddress.Parse(route.LocalBindIp).AddressFamily, elapsed);
                    if (targetIp == null) return "无法解析游戏服务器地址。";
                    var connect = client.ConnectAsync(targetIp, port);
                    if (!connect.Wait(Remaining(elapsed))) throw new TimeoutException();
                }
                else
                {
                    var connect = client.ConnectAsync(useSocks5 ? route.Host : server, useSocks5 ? route.Port : port);
                    if (!connect.Wait(Remaining(elapsed))) throw new TimeoutException();
                }
                client.NoDelay = true;
                using (NetworkStream stream = client.GetStream())
                {
                    if (useSocks5)
                    {
                        phase = "SOCKS5 握手";
                        byte[] hello = route.Username.Length == 0 ? new byte[] { 5, 1, 0 } : new byte[] { 5, 2, 0, 2 };
                        Write(stream, hello, elapsed);
                        byte[] method = Read(stream, 2, elapsed);
                        if (method[0] != 5) return "代理未返回 SOCKS5 响应。";
                        if (method[1] == 2)
                        {
                            phase = "代理认证";
                            if (route.Username.Length == 0) return "代理要求账号和密码。";
                            byte[] username = Encoding.ASCII.GetBytes(route.Username);
                            byte[] password = Encoding.ASCII.GetBytes(route.Password);
                            byte[] request = new byte[3 + username.Length + password.Length];
                            try
                            {
                                request[0] = 1;
                                request[1] = (byte)username.Length;
                                Buffer.BlockCopy(username, 0, request, 2, username.Length);
                                request[2 + username.Length] = (byte)password.Length;
                                Buffer.BlockCopy(password, 0, request, 3 + username.Length, password.Length);
                                Write(stream, request, elapsed);
                                byte[] auth = Read(stream, 2, elapsed);
                                if (auth[0] != 1 || auth[1] != 0) return "代理认证失败，请检查账号和密码。";
                            }
                            finally
                            {
                                Array.Clear(password, 0, password.Length);
                                Array.Clear(request, 0, request.Length);
                            }
                        }
                        else if (method[1] != 0) return "代理拒绝认证方式，请检查 SOCKS5 设置。";

                        phase = "通过代理连接服务器";
                        byte[] host = Encoding.ASCII.GetBytes(server);
                        byte[] open = new byte[7 + host.Length];
                        open[0] = 5;
                        open[1] = 1;
                        open[3] = 3;
                        open[4] = (byte)host.Length;
                        Buffer.BlockCopy(host, 0, open, 5, host.Length);
                        open[5 + host.Length] = (byte)(port >> 8);
                        open[6 + host.Length] = (byte)port;
                        Write(stream, open, elapsed);
                        byte[] reply = Read(stream, 4, elapsed);
                        if (reply[0] != 5 || reply[2] != 0) return "代理返回的连接响应无效。";
                        if (reply[1] != 0) return "代理无法连接游戏服务器（SOCKS5 错误 " + reply[1] + "）。";
                        int addressLength;
                        switch (reply[3])
                        {
                            case 1: addressLength = 4; break;
                            case 3: addressLength = Read(stream, 1, elapsed)[0]; break;
                            case 4: addressLength = 16; break;
                            default: return "代理返回的地址格式无效。";
                        }
                        Read(stream, addressLength + 2, elapsed);
                    }

                    tunnelReady = true;
                    phase = "游戏服务器状态查询";
                    using (var handshake = new MemoryStream())
                    {
                        handshake.WriteByte(0);
                        WriteVarInt(handshake, ProtocolVersion);
                        byte[] host = Encoding.UTF8.GetBytes(server);
                        WriteVarInt(handshake, host.Length);
                        handshake.Write(host, 0, host.Length);
                        handshake.WriteByte((byte)(port >> 8));
                        handshake.WriteByte((byte)port);
                        handshake.WriteByte(1); // Status state, no login.
                        WritePacket(stream, handshake.ToArray(), elapsed);
                    }
                    WritePacket(stream, new byte[] { 0 }, elapsed);
                    byte[] status = ReadPacket(stream, elapsed);
                    if (status[0] != 0) throw new InvalidDataException();

                    phase = "游戏服务器延迟测试";
                    var body = new byte[9];
                    body[0] = 1;
                    Buffer.BlockCopy(Guid.NewGuid().ToByteArray(), 0, body, 1, 8);
                    long sent = elapsed.ElapsedMilliseconds;
                    WritePacket(stream, body, elapsed);
                    byte[] pong = ReadPacket(stream, elapsed);
                    if (pong.Length != body.Length) throw new InvalidDataException();
                    for (int i = 0; i < pong.Length; ++i)
                        if (pong[i] != body[i]) throw new InvalidDataException();
                    long rtt = elapsed.ElapsedMilliseconds - sent;
                    return "服务器可达 · 延迟 " + (rtt == 0 ? "<1" : rtt.ToString()) + " ms";
                }
            }
        }
        catch (TimeoutException) { return Failure(phase, "超时", tunnelReady); }
        catch (InvalidDataException) { return Failure(phase, "响应无效", tunnelReady); }
        catch (IOException error)
        {
            var socket = error.InnerException as SocketException;
            return Failure(phase, socket != null && socket.SocketErrorCode == SocketError.TimedOut ? "超时" : "无响应", tunnelReady);
        }
        catch (AggregateException) { return Failure(phase, "失败", tunnelReady); }
        catch (SocketException) { return Failure(phase, "失败", tunnelReady); }
    }

    private static IPAddress ResolveTargetAddress(string host, AddressFamily family, Stopwatch elapsed)
    {
        IPAddress parsed;
        if (IPAddress.TryParse(host, out parsed))
            return parsed.AddressFamily == family ? parsed : null;
        var task = Dns.GetHostAddressesAsync(host);
        if (!task.Wait(Remaining(elapsed))) throw new TimeoutException();
        foreach (var addr in task.Result)
            if (addr.AddressFamily == family) return addr;
        return null;
    }

    private static string Failure(string phase, string error, bool connected)
    {
        return (connected ? "TCP 已连通 · " : "") + phase + error + "。";
    }

    private static int Remaining(Stopwatch elapsed)
    {
        long left = TimeoutMilliseconds - elapsed.ElapsedMilliseconds;
        if (left <= 0) throw new TimeoutException();
        return (int)left;
    }

    private static byte[] Read(NetworkStream stream, int length, Stopwatch elapsed)
    {
        var data = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            stream.ReadTimeout = Remaining(elapsed);
            int count = stream.Read(data, offset, length - offset);
            if (count == 0) throw new EndOfStreamException();
            offset += count;
        }
        return data;
    }

    private static void Write(NetworkStream stream, byte[] data, Stopwatch elapsed)
    {
        stream.WriteTimeout = Remaining(elapsed);
        stream.Write(data, 0, data.Length);
    }

    private static byte[] ReadPacket(NetworkStream stream, Stopwatch elapsed)
    {
        int length = 0;
        for (int shift = 0; shift <= 21; shift += 7)
        {
            int value = Read(stream, 1, elapsed)[0];
            length |= (value & 0x7f) << shift;
            if ((value & 0x80) != 0) continue;
            if (length < 1 || length > MaximumPacketBytes) throw new InvalidDataException();
            return Read(stream, length, elapsed);
        }
        throw new InvalidDataException();
    }

    private static void WritePacket(NetworkStream stream, byte[] payload, Stopwatch elapsed)
    {
        using (var packet = new MemoryStream())
        {
            WriteVarInt(packet, payload.Length);
            packet.Write(payload, 0, payload.Length);
            Write(stream, packet.ToArray(), elapsed);
        }
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        while (value >= 128)
        {
            stream.WriteByte((byte)((value & 0x7f) | 0x80));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }
}

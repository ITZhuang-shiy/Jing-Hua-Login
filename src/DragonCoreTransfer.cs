//MCCScript 1.0
MCC.LoadBot(new DragonCoreTransfer());
//MCCScript Extensions

class DragonCoreTransfer : ChatBot
{
    private const string Server = "jhsy.mcone.cc";
    private const string Target = "镜花水月考古二区";
    private const string Channel = "dragoncore:main";
    private DateTime loginDeadline;
    private DateTime sendAt;
    private DateTime responseDeadline;
    private bool loginIssued;
    private bool sent;
    private bool finished;

    public override void Initialize()
    {
        if (!string.Equals(GetServerHost(), Server, StringComparison.OrdinalIgnoreCase) ||
            GetServerPort() != 25565)
        {
            finished = true;
            return;
        }

        RegisterPluginChannel(Channel);
    }

    public override void GetText(string text)
    {
        if (finished)
            return;

        string message = GetVerbatim(text).Trim();
        if (loginIssued && !sent && sendAt == default(DateTime) && DateTime.UtcNow <= loginDeadline &&
            (message.StartsWith("[玩家系统] 已成功登录", StringComparison.Ordinal) ||
             message.StartsWith("[玩家系统] 你已经登陆过了", StringComparison.Ordinal)))
        {
            sendAt = DateTime.UtcNow.AddMilliseconds(700);
        }

        if (sent && message.Contains("正在传送至服务器") && message.Contains(Target))
        {
            finished = true;
            LogToConsole("DC_TRANSFER_CONFIRMED " + Target);
        }
    }

    public override void Update()
    {
        if (finished)
            return;

        DateTime now = DateTime.UtcNow;
        if (!loginIssued)
        {
            // The launcher sends /login through the private console input pipe.
            loginIssued = true;
            loginDeadline = now.AddSeconds(35);
            LogToConsole("DC_TRANSFER_WAIT_LOGIN");
            return;
        }

        if (!sent && sendAt != default(DateTime) && now >= sendAt)
        {
            sent = true;
            responseDeadline = now.AddSeconds(12);
            byte[] target = Encoding.UTF8.GetBytes(Target);
            // DragonCore menu selection: side marker, message type, UTF-8 name, empty argument list.
            byte[] request = new byte[10 + target.Length];
            request[0] = 0x40;
            request[4] = 0x05;
            request[5] = (byte)target.Length;
            Buffer.BlockCopy(target, 0, request, 6, target.Length);
            if (SendPluginChannelMessage(Channel, request, true))
            {
                LogToConsole("DC_TRANSFER_REQUESTED " + Target);
            }
            else
            {
                finished = true;
                LogToConsole("DC_TRANSFER_SEND_FAILED");
            }
        }
        else if (sent && now > responseDeadline)
        {
            finished = true;
            LogToConsole("DC_TRANSFER_NO_CONFIRMATION");
        }
        else if (!sent && sendAt == default(DateTime) && now > loginDeadline)
        {
            finished = true;
            LogToConsole("DC_TRANSFER_NO_LOGIN_CONFIRMATION");
        }
    }
}

//MCCScript 1.0
MCC.LoadBot(new DragonCoreTransfer());
//MCCScript Extensions

class DragonCoreTransfer : ChatBot
{
    private const string Server = "jhsy.mcone.cc";
    private const string Channel = "dragoncore:main";
    private const string ZoneFile = "target-zone.txt";
    private static readonly string[] Targets = new[]
    {
        "镜花水月考古二区",
        "镜花水月考古三区",
        "镜花水月考古四区"
    };

    private string[] candidateTargets;
    private int targetIndex;
    private string currentTarget = Targets[0];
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

        candidateTargets = BuildTargetOrder();
        targetIndex = 0;
        currentTarget = candidateTargets[0];
        RegisterPluginChannel(Channel);
    }

    private static string[] BuildTargetOrder()
    {
        var list = new List<string>(Targets);
        var rng = new Random(Guid.NewGuid().GetHashCode());
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            string tmp = list[i];
            list[i] = list[j];
            list[j] = tmp;
        }

        try
        {
            if (System.IO.File.Exists(ZoneFile))
            {
                string preferred = System.IO.File.ReadAllText(ZoneFile, Encoding.UTF8).Trim();
                int idx = list.IndexOf(preferred);
                if (idx > 0)
                {
                    list.RemoveAt(idx);
                    list.Insert(0, preferred);
                }
            }
        }
        catch { }

        return list.ToArray();
    }

    public override void GetText(string text)
    {
        if (finished)
            return;

        string message = StripColor(GetVerbatim(text)).Trim();
        if (loginIssued && !sent && sendAt == default(DateTime) && DateTime.UtcNow <= loginDeadline &&
            (message.StartsWith("[玩家系统] 已成功登录", StringComparison.Ordinal) ||
             message.StartsWith("[玩家系统] 你已经登陆过了", StringComparison.Ordinal)))
        {
            sendAt = DateTime.UtcNow.AddMilliseconds(700);
        }

        if (sent && message.Contains("正在传送至服务器") && message.Contains(currentTarget))
        {
            finished = true;
            LogToConsole("DC_TRANSFER_CONFIRMED " + currentTarget);
            return;
        }

        if (sent && (message.Contains("人数已满") || message.Contains("服务器已满") || message.Contains("未开放") || message.Contains("维护中")))
        {
            TryNextTargetOrFail();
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
            RequestCurrentTarget();
        }
        else if (sent && now > responseDeadline)
        {
            TryNextTargetOrFail();
        }
        else if (!sent && sendAt == default(DateTime) && now > loginDeadline)
        {
            finished = true;
            LogToConsole("DC_TRANSFER_NO_LOGIN_CONFIRMATION");
        }
    }

    private void RequestCurrentTarget()
    {
        sent = true;
        currentTarget = candidateTargets[targetIndex];
        responseDeadline = DateTime.UtcNow.AddSeconds(10);
        byte[] target = Encoding.UTF8.GetBytes(currentTarget);
        // DragonCore menu selection: side marker, message type, UTF-8 name, empty argument list.
        byte[] request = new byte[10 + target.Length];
        request[0] = 0x40;
        request[4] = 0x05;
        request[5] = (byte)target.Length;
        Buffer.BlockCopy(target, 0, request, 6, target.Length);
        if (SendPluginChannelMessage(Channel, request, true))
        {
            LogToConsole("DC_TRANSFER_REQUESTED " + currentTarget);
        }
        else
        {
            finished = true;
            LogToConsole("DC_TRANSFER_SEND_FAILED");
        }
    }

    private void TryNextTargetOrFail()
    {
        if (targetIndex + 1 < candidateTargets.Length)
        {
            targetIndex++;
            sent = false;
            sendAt = DateTime.UtcNow.AddMilliseconds(900);
            LogToConsole("DC_TRANSFER_RETRY " + candidateTargets[targetIndex]);
        }
        else
        {
            finished = true;
            LogToConsole("DC_TRANSFER_NO_CONFIRMATION");
        }
    }

    private static string StripColor(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return System.Text.RegularExpressions.Regex.Replace(value, @"§[0-9A-FK-ORa-fk-or]", "");
    }
}

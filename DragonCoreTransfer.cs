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
    private DateTime confirmAt;
    private DateTime confirmDeadline;
    private bool loginIssued;
    private bool sent;
    private bool transferring;
    private bool respawnedAfterSend;
    private bool finished;

    public override void Initialize()
    {
        if (!string.Equals(GetServerHost(), Server, StringComparison.OrdinalIgnoreCase) ||
            GetServerPort() != 25565)
        {
            finished = true;
            UnloadBot();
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

    public override void OnRespawn()
    {
        if (finished || !sent)
            return;

        respawnedAfterSend = true;
        transferring = true;
        DateTime now = DateTime.UtcNow;
        if (confirmDeadline == default(DateTime))
            confirmDeadline = now.AddSeconds(5);
        // Wait briefly after BungeeCord subserver switch (and McClient.ClearTasks) before confirming.
        DateTime settle = now.AddMilliseconds(800);
        if (confirmAt == default(DateTime) || settle < confirmAt)
            confirmAt = settle;
    }

    public override void GetText(string text)
    {
        if (finished)
            return;

        string message = StripColor(GetVerbatim(text)).Trim();
        if (loginIssued && !sent && !transferring && sendAt == default(DateTime) && DateTime.UtcNow <= loginDeadline &&
            (message.StartsWith("[玩家系统] 已成功登录", StringComparison.Ordinal) ||
             message.StartsWith("[玩家系统] 你已经登陆过了", StringComparison.Ordinal)))
        {
            sendAt = DateTime.UtcNow.AddMilliseconds(700);
        }

        if (sent && !transferring && message.Contains("正在传送至服务器") && message.Contains(currentTarget))
        {
            transferring = true;
            DateTime now = DateTime.UtcNow;
            confirmDeadline = now.AddSeconds(5);
            if (respawnedAfterSend)
                confirmAt = now.AddMilliseconds(600);
            return;
        }

        if (sent && message.Contains("同步已完成"))
        {
            transferring = true;
            DateTime now = DateTime.UtcNow;
            if (confirmDeadline == default(DateTime))
                confirmDeadline = now.AddSeconds(5);
            DateTime settle = now.AddMilliseconds(500);
            if (confirmAt == default(DateTime) || settle < confirmAt)
                confirmAt = settle;
            return;
        }

        if (sent && !transferring &&
            (message.Contains("人数已满") || message.Contains("服务器已满") || message.Contains("未开放") || message.Contains("维护中")))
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

        if (transferring)
        {
            if ((confirmAt != default(DateTime) && now >= confirmAt) ||
                (confirmDeadline != default(DateTime) && now >= confirmDeadline))
            {
                finished = true;
                LogToConsole("DC_TRANSFER_CONFIRMED " + currentTarget);
                UnloadBot();
            }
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
            UnloadBot();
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
            UnloadBot();
        }
    }

    private void TryNextTargetOrFail()
    {
        if (targetIndex + 1 < candidateTargets.Length)
        {
            targetIndex++;
            sent = false;
            transferring = false;
            respawnedAfterSend = false;
            confirmAt = default(DateTime);
            confirmDeadline = default(DateTime);
            sendAt = DateTime.UtcNow.AddMilliseconds(900);
            LogToConsole("DC_TRANSFER_RETRY " + candidateTargets[targetIndex]);
        }
        else
        {
            finished = true;
            LogToConsole("DC_TRANSFER_NO_CONFIRMATION");
            UnloadBot();
        }
    }

    private static string StripColor(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return System.Text.RegularExpressions.Regex.Replace(value, @"§[0-9A-FK-ORa-fk-or]", "");
    }
}

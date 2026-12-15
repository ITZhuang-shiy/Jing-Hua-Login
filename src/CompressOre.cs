//MCCScript 1.0
MCC.LoadBot(new CompressOre());
//MCCScript Extensions

class CompressOre : ChatBot
{
    private const string Channel = "dragoncore:main";
    private const string TargetOreName = "红铭碎末";
    private const int DefaultCompressMenuSlot = 12;
    private const int DefaultTargetOreSlot = 21;

    private static readonly MinecraftClient.Mapping.Location NpcSpot = new MinecraftClient.Mapping.Location(60.8, 76.0, 97.2);
    private static readonly MinecraftClient.Mapping.Location StandSpot = new MinecraftClient.Mapping.Location(60.5, 76.0, 98.5);

    private int state; // 1=wait return tp, 2=walking to npc, 3=wait dialogue, 4=wait comp gui, 5=wait chat summary
    private int dlgId = -1;
    private int compId = -1;
    private int npcId = -1;
    private bool retriedInteract;
    private bool clickedCompMenu;
    private bool clickedOre;
    private bool teleportNoted;
    private bool finished;

    private DateTime nextActionAt;
    private DateTime phaseDeadline;
    private DateTime guiReadyAt;
    private readonly List<string> exchangeMessages = new List<string>();

    public override void Initialize()
    {
        if (!GetInventoryEnabled() || !GetEntityHandlingEnabled())
        {
            Finish("MCC_ORE_FAILED 未启用背包或实体追踪");
            return;
        }

        RegisterPluginChannel(Channel);
        LogToConsole("MCC_ORE_STARTED");

        var loc = GetCurrentLocation();
        if (IsNearSpawn(loc))
        {
            BeginWalkToNpc();
        }
        else
        {
            state = 1;
            SendDcCustom("回城");
            LogToConsole("MCC_ORE_RETURNING_SPAWN");
            phaseDeadline = DateTime.UtcNow.AddSeconds(10);
            nextActionAt = DateTime.UtcNow.AddMilliseconds(800);
        }
    }

    private static bool IsNearSpawn(MinecraftClient.Mapping.Location loc)
    {
        return loc.Distance(NpcSpot) <= 10.0 && Math.Abs(loc.Y - NpcSpot.Y) <= 2.5;
    }

    private void BeginWalkToNpc()
    {
        var loc = GetCurrentLocation();
        if (loc.Distance(NpcSpot) <= 2.6)
        {
            InteractNpc();
            return;
        }

        state = 2;
        WalkToLocation(StandSpot, TimeSpan.FromMilliseconds(1500));
        phaseDeadline = DateTime.UtcNow.AddSeconds(8);
        nextActionAt = DateTime.UtcNow.AddMilliseconds(400);
        LogToConsole("MCC_ORE_WALKING_NPC");
    }

    private void InteractNpc()
    {
        CancelMovementPath();
        npcId = FindCompressionNpc();
        if (npcId < 0)
        {
            Finish("MCC_ORE_FAILED 未找到矿物压缩NPC");
            return;
        }

        var ents = GetEntities();
        if (ents.ContainsKey(npcId))
            LookAtLocation(ents[npcId].Location);

        state = 3;
        dlgId = -1;
        clickedCompMenu = false;
        retriedInteract = false;
        guiReadyAt = default(DateTime);
        nextActionAt = DateTime.UtcNow.AddMilliseconds(1800);
        phaseDeadline = DateTime.UtcNow.AddSeconds(8);
        InteractEntity(npcId, MinecraftClient.Mapping.InteractType.InteractAt, Hand.MainHand);
        LogToConsole("MCC_ORE_INTERACT_NPC id=" + npcId);
    }

    private int FindCompressionNpc()
    {
        int bestId = -1;
        double bestDist = 3.0;
        foreach (var kv in GetEntities())
        {
            var e = kv.Value;
            if (e.Type == MinecraftClient.Mapping.EntityType.ArmorStand) continue;
            if (!string.IsNullOrEmpty(e.Name)) continue;
            double d = e.Location.Distance(NpcSpot);
            if (d < bestDist)
            {
                bestDist = d;
                bestId = e.ID;
            }
        }
        return bestId;
    }

    public override void OnInventoryOpen(int id)
    {
        if (finished) return;
        var invs = GetInventories();
        if (!invs.ContainsKey(id)) return;
        string title = StripColor(invs[id].Title ?? "");
        if (state == 3 && title.Contains("对话"))
        {
            dlgId = id;
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(550);
            phaseDeadline = DateTime.UtcNow.AddSeconds(8);
        }
        else if ((state == 3 || state == 4) && title.Contains("压缩"))
        {
            compId = id;
            state = 4;
            clickedOre = false;
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(600);
            phaseDeadline = DateTime.UtcNow.AddSeconds(8);
        }
    }

    public override void OnInventoryUpdate(int id)
    {
        if (finished) return;
        if (state == 3 && id == dlgId && !clickedCompMenu)
        {
            var invs = GetInventories();
            if (invs.ContainsKey(id) && invs[id].Items.ContainsKey(DefaultCompressMenuSlot))
                guiReadyAt = DateTime.UtcNow.AddMilliseconds(300);
        }
        else if (state == 4 && id == compId && !clickedOre)
        {
            var invs = GetInventories();
            if (invs.ContainsKey(id) && invs[id].Items.ContainsKey(DefaultTargetOreSlot))
                guiReadyAt = DateTime.UtcNow.AddMilliseconds(350);
        }
    }

    public override void GetText(string text)
    {
        if (finished) return;
        string msg = StripColor(GetVerbatim(text)).Trim();
        if (string.IsNullOrEmpty(msg)) return;

        if (state == 1 && msg.Contains("正在传送"))
            teleportNoted = true;

        if (state == 5)
        {
            if (msg.Contains("兑换") || msg.Contains("压缩") || msg.Contains("红铭") || msg.Contains("蓝铭") ||
                msg.Contains("材料") || msg.Contains("不足") || msg.Contains("获得") || msg.Contains("消耗") ||
                msg.Contains("成功") || msg.Contains("失败") || msg.Contains("背包"))
            {
                exchangeMessages.Add(msg);
                LogToConsole("MCC_ORE_CHAT " + msg);
            }
        }
    }

    public override void Update()
    {
        if (finished) return;
        DateTime now = DateTime.UtcNow;

        if (state == 1)
        {
            var loc = GetCurrentLocation();
            if (IsNearSpawn(loc) && now >= nextActionAt)
            {
                BeginWalkToNpc();
                return;
            }
            if (now > phaseDeadline)
            {
                if (IsNearSpawn(loc)) BeginWalkToNpc();
                else Finish("MCC_ORE_FAILED 回城传送超时");
            }
            return;
        }

        if (state == 2)
        {
            var loc = GetCurrentLocation();
            if (loc.Distance(NpcSpot) <= 2.6)
            {
                InteractNpc();
                return;
            }
            if (now >= nextActionAt && !ClientIsMoving())
            {
                if (loc.Distance(NpcSpot) <= 3.8)
                    InteractNpc();
                else if (now > phaseDeadline)
                    Finish("MCC_ORE_FAILED 无法走到矿物压缩NPC");
                else
                {
                    WalkToLocation(StandSpot, TimeSpan.FromMilliseconds(1500));
                    nextActionAt = now.AddSeconds(1);
                }
                return;
            }
            if (now > phaseDeadline)
            {
                if (loc.Distance(NpcSpot) <= 4.0) InteractNpc();
                else Finish("MCC_ORE_FAILED 前往NPC超时");
            }
            return;
        }

        if (state == 3)
        {
            if (dlgId >= 0 && !clickedCompMenu && guiReadyAt != default(DateTime) && now >= guiReadyAt)
            {
                clickedCompMenu = true;
                int btnSlot = FindDialogCompressSlot();
                state = 4;
                compId = -1;
                guiReadyAt = default(DateTime);
                phaseDeadline = now.AddSeconds(8);
                WindowAction(dlgId, btnSlot, WindowActionType.LeftClick);
                LogToConsole("MCC_ORE_OPEN_MENU slot=" + btnSlot);
                return;
            }
            if (dlgId < 0 && !retriedInteract && now >= nextActionAt)
            {
                retriedInteract = true;
                if (npcId >= 0)
                    InteractEntity(npcId, MinecraftClient.Mapping.InteractType.InteractAt, Hand.MainHand);
                return;
            }
            if (now > phaseDeadline)
                Finish("MCC_ORE_FAILED 打开NPC对话超时");
            return;
        }

        if (state == 4)
        {
            if (compId >= 0 && !clickedOre && guiReadyAt != default(DateTime) && now >= guiReadyAt)
            {
                clickedOre = true;
                int oreSlot = FindTargetOreSlot();
                var invs = GetInventories();
                if (invs.ContainsKey(compId) && invs[compId].Type == MinecraftClient.Inventory.ContainerType.Unknown)
                    invs[compId].Type = MinecraftClient.Inventory.ContainerType.Generic_9x5;
                state = 5;
                exchangeMessages.Clear();
                nextActionAt = now.AddMilliseconds(2200);
                bool ok = WindowAction(compId, oreSlot, WindowActionType.ShiftRightClick);
                LogToConsole("MCC_ORE_EXCHANGE_CLICKED slot=" + oreSlot + " ok=" + ok);
                return;
            }
            if (now > phaseDeadline)
                Finish("MCC_ORE_FAILED 打开矿石压缩界面超时");
            return;
        }

        if (state == 5)
        {
            if (now >= nextActionAt)
            {
                if (compId >= 0)
                {
                    try { CloseInventory(compId); } catch { }
                }
                string summary = BuildSummary();
                Finish("MCC_ORE_DONE " + summary);
            }
        }
    }

    private string BuildSummary()
    {
        string targetGain = null;
        string smartLine = null;
        foreach (string msg in exchangeMessages)
        {
            if (msg.Contains("获得了") && msg.Contains(TargetOreName))
                targetGain = msg;
            if (msg.Contains("智能兑换") || msg.Contains("兑换失败"))
                smartLine = msg;
        }
        if (targetGain != null && smartLine != null)
            return targetGain + " (" + smartLine + ")";
        if (targetGain != null) return targetGain;
        if (smartLine != null) return smartLine;
        return exchangeMessages.Count > 0 ? exchangeMessages[exchangeMessages.Count - 1] : "已执行智能兑换";
    }

    private int FindDialogCompressSlot()
    {
        var invs = GetInventories();
        if (!invs.ContainsKey(dlgId)) return DefaultCompressMenuSlot;
        foreach (var kv in invs[dlgId].Items)
        {
            if (kv.Key >= 54 || kv.Value == null) continue;
            if (StripColor(kv.Value.DisplayName ?? "").Contains("矿石压缩"))
                return kv.Key;
        }
        return DefaultCompressMenuSlot;
    }

    private int FindTargetOreSlot()
    {
        var invs = GetInventories();
        if (!invs.ContainsKey(compId)) return DefaultTargetOreSlot;
        var items = invs[compId].Items;
        if (items.ContainsKey(DefaultTargetOreSlot) && items[DefaultTargetOreSlot] != null &&
            StripColor(items[DefaultTargetOreSlot].DisplayName ?? "").Contains(TargetOreName))
            return DefaultTargetOreSlot;

        foreach (var kv in items)
        {
            if (kv.Key >= 45 || kv.Value == null) continue;
            if (StripColor(kv.Value.DisplayName ?? "").Contains(TargetOreName))
                return kv.Key;
        }
        return DefaultTargetOreSlot;
    }

    private void SendDcCustom(string name)
    {
        byte[] b = Encoding.UTF8.GetBytes(name);
        byte[] req = new byte[10 + b.Length];
        req[0] = 0x40;
        req[4] = 0x05;
        req[5] = (byte)b.Length;
        Buffer.BlockCopy(b, 0, req, 6, b.Length);
        SendPluginChannelMessage(Channel, req, true);
    }

    private static string StripColor(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return System.Text.RegularExpressions.Regex.Replace(value, @"§[0-9A-FK-ORa-fk-or]", "");
    }

    private void Finish(string result)
    {
        if (finished) return;
        finished = true;
        CancelMovementPath();
        LogToConsole(result);
        UnloadBot();
    }
}

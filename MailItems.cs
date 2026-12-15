//MCCScript 1.0
MCC.LoadBot(new MailItems());
//MCCScript Extensions

class MailItems : ChatBot
{
    private const string Channel = "dragoncore:main";
    private const string RequestFile = "mail-request.txt";
    private const int MaxAttachmentsPerMail = 6;
    private const int MaxMailBatches = 15;
    private const int MaxStoragePasses = 5;
    private const int MaxWithdrawClicksPerPass = 18;
    private const int MaxStoragePages = 20;
    private static readonly int[] AttachmentSlots = new[] { 10, 11, 12, 13, 14, 15 };

    private string recipient = "";
    private string[] keywords = new string[0];

    // States:
    // 10 = opening 储物空间 (仓库)
    // 11 = scanning / withdrawing from 储物空间
    // 12 = brief delay after closing 储物空间 before opening 发件草稿
    // 1  = waiting for 发件草稿 to open & load
    // 2  = waiting for recipient chat input
    // 3  = Shift-clicking items from backpack (54..89) into 发件草稿 attachments
    // 35 = verifying server-confirmed attachments in 发件草稿 before clicking send
    // 4  = waiting for send confirmation
    // 5  = brief delay before next mail batch
    private int state;
    private int storageId = -1;
    private int storageOpenAttempts;
    private int storagePage = 1;
    private int storagePasses;
    private int withdrawClicksThisPass;
    private int withdrawnTotalClicks;
    private bool storageMayHaveMore;
    private bool storageBusyRetry;

    private int draftId = -1;
    private int mailBatchCount;
    private int totalMails;
    private int totalItems;
    private int currentBatchItems;
    private int currentBatchStacks;
    private bool moreBatchesInBackpack;

    private readonly Queue<int> pendingPlayerSlots = new Queue<int>();
    private int currentAttachIndex;
    private int movingPhase; // 0=pick from player slot, 1=place into attach slot
    private int activePlayerSlot = -1;
    private int activeAttachSlot = -1;

    private DateTime nextActionAt;
    private DateTime phaseDeadline;
    private DateTime guiReadyAt;
    private bool finished;
    private bool draftClosedAfterSend;
    private bool sendConfirmedByChat;
    private bool draftUpdatedAfterAttach;

    public override void Initialize()
    {
        if (!GetInventoryEnabled())
        {
            Finish("MCC_MAIL_FAILED InventoryHandling未启用");
            return;
        }

        if (!System.IO.File.Exists(RequestFile))
        {
            Finish("MCC_MAIL_FAILED 缺少邮寄参数文件");
            return;
        }

        string[] lines = System.IO.File.ReadAllLines(RequestFile, Encoding.UTF8);
        recipient = lines.Length > 0 ? lines[0].Trim() : "";
        string rawKeywords = lines.Length > 1 ? lines[1].Trim() : "红铭碎末";
        if (string.IsNullOrEmpty(recipient))
        {
            Finish("MCC_MAIL_FAILED 未填写收件人ID");
            return;
        }

        if (string.Equals(recipient, GetUsername(), StringComparison.OrdinalIgnoreCase))
        {
            Finish("MCC_MAIL_SKIP_SELF");
            return;
        }

        var kwList = new List<string>();
        foreach (string part in rawKeywords.Split(new[] { ',', '，', ';', '；', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0) kwList.Add(trimmed);
        }
        if (kwList.Count == 0) kwList.Add("红铭碎末");
        keywords = kwList.ToArray();

        RegisterPluginChannel(Channel);
        LogToConsole("MCC_MAIL_STARTED target=" + recipient + " items=" + string.Join(",", keywords));
        BeginStoragePass();
    }

    private void BeginStoragePass()
    {
        storagePasses++;
        storageId = -1;
        storageOpenAttempts = 0;
        storagePage = 1;
        withdrawClicksThisPass = 0;
        storageMayHaveMore = false;
        storageBusyRetry = false;
        guiReadyAt = default(DateTime);
        state = 10;
        LogToConsole("MCC_MAIL_WITHDRAWING pass=" + storagePasses);
        TryOpenStorage();
    }

    private void TryOpenStorage()
    {
        storageOpenAttempts++;
        SendDcCustom("仓库");
        nextActionAt = DateTime.UtcNow.AddMilliseconds(2400);
        phaseDeadline = DateTime.UtcNow.AddSeconds(12);
    }

    private void TransitionToMailDraft()
    {
        if (storageId >= 0)
        {
            try { CloseInventory(storageId); } catch { }
            storageId = -1;
        }
        state = 12;
        nextActionAt = DateTime.UtcNow.AddMilliseconds(500);
    }

    private void OpenDraft()
    {
        draftId = -1;
        guiReadyAt = default(DateTime);
        draftClosedAfterSend = false;
        sendConfirmedByChat = false;
        draftUpdatedAfterAttach = false;
        pendingPlayerSlots.Clear();
        currentAttachIndex = 0;
        currentBatchItems = 0;
        currentBatchStacks = 0;
        moreBatchesInBackpack = false;
        movingPhase = 0;

        state = 1;
        phaseDeadline = DateTime.UtcNow.AddSeconds(10);
        SendText("/yeemail send " + recipient);
    }

    public override void OnInventoryOpen(int id)
    {
        if (finished) return;
        var invs = GetInventories();
        if (!invs.ContainsKey(id)) return;
        string title = StripColor(invs[id].Title ?? "");

        if ((state == 10 || state == 11) && title.Contains("储物空间"))
        {
            storageId = id;
            state = 11;
            if (invs[id].Type == MinecraftClient.Inventory.ContainerType.Unknown)
                invs[id].Type = MinecraftClient.Inventory.ContainerType.Generic_9x6;
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(600);
            phaseDeadline = DateTime.UtcNow.AddSeconds(20);
            var m = System.Text.RegularExpressions.Regex.Match(title, @"\((\d+)/(\d+)\)");
            if (m.Success)
            {
                int p;
                if (int.TryParse(m.Groups[1].Value, out p)) storagePage = p;
            }
            return;
        }

        if ((state == 1 || state == 2) && title.Contains("发件草稿"))
        {
            draftId = id;
            if (invs[id].Type == MinecraftClient.Inventory.ContainerType.Unknown)
                invs[id].Type = MinecraftClient.Inventory.ContainerType.Generic_9x6;
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(500);
            phaseDeadline = DateTime.UtcNow.AddSeconds(12);
            if (state == 2) state = 1;
        }
    }

    public override void OnInventoryUpdate(int id)
    {
        if (finished) return;
        if (id == draftId)
        {
            if (state == 1)
            {
                var invs = GetInventories();
                if (invs.ContainsKey(id) && invs[id].Items.ContainsKey(52))
                    guiReadyAt = DateTime.UtcNow.AddMilliseconds(350);
            }
            else if (state == 3 || state == 35)
            {
                draftUpdatedAfterAttach = true;
            }
        }
    }

    public override void OnInventoryClose(int id)
    {
        if (finished) return;
        if (id == storageId)
            storageId = -1;
        if (id == draftId)
        {
            if (state == 4) draftClosedAfterSend = true;
            draftId = -1;
        }
    }

    public override void GetText(string text)
    {
        if (finished) return;
        string msg = StripColor(GetVerbatim(text)).Trim();
        if (string.IsNullOrEmpty(msg)) return;

        if (state == 10 && (msg.Contains("正在加载数据") || msg.Contains("太快了") || msg.Contains("请稍等")))
        {
            storageBusyRetry = true;
            return;
        }

        if (state == 4 && (msg.Contains("发送成功") || msg.Contains("邮件已发送") || msg.Contains("邮寄成功") || msg.Contains("已发送给")))
        {
            sendConfirmedByChat = true;
            return;
        }

        if (state >= 1 && state <= 5)
        {
            if (msg.Contains("未知的指令") || msg.Contains("没有权限") || msg.Contains("do not have permission"))
            {
                CancelAndFinish("MCC_MAIL_FAILED 无法执行邮寄指令");
                return;
            }
            if (msg.Contains("玩家不存在") || msg.Contains("未找到玩家") || msg.Contains("不能给自己") ||
                msg.Contains("余额不足") || msg.Contains("金币不足") || msg.Contains("无法发送") ||
                msg.Contains("今日寄件已达上限") || msg.Contains("收件箱已满"))
            {
                CancelAndFinish("MCC_MAIL_FAILED " + msg);
            }
        }
    }

    public override void Update()
    {
        if (finished) return;
        DateTime now = DateTime.UtcNow;

        if (state == 10)
        {
            if (now >= nextActionAt)
            {
                if (storageOpenAttempts < 4)
                {
                    TryOpenStorage();
                }
                else
                {
                    // Could not open 储物空间; still attempt mailing any items already in backpack.
                    LogToConsole("MCC_MAIL_STORAGE_SKIP");
                    TransitionToMailDraft();
                }
            }
            return;
        }

        if (state == 11)
        {
            if (now > phaseDeadline)
            {
                TransitionToMailDraft();
                return;
            }
            if (storageId < 0)
            {
                TransitionToMailDraft();
                return;
            }
            if (guiReadyAt != default(DateTime) && now >= guiReadyAt)
            {
                StepStorageWithdraw();
            }
            return;
        }

        if (state == 12)
        {
            if (now >= nextActionAt)
                OpenDraft();
            return;
        }

        if (state == 1)
        {
            if (now > phaseDeadline)
            {
                CancelAndFinish("MCC_MAIL_FAILED 打开发件草稿超时");
                return;
            }
            if (draftId >= 0 && guiReadyAt != default(DateTime) && now >= guiReadyAt)
            {
                InspectDraftAndStartBatch();
            }
            return;
        }

        if (state == 2)
        {
            if (now > phaseDeadline)
            {
                CancelAndFinish("MCC_MAIL_FAILED 设置收件人超时");
                return;
            }
            if (nextActionAt != default(DateTime) && now >= nextActionAt)
            {
                nextActionAt = default(DateTime);
                SendText(recipient);
            }
            return;
        }

        if (state == 3)
        {
            if (now > phaseDeadline)
            {
                CancelAndFinish("MCC_MAIL_FAILED 放入附件超时");
                return;
            }
            if (now < nextActionAt) return;

            if (draftId < 0)
            {
                Finish("MCC_MAIL_FAILED 发件草稿意外关闭");
                return;
            }

            if (pendingPlayerSlots.Count == 0)
            {
                // Wait briefly for server SetSlot/WindowItems confirmation, then verify real attachments!
                state = 35;
                nextActionAt = now.AddMilliseconds(800);
                phaseDeadline = now.AddSeconds(6);
                return;
            }

            var invs = GetInventories();
            if (invs.ContainsKey(draftId) && invs[draftId].Type == MinecraftClient.Inventory.ContainerType.Unknown)
                invs[draftId].Type = MinecraftClient.Inventory.ContainerType.Generic_9x6;

            activePlayerSlot = pendingPlayerSlots.Dequeue();
            draftUpdatedAfterAttach = false;
            bool ok = WindowAction(draftId, activePlayerSlot, WindowActionType.ShiftClick);
            LogToConsole("MCC_MAIL_ATTACH_SHIFT slot=" + activePlayerSlot + " ok=" + ok);
            nextActionAt = now.AddMilliseconds(400);
            return;
        }

        if (state == 35)
        {
            if (now < nextActionAt) return;
            if (draftId < 0)
            {
                Finish("MCC_MAIL_FAILED 发件草稿意外关闭");
                return;
            }

            int verifiedStacks;
            int verifiedItems = CountAttachedItemsInDraft(out verifiedStacks);
            LogToConsole("MCC_MAIL_ATTACH_VERIFIED stacks=" + verifiedStacks + " items=" + verifiedItems + " serverSynced=" + draftUpdatedAfterAttach);
            if (verifiedItems <= 0)
            {
                CancelAndFinish("MCC_MAIL_FAILED 附件未能放入草稿(已取消避免发空邮件)");
                return;
            }

            currentBatchStacks = verifiedStacks;
            currentBatchItems = verifiedItems;
            state = 4;
            phaseDeadline = now.AddSeconds(6);
            nextActionAt = now.AddMilliseconds(1500);
            WindowAction(draftId, 52, WindowActionType.LeftClick);
            LogToConsole("MCC_MAIL_CLICKED_SEND batch=" + (mailBatchCount + 1) + " stacks=" + currentBatchStacks + " items=" + currentBatchItems);
            return;
        }

        if (state == 4)
        {
            if (draftClosedAfterSend || sendConfirmedByChat || now >= nextActionAt)
            {
                mailBatchCount++;
                totalMails++;
                totalItems += currentBatchItems;
                LogToConsole("MCC_MAIL_BATCH_SENT mails=" + totalMails + " items=" + totalItems);

                if (moreBatchesInBackpack && mailBatchCount < MaxMailBatches)
                {
                    state = 5;
                    nextActionAt = now.AddMilliseconds(900);
                }
                else if (storageMayHaveMore && storagePasses < MaxStoragePasses && mailBatchCount < MaxMailBatches)
                {
                    state = 5;
                    nextActionAt = now.AddMilliseconds(1100);
                }
                else
                {
                    Finish("MCC_MAIL_DONE mails=" + totalMails + " items=" + totalItems);
                }
                return;
            }
            if (now > phaseDeadline)
            {
                CancelAndFinish("MCC_MAIL_FAILED 发送确认超时");
            }
            return;
        }

        if (state == 5)
        {
            if (now >= nextActionAt)
            {
                if (moreBatchesInBackpack) OpenDraft();
                else BeginStoragePass();
            }
        }
    }

    private void StepStorageWithdraw()
    {
        var invs = GetInventories();
        if (!invs.ContainsKey(storageId))
        {
            TransitionToMailDraft();
            return;
        }

        var c = invs[storageId];
        if (c.Type == MinecraftClient.Inventory.ContainerType.Unknown)
            c.Type = MinecraftClient.Inventory.ContainerType.Generic_9x6;

        int matchSlot = -1;
        int occupiedOnPage = 0;
        for (int s = 0; s < 45; s++)
        {
            if (!c.Items.ContainsKey(s)) continue;
            var it = c.Items[s];
            if (it == null || it.Count <= 0) continue;
            occupiedOnPage++;
            if (matchSlot < 0 && MatchesKeywords(it))
                matchSlot = s;
        }

        if (matchSlot >= 0)
        {
            int emptyBackpackSlots = CountEmptyBackpackSlots(c);
            bool hasPartialStack = HasPartialMatchingStackInBackpack(c, c.Items[matchSlot]);
            if (withdrawClicksThisPass >= MaxWithdrawClicksPerPass || (emptyBackpackSlots == 0 && !hasPartialStack))
            {
                storageMayHaveMore = true;
                LogToConsole("MCC_MAIL_STORAGE_PAUSED clicks=" + withdrawClicksThisPass + " emptySlots=" + emptyBackpackSlots);
                TransitionToMailDraft();
                return;
            }

            withdrawClicksThisPass++;
            withdrawnTotalClicks++;
            WindowAction(storageId, matchSlot, WindowActionType.ShiftClick);
            LogToConsole("MCC_MAIL_WITHDRAW_CLICK page=" + storagePage + " slot=" + matchSlot + " totalClicks=" + withdrawnTotalClicks);
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(480);
            phaseDeadline = DateTime.UtcNow.AddSeconds(15);
            return;
        }

        // No match on current page; turn to next page only if this page is full and next-page arrow exists.
        if (occupiedOnPage >= 45 && storagePage < MaxStoragePages &&
            c.Items.ContainsKey(53) && c.Items[53] != null &&
            StripColor(c.Items[53].DisplayName ?? "").Contains("下一页"))
        {
            storagePage++;
            WindowAction(storageId, 53, WindowActionType.LeftClick);
            guiReadyAt = DateTime.UtcNow.AddMilliseconds(650);
            phaseDeadline = DateTime.UtcNow.AddSeconds(15);
            return;
        }

        TransitionToMailDraft();
    }

    private static int CountEmptyBackpackSlots(MinecraftClient.Inventory.Container c)
    {
        int empty = 0;
        for (int s = 54; s <= 89; s++)
        {
            if (!c.Items.ContainsKey(s) || c.Items[s] == null || c.Items[s].Count <= 0)
                empty++;
        }
        return empty;
    }

    private static bool HasPartialMatchingStackInBackpack(MinecraftClient.Inventory.Container c, MinecraftClient.Inventory.Item target)
    {
        string targetName = StripColor(target.DisplayName ?? "");
        for (int s = 54; s <= 89; s++)
        {
            if (!c.Items.ContainsKey(s)) continue;
            var it = c.Items[s];
            if (it == null || it.Count <= 0 || it.Count >= 64) continue;
            if (it.Type == target.Type && string.Equals(StripColor(it.DisplayName ?? ""), targetName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void InspectDraftAndStartBatch()
    {
        var invs = GetInventories();
        if (!invs.ContainsKey(draftId))
        {
            Finish("MCC_MAIL_FAILED 找不到发件草稿容器");
            return;
        }

        var c = invs[draftId];
        if (c.Items.ContainsKey(45) && c.Items[45] != null)
        {
            string s45 = StripColor(c.Items[45].DisplayName ?? "");
            if (s45.Contains("未设置"))
            {
                state = 2;
                WindowAction(draftId, 45, WindowActionType.LeftClick);
                nextActionAt = DateTime.UtcNow.AddMilliseconds(600);
                phaseDeadline = DateTime.UtcNow.AddSeconds(10);
                return;
            }
        }

        var matchedSlots = new List<int>();
        var slotCounts = new Dictionary<int, int>();
        for (int slot = 54; slot <= 89; slot++)
        {
            if (!c.Items.ContainsKey(slot)) continue;
            var item = c.Items[slot];
            if (item == null || item.Count <= 0) continue;
            if (MatchesKeywords(item))
            {
                matchedSlots.Add(slot);
                slotCounts[slot] = item.Count;
            }
        }

        if (matchedSlots.Count == 0)
        {
            if (draftId >= 0) WindowAction(draftId, 53, WindowActionType.LeftClick);
            if (totalMails > 0)
                Finish("MCC_MAIL_DONE mails=" + totalMails + " items=" + totalItems);
            else
                Finish("MCC_MAIL_NO_ITEMS");
            return;
        }

        int emptyAttach = CountEmptyAttachSlots(c);
        int take = Math.Min(Math.Min(MaxAttachmentsPerMail, emptyAttach), matchedSlots.Count);
        if (take <= 0)
        {
            CancelAndFinish("MCC_MAIL_FAILED 附件格已满");
            return;
        }

        moreBatchesInBackpack = matchedSlots.Count > take;
        currentBatchStacks = take;
        currentBatchItems = 0;
        pendingPlayerSlots.Clear();
        for (int i = 0; i < take; i++)
        {
            int slot = matchedSlots[i];
            pendingPlayerSlots.Enqueue(slot);
            currentBatchItems += slotCounts[slot];
        }

        state = 3;
        movingPhase = 0;
        currentAttachIndex = 0;
        nextActionAt = DateTime.UtcNow.AddMilliseconds(250);
        phaseDeadline = DateTime.UtcNow.AddSeconds(15);
    }

    private int CountAttachedItemsInDraft(out int stacks)
    {
        stacks = 0;
        int items = 0;
        var invs = GetInventories();
        if (!invs.ContainsKey(draftId)) return 0;
        var c = invs[draftId];
        for (int s = 0; s <= 44; s++)
        {
            if (!c.Items.ContainsKey(s)) continue;
            var it = c.Items[s];
            if (it == null || it.Count <= 0) continue;
            if (!MatchesKeywords(it)) continue;
            stacks++;
            items += it.Count;
        }
        return items;
    }

    private int CountEmptyAttachSlots(MinecraftClient.Inventory.Container c)
    {
        int count = 0;
        foreach (int slot in AttachmentSlots)
            if (!c.Items.ContainsKey(slot) || c.Items[slot] == null || c.Items[slot].Count <= 0)
                count++;
        return count;
    }

    private int FindNextEmptyAttachSlot()
    {
        var invs = GetInventories();
        if (!invs.ContainsKey(draftId)) return -1;
        var c = invs[draftId];
        for (int i = currentAttachIndex; i < AttachmentSlots.Length; i++)
        {
            int slot = AttachmentSlots[i];
            if (!c.Items.ContainsKey(slot) || c.Items[slot] == null || c.Items[slot].Count <= 0)
            {
                currentAttachIndex = i;
                return slot;
            }
        }
        return -1;
    }

    private bool MatchesKeywords(MinecraftClient.Inventory.Item item)
    {
        string display = StripColor(item.DisplayName ?? "");
        foreach (string kw in keywords)
        {
            if (display.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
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

    private void CancelAndFinish(string result)
    {
        if (storageId >= 0)
        {
            try { CloseInventory(storageId); } catch { }
        }
        if (draftId >= 0)
        {
            try { WindowAction(draftId, 53, WindowActionType.LeftClick); }
            catch { }
        }
        Finish(result);
    }

    private void Finish(string result)
    {
        if (finished) return;
        finished = true;
        LogToConsole(result);
        UnloadBot();
    }
}

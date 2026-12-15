//MCCScript 1.0
MCC.LoadBot(new MailItems());
//MCCScript Extensions

class MailItems : ChatBot
{
    private const string RequestFile = "mail-request.txt";
    private const int MaxAttachmentsPerMail = 6;
    private const int MaxBatches = 10;
    private static readonly int[] AttachmentSlots = new[] { 10, 11, 12, 13, 14, 15 };

    private string recipient = "";
    private string[] keywords = new string[0];

    private int state; // 0=open draft, 1=wait draft ready, 2=wait recipient chat, 3=moving items, 4=wait send finish, 5=next batch delay
    private int draftId = -1;
    private int batchCount;
    private int totalMails;
    private int totalItems;
    private int currentBatchItems;
    private int currentBatchStacks;
    private bool moreBatchesNeeded;

    private readonly Queue<int> pendingPlayerSlots = new Queue<int>();
    private int currentAttachIndex;
    private int movingPhase; // 0=pick from player slot, 1=place into attach slot
    private int activePlayerSlot = -1;
    private int activeAttachSlot = -1;

    private DateTime nextActionAt;
    private DateTime phaseDeadline;
    private DateTime draftReadyAt;
    private bool finished;
    private bool draftClosedAfterSend;
    private bool sendConfirmedByChat;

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

        LogToConsole("MCC_MAIL_STARTED target=" + recipient + " items=" + string.Join(",", keywords));
        OpenDraft();
    }

    private void OpenDraft()
    {
        draftId = -1;
        draftReadyAt = default(DateTime);
        draftClosedAfterSend = false;
        sendConfirmedByChat = false;
        pendingPlayerSlots.Clear();
        currentAttachIndex = 0;
        currentBatchItems = 0;
        currentBatchStacks = 0;
        moreBatchesNeeded = false;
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
        var c = invs[id];
        string title = StripColor(c.Title ?? "");
        if (title.Contains("发件草稿"))
        {
            draftId = id;
            draftReadyAt = DateTime.UtcNow.AddMilliseconds(500);
            phaseDeadline = DateTime.UtcNow.AddSeconds(12);
            if (state == 2) state = 1;
        }
    }

    public override void OnInventoryUpdate(int id)
    {
        if (finished || id != draftId) return;
        if (state == 1)
        {
            var invs = GetInventories();
            if (invs.ContainsKey(id) && invs[id].Items.ContainsKey(52))
                draftReadyAt = DateTime.UtcNow.AddMilliseconds(350);
        }
    }

    public override void OnInventoryClose(int id)
    {
        if (finished) return;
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

        if (state == 4 && (msg.Contains("发送成功") || msg.Contains("邮件已发送") || msg.Contains("邮寄成功") || msg.Contains("已发送给")))
        {
            sendConfirmedByChat = true;
            return;
        }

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

    public override void Update()
    {
        if (finished) return;
        DateTime now = DateTime.UtcNow;

        if (state == 1)
        {
            if (now > phaseDeadline)
            {
                CancelAndFinish("MCC_MAIL_FAILED 打开发件草稿超时");
                return;
            }
            if (draftId >= 0 && draftReadyAt != default(DateTime) && now >= draftReadyAt)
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

            if (movingPhase == 0)
            {
                if (pendingPlayerSlots.Count == 0 || currentAttachIndex >= AttachmentSlots.Length)
                {
                    // All attachments for this batch placed; click slot 52 to send!
                    state = 4;
                    phaseDeadline = now.AddSeconds(6);
                    nextActionAt = now.AddMilliseconds(1500);
                    WindowAction(draftId, 52, WindowActionType.LeftClick);
                    LogToConsole("MCC_MAIL_CLICKED_SEND batch=" + (batchCount + 1) + " stacks=" + currentBatchStacks + " items=" + currentBatchItems);
                    return;
                }

                activePlayerSlot = pendingPlayerSlots.Dequeue();
                activeAttachSlot = FindNextEmptyAttachSlot();
                if (activeAttachSlot < 0)
                {
                    state = 4;
                    phaseDeadline = now.AddSeconds(6);
                    nextActionAt = now.AddMilliseconds(1500);
                    WindowAction(draftId, 52, WindowActionType.LeftClick);
                    return;
                }

                WindowAction(draftId, activePlayerSlot, WindowActionType.LeftClick);
                movingPhase = 1;
                nextActionAt = now.AddMilliseconds(220);
            }
            else
            {
                WindowAction(draftId, activeAttachSlot, WindowActionType.LeftClick);
                currentAttachIndex++;
                movingPhase = 0;
                nextActionAt = now.AddMilliseconds(260);
            }
            return;
        }

        if (state == 4)
        {
            if (draftClosedAfterSend || sendConfirmedByChat || now >= nextActionAt)
            {
                batchCount++;
                totalMails++;
                totalItems += currentBatchItems;
                LogToConsole("MCC_MAIL_BATCH_SENT mails=" + totalMails + " items=" + totalItems);

                if (moreBatchesNeeded && batchCount < MaxBatches)
                {
                    state = 5;
                    nextActionAt = now.AddMilliseconds(900);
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
                OpenDraft();
        }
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
        // Verify recipient is set on slot 45; if not, click slot 45 and enter via chat.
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

        moreBatchesNeeded = matchedSlots.Count > take;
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

    private static string StripColor(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return System.Text.RegularExpressions.Regex.Replace(value, @"§[0-9A-FK-ORa-fk-or]", "");
    }

    private void CancelAndFinish(string result)
    {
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

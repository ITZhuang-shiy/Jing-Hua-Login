//MCCScript 1.0
MCC.LoadBot(new ArchaeologyWalk());
//MCCScript Extensions

class ArchaeologyWalk : ChatBot
{
    private const string Channel = "dragoncore:main";
    private const string ZoneFile = "target-zone.txt";
    private const string PauseFlagFile = "walk-pause.flag";
    private const int MaxWalkRetries = 6;
    private static readonly TimeSpan VerifyDwellDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GuardCheckInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxPauseAge = TimeSpan.FromMinutes(5);
    private static readonly MinecraftClient.Mapping.Location Target = new(48.5, 70, 102.5);
    private static readonly string[] TargetZones = new[]
    {
        "镜花水月考古二区",
        "镜花水月考古三区",
        "镜花水月考古四区"
    };

    // States:
    // 0 = WaitingTerrain (wait for chunks & distance check before starting walk)
    // 1 = Walking (actively following A* or spectator path to Target)
    // 2 = Verifying (strictly inside Target; dwelling 5s to confirm no server rubberband)
    // 3 = Guarding (confirmed at Target; persistent overnight watchdog)
    // 4 = Rejoining (detected lobby/off-zone; sending DragonCore transfer back into 考古 2/3/4 区)
    // 5 = Cooldown (all retries failed; wait 60s then retry recovery automatically)
    private int state;
    private DateTime waitUntil;
    private DateTime farCheckAt;
    private DateTime startDeadline;
    private DateTime lastProgressAt;
    private DateTime verifyStartAt;
    private DateTime nextGuardCheckAt;
    private DateTime cooldownUntil;
    private double closestDistance;
    private MinecraftClient.Mapping.Location lastPosition;
    private bool spectatorTravelAnnounced;
    private bool returnedSpawnOnce;
    private bool verifyAnnounced;
    private bool pausedByExternal;
    private bool lobbySignalDetected;
    private int retryCount;
    private int driftMissCount;

    private string[] rejoinTargets;
    private int rejoinIndex;
    private bool rejoinSent;
    private bool rejoinTransferring;
    private DateTime rejoinNextAt;
    private DateTime rejoinDeadline;
    private DateTime rejoinConfirmAt;

    public override void Initialize()
    {
        RegisterPluginChannel(Channel);
        rejoinTargets = BuildZoneOrder();
        EnterWaitingTerrain(DateTime.UtcNow, 1200, 4, 45);
        LogToConsole("MCC_AUTO_WALK_LOADED");
    }

    private static string[] BuildZoneOrder()
    {
        var list = new List<string>(TargetZones);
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

    private static bool IsPausedByFlag()
    {
        try
        {
            if (!System.IO.File.Exists(PauseFlagFile)) return false;
            var age = DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(PauseFlagFile);
            if (age > MaxPauseAge)
            {
                try { System.IO.File.Delete(PauseFlagFile); } catch { }
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public override void OnDeath()
    {
        if (IsPausedByFlag()) return;
        CancelActiveWalk();
        LogToConsole("MCC_AUTO_WALK_DEATH");
        returnedSpawnOnce = false;
        retryCount = 0;
        driftMissCount = 0;
        EnterWaitingTerrain(DateTime.UtcNow, 3000, 6, 45);
    }

    public override void OnRespawn()
    {
        DateTime now = DateTime.UtcNow;
        if (state == 4 && rejoinSent)
        {
            rejoinTransferring = true;
            rejoinConfirmAt = now.AddMilliseconds(900);
            return;
        }

        if (IsPausedByFlag()) return;

        bool wasGuarding = (state == 3 || state == 2);
        CancelActiveWalk();
        if (wasGuarding)
        {
            var loc = GetCurrentLocation();
            LogToConsole(string.Format("MCC_AUTO_WALK_DRIFTED respawn x={0:F2} y={1:F2} z={2:F2}", loc.X, loc.Y, loc.Z));
        }

        returnedSpawnOnce = false;
        retryCount = 0;
        driftMissCount = 0;
        EnterWaitingTerrain(now, 2500, 6, 45);
    }

    public override void GetText(string text)
    {
        string msg = StripColor(GetVerbatim(text)).Trim();
        if (string.IsNullOrEmpty(msg)) return;

        if (state == 4 && rejoinSent)
        {
            string zone = rejoinTargets[rejoinIndex];
            if (msg.Contains("正在传送至服务器") && msg.Contains(zone))
            {
                rejoinTransferring = true;
                rejoinDeadline = DateTime.UtcNow.AddSeconds(6);
                return;
            }
            if (msg.Contains("同步已完成"))
            {
                rejoinTransferring = true;
                rejoinConfirmAt = DateTime.UtcNow.AddMilliseconds(600);
                return;
            }
            if (!rejoinTransferring &&
                (msg.Contains("人数已满") || msg.Contains("服务器已满") || msg.Contains("未开放") || msg.Contains("维护中")))
            {
                AdvanceRejoinTarget(DateTime.UtcNow);
                return;
            }
            return;
        }

        if (IsPausedByFlag()) return;

        // Detect BungeeCord fallback to lobby / subserver restart / kick-to-lobby messages.
        if (msg.Contains("欢迎你,") || msg.Contains("已将您传送回大厅") || msg.Contains("传送回大厅") ||
            msg.Contains("服务器正在重启") || msg.Contains("服务器已关闭") ||
            msg.IndexOf("kicked whilst connecting", StringComparison.OrdinalIgnoreCase) >= 0 ||
            msg.IndexOf("server closed", StringComparison.OrdinalIgnoreCase) >= 0 ||
            msg.IndexOf("fallback", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            lobbySignalDetected = true;
            if (state == 3 || state == 2 || state == 1)
            {
                CancelActiveWalk();
                LogToConsole("MCC_AUTO_WALK_DRIFTED lobby_detected");
                EnterRejoining(DateTime.UtcNow, 3000);
            }
        }
    }

    public override void Update()
    {
        DateTime now = DateTime.UtcNow;

        // Pause cleanly whenever CompressOre / MailItems holds walk-pause.flag.
        if (IsPausedByFlag())
        {
            if (!pausedByExternal)
            {
                pausedByExternal = true;
                CancelActiveWalk();
            }
            return;
        }
        else if (pausedByExternal)
        {
            pausedByExternal = false;
            returnedSpawnOnce = false;
            retryCount = 0;
            driftMissCount = 0;
            lobbySignalDetected = false;
            EnterWaitingTerrain(now, 1000, 4, 45);
            return;
        }

        if (state == 4)
        {
            StepRejoining(now);
            return;
        }

        if (state == 5)
        {
            if (now >= cooldownUntil)
            {
                returnedSpawnOnce = false;
                retryCount = 0;
                driftMissCount = 0;
                lobbySignalDetected = false;
                LogToConsole("MCC_AUTO_WALK_RETRY cooldown_resume");
                EnterWaitingTerrain(now, 1000, 4, 45);
            }
            return;
        }

        bool spectator = GetGamemode() == 3;
        var current = GetCurrentLocation();
        double dx = current.X - Target.X;
        double dz = current.Z - Target.Z;
        double horizSq = dx * dx + dz * dz;
        double dy = Math.Abs(current.Y - Target.Y);
        double distance = current.Distance(Target);

        // Strict arrival check: guaranteed inside block (48, 70, 102) at Y=70!
        bool strictArrived = spectator ? distance <= 0.10 : (horizSq <= 0.36 && dy <= 0.55);
        // Slightly looser guard check to avoid false alarms from tiny sub-pixel jitter while standing still.
        bool withinGuard = spectator ? distance <= 0.25 : (horizSq <= 0.64 && dy <= 0.80);

        if (state == 3) // Guarding
        {
            if (now < nextGuardCheckAt) return;
            nextGuardCheckAt = now + GuardCheckInterval;

            bool hasLoc = current != MinecraftClient.Mapping.Location.Zero;
            if (!hasLoc || !withinGuard)
            {
                driftMissCount++;
                if (driftMissCount >= 2)
                {
                    driftMissCount = 0;
                    LogToConsole(string.Format("MCC_AUTO_WALK_DRIFTED x={0:F2} y={1:F2} z={2:F2}", current.X, current.Y, current.Z));
                    returnedSpawnOnce = false;
                    retryCount = 0;
                    EnterWaitingTerrain(now, 1000, 4, 45);
                }
            }
            else
            {
                driftMissCount = 0;
            }
            return;
        }

        if (state == 2) // Verifying (5s server-confirmed dwell)
        {
            if (!strictArrived)
            {
                // Server rubberbanded or moved us during dwell verification!
                LogToConsole(string.Format("MCC_AUTO_WALK_RETRY rubberband x={0:F2} y={1:F2} z={2:F2}", current.X, current.Y, current.Z));
                HandleWalkInterrupted(now, "MCC_AUTO_WALK_STOPPED");
                return;
            }

            if (now - verifyStartAt >= VerifyDwellDuration)
            {
                state = 3;
                driftMissCount = 0;
                retryCount = 0;
                returnedSpawnOnce = false;
                lobbySignalDetected = false;
                nextGuardCheckAt = now + GuardCheckInterval;
                LogToConsole(string.Format("MCC_AUTO_WALK_ARRIVED x={0:F2} y={1:F2} z={2:F2}", current.X, current.Y, current.Z));
            }
            return;
        }

        if (state == 1) // Walking
        {
            if (spectator && !spectatorTravelAnnounced)
            {
                spectatorTravelAnnounced = true;
                closestDistance = distance;
                lastProgressAt = now;
                LogToConsole("MCC_AUTO_WALK_SPECTATOR_CONTINUING");
            }

            if (strictArrived)
            {
                EnterVerifying(now);
                return;
            }

            bool moving = ClientIsMoving();
            if (spectator ? distance < closestDistance - 0.08 : current.DistanceSquared(lastPosition) > 0.04)
            {
                closestDistance = distance;
                lastPosition = current;
                lastProgressAt = now;
            }

            if (!moving || now - lastProgressAt > TimeSpan.FromSeconds(3.5))
            {
                HandleWalkInterrupted(now, "MCC_AUTO_WALK_STOPPED");
            }
            return;
        }

        // state == 0 (WaitingTerrain)
        if (now < waitUntil)
            return;

        if (lobbySignalDetected)
        {
            EnterRejoining(now, 1500);
            return;
        }

        if (now > startDeadline)
        {
            if (!returnedSpawnOnce)
            {
                TriggerReturnSpawn(now);
                return;
            }
            LogToConsole("MCC_AUTO_WALK_NO_TERRAIN");
            EnterCooldown(now);
            return;
        }

        bool hasLocation = current != MinecraftClient.Mapping.Location.Zero;
        bool currentChunkReady = hasLocation && GetWorld().GetChunkColumn(current)?.FullyLoaded == true;
        bool targetChunkReady = GetWorld().GetChunkColumn(Target)?.FullyLoaded == true;

        if (!currentChunkReady)
            return;

        if (strictArrived)
        {
            EnterVerifying(now);
            return;
        }

        // If player is far from Target (>32 blocks horiz or >16 blocks vert):
        // First try DragonCore "回城" once. If STILL far after "回城", we were dropped back to Lobby -> rejoin 考古区!
        if (horizSq > 32 * 32 || dy > 16)
        {
            if (now >= farCheckAt)
            {
                if (!returnedSpawnOnce)
                {
                    TriggerReturnSpawn(now);
                }
                else
                {
                    LogToConsole(string.Format("MCC_AUTO_WALK_DRIFTED off_zone x={0:F2} y={1:F2} z={2:F2}", current.X, current.Y, current.Z));
                    EnterRejoining(now, 1500);
                }
            }
            return;
        }

        if (!targetChunkReady)
            return;

        if (!WalkToLocation(Target, TimeSpan.FromMilliseconds(1200)))
        {
            HandleWalkInterrupted(now, "MCC_AUTO_WALK_NO_PATH");
            return;
        }

        state = 1;
        spectatorTravelAnnounced = false;
        closestDistance = distance;
        lastPosition = current;
        lastProgressAt = now;
        LogToConsole("MCC_AUTO_WALK_STARTED");
    }

    private void EnterWaitingTerrain(DateTime now, int waitMs, int farSec, int deadlineSec)
    {
        state = 0;
        waitUntil = now.AddMilliseconds(waitMs);
        farCheckAt = now.AddSeconds(farSec);
        startDeadline = now.AddSeconds(deadlineSec);
        verifyAnnounced = false;
    }

    private void EnterVerifying(DateTime now)
    {
        CancelActiveWalk();
        state = 2;
        verifyStartAt = now;
        if (!verifyAnnounced)
        {
            verifyAnnounced = true;
            LogToConsole("MCC_AUTO_WALK_VERIFYING");
        }
    }

    private void EnterCooldown(DateTime now)
    {
        CancelActiveWalk();
        state = 5;
        cooldownUntil = now + CooldownDuration;
    }

    private void EnterRejoining(DateTime now, int delayMs)
    {
        CancelActiveWalk();
        state = 4;
        lobbySignalDetected = false;
        rejoinTargets = BuildZoneOrder();
        rejoinIndex = 0;
        rejoinSent = false;
        rejoinTransferring = false;
        rejoinConfirmAt = default(DateTime);
        rejoinNextAt = now.AddMilliseconds(delayMs);
        rejoinDeadline = now.AddSeconds(15);
    }

    private void StepRejoining(DateTime now)
    {
        if (rejoinTransferring)
        {
            if ((rejoinConfirmAt != default(DateTime) && now >= rejoinConfirmAt) || now >= rejoinDeadline)
            {
                string zone = rejoinTargets[rejoinIndex];
                LogToConsole("MCC_AUTO_WALK_REJOINED " + zone);
                returnedSpawnOnce = false;
                retryCount = 0;
                driftMissCount = 0;
                EnterWaitingTerrain(now, 1500, 5, 45);
            }
            return;
        }

        if (!rejoinSent && now >= rejoinNextAt)
        {
            string zone = rejoinTargets[rejoinIndex];
            rejoinSent = true;
            rejoinTransferring = false;
            rejoinConfirmAt = default(DateTime);
            rejoinDeadline = now.AddSeconds(12);
            SendDcCustom(zone);
            LogToConsole("MCC_AUTO_WALK_REJOINING " + zone);
            return;
        }

        if (rejoinSent && now >= rejoinDeadline)
        {
            AdvanceRejoinTarget(now);
        }
    }

    private void AdvanceRejoinTarget(DateTime now)
    {
        if (rejoinIndex + 1 < rejoinTargets.Length)
        {
            rejoinIndex++;
            rejoinSent = false;
            rejoinTransferring = false;
            rejoinConfirmAt = default(DateTime);
            rejoinNextAt = now.AddMilliseconds(1200);
        }
        else
        {
            // All 3 zones unavailable (e.g. server maintenance); cool down 60s and retry!
            LogToConsole("MCC_AUTO_WALK_STOPPED");
            EnterCooldown(now);
        }
    }

    private void HandleWalkInterrupted(DateTime now, string finalFailure)
    {
        CancelActiveWalk();

        if (retryCount >= MaxWalkRetries)
        {
            LogToConsole(finalFailure);
            EnterCooldown(now);
            return;
        }

        retryCount++;
        if (retryCount == 3 && !returnedSpawnOnce)
        {
            TriggerReturnSpawn(now);
            return;
        }

        LogToConsole("MCC_AUTO_WALK_RETRY attempt=" + retryCount);
        EnterWaitingTerrain(now, 900, 4, 35);
    }

    private void TriggerReturnSpawn(DateTime now)
    {
        returnedSpawnOnce = true;
        SendDcCustom("回城");
        LogToConsole("MCC_AUTO_WALK_RETRY returnSpawn");
        EnterWaitingTerrain(now, 3000, 5, 40);
    }

    private void CancelActiveWalk()
    {
        try { CancelMovementPath(); } catch { }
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
}

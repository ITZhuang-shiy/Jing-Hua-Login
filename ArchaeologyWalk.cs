//MCCScript 1.0
MCC.LoadBot(new ArchaeologyWalk());
//MCCScript Extensions

class ArchaeologyWalk : ChatBot
{
    private const string Channel = "dragoncore:main";
    private const int MaxWalkRetries = 6;
    private static readonly MinecraftClient.Mapping.Location Target = new(48.5, 70, 102.5);

    private DateTime waitUntil;
    private DateTime farCheckAt;
    private DateTime startDeadline;
    private DateTime lastProgressAt;
    private double closestDistance;
    private MinecraftClient.Mapping.Location lastPosition;
    private bool walking;
    private bool spectatorTravelAnnounced;
    private bool returnedSpawnOnce;
    private int retryCount;
    private bool finished;

    public override void Initialize()
    {
        RegisterPluginChannel(Channel);
        DateTime now = DateTime.UtcNow;
        waitUntil = now.AddMilliseconds(1200);
        farCheckAt = now.AddSeconds(4);
        startDeadline = now.AddSeconds(45);
        LogToConsole("MCC_AUTO_WALK_LOADED");
    }

    public override void OnRespawn()
    {
        if (finished) return;
        if (walking)
        {
            try { CancelMovementPath(); } catch { }
            walking = false;
        }
        DateTime now = DateTime.UtcNow;
        waitUntil = now.AddSeconds(2);
        farCheckAt = now.AddSeconds(5);
        startDeadline = now.AddSeconds(45);
    }

    public override void Update()
    {
        if (finished) return;

        DateTime now = DateTime.UtcNow;
        bool spectator = GetGamemode() == 3;
        var current = GetCurrentLocation();
        double dx = current.X - Target.X;
        double dz = current.Z - Target.Z;
        double horizSq = dx * dx + dz * dz;
        double dy = Math.Abs(current.Y - Target.Y);
        double distance = current.Distance(Target);
        bool arrived = spectator ? distance <= 0.25 : (horizSq <= 0.64 && dy <= 0.8);

        if (walking)
        {
            if (spectator && !spectatorTravelAnnounced)
            {
                spectatorTravelAnnounced = true;
                closestDistance = distance;
                lastProgressAt = now;
                LogToConsole("MCC_AUTO_WALK_SPECTATOR_CONTINUING");
            }

            if (arrived)
            {
                Finish("MCC_AUTO_WALK_ARRIVED");
                return;
            }

            bool moving = ClientIsMoving();
            if (!moving && !spectator && horizSq <= 1.0 && dy <= 1.0)
            {
                Finish("MCC_AUTO_WALK_ARRIVED");
                return;
            }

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

        if (now < waitUntil)
            return;

        if (now > startDeadline)
        {
            Finish("MCC_AUTO_WALK_NO_TERRAIN");
            return;
        }

        bool hasLocation = current != MinecraftClient.Mapping.Location.Zero;
        bool currentChunkReady = hasLocation && GetWorld().GetChunkColumn(current)?.FullyLoaded == true;
        bool targetChunkReady = GetWorld().GetChunkColumn(Target)?.FullyLoaded == true;

        if (!currentChunkReady)
            return;

        if (arrived)
        {
            Finish("MCC_AUTO_WALK_ARRIVED");
            return;
        }

        // If player is far away from Target (e.g. >32 blocks away or wrong elevation), return to spawn once.
        if (horizSq > 32 * 32 || dy > 16)
        {
            if (now >= farCheckAt && !returnedSpawnOnce)
            {
                TriggerReturnSpawn(now);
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

        walking = true;
        closestDistance = distance;
        lastPosition = current;
        lastProgressAt = now;
        LogToConsole("MCC_AUTO_WALK_STARTED");
    }

    private void HandleWalkInterrupted(DateTime now, string finalFailure)
    {
        if (walking)
        {
            try { CancelMovementPath(); } catch { }
            walking = false;
        }

        if (retryCount >= MaxWalkRetries)
        {
            Finish(finalFailure);
            return;
        }

        retryCount++;
        // On the 3rd retry, reset position to spawn once in case stuck behind an obstacle or corner.
        if (retryCount == 3 && !returnedSpawnOnce)
        {
            TriggerReturnSpawn(now);
            return;
        }

        waitUntil = now.AddMilliseconds(900);
        startDeadline = now.AddSeconds(35);
        LogToConsole("MCC_AUTO_WALK_RETRY attempt=" + retryCount);
    }

    private void TriggerReturnSpawn(DateTime now)
    {
        returnedSpawnOnce = true;
        SendDcCustom("回城");
        waitUntil = now.AddSeconds(2.5);
        farCheckAt = now.AddSeconds(6);
        startDeadline = now.AddSeconds(40);
        LogToConsole("MCC_AUTO_WALK_RETRY returnSpawn");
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

    private void Finish(string result)
    {
        if (finished) return;
        finished = true;
        if (walking)
        {
            try { CancelMovementPath(); } catch { }
            walking = false;
        }
        LogToConsole(result);
        UnloadBot();
    }
}

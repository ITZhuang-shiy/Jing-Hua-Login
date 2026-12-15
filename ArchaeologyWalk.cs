//MCCScript 1.0
MCC.LoadBot(new ArchaeologyWalk());
//MCCScript Extensions

class ArchaeologyWalk : ChatBot
{
    private static readonly MinecraftClient.Mapping.Location Target = new(48.5, 70, 102.5);
    private readonly DateTime waitUntil = DateTime.UtcNow.AddSeconds(2);
    private readonly DateTime startDeadline = DateTime.UtcNow.AddSeconds(20);
    private DateTime lastProgressAt;
    private double closestDistance;
    private MinecraftClient.Mapping.Location lastPosition;
    private bool walking;
    private bool spectatorTravelAnnounced;

    public override void Update()
    {
        DateTime now = DateTime.UtcNow;
        bool spectator = GetGamemode() == 3;
        var current = GetCurrentLocation();
        double dx = current.X - Target.X;
        double dz = current.Z - Target.Z;
        double distance = current.Distance(Target);
        bool arrived = spectator ? distance <= 0.05 :
            dx * dx + dz * dz <= 0.36 && Math.Abs(current.Y - Target.Y) <= 0.6;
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

            if (spectator ? distance < closestDistance - 0.1 : current.DistanceSquared(lastPosition) > 0.04)
            {
                closestDistance = distance;
                lastPosition = current;
                lastProgressAt = now;
            }

            if (!ClientIsMoving() || now - lastProgressAt > TimeSpan.FromSeconds(4))
                Finish("MCC_AUTO_WALK_STOPPED");
            return;
        }

        if (now < waitUntil)
            return;

        if (now > startDeadline)
        {
            Finish("MCC_AUTO_WALK_NO_TERRAIN");
            return;
        }

        if (dx * dx + dz * dz > 32 * 32 || Math.Abs(current.Y - Target.Y) > 16 ||
            GetWorld().GetChunkColumn(current)?.FullyLoaded != true ||
            GetWorld().GetChunkColumn(Target)?.FullyLoaded != true)
            return;

        if (arrived)
        {
            Finish("MCC_AUTO_WALK_ARRIVED");
            return;
        }

        if (!WalkToLocation(Target, TimeSpan.FromMilliseconds(800)))
        {
            Finish("MCC_AUTO_WALK_NO_PATH");
            return;
        }

        walking = true;
        closestDistance = distance;
        lastPosition = current;
        lastProgressAt = now;
        LogToConsole("MCC_AUTO_WALK_STARTED");
    }

    private void Finish(string result)
    {
        if (walking)
            CancelMovementPath();
        LogToConsole(result);
        UnloadBot();
    }
}

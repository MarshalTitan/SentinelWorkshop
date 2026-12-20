namespace SentinelWorkshop;

internal enum NextStage { Gather, Supply, Travel, EnterInn, NeedLifestream, WaitForArtisan, PrepareCraft }

// A one-order request never mutates the character's saved permissions.
internal readonly record struct ProductionRoute(bool Gather, bool Inn)
{
    internal static ProductionRoute For(Journal options, bool automaticOrder) =>
        new(automaticOrder || options.AutoGather, automaticOrder || options.AutoInn);

    internal NextStage Next(Need[] missing, bool atInn, bool lifestream, bool artisan)
    {
        if (missing.Length != 0)
            return Gather && missing.Any(x => Feature.GatherRoute(x.Route)) ? NextStage.Gather : NextStage.Supply;
        if (!atInn) return !Inn ? NextStage.EnterInn : lifestream ? NextStage.Travel : NextStage.NeedLifestream;
        return artisan ? NextStage.WaitForArtisan : NextStage.PrepareCraft;
    }
}

internal enum Arrival { Wait, Verified, Retry, TimedOut }

internal sealed class InnTrip
{
    private long started, lastBusy;
    internal int Destination { get; private set; }
    internal void Start(int destination, long now)
    {
        Destination = destination;
        started = lastBusy = now;
    }
    internal Arrival Observe(long now, bool busy, bool verified)
    {
        if (!busy && verified) return Arrival.Verified;
        if (now - started >= 150000) return Arrival.TimedOut;
        // Lifestream can release its queue before the room and inventory load.
        if (busy) lastBusy = now;
        return now - lastBusy < 10000 ? Arrival.Wait : Arrival.Retry;
    }
}

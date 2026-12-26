namespace SentinelWorkshop;

internal enum NextStage { Gather, Supply, Travel, EnterInn, NeedLifestream, WaitForArtisan, PrepareCraft }

// A one-order request never mutates the character's saved permissions.
internal readonly record struct ProductionRoute(bool Gather, bool Inn)
{
    internal static ProductionRoute For(Journal options, bool automaticOrder) =>
        options.Leves is {Attached:true} batch ? new(batch.Request.Gather, batch.Request.Teleport)
            : new(automaticOrder || options.AutoGather, automaticOrder || options.AutoInn);

    // The old Step.Crafts is a plan, never authority for another synthesis.
    // Decide from the first step rebuilt after inventory AND order credit.
    internal static Step? Repeat(uint completed, uint job, Journal journal, Order order, Formula final,
        Plan current, Stock stock, int repairAt, FarmProfile? farm, bool deliver, DateTimeOffset now)
    {
        var next = current.Steps.FirstOrDefault();
        if (completed == 0 || next == null || next.Recipe.Id != completed || next.Recipe.Job != job ||
            next.Order != order.Id || next.Crafts <= 0 || next.Recipe.Gathered || order.Recipe != final.Id ||
            Plan.Left(order,stock,final) == 0 || journal.Pending != null || order.Delivering ||
            current.Error.Length != 0 || current.Needs.Values.Any(n => n.Short > 0) ||
            Feature.NeedsRepair(stock.Condition,repairAt) || order.Farm != farm?.Id ||
            !stock.Space(Math.Max(journal.Reserve,farm?.Free??0),next.Recipe.Collectable ? next.Recipe.Yield : 1))
            return null;

        // Let the normal coordinator leave crafting mode before any delivery,
        // shopping, cap check or profile transition can take ownership.
        if (deliver)
        {
            int reserve = DeliveryPlan.Reserve(journal,order,farm);
            if (DeliveryPlan.Outstanding(order) != stock.Count(final.Item) ||
                DeliveryPlan.Due(order,stock.Slots,reserve,final.Yield) ||
                DeliveryPlan.Remaining(order,farm) <= 0 || next.Final && !stock.Space(reserve,final.Yield))
                return null;
            var list = DeliveryPlan.List(order,farm);
            if (list != Guid.Empty && !journal.Lists.Any(x => x.Id == list)) return null;
        }
        if (farm != null)
        {
            var list = journal.Lists.Find(x => x.Id == (deliver ? DeliveryPlan.List(order,farm) : farm.List));
            if (farm.Done(order,now,false,RewardsPurchased(list,stock,deliver ? farm.Currency : null))) return null;
        }
        return next;
    }

    internal static bool RewardsPurchased(Shopping? list, Stock stock, uint? autoCurrency)
    {
        if (list == null) return false;
        bool included = false;
        foreach (var wish in list.Items)
        {
            if (!wish.Enabled || autoCurrency.HasValue && (!wish.AutoBuy || wish.Currency != autoCurrency.Value)) continue;
            if (wish.Remaining(stock.Count(wish.Item)) != 0) return false;
            included = true;
        }
        return included;
    }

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

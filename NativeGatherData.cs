using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace SentinelWorkshop;

// One normal field node group. Points are GatheringPoint rows (live BaseId), not the base row.
internal sealed record NativeSite(uint Base, uint Zone, uint Job, int Level, string Area, uint[] Points, uint[] Teleports);
internal readonly record struct NativeDestination(NativeSite Site, uint Teleport);

internal static class NativePlan
{
    internal static bool Ordinary(uint use, byte type, uint tool, uint rare, ushort start, ushort end) =>
        use == 1 && type == 1 && tool <= 3 && rare == 0 && start == ushort.MaxValue && end == ushort.MaxValue;

    internal static bool Eligible(Need need) =>
        need.Item != 0 && need.Short > 0 && need.Route is Route.Auto or Route.Gather;

    internal static bool Goal(uint item, int held, int amount, out int target)
    {
        target = 0;
        if (item == 0 || held < 0 || amount <= 0 || amount > int.MaxValue-held) return false;
        if (item <= 18 && held+amount > 9999) return false;
        target = held+amount;
        return true;
    }

    // A local crystal node is useful only if its gathering job can actually be equipped.
    internal static IEnumerable<NativeDestination> Routes(IEnumerable<NativeSite> sites,
        uint zone, uint job, int miner, int botanist, Func<uint,bool> unlocked,
        bool miningReady=true, bool botanyReady=true)
    {
        foreach (var site in sites.Where(x=>x.Job is 16 or 17 && x.Level <= (x.Job==16 ? miner : botanist))
            .OrderBy(x=>x.Job==16 ? !miningReady : !botanyReady)
            .ThenBy(x=>x.Zone!=zone).ThenBy(x=>x.Job!=job).ThenBy(x=>x.Level).ThenBy(x=>x.Job))
        {
            if (site.Zone == zone) yield return new(site,0);
            else if (site.Teleports.FirstOrDefault(unlocked) is >0 and var id) yield return new(site,id);
        }
    }
}

internal sealed partial class Feature
{
    internal bool HasNative(uint item) => catalog.NativeSites.ContainsKey(item);

    // Runs inside the existing worker index. No route tables, game files or player data are shipped.
    internal static void IndexNative(IDataManager data, Recipes book, CancellationToken token)
    {
        try
        {
            var points = data.GetExcelSheet<GatheringPoint>();
            var transient = data.GetExcelSheet<GatheringPointTransient>();
            var centers = data.GetExcelSheet<ExportedGatheringPoint>();
            var entries = data.GetExcelSheet<GatheringItem>();
            var items = data.GetExcelSheet<Item>();
            var hubs = data.GetExcelSheet<Aetheryte>().Where(x=>x.IsAetheryte && !x.Invisible).ToLookup(x=>x.Territory.RowId);
            var markers = new Dictionary<uint,Vector2>();
            foreach (var group in data.GetSubrowExcelSheet<MapMarker>())
            foreach (var marker in group)
                if (marker.DataType==3) markers.TryAdd(marker.DataKey.RowId,new(marker.X,marker.Y));

            foreach (var group in points.Where(x=>x.Type==1 && x.TerritoryType.RowId>1 && x.GatheringSubCategory.RowId==0)
                .GroupBy(x=>(Area:x.TerritoryType.RowId, Base:x.GatheringPointBase.RowId)))
            {
                token.ThrowIfCancellationRequested();
                var point = group.First();
                if (point.GatheringPointBase.ValueNullable is not {} node || node.GatheringLevel==0 ||
                    point.TerritoryType.ValueNullable is not {} zone || zone.IsPvpZone) continue;
                var tool = node.GatheringType.RowId;
                var ids = group.Where(p=>transient.GetRowOrDefault(p.RowId) is {} t &&
                    NativePlan.Ordinary(zone.TerritoryIntendedUse.RowId,p.Type,tool,t.GatheringRarePopTimeTable.RowId,
                        t.EphemeralStartTime,t.EphemeralEndTime)).Select(p=>p.RowId).ToArray();
                if (ids.Length==0) continue;
                var center = centers.GetRowOrDefault(group.Key.Base);
                float Distance(Aetheryte a)
                {
                    if (center is not {} c || !markers.TryGetValue(a.RowId,out var marker) ||
                        a.Map.ValueNullable is not {} map || map.SizeFactor==0) return float.MaxValue;
                    var pos = (marker-new Vector2(1024))*(100f/map.SizeFactor)-new Vector2(map.OffsetX,map.OffsetY);
                    return Vector2.DistanceSquared(pos,new(c.X,c.Y));
                }
                var teleports = hubs[zone.RowId].OrderBy(Distance).Select(x=>x.RowId).ToArray();
                string place = zone.PlaceName.ValueNullable?.Name.ExtractText() ?? $"Territory #{zone.RowId}";
                foreach (var raw in node.Item)
                {
                    if (raw.RowId==0 || entries.GetRowOrDefault(raw.RowId) is not {} entry || entry.IsHidden ||
                        entry.Item.RowId==0 || items.GetRowOrDefault(entry.Item.RowId) is not {} item ||
                        item.IsCollectable || item.AlwaysCollectable || item.StackSize<=1) continue;
                    int level = entry.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? node.GatheringLevel;
                    if (!book.NativeSites.TryGetValue(item.RowId,out var sites)) book.NativeSites[item.RowId] = sites = [];
                    sites.Add(new(group.Key.Base,zone.RowId,tool<=1 ? 16u : 17u,Math.Max(1,level),place,ids,teleports));
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Treat an incompatible sheet as unavailable instead of offering a partial route.
            book.NativeSites.Clear();
        }
    }
}

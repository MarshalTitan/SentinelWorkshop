using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace SentinelWorkshop;

internal static class NodeLocations
{
    // Called on a worker once per visited territory. A GatheringPoint row (the live
    // object's BaseId) can spawn in several places. It is NOT a GatheringPointBase.
    internal static Dictionary<uint,Vector3[]> Load(IDataManager data, uint territoryId)
    {
        if (territoryId<=1) return [];
        HashSet<uint> allowed;
        try
        {
            allowed=data.GetExcelSheet<GatheringPoint>()
                .Where(p=>p.TerritoryType.RowId==territoryId && p.Type==1)
                .Select(p=>p.RowId).ToHashSet();
        }
        catch (Exception e) when (e is not OperationCanceledException) { return []; }
        if (allowed.Count==0) return [];

        var positions=new Dictionary<uint,List<Vector3>>();
        string? bg=null;
        try { bg=data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId)?.Bg.ExtractText(); }
        catch (Exception e) when (e is not OperationCanceledException) { }
        if (LevelDirectory(bg) is {} folder)
        {
            foreach (var file in new[] {"planlive.lgb","planevent.lgb","planmap.lgb","planner.lgb"})
            {
                try
                {
                    if (data.GetFile<LgbFile>(folder+file)?.Layers is {} layers)
                        ReadLayers(allowed,positions,layers);
                }
                // One missing or unsupported layer group must not discard the others.
                catch (Exception e) when (e is not OperationCanceledException) { }
            }
        }

        // Level.Type 14 rows reference fixed (type 3), not ordinary (type 1)
        // gathering points. Use search probes for ordinary points absent from LGB.
        return positions.ToDictionary(p=>p.Key,p=>p.Value.ToArray());
    }

    internal static string? LevelDirectory(string? bg)
    {
        const string marker="/level/";
        int level=bg?.IndexOf(marker,StringComparison.Ordinal) ?? -1;
        return level>0 ? "bg/"+bg![..(level+marker.Length)] : null;
    }

    internal static void ReadLayers(HashSet<uint> allowed, Dictionary<uint,List<Vector3>> positions,
        LayerCommon.Layer[] layers)
    {
        foreach (var layer in layers)
        foreach (var instance in layer.InstanceObjects ?? [])
        {
            if (instance.AssetType!=LayerEntryType.Gathering ||
                instance.Object is not LayerCommon.GatheringInstanceObject node) continue;
            var v=instance.Transform.Translation;
            Add(allowed,positions,node.GatheringPointId,new(v.X,v.Y,v.Z));
        }
    }

    private static void Add(HashSet<uint> allowed, Dictionary<uint,List<Vector3>> positions,
        uint point, Vector3 position)
    {
        if (point==0 || !allowed.Contains(point) || position==Vector3.Zero ||
            !(MathF.Abs(position.X)<2048 && MathF.Abs(position.Y)<2048 && MathF.Abs(position.Z)<2048)) return;
        if (!positions.TryGetValue(point,out var list)) positions[point]=list=[];
        if (!list.Any(p=>Vector3.DistanceSquared(p,position)<0.01f)) list.Add(position);
    }

    // Last resort for randomized nodes. These are search locations only. Project
    // each probe onto the navmesh and verify a live point before interacting.
    internal static Vector3[] SearchProbes(IDataManager data, uint gatheringPointBase)
    {
        if (gatheringPointBase==0) return [];
        try
        {
            if (data.GetExcelSheet<ExportedGatheringPoint>().GetRowOrDefault(gatheringPointBase) is {} area)
                return Probes(area.X,area.Y,area.Radius);
        }
        catch (Exception e) when (e is not OperationCanceledException) { }
        return [];
    }

    internal static Vector3[] Probes(float x, float z, ushort radius)
    {
        if (radius is 0 or >256 || !(MathF.Abs(x)<2048 && MathF.Abs(z)<2048)) return [];
        var center=new Vector3(x,900f,z);
        if (radius<=35) return [center];
        var probes=new List<Vector3> { center };
        void Ring(float scale,int count)
        {
            for (int i=0;i<count;i++)
            {
                var (sin,cos)=MathF.SinCos(MathF.Tau*i/count);
                probes.Add(center+new Vector3(cos,0,sin)*(scale*radius));
            }
        }
        if (radius<110) Ring(0.75f,8);
        else
        {
            // Larger Stormblood and later fields can have distinct inner and
            // outer clusters, beyond object visibility from the map center.
            int count=radius<=160 ? 12 : 16;
            Ring(0.84f,count);
            Ring(0.42f,count/2);
        }
        return probes.ToArray();
    }
}

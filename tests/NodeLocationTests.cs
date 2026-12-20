using System.Numerics;
using Lumina.Data.Parsing.Layer;

namespace SentinelWorkshop;

internal static class NodeLocationTests
{
    internal static void Run()
    {
        int checks=0;
        void Check(bool result,string label)
        {
            if (!result) throw new InvalidDataException("Node location · "+label);
            ++checks;
        }
        Check(NodeLocations.LevelDirectory("ffxiv/wil_w1/fld/w1f5/level/w1f5")==
              "bg/ffxiv/wil_w1/fld/w1f5/level/","ARR territory folder");
        Check(NodeLocations.LevelDirectory("ex2/02_est_e3/fld/e3f3/level/e3f3")==
              "bg/ex2/02_est_e3/fld/e3f3/level/","expansion territory folder");
        Check(NodeLocations.LevelDirectory(null)==null && NodeLocations.LevelDirectory("ffxiv/x")==null,
              "missing map");
        static LayerCommon.InstanceObject Make(uint id,float x, LayerEntryType type=LayerEntryType.Gathering) =>
            new() { AssetType=type, InstanceId=999, Object=new LayerCommon.GatheringInstanceObject { GatheringPointId=id },
                    Transform=new() { Translation=new() { X=x,Y=25,Z=147 } } };
        var found=new Dictionary<uint,List<Vector3>>();
        NodeLocations.ReadLayers([30536,30537],found,
        [
            default,
            new() { InstanceObjects=[Make(30536,101),Make(30536,121),Make(189,101),Make(32173,100)] },
            new() { InstanceObjects=[Make(30536,101.01f),Make(30537,100,LayerEntryType.EventNPC),
                                      Make(30537,float.NaN), Make(30537,float.PositiveInfinity), Make(30537,9999)] }
        ]);
        Check(found.Count==1 && found[30536].SequenceEqual([new Vector3(101,25,147),new Vector3(121,25,147)]),
              "only matching nodes, preserve randomized spawns, world axes and elevation, collapse duplicates");
        var cobalt=NodeLocations.Probes(92.6268f,142.529f,65);
        var sand=NodeLocations.Probes(392.151f,-312.075f,139);
        Check(cobalt.Length==9 && cobalt[0]==new Vector3(92.6268f,900,142.529f),"cobalt search center");
        Check(sand.Length==19 && sand[0]==new Vector3(392.151f,900,-312.075f) &&
              sand.Distinct().Count()==19 && sand.Skip(1).All(p=>p.Y==900 && Vector3.Distance(p,sand[0]) is >50 and <139) &&
              sand.Skip(1).Count(p=>Vector3.Distance(p,sand[0])>100)==12, "Doman iron sand search rings");
        Check(NodeLocations.Probes(2,3,30).Length==1 && NodeLocations.Probes(2,3,200).Length==25,
              "bound searches by field size");
        Check(NodeLocations.Probes(2,3,0).Length==0 && NodeLocations.Probes(2,3,ushort.MaxValue).Length==0 &&
              NodeLocations.Probes(float.NaN,3,42).Length==0, "ignore malformed search areas");
        Console.WriteLine($"PASS {checks} gathering location and search checks");
    }
}

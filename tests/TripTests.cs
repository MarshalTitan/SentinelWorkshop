using System.Numerics;

namespace SentinelWorkshop;

internal static class TripTests
{
    public static void Run()
    {
        int tests=0;
        void Check(bool ok,string name)
        {
            if (!ok) throw new InvalidDataException("Revenant’s Toll · "+name);
            tests++;
        }

        foreach (uint id in new uint[]{721585,3866626})
            Check(Feature.CorrectDeskEvent(false,id) && !Feature.CorrectDeskEvent(true,id),"appraiser handler "+id);
        foreach (uint id in new uint[]{3539066,3801094})
            Check(Feature.CorrectDeskEvent(true,id) && !Feature.CorrectDeskEvent(false,id),"scrip handler "+id);
        foreach (uint id in new uint[]{0,721286,2031860,3866625})
            Check(!Feature.CorrectDeskEvent(true,id) && !Feature.CorrectDeskEvent(false,id),"reject unrelated option "+id);
        Check(Feature.DeskOption(true,[(0,721286),(1,3539066)])==1,"resolve exchange among conversion options");
        Check(Feature.DeskOption(true,[(0,721286)])==-1,"ignore conversion-only menu on exit");
        Check(Feature.DeskOption(false,[(0,3539066)])==-1,"ignore the other shop's selector");
        Check(Feature.DeskOption(false,[(0,721585),(1,3866626)])==-1,"ambiguous parent");
        Check(Feature.DeskOption(false,[(1,721585)])==-1,"mismatched native option index");
        Check(Feature.DeskOption(false,[(0,721585)])==0,"recognize the verified appraiser menu");
        Check(Feature.DeskOption(false,[])==-1 && Feature.DeskOption(true,new (int,uint)[33])==-1,"selector bounds");

        Check(Feature.FlyToNode(false,true,true,true,50,null),"unknown landing support keeps a valid flight route");
        Check(!Feature.FlyToNode(false,true,true,true,50,false),"known unsafe landing selects ground");
        Check(!Feature.FlyToNode(false,true,true,false,50,true),"ground mesh only");
        Check(!Feature.FlyToNode(false,false,true,true,50,true),"no mount");
        Check(!Feature.FlyToNode(false,true,true,true,45,true),"short approach stays grounded");
        Check(Feature.FlyToNode(true,true,true,true,5,true),"avoid switching to ground in the air");

        foreach (var ack in Enum.GetValues<Feature.TravelAck>())
        {
            bool enabled=ack!=Feature.TravelAck.None;
            bool mounted=ack==Feature.TravelAck.Mount;
            Check(Feature.CanContinue(ack,mounted,false,true,false,true,true,true)==enabled,"matching acknowledgement");
            Check(!Feature.CanContinue(ack,mounted,false,true,true,true,true,true),"animation wait");
            Check(!Feature.CanContinue(ack,mounted,false,true,false,false,false,false),"disabled optimization");
            Check(!Feature.CanContinue(ack,!mounted,false,false,false,true,true,true),"wrong mount state or wrong zone");
        }
        Check(!Feature.CanContinue(Feature.TravelAck.Dismount,false,true,true,false,true,true,true),"no airborne interaction");
        var desk=new Vector3(50.3443f,31.1418f,-737.427f);
        var near=desk+new Vector3(0,0,2);
        var start=desk+new Vector3(30,0,20);
        var corner=desk+new Vector3(0,0,20);
        Check(Feature.ValidDeskPath(start,desk,[corner,near]),"bounded MappingTheRealm approach");
        Check(!Feature.ValidDeskPath(start,desk,null) && !Feature.ValidDeskPath(start,desk,[]),"no ground route");
        Check(!Feature.ValidDeskPath(start,desk,[corner]),"incomplete route");
        Check(!Feature.ValidDeskPath(start,desk,[near+Vector3.UnitY*4]),"wrong floor");
        Check(!Feature.ValidDeskPath(start,desk,[start+Vector3.UnitX*300,desk]),"excessive detour");
        Check(!Feature.ValidDeskPath(start,desk,[new(float.NaN,0,0),desk]),"invalid waypoint");
        Check(!Feature.ValidDeskPath(start,desk,Enumerable.Repeat(desk,1025).ToList()),"oversized path");
        List<Vector3> sent=[start,corner,near];
        Check(Feature.OwnsDeskPath(sent,[corner,near]) && Feature.OwnsDeskPath(sent,[near]),"recognize own remaining path");
        Check(!Feature.OwnsDeskPath(sent,[near,corner]),"do not stop someone else's route");
        Check(!Feature.OwnsDeskPath(sent,[start,near]),"reject another route with the same endpoint");
        Check(!Feature.OwnsDeskPath(null,[near]) && !Feature.OwnsDeskPath(sent,null) && !Feature.OwnsDeskPath(sent,[]),
            "ignore unowned or completed walks");
        Console.WriteLine($"PASS {tests} Exchange travel, shop selector and movement ownership checks");
    }
}

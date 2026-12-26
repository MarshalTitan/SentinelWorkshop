using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.Enums;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using IType = FFXIVClientStructs.FFXIV.Client.Game.InventoryType;
using Flags = FFXIVClientStructs.FFXIV.Client.Game.InventoryItem.ItemFlags;
using GearsetFlag = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule.GearsetFlag;

namespace SentinelWorkshop;

internal static class Index
{
    // Pure sheet data on a worker. The game objects and inventory never leave the main thread.
    internal static Recipes Make(IDataManager data, CancellationToken token)
    {
        var book = new Recipes();
        foreach (var recipe in data.GetExcelSheet<Recipe>())
        {
            token.ThrowIfCancellationRequested();
            if (recipe.ItemResult.RowId == 0 || recipe.AmountResult == 0 || recipe.CraftType.RowId > 7 ||
                recipe.ItemResult.ValueNullable is not { } item || recipe.RecipeLevelTable.ValueNullable is not { } lv) continue;
            var name = item.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var parts = new List<Part>();
            for (var i = 0; i < recipe.Ingredient.Count; i++)
            {
                var material = recipe.Ingredient[i].RowId;
                if (material == 0 || recipe.AmountIngredient[i] == 0) continue;
                parts.Add(new(material, recipe.AmountIngredient[i]));
                if (!book.Names.ContainsKey(material) && data.GetExcelSheet<Item>().GetRowOrDefault(material) is { } ingredient)
                    book.Names[material] = ingredient.Name.ExtractText();
            }
            book.Add(new(recipe.RowId, item.RowId, name, 8 + recipe.CraftType.RowId, lv.ClassJobLevel, recipe.AmountResult,
                item.AlwaysCollectable || item.IsCollectable && recipe.CollectableMetadata.RowId != 65535, recipe.CanHq, parts.ToArray()));
        }
        AddGathering(data,book,token);
        try { Feature.IndexNative(data,book,token); }
        catch (Exception e) when (e is not OperationCanceledException) { book.NativeSites.Clear(); }
        _ = DropTable.All;
        return book;
    }

    internal static uint GatheringJob(uint type) => type switch
    {
        0 or 1 or 6 => 16,
        2 or 3 or 5 => 17,
        4 or 7 => 18,
        _ => 0
    };

    private static void AddGathering(IDataManager data,Recipes book,CancellationToken token)
    {
        var items=data.GetExcelSheet<Item>();
        void Source(uint id,uint job,int level,string? location=null)
        {
            if (id is 0 or >=1000000) return;
            if (!book.All.ContainsKey(0x80000000u|id))
            {
                if (items.GetRowOrDefault(id) is not {} item) return;
                book.GatheringSource(id,item.Name.ExtractText(),job,level,item.AlwaysCollectable || item.IsCollectable);
            }
            if (location==null || !book.Names.ContainsKey(id)) return;
            if (!book.Nodes.TryGetValue(id,out var places)) book.Nodes[id]=places=[];
            if (!places.Contains(location)) places.Add(location);
        }

        // Separate optional sheets so a missing fishing or timing sheet cannot
        // disable land gathering or the recipe browser after a game update.
        static void Optional(System.Action load)
        {
            try { load(); }
            catch (Exception e) when (e is not OperationCanceledException) { }
        }
        Optional(() =>
        {
            foreach(var fish in data.GetExcelSheet<FishParameter>())
            {
                token.ThrowIfCancellationRequested();
                Source(fish.Item.RowId,18,fish.GatheringItemLevel.ValueNullable?.GatheringItemLevel??0);
            }
        });
        Optional(() =>
        {
            foreach (var fish in data.GetExcelSheet<SpearfishingItem>())
            {
                token.ThrowIfCancellationRequested();
                var area=fish.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
                Source(fish.Item.RowId,18,fish.GatheringItemLevel.ValueNullable?.GatheringItemLevel??0,
                    string.IsNullOrWhiteSpace(area) ? "Spearfishing" : $"Spearfishing · {area}");
            }
        });

        // Special and hidden items can be linked through GatheringItemPoint
        // instead of the base node's fixed list. Rows are keyed by gathering ID.
        var links=new Dictionary<uint,List<uint>>();
        Optional(() =>
        {
            foreach(var group in data.GetSubrowExcelSheet<GatheringItemPoint>())
            {
                token.ThrowIfCancellationRequested();
                foreach (var link in group)
                {
                    uint point=link.GatheringPoint.RowId;
                    if (!links.TryGetValue(point,out var ids)) links[point]=ids=[];
                    ids.Add(link.RowId);
                }
            }
        });
        Lumina.Excel.ExcelSheet<GatheringPointTransient>? times=null;
        Optional(()=>times=data.GetExcelSheet<GatheringPointTransient>());
        Optional(() =>
        {
            var gathering=data.GetExcelSheet<GatheringItem>();
            foreach (var point in data.GetExcelSheet<GatheringPoint>())
            {
                token.ThrowIfCancellationRequested();
                if (point.TerritoryType.RowId < 2 || point.GatheringPointBase.ValueNullable is not { } node) continue;
                uint job=GatheringJob(node.GatheringType.RowId);
                if (job is not (16 or 17)) continue; // Fish have their own item sheets.
                var place = point.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
                string type = job==16?"MIN":"BTN";
                string timing = "";
                if (times?.GetRowOrDefault(point.RowId) is { } transient)
                {
                    if (transient.GatheringRarePopTimeTable.RowId != 0) timing = " · Timed";
                    else if (transient.EphemeralEndTime is > 0 and < 2401)
                        timing = $" · {transient.EphemeralStartTime:D4}–{transient.EphemeralEndTime:D4} ET";
                }
                string? text = string.IsNullOrWhiteSpace(place)?null:$"{type} {node.GatheringLevel} · {place}{timing}";
                void Add(uint gatheringId)
                {
                    if (gatheringId==0 || gathering.GetRowOrDefault(gatheringId) is not {} entry) return;
                    Source(entry.Item.RowId,job,entry.GatheringItemLevel.ValueNullable?.GatheringItemLevel??node.GatheringLevel,text);
                }
                foreach (var raw in node.Item) Add(raw.RowId);
                if (links.TryGetValue(point.RowId,out var extras))
                    foreach (uint id in extras) Add(id);
            }
        });
    }
}

internal readonly record struct Slot(IType Type, ushort Index, uint Item, int Count);
internal readonly record struct Transfer(Slot Source, Slot Destination, int Initial, long At, ulong Owner=0)
{
    internal bool Verified(int held, uint sourceItem, uint targetItem, int targetQuantity) =>
        held == Initial + Source.Count && sourceItem == 0 && targetItem == Source.Item && targetQuantity == Source.Count;
}

internal sealed partial class Feature
{
    internal Stock stock = new();
    internal Recipes catalog = new();
    private Task<Recipes>? index;
    private readonly CancellationTokenSource cancel = new();
    private bool dirty = true;
    private long inventoryAt, waitForGear, retainerAt;
    private ulong retainer;
    private Transfer? moving;
    private uint equipJob;
    private (uint Job, int Slot) originalCrafter;
    private string ConditionText => stock.Condition < 0 ? "Unknown" : $"{stock.Condition}%";
    private bool AtInn => client != null && CraftEngine.VerifiedInn(client.TerritoryType,data?.GetExcelSheet<TerritoryType>().GetRowOrDefault(client.TerritoryType)?.TerritoryIntendedUse.RowId);
    private static readonly string[] Jobs = ["CRP","BSM","ARM","GSM","LTW","WVR","ALC","CUL","MIN","BTN","FSH"];
    private string Job(uint id) => id is >= 8 and <= 18 ? Jobs[id-8] : data?.GetExcelSheet<ClassJob>().GetRowOrDefault(id)?.Abbreviation.ExtractText() ?? $"Job {id}";
    private static unsafe InventoryContainer* Container(IType type)
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return null;
        var bag = manager->GetInventoryContainer(type);
        return bag != null && bag->Type == type && bag->IsLoaded && bag->Items != null && bag->Size is > 0 and < 256 ? bag : null;
    }
    private static unsafe Stock? ReadStock()
    {
        var s = new Stock();
        for (int p = 0; p < 5; p++)
        {
            var bag = Container(p < 4 ? (IType)p : IType.Crystals);
            if (bag == null || (p < 4 && bag->Size != 35)) return null;
            for (int i = 0; i < bag->Size; i++)
            {
                var slot = bag->Items[i];
                if (slot.IsSymbolic) return null;
                if (slot.ItemId == 0) { if (p < 4) s.Slots++; continue; }
                if (slot.Quantity <= 0) continue;
                uint id = slot.ItemId;
                s.Bags[id] = s.Count(id) + slot.Quantity;
                if ((slot.Flags & Flags.HighQuality) != 0) s.Hq[id] = s.Hq.GetValueOrDefault(id) + slot.Quantity;
                if ((slot.Flags & Flags.Collectable) != 0)
                {
                    s.Ratings[id] = slot.SpiritbondOrCollectability;
                    if (!s.Tiers.TryGetValue(id,out var values)) s.Tiers[id]=values=[];
                    values.Add(slot.SpiritbondOrCollectability);
                }
            }
        }
        var gear = Container(IType.EquippedItems);
        if (gear == null || gear->Size < 12 || gear->Items[0].ItemId == 0) return null;
        for (int i = 0; i < gear->Size; i++)
        {
            if (i == 13 || gear->Items[i].ItemId == 0) continue;
            var value = (int)Math.Min(100, gear->Items[i].Condition / 300);
            if (value<100) s.Damaged++;
            s.Condition = s.Condition < 0 ? value : Math.Min(value, s.Condition);
        }
        return s;
    }
    internal static byte UsableGearJob(byte job, GearsetFlag flags) =>
        (flags & (GearsetFlag.Exists | GearsetFlag.MainHandMissing)) == GearsetFlag.Exists ? job : (byte)0;

    private static unsafe byte SavedGearJob(RaptureGearsetModule* module, int slot)
    {
        if (slot < 0 || slot >= module->Entries.Length || !module->IsValidGearset(slot)) return 0;
        var entry = module->GetGearset(slot);
        return entry == null ? (byte)0 : UsableGearJob(entry->ClassJob, entry->Flags);
    }

    private unsafe void RememberCrafter()
    {
        originalCrafter = default;
        if (!Live || player!.ClassJob.RowId is not (>= 8 and <= 15)) return;
        var module = RaptureGearsetModule.Instance();
        if (module == null || module->CharacterContentId != character) return;
        int slot = module->CurrentGearsetIndex;
        uint job = player.ClassJob.RowId;
        if (SavedGearJob(module, slot) == job) originalCrafter = (job, slot);
    }

    private static bool DiscoverCrafter(uint job, bool automaticOrder) => automaticOrder && job is >= 8 and <= 15;

    // Settings use one-based gearset numbers. The game and the remembered slot are zero-based.
    internal static int SelectGearset(Journal j, uint job, bool automaticOrder,
        (uint Job, int Slot) original, ReadOnlySpan<byte> jobs,bool nativeGather=false)
    {
        bool discover = DiscoverCrafter(job, automaticOrder) || nativeGather && job is 16 or 17;
        if (job == 0 || (!discover && !j.AutoGear)) return -1;
        int number = j.Gearsets.GetValueOrDefault(job);
        if (number != 0)
            return number > 0 && number <= jobs.Length && jobs[number-1] == job ? number-1 : -1;
        if (!discover) return -1;
        if (original.Job == job && original.Slot >= 0 && original.Slot < jobs.Length && jobs[original.Slot] == job)
            return original.Slot;
        return jobs.IndexOf((byte)job);
    }

    private unsafe bool Gear(Journal j, uint job, long now)
    {
        if (job == player!.ClassJob.RowId)
        {
            if (equipJob != 0) { equipJob = 0; dirty = true; return false; }
            return true;
        }
        if (equipJob != 0)
        {
            if (now > waitForGear) Stop("Gearset switch failed. Check the assigned gearset and restart.");
            return false;
        }
        bool discover = DiscoverCrafter(job, automaticOrder || ActiveLeves!=null) || NativeGathering && job is 16 or 17;
        int assigned = j.Gearsets.GetValueOrDefault(job);
        if (!discover && (!j.AutoGear || assigned == 0))
        { Stop($"Equip {Job(job)} or enable and assign its gearset in Settings."); return false; }
        var m = RaptureGearsetModule.Instance();
        if (!Live || m == null || m->CharacterContentId != character)
        { Stop($"Gearsets unavailable. Equip {Job(job)} and restart."); return false; }
        Span<byte> jobs = stackalloc byte[m->Entries.Length];
        for (int i = 0; i < jobs.Length; i++)
            jobs[i] = assigned == 0 || assigned == i+1 ? SavedGearJob(m,i) : (byte)0;
        int id = SelectGearset(j, job, automaticOrder || ActiveLeves!=null, originalCrafter, jobs,NativeGathering);
        if (id < 0)
        {
            if (assigned != 0)
                Stop($"Check {Job(job)} gearset #{assigned} and its main hand, or change the assignment in Settings.");
            else
                Stop($"Equip {Job(job)} or assign a valid {Job(job)} gearset in Settings.");
            return false;
        }
        if (m->EquipGearset(id, 0) != 0)
        { Stop($"Cannot equip {Job(job)} gearset #{id+1}. Check the set or equip it manually and restart."); return false; }
        equipJob = job;
        waitForGear = now + 6000;
        Status($"Equipping {Job(job)} · Gearset #{id+1}");
        return false;
    }

    private unsafe bool Window(string id)
    {
        var a = gui!.GetAddonByName<AtkUnitBase>(id);
        return a != null && a->IsReady && a->IsVisible;
    }
    private string bellHint="";
    private long bellAt;
    private bool LocateBell()
    {
        if (objects?.LocalPlayer==null || data==null) return false;
        if(Environment.TickCount64<bellAt) return bellHint.Length>0;
        bellAt=Environment.TickCount64+1800;
        bellHint="";
        var name=data.GetExcelSheet<EObjName>().GetRowOrDefault(2000401)?.Singular.ExtractText();
        if (string.IsNullOrWhiteSpace(name)) return false;
        var eye=objects.LocalPlayer.Position;
        var bell=objects.Where(x=>x is {IsTargetable:true} && x.ObjectKind==ObjectKind.EventObj &&
            string.Equals(x.Name.TextValue,name,StringComparison.OrdinalIgnoreCase))
            .MinBy(x=>Vector3.DistanceSquared(eye,x.Position));
        if (bell==null) return false;
        var distance=Vector3.Distance(eye,bell.Position);
        bellHint=$"Nearest summoning bell · {distance:N1} yalms";
        return true;
    }
    private static unsafe bool ValidRetainer()
    {
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady || rm->LastSelectedRetainerId == 0 || rm->RetainerObjectId is 0 or 0xE0000000) return false;
        var active = rm->GetActiveRetainer();
        if (active == null || !active->Available || active->RetainerId != rm->LastSelectedRetainerId) return false;
        int count = 0;
        for (int i = 0; i < 7; i++)
        {
            var c = Container((IType)((int)IType.RetainerPage1+i));
            if (c == null) return false;
            for (int k = 0; k < c->Size; k++) if (c->Items[k].ItemId != 0) count++;
        }
        return count == active->ItemCount;
    }
    private unsafe bool RetainerReady(long now)
    {
        if (!condition![ConditionFlag.OccupiedSummoningBell] || !(Window("InventoryRetainer") || Window("InventoryRetainerLarge")) || !ValidRetainer())
        { retainer = 0; return false; }
        ulong id = RetainerManager.Instance()->LastSelectedRetainerId;
        if (retainer != id) { retainer = id; retainerAt = now + 1500; }
        return now >= retainerAt;
    }
    internal static bool SafeQuantity(int count, int shortfall, int keep, int sourceHeld) =>
        count > 0 && count <= shortfall && sourceHeld - count >= keep;
    private unsafe bool Withdraw(Journal j, Need n, long now, bool highOnly=false)
    {
        if (n.Route == Route.Armoury)
        { Stop("Move armoury equipment manually. Check gearsets and materia first."); return true; }
        if (ActiveLeves?.Request.Storage==false || !j.AutoStorage || (n.Route is not (Route.Saddlebag or Route.Retainer or Route.Auto))) return false;
        bool saddle = Window("InventoryBuddy") && n.Route != Route.Retainer;
        bool held = condition![ConditionFlag.OccupiedSummoningBell] && n.Route != Route.Saddlebag;
        bool bell = held && RetainerReady(now);
        if(ActiveLeves!=null && !stock.Space(j.Reserve))
        { Stop("No space above the inventory reserve for storage retrieval.",fault:Fault.Capacity);return true; }
        if (!bell && !saddle)
        {
            if(n.Route==Route.Saddlebag && ActiveLeves!=null && saddleChecked.Contains(n.Item))
            { Stop("The selected saddlebag item is unavailable. Check its quality and quantity.",fault:Fault.MissingMaterials);return true; }
            if(!held && n.Route==Route.Saddlebag && ActiveLeves!=null && j.OpenLeveSaddle && OpenSaddle(now))return true;
            if (!held && n.Route==Route.Retainer && !condition[ConditionFlag.OccupiedInEvent] && !condition[ConditionFlag.Occupied] && !condition[ConditionFlag.Casting])
            {
                if (LocateBell()) Status(bellHint+" · Open your retainer’s inventory.");
                else if (j.AutoInn && !AtInn && Loaded("Lifestream")) Travel(j.Inn,now);
                else Status("Open a nearby bell and select your retainer.");
                if(!traveling) lease.Release();
                return true;
            }
            if (held || n.Route is Route.Retainer or Route.Saddlebag)
            { Status($"Open {n.Route} storage for {catalog.Name(n.Item)} × {n.Short}."); return true; }
            return false;
        }
        if(!MayTransfer()){Status("Waiting for the current interaction to finish.");return true;}
        int total = 0;
        var stacks = new List<Slot>();
        for (int p = 0; p < (bell ? 7 : 4); p++)
        {
            IType type = bell ? (IType)((int)IType.RetainerPage1+p) : p < 2 ? (IType)((int)IType.SaddleBag1+p) : (IType)((int)IType.PremiumSaddleBag1+p-2);
            var source = Container(type);
            if (source == null) continue;
            for (ushort k=0;k<source->Size;k++)
            {
                var x = source->Items[k];
                if (x.ItemId != n.Item || x.Quantity < 1 || x.IsSymbolic || (x.Flags & ~Flags.HighQuality) != 0 ||
                    x.GlamourId != 0 || x.SpiritbondOrCollectability != 0 || x.Materia.ContainsAnyExcept((ushort)0)) continue;
                bool high=(x.Flags & Flags.HighQuality)!=0;
                if(highOnly && !high || high && ActiveLeves?.Request.PreserveHq==true)continue;
                total += x.Quantity; stacks.Add(new(type,k,n.Item,x.Quantity));
            }
        }
        if (total==0 && OwnSaddle)
        {
            saddleChecked.Add(n.Item);
            return CloseSaddle();
        }
        if (total == 0) { Status($"No suitable {catalog.Name(n.Item)} in open storage. Check another source."); return true; }
        var policy = j.Sources.GetValueOrDefault(n.Item);
        var from = stacks.Where(x=> SafeQuantity(x.Count, n.Short, policy?.Keep ?? 0,total)).OrderByDescending(x=>x.Count).FirstOrDefault();
        if (from.Item == 0 || policy?.Protected == true)
        { Stop($"Split a stack of {n.Short} or fewer in storage. Check the reserve."); return true; }
        if (data!.GetExcelSheet<Item>().GetRowOrDefault(n.Item)?.EquipSlotCategory.RowId != 0 || n.Item <= 19)
        { Stop("Withdraw crystals and gear manually."); return true; }
        for (int p=0;p<4;p++)
        {
            var to = Container((IType)p);
            if (to == null) break;
            for (ushort k=0;k<to->Size;k++)
            {
                if (to->Items[k].ItemId != 0 || to->Items[k].IsSymbolic) continue;
                moving = new(from,new((IType)p,k,0,0),stock.Count(n.Item),now,bell?retainer:0);
                if (InventoryManager.Instance()->MoveItemSlot(from.Type,from.Index,(IType)p,k,true)!=0)
                { moving = null; Stop("Transfer declined. Check the open storage."); }
                else Status("Verifying transfer of " + catalog.Name(n.Item));
                return true;
            }
        }
        Stop("A free inventory slot is required.");
        return true;
    }
    private unsafe void VerifyMove(Transfer move, long now)
    {
        if (move.Source.Type >= IType.RetainerPage1 && (!RetainerReady(now) || RetainerManager.Instance()->LastSelectedRetainerId != move.Owner))
        { if (now - move.At > 5000) Stop("Retainer changed during transfer. Recheck inventory."); return; }
        var a = Container(move.Source.Type);
        var b = Container(move.Destination.Type);
        if (a != null && b != null && move.Source.Index < a->Size && move.Destination.Index < b->Size &&
            move.Verified(stock.Count(move.Source.Item), a->Items[move.Source.Index].ItemId,
                b->Items[move.Destination.Index].ItemId, b->Items[move.Destination.Index].Quantity))
        {
            session!.Retrieved += move.Source.Count;
            stockHintExpiry=0;
            moving = null; progressAt = now; Changed(); return;
        }
        if (now - move.At > 5000) Stop("Transfer unconfirmed. Inspect storage before restarting.");
    }
}

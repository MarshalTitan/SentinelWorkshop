using System.Text;
using PlayerAttribute = Dalamud.Game.Player.PlayerAttribute;
using Dalamud.Game.Player;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using GeneralAction = Lumina.Excel.Sheets.Action;
using GameInventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager;
using RecipeNote = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;

namespace SentinelWorkshop;

internal sealed partial class CraftEngine
{
    // Canonical CraftAction and Action keys consumed by Raphael's simulator.
    internal static readonly (uint Key, string Name)[] SkillNames =
    [
        (100001,"Basic Synthesis"),(100203,"Careful Synthesis"),(100403,"Groundwork"),
        (100427,"Prudent Synthesis"),(100379,"Muscle Memory"),(100323,"Delicate Synthesis"),
        (100002,"Basic Touch"),(100004,"Standard Touch"),(100411,"Advanced Touch"),
        (100299,"Preparatory Touch"),(100227,"Prudent Touch"),(100435,"Trained Finesse"),
        (100387,"Reflect"),(100443,"Refined Touch"),(100339,"Byregot's Blessing"),
        (100283,"Trained Eye"),(100003,"Master's Mend"),(100467,"Immaculate Mend"),
        (4574,"Manipulation"),(100475,"Trained Perfection"),(4631,"Waste Not"),(4639,"Waste Not II"),
        (19297,"Veneration"),(19004,"Innovation"),(260,"Great Strides"),(100010,"Observe")
    ];
    private sealed record Skill(uint Id, string Name, ushort Icon, byte Level, uint Unlock);
    private readonly Dictionary<int,Dictionary<uint,Skill>> mappings = [];
    private Dictionary<uint,Skill> JobActions(int job)
    {
        if (mappings.TryGetValue(job,out var existing)) return existing;
        var actions = new Dictionary<uint,Skill>();
        var craft = data.GetExcelSheet<CraftAction>();
        var common = data.GetExcelSheet<GeneralAction>();
        foreach (var (key,_) in SkillNames)
        {
            if (key >= 100000)
            {
                if (craft.GetRowOrDefault(key) is not { } root) continue;
                var id = job switch
                {
                    8 => root.CRP.RowId, 9 => root.BSM.RowId, 10 => root.ARM.RowId, 11 => root.GSM.RowId,
                    12 => root.LTW.RowId, 13 => root.WVR.RowId, 14 => root.ALC.RowId, 15 => root.CUL.RowId,
                    _ => 0u
                };
                if (id == 0 || craft.GetRowOrDefault(id) is not { } row || row.ClassJob.RowId != job
                    || row.Specialist || row.Name.ExtractText() != root.Name.ExtractText()) continue;
                actions[key] = new(id,row.Name.ExtractText(),row.Icon,row.ClassJobLevel,row.QuestRequirement.RowId);
            }
            else
            {
                if (common.GetRowOrDefault(key) is not { } root) continue;
                for (uint i = key; i < key + 8; ++i)
                {
                    if (common.GetRowOrDefault(i) is not { } row || row.ClassJob.RowId != job
                        || row.Name.ExtractText() != root.Name.ExtractText()) continue;
                    actions[key] = new(i,row.Name.ExtractText(),row.Icon,row.ClassJobLevel,row.UnlockLink.RowId);
                    break;
                }
            }
        }
        return mappings[job] = actions;
    }

    private static unsafe int Number(AtkTextNode* node)
    {
        if (node == null) return -1;
        string text = node->NodeText.ToString();
        if (text.Length is < 1 or > 24) return -1;
        int value = -1;
        foreach (var ch in text)
        {
            if (char.IsAsciiDigit(ch)) value = checked(Math.Max(value, 0)*10 + ch-'0');
            else if (ch is not (',' or '.' or ' ' or '\u00a0' or '\u202f' or '\u2009')) return -1;
        }
        return value;
    }

    internal static (int Progress, int Quality) BaseIncreases(int skill, int control, int level, int recipeLevel,
        int pDiv, int qDiv, int pMod, int qMod)
    {
        if (skill <= 0 || control <= 0 || pDiv <= 0 || qDiv <= 0) throw new InvalidDataException();
        var progress = skill * 10f / pDiv + 2f;
        var quality = control * 10f / qDiv + 35f;
        if (level <= recipeLevel)
        {
            progress = progress * pMod / 100f;
            quality = quality * qMod / 100f;
        }
        return ((int)progress,(int)quality);
    }

    private static unsafe string Gear(GameInventory* manager, out bool specialist)
    {
        var gear = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (gear == null || !gear->IsLoaded || gear->Size != 14 || gear->Items == null)
            throw new InvalidOperationException("Waiting for equipped gear.");
        specialist = false;
        var identity = new StringBuilder();
        for (int i = 0; i < 14; ++i)
        {
            var slot = gear->GetInventorySlot(i);
            if (slot == null) throw new InvalidDataException();
            var item = slot->GetItemId();
            if (item == 0) continue;
            if (i == 13) specialist = true;
            if (i != 13 && slot->Condition == 0) throw new InvalidOperationException("Repair broken gear first.");
            identity.Append(i).Append(':').Append(item);
            for (int m=0; m<5; ++m)
                identity.Append('/').Append(slot->Materia[m]).Append('.').Append(slot->MateriaGrades[m]);
            identity.Append(';');
        }
        return identity.ToString();
    }

    private string materials = "";
    // Match the coordinator's four-bag count, including HQ and rated outputs exactly once.
    private static unsafe int Count(GameInventory* inv, uint item)
    {
        int count=0;
        for (int page=0;page<4;page++)
        {
            var bag=inv->GetInventoryContainer((InventoryType)page);
            if (bag==null || !bag->IsLoaded || bag->Type!=(InventoryType)page || bag->Size!=35 || bag->Items==null)
                throw new InvalidOperationException("Output inventory is not ready.");
            for (int i=0;i<bag->Size;i++)
            {
                var slot=bag->Items[i];
                if(slot.IsSymbolic)throw new InvalidOperationException("Output inventory is changing.");
                if(slot.ItemId==item && slot.Quantity>0)count=checked(count+slot.Quantity);
            }
        }
        return count;
    }

    internal static bool VerifiedInn(uint territory, uint? intendedUse) =>
        intendedUse == 2 && territory is 177 or 178 or 179 or 429 or 629 or 843 or 990 or 1205;

    private bool Inn() => client.IsLoggedIn && !client.IsPvP && player.IsLoaded && objects.LocalPlayer is {IsDead:false}
        && !player.IsLevelSynced && VerifiedInn(client.TerritoryType,data.GetExcelSheet<TerritoryType>()
            .GetRowOrDefault(client.TerritoryType)?.TerritoryIntendedUse.RowId);

    private static unsafe void SelectOne(AddonRecipeNote* window, int index, bool hq)
    {
        AtkValue* args = stackalloc AtkValue[3];
        new Span<AtkValue>(args,3).Clear();
        args[0].SetInt(6);
        args[1].SetUInt((uint)index + (hq ? 65536u : 0u));
        args[2].SetInt(0);
        window->FireCallback(3,args,false);
    }

    internal static int DesiredHq(int mode, int required, int normal, int high)
    {
        if (mode is < 0 or > 2 || normal < 0 || high < 0 || required <= 0) return -1;
        int selected = mode switch { 0 => 0, 1 => Math.Max(0,required-normal), _ => Math.Min(required,high) };
        return selected <= high && required - selected <= normal ? selected : -1;
    }

    // Change at most one selector per poll and observe the result on a later
    // tick. These callbacks adjust the log UI only. Never write inventory data.
    internal IReadOnlyDictionary<uint,int>? ReservedHq, ReservedNq;
    private unsafe bool PrepareMaterials(AddonRecipeNote* window, RecipeNote.RecipeEntry* row,
        GameInventory* inv, int preference, out string identity, out int high)
    {
        identity = "";
        high = 0;
        var amounts = new StringBuilder();
        for (int i=0; i<6; ++i)
        {
            ref var slot = ref row->Ingredients[i];
            if (slot.ItemId == 0 || slot.Amount == 0) continue;
            int nq = inv->GetInventoryItemCount(slot.ItemId,false,false,false);
            int hq = inv->GetInventoryItemCount(slot.ItemId,true,false,false);
            int reserve=ReservedHq?.GetValueOrDefault(slot.ItemId)??0;
            nq=Math.Max(0,nq-(ReservedNq?.GetValueOrDefault(slot.ItemId)??0));
            if(reserve>0)hq=Math.Max(0,hq-reserve);
            int want = DesiredHq(preference,slot.Amount,nq,hq);
            if (want < 0 && preference == 0 && DesiredHq(CraftConfig.HqFirst,slot.Amount,nq,hq) >= 0)
                throw new InvalidOperationException($"HQ {slot.Name} available. Select Use HQ first on Dashboard and check the rotation’s Materials setting.");
            if (want < 0) throw new InvalidOperationException($"Insufficient ingredients for {slot.Name}. Check your bags.");
            if (slot.HQCount != want || slot.NQCount != slot.Amount - want)
            {
                SelectOne(window, i, slot.HQCount < want);
                return false;
            }
            high += slot.HQCount;
            amounts.Append(slot.ItemId).Append(':').Append(slot.HQCount).Append('/');
        }
        identity = amounts.ToString();
        return true;
    }

    internal static (int Target, int Minimum) Goal(int profile, int requested, bool hq, bool canHq,
        bool collectible, int full, int required, int minRating=0)
    {
        if (profile is < 0 or > 5 || requested is < 0 or > 65535 || full is < 0 or > 65535)
            throw new InvalidDataException();
        if (hq && (!canHq || full == 0)) throw new InvalidOperationException("This recipe cannot produce an HQ result.");
        if ((profile is 2 or 3) && !collectible) throw new InvalidOperationException("Select a collectable recipe.");
        if (profile == 3 && requested == 0) throw new InvalidOperationException("Enter a positive collectability target.");
        int minimum = Math.Max(required, hq ? full : profile == 3 ? requested * 10 : 0);
        if (minRating!=0)
        {
            if (!collectible || minRating is <0 or >65535) throw new InvalidOperationException("Invalid appraisal tier.");
            minimum=Math.Max(minimum,minRating*10);
        }
        if (minimum > full) throw new InvalidOperationException("Requested quality exceeds the recipe maximum.");
        var wanted = profile is 1 or 3 or 4 || !canHq && !collectible ? minimum : full;
        return (Math.Max(wanted,minimum), minimum);
    }

    private unsafe CraftInput Read(Recipe recipe, RecipeNote.RecipeEntry* selected, AddonRecipeNote* note,
        GameInventory* inv, int profile, int target, bool requireHq, string custom, string ingredients,int minRating=0)
    {
        var local = objects.LocalPlayer ?? throw new InvalidDataException();
        var job = (int)player.ClassJob.RowId;
        if (job != 8 + recipe.CraftType.RowId || job is <8 or >15) throw new InvalidOperationException("Equip the matching crafting job.");
        int crafting = player.GetAttribute(PlayerAttribute.Craftsmanship);
        int control = player.GetAttribute(PlayerAttribute.Control);
        int level = player.Level;
        if (recipe.IsExpert || recipe.MaxAdjustableJobLevel.RowId != 0)
            throw new InvalidOperationException("Expert or level-synced recipes need manual production.");
        if (recipe.ItemRequired.RowId != 0 || recipe.StatusRequired.RowId != 0)
            throw new InvalidOperationException("Special item or status restrictions require manual production.");
        var gear = Gear(inv, out bool specialist);
        if (recipe.IsSpecializationRequired && !specialist)
            throw new InvalidOperationException("This recipe needs a specialist soul crystal.");
        var table = recipe.RecipeLevelTable.Value;
        if (level < table.ClassJobLevel || crafting < recipe.RequiredCraftsmanship || control < recipe.RequiredControl)
            throw new InvalidOperationException("The current job, level or gear does not meet the recipe requirements.");
        var (p,q) = BaseIncreases(crafting,control,level,table.ClassJobLevel,table.ProgressDivider,table.QualityDivider,
            table.ProgressModifier,table.QualityModifier);
        int max = checked((int)(table.Quality * recipe.QualityFactor / 100));
        int dur = table.Durability * recipe.DurabilityFactor / 100;
        int progress = table.Difficulty * recipe.DifficultyFactor / 100;
        if (progress <= 0 || progress > 65535 || dur <= 0 || max > 65535
            || selected->ItemId != recipe.ItemResult.RowId || selected->Difficulty != progress
            || selected->Quality != max || selected->Durability != dur)
            throw new InvalidOperationException("Crafting Log and recipe data disagree.");
        var initial = selected->MaterialQualityFactor == 0 ? 0 : Number(note->SelectedRecipeStartingQuality);
        if (initial < 0 || initial > max)
            throw new InvalidOperationException("Cannot verify initial quality. Check the Crafting Log.");
        var goals = Goal(profile,target,requireHq,recipe.CanHq,(recipe.ItemResult.Value.AlwaysCollectable || recipe.ItemResult.Value.IsCollectable && recipe.CollectableMetadata.RowId != 65535),max,checked((int)recipe.RequiredQuality),minRating);
        var ui = UIState.Instance();
        if (ui == null) throw new InvalidDataException();
        var allowed = new List<uint>();
        foreach (var (key,a) in JobActions(job))
        {
            if (a.Level > level || key == 100283 && level < table.ClassJobLevel + 10) continue;
            if (a.Unlock != 0 && !ui->IsUnlockLinkUnlockedOrQuestCompleted(a.Unlock)) continue;
            allowed.Add(key);
        }
        if (!allowed.Contains(100001)) throw new InvalidOperationException("No verified synthesis actions for the equipped job.");
        var effects = "";
        var food = false;
        var med = false;
        foreach (var s in local.StatusList)
        {
            if (s.StatusId is not (48 or 49 or 356 or 357)) continue;
            effects += $" {s.StatusId}:{s.Param}";
            food |= s.StatusId == 48;
            med |= s.StatusId == 49;
        }
        stats = $"Lv. {level}   Craftsmanship {crafting}   Control {control}   CP {local.CurrentCp}/{local.MaxCp}\n"
            + $"Manipulation {(allowed.Contains(4574) ? "yes" : "no")}   Specialist {(specialist ? "yes" : "no")}   Food {(food ? "yes" : "no")}   Medicine {(med ? "yes" : "no")}";
        var picks = new List<string>();
        foreach (ref var part in selected->Ingredients)
            if (part.Amount > 0 && part.ItemId != 0)
                picks.Add($"{part.Name} × {part.NQCount+part.HQCount}/{part.Amount}" + (part.HQCount>0?$" ({part.HQCount} HQ)":""));
        materials = "Selected materials   " + string.Join("  ·  ",picks);
        // Cache is plugin-instance local. A client restart or plugin update
        // always drops it. Include gear, materia, buffs, ingredient and level data.
        return new(recipe.RowId,job,table.ClassJobLevel,crafting,control,(int)local.CurrentCp,level,progress,max,dur,p,q,
            initial,goals.Target,goals.Minimum,string.Join(",",allowed),custom,
            $"{gear}|{local.MaxCp}|{effects}|{ingredients}|{recipe.PatchNumber}|{recipe.RecipeLevelTable.RowId}|{SolverWorker.Digest}");
    }
}

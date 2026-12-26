using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using RecipeNote = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;
using Action = System.Action;

namespace SentinelWorkshop;

internal enum CraftResult { Running, Completed, Paused, Failed }

internal sealed partial class CraftEngine : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly IDataManager data;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly ICondition conditions;
    private readonly CraftConfig config;
    private readonly Action save;
    private readonly ITextureProvider? textures;
    private readonly IGameGui? gui;
    private readonly string directory;
    private readonly Dictionary<CraftInput,CraftPrediction> cache = [];
    private Task<CraftPrediction>? pending;
    private CancellationTokenSource? source;
    private CraftInput? key, stable;
    private CraftPrediction? forecast;
    private string stats = "", preferred = "", rotationName = "";
    private int before, attempted, profile, target, preference;
    private bool hq, active, sent, disposed, allowAutoFallback, triedFallback;
    private ushort? synthesisWindow, reusedLog;
    private string expectedName = "";
    private uint rowId, item, zone;
    private long until;
    private readonly ulong owner;

    internal CraftEngine(IDalamudPluginInterface pi, IDataManager data, IClientState client, IPlayerState player,
        IObjectTable objects, ICondition conditions, CraftConfig config, Action save, ITextureProvider? textures = null, IGameGui? gui = null)
    {
        this.pi = pi;
        this.data = data;
        this.client = client;
        this.player = player;
        this.objects = objects;
        this.conditions = conditions;
        this.config = config;
        this.save = save;
        this.textures = textures;
        this.gui = gui;
        directory = pi.AssemblyLocation.DirectoryName ?? throw new InvalidDataException();
        owner = player.ContentId;
        config.Rotations ??= [];
    }

    internal string Status { get; private set; } = "Ready. Raphael will solve on demand.";
    internal int? PredictedQuality => forecast?.Normal;
    internal int? MinimumQuality => forecast?.Floor;
    internal bool BelowTarget => forecast!=null && key!=null && forecast.Floor<key.Target;
    internal int? SelectedHq { get; private set; }
    internal string IngredientPolicy => Materials[Math.Clamp(preference,0,Materials.Length-1)];
    internal int MaxQuality => key?.Quality ?? 0;
    internal string Rotation => rotationName;
    internal bool Busy => active;
    internal bool Synthesizing => sent;
    internal SynthesisFrame? Observed { get; private set; }

    internal void Stop()
    {
        Observed=null;
        if (source != null)
        {
            source.Cancel();
            source.Dispose();
            source = null;
        }
        pending = null;
        if (active) Status = sent ? "Stopped. Finish the active craft manually." : "Stopped.";
        active = sent = false;
        synthesisWindow = reusedLog = null;
        attempted = 0;
        SelectedHq = null;
        expectedName = "";
        preview = false;
        rowId = 0;
        stable = null;
    }

    public void Dispose() { disposed = true; Stop(); cache.Clear(); }

    private CraftResult Pause(string reason, bool failed = false)
    {
        var ongoing = sent;
        Stop();
        Status = reason + (ongoing ? " Check the synthesis and inventory before restarting." : "");
        return failed ? CraftResult.Failed : CraftResult.Paused;
    }

    private CraftResult Wait(string message) { Status = message; return CraftResult.Running; }

    internal static CraftRotation? Choose(CraftConfig cfg, uint id, int job, int level, int durability,
        int difficulty, bool intermediate, string assigned)
    {
        if (!string.IsNullOrWhiteSpace(assigned))
            return Named(cfg,assigned) ?? throw new InvalidOperationException("The assigned rotation is missing or ambiguous.");
        return cfg.Rotations.Where(x => x.Matches(id,job,level,durability,difficulty,intermediate))
            .OrderByDescending(x => x.Recipe != 0)
            .ThenByDescending(x => (x.Job != 0 ? 1:0)+(x.Stage != 0 ? 1:0)+(x.Level != 0 ? 1:0)
                +(x.Difficulty != 0 ? 1:0)+(x.Durability != 0 ? 1:0)).FirstOrDefault();
    }

    internal static CraftRotation? Named(CraftConfig cfg, string name)
    {
        var matches = cfg.Rotations.Where(x => x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string Custom(CraftRotation? selection)
    {
        if (selection == null) return "";
        if (selection.Actions == null || selection.Actions.Count is <1 or >80
            || selection.Actions.Any(id => !SkillNames.Any(x => x.Key == id)))
            throw new InvalidOperationException("The assigned rotation is empty or contains unsupported actions.");
        return string.Join(",",selection.Actions);
    }

    private void StartSolve(CraftInput input)
    {
        key = input;
        forecast = null;
        if (cache.TryGetValue(input,out forecast)) return;
        source = new CancellationTokenSource();
        var token = source.Token;
        var folder = directory;
        int limit = config.SolverTimeout;
        pending = Task.Run(() => SolverWorker.Run(folder,input,limit,token),token);
        _ = pending.ContinueWith(t => { _ = t.Exception; },CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
    }

    private void FinishSolve()
    {
        if (pending == null || key == null || !pending.IsCompleted) return;
        var task = pending;
        pending = null;
        source?.Dispose();
        source = null;
        forecast = task.GetAwaiter().GetResult();
        if (cache.Count >= 64) cache.Remove(cache.Keys.First());
        cache[key] = forecast;
    }

    private bool Fallback(string issue)
    {
        if (preferred.Length != 0 && allowAutoFallback && !triedFallback)
        {
            allowAutoFallback = false;
            preferred = "";
            rotationName = "Raphael after custom rejection";
        }
        else if (preferred.Length == 0 && !triedFallback && !string.IsNullOrWhiteSpace(config.Fallback)
            && Named(config,config.Fallback) is { } fallback)
        {
            triedFallback = true;
            preferred = Custom(fallback);
            rotationName = fallback.Name + " (fallback)";
        }
        else return false;
        warning = issue;
        if (key == null) return false;
        StartSolve(key with {Custom = preferred});
        return true;
    }

    private unsafe CraftResult Begin(Recipe row, bool intermediate, string custom, bool requireHq, int mode, int requested, long now, bool repeat)
    {
        if (gui == null || gui.GetAddonByName("Synthesis").IsVisible || gui.GetAddonByName("SynthesisSimple").IsVisible)
            return Pause("Finish the existing synthesis first.");
        var agent = AgentRecipeNote.Instance();
        var returned = repeat ? CompletedLog(row.RowId) : null;
        if (repeat && (returned == null || item != row.ItemResult.RowId))
            return Pause("The completed recipe changed. Review the Crafting Log.");
        if (agent == null || !repeat && agent->ActiveCraftRecipeId != 0) return Pause("The Crafting Log is busy.");
        var index = row.RecipeLevelTable.Value;
        var rotation = Choose(config,row.RowId,8+(int)row.CraftType.RowId,index.ClassJobLevel,
            index.Durability*row.DurabilityFactor/100,index.Difficulty*row.DifficultyFactor/100,intermediate,custom);
        if (mode == 5 && rotation == null) return Pause("Assign a custom rotation to this order or recipe.");
        if (pi.InstalledPlugins.Any(x => x.IsLoaded && x.InternalName == "Artisan"))
            return Pause("Disable Artisan before automatic crafting to prevent competing actions.");
        if (player.ClassJob.RowId != row.CraftType.RowId+8) return Pause("Equip the correct crafting job.");
        if (row.IsExpert || row.MaxAdjustableJobLevel.RowId != 0) return Pause("Expert and scaling recipes need manual production.");
        Stop();
        forecast = null;
        warning = stats = materials = "";
        key = null;
        triedFallback = false;
        preferred = Custom(rotation);
        rotationName = rotation?.Name ?? "Raphael";
        preference = config.MaterialsFor(rotation,intermediate);
        SelectedHq = null;
        forecast = null;
        key = null;
        allowAutoFallback = config.AllowRaphaelFallback;
        rowId = row.RowId;
        zone = client.TerritoryType;
        item = row.ItemResult.RowId;
        expectedName = row.ItemResult.Value.Name.ExtractText().Trim();
        profile = mode;
        target = requested;
        hq = requireHq;
        active = true;
        until = now+20000;
        // Only the window is reused. All ingredient choices, solver inputs,
        // inventory baselines and step counters belong to this synthesis.
        if (returned != null)
        {
            reusedLog = returned->Id;
            return Wait("Preparing the next craft in the open Crafting Log.");
        }
        agent->OpenRecipeByRecipeId(rowId);
        return Wait("Opening Crafting Log.");
    }

    internal unsafe CraftResult Tick(uint recipeId, bool intermediate, string rotationName, bool requireHq, int profile = 0, int target = 0, int minRating=0, bool repeat=false)
    {
        try
        {
            long now = Environment.TickCount64;
            if (disposed || gui == null || owner == 0 || player.ContentId != owner || !Inn() || active && client.TerritoryType != zone)
                return Pause("Verify character and inn room before crafting.");
            if (recipeId is 0 or >65535 || data.GetExcelSheet<Recipe>().GetRowOrDefault(recipeId) is not { } recipe
                || recipe.ItemResult.RowId == 0 || recipe.AmountResult == 0)
                return Pause("No valid recipe selected.");
            if (gui.GetAddonByName("SelectYesno").IsVisible || gui.GetAddonByName("ContentsFinderConfirm").IsVisible)
                return Pause("A confirmation requires your attention.");
            var inv = InventoryManager.Instance();
            if (inv == null) return Pause("Inventory is unavailable.");
            if (!active) return Begin(recipe,intermediate,rotationName,requireHq,profile,target,now,repeat);
            if (recipeId != rowId || recipe.ItemResult.RowId != item || player.ClassJob.RowId != recipe.CraftType.RowId+8)
                return Pause("The active order or crafting job changed.");
            if (sent) return Advance(recipe,inv,now);
            if (gui.GetAddonByName("Synthesis").IsVisible || gui.GetAddonByName("SynthesisSimple").IsVisible)
                return Pause("A different synthesis started while preparing the recipe.");
            if (pending != null)
            {
                if (!pending.IsCompleted) return Wait(preferred.Length == 0 ? "Raphael is solving off-thread…" : "Validating custom rotation…");
                try { FinishSolve(); }
                catch (Exception e) when (e is InvalidOperationException or TimeoutException)
                {
                    if (!Fallback(e.Message)) throw;
                    return Wait("Trying approved fallback.");
                }
                until = now+10000;
            }
            if (now > until) return Pause("Crafting Log did not become ready. Verify ingredients and recipe access.");
            var window = gui.GetAddonByName<AddonRecipeNote>("RecipeNote");
            var book = RecipeNote.Instance();
            if (book == null || book->RecipeList == null || !book->IsRecipeListReady ||
                window == null || !window->IsVisible || !window->IsReady)
                return Wait("Waiting for the Crafting Log.");
            var row = book->RecipeList->SelectedRecipe;
            if (row == null || row->RecipeId != rowId || row->ItemId != item)
                return Wait("Waiting for the exact recipe.");
            if (reusedLog is {} expected)
            {
                var agent = AgentRecipeNote.Instance();
                if (expected != window->Id || agent == null ||
                    agent->ActiveCraftRecipeId != 0 && agent->ActiveCraftRecipeId != rowId)
                    return Pause("The Crafting Log changed between crafts.");
                if (conditions[ConditionFlag.ExecutingCraftingAction] ||
                    conditions[ConditionFlag.Crafting] && !conditions[ConditionFlag.PreparingToCraft])
                    return Wait("Waiting for the previous synthesis to settle.");
            }
            if (!PrepareMaterials(window,row,inv,preference,out var amounts,out int selectedHq))
            {
                SelectedHq=null;
                stable=null;
                return Wait("Selecting approved materials.");
            }
            SelectedHq=selectedHq;
            var latest = Read(recipe,row,window,inv,this.profile,this.target,hq,preferred,amounts,minRating);
            if (stable != latest)
            {
                stable = latest;
                return Wait("Checking crafting conditions.");
            }
            if (latest != key)
            {
                StartSolve(latest);
                return Wait("Validating rotation against current gear and materials.");
            }
            if (forecast == null) return Pause("No validated rotation available.");
            if (!forecast.MeetsMinimum(latest))
            {
                var issue = $"Minimum predicted quality {forecast.Floor} falls short of {latest.Minimum}.";
                if (Fallback(issue)) return Wait("Trying approved fallback.");
                return Pause(issue);
            }
            if (window->SynthesizeButton == null || !window->SynthesizeButton->IsEnabled)
                return Wait("Waiting for Synthesize to become available.");
            if (inv->GetEmptySlotsInBag() < 1) return Pause("Insufficient inventory space for a synthesis.");
            if (pi.InstalledPlugins.Any(x => x.IsLoaded && x.InternalName == "Artisan")) return Pause("Artisan became active.");
            before = Count(inv,item);
            attempted = 0;
            sent = true;
            synthesisWindow = null;
            until = now+15000;
            AtkValue arg = default;
            arg.SetInt(8);
            window->FireCallback(1,&arg,true);
            return Wait("Waiting for synthesis confirmation.");
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            return Pause(ex.Message);
        }
        catch { return Pause("Unable to verify recipe, action or solver data."); }
    }
}

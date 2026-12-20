using Dalamud.Plugin;
using Dalamud.Plugin.Services;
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
    private int progress, before, attempted, profile, target, preference;
    private bool hq, active, sent, starting, disposed, sawWindow, allowAutoFallback, triedFallback;
    private uint rowId, item, zone;
    private long until;
    private readonly ulong owner;

    internal CraftEngine(IDalamudPluginInterface pi, IDataManager data, IClientState client, IPlayerState player,
        IObjectTable objects, CraftConfig config, Action save, ITextureProvider? textures = null, IGameGui? gui = null)
    {
        this.pi = pi;
        this.data = data;
        this.client = client;
        this.player = player;
        this.objects = objects;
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
    internal int MaxQuality => key?.Quality ?? 0;
    internal string Rotation => rotationName;
    internal bool Busy => active;
    internal bool Synthesizing => sent;

    internal void Stop()
    {
        if (source != null)
        {
            source.Cancel();
            source.Dispose();
            source = null;
        }
        pending = null;
        if (active) Status = sent ? "Stopped. Finish the active craft manually." : "Stopped.";
        active = sent = starting = false;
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

    private unsafe CraftResult Begin(Recipe row, bool intermediate, string custom, bool requireHq, int mode, int requested, long now)
    {
        if (gui == null || gui.GetAddonByName("Synthesis").IsVisible || gui.GetAddonByName("SynthesisSimple").IsVisible)
            return Pause("Finish the existing synthesis first.");
        var agent = AgentRecipeNote.Instance();
        if (agent == null || agent->ActiveCraftRecipeId != 0) return Pause("The Crafting Log is busy.");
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
        preference = rotation is { Ingredients: >0 } ? rotation.Ingredients-1 : config.Ingredients;
        allowAutoFallback = config.AllowRaphaelFallback;
        rowId = row.RowId;
        zone = client.TerritoryType;
        item = row.ItemResult.RowId;
        profile = mode;
        target = requested;
        hq = requireHq;
        active = true;
        until = now+20000;
        agent->OpenRecipeByRecipeId(rowId);
        return Wait("Opening Crafting Log.");
    }

    internal unsafe CraftResult Tick(uint recipeId, bool intermediate, string rotationName, bool requireHq, int profile = 0, int target = 0, int minRating=0)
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
            if (!active) return Begin(recipe,intermediate,rotationName,requireHq,profile,target,now);
            if (recipeId != rowId || recipe.ItemResult.RowId != item || player.ClassJob.RowId != recipe.CraftType.RowId+8)
                return Pause("The active order or crafting job changed.");
            if (sent) return Advance(recipe,inv,now);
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
            if (!PrepareMaterials(window,row,inv,preference,out var amounts))
                return Wait("Selecting approved materials.");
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
            if (forecast.Floor < latest.Minimum)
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
            progress = attempted = 0;
            starting = sent = true;
            sawWindow = false;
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

    private static unsafe int StepValue(AddonSynthesis* addon, int i, AtkTextNode* text)
    {
        if (addon->AtkValues != null && i < addon->AtkValuesCount)
        {
            var field = addon->AtkValues[i];
            if (field.Type is AtkValueType.Int or AtkValueType.UInt && field.Int is >=0 and <=65535)
                return field.Int;
        }
        return Number(text);
    }

    // RecipeNote can appear several frames after the inventory confirms the result.
    internal unsafe void CloseCompletedLog(uint completedRecipe)
    {
        if (active || gui==null || !Inn() || client.TerritoryType!=zone || owner!=player.ContentId ||
            gui.GetAddonByName("Synthesis").IsVisible || gui.GetAddonByName("SynthesisSimple").IsVisible ||
            gui.GetAddonByName("SelectYesno").IsVisible) return;
        var agent=AgentRecipeNote.Instance();
        var book=RecipeNote.Instance();
        if (agent==null || agent->ActiveCraftRecipeId!=0 || book==null || book->RecipeList==null ||
            !book->IsRecipeListReady || book->RecipeList->SelectedRecipe==null ||
            book->RecipeList->SelectedRecipe->RecipeId!=completedRecipe) return;
        var log=gui.GetAddonByName<AddonRecipeNote>("RecipeNote");
        if (log!=null && log->IsReady && log->IsVisible) log->Close(true);
    }

    private unsafe CraftResult Advance(Recipe recipe, InventoryManager* inv, long now)
    {
        var addon = gui!.GetAddonByName<AddonSynthesis>("Synthesis");
        var agent = AgentRecipeNote.Instance();
        if (key == null || forecast == null || agent == null) return Pause("Lost the validated rotation.");
        if (agent->ActiveCraftRecipeId != 0 && agent->ActiveCraftRecipeId != rowId)
            return Pause("Another synthesis took control.");
        if (addon == null || !addon->IsVisible || !addon->IsReady)
        {
            if (sawWindow && attempted == forecast.Steps.Length && agent->ActiveCraftRecipeId == 0
                && Count(inv,item) >= before + recipe.AmountResult)
            {
                var log = gui.GetAddonByName<AddonRecipeNote>("RecipeNote");
                if (log != null && log->IsReady && log->IsVisible) log->Close(true);
                Stop();
                Status = "Output verified in inventory.";
                return CraftResult.Completed;
            }
            if (now > until) return Pause("Synthesis or resulting inventory change was not confirmed.",sawWindow);
            return Wait(starting ? "Waiting for synthesis." : "Checking synthesis outcome.");
        }
        if (now > until) return Pause("The synthesis step did not advance. Workshop will not repeat an uncertain action.");
        if (agent->ActiveCraftRecipeId != rowId) return Wait("Checking active recipe.");
        int step = StepValue(addon,15,addon->StepNumber);
        if (step <= 0 || Number(addon->MaxProgress) != key.Progress || Number(addon->MaxQuality) != key.Quality)
            return Wait("Verifying native synthesis values.");
        if (step > attempted+1) return Pause("Unexpected action. Finish this craft manually.");
        if (step <= attempted || attempted >= forecast.Steps.Length) return Wait("Waiting for the game to confirm the step.");
        var prior = attempted > 0 ? forecast.Steps[attempted-1] : new CraftStep(0,0,key.Durability,key.Cp);
        progress = StepValue(addon,5,addon->CurrentProgress);
        if (progress != prior.Progress || StepValue(addon,7,addon->CurrentDurability) != prior.Durability ||
            objects.LocalPlayer?.CurrentCp != prior.Cp || attempted == 0 && StepValue(addon,9,addon->CurrentQuality) != key.Initial)
            return Wait("Checking progress, durability and CP against the validated rotation.");
        var action = JobActions(key.Job)[forecast.Steps[attempted].Id];
        var type = action.Id >= 100000 ? ActionType.CraftAction : ActionType.Action;
        var actions = ActionManager.Instance();
        if (actions == null || actions->GetActionStatus(type,action.Id) != 0) return Wait($"Waiting for {action.Name}.");
        if (!actions->UseAction(type,action.Id)) return Pause($"Could not confirm {action.Name}.");
        starting = false;
        sawWindow = true;
        attempted++;
        until = now+15000;
        return Wait($"{action.Name} · {attempted}/{forecast.Steps.Length}");
    }
}

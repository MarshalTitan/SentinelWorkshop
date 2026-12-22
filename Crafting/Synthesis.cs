using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using RecipeNote = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;

namespace SentinelWorkshop;

// The Crafting Log can clear its agent's ID when normal synthesis takes over.
// Never use the log's selected row as evidence of a currently running synthesis.
internal readonly record struct SynthesisIdentity(uint Agent, uint Event, int Result, uint Crafting, uint Active)
{
    internal bool Conflicts(uint recipe, uint item) =>
        Agent != 0 && Agent != recipe || Event != 0 && Event != recipe ||
        Crafting != 0 && Crafting != recipe || Active != 0 && Active != recipe ||
        Result != 0 && Result != item;

    internal bool Missing => Agent == 0 && Event == 0 && Crafting == 0 && Active == 0;
}

internal enum StepCheck { Ready, WrongCraft, UnknownCraft, WrongLimits, Unconfirmed, Unexpected, Changed, Animation, Trial }

internal readonly record struct SynthesisFrame(
    SynthesisIdentity Identity, bool NameMatches, bool Trial, bool Idle,
    int Step, int Progress, int Durability, int Quality, int Cp,
    int MaxProgress, int MaxDurability, int MaxQuality)
{
    // Only called for the normal window opened after our own validated Synthesize request.
    internal StepCheck Check(CraftInput input, uint item, CraftStep[] steps, int attempted)
    {
        if (Trial) return StepCheck.Trial;
        if (Step > attempted + 1) return StepCheck.Unexpected;
        if (Step <= attempted || attempted >= steps.Length) return StepCheck.Unconfirmed;
        if (!Idle) return StepCheck.Animation;
        if (Identity.Conflicts(input.Recipe,item)) return StepCheck.WrongCraft;
        if (Identity.Missing && !NameMatches) return StepCheck.UnknownCraft;
        if (MaxProgress != input.Progress || MaxDurability != input.Durability || MaxQuality != input.Quality)
            return StepCheck.WrongLimits;
        var prior = attempted == 0 ? new CraftStep(0,0,input.Durability,input.Cp) : steps[attempted-1];
        // Trained Eye changes only CP and quality. Confirm the quality update
        // before releasing the next action, even if the step counter arrived first.
        if (attempted == 0 && Quality != input.Initial || prior.Id == 100283 && Quality != input.Quality)
            return StepCheck.Changed;
        return Progress == prior.Progress && Durability == prior.Durability && Cp == prior.Cp
            ? StepCheck.Ready : StepCheck.Changed;
    }

    // The addon's numeric values can still describe the previous action when
    // the visible counters advance. Use the counters as one coherent sample.
    // Only a bound craft can get here. Never override an unexpected action,
    // a conflicting recipe, a different CP cost or mismatched recipe limits.
    internal SynthesisFrame ConfirmDisplay(CraftInput input, uint item, CraftStep[] steps, int attempted,
        int step, int progress, int durability, int quality)
    {
        if (!Idle || Trial || attempted <= 0 || attempted >= steps.Length || Step > attempted + 1 ||
            step != attempted + 1 || quality < input.Initial || quality > input.Quality)
            return this;
        var prior = attempted == 1 ? new CraftStep(0,0,input.Durability,input.Cp) : steps[attempted-2];
        if (Progress != prior.Progress && Progress != progress ||
            Durability != prior.Durability && Durability != durability)
            return this;
        var visible = this with {Step=step, Progress=progress, Durability=durability, Quality=quality};
        return visible.Check(input,item,steps,attempted) == StepCheck.Ready ? visible : this;
    }

    internal static bool Output(bool bound, int attempted, int steps, int before, int held, int yield) =>
        bound && steps > 0 && attempted == steps && yield > 0 && held - before == yield;
}

internal sealed partial class CraftEngine
{
    internal static unsafe int StepValue(AddonSynthesis* addon, int index, AtkTextNode* text)
    {
        if (addon->AtkValues != null && (uint)index < addon->AtkValuesCount)
        {
            var field = addon->AtkValues[index];
            if (field.Type is AtkValueType.Int or AtkValueType.UInt && field.Int is >=0 and <=65535)
            {
                if (field.Int == 0 && index is 6 or 8 or 15 or 17 && text != null)
                    return Math.Max(0,Number(text));
                return field.Int;
            }
        }
        return Number(text);
    }

    internal static bool SameItemName(string expected, string? visible) =>
        !string.IsNullOrWhiteSpace(expected) && string.Equals(expected,visible?.Trim(),StringComparison.Ordinal);

    private unsafe SynthesisFrame ReadSynthesis(AddonSynthesis* addon, uint agentId)
    {
        var events = EventFramework.Instance();
        var craft = events == null ? null : events->GetCraftEventHandler();
        var book = RecipeNote.Instance();
        var ids = new SynthesisIdentity(agentId, craft == null ? 0u : craft->RecipeId,
            craft == null ? 0 : craft->ItemResult, book == null ? 0u : book->CraftingRecipeId,
            book == null ? 0u : book->ActiveCraftRecipeId);
        bool exact = ids.Missing && addon->ItemName != null &&
            SameItemName(expectedName, SeString.Parse(addon->ItemName->NodeText.AsSpan()).TextValue);
        bool idle = conditions[ConditionFlag.Crafting] && !conditions[ConditionFlag.PreparingToCraft] &&
            !conditions[ConditionFlag.ExecutingCraftingAction];
        return FromAddon(addon,ids,exact,idle,(int)(objects.LocalPlayer?.CurrentCp ?? 0));
    }

    internal static unsafe SynthesisFrame FromAddon(AddonSynthesis* addon, SynthesisIdentity ids, bool exact, bool idle, int cp)
    {
        bool trial = addon->AtkValues != null && addon->AtkValuesCount > 1 &&
            addon->AtkValues[1].Type == AtkValueType.Bool && addon->AtkValues[1].Bool;
        return new(ids,exact,trial,idle,
            StepValue(addon,15,addon->StepNumber), StepValue(addon,5,addon->CurrentProgress),
            StepValue(addon,7,addon->CurrentDurability), StepValue(addon,9,addon->CurrentQuality),
            cp,
            StepValue(addon,6,addon->MaxProgress), StepValue(addon,8,addon->StartingDurability),
            StepValue(addon,17,addon->MaxQuality));
    }

    internal static bool MatchesCompleted(uint recipe, uint item, uint activeRecipe, uint selectedRecipe, uint selectedItem) =>
        recipe != 0 && item != 0 && (activeRecipe == 0 || activeRecipe == recipe) &&
        selectedRecipe == recipe && selectedItem == item;

    // The game restores RecipeNote between crafts. Inspect it without changing
    // selection. Never keep a native pointer across framework updates.
    private unsafe AddonRecipeNote* CompletedLog(uint completedRecipe)
    {
        if (active || gui == null || !Inn() || client.TerritoryType != zone || owner != player.ContentId ||
            completedRecipe == 0 || conditions[ConditionFlag.ExecutingCraftingAction] ||
            conditions[ConditionFlag.Crafting] && !conditions[ConditionFlag.PreparingToCraft] ||
            gui.GetAddonByName("Synthesis").IsVisible || gui.GetAddonByName("SynthesisSimple").IsVisible ||
            gui.GetAddonByName("SelectYesno").IsVisible || gui.GetAddonByName("ContentsFinderConfirm").IsVisible) return null;
        var agent = AgentRecipeNote.Instance();
        var book = RecipeNote.Instance();
        if (agent == null || book == null || book->RecipeList == null || !book->IsRecipeListReady) return null;
        var selected = book->RecipeList->SelectedRecipe;
        if (selected == null || !MatchesCompleted(completedRecipe,item,agent->ActiveCraftRecipeId,
            selected->RecipeId,selected->ItemId)) return null;
        var log = gui.GetAddonByName<AddonRecipeNote>("RecipeNote");
        return log != null && log->IsReady && log->IsVisible ? log : null;
    }

    internal unsafe bool CompletedLogReady(uint completedRecipe) => CompletedLog(completedRecipe) != null;

    internal unsafe bool CloseCompletedLog(uint completedRecipe)
    {
        if (!conditions[ConditionFlag.PreparingToCraft]) return false;
        var log = CompletedLog(completedRecipe);
        if (log == null) return false;
        AtkValue close = default;
        close.SetInt(-1);
        log->FireCallback(1,&close,true);
        return true;
    }

    private unsafe CraftResult Advance(Recipe recipe, InventoryManager* inv, long now)
    {
        if (key == null || forecast == null || key.Recipe != rowId) return Pause("Lost the validated rotation.");
        if (gui!.GetAddonByName("SynthesisSimple").IsVisible) return Pause("Quick Synthesis took control.");
        var addon = gui.GetAddonByName<AddonSynthesis>("Synthesis");
        var agent = AgentRecipeNote.Instance();
        uint agentId = agent == null ? 0 : agent->ActiveCraftRecipeId;
        if (agentId != 0 && agentId != rowId) return Pause("Another synthesis took control.");
        if (addon == null || !addon->IsVisible)
        {
            if (attempted == forecast.Steps.Length &&
                SynthesisFrame.Output(synthesisWindow.HasValue,attempted,forecast.Steps.Length,before,Count(inv,item),recipe.AmountResult))
            {
                Stop();
                Status = "Output verified in inventory.";
                return CraftResult.Completed;
            }
            if (synthesisWindow.HasValue && attempted < forecast.Steps.Length)
                return Pause("Synthesis closed before the final action.",true);
            if (now > until) return Pause("Synthesis or resulting inventory change was not confirmed.",synthesisWindow.HasValue);
            return Wait(attempted == 0 ? "Waiting for synthesis." : "Checking synthesis outcome.");
        }
        if (synthesisWindow is {} id && id != addon->Id) return Pause("The synthesis window changed.");
        if (now > until) return Pause($"Synthesis timed out. {Status}");
        if (!addon->IsReady) return Wait("Waiting for the synthesis window.");
        if (attempted == forecast.Steps.Length) return Wait("Waiting for synthesis to finish.");
        var frame = ReadSynthesis(addon, agentId);
        var identity = frame.Identity;
        var check = frame.Check(key,item,forecast.Steps,attempted);
        if (synthesisWindow.HasValue && frame.Idle && check is StepCheck.Unconfirmed or StepCheck.Changed)
        {
            frame = frame.ConfirmDisplay(key,item,forecast.Steps,attempted,
                Number(addon->StepNumber), Number(addon->CurrentProgress),
                Number(addon->CurrentDurability), Number(addon->CurrentQuality));
            check = frame.Check(key,item,forecast.Steps,attempted);
        }
        Observed=check is StepCheck.Ready or StepCheck.Changed ? frame:null;
        switch (check)
        {
            case StepCheck.Ready: break;
            case StepCheck.Trial: return Pause("Trial synthesis cannot run a production order.");
            case StepCheck.Unexpected: return Pause("Unexpected action. Finish this craft manually.");
            case StepCheck.Unconfirmed: return Wait($"Waiting for step {attempted+1}. Game shows step {frame.Step}.");
            case StepCheck.Animation: return Wait("Waiting for the crafting animation.");
            case StepCheck.WrongCraft:
                return Wait($"Recipe {rowId} expected. Event {identity.Event}/{identity.Result}, log {identity.Crafting}/{identity.Active}.");
            case StepCheck.UnknownCraft: return Wait($"Cannot identify recipe {rowId} in the synthesis window.");
            case StepCheck.WrongLimits:
                return Wait($"Checking limits · progress {frame.MaxProgress}, durability {frame.MaxDurability}, quality {frame.MaxQuality}.");
            case StepCheck.Changed:
                var prior = attempted == 0 ? new CraftStep(0,0,key.Durability,key.Cp) : forecast.Steps[attempted-1];
                string difference = frame.Progress != prior.Progress ? $"progress {frame.Progress}, expected {prior.Progress}" :
                    frame.Durability != prior.Durability ? $"durability {frame.Durability}, expected {prior.Durability}" :
                    frame.Cp != prior.Cp ? $"CP {frame.Cp}, expected {prior.Cp}" :
                    $"quality {frame.Quality}, expected {(attempted == 0 ? key.Initial : key.Quality)}";
                return Wait($"Step {frame.Step} · {difference}.");
            default: return Pause("Unknown synthesis state.");
        }
        var action = JobActions(key.Job)[forecast.Steps[attempted].Id];
        var type = action.Id >= 100000 ? ActionType.CraftAction : ActionType.Action;
        var actions = ActionManager.Instance();
        if (actions == null || actions->AnimationLock > 0) return Wait($"Waiting for {action.Name}.");
        var status = actions->GetActionStatus(type,action.Id);
        if (status != 0) return Wait($"Waiting for {action.Name} · game status {status}.");
        synthesisWindow ??= addon->Id;
        // A request is neither a confirmed cast nor a reason to retry. Even
        // on a false return, await the next verified step or exact item delta.
        bool accepted = actions->UseAction(type,action.Id);
        attempted++;
        until = now+15000;
        return Wait(accepted ? $"{action.Name} · {attempted}/{forecast.Steps.Length}" :
            $"Waiting for the game to confirm {action.Name}.");
    }
}

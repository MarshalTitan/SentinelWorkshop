using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using ObsidianStyle = SentinelCore.UI.ObsidianStyle;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using RecipeNote = FFXIVClientStructs.FFXIV.Client.Game.UI.RecipeNote;

namespace SentinelWorkshop;

internal sealed partial class CraftEngine
{
    private static readonly string[] Jobs = ["Any","CRP","BSM","ARM","GSM","LTW","WVR","ALC","CUL"];
    private static readonly string[] Stages = ["Either","Intermediate","Final"];
    internal static readonly string[] Materials = ["Normal quality only","Normal first, then HQ","HQ first, then normal"];
    private static readonly string[] Overrides = ["Use global setting",..Materials];
    private static readonly JsonSerializerOptions Json = new(){ IncludeFields=true, MaxDepth=6 };
    private int focus;
    private bool showDelete, preview, autoPreview;
    private string macro = "", warning = "", previewActions = "";
    private readonly Dictionary<uint,Dalamud.Interface.Textures.ISharedImmediateTexture?> icons = [];

    private static string NameOf(uint id) => SkillNames.FirstOrDefault(x=>x.Key==id).Name ?? "Unknown action";

    private static string Normalize(string s) => s.Trim().Replace('’','\'').ToUpperInvariant();

    internal static List<uint> ParseMacro(string text, IReadOnlyDictionary<string,uint>? local = null)
    {
        if (text.Length > 10000) throw new InvalidDataException();
        var result = new List<uint>();
        foreach (var raw in text.Replace("\r","").Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Length > 200) throw new InvalidDataException();
            if (Regex.IsMatch(raw,@"^/(?:echo|macroerror|merror|macrolock|mlock|micon|macroicon|wait)(?:\s|$)",RegexOptions.IgnoreCase)) continue;
            string s = Regex.Replace(raw,@"^/(?:ac|action)\s+","",RegexOptions.IgnoreCase).Trim();
            s = Regex.Replace(s,@"(?:\s*<(?:me|wait\.\d+)>)+\s*$","",RegexOptions.IgnoreCase).Trim().Trim('"');
            var label = Normalize(s);
            var id = SkillNames.FirstOrDefault(x=>Normalize(x.Name)==label).Key;
            if (id == 0 && local != null) local.TryGetValue(label,out id);
            if (id == 0 || result.Count >= 80) throw new InvalidDataException();
            result.Add(id);
        }
        if (result.Count == 0) throw new InvalidDataException();
        return result;
    }

    internal static CraftRotation Import(string text)
    {
        if (text.Length > 8192) throw new InvalidDataException();
        var r = JsonSerializer.Deserialize<CraftRotation>(text,Json) ?? throw new InvalidDataException();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 50 || r.Name.Any(char.IsControl)
            || r.Actions == null || r.Actions.Count is <1 or >80 || r.Actions.Any(id=>!SkillNames.Any(x=>x.Key==id))
            || r.Stage is <0 or >2 || r.Ingredients is <0 or >3 || r.Job != 0 && r.Job is <8 or >15
            || r.Level is <0 or >255 || r.Durability is <0 or >65535 || r.Difficulty is <0 or >65535
            || r.Recipe>65535) throw new InvalidDataException();
        // Import never grants material spending or automatic assignment.
        r.Auto = false;
        r.Ingredients = 1;
        return r;
    }

    private void AddRotation(CraftRotation r)
    {
        if (config.Rotations.Count >= 100) { warning = "Remove a rotation before adding another."; return; }
        string label = r.Name;
        int i = 2;
        while (config.Rotations.Any(x=>x.Name.Equals(r.Name,StringComparison.OrdinalIgnoreCase)))
            r.Name = label[..Math.Min(42,label.Length)] + " " + i++;
        config.Rotations.Add(r);
        focus = config.Rotations.Count-1;
        showDelete = false;
        save();
    }

    private void QueuePreview(CraftRotation? r)
    {
        try
        {
            previewActions = Custom(r);
            autoPreview = r == null;
            rotationName = r?.Name ?? "Raphael";
            warning = "";
            preview = true;
            forecast = null;
            Status = "Reading the selected recipe…";
        }
        catch (Exception) { warning = "Select valid actions before previewing."; }
    }

    // A preview is read-only. Only the order state machine can start synthesis.
    internal unsafe void UpdatePreview()
    {
        if (disposed || active || !preview) return;
        try
        {
            if (pending != null)
            {
                if (!pending.IsCompleted) return;
                FinishSolve();
            }
            else
            {
                var book = RecipeNote.Instance();
                var inv = InventoryManager.Instance();
                if (gui == null || !client.IsLoggedIn || owner != player.ContentId || book == null || !book->IsRecipeListReady
                    || book->RecipeList == null || inv == null) throw new InvalidOperationException("Open a recipe in the Crafting Log first.");
                var row = book->RecipeList->SelectedRecipe;
                var window = gui.GetAddonByName<AddonRecipeNote>("RecipeNote");
                if (window == null || !window->IsReady || !window->IsVisible || row == null || row->RecipeId == 0)
                    throw new InvalidOperationException("Select a recipe in the Crafting Log first.");
                var recipe = data.GetExcelSheet<Recipe>().GetRow(row->RecipeId);
                var selected = new System.Text.StringBuilder();
                foreach (ref var slot in row->Ingredients)
                    if (slot.ItemId != 0) selected.Append(slot.ItemId).Append(':').Append(slot.HQCount).Append('/');
                var input = Read(recipe,row,window,inv,autoPreview ? 0 : 5,0,false,previewActions,selected.ToString());
                StartSolve(input);
                if (pending != null) { Status = "Simulating the selected recipe…"; return; }
            }
            Status = "Preview only. Workshop verifies conditions again before starting.";
            preview = false;
        }
        catch (Exception e)
        {
            forecast = null;
            Status = e is TimeoutException or InvalidOperationException ? e.Message : "No reliable preview. Check the recipe and actions.";
            preview = false;
        }
    }

    private static void Numeric(string title, ref int field, int max, System.Action save)
    {
        int value = field;
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X*.42f,ImGui.GetFontSize()*10));
        if (ImGui.InputInt(title,ref value))
        {
            field = Math.Clamp(value,0,max);
            save();
        }
    }

    private void Buttons(CraftRotation row)
    {
        int job = Math.Clamp((int)player.ClassJob.RowId,8,15);
        var skills = JobActions(job);
        var side = MathF.Max(30f,2.3f*ImGui.GetFontSize());
        float available = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1,(int)(available/(side+ImGui.GetStyle().ItemSpacing.X)));
        for (int i = 0; i < SkillNames.Length; ++i)
        {
            if (i % columns != 0) ImGui.SameLine();
            var (key,label) = SkillNames[i];
            ImGui.PushID((int)key);
            bool click = ImGui.Button("##skill",new Vector2(side,side));
            var draw = ImGui.GetWindowDrawList();
            var pos = ImGui.GetItemRectMin();
            bool drew = false;
            if (skills.TryGetValue(key,out var skill) && textures != null && skill.Icon > 0)
            {
                try
                {
                    if (!icons.TryGetValue(skill.Icon,out var s))
                    {
                        if (icons.Count >= 96) icons.Clear();
                        textures.TryGetFromGameIcon((uint)skill.Icon,out s);
                        icons[skill.Icon] = s;
                    }
                    if (s != null && s.TryGetWrap(out var wrap,out _) && wrap != null)
                    {
                        draw.AddImageRounded(wrap.Handle,pos+new Vector2(2),pos+new Vector2(side-2),
                            Vector2.Zero,Vector2.One,uint.MaxValue,4);
                        drew = true;
                    }
                }
                catch { /* Display an action abbreviation if the texture is unavailable. */ }
            }
            if (!drew)
            {
                var shortName = string.Concat(label.Split(' ').Select(x=>x[0])).ToUpperInvariant();
                draw.AddText(pos+(new Vector2(side)-ImGui.CalcTextSize(shortName))*.5f,uint.MaxValue,shortName);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(skill?.Name ?? label);
            if (click && row.Actions.Count < 80) { row.Actions.Add(key); save(); }
            ImGui.PopID();
        }
    }

    private void PreviewPanel()
    {
        if (warning.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text,new Vector4(1,.75f,.29f,1));
            ImGui.TextWrapped(warning);
            ImGui.PopStyleColor();
        }
        ImGui.TextWrapped(Status);
        if (stats.Length != 0) ImGui.TextWrapped(stats);
        if (materials.Length != 0) ImGui.TextWrapped(materials);
        if (forecast is { } plan && key is { } input)
        {
            var last = plan.Steps[^1];
            ImGui.TextWrapped($"{rotationName} · recipe #{input.Recipe} · {plan.Seconds}s · {plan.Steps.Length} steps");
            ImGui.TextWrapped($"Progress {Math.Min(input.Progress,last.Progress)}/{input.Progress} · CP used {input.Cp-last.Cp} · durability left {last.Durability}");
            ImGui.TextWrapped($"Quality prediction {plan.Normal}/{input.Quality} · modeled floor {plan.Floor} · starting {input.Initial}");
            if (ImGui.CollapsingHeader("Last simulated rotation"))
                foreach (var step in plan.Steps)
                    ImGui.TextUnformatted($"{NameOf(step.Id)}  ·  {step.Progress} progress  ·  {step.Cp} CP  ·  {step.Durability} durability");
        }
        if (active || preview)
        {
            if (!active && ImGui.Button("Cancel preview")) { preview = false; Stop(); Status = "Preview cancelled."; }
            else if (active) ImGui.TextDisabled("Stop the order before editing.");
        }
    }

    // The configuration remains readable while game services are unavailable.
    // No solver or game actions are dispatched from this view.
    internal static void DrawEmpty(CraftConfig profile)
    {
        ImGui.TextWrapped("Sign in with a crafting job to preview a recipe against your equipped gear.");
        ImGui.Separator();
        ImGui.TextUnformatted("Raphael  ·  Maximum quality");
        ImGui.TextWrapped("A complete synthesis comes first. Each rotation must pass simulation before any ingredients are used.");
        ImGui.TextUnformatted($"Solve limit   {Math.Clamp(profile.SolverTimeout,5,90)} s");
        ImGui.TextUnformatted($"Ingredients   {Materials[Math.Clamp(profile.Ingredients,0,2)]}");
        ImGui.TextUnformatted($"Custom fallback   {(profile.AllowRaphaelFallback ? "Raphael" : "Pause")}");
        ImGui.Separator();
        ImGui.TextUnformatted($"Rotation library  ·  {profile.Rotations.Count}");
        if (profile.Rotations.Count == 0)
            ImGui.TextDisabled("No saved rotations. Assignments are optional.");
        foreach (var r in profile.Rotations.Take(12))
        {
            ImGui.TextUnformatted($"{r.Name}   ·   {r.Actions.Count} steps   ·   {(r.Auto ? "Automatic" : "Manual")}");
            ImGui.TextWrapped(string.Join("  /  ",r.Actions.Select(NameOf)));
        }
        ImGui.Separator();
        ImGui.TextUnformatted("Supported crafting actions");
        ImGui.TextWrapped(string.Join("   ·   ",SkillNames.Select(x=>x.Name)));
    }

    internal void Draw()
    {
        PreviewPanel();
        if (active || preview) return;
        ImGui.Separator();
        ImGui.TextWrapped("Raphael solves automatically. Choose a recipe in the Crafting Log for a read-only preview.");
        if (ImGui.Button("Preview Raphael")) QueuePreview(null);
        ImGui.SameLine();
        if (ImGui.Button("New rotation")) AddRotation(new() { Name = "Rotation" });
        ImGui.SameLine();
        if (ImGui.Button("Import profile"))
        {
            try { AddRotation(Import(ImGui.GetClipboardText())); warning = "Imported for review. Automatic assignment and HQ spending are off."; }
            catch { warning = "Clipboard is not a supported rotation profile."; }
        }
        if (ImGui.CollapsingHeader("Solver and ingredient settings"))
        {
            if (ImGui.Combo("Ingredients",ref config.Ingredients,Materials,Materials.Length)) save();
            if (ObsidianStyle.Checkbox("Prefer HQ subcrafts",ref config.PreferHqSubcrafts)) save();
            if (ObsidianStyle.Checkbox("Require 100% HQ subcrafts",ref config.RequireHqSubcrafts)) save();
            if (ObsidianStyle.Checkbox("Reserve HQ ingredients for final crafts",ref config.ReserveHqForFinal)) save();
            ImGui.TextWrapped("Requiring HQ takes priority over speed. Reserving HQ limits subcrafts to normal ingredients, including when using custom rotations.");
            if (ImGui.SliderInt("Timeout",ref config.SolverTimeout,5,90,"%d seconds")) save();
            if (ObsidianStyle.Checkbox("Allow Raphael after a failed custom simulation", ref config.AllowRaphaelFallback)) save();
            var fallbacks = new[]{"Pause"}.Concat(config.Rotations.Select(x=>x.Name)).ToArray();
            var idx = Math.Max(0,Array.IndexOf(fallbacks,config.Fallback));
            if (ImGui.Combo("If Raphael fails",ref idx,fallbacks,fallbacks.Length))
            { config.Fallback = idx == 0 ? "" : fallbacks[idx]; save(); }
            ImGui.TextWrapped("Fallbacks keep the selected material policy and must pass simulation. Missing assignments always pause.");
        }
        if (config.Rotations.Count == 0) return;
        focus = Math.Clamp(focus,0,config.Rotations.Count-1);
        if (ImGui.Combo("Rotation",ref focus,config.Rotations.Select(x=>x.Name).ToArray(),config.Rotations.Count))
            showDelete = false;
        var r = config.Rotations[focus];
        if (ImGui.InputText("Name",ref r.Name,50)) save();
        if (Named(config,r.Name) == null || string.IsNullOrWhiteSpace(r.Name))
            ImGui.TextWrapped("Use a unique name before assigning this rotation.");
        if (ImGui.Button("Preview custom")) QueuePreview(r);
        ImGui.SameLine();
        if (ImGui.Button("Duplicate")) AddRotation(new()
        {
            Name = r.Name, Actions = [..r.Actions], Job = r.Job, Stage = r.Stage, Recipe = r.Recipe,
            Difficulty = r.Difficulty, Level = r.Level, Durability = r.Durability, Ingredients = r.Ingredients
        });
        ImGui.SameLine();
        if (ImGui.Button("Export"))
        {
            ImGui.SetClipboardText(JsonSerializer.Serialize(r,Json));
            warning = "Profile copied.";
        }
        ImGui.SameLine();
        if (ImGui.Button("Delete")) showDelete = !showDelete;
        if (showDelete && ImGui.Button("Confirm deletion of selected rotation"))
        {
            config.Rotations.Remove(r); showDelete = false; save(); return;
        }
        if (ImGui.CollapsingHeader("Match recipes automatically"))
        {
            if (ObsidianStyle.Checkbox("Enable automatic matching",ref r.Auto)) save();
            ImGui.TextWrapped("Zero means any value. Exact recipes precede filtered profiles. Equally specific profiles follow list order.");
            int job = r.Job == 0 ? 0 : r.Job-7;
            if (ImGui.Combo("Job",ref job,Jobs,Jobs.Length)) { r.Job = job == 0 ? 0 : job+7;save(); }
            if (ImGui.Combo("Stage",ref r.Stage,Stages,Stages.Length)) save();
            if (ImGui.Combo("Materials",ref r.Ingredients,Overrides,Overrides.Length)) save();
            int id = (int)r.Recipe;
            Numeric("Recipe ID",ref id,65535,()=> {r.Recipe=(uint)id;save();});
            Numeric("Recipe level",ref r.Level,255,save);
            Numeric("Difficulty",ref r.Difficulty,65535,save);
            Numeric("Durability",ref r.Durability,65535,save);
        }
        if (ImGui.CollapsingHeader("Paste FFXIV macro"))
        {
            ImGui.InputTextMultiline("##macro",ref macro,10000,new Vector2(-1,ImGui.GetTextLineHeightWithSpacing()*5));
            if (ImGui.Button("Replace actions from macro"))
            {
                try
                {
                    var aliases = JobActions(8).ToDictionary(x=>Normalize(x.Value.Name),x=>x.Key);
                    r.Actions = ParseMacro(macro,aliases); save(); warning = "Actions replaced.";
                }
                catch { warning = "Macro rejected. Use supported crafting actions only, up to 80 steps."; }
            }
        }
        ImGui.TextUnformatted($"Add action   ·   {r.Actions.Count} / 80");
        Buttons(r);
        for (int i = 0; i < r.Actions.Count; ++i)
        {
            ImGui.PushID(i);
            bool up = ImGui.SmallButton("Up") && i>0;
            ImGui.SameLine();
            bool down = ImGui.SmallButton("Down") && i<r.Actions.Count-1;
            ImGui.SameLine();
            bool remove = ImGui.SmallButton("Remove");
            ImGui.SameLine();
            ImGui.TextUnformatted($"{i+1}. {NameOf(r.Actions[i])}");
            ImGui.PopID();
            if (up || down || remove)
            {
                int next = up ? i-1 : i+1;
                if (remove) r.Actions.RemoveAt(i);
                else (r.Actions[i],r.Actions[next]) = (r.Actions[next],r.Actions[i]);
                save(); break;
            }
        }
    }
}

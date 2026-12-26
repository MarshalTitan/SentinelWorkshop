using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using SentinelCore;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

public sealed class Settings : SentinelPreferences
{
    public Dictionary<string, Journal> Characters { get; set; } = [];
    internal Journal Open(ulong id)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"SentinelWorkshop/{id:X16}")));
        if (!Characters.TryGetValue(key, out var j) || j == null) Characters[key] = j = new Journal();
        return j;
    }
}

public sealed class Plugin : IDalamudPlugin
{
    private readonly Feature feature;
    private readonly SentinelHost host;
    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IClientState client, IPlayerState player, IObjectTable objects, IGameInventory inventory, IDataManager data, ICondition condition, IGameGui gui, ITextureProvider textures)
    {
        var settings = pi.GetPluginConfig() as Settings ?? new();
        feature = new(settings, () => pi.SavePluginConfig(settings), framework, client, player, objects, inventory, pi, data, condition, gui, textures, commands);
        try
        {
            host = new SentinelHost(pi, commands, "SentinelWorkshop", "Sentinel Workshop", "/sworkshop",
                settings, feature.SaveSoon, feature.Pages, feature.Draw, feature.ExtraDraw, feature.Command, feature.Summary);
            feature.Fonts = host.Fonts; feature.reveal = host.Reveal;
        }
        catch { feature.Dispose(); throw; }
    }
    public void Dispose() { try { host.Dispose(); } finally { feature.Dispose(); } }
}

internal sealed partial class Feature : IDisposable
{
    private readonly Settings settings;
    private readonly Action save;
    private readonly IFramework? framework;
    private readonly IClientState? client;
    private readonly IPlayerState? player;

    private readonly IObjectTable? objects;
    private readonly IGameInventory? inventory;
    private readonly IDalamudPluginInterface? pi;
    private readonly ICondition? condition;
    private readonly IGameGui? gui;
    private readonly ITextureProvider? textures;
    private readonly ICommandManager? commands;
    private readonly IDataManager? data;
    private readonly SentinelSignals? signals;
    private Action? detach; internal Action? reveal;
    private ulong character;
    private long saveAt, tickAt, noticeUntil;
    private bool saveFailed, disposed;
    private string notice = "", summary = "Waiting for character";
    internal Journal? Book { get; private set; }
    internal ObsidianFonts? Fonts;
    internal Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    internal Feature(Settings options, Action persist, IFramework? framework = null, IClientState? client = null,
        IPlayerState? player = null, IObjectTable? objects = null, IGameInventory? inventory = null,
        IDalamudPluginInterface? pi = null, IDataManager? data = null, ICondition? condition = null,
        IGameGui? gui = null, ITextureProvider? textures = null, ICommandManager? commands = null)
    {
        settings = options; save = persist;
        this.framework = framework; this.client = client; this.player = player;
        this.objects = objects; this.inventory = inventory; this.data = data; this.condition = condition;
        this.textures = textures; this.pi = pi; this.gui = gui; this.commands = commands;
        if (client != null) client.Logout += Logout;
        if (framework != null) framework.Update += Update;
        if (inventory != null) inventory.InventoryChangedRaw += InventoryChanged;
        if (pi == null || data == null) return;
        nav=new(pi,"SentinelWorkshop",()=>client?.TerritoryType??0,()=>objects?.LocalPlayer?.Position,"Production",45);
        nav.OnControl=NavigationControl;
        ConnectPlanning(pi);
        ConnectBatches(pi);
        var workflow=new WorkflowPort(pi,"SentinelWorkshop",Workflow,Control);
        detach+=workflow.Dispose;
        signals=new(pi,SentinelCore.Diagnostics.SignalSource.Workshop);
        detach+=signals.Dispose;
        if (textures!=null) orderIcons=new(textures,data);
        pi.ActivePluginsChanged += OnPlugins;
        index = Task.Run(() => Index.Make(data, cancel.Token));
        try
        {
            var review=pi.GetIpcProvider<uint,int,bool,bool>("Sentinel.SentinelWorkshop.LeveDraft.v1");
            review.RegisterFunc((item,count,hq)=>LeveRequest(item,count,hq,false));
            detach+=review.UnregisterFunc;
            var produce=pi.GetIpcProvider<uint,int,bool,bool>("Sentinel.SentinelWorkshop.LeveOrder.v1");
            produce.RegisterFunc((item,count,hq)=>LeveRequest(item,count,hq,true));
            detach+=produce.UnregisterFunc;
        }
        catch { /* Optional integration. Local production remains usable. */ }
        try
        {
            var confirm=pi.GetIpcProvider<string,bool>("Sentinel.SentinelWorkshop.ApproveExchange.v1");
            confirm.RegisterFunc(ApproveExchange);
            detach+=confirm.UnregisterFunc;
            var reserve = pi.GetIpcProvider<int>("Sentinel.SentinelWorkshop.RepairReserve.v1");
            reserve.RegisterFunc(()=>Live && Book!=null?Math.Clamp(Book.DarkMatter,0,999):0);
            detach += reserve.UnregisterFunc;
            var lookup = pi.GetIpcProvider<uint,bool>(SentinelCore.Ipc.Production.RecipeLookup);
            lookup.RegisterFunc(id =>
            {
                if (!Live || !framework!.IsInFrameworkUpdateThread || !catalog.ByItem.ContainsKey(id)) return false;
                draft = null; query = id.ToString(); settings.Page = 2; results = null;
                reveal?.Invoke();
                return true;
            });
            detach += lookup.UnregisterFunc;
            var drops = pi.GetIpcProvider<uint,string>("Sentinel.SentinelWorkshop.Drops.v1");
            drops.RegisterFunc(map => Newtonsoft.Json.JsonConvert.SerializeObject(DropTable.All.Where(x => x.Map == map)));
            detach += drops.UnregisterFunc;
        }
        catch { /* Optional discovery endpoints. */ }
    }
    internal void SelectCharacter(ulong id)
    {
        if (id == character) return;
        Stop("Signed out"); suspended=interrupted=Guid.Empty; resumeAutomation=false; engine?.Dispose(); engine = null;
        Flush();
        character = id;
        Book = id == 0 ? null : settings.Open(id);
        if (Book?.Leves is {} pending && pending.State is "Queued" or "Running")
            pending.Set("Paused","Recheck the Leves queue, inventory and outstanding work before resuming.");
        stockHints.Clear();stockHintExpiry=0;saddleChecked.Clear();
        notice = "";
        tickAt = 0;
        ResetView();
        if (Book != null && pi != null)
            engine = new CraftEngine(pi, data!, client!, player!, objects!, condition!, Book.Craft, SaveSoon, textures, gui);
        Refresh();
    }
    private void Logout(int type, int code) => SelectCharacter(0);
    private ulong Current => client?.IsLoggedIn == true && player?.IsLoaded == true ? player.ContentId : 0;
    private bool Live => !disposed && character != 0 && character == Current;
    private void InventoryChanged(IReadOnlyCollection<InventoryEventArgs> _) => dirty = true;
    private void Update(IFramework framework)
    {
        if (disposed) return;
        long ms = Environment.TickCount64;
        try
        {
            nav?.Tick();
            if (running && travelHeld && nav!.Blocked)
            {
                if (nav.Owns && !nav.Paused) return; // Wait for caller-specific stop before interacting.
                Stop("Travel suspended. "+nav.Status+" "+nav.Error);
            }
            var id = Current;
            // A zoning client can lose its local actor and player data briefly.
            // Never issue actions on the cached character during that interval.
            if (id==0 && running && InTransit && client?.IsLoggedIn==true && condition![ConditionFlag.LoggingOut]==false)
            {
                WaitForZone(ms);
                return;
            }
            if (id != character) SelectCharacter(id);
            if (index is { IsCompletedSuccessfully:true })
            { catalog = index.Result; index = null; dirty = true; results = null; }
            if (Book != null && ms >= tickAt)
            {
                tickAt = ms + (running ? 180 : 1000);
                Tick(Book, ms);
            }
        }
        catch (Exception) { Stop("A game or provider reading failed. Check your state and restart the order."); }
        finally
        {
            if (travelHeld && !InTransit && huntId==0) YieldTravel();
        }
        if (saveAt != 0 && ms >= saveAt) Flush();
    }
    private void Refresh() => Volatile.Write(ref summary, Book == null ? "Waiting for character" : Describe(Book));
    public string Summary() => Volatile.Read(ref summary);
    public void SaveSoon()
    {
        if (saveAt == 0) saveAt = Environment.TickCount64 + 500;
    }
    private void Flush()
    {
        if (saveAt == 0) return;
        try { save(); saveAt = 0; saveFailed = false; }
        catch { saveAt = Environment.TickCount64 + 7000; saveFailed = true; }
    }
    private void Changed(string note = "")
    {
        dirty = true; preview = null;
        Refresh();
        SaveSoon();
        if (note.Length != 0) Tell(note);
    }
    private void Tell(string message) { notice = message; noticeUntil = Environment.TickCount64 + 4500; }
    public void Dispose()
    {
        if (disposed) return;
        Stop("Unloaded"); disposed = true;
        if (framework != null) framework.Update -= Update;
        if (client != null) client.Logout -= Logout;
        if (inventory != null) inventory.InventoryChangedRaw -= InventoryChanged;
        if (pi != null) pi.ActivePluginsChanged -= OnPlugins;
        nav?.Dispose(); engine?.Dispose(); lease.Dispose(); cancel.Cancel();
        if (detach != null) foreach (Action release in detach.GetInvocationList()) try { release(); } catch { }
        Flush();
    }

    public void Draw(int page, ObsidianCanvas c)
    {
        if (Book == null || (player != null && !Live))
        {
            c.Text("Waiting for character", 4, 38, 34, c.Width - 8, Ink, true);
            c.Text("Log in to open this character’s records.", 4, 90, 22, c.Width - 8, Silver);
            End(c, 148);
            return;
        }
        if (saveFailed || (notice.Length > 0 && Environment.TickCount64 < noticeUntil))
        {
            c.Text(saveFailed ? "Save failed. Retrying shortly." : notice, 5, 21, 21, c.Width - 10, saveFailed ? Danger : Mint);
            c = c.At(0, 44, c.Width, c.Height - 44);
        }
        ImGui.PushID(character.GetHashCode());
        try { Page(page, c, Book); }
        finally { ImGui.PopID(); }
    }

    private static void End(ObsidianCanvas c, float y) => c.At(0, 0, c.Width, y + 12).Finish();
    private static void Heading(ObsidianCanvas c, string title, string subtitle, float reserved = 0)
    {
        c.Text(title, 4, 32, 34, c.Width - reserved - 10, Ink, true);
        c.Text(subtitle, 5, 77, 20, c.Width - 10, Silver);
    }
    private static void Metric(ObsidianCanvas c, float y, int i, string label, string value, uint color = Mint)
    {
        float w = (c.Width - 24) / 3, x = i * (w + 12);
        c.Fill(x, y, w, 105, Panel, 12);
        c.Edge(x, y, w, 105, Rule, 12);
        c.Text(label, x + 17, y + 28, 18, w - 34, Silver);
        c.Text(value, x + 17, y + 70, 31, w - 34, color, true);
    }
    private static ObsidianCanvas Card(ObsidianCanvas c, float y, float h, string title, ObsidianIcon icon)
    {
        var box = c.At(0, y, c.Width, h);
        box.Card(title, icon);
        return box;
    }
    private static void Field(ObsidianCanvas c, float y, string title, Action editor)
    {
        var w = Math.Min(260, c.Width * .36f);
        c.Text(title, 18, y + 21, 20, w - 25, Silver);
        c.Cursor(w, y + Math.Max(1, (42 - ImGui.GetFrameHeight() / c.Scale) / 2));
        ImGui.SetNextItemWidth((c.Width - w - 18) * c.Scale);
        ImGui.PushID(title);
        try { editor(); } finally { ImGui.PopID(); }
    }
    private static string Clean(string s, int limit = 64) =>
        string.Concat(s.Trim().Where(c => !char.IsControl(c))).Replace("##", "＃＃") is var v && v.Length > limit ?
        v[..(char.IsHighSurrogate(v[limit - 1]) ? limit - 1 : limit)] : v;
    private static void Line(ObsidianCanvas c, float y, string label, string value, uint tint = Mint)
    {
        float mid = c.Width * .49f;
        c.Text(label, 20, y, 21, mid - 24);
        c.Text(value, mid, y, 21, c.Width - mid - 19, tint, align: 1);
    }
    private static void Pager(ObsidianCanvas c, float y, ref int offset, int n, int size)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, (n - 1) / size * size));
        if (n <= size) return;
        if (offset > 0 && c.Button("prev", "Previous", 0, y, 138, 43)) offset -= size;
        c.Text($"{offset + 1}–{Math.Min(n, offset + size)} of {n}", 145, y + 21, 20, c.Width - 290, Silver, align: .5f);
        if (offset + size < n && c.Button("next", "Next", c.Width - 138, y, 138, 43)) offset += size;
    }
}

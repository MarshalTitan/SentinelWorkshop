using System.Numerics;
using Dalamud.Bindings.ImGui;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private bool overlayFirst = true, lastMini;
    private float lastScale;
    private Vector2 lastExtent;

    public void ExtraDraw()
    {
        if (Book is not { Overlay: true } j || (player != null && !Live))
        {
            overlayFirst = true;
            return;
        }
        using var style = ObsidianStyle.Push(settings.Design, Fonts);
        var scale = Math.Clamp(ObsidianStyle.Scale, .5f, 4f);
        var viewport = ImGui.GetMainViewport();
        var extent = viewport.Size;
        if (extent.X < 1 || extent.Y < 1) extent = ImGui.GetIO().DisplaySize;
        if (extent.X < 1 || extent.Y < 1) return;
        var origin = viewport.Pos;
        bool mini = j.OverlayMinimized;
        var min = Vector2.Min(extent, new Vector2(342, mini ? SentinelFloating.HeaderHeight : 107) * scale);
        var max = mini ? new Vector2(extent.X, min.Y) : extent;
        var size = Vector2.Clamp(new Vector2(float.IsFinite(j.OverlayWidth) ? j.OverlayWidth : 430,
            float.IsFinite(j.OverlayHeight) ? j.OverlayHeight : 237) * scale, min, max);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        try
        {
            ImGui.SetNextWindowSizeConstraints(min, max);
            if (overlayFirst || lastScale != scale || lastMini != mini || lastExtent != extent)
            {
                // Preserve the original persisted pixel offset. Store expanded dimensions
                // in logical units and restore them after minimizing or changing scale.
                var pos = new Vector2(float.IsFinite(j.X) ? j.X : 54, float.IsFinite(j.Y) ? j.Y : 136);
                ImGui.SetNextWindowPos(origin + Vector2.Clamp(pos, Vector2.Zero, extent - size), ImGuiCond.Always);
                ImGui.SetNextWindowSize(size, ImGuiCond.Always);
                overlayFirst = false;
                lastScale = scale;
                lastMini = mini;
                lastExtent = extent;
            }

            var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse |
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove;
            if (mini) flags |= ImGuiWindowFlags.NoResize;
            bool visible = ImGui.Begin("##SentinelWorkshopPins", flags);
            try
            {
                if (!visible) return;
                var opacity = SentinelWindowOpacity.Normalize(j.OverlayOpacity ?? settings.Opacity);
                if (j.OverlayOpacity != opacity) { j.OverlayOpacity = opacity; SaveSoon(); }
                SentinelFloating.Draw("Production", ObsidianIcon.Gear, scale,
                    new(opacity, value => { j.OverlayOpacity = value; SaveSoon(); }, SaveSoon), mini,
                    () => { j.OverlayMinimized = !mini; SaveSoon(); },
                    () => { j.Overlay = false; SaveSoon(); },
                    body => DrawPins(body, j), SentinelCore.UI.Appearance.Resolve(settings.Theme) == Theme, j.Lock);
                var actual = ImGui.GetWindowSize();
                var offset = ImGui.GetWindowPos() - origin;
                var location = Vector2.Clamp(offset, Vector2.Zero, Vector2.Max(Vector2.Zero, extent - actual));
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && location != offset)
                    ImGui.SetWindowPos(origin + location);
                var logical = actual / scale;
                if (j.X != location.X || j.Y != location.Y ||
                    (!mini && (Math.Abs(j.OverlayWidth - logical.X) > 1 / scale ||
                        Math.Abs(j.OverlayHeight - logical.Y) > 1 / scale)))
                {
                    j.X = location.X; j.Y = location.Y;
                    if (!mini) { j.OverlayWidth = logical.X; j.OverlayHeight = logical.Y; }
                    SaveSoon();
                }
            }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(3); }
    }

    private void DrawPins(ObsidianCanvas c, Journal j)
    {
        var active = j.Orders.FirstOrDefault();
        var label = active != null && catalog.All.TryGetValue(active.Recipe, out var recipe) ? recipe.Name : "No active recipe";
        c.Text(label, 16, 24, 19, c.Width - 125, Ink, true);
        c.Text(active == null ? "Idle" : $"{active.Done} / {active.Quantity}", c.Width - 114, 24, 18, 100, Mint, align:1);
        c.Meter(16, 49, c.Width - 32, active == null ? 0 : Math.Clamp(active.Done / (float)Math.Max(1,active.Quantity),0,1), Mint);
        c.Text(j.Last, 16, 83, 17, c.Width - 32, Silver);
        c.Text($"{stock.Slots} slots   ·   Gear {ConditionText}", 16, 131, 17, c.Width - 150, Silver);
        if (running && c.Button("stop", "Stop", c.Width - 122, 110, 110, 41, ObsidianIcon.Stop, Danger)) Stop("Stopped");
        c.Cursor(0, 164);
        ImGui.Dummy(Vector2.One);
    }
}

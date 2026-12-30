using System.Numerics;
using Dalamud.Bindings.ImGui;
using SentinelCore.UI;

namespace SentinelWorkshop;

internal static class SurfaceTests
{
    public static unsafe void Run()
    {
        var ctx = ImGui.CreateContext();
        var count = 0;
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.LogFilename = null;
            io.DeltaTime = 1 / 60f;
            io.Fonts.AddFontDefault();
            if (!io.Fonts.Build()) throw new InvalidOperationException("Font build");
            var options = new Settings();
            using var feature = Demo.Create(options);
            // Start with Hub open and a different standalone theme. Inspect the
            // actual canvas vertices inside the nested panel before any local draw.
            io.DisplaySize = new Vector2(1920, 1080);
            const uint marker = 0xe34de3;
            var localTheme = options.Theme;
            var localSize = options.Design.TextScale;
            foreach (var host in new[] { Obsidian.Theme, 1, Obsidian.Theme })
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowSize(new Vector2(1200, 800));
                ImGui.Begin("Cold Hub");
                ImGui.BeginChild("Production");
                using (Appearance.Preview(ThemeSpec.BuiltIns[host] with { Header = marker }))
                using (EmbeddedTheme.Publish(host))
                using (Appearance.Preview(ThemeSpec.BuiltIns[host == 1 ? Obsidian.Theme : 1]))
                {
                    var owner = Appearance.Current;
                    if (!feature.DrawHub("production") || Appearance.Current != owner || ObsidianStyle.Active ||
                        options.Theme != localTheme || options.Design.TextScale != localSize)
                        throw new Exception("Hub altered the standalone appearance");
                }
                ImGui.EndChild();
                ImGui.End();
                ImGui.Render();
                var data = ImGui.GetDrawData();
                bool painted = false;
                for (int i = 0; i < data.CmdListsCount; i++)
                {
                    var list = new ImDrawListPtr(data.CmdLists[i]);
                    foreach (var vertex in list.VtxBuffer)
                        painted |= (vertex.Col & 0xffffff) == marker;
                }
                if (!painted) throw new Exception("Hub heading did not use the host palette");
            }

            using var panel = new SentinelPanel(options, "Sentinel Workshop", feature.Pages, () => { }, feature.Draw) { Open = true };
            var themes = Enumerable.Range(0, 6).Select(local => (local, (ThemeSpec?)null))
                .Concat(ThemeSpec.BuiltIns.Select(spec => (Obsidian.Theme, (ThemeSpec?)spec)));
            foreach (var (width, height, scale) in new[] { (1920, 1080, 1f), (2560, 1440, 1.25f), (3840, 2160, 2f) })
                foreach (var (local, theme) in themes)
                    foreach (var size in new[] { .85f, 1f, 1.35f })
                    {
                        io.DisplaySize = new Vector2(width, height);
                        io.FontGlobalScale = scale;
                        panel.Open = false;
                        options.Width = size == 1f ? 1506 : 720;
                        options.Height = size == 1f ? 974 : 520;
                        options.Design.TextScale = size;
                        options.Theme = local;
                        using Appearance.PreviewScope? preview = theme == null ? null : Appearance.Preview(theme);
                        panel.Open = true;
                        for (int page = 0; page <= feature.Pages.Length + 1; page++)
                        {
                            options.Page = Math.Min(page, feature.Pages.Length);
                            options.Minimized = page > feature.Pages.Length;
                            for (int pass = 0; pass < 2; pass++)
                            {
                                ImGui.NewFrame();
                                var stacks = (ctx.StyleVarStack.Size, ctx.ColorStack.Size, ctx.FontStack.Size, ctx.CurrentWindowStack.Size);
                                panel.Draw();
                                if (stacks != (ctx.StyleVarStack.Size, ctx.ColorStack.Size, ctx.FontStack.Size, ctx.CurrentWindowStack.Size))
                                    throw new Exception($"Unbalanced page {page}");
                                ImGui.Render();
                                if (ImGui.GetDrawData().TotalVtxCount < 10) throw new Exception($"Empty window on {page}");
                            }
                            count++;
                        }
                    }
            string[] targets = ["production","orders","browser","materials","gather","hunt","rotations","collectables",
                "scrips","shopping","storage","history","plugins","settings","costs","restock","vendors"];
            int embedded = 0;
            if (feature.DrawHub("production")) throw new Exception("No rendering outside an active child");
            foreach (var theme in ThemeSpec.BuiltIns)
            foreach (var width in new[] { 440f, 1350f })
            {
                using var preview = Appearance.Preview(theme);
                using var hostTheme = EmbeddedTheme.Publish(Obsidian.Theme);
                for (int i = 0; i < targets.Length; i++)
                {
                    ImGui.NewFrame();
                    ImGui.SetNextWindowSize(new Vector2(width,800));
                    ImGui.Begin("Hub");
                    ImGui.BeginChild("HubProduction");
                    var stacks = (ctx.StyleVarStack.Size,ctx.ColorStack.Size,ctx.FontStack.Size,ctx.CurrentWindowStack.Size);
                    if (feature.DrawHub("unsupported") || !feature.DrawHub(targets[i]) || options.Page != i)
                        throw new Exception("Workshop section mismatch " + targets[i]);
                    if (stacks != (ctx.StyleVarStack.Size,ctx.ColorStack.Size,ctx.FontStack.Size,ctx.CurrentWindowStack.Size))
                        throw new Exception("Embedded Workshop stack mismatch");
                    ImGui.EndChild();
                    ImGui.End();
                    ImGui.Render();
                    if (ImGui.GetDrawData().TotalVtxCount < 10) throw new Exception("Empty embedded section");
                    embedded++;
                }
            }
            Console.WriteLine($"PASS {embedded} embedded Workshop sections and style checks");
            options.Minimized = false;
            options.Theme = 2;
            options.Page = 0;
            foreach (var id in new ulong[] { 0, 2, 1 })
            {
                feature.SelectCharacter(id);
                for (int p = 0; p < feature.Pages.Length; ++p)
                {
                    options.Page = p;
                    ImGui.NewFrame();
                    var before = (ctx.ColorStack.Size, ctx.CurrentWindowStack.Size, ctx.FontStack.Size);
                    panel.Draw();
                    if (before != (ctx.ColorStack.Size, ctx.CurrentWindowStack.Size, ctx.FontStack.Size)) throw new Exception("Character switch stack leak");
                    ImGui.Render();
                    if (ImGui.GetDrawData().TotalVtxCount < 10) throw new Exception("Empty state");
                }
            }
            Console.WriteLine("PASS Logged out, new character and restored session pages");
        }
        finally { ImGui.DestroyContext(ctx); }
        Console.WriteLine($"PASS {count} native page, minimize, resolution, text and theme combinations across {ThemeSpec.BuiltIns.Count} presets.");
    }
}

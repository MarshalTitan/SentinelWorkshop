using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace SentinelWorkshop;

public sealed class CraftConfig
{
    public List<CraftRotation> Rotations = [];
    public bool AllowRaphaelFallback;
    public string Fallback = "";
    public int SolverTimeout = 40;
    // Preserve existing numeric choices saved by older clients. Only an absent
    // setting gets the new default. An imported rotation can still restrict it.
    internal const int HqFirst = 2;
    public int Ingredients = HqFirst;
    public bool RequireHqSubcrafts;
    public bool PreferHqSubcrafts = true, ReserveHqForFinal;

    internal int MaterialsFor(CraftRotation? rotation,bool intermediate=false) =>
        intermediate && ReserveHqForFinal ? 0 :
        rotation is { Ingredients: >0 } ? rotation.Ingredients-1 : Ingredients;
}

public sealed class CraftRotation
{
    public string Name = "";
    public List<uint> Actions = [];
    public uint Recipe;
    public int Job, Level, Durability, Difficulty, Stage;
    public bool Auto;
    public int Ingredients; // 0 = inherit, 1 = NQ only, 2 = NQ first, 3 = HQ first

    internal bool Matches(uint id, int job, int level, int durability, int difficulty, bool intermediate) =>
        Auto && (Recipe == 0 || Recipe == id) && (Job == 0 || Job == job)
        && (Level == 0 || Level == level) && (Durability == 0 || Durability == durability)
        && (Difficulty == 0 || Difficulty == difficulty) && (Stage == 0 || Stage == (intermediate ? 1 : 2));
}

internal sealed record CraftInput(uint Recipe, int Job, int RecipeLevel, int Skill, int Control, int Cp,
    int Level, int Progress, int Quality, int Durability, int BaseProgress, int BaseQuality, int Initial,
    int Target, int Minimum, string Allowed, string Custom, string Conditions);

internal readonly record struct CraftStep(uint Id, int Progress, int Durability, int Cp);
internal sealed record CraftPrediction(int Floor, int Normal, int Seconds, CraftStep[] Steps)
{
    internal bool MeetsMinimum(CraftInput input) => Floor >= input.Minimum;
}

internal static partial class SolverWorker
{
    static partial void SetDigest(ref string digest);
    internal static string Digest
    {
        get { var hash = ""; SetDigest(ref hash); return hash; }
    }

    internal static CraftPrediction Parse(CraftInput input, string line)
    {
        var fields = line.Trim().Split(' ');
        if (fields.Length == 2 && fields[0] == "ERR")
            throw new InvalidOperationException(fields[1] switch
            {
                "incomplete" => "The rotation ends before the synthesis completes.",
                "invalid-step" => "An action is unavailable, out of sequence or exceeds CP or durability.",
                "no-solution" => "Raphael found no completing rotation for the current stats.",
                _ => "Raphael rejected this rotation or recipe."
            });
        static int Number(string value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v <= 65535
            ? v : throw new InvalidDataException();
        if (fields.Length != 5 || fields[0] != "SW1") throw new InvalidDataException();
        int floor = Number(fields[1]), normal = Number(fields[2]), seconds = Number(fields[3]);
        var allowed = input.Allowed.Split(',').ToHashSet();
        var steps = fields[4].Split(',').Select(s =>
        {
            var parts = s.Split(':');
            if (parts.Length != 4 || !allowed.Contains(parts[0])) throw new InvalidDataException();
            return new CraftStep(uint.Parse(parts[0], CultureInfo.InvariantCulture),
                Number(parts[1]), Number(parts[2]), Number(parts[3]));
        }).ToArray();
        if (steps.Length is < 1 or > 80 || floor < input.Initial || normal < floor || normal > input.Quality
            || steps[^1].Progress < input.Progress || seconds < 2 * steps.Length || seconds > 3 * steps.Length
            || (!string.IsNullOrEmpty(input.Custom) && input.Custom != string.Join(",", steps.Select(x => x.Id))))
            throw new InvalidDataException();
        int priorCp = input.Cp, priorProgress = 0;
        for (int i = 0; i < steps.Length; ++i)
        {
            var step = steps[i];
            // Reject a stale Trained Eye model before the Crafting Log spends materials.
            if (step.Id == 100283 && (i != 0 || step.Progress != 0 || step.Durability != input.Durability ||
                step.Cp != input.Cp - 250 || floor != input.Quality))
                throw new InvalidOperationException("Trained Eye prediction is inconsistent. Update Workshop before crafting.");
            if (step.Progress < priorProgress || step.Durability > input.Durability || step.Cp > priorCp
                || (i < steps.Length - 1 && (step.Durability == 0 || step.Progress >= input.Progress)))
                throw new InvalidDataException();
            priorCp = step.Cp;
            priorProgress = step.Progress;
        }
        return new(floor, normal, seconds, steps);
    }

    // Called on a worker thread. Use the exact binary built with this plugin,
    // never a path from preferences or the clipboard. No command shell.
    internal static CraftPrediction Run(string directory, CraftInput input, int timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, "assets", "SentinelSolver.exe");
        if (!File.Exists(path) || Digest.Length != 64)
            throw new InvalidOperationException("Raphael is unavailable. Reinstall the official Workshop package.");
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!string.Equals(Digest, Convert.ToHexString(SHA256.HashData(file)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Raphael integrity check failed. Reinstall Workshop.");
        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        start.Environment["RAYON_NUM_THREADS"] = "1";
        foreach (int v in new[] { input.Progress, input.Quality, input.Durability, input.BaseProgress,
            input.BaseQuality, input.Level, input.Cp, input.Initial, input.Target })
            start.ArgumentList.Add(v.ToString(CultureInfo.InvariantCulture));
        foreach (var csv in new[] { input.Allowed, string.IsNullOrEmpty(input.Custom) ? "0" : input.Custom })
        {
            if (csv.Length is 0 or > 700 || csv.Any(c => !char.IsAsciiDigit(c) && c != ','))
                throw new InvalidDataException();
            start.ArgumentList.Add(csv);
        }
        token.ThrowIfCancellationRequested();
        using var p = Process.Start(start) ?? throw new InvalidOperationException("Raphael could not start.");
        var clock = Stopwatch.StartNew();
        try
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            while (!p.WaitForExit(100))
            {
                token.ThrowIfCancellationRequested();

                if (clock.Elapsed.TotalSeconds > Math.Clamp(timeout, 5, 90))
                    throw new TimeoutException("Raphael reached the solve time limit. Retry with another profile.");
                long bytes;
                try { p.Refresh(); bytes = p.PrivateMemorySize64; }
                catch (InvalidOperationException) when (p.HasExited) { break; }
                catch (System.ComponentModel.Win32Exception) when (p.HasExited) { break; }
                if (bytes > 768L * 1024 * 1024)
                    throw new InvalidOperationException("Raphael reached its memory budget. Lower the quality target.");
            }
            token.ThrowIfCancellationRequested();
            var line = p.StandardOutput.ReadToEnd();
            if (line.Length > 4096 || p.ExitCode != 0 && !line.StartsWith("ERR ",StringComparison.Ordinal))
                throw new InvalidDataException();
            return Parse(input, line);
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(); }
            catch (InvalidOperationException) when (p.HasExited) { }
        }
    }
}

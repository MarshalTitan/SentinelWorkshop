using GearsetFlag = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule.GearsetFlag;

namespace SentinelWorkshop;

internal static class GearTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool passed, string label)
        {
            if (!passed) throw new InvalidDataException("Gearset · "+label);
            ++checks;
        }
        var journal = new Journal();
        byte[] jobs =
        [
            Feature.UsableGearJob(9, GearsetFlag.Exists | GearsetFlag.MainHandMissing),
            Feature.UsableGearJob(9, 0),
            Feature.UsableGearJob(9, GearsetFlag.Exists),
            10, 9, 16, 19
        ];
        int Choose(uint job = 9, bool automatic = true) =>
            Feature.SelectGearset(journal, job, automatic, (9u, 4), jobs);

        Check(jobs[0] == 0 && jobs[1] == 0 && jobs[2] == 9, "skip missing main hands and empty sets");
        Check(Choose() == 4, "restore original BSM after gathering");
        Check(Choose(10) == 3, "different crafter for an intermediate");
        Check(Choose(8) < 0 && Choose(16) < 0 && Choose(19) < 0, "no invented, gatherer or combat set");
        Check(!journal.AutoGear && journal.Gearsets.Count == 0, "automatic order does not change preferences");
        jobs[4] = 10;
        Check(Choose() == 2, "revalidate remembered slot and use first usable saved set");
        journal.Gearsets[9] = 5;
        Check(Choose() < 0, "stale assignment never falls back");
        journal.Gearsets[9] = 1;
        Check(Choose() < 0, "assigned main hand missing");
        journal.Gearsets[9] = 101;
        Check(Choose() < 0, "assignment outside valid slots");
        jobs[4] = 9;
        journal.Gearsets[9] = 3;
        Check(Choose() == 2, "configured number takes priority over remembered set");
        Check(Choose(automatic:false) < 0, "ordinary start respects disabled switching");
        journal.AutoGear = true;
        Check(Choose(automatic:false) == 2 && Choose(10, false) < 0, "ordinary start requires assignment");
        journal.Gearsets[19] = 7;
        Check(Choose(19) == 6, "configured combat set still works");
        Console.WriteLine($"Gearsets · {checks} checks passed");
    }
}

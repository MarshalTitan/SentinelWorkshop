# Sentinel Workshop

Use `/sworkshop` to open the production dashboard. Orders, templates, material rules, rotations, shopping lists, scrip profiles and session history are saved per character. The window uses SentinelCore's Obsidian and Modern 2 themes. The installer includes the shared assemblies, solver and license notices.

**Supervise production.** Start from Dashboard or Gathering. Stop at any time with `/sworkshop stop`. A stop cancels Workshop's pending solver and provider jobs and releases control. Finish any already-started synthesis or confirmation yourself, then check inventory before resuming. Workshop never discards, sells or destroys items to recover bag space.

## Gather and craft one order

1. Save the gathering and crafting gearsets you need in the game. Check GatherBuddy Reborn's **Use vnavmesh** option. For a direct trip to the inn, turn off its optional return home when done. Set the preferred inn in Workshop Settings or leave **Any available** selected.
2. If Artisan is loaded, finish its tasks and choose **Unload Artisan** on Dashboard. This requests a temporary Dalamud override until game restart. Use **Plugins → Restore Artisan** after production to reload it sooner. If switching is unavailable, use the Dalamud installer. Workshop can gather and travel with idle Artisan loaded, then waits in the room until it is unloaded.
3. Review **Ingredients** before starting. If you want to use HQ intermediates when normal stock runs out, choose **Normal first, then HQ**. This is the saved ingredient policy. Custom rotation overrides still apply. Non-stacking collectables may require multiple batches. Free space and resume at the bag reserve or use a configured scrip profile.
4. Choose **Gather + craft** for the first order, including one already waiting on materials. This click authorizes gathering, local inn travel and crafting gearsets for this order only. It leaves your saved switches unchanged. Pause, Stop, reload and completion end this authorization. Select the button again to continue. **Start** and **Resume** use the saved settings for the queue.

The material source **Auto** selects a route. A regular start still needs gathering enabled on Gathering and travel and gearset permissions in Settings. Gather + craft respects manual sources, minimum quantities, protected materials, budgets and any separate permissions for storage, shopping and hunting. Unsupported ingredients remain on Materials with the reason for waiting.

Workshop sends bag targets for supported shortages to GatherBuddy. It verifies the matching run result and the current inventory, recalculates the order, then requests Lifestream once all raw ingredients are present. It checks the inn independently and rechecks inventory after travel. A configured crafting gearset takes priority. Without an assignment, Gather + craft prefers the starting crafter's saved gearset, then a valid set for the required job. A stale assignment needs correction. The game must confirm the job before Raphael or a custom rotation can start.

## First order

1. In **Settings**, set a free-slot reserve, repair threshold and Dark Matter reserve. Optional gearset numbers use the game's 1-based numbering. Equip each required job manually if automatic switching is off.
2. Open **Recipe browser**. Select the recipe, choose quantity or target inventory, set quality requirements and preview the materials. Save a template for repeat orders. In **Orders**, drag handles or use the arrow controls to change priority.
3. Check **Materials** for the combined reservations. Select individual ingredients to change methods, protect them, keep a minimum or choose alternate intermediate recipes. A protected ingredient stops the plan. Recheck the plan after changing an order. The dashboard runs the first order before taking the next one.
4. Pause competing automation. Choose **Gather + craft** for one order or **Start** for the saved queue settings. Check the current action on Dashboard. Missing ingredients and unverified transfers hold the order for review.
5. Use **History** for individual sessions and UTC day, week or month totals. Workshop retains the most recent 500 sessions per character. `/sworkshop overlay` shows or hides the compact, movable tracker.

The planner expands live recipe rows, including shards, crystals and clusters. It rounds up each synthesis by its yield, carries intermediate surplus to later orders and allocates each available bag unit once. Inventory changes invalidate the active plan. Maintain-quantity orders include eligible stock currently in bags. Fixed-quantity orders credit confirmed production. Large, invalid or circular dependency trees stop with a visible explanation.

[Crafting and Raphael](Crafting/README.md) covers previewing, custom rotations, import, solver selection, simulation limits and the included worker. The default material policy uses normal-quality inputs. The planner counts HQ ingredients in bag availability, so check your material policy if the Crafting Log cannot select the requested inputs. Every synthesis requires a supported inn territory, matching room classification, job, materials, space, current equipment checks and a validated rotation. The game can still reject a recipe or action.

## Acquisition and optional providers

| Route | Operation and limits |
|---|---|
| Storage | Sentinel Inventory supplies remembered locations. Open the appropriate saddlebag or select the retainer and open its inventory at a bell. Storage locates visible bells. The optional retrieval switch allows live whole-stack moves into empty bag slots. The source, destination and bag delta all have to match. Split oversized stacks manually. Equipment, armoury, crystals, modified gear and uncertain containers stay manual. |
| Gathering and fishing | Enable GatherBuddy Reborn's automation API v1. Workshop checks item support and hands over an exclusive temporary target list with existing stock included. The provider controls gearsets, GP, gathering skills, timed windows, travel, flight and fishing. Its unlocks, list scheduling and capabilities determine coverage. Configure it before starting. Workshop credits actual inventory changes. |
| Monster farming | Select a mapped ingredient and monster, verify the location, enter a combat job and hostile PvE action IDs in priority order, then enable local combat. Travel to the mapped area first. Workshop checks nearby matching, targetable, unengaged combatants. Optional vnavmesh ground approaches stop on failure. The player handles cross-zone travel and complex rotations. |
| Companion | Enable Gysahl Greens and optionally choose a stance. Workshop checks the companion timer and inventory, attempts a summon when permitted and waits for confirmation. Configure whether to continue alone. |
| Vendor ingredients | Select Exchange on the material and authorize a matching shopping entry with the Order ingredient trigger, correct currency, quantity, spending limit and reserve. Enable approved material requests and set a total gil budget. |
| Inn travel | Lifestream's local inn shortcut supports a preferred location and optional alternative. Workshop checks arrival independently. Unknown rooms, interruptions or timeouts stop progress. |
| Repairs | Sentinel Hub Readiness owns automatic repairs. Workshop monitors equipped gear, yields control for repairs and requires an observed recovery before continuing. Grade 8 Dark Matter must cover the damaged pieces and configured reserve. Without Hub, repair manually. |
| Coordination | Workshop checks S Rank Sentinel, Train, Artisan, GatherBuddy and Lifestream busy providers and uses SentinelCore's shared activity lease. Pause Leves and Scheduler and confirm in Plugins when loaded. They lack a compatible ongoing busy signal. Keep other movement, combat and inventory automation idle throughout production. |

Providers are optional for planning and ordinary crafting. An enabled route may require its specific provider. Use **Plugins** to review dependencies. Atlas can open an ingredient search. Hub supports discovery, dashboard summaries, Quick Launch, settings and Profiles.

## Collectables and shopping

Choose **Collectables**, select the craftable or gatherable item and choose a scrip profile. Fetch a matching appraisal in Exchange, select its shop and currency, check rating tiers, and set the batch, space and stopping limits. Gathering profiles count eligible additions after the baseline. GatherBuddy determines the gathering rotation. Below-tier results require review. Scrip profiles require Sentinel Exchange. Ordinary collectables can also be crafted without a profile.

Create named lists in **Shopping lists** and search supported Exchange offers. Select each vendor and currency explicitly. Set each entry's quantity, reserve and total limit before enabling it. Fixed quantities count fulfilled purchases through later consumption. Maintain mode uses current holdings. Whole offer increments are required. Partial quantities need separate approval. Lists support threshold, cap avoidance, after-batch, affordability, end-of-run and material triggers.

Before each handoff, Workshop persists a unique request and releases its activity lease. Travel to the appropriate vendor or appraiser and approve the request in Exchange. Follow the displayed in-game instructions. Exchange checks expected payouts against the available currency room and verifies item and currency deltas. Only matching confirmed receipts update the counters. Gross earnings stay separate from purchases. A full or risky cap pauses submissions until an approved purchase can free space or the user intervenes. Production checks capacity between operations, submits early as needed and can return to an inn before the next craft.

After interruption, open **Shopping lists** and check the outstanding transaction. A status lookup reuses the same identifier. Review inventory and the Exchange ledger before clearing an unresolved request. Manual reconciliation disables the uncertain entry or removes the outstanding turn-in order. Recount before explicitly reauthorizing it. No request is replayed automatically on plugin load.

## Integration contracts

| IPC | Signature and purpose |
|---|---|
| `Sentinel.SentinelWorkshop.Summary.v1` | Returns a short production summary for Hub. |
| `Sentinel.SentinelWorkshop.Lookup.v1` | A result item ID opens matching recipes and returns success. |
| `Sentinel.SentinelWorkshop.Drops.v1` | A map ID returns JSON sightings with item ID, monster name ID, map, level and map coordinates. |
| `Sentinel.SentinelWorkshop.RepairReserve.v1` | Returns the current Grade 8 Dark Matter reserve or zero when unavailable. |
| `Sentinel.SentinelExchange.Order.v1` | String request and response for search, appraisal lookup, balance, buy, turn-in, status and cancellation. |

## Development and validation

Build on Windows x64 with current Dalamud API 15 developer files, .NET 10, Python and Rust 1.94.0. Run the same commands as the pinned release workflow.

```powershell
python .github/package.py prepare
python Crafting/build.py
dotnet restore tests/Tests.csproj --locked-mode
dotnet build tests/Tests.csproj -c Release --no-restore
dotnet run --project tests/Tests.csproj -c Release --no-build
python .github/package.py check
```

The suite exercises synthetic 100-weapon planning, multi-output reservations, protected materials, transfers, Dark Matter, companion and loot guards, rating and currency accounting, ticket recovery, real native Raphael solves and ImGui pages at multiple resolutions and scales. A simulated 200-pliers order tests 454 crafting steps, absolute gathering targets, incomplete stock, inn arrival and a bag-space break. Test fixtures live exclusively in the test assembly.

Before using valuable materials, test a small live order. Check a stale retainer observation, both saddlebag tabs, one timed node, a single monster, companion stance and one inn craft. Verify a critical repair and automatic recheck. Exercise a low-value appraisal near the cap, cancellation, a restart with a pending request and a complete cycle with an authorized purchase. Check for frame-time changes with and without production active. These game-specific behaviors require live verification.

## Sources and notices

The local Raphael adapter, build identity and Apache-2.0 notices are documented in [Crafting](Crafting/README.md). Compatibility references include [GatherBuddy Reborn automation IPC](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn/blob/main/docs/AutomationIPC.md) under Apache-2.0, [Artisan IPC](https://github.com/PunishXIV/Artisan/blob/main/Artisan/IPC/IPC.cs) under BSD-3-Clause and [Lifestream](https://github.com/NightmareXIV/Lifestream). Workshop calls optional public IPC interfaces and ships its own orchestration. Forager informed the rotation editor workflow. No Minion runtime or private API is required.

Monster source observations derive from [FFXIV Teamcraft data](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft/tree/master/libs/data/src/lib/json) under MIT, copyright 2017 Flavien Normand. `DropTable.cs` includes the full notice, retained in the assembly. The snapshot includes 7,849 mapped sightings after filtering FATE-only entries. Map coordinates are approximate and loot is never guaranteed.

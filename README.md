# Sentinel Workshop

## Workshop 0.4.0.5

Built-in gathering, vendor trips and optional monster approaches can detour around obstacles, then mount and fly if travel preferences, the area and the character permit it. Appraiser and scrip desk walks stay on the ground. Workshop keeps the original time limits and rechecks the target before interacting.

## Workshop 0.4.0.1

- Per-order limits follow the entire Leves handoff, including resumed orders and additional products in the same batch.
- Workshop checks master book unlocks and required job levels before automatic spending. Cancelled material transactions require matching details, unchanged stock and gil, and confirmation that Exchange never dispatched a purchase.
- New tests cover interrupted Leves replanning, cross-character isolation and cancelled receipts.

## Workshop 0.4.0.0

- Pick an acquisition strategy when creating an order. Automatic is the default. Gather First can gather a craftable intermediate. Purchase First prefers eligible shops. Craft First uses feasible recipes first. Lowest Cost prefers self-sourcing and compares known shop costs. Fastest Completion compares estimated production time with local and remote stops. Self-Sufficient blocks material purchases. Custom relies on Materials overrides. A pinned recipe or source wins.
- Open **Material vendors** in Workshop or Hub for this character. Set the master shopping limit, order and session limits, unit ceiling, minimum wallet and fare ceiling before enabling both approved materials and automatic NPC purchases. Travel is another opt-in. Set a stricter price under Materials. A saved material wish retains its own manual review, including disabled entries. The session ledger survives reloads. New session resets only the session ledger. The existing shopping and order limits remain.
- Start runs the queue with saved gathering, inn, gear, hunting and storage permissions. Gather + craft is the one-order shortcut. Configure automatic turn-ins and optional queue continuation separately. Keep Artisan idle and unloaded for synthesis. A linked Leves order must also permit its requested actions and budget.
- Workshop plans from carried items, retrieves verified unmodified whole stacks, and checks accessible storage before buying. Automatic saddlebag opening requires the storage switches and a known location. Select a retainer manually at a bell. Monster farming requires a configured nearby target, combat job and actions on its map. Built-in gathering handles ordinary supported mining and botany sites. External GatherBuddy routes have independent travel controls.
- Automatic ingredient purchases support fixed gil counters marked eligible by Exchange. Scrip rewards retain their separate controls. Market Board, token and other unsupported purchases require manual work. Workshop verifies the live NPC, releases travel, persists the ticket, and checks both bag gain and wallet debit against Exchange. Uncertain transactions remain blocked in Shopping lists. Never repeat a purchase manually while a transaction is outstanding.
- With the automatic gil policy active, Workshop reserves maximum supported travel fares before dispatch, including the maximum available fare for the inn shortcut. A discount, free ticket or failed dispatch can leave a conservative reserve. Reservations and actual NPC debits are shown separately. Unknown or inaccessible routes pause or fall back to permitted sources.
- Core 0.11.0.1 synchronizes appearance through Hub. Appearance imports do not change permissions. The production simulation exercises two shops and recovery after submission. Native menus, movement, synthesis and wallet timing require supervised game validation.

## Workshop 0.3.0.1

If Leves was interrupted before Workshop received an order, use **Cancel** in Leves. Workshop records the cancellation for the current character once it verifies that no linked order or Exchange request is outstanding. A missing response alone never cancels an order. Resume and status checks retain the saved outcome.

Prepare [Leve deliveries](#leve-deliveries) across crafting jobs. Review the production queue, source rules, settings, rotations and progress either in Workshop or in Sentinel Hub. Both windows operate on the same character journal.

## MappingTheRealm

Workshop uses MappingTheRealm for built-in gathering, local monster approaches, appraisal and scrip trips. Use **Test MTR** on the card to refresh its connection status. Built-in routes need no compatibility bridge.

Open **Plugins → MappingTheRealm**. If MTR is missing, use **Copy Puni.sh repository** to add `https://love.puni.sh/ment.json` to Dalamud and install [MappingTheRealm](https://github.com/PunishXIV/MappingTheRealm) 2.0 or later. Once installed, the card shows **Open Settings** and indicates when MTR needs enabling or updating in Dalamud.

- Built-in gathering checks the node identity, ground position and path before approaching. Mounted routes consider flight readiness and landing support. Local monster approaches stop within the configured range.
- Workshop reserves movement for each gathering, hunting, delivery or travel leg. It releases control for maintenance, crafting and Exchange transactions. Appraisal and scrip trips retain live NPC, menu, currency and inventory checks. Synthesis and shopping approvals are unchanged.
- Keep Lifestream for teleports and inn shortcuts. If a trip is interrupted, check Lifestream before restarting. Its global abort cannot identify which caller owns a task. Market and retainer sources still require the appropriate shop or storage window.
- Optional [GatherBuddy Reborn 7.5.8.31](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn/blob/7.5.8.31/manifest.json) uses legacy navigation for its automatic gathering. Keep its vnavmesh setup until compatibility is verified. Manual gathering and crafting remain available independently.

## Install or update

In **Dalamud Settings → Experimental → Custom Plugin Repositories**, add `https://raw.githubusercontent.com/MarshalTitan/Sentinel/main/repo.json` once and save. Open `/xlplugins`, search for **Sentinel Workshop** and choose **Install** or **Update**. The package includes its SentinelCore libraries.

To rebuild an installed version, open the [release tags](https://github.com/MarshalTitan/SentinelWorkshop/tags) and check out `v` followed by the four-part version shown in Dalamud. Use the dependency files and [validation workflow](.github/workflows/release.yml) from that tag.

## Version 0.2.0.1

The release now requires two independent builds to produce identical installers. The solver uses reproducible Windows linking and the managed plugin still verifies its SHA-256 before execution. Order behavior, preferences and existing queues are unchanged.

Queue your recipes and use **Review costs** or `/sworkshop costs` before starting. Refresh quotes after changing the queue or stock. Workshop checks the first 128 distinct results and ingredients with Inventory and Exchange. Open Inventory and Exchange first if a lookup returns unknown. Prices entered in Inventory and total expected teleport gil are estimates. Set the trip to zero only for a free trip. The cash estimate uses the cheapest simple gil bundle for each Exchange input, does not establish vendor access and excludes fees, labor and carried materials. The actual purchase line uses confirmed shopping receipts.

Capacity is the first recipe’s maximum output using current bags and recursive crafting after other orders’ allocations and minimums. Storage readings remain advisory until the game verifies a transfer. The built-in gathering planner puts local sites first and favors regions serving several materials. Work times cover planned syntheses and known gathering routes for the current batch. They use up to 12 successful runs per recipe or the editable seconds per unit. History separates actual elapsed time and verified material consumption. Incidental or ambiguous changes are excluded when the delta does not match the recipe exactly.

Use `/sworkshop restock` to set per-character minimums, targets, allowed methods and confirmation preferences. Below the minimum Workshop chooses an allowed recipe, then ordinary gathering, then an enabled Material shopping entry. Automatic enrollment stages one order in an empty queue. It never starts production or accepts a purchase. Removed orders require another explicit request until stock first recovers. Use an approved start through Workshop or Hub. Scheduling and status use the same existing workflow checks. A purchase needs a compatible enabled entry with the correct currency, quantity, vendor and spending limits. Both entry and rule limits apply to the entry’s cumulative spend. The stricter reserve applies, along with the Workshop gil limit and Exchange’s own safeguards.

Optional SentinelCore services expose order recommendations, item lookup, safe display and estimate preferences, live synthesis readings, aggregate counters and brief item evidence to installed local plugins. Report Issue opens Rewind. No game account or message content is shared.

Workshop keeps the Crafting Log open for consecutive copies of the same recipe. This works for subcrafts and final items without a new setting. Each synthesis still gets fresh ingredient, gear, solver and inventory checks. Choose **HQ first, then normal** to use HQ intermediates as they become available.

Use `/sworkshop` to open the production dashboard. Orders, templates, material rules, rotations, shopping lists, scrip profiles and session history are saved per character. The window uses the shared SentinelCore themes. The installer includes the shared assemblies, solver and license notices.

**Supervise production.** Use `/sworkshop stop` to stop Workshop and release control. Workshop requests cancellation of its own pending jobs. An action already sent to the game may still complete. Check open prompts, inventory and any pending Exchange receipt before resuming. Workshop never discards, sells or destroys items to recover bag space.

## Gather and craft one order

1. Save the gathering and crafting gearsets you need in the game. Enable MappingTheRealm 2.0+ for movement and Lifestream for cross-zone gathering and inn travel. In **Settings**, choose an inn or leave **Any available** selected. Review the provider on **Gathering**.
2. If Artisan is loaded, finish its tasks and choose **Unload Artisan** on Dashboard. This requests a temporary Dalamud override until game restart. Use **Plugins → Restore Artisan** after production to reload it sooner. If switching is unavailable, use the Dalamud installer. Workshop can gather and travel with idle Artisan loaded, then waits in the room until it is unloaded.
3. Review **Ingredients**. To prioritize HQ stock at every stage, choose **Use HQ first** on the paused dashboard. New characters start with **HQ first, then normal**. Existing characters retain their saved policy. This setting can consume HQ stock already in your bags. Custom rotation material overrides still apply.
4. For a fixed-quantity collectable without a profile, **Gather + craft** defaults to **Until scrip cap**. This authorizes automatic hand-ins. Choose **Keep in bags** to retain the output. Review [collectable delivery and spending](#collectable-delivery-and-spending) before selecting a shopping list.
5. Choose **Gather + craft** for the first order, including one already waiting on materials. This authorizes gathering, paid teleports, inn travel and crafting gearsets for this order only. Your saved automation switches stay unchanged. Pause, Stop, reload and completion end this run. Select the button again to continue. **Start** and **Resume** use saved permissions for regular crafting. Profiles with automatic turn-ins use their own delivery settings.

The material source **Auto** selects a route. A regular start still needs gathering enabled on Gathering and travel and gearset permissions in Settings. Gather + craft respects manual sources, minimum quantities, protected materials, budgets and any separate permissions for storage, shopping and hunting. Unsupported ingredients remain on Materials with the reason for waiting.

Workshop verifies inventory gains and recalculates shortages before requesting a Lifestream inn trip. If you hold 2,030 Fire Crystals and need 388 more, the bag target is 2,418. Once all raw materials are present, Workshop verifies the inn independently and checks inventory again after travel. A configured crafting gearset takes priority. Without an assignment, Gather + craft prefers the starting crafter's saved gearset, then a valid set for the required job. A stale assignment needs correction. The game must confirm the job before Raphael or a custom rotation can start.

## Gather items without crafting

Open **Gathering → Gather items**, search by name or exact item ID, choose a quantity and queue the item. On **Dashboard**, start the order. The quantity counts new items. Existing stock sets the starting point. If you reach the bag reserve, close the gathering window, free space and resume. Verified progress stays with the order even if you moved a stack. These orders do not request purchases, appraisals or inn travel. Use **Collectables** for rated items.

| Gathering provider | How Workshop uses it |
|---|---|
| **Built-in first** | Looks for an eligible local or reachable Miner or Botanist route. Falls back to GatherBuddy Reborn when no built-in route can start and the provider is available. A failed or interrupted run stops for review. |
| **Built-in only** | Uses ordinary, visible, stackable field items. Requires MappingTheRealm and an eligible job with a usable saved gearset. Cross-zone routes need Lifestream and an attuned aetheryte. Check tools, level, perception, teleport costs and the Gathering Log. |
| **GatherBuddy only** | Uses GatherBuddy Reborn automation API v1. Configure gathering gearsets, **Use vnavmesh**, GP policy, routes and unlocks there. Disable **Home when done** for a direct handoff to Workshop's inn trip. |

The built-in route checks live node IDs, the selected item and inventory changes. It can use Prospect or Triangulate, mount for longer approaches and fly where unlocked. It stops if it cannot verify the target, route or interaction. Land and pause other navigation before starting. Hidden, timed, ephemeral and collectable nodes, fishing and spearfishing need a supported GatherBuddy route. Fishing also requires GatherBuddy's fishing data opt-in, AutoHook and the appropriate bait or equipment. A listing in the item browser alone does not guarantee a usable route.

## First order

1. In **Settings**, set a free-slot reserve, repair threshold and Dark Matter reserve. Optional gearset numbers use the game's 1-based numbering. Equip each required job manually if automatic switching is off.
2. Open **Recipe browser**. Select the recipe, choose quantity or target inventory, set quality requirements and preview the materials. Save a template for repeat orders. In **Orders**, drag handles or use the arrow controls to change priority.
3. Check **Materials** for the combined reservations. Select individual ingredients to change methods, protect them, keep a minimum or choose alternate intermediate recipes. A protected ingredient stops the plan. Recheck the plan after changing an order. The dashboard runs the first order before taking the next one.
4. Pause competing automation. Choose **Gather + craft** for one order or **Start** for the saved queue settings. Check the current action on Dashboard. Missing ingredients and unverified transfers hold the order for review.
5. Use **History** for individual sessions and UTC day, week or month totals. Workshop retains the most recent 500 sessions per character. `/sworkshop overlay` shows or hides the compact, movable tracker.

The planner expands live recipe rows, including shards, crystals and clusters. It rounds up each synthesis by its yield, carries intermediate surplus to later orders and allocates each available bag unit once. Inventory changes invalidate the active plan. Maintain-quantity orders include eligible stock currently in bags. Fixed-quantity orders credit confirmed production. Large, invalid or circular dependency trees stop with a visible explanation.

[Crafting and Raphael](Crafting/README.md) covers material selection, quality targets, rotation previews and solver limits. Raphael aims for full quality on each HQ-capable intermediate. Turn on **Require 100% HQ subcrafts** to pause if the predicted minimum falls short. The separate final HQ requirement applies to ordinary HQ-capable items. Crafted collectables use ratings, and scrip farms target the maximum while enforcing the configured minimum. Every synthesis requires a verified inn, matching job, materials, space, equipment checks and a validated rotation. The game can still reject a recipe or action.

## Acquisition and optional providers

| Route | Operation and limits |
|---|---|
| Storage | Sentinel Inventory supplies remembered locations. Open the appropriate saddlebag or select the retainer and open its inventory at a bell. Storage locates visible bells. The optional retrieval switch allows live whole-stack moves into empty bag slots. The source, destination and bag delta all have to match. Split oversized stacks manually. Equipment, armoury, crystals, modified gear and uncertain containers stay manual. |
| Gathering and fishing | The selected provider handles supported shortages. GatherBuddy receives an exclusive temporary list of absolute bag targets excluding retainers. Its own settings control routes, gearsets, GP, gathering skills, timed windows, movement and fishing. Workshop verifies the matching completed run and rereads inventory. |
| Monster farming | Select a mapped ingredient and monster, verify the location, enter a combat job and hostile PvE action IDs in priority order, then enable local combat. Travel to the mapped area first. Workshop checks nearby matching, targetable, unengaged combatants. Optional MappingTheRealm approaches start on foot and can recover blocked routes before stopping. The player handles cross-zone travel and complex rotations. |
| Companion | Enable Gysahl Greens and optionally choose a stance. Workshop checks the companion timer and inventory, attempts a summon when permitted and waits for confirmation. Configure whether to continue alone. |
| Vendor ingredients | Select Exchange on the material and authorize a matching shopping entry with the Order ingredient trigger, correct currency, quantity, spending limit and reserve. Enable approved material requests and set a total gil budget. |
| Inn travel | Lifestream's local inn shortcut supports a preferred location and optional alternative. Workshop checks arrival independently. Unknown rooms, interruptions or timeouts stop progress. |
| Repairs | Sentinel Hub Readiness owns automatic repairs. Workshop monitors equipped gear, yields control for repairs and requires an observed recovery before continuing. Grade 8 Dark Matter must cover the damaged pieces and configured reserve. Without Hub, repair manually. |
| Coordination | Workshop checks S Rank Sentinel, Train, Artisan, GatherBuddy and Lifestream busy providers and uses SentinelCore's shared activity lease. Workshop checks the workflow state of Leves and Scheduler. An older provider may need manual idle confirmation for local orders. A linked order requires Leves to stay in its waiting phase. Keep other movement, combat and inventory automation idle throughout production. |

Providers are optional for planning and ordinary crafting. An enabled route may require its specific provider. Use **Plugins** to review dependencies. Atlas can open an ingredient search. Hub supports discovery, dashboard summaries, Quick Launch, settings and Profiles.

## Collectable delivery and spending

For a fixed-quantity collectable craft without a profile, review **Gather + craft turn-ins** on Dashboard before choosing **Gather + craft**. To change it later, pause production and resolve any pending Exchange transaction first.

| Selection | What happens |
|---|---|
| **Until scrip cap** | The default. Workshop submits eligible copies at the end of a batch or when you reach the bag reserve. It waits before a payout could exceed the live cap. Automatic reward purchases stay off. |
| **Keep in bags** | Retain the results. Each collectable occupies a slot. Free space and restart the order when you reach your reserve. You can craft this way without Exchange. |
| **Spend · list** | Allows the selected list's approved automatic rewards for the matching scrip currency. If nothing qualifying can free enough room, Workshop waits at the cap. |

**Automatic turn-ins** need a compatible Sentinel Exchange, Lifestream and MappingTheRealm. Complete *Inscrutable Tastes*, attune to Revenant’s Toll in Mor Dhona, unlock the relevant shops and verify the appraisal. Use fixed quantities and collectability targets. Maintain-inventory and HQ requirements are incompatible with automatic delivery.

Move unrelated copies of the same collectable out of your bags before starting. Keep the order's outstanding copies in your bags through pauses and restarts. Workshop checks the exact count and every rating, then travels to the verified Collectable Appraiser and submits one copy per receipt. A missing appraisal, mismatched count, low rating or unrecognized shop stops the order for review. Delivery keeps at least one free slot and reserves an additional slot when a spending list is selected, subject to the inventory limit.

When there is too little room for the next payout, spend enough of that currency manually and close the shop. A running order checks the balance again and resumes once there is room. After the outstanding batch is verified, Workshop returns to gathering or the inn if more production is due.

### Repeating and gathered collectables

1. Open **Collectables** and choose a crafted or gathered item. Use **Scrip farm** for a repeatable craft. A gathered collectable opens the profile editor directly. All scrip profiles require Sentinel Exchange.
2. Choose **Appraisers** and verify the currency, shop and rating tiers. Set the minimum rating, batch size and free-slot reserve. Gathered profiles count eligible additions after the initial inventory snapshot. GatherBuddy handles the gathering rotation. Check the selected gathering provider and permissions.
3. Enable **Automatic turn-ins in Mor Dhona** for the supervised route. With this switch off, travel to the appropriate vendor or appraiser yourself and review requests in Exchange. Follow its instructions for any manual confirmation.
4. Set limits for cycles, gross earnings, total turn-ins or elapsed minutes. Zero disables that limit. Zero cycles repeats until another condition or a manual stop. A profile can also stop when its list is complete. Save the profile, queue it in **Scrip farming** and start it on Dashboard.

### Authorize automatic rewards

**Automatic purchases can use scrips already in your wallet.** The minimum balance protects the amount you want to keep. The total spend limit applies to the entry across runs.

1. Choose **Rewards** on Dashboard or **Choose rewards** in a profile. Select or create a named shopping list. The automatic filter shows supported Revenant’s Toll rewards. Check the vendor, item, currency, price and available room. Automatic purchases support eligible stackable, non-unique goods sold one item per unit for one scrip currency. Permanent unlocks, gil purchases and multi-currency trades stay outside this route.
2. Set **Quantity**, **Minimum balance** and **Total spend limit**. Fixed quantity counts purchases even after consumption. **Maintain inventory quantity** uses current holdings. Requests are limited to 99 units. Enable **Allow partial purchases** to split a larger quantity or permit smaller affordable purchases.
3. Enable **Authorize this shopping entry** and **Allow automatic scrip purchases**. Choose a trigger. **Avoid cap** acts before overflow. **Currency threshold** also acts at the configured percentage, 90% for a direct order. **Affordable**, **After batch** and **End of run** run at their respective delivery checks. The latter two may leave a cap pause for you to resolve.
4. Select **Spend · list** on the order or choose **Spend scrips on approved rewards in this list** in the profile. Review the list after changing it. Workshop rechecks the live price, currency, stock and permitted quantity at the Scrip Exchange before submitting a request.

Regular **Shopping lists** also support manually reviewed offers, whole offer increments, skipping owned unlocks and the **Order ingredient** trigger. Ingredient requests require separate material approval. Each handoff saves a unique request and releases Workshop's activity lease. Only matching confirmed item and currency changes update counters. Gross earnings remain separate from spending.

After interruption, open **Shopping lists** and check the outstanding transaction. A status lookup reuses the same identifier. Review inventory and the Exchange ledger before clearing an unresolved request. Manual reconciliation disables the uncertain entry or removes the outstanding turn-in order. Recount before explicitly reauthorizing it. No request is replayed automatically on plugin load.

## Integration contracts

| IPC | Signature and purpose |
|---|---|
| `Sentinel.SentinelWorkshop.LeveBatch.v1` | A JSON request and response use a batch GUID and active character. Actions are Preview, Start, Status, Pause, Resume and Cancel. Targets are absolute eligible bag totals. Preview separates quantities held, stored, reserved, planned and short. A negative estimate means unknown. |
| `Sentinel.SentinelWorkshop.Reserved.v1` | Returns JSON item IDs and protected quantities for the current character. An empty string means inventory or the plan is unavailable. |
| `Sentinel.SentinelWorkshop.Production.v1` | Returns progress, numeric counters, batch state and a fixed diagnostic category. A counter of −1 means unavailable. |
| `Sentinel.SentinelWorkshop.DrawHub.v1` | Accepts a page name or an empty string to keep the current page. Returns whether Workshop drew the embedded controls. |
| `Sentinel.SentinelWorkshop.Summary.v1` | Returns a short production summary for Hub. |
| `Sentinel.SentinelWorkshop.Lookup.v1` | A result item ID opens matching recipes and returns success. |
| `Sentinel.SentinelWorkshop.Drops.v1` | A map ID returns JSON sightings with item ID, monster name ID, map, level and map coordinates. |
| `Sentinel.SentinelWorkshop.RepairReserve.v1` | Returns the current Grade 8 Dark Matter reserve or zero when unavailable. |
| `Sentinel.SentinelWorkshop.ApproveExchange.v1` | Accepts JSON and returns a Boolean. Exchange checks the active order, ticket, counter and matching amounts before an automatic action. |
| `Sentinel.SentinelExchange.Order.v1` | JSON request and response for search, appraisal lookup, balance, buy, turn-in, status and cancellation. The supervised route uses `deliveryInfo`, `deliver` and `restock`. |

## Development and validation

Use a clean Windows x64 Git checkout with .NET SDK 11.0.101, the .NET 10 targeting pack and runtime from SDK 10.0.405, Python 3.12, MSVC and Rust 1.94.0. The [workflow](.github/workflows/release.yml) downloads and verifies the [pinned API 15 archive](https://raw.githubusercontent.com/goatcorp/dalamud-distrib/ab5a79e4759de309924415f2c11ebb7a3f870793/latest.zip). Unpack those references into a fresh directory, set DALAMUD_HOME to that location and use the commands below. The check normalizes ZIP metadata and verifies the embedded Git revision. The final package is `bin/Release/SentinelWorkshop/latest.zip`.

```powershell
python .github/package.py prepare
rustup toolchain install 1.94.0 --profile minimal
$env:RUSTUP_TOOLCHAIN = "1.94.0"
python Crafting/build.py
dotnet restore tests/Tests.csproj --locked-mode
dotnet build tests/Tests.csproj -c Release --no-restore
dotnet run --project tests/Tests.csproj -c Release --no-build
python .github/package.py check
```

The suite exercises synthetic 100-weapon planning, multi-output reservations, protected materials, transfers, Dark Matter, companion and loot guards, rating and currency accounting, ticket recovery, real native Raphael solves and ImGui pages at multiple resolutions and scales. A simulated 200-pliers order tests 454 crafting steps, absolute gathering targets, incomplete stock, inn arrival and a bag-space break. Other checks cover saved gathering orders, partial gains, node locations, slot verification, path ownership and the two Revenant’s Toll counters. Test fixtures live exclusively in the test assembly.

### In-game verification before using valuable materials

- Start with a small order. Test both a local and a cross-zone field node. Stop mid-run, free space, resume and confirm only verified gains count. Check one timed node with GatherBuddy.
- Check a stale retainer observation, both saddlebag tabs, one monster, companion stance, an inn craft, a second synthesis and a crafting job change. Verify a critical repair and automatic recheck.
- Test **Keep in bags**, a low-value appraisal near the cap, manual spending and resumption. Check a below-tier item, an extra copy and a missing appraisal. Confirm none is submitted without a verified match.
- Test an approved low-cost reward, its reserve and spending limit, cancellation and a restart with a pending receipt. Confirm no duplicate purchase or submission and verify the return trip.
- Verify Hub discovery, dashboard information, Quick Launch, settings and Profiles, then test independent use with Hub unavailable. Compare frame times with and without production active.

## Sources and notices

The local Raphael adapter, build identity and Apache-2.0 notices are documented in [Crafting](Crafting/README.md). Compatibility references include [GatherBuddy Reborn automation IPC](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn/blob/main/docs/AutomationIPC.md) under Apache-2.0, [Artisan IPC](https://github.com/PunishXIV/Artisan/blob/main/Artisan/IPC/IPC.cs) under BSD-3-Clause and [Lifestream](https://github.com/NightmareXIV/Lifestream). Workshop calls optional public IPC interfaces and ships its own orchestration. Forager informed the rotation editor workflow. No Minion runtime or private API is required.

Monster source observations derive from [FFXIV Teamcraft data](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft/tree/master/libs/data/src/lib/json) under MIT, copyright 2017 Flavien Normand. `DropTable.cs` includes the full notice, retained in the assembly. The snapshot includes 7,849 mapped sightings after filtering FATE-only entries. Map coordinates are approximate and loot is never guaranteed.

### Workflow supervision

Hub displays the current order, material coverage, estimated time when available and predicted quality. Start uses the existing order settings. Pause is available between crafts and outside transfers. Stop requests immediate cancellation of plugin actions and leaves the order in Workshop for review. It cannot undo an action already sent to the game. Existing provider checks and manual confirmations still apply. Rewind receives local numeric events without item or character names.

### Leve deliveries

1. Enable **Plugins → Allow Leves batches after local orders finish** for this character, then enable automatic Workshop production in Leves. Existing draft and single-order requests remain supported. A batch can wait behind your local orders. Start or complete those orders as usual. Only one linked batch can be pending per character.
2. Choose the required quantity, HQ policy, acquisition permissions and spending limits in Leves. Check your Workshop gearsets, source rules and inn settings. The linked request authorizes crafting job switches. Travel needs Leves teleport permission and a verified fare within both the per-teleport limit and the remaining budget. A zero Workshop allowance prevents paid trips and purchases. If Workshop cannot verify a safe fare, enter the inn yourself and resume. A pending travel or vendor authorization can continue to count against the budget after an interruption.
3. Workshop subtracts carried products and allocates materials once across the recipe tree. It checks yields, job levels, available gearsets, inventory reserves and minimum stock. If space is insufficient, reduce the batch in Leves. The preview uses estimated durations and approved vendor prices where available. Stored quantities come from Sentinel Inventory and can include earlier observations. They count as carried only after a verified transfer.
4. To retrieve storage items, enable storage in both plugins. **Storage → Open saddlebags for linked Leves batches** lets Workshop open and close its own saddlebag window. At a summoning bell, select the appropriate retainer and open its inventory. Only suitable whole stacks fitting the shortfall and reserve can move. Split larger stacks yourself. Retainer selection, equipment and crystal storage remain manual.
5. Workshop uses eligible built-in gathering routes first with the default provider preference. GatherBuddy controls its own travel spending, so linked orders cannot delegate to it. Prepare unsupported routes separately with a standalone gathering order. Select monster sources and travel to their area before local farming. A vendor request needs a matching, enabled gil offer and a Workshop material budget. Inspect any Exchange confirmation. Workshop makes no Market Board purchases.
6. Under **Rotations → Solver and ingredient settings**, choose whether to prefer or require HQ intermediates. **Reserve HQ ingredients for final crafts** limits subcrafts to NQ ingredients even with a custom rotation. Leves can separately protect existing HQ stock. An NQ-only order pauses if a synthesis produces HQ. Workshop revalidates the current stats and ingredients for each craft and checks the actual result before continuing.
7. Watch progress in **Plugins**, Hub or Leves. Leves retains control of acceptance and delivery. Workshop checks carried products before completing the batch and stops when it observes the selected job reaching the target. After a reload, resume through Leves so it can reconcile the saved batch and bag contents. To abandon a paused batch, resolve any Exchange receipt and use **Cancel Leves batch**. This keeps acquired items and unrelated orders intact.

## 0.4.0.2 · Appearance

Embedded Workshop controls follow the current Hub theme and text scale. Crafting, orders and permissions are unchanged.

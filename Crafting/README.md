# Crafting in Workshop

## Before starting an order

Equip the crafting job and open a recipe in the Crafting Log. Select the materials you intend to use. On the Rotations page, choose **Preview Raphael** or **Preview custom**. This only reads the recipe, runs a simulation and shows the expected steps and quality. It never starts a craft or changes the selected materials.

## HQ ingredients and quality targets

New characters start with **HQ first, then normal**. Updates preserve the ingredient setting for each existing character. Pause the order and choose **Use HQ first** on Dashboard to switch once. This uses HQ stock already in your bags as well as new HQ outputs. If a recipe needs three ingots and only two are HQ, Workshop selects both HQ ingots and one normal ingot. **Normal first, then HQ** saves HQ stock until normal stock runs out. **Normal quality only** never selects HQ stock.

The same policy applies to each synthesis, including an intermediate made from another intermediate. A custom rotation can override it. Imported rotations start with normal-only inputs. The dashboard shows the effective selection during synthesis and counts confirmed HQ intermediates. The solver reads the selected materials and starting quality from the Crafting Log before each craft.

Raphael targets full quality on HQ-capable subcrafts, even with a fast final recipe. If full quality is out of reach it seeks the best quality it can achieve while completing the craft. For a stricter check, enable **Require 100% HQ subcrafts** on Dashboard or in **Rotations → Solver and ingredient settings**. Workshop pauses before spending materials if the predicted minimum falls short, and stops on an unexpected normal result. This setting affects newly crafted intermediates. It does not replace normal items already held or require HQ on recipes that cannot produce it.

Use **Maximum quality** for ordinary final items and **Maximum collectability** for collectables. Crafted scrip farm orders aim for maximum collectability while retaining their minimum rating and any Exchange threshold. The separate **Require 100% HQ final items** setting applies to HQ-capable final items. Predictions are estimates. Explicit speed, target and custom rotation choices remain available.

## Continuing a subcraft order

For consecutive copies of the same recipe, Workshop uses the Crafting Log that the game returns after synthesis. Each output must appear in your bags before the next craft starts. Workshop then rebuilds the plan, checks bag space and repairs, and verifies the selected recipe, materials, starting quality and gear again. The game still switches between the individual synthesis screen and the log.

Trained Eye spends 250 CP and preserves durability. For example, a 40-durability Molybdenum Ingot starting at 550 CP should show 40 durability, 300 CP, full quality and zero progress at step 2. Workshop checks these values before sending the next action.

Full quality still requires full progress. When Raphael predicts full quality after Trained Eye or another action, Workshop checks whether Basic Synthesis, Careful Synthesis or Groundwork can finish in one step. It uses the first verified option. If more work is needed, it keeps the remaining steps and checks again after each simulated action. Custom rotations keep their exact sequence.

During synthesis, an action request is sent once. If the game delays confirmation, Workshop checks the visible counters against the expected step, progress, durability and CP in the same window. It waits up to 15 seconds for confirmation and pauses if it cannot verify the action. Check History for the reason before resuming.

If you paused during synthesis, finish the open craft by hand and close the Crafting Log. Resume the existing order. Workshop counts the new item in your bags when it recalculates the remaining work. **Intermediate items** increases for verified subcrafts during the session. The main order counter increases only when the final item is produced.

Workshop checks the live crafting event and recipe data even when the Crafting Log clears its active ID. If all recipe IDs are absent, the localized item name must match exactly. Each action also requires the expected synthesis limits, step, progress, durability and CP. Workshop waits for the animation to finish and the step to advance. At a recipe change, repair, delivery, inventory limit or end of the order, Workshop can close the matching log once before leaving crafting mode. If the log stays busy, close it manually and resume.

Workshop checks both the territory identifier and the game's inn-room classification before starting synthesis and before each action. The supported territory IDs are 177, 178, 179, 429, 629, 843, 990 and 1205. Disable Artisan and other automatic crafting tools before starting an order. Workshop blocks a loaded Artisan to avoid competing inputs.

## Rotation selection

1. An explicit order assignment takes priority. An absent or ambiguous assignment pauses the order.
2. Automatic recipe matches take precedence over general profiles. For each group the most specific job, level, difficulty, durability and intermediate/final filters win. List order breaks ties.
3. Raphael solves when nothing matches. The Custom profile requires an assignment or match.

The editor accepts at most 80 supported crafting actions. Macro import reads action names in English or the active client language. It recognizes standard action commands and ignores supported wait, echo and macro metadata. Workshop never executes imported command lines. Profiles can also be transferred as JSON. Review imported actions, matching filters and material settings before use.

A failed custom simulation pauses by default. Users can opt into a Raphael retry, or nominate a saved rotation for an unsuccessful automatic solve. Every retry keeps the material policy and must pass the same checks. A missing or malformed assignment cannot silently authorize a replacement.

Maximum-quality and maximum-collectability modes aim for full quality subject to completing the craft. Guaranteed completion and fast production both minimize work beyond the recipe's mandatory quality. Target collectability converts a displayed target to ten times that many quality points. Requiring HQ enforces full quality in Raphael's adverse-condition simulation. Displayed forecasts are model estimates. An unmet minimum pauses the order, including when an otherwise valid rotation finishes the craft.

## Checks and limits

Workshop reads the current crafter, level, CP, craftsmanship, control, gear and materia, food and medicine effects, unlocked actions, recipe requirements and starting material quality. Reuse is limited to 64 exact input matches in the current engine. Profile targets, selected materials, action IDs, worker digest and recipe version data participate in matching. Changing gear or buffs triggers a new check before synthesis.

The worker replays generated and custom rotations against the full recipe. It returns the modeled minimum and normal quality, action time and the expected progress, CP and durability after each action. Workshop compares those values with the live synthesis before issuing the next action and waits for a matching inventory increase at completion. Unsupported expert or level-adjusted recipes, special item/status requirements, probabilistic moves, condition-only moves and specialist-resource actions require manual handling. Some difficult searches can exhaust the solve budget. Try a lower target or a tested custom profile.

Stop cancels a pending solve and prevents further automatic actions. If synthesis has already started, finish it manually. Workshop does not retry uncertain actions or dismiss confirmation prompts. After a client update, test the log selectors, starting quality, action confirmations and output detection on an inexpensive recipe before using valuable materials.

## Building and attribution

Run `python Crafting/build.py` from the repository root before the .NET build. The Windows workflow uses Rust 1.94.0 and Cargo with the committed dependency lock. The script verifies a pinned source archive, compiles the worker locally, runs two solves with different stats and checks custom simulations. It generates the expected executable SHA-256 for inclusion in the plugin. The installer check requires the same executable and the bundled notices. A developer build without those generated files can display the interface but cannot run a solve.

The adapter in `worker.rs` uses the [Raphael solver and simulator v0.29.3](https://github.com/KonaeAkira/raphael-rs/tree/9311b0d262259bd8db727fbec2dfd08ff453b87b) under Apache-2.0. After verifying the archive hash, `build.py` changes only Trained Eye’s base durability cost from 10 to 0 in `raphael-sim/src/actions.rs`. This applies to rotation search and both simulation passes. The build fails if the expected implementation changes. The installer contains the upstream license and dependency notices in `assets/Raphael-LICENSES.txt`. No external solver installation, account or web request is used during play.

Each request runs a local child process from the fixed plugin path `assets/SentinelSolver.exe` after a digest check. The adapter accepts only numbers and action-ID lists. It uses one Rayon thread, requests below-normal process priority and checks elapsed time and private memory roughly every 100 ms. The default timeout is 40 seconds, configurable from 5 to 90 seconds. A sampled private-memory reading above 768 MiB cancels the solve. The budget is sampled and transient usage can exceed it.

Compatibility references include [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs), [Artisan IPC](https://github.com/PunishXIV/Artisan/blob/main/Artisan/IPC/IPC.cs) and [ECommons](https://github.com/NightmareXIV/ECommons). Workshop uses its own orchestration and requires neither Artisan nor ECommons.

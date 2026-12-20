# Crafting in Workshop

## Before starting an order

Equip the crafting job and open a recipe in the Crafting Log. Select the materials you intend to use. On the Rotations page, choose **Preview Raphael** or **Preview custom**. This only reads the recipe, runs a simulation and shows the expected steps and quality. It never starts a craft or changes the selected materials.

Production has a separate ingredient policy. The default is normal-quality inputs only. If a subcraft can produce HQ ingots, choose **Dashboard → Ingredients → Normal first, then HQ** to allow their use once normal stock runs out. Choose HQ first to prioritize quality. A custom rotation can override that policy. The order verifies the actual material selection, recipe and enabled Synthesize button again before starting.

## Continuing a subcraft order

If you paused during synthesis, finish the open craft by hand and close the Crafting Log. Resume the existing order. Workshop counts the new item in your bags when it recalculates the remaining work. **Intermediate items** increases for verified subcrafts during the session. The main order counter increases only when the final item is produced.

Workshop checks the live crafting event and recipe data even when the Crafting Log clears its active ID. If all recipe IDs are absent, the localized item name must match exactly. Each action also requires the expected synthesis limits, step, progress, durability and CP. Workshop waits for the animation to finish and the step to advance. After confirming the output in your bags it can close the matching log once. If the log stays busy, close it manually and resume.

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

The adapter in `worker.rs` uses the unmodified [Raphael solver and simulator v0.29.3](https://github.com/KonaeAkira/raphael-rs/tree/9311b0d262259bd8db727fbec2dfd08ff453b87b) under Apache-2.0. The installer contains the upstream license and dependency notices in `assets/Raphael-LICENSES.txt`. No external solver installation, account or web request is used during play.

Each request runs a local child process from the fixed plugin path `assets/SentinelSolver.exe` after a digest check. The adapter accepts only numbers and action-ID lists. It uses one Rayon thread, requests below-normal process priority and checks elapsed time and private memory roughly every 100 ms. The default timeout is 40 seconds, configurable from 5 to 90 seconds. A sampled private-memory reading above 768 MiB cancels the solve. The budget is sampled and transient usage can exceed it.

Compatibility references include [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs), [Artisan IPC](https://github.com/PunishXIV/Artisan/blob/main/Artisan/IPC/IPC.cs) and [ECommons](https://github.com/NightmareXIV/ECommons). Workshop uses its own orchestration and requires neither Artisan nor ECommons.

# CKBossScale self-test

**Test only: never install this folder on a real server.** Its manifest uses the same mod GUID and adds `CKBossScaleSelfTest.cs`, which spawns bosses and enemies in the world.

`CKBossScaleSelfTest.cs` implements the `partial void SelfTestTick(World)` hook in `CKBossScale.cs`. The release manifest does not list it, so in a normal install the compiler drops the call.

With no player connected, the server pauses its simulation. The test therefore updates the game's `ScaleHealthByPlayerCountSystem` and the mod's systems by hand, in group order. It runs with the default config.

## Checks

| Check | Expects |
|---|---|
| `glurch_spawn`, `ghorm_spawn` | Boss max health = the formula for 16 players, at full health |
| `larva_full` | A fresh enemy gets prefab max × 2.28, at full health |
| `larva_half` | An enemy at 50% with the prefab max (what a reload gives) is scaled and keeps 50% |
| `glurch_rewrite` | After a vanilla-style rewrite to 1-player health at 50%, the 16-player max comes back at 50% |
| `stable` | Further updates write nothing |
| `hit_boss`, `hit_mob`, `hit_none` | `AttackPlayerRPC.damage` 1000 → 1500 / 1250 / 1000 |
| `hit_once` | A second pass does not scale the same attack again |
| `hc_boss`, `hc_mob`, `hc_none`, `hc_nonplayer` | `HealthChangeBuffer` −1000 to a player → −1500 / −1250 / −1000; to a non-player it stays −1000 |

The test ends with `[CKBossScale] 1 selftest ... done pass=14 fail=0`.

## Run it with Docker

The image is `escaping/core-keeper-dedicated`. `SERVER_FILES` is an installed dedicated server; it is copied, never modified:

```bash
sudo SERVER_FILES=/path/to/server-files bash selftest/run-docker-selftest.sh
```

The script:

1. Builds a test copy of the mod from `CKBossScale/Scripts/CKBossScale.cs` and this folder.
2. Starts a private server with an empty world, a random password and no ports, at low CPU priority.
3. Prints the mod's log lines.
4. Removes everything.

It takes about a minute and exits with 0 when `fail=0`.

## Run it by hand

1. Make a mod folder `CKBossScale/`. Put this folder's `ModManifest.json` in it, and in `Scripts/` both `CKBossScale.cs` and `CKBossScaleSelfTest.cs`.
2. Put it in the `StreamingAssets/Mods` folder of a **throwaway** server with a new world. Start the server and don't connect.
3. Look for the `[CKBossScale] 1 selftest` lines in the server log.

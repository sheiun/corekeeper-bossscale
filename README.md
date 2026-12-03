# CKBossScale: fixed boss difficulty for Core Keeper dedicated servers

[繁體中文說明](README.zh-TW.md)

Core Keeper scales boss health with the number of players online **on the whole server**: `health × N^0.6`. On a dedicated server that is rarely what you want:

- If 10 friends are online but only 2 go to Ghorm, those 2 face a 10-player Ghorm.
- If everyone else logs off mid-fight, the boss's maximum health drops under you.
- A group that wants a tough server has no setting for it. The game has no option or launch argument for this scaling.

CKBossScale is a **server-only** mod. It makes boss health behave as if a **fixed number of players** were online (16 by default), whatever the real count. It also adds optional multipliers for boss damage, health of other enemies, and their damage.

Players don't install anything. The mod is `requiredOn: 2` (server only) and adds no new components, RPCs or prefabs, so vanilla clients connect as usual.

> **Status: experimental.** It runs on one live server on Core Keeper 1.3.1.0-bf08 and **1.3.1.1-93a1** (the 1.3.1.1 hotfix). Its self-test passes on both. See [What has been tested](#what-has-been-tested).

## How the game scales

The game's `ScaleHealthByPlayerCountSystem` sets `maxHealth = init × (1 + (N^0.6 − 1) × scalingFactor)`:

- `N` is the number of players online anywhere on the server.
- `init` is the prefab health, with the Hard-mode ×1.5 already included.
- The game recomputes it whenever N changes and keeps the health percentage.

| N online | 1 | 2 | 4 | 8 | 16 |
|---|---|---|---|---|---|
| Boss health (scalingFactor 1) | ×1.00 | ×1.52 | ×2.30 | ×3.48 | ×5.28 |

- **Bosses** use scalingFactor 1.0, except Ghorm (0.5) and snake segments (0.75).
- **Scaled adds:** cicadas (0.45), Core boss orbs, the Wall boss head and bulbs, Robot boss legs and hive eggs.
- **Wave-spawner enemies** get 0.3 when they spawn.
- **Normal enemies** never scale with player count.
- **Hard mode** multiplies enemy health by 1.5 and boss damage by 2.

## Install

1. Copy the `CKBossScale` folder into the server's mod folder:
   `<server install>/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale/`
2. Restart the server. Mods are compiled at startup.

**Docker (`escaping/core-keeper-dedicated`).** The image deletes `StreamingAssets/Mods` on every start, so mount the mod read-only:

```yaml
volumes:
  - ./mods/CKBossScale:/home/steam/core-keeper-dedicated/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale:ro
```

## Check that it works

After a restart, the server log should contain:

```
Successfully compiled CKBossScale safetyCheck=True
[CKBossScale] 1 hello t=... ver=0.2.0
[CKBossScale] 1 ready t=... players=16 boss_hp=1 boss_dmg=1.5 mob_hp=2.28 mob_dmg=1.25 order=ok order_hit=ok order_hc=ok ver=1.3.1.1-93a1
```

- Each `order*=ok` means that part runs where it must: after the game's scaling, before attacks are sent, and before damage is applied.
- `-` means that part is not added, because its multipliers are all 1.
- Anything else means that part does not work on this game version.

Each time a boss spawns or the real player count changes, the log gets an `adjust` line. It shows the boss going back to its fixed-count health.

## Configuration

The mod's files are in the `mods` folder **inside the server's data folder**. That is the folder holding `worlds/` and `ServerConfig.json`, and its `mods/` subfolder has a `README.txt` saying "This directory is used for mod configuration files".

`mods/CKBossScale/config.ini` is created with the defaults on first start. It is read once when the world loads, so restart the server after editing.

| Setting | Default | Meaning |
|---|---|---|
| `players` | `16` | Boss health is computed for this many players, whatever the real count (0–100). `0` uses the real count, like the unmodded game. |
| `boss_health_multiplier` | `1` | Extra multiplier on that boss health. |
| `boss_damage_multiplier` | `1.5` | Damage bosses, and their projectiles, deal to players. |
| `mob_health_multiplier` | `2.28` | Health of every other enemy. 2.28 is the game's own wave-spawner factor (0.3) at 16 players. |
| `mob_damage_multiplier` | `1.25` | Damage other enemies, including boss adds, deal to players. |

Multipliers accept 0.1–100 and stack on top of Hard mode. A part whose multipliers are all 1 is not added at all.

**The defaults are a hard 16-player preset.** Pick what suits your group:

| Preset | `players` | `boss_damage` | `mob_health` | `mob_damage` |
|---|---|---|---|---|
| Vanilla (mod does nothing) | 0 | 1 | 1 | 1 |
| Fixed bosses only | 16 | 1 | 1 | 1 |
| Mild | 16 | 1 | 1.25 | 1 |
| Recommended | 16 | 1.25 | 1.5 | 1 |
| Hardcore (default) | 16 | 1.5 | 2.28 | 1.25 |

(The column names are shortened: the settings are `*_multiplier`.)

## What it changes, and what it doesn't

**Changed** (all on the server):

- **Boss health and the scaled adds.** Their maximum health is set to the game's formula for `players`, times `boss_health_multiplier`. It is rewritten only when it differs: on spawn, or when the real count changes and the game rewrites it. The health percentage is kept.
- **Other enemies' health.** When an enemy's maximum health equals its prefab value, it becomes prefab × `mob_health_multiplier`, keeping the percentage. Only newly spawned or loaded chunks are checked, so it costs nothing while nothing spawns. Saved enemies store a percentage and come back with the prefab maximum, so they are scaled again after a reload. They are never scaled twice.
- **Damage to players.**
  - Enemy attacks (`AttackPlayerRPC.damage`) are multiplied once per attack, before the server copies them to clients. The server and the clients therefore use the same number.
  - Other damage to players, such as damage over time and some boss abilities (`HealthChangeBuffer`), is multiplied before it is applied.
  - The attacker is traced like the game does, from projectile to shooter and from part to main entity.
  - Players, minions and pets are never scaled.

**Not changed:** anything else the game ties to the real player count, such as the number of boss adds, Azeos' stones and boss loot amounts. Armor, shields and buffs still apply after the damage multiplier, as usual.

An empty server does nothing at all. With no client connected, the game pauses its simulation.

## Log format

One line per record: `[CKBossScale] 1 <event> key=value ...`. Values are percent-encoded where needed.

| Event | Fields |
|---|---|
| `hello` | `t ver` |
| `ready` | `t players boss_hp boss_dmg mob_hp mob_dmg order order_hit order_hc ver` |
| `adjust` | `t obj id online init sf from to hp`: a boss's health was set (`hp=<old>-><new>`) |
| `stats` | `t boss_hp mob_hp hit_boss hit_mob hc_boss hc_mob`: counts since the last `stats` line. Written every 10 minutes, only when something happened. `hit_*` counts scaled attack messages, not hits that landed. |
| `err` | `t msg`, at most 20 per run (also a bad line in `config.ini`) |

## What has been tested

**Self-test** ([`selftest/`](selftest/)), on a private server with no players. It passes 14 of 14 on 1.3.1.0-bf08 and on 1.3.1.1-93a1. The checks:

- Glurch and Ghorm spawn with the 16-player health (3688 → 19465, 12092 → 37957).
- A fresh Larva gets ×2.28 (264 → 602). A Larva at 50% keeps 50%.
- When the game rewrites a boss to 1-player health, the mod restores the 16-player value with the percentage kept.
- No further writes happen while nothing changes.
- Attack damage: boss 1000 → 1500, mob → 1250, no source → 1000. An attack is scaled only once.
- Damage from `HealthChangeBuffer`: boss −1000 → −1500, mob → −1250, no source → −1000. A non-player target is left alone.

**Live server** (one server, since 2026-12-03):

- When a player joins, the game rewrites every loaded boss to its 1-player health, and the mod puts them back in the same frame. That gives one `adjust` line per boss and no flip-flopping.
- The bosses covered included Azeos, Ghorm, the Hydras, the Hive Mother, Omoroth, Ivy, a 30-segment snake boss and the Wall boss parts.
- The `stats` lines show the attack-damage hook firing in real play.

**Not yet confirmed in real play:**

- The `HealthChangeBuffer` path. `hc_*` has been 0 so far.
- The exact damage a player receives. The numbers were checked by the self-test, not measured from a client.

## Limitations

- **Version-bound.** The mod uses the game's internal systems (`ScaleHealthByPlayerCountSystem`, `SendRpcToNearbyPlayersSystem`, `UpdateHealthFromBufferSystem`). If an update renames them, the mod fails to compile and is not loaded, and the game behaves as vanilla. If they still exist but move, the `ready` line no longer shows `ok`. Check it after game updates.
- `players` applies server-wide; there is no per-area or per-party count.
- Scaled health is written to the server's entities, so clients see the real numbers.

## License

[MIT](LICENSE)

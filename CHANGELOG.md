# Changelog

## 0.2.0

- Added `boss_damage_multiplier`, `mob_health_multiplier` and `mob_damage_multiplier`.
  - Enemy attacks (`AttackPlayerRPC`) are scaled once per attack, before the server sends them, so server and clients agree.
  - Other damage to players (`HealthChangeBuffer`) is scaled before it is applied.
  - The attacker is traced from part to main entity and from projectile to shooter.
  - Players, minions and pets are never scaled.
- Enemy health is scaled when an enemy spawns or loads. Saved enemies come back at the prefab maximum and are scaled again; they are never scaled twice.
- New defaults (a hard 16-player preset): `players = 16`, `boss_damage_multiplier = 1.5`, `mob_health_multiplier = 2.28`, `mob_damage_multiplier = 1.25`.
- The `ready` line now has `order_hit` and `order_hc`. A `stats` line is written every 10 minutes.
- `health_multiplier` (the 0.1.0 name) still works as an alias of `boss_health_multiplier`.

## 0.1.0

- Boss health as if `players` (default 16) were online, whatever the real count, plus `health_multiplier`.

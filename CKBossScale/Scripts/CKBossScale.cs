using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using PugMod;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

// CKBossScale: server-only difficulty mod for Core Keeper 1.3.1.x.
//  * Boss health as if a fixed number of players were online (default 16), whatever the real count.
//  * Extra multipliers for boss damage, mob health and mob damage.
//
// How the game does it (decompiled 1.3.1.1):
//  * Boss health: ScaleHealthByPlayerCountSystem. Every boss prefab, and some adds (cicadas, Core
//    boss orbs, Wall boss head and bulbs, Robot boss legs, hive eggs), has
//    ScaleHealthByPlayerCountCD with a scalingFactor: 1.0 for most bosses, 0.5 for Ghorm, 0.75 for
//    snake segments, 0.45 for cicadas. Enemies made by an EnemySpawnerPlatform (wave spawner) get
//    it at spawn with 0.3. N is the number of enabled PlayerGhost entities, so everyone online
//    anywhere counts. maxHealth = init * (1 + (N^0.6 - 1) * scalingFactor). init is the prefab
//    health (Hard bonus included), stored in initialMaxHealth the first time the system sees the
//    entity. When N changes it recomputes every scaled entity and keeps the health fraction.
//    Nothing else scales with N except add counts and boss loot, which this mod leaves alone.
//  * Mob health: the prefab value (HealthAuthoring, Hard x1.5). A saved mob stores its health as a
//    fraction (HealthSerializedCD) and comes back with the prefab max.
//  * Enemy attacks on players: the server builds an AttackPlayerRPC (damage, isBoss, ...) on a temp
//    entity with SendRpcToNearbyPlayers and AttackPlayerRPCTempEntityRef (the attacker).
//    SendRpcToNearbyPlayersSystem copies it to every nearby client plus one copy for the server and
//    removes SendRpcToNearbyPlayers; AttackPlayerSystem then resolves the hit on both sides and calls
//    PlayerController.DealDamageToPlayer. Armor, shields and conditions apply after that, as usual.
//  * Other damage to players (damage-over-time conditions, some boss abilities) goes through the
//    HealthChangeBuffer singleton (target, causedByEntity, amount), which UpdateHealthFromBufferSystem
//    applies and clears every tick.
//  * With no client connected the server pauses SimulationSystemGroup (ECSManager.Update), so none
//    of this runs on an empty server.
//
// What the mod does (all server side; no new component, RPC or prefab, so clients need nothing):
//  * CKBossScaleSystem (RunSimulationSystemGroup, after ScaleHealthByPlayerCountSystem):
//    - scaled entities: maxHealth = the game's formula for N = players, times boss_health_multiplier,
//      written only when it differs (spawn, or a change of the real count), keeping the fraction;
//    - mobs (EnemyCD, not BossCD, not player-count scaled): when maxHealth equals the prefab max,
//      it becomes prefab max * mob_health_multiplier, keeping the fraction. Only chunks whose
//      entity order changed are checked, so it costs nothing while nothing spawns or loads.
//  * CKBossScaleAttackSystem (RunSimulationSystemGroup, before SendRpcToNearbyPlayersSystem):
//    multiplies AttackPlayerRPC.damage once per attack, before it is copied, so the server and the
//    clients use the same number.
//  * CKBossScaleHealthChangeSystem (UpdateHealthSystemGroup, before UpdateHealthFromBufferSystem):
//    multiplies negative HealthChangeBuffer amounts whose target is a player.
//  The attacker is traced like EntityUtility.GetOwnerInfo: an EntityPartCD goes to its main entity,
//  then OwnerReferenceCD links are followed (a projectile to its shooter). BossCD = boss, EnemyCD =
//  mob; players, minions and pets are never scaled.
//
// Configuration: server-data/mods/CKBossScale/config.ini (ConfigFilesystem), written with the
// defaults on first start and read when the world loads. See DefaultConfig.
//
// Log lines: "[CKBossScale] 1 " then space-separated key=value (values are %-encoded).
//   hello t ver
//   ready t players boss_hp boss_dmg mob_hp mob_dmg order order_hit order_hc ver
//          order*=ok: the system runs where it must; "-" = not added (multiplier 1)
//   adjust t obj id online init sf from to hp     a boss's health was set (spawn or a change of the
//                                                 real player count); hp=<old>-><new>
//   stats t boss_hp mob_hp hit_boss hit_mob hc_boss hc_mob
//          counts since the last stats line (every 10 minutes, only when something happened)
//   err t msg                                     at most 20 per run
public partial class CKBossScale : IMod
{
    internal const string Prefix = "[CKBossScale] 1 ";
    private const string ModVersion = "0.2.0";
    private const float PollSeconds = 1f;
    private const float StatsSeconds = 600f;
    private const string Dir = "CKBossScale";
    private const string ConfigFile = "CKBossScale/config.ini";
    private const int MaxErrorLines = 20;
    private const int MaxReadyTries = 30;

    private const string DefaultConfig =
        "# CKBossScale settings. Read when the world loads: restart the server after a change.\n"
        + "# Lines are key = value, and # starts a comment. Multipliers stack on top of Hard mode\n"
        + "# (enemy health x1.5, enemy damage x2). 1 = unchanged.\n"
        + "\n"
        + "# Boss health is computed as if this many players were online, whatever the real count.\n"
        + "# The game's own rule is health x N^0.6, where N is everyone online on the server:\n"
        + "#   1 -> x1.00, 2 -> x1.52, 4 -> x2.30, 8 -> x3.48, 16 -> x5.28\n"
        + "# It applies to every boss and to the adds the game also scales (cicadas, Core boss\n"
        + "# orbs, Wall boss head and bulbs, Robot boss legs, hive eggs, enemies from wave\n"
        + "# spawner platforms), each with its own factor.\n"
        + "# 0 = use the real count, like the unmodded game.\n"
        + "players = 16\n"
        + "\n"
        + "# Extra multiplier on the health above.\n"
        + "boss_health_multiplier = 1\n"
        + "\n"
        + "# Damage that bosses (and their projectiles) deal to players.\n"
        + "boss_damage_multiplier = 1.5\n"
        + "\n"
        + "# Health of every other enemy. 2.28 = the game's own wave-spawner factor (0.3) at 16 players.\n"
        + "mob_health_multiplier = 2.28\n"
        + "\n"
        + "# Damage that other enemies (including boss adds) deal to players.\n"
        + "mob_damage_multiplier = 1.25\n";

    // Read by the systems. Set by LoadConfig before the systems are created.
    internal static int CfgPlayers = 16;
    internal static float CfgBossHealth = 1f;
    internal static float CfgBossDamage = 1.5f;
    internal static float CfgMobHealth = 2.28f;
    internal static float CfgMobDamage = 1.25f;

    // Totals for this run (the self-test reads them) and counts for the next stats line.
    internal static int AdjustCount;
    internal static int MobAdjustCount;
    internal static int HitBossCount;
    internal static int HitMobCount;
    internal static int HcBossCount;
    internal static int HcMobCount;
    private int[] _statsMark = new int[6];

    private static int _errorLines;

    private World _world;
    private CKBossScaleSystem _system;
    private CKBossScaleAttackSystem _attackSystem;
    private CKBossScaleHealthChangeSystem _hcSystem;
    private bool _readyLogged;
    private int _readyTries;
    private float _nextPollAt;
    private float _nextStatsAt;

    public void EarlyInit()
    {
    }

    public void Init()
    {
        Debug.Log(Prefix + "hello t=" + Now() + " ver=" + ModVersion);
    }

    public void Shutdown()
    {
        try
        {
            LogStats();
        }
        catch (Exception)
        {
        }
    }

    public void ModObjectLoaded(UnityEngine.Object obj)
    {
    }

    public bool CanBeUnloaded()
    {
        return true;
    }

    // Called every frame on the main thread by the mod loader; does nothing until a poll is due.
    public void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < _nextPollAt)
        {
            return;
        }
        _nextPollAt = now + PollSeconds;
        try
        {
            Poll(now);
        }
        catch (Exception e)
        {
            Err(e.ToString());
        }
    }

    // Implemented only by the self-test script, which is not in the release manifest. Without
    // an implementation the compiler removes the call.
    partial void SelfTestTick(World world);

    // API.Server.World dereferences Manager.ecs, which may not exist yet in early frames.
    private static World GetServerWorld()
    {
        try
        {
            return API.Server.World;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Poll(float now)
    {
        World world = GetServerWorld();
        if (world == null || !world.IsCreated)
        {
            _world = null;
            _system = null;
            _attackSystem = null;
            _hcSystem = null;
            return;
        }
        if (world != _world)
        {
            Attach(world);
            _nextStatsAt = now + StatsSeconds;
        }
        if (!_readyLogged)
        {
            TryLogReady(world);
        }
        if (now >= _nextStatsAt)
        {
            _nextStatsAt = now + StatsSeconds;
            LogStats();
        }
        SelfTestTick(world);
    }

    // The game does not create systems from mod assemblies (and the systems are DisableAutoCreation),
    // so add ours to their groups here. A system whose multipliers are all 1 is not added.
    private void Attach(World world)
    {
        _world = world;
        _system = null;
        _attackSystem = null;
        _hcSystem = null;
        _readyLogged = false;
        _readyTries = 0;
        LoadConfig();
        RunSimulationSystemGroup run = world.GetExistingSystemManaged<RunSimulationSystemGroup>();
        if (CfgPlayers != 0 || CfgBossHealth != 1f || CfgMobHealth != 1f)
        {
            _system = world.GetOrCreateSystemManaged<CKBossScaleSystem>();
            run.AddSystemToUpdateList(_system);
        }
        if (CfgBossDamage != 1f || CfgMobDamage != 1f)
        {
            _attackSystem = world.GetOrCreateSystemManaged<CKBossScaleAttackSystem>();
            run.AddSystemToUpdateList(_attackSystem);
            _hcSystem = world.GetOrCreateSystemManaged<CKBossScaleHealthChangeSystem>();
            UpdateHealthSystemGroup health = world.GetExistingSystemManaged<UpdateHealthSystemGroup>();
            health.AddSystemToUpdateList(_hcSystem);
            health.SortSystems();
        }
        run.SortSystems();
    }

    // Logs the ready line once the game systems exist, so the order can be checked.
    private void TryLogReady(World world)
    {
        SystemHandle scale = world.GetExistingSystem<ScaleHealthByPlayerCountSystem>();
        SystemHandle send = world.GetExistingSystem<SendRpcToNearbyPlayersSystem>();
        SystemHandle apply = world.GetExistingSystem<UpdateHealthFromBufferSystem>();
        bool missing = (_system != null && scale == SystemHandle.Null)
            || (_attackSystem != null && (send == SystemHandle.Null || apply == SystemHandle.Null));
        if (missing && ++_readyTries < MaxReadyTries)
        {
            return;
        }
        _readyLogged = true;
        string order = _system == null ? "-"
            : Order(world.GetExistingSystemManaged<RunSimulationSystemGroup>(), _system.SystemHandle, scale, true);
        string orderHit = _attackSystem == null ? "-"
            : Order(world.GetExistingSystemManaged<RunSimulationSystemGroup>(), _attackSystem.SystemHandle, send, false);
        string orderHc = _hcSystem == null ? "-"
            : Order(world.GetExistingSystemManaged<UpdateHealthSystemGroup>(), _hcSystem.SystemHandle, apply, false);
        string ver;
        try
        {
            ver = Manager.fullVersion ?? "?";
        }
        catch (Exception)
        {
            ver = "?";
        }
        Debug.Log(Prefix + "ready t=" + Now() + " players=" + CfgPlayers
            + " boss_hp=" + F(CfgBossHealth) + " boss_dmg=" + F(CfgBossDamage)
            + " mob_hp=" + F(CfgMobHealth) + " mob_dmg=" + F(CfgMobDamage)
            + " order=" + order + " order_hit=" + orderHit + " order_hc=" + orderHc + " ver=" + Pct(ver));
    }

    // "ok" when `mine` is after (after = true) or before `game` in the group's sorted list.
    private static string Order(ComponentSystemGroup group, SystemHandle mine, SystemHandle game, bool after)
    {
        if (game == SystemHandle.Null)
        {
            return "nogame";
        }
        try
        {
            NativeList<SystemHandle> all = group.GetAllSystems(Allocator.Temp);
            int a = -1;
            int b = -1;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == mine)
                {
                    a = i;
                }
                if (all[i] == game)
                {
                    b = i;
                }
            }
            all.Dispose();
            bool ok = a >= 0 && b >= 0 && (after ? a > b : a < b);
            return ok ? "ok" : "bad(" + a + "," + b + ")";
        }
        catch (Exception e)
        {
            Err("order " + e);
            return "err";
        }
    }

    private void LogStats()
    {
        int[] now = { AdjustCount, MobAdjustCount, HitBossCount, HitMobCount, HcBossCount, HcMobCount };
        bool any = false;
        int[] d = new int[now.Length];
        for (int i = 0; i < now.Length; i++)
        {
            d[i] = now[i] - _statsMark[i];
            any |= d[i] != 0;
        }
        _statsMark = now;
        if (any)
        {
            Debug.Log(Prefix + "stats t=" + Now() + " boss_hp=" + d[0] + " mob_hp=" + d[1]
                + " hit_boss=" + d[2] + " hit_mob=" + d[3] + " hc_boss=" + d[4] + " hc_mob=" + d[5]);
        }
    }

    // Reads CKBossScale/config.ini, writing the defaults when it is missing. A bad line is reported
    // and that setting keeps its default; a read error keeps all defaults.
    private static void LoadConfig()
    {
        CfgPlayers = 16;
        CfgBossHealth = 1f;
        CfgBossDamage = 1.5f;
        CfgMobHealth = 2.28f;
        CfgMobDamage = 1.25f;
        string text;
        try
        {
            IConfigFilesystem fs = API.ConfigFilesystem;
            if (!fs.DirectoryExists(Dir))
            {
                fs.CreateDirectory(Dir);
            }
            if (!fs.FileExists(ConfigFile))
            {
                fs.Write(ConfigFile, Encoding.UTF8.GetBytes(DefaultConfig));
            }
            text = Encoding.UTF8.GetString(fs.Read(ConfigFile));
        }
        catch (Exception e)
        {
            Err("config read " + e.Message);
            return;
        }
        foreach (string raw in text.Split('\n'))
        {
            string line = raw;
            int hash = line.IndexOf('#');
            if (hash >= 0)
            {
                line = line.Substring(0, hash);
            }
            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                Err("config: not key = value: " + line);
                continue;
            }
            string key = line.Substring(0, eq).Trim().ToLowerInvariant();
            string val = line.Substring(eq + 1).Trim();
            switch (key)
            {
                case "players":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p >= 0 && p <= 100)
                    {
                        CfgPlayers = p;
                    }
                    else
                    {
                        Err("config: bad value for players (0-100): " + val);
                    }
                    break;
                case "boss_health_multiplier":
                case "health_multiplier": // 0.1.0 name
                    ParseMult(key, val, ref CfgBossHealth);
                    break;
                case "boss_damage_multiplier":
                    ParseMult(key, val, ref CfgBossDamage);
                    break;
                case "mob_health_multiplier":
                    ParseMult(key, val, ref CfgMobHealth);
                    break;
                case "mob_damage_multiplier":
                    ParseMult(key, val, ref CfgMobDamage);
                    break;
                default:
                    Err("config: unknown setting " + key);
                    break;
            }
        }
    }

    private static void ParseMult(string key, string val, ref float target)
    {
        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float m) && m >= 0.1f && m <= 100f)
        {
            target = m;
        }
        else
        {
            Err("config: bad value for " + key + " (0.1-100): " + val);
        }
    }

    // The game's formula (ScaleHealthByPlayerCountSystem.ScaleHealthJob) for n players, then the
    // extra multiplier. With n = the real count and multiplier 1 it equals the game's value.
    internal static int Target(int init, float scalingFactor, int n)
    {
        float players = n > 1 ? math.pow(n, 0.6f) : 1f;
        float v = ((float)init * players - (float)init) * scalingFactor + (float)init;
        if (CfgBossHealth != 1f)
        {
            v *= CfgBossHealth;
        }
        return math.max(1, (int)math.round(v));
    }

    internal static int Scale(int value, float multiplier)
    {
        return math.max(1, (int)math.round((float)value * multiplier));
    }

    // Sets max health to `target` and keeps the health fraction, like the game does.
    internal static HealthCD Rescale(HealthCD health, int target)
    {
        float fraction = health.maxHealth > 0 ? (float)health.health / (float)health.maxHealth : 1f;
        int hp = (int)(fraction * (float)target);
        if (health.health > 0 && hp < 1)
        {
            hp = 1;
        }
        health.maxHealth = target;
        health.health = math.min(hp, target);
        return health;
    }

    internal enum Side
    {
        None,
        Mob,
        Boss,
    }

    // Who is behind an attack, traced like EntityUtility.GetOwnerInfo.
    internal static Side Classify(EntityManager em, Entity e)
    {
        if (e == Entity.Null || !em.Exists(e))
        {
            return Side.None;
        }
        if (em.HasComponent<EntityPartCD>(e))
        {
            Entity main = em.GetComponentData<EntityPartCD>(e).mainEntity;
            if (main != Entity.Null && em.Exists(main))
            {
                e = main;
            }
        }
        for (int hop = 0; hop < 8 && e != Entity.Null && em.Exists(e); hop++)
        {
            if (em.HasComponent<PlayerGhost>(e) || em.HasComponent<MinionCD>(e) || em.HasComponent<PetCD>(e))
            {
                return Side.None;
            }
            if (em.HasComponent<BossCD>(e))
            {
                return Side.Boss;
            }
            if (em.HasComponent<EnemyCD>(e))
            {
                return Side.Mob;
            }
            if (!em.HasComponent<OwnerReferenceCD>(e))
            {
                break;
            }
            e = em.GetComponentData<OwnerReferenceCD>(e).owner;
        }
        return Side.None;
    }

    internal static long Now()
    {
        return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    private static string F(float v)
    {
        return v.ToString(CultureInfo.InvariantCulture);
    }

    internal static void Err(string msg)
    {
        if (_errorLines >= MaxErrorLines)
        {
            return;
        }
        _errorLines++;
        Debug.Log(Prefix + "err t=" + Now() + " msg=" + Pct(msg));
    }

    // Percent-encodes the characters that would break the key=value line format.
    internal static string Pct(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "";
        }
        StringBuilder sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == '%' || c == ' ' || c == '=' || c < 0x20)
            {
                sb.Append('%').Append(((int)c).ToString("X2"));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}

// Health: bosses (and adds the game scales) for the configured player count, and other enemies by
// mob_health_multiplier. DisableAutoCreation: the game would otherwise create it in the Default
// World, which has no RunSimulationSystemGroup, and log an error. CKBossScale.Attach creates it.
[DisableAutoCreation]
[UpdateInGroup(typeof(RunSimulationSystemGroup))]
[UpdateAfter(typeof(ScaleHealthByPlayerCountSystem))]
public partial class CKBossScaleSystem : SystemBase
{
    private EntityQuery _scaled;
    private EntityQuery _players;
    private EntityQuery _mobs;
    private EntityQuery _bank;
    // Prefab max health per (objectID, variation); -1 = no prefab health.
    private readonly Dictionary<long, int> _prefabMax = new Dictionary<long, int>();

    protected override void OnCreate()
    {
        _scaled = GetEntityQuery(ComponentType.ReadWrite<HealthCD>(), ComponentType.ReadOnly<ScaleHealthByPlayerCountCD>());
        // Same query the game uses for N: enabled PlayerGhost entities.
        _players = GetEntityQuery(ComponentType.ReadOnly<PlayerGhost>());
        _mobs = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[] { ComponentType.ReadWrite<HealthCD>(), ComponentType.ReadOnly<EnemyCD>(), ComponentType.ReadOnly<ObjectDataCD>() },
            None = new ComponentType[] { ComponentType.ReadOnly<ScaleHealthByPlayerCountCD>(), ComponentType.ReadOnly<BossCD>() },
        });
        _bank = GetEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>());
    }

    protected override void OnUpdate()
    {
        try
        {
            if (CKBossScale.CfgPlayers != 0 || CKBossScale.CfgBossHealth != 1f)
            {
                ScaledPass();
            }
            if (CKBossScale.CfgMobHealth != 1f)
            {
                MobPass();
            }
        }
        catch (Exception ex)
        {
            CKBossScale.Err("update " + ex);
        }
    }

    private void ScaledPass()
    {
        if (_scaled.IsEmptyIgnoreFilter)
        {
            return;
        }
        EntityManager em = EntityManager;
        int online = _players.CalculateEntityCount();
        int n = CKBossScale.CfgPlayers > 0 ? CKBossScale.CfgPlayers : online;
        NativeArray<Entity> entities = _scaled.ToEntityArray(Allocator.Temp);
        try
        {
            for (int i = 0; i < entities.Length; i++)
            {
                Entity e = entities[i];
                ScaleHealthByPlayerCountCD scale = em.GetComponentData<ScaleHealthByPlayerCountCD>(e);
                if (scale.initialMaxHealth <= 0)
                {
                    // The game has not recorded the prefab health yet.
                    continue;
                }
                int target = CKBossScale.Target(scale.initialMaxHealth, scale.scalingFactor, n);
                HealthCD health = em.GetComponentData<HealthCD>(e);
                if (health.maxHealth == target)
                {
                    continue;
                }
                HealthCD from = health;
                health = CKBossScale.Rescale(health, target);
                em.SetComponentData(e, health);
                CKBossScale.AdjustCount++;
                if (em.HasComponent<BossCD>(e))
                {
                    int id = em.HasComponent<ObjectDataCD>(e) ? (int)em.GetComponentData<ObjectDataCD>(e).objectID : 0;
                    Debug.Log(CKBossScale.Prefix + "adjust t=" + CKBossScale.Now() + " obj=" + (ObjectID)id + " id=" + id
                        + " online=" + online + " init=" + scale.initialMaxHealth
                        + " sf=" + scale.scalingFactor.ToString(CultureInfo.InvariantCulture)
                        + " from=" + from.maxHealth + " to=" + target + " hp=" + from.health + "->" + health.health);
                }
            }
        }
        finally
        {
            entities.Dispose();
        }
    }

    // Only chunks whose entity order changed since the last update (something spawned, loaded or
    // moved in) are checked. A mob is scaled when its max still equals the prefab max, so a mob is
    // scaled once, and again after a reload (the save keeps the fraction, the max comes back from
    // the prefab).
    private void MobPass()
    {
        if (_mobs.IsEmptyIgnoreFilter || _bank.IsEmptyIgnoreFilter)
        {
            return;
        }
        EntityManager em = EntityManager;
        BlobAssetReference<PugDatabase.PugDatabaseBank> bank = _bank.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
        EntityTypeHandle entityType = GetEntityTypeHandle();
        uint since = LastSystemVersion;
        NativeArray<ArchetypeChunk> chunks = _mobs.ToArchetypeChunkArray(Allocator.Temp);
        try
        {
            for (int c = 0; c < chunks.Length; c++)
            {
                ArchetypeChunk chunk = chunks[c];
                if (!chunk.DidOrderChange(since))
                {
                    continue;
                }
                NativeArray<Entity> entities = chunk.GetNativeArray(entityType);
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity e = entities[i];
                    ObjectDataCD od = em.GetComponentData<ObjectDataCD>(e);
                    long key = ((long)od.objectID << 32) | (uint)od.variation;
                    if (!_prefabMax.TryGetValue(key, out int prefabMax))
                    {
                        prefabMax = PrefabMax(em, od, bank);
                        _prefabMax[key] = prefabMax;
                    }
                    if (prefabMax <= 0)
                    {
                        continue;
                    }
                    HealthCD health = em.GetComponentData<HealthCD>(e);
                    if (health.maxHealth != prefabMax)
                    {
                        continue;
                    }
                    em.SetComponentData(e, CKBossScale.Rescale(health, CKBossScale.Scale(prefabMax, CKBossScale.CfgMobHealth)));
                    CKBossScale.MobAdjustCount++;
                }
            }
        }
        finally
        {
            chunks.Dispose();
        }
    }

    private static int PrefabMax(EntityManager em, ObjectDataCD od, BlobAssetReference<PugDatabase.PugDatabaseBank> bank)
    {
        Entity prefab = PugDatabase.GetPrimaryPrefabEntity(od.objectID, bank, od.variation);
        if (prefab == Entity.Null || !em.Exists(prefab) || !em.HasComponent<HealthCD>(prefab))
        {
            return -1;
        }
        return em.GetComponentData<HealthCD>(prefab).maxHealth;
    }
}

// Enemy attacks on players: multiplies AttackPlayerRPC.damage on the server's temp entity before
// SendRpcToNearbyPlayersSystem copies it, so the server and the clients use the same number. Each
// attack is scaled once: SendRpcToNearbyPlayersSystem removes SendRpcToNearbyPlayers right after,
// and attacks already scaled are remembered until they leave the query.
[DisableAutoCreation]
[UpdateInGroup(typeof(RunSimulationSystemGroup))]
[UpdateBefore(typeof(SendRpcToNearbyPlayersSystem))]
public partial class CKBossScaleAttackSystem : SystemBase
{
    private EntityQuery _attacks;
    private readonly HashSet<Entity> _done = new HashSet<Entity>();
    private readonly HashSet<Entity> _now = new HashSet<Entity>();

    protected override void OnCreate()
    {
        _attacks = GetEntityQuery(ComponentType.ReadWrite<AttackPlayerRPC>(), ComponentType.ReadOnly<SendRpcToNearbyPlayers>(),
            ComponentType.ReadOnly<AttackPlayerRPCTempEntityRef>());
    }

    protected override void OnUpdate()
    {
        if (_attacks.IsEmptyIgnoreFilter)
        {
            _done.Clear();
            return;
        }
        EntityManager em = EntityManager;
        NativeArray<Entity> entities = _attacks.ToEntityArray(Allocator.Temp);
        try
        {
            _now.Clear();
            for (int i = 0; i < entities.Length; i++)
            {
                Entity e = entities[i];
                _now.Add(e);
                if (!_done.Add(e))
                {
                    continue;
                }
                AttackPlayerRPC rpc = em.GetComponentData<AttackPlayerRPC>(e);
                if (rpc.damage <= 0)
                {
                    continue;
                }
                CKBossScale.Side side = CKBossScale.Classify(em, em.GetComponentData<AttackPlayerRPCTempEntityRef>(e).Entity);
                if (side == CKBossScale.Side.Mob && rpc.isBoss)
                {
                    side = CKBossScale.Side.Boss;
                }
                if (side == CKBossScale.Side.Boss && CKBossScale.CfgBossDamage != 1f)
                {
                    rpc.damage = CKBossScale.Scale(rpc.damage, CKBossScale.CfgBossDamage);
                    em.SetComponentData(e, rpc);
                    CKBossScale.HitBossCount++;
                }
                else if (side == CKBossScale.Side.Mob && CKBossScale.CfgMobDamage != 1f)
                {
                    rpc.damage = CKBossScale.Scale(rpc.damage, CKBossScale.CfgMobDamage);
                    em.SetComponentData(e, rpc);
                    CKBossScale.HitMobCount++;
                }
            }
            _done.IntersectWith(_now);
        }
        catch (Exception ex)
        {
            CKBossScale.Err("attack " + ex);
        }
        finally
        {
            entities.Dispose();
        }
    }
}

// Other damage to players (damage over time, some boss abilities): multiplies negative
// HealthChangeBuffer amounts whose target is a player and whose source traces to an enemy, right
// before UpdateHealthFromBufferSystem applies and clears the buffer.
[DisableAutoCreation]
[UpdateInGroup(typeof(UpdateHealthSystemGroup))]
[UpdateBefore(typeof(UpdateHealthFromBufferSystem))]
public partial class CKBossScaleHealthChangeSystem : SystemBase
{
    private EntityQuery _buffer;

    protected override void OnCreate()
    {
        _buffer = GetEntityQuery(ComponentType.ReadWrite<HealthChangeBuffer>());
    }

    protected override void OnUpdate()
    {
        if (_buffer.CalculateEntityCountWithoutFiltering() != 1)
        {
            return;
        }
        try
        {
            EntityManager em = EntityManager;
            DynamicBuffer<HealthChangeBuffer> changes = em.GetBuffer<HealthChangeBuffer>(_buffer.GetSingletonEntity());
            for (int i = 0; i < changes.Length; i++)
            {
                HealthChangeBuffer element = changes[i];
                HealthChange hc = element.healthChange;
                if (hc.amount >= 0 || hc.entity == Entity.Null || !em.HasComponent<PlayerGhost>(hc.entity))
                {
                    continue;
                }
                CKBossScale.Side side = CKBossScale.Classify(em, hc.causedByEntity);
                if (side == CKBossScale.Side.Boss && CKBossScale.CfgBossDamage != 1f)
                {
                    hc.amount = -CKBossScale.Scale(-hc.amount, CKBossScale.CfgBossDamage);
                    CKBossScale.HcBossCount++;
                }
                else if (side == CKBossScale.Side.Mob && CKBossScale.CfgMobDamage != 1f)
                {
                    hc.amount = -CKBossScale.Scale(-hc.amount, CKBossScale.CfgMobDamage);
                    CKBossScale.HcMobCount++;
                }
                else
                {
                    continue;
                }
                element.healthChange = hc;
                changes[i] = element;
            }
        }
        catch (Exception ex)
        {
            CKBossScale.Err("healthchange " + ex);
        }
    }
}

using System;
using Unity.Entities;
using UnityEngine;

// TEST ONLY: never ship this file. It goes into a throwaway test copy of the mod (its manifest
// lists it next to CKBossScale.cs) and runs against a throwaway world with no players and the
// default config (players 16, boss_hp 1, boss_dmg 1.5, mob_hp 2.28, mob_dmg 1.25).
//
// With no connection the server pauses SimulationSystemGroup (ECSManager.Update -> Pause), so
// nothing runs on its own. Like ECSManager.PauseWorld does for other systems, the test updates the
// game's ScaleHealthByPlayerCountSystem and then the mod's systems by hand, in group order (checked
// by the ready line). The game sees N = 0 players.
//
// Checks:
//   glurch_spawn, ghorm_spawn  boss max = formula for N = 16, at full health
//   larva_full                 a fresh mob: max = prefab max * 2.28, full health
//   larva_half                 a mob at 50% with the prefab max (what a reload gives): scaled, 50% kept
//   glurch_rewrite             after a vanilla-style rewrite (max = init, 50%) the N = 16 max is back
//   stable                     further updates write nothing
//   hit_boss/hit_mob/hit_none  AttackPlayerRPC.damage 1000 -> 1500 / 1250 / 1000
//   hit_once                   a second pass does not scale the same attack again
//   hc_boss/hc_mob/hc_none/hc_nonplayer
//                              HealthChangeBuffer -1000 to a player -> -1500 / -1250 / -1000,
//                              and -1000 to a non-player stays -1000
// Lines: "[CKBossScale] 1 selftest ..." and a final "selftest done pass= fail=".
public partial class CKBossScale
{
    private int _stStep;
    private int _stWait;
    private int _stPass;
    private int _stFail;
    private Entity _stGlurch;
    private Entity _stGhorm;
    private Entity _stLarva;
    private Entity _stLarvaHalf;
    private int _stLarvaPrefabMax;
    private int _stMarkBoss;
    private int _stMarkMob;

    partial void SelfTestTick(World world)
    {
        if (_stStep >= 99)
        {
            return;
        }
        try
        {
            SelfTestStep(world);
        }
        catch (Exception e)
        {
            Err("selftest " + e);
            _stStep = 99;
        }
    }

    private void St(string msg)
    {
        Debug.Log(Prefix + "selftest t=" + Now() + " " + msg);
    }

    private void Check(string name, bool ok, string detail)
    {
        if (ok)
        {
            _stPass++;
        }
        else
        {
            _stFail++;
        }
        St("check=" + name + " ok=" + (ok ? "1" : "0") + " " + detail);
    }

    private static int Expected(int init, float sf)
    {
        // Written out independently of Target(): init * (1 + (16^0.6 - 1) * sf).
        double m = Math.Pow(16.0, 0.6);
        return (int)Math.Round(init * (1.0 + (m - 1.0) * sf));
    }

    // One game frame of the health systems, in group order.
    private void Drive(World world)
    {
        SystemHandle game = world.GetExistingSystem<ScaleHealthByPlayerCountSystem>();
        game.Update(world.Unmanaged);
        _system.Update();
        world.EntityManager.CompleteAllTrackedJobs();
    }

    private void SelfTestStep(World world)
    {
        EntityManager em = world.EntityManager;
        if (_stWait > 0)
        {
            _stWait--;
            return;
        }
        switch (_stStep)
        {
            case 0:
            {
                if (_system == null || _attackSystem == null || _hcSystem == null || !_readyLogged)
                {
                    return;
                }
                using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<InitialLoadingDoneCD>()))
                {
                    if (q.IsEmpty)
                    {
                        return;
                    }
                }
                St("step=start");
                _stStep = 1;
                _stWait = 3;
                return;
            }
            case 1:
            {
                BlobAssetReference<PugDatabase.PugDatabaseBank> bank;
                using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>()))
                {
                    bank = q.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
                }
                _stGlurch = Spawn(world, bank, ObjectID.SlimeBoss, new Vector3(6f, 0f, 6f));
                _stGhorm = Spawn(world, bank, ObjectID.BossLarva, new Vector3(-6f, 0f, 6f));
                _stLarva = Spawn(world, bank, ObjectID.Larva, new Vector3(0f, 0f, -6f));
                _stLarvaHalf = Spawn(world, bank, ObjectID.Larva, new Vector3(3f, 0f, -6f));
                _stLarvaPrefabMax = MaxOf(em, _stLarva);
                // A reloaded mob: prefab max, saved fraction 50%.
                HealthCD half = em.GetComponentData<HealthCD>(_stLarvaHalf);
                half.health = half.maxHealth / 2;
                em.SetComponentData(_stLarvaHalf, half);
                St("step=spawned glurch_max=" + MaxOf(em, _stGlurch) + " ghorm_max=" + MaxOf(em, _stGhorm)
                    + " larva_max=" + _stLarvaPrefabMax + " larva_half_hp=" + half.health);
                Drive(world);
                Drive(world);
                _stStep = 2;
                return;
            }
            case 2:
            {
                CheckFull(em, "glurch_spawn", _stGlurch);
                CheckFull(em, "ghorm_spawn", _stGhorm);
                int wantLarva = (int)Math.Round(_stLarvaPrefabMax * 2.28);
                HealthCD l = em.GetComponentData<HealthCD>(_stLarva);
                Check("larva_full", l.maxHealth == wantLarva && l.health == wantLarva,
                    "prefab=" + _stLarvaPrefabMax + " max=" + l.maxHealth + " want=" + wantLarva + " hp=" + l.health);
                HealthCD lh = em.GetComponentData<HealthCD>(_stLarvaHalf);
                float lhFrac = (float)lh.health / (float)lh.maxHealth;
                Check("larva_half", lh.maxHealth == wantLarva && lhFrac >= 0.49f && lhFrac <= 0.51f,
                    "max=" + lh.maxHealth + " hp=" + lh.health + " frac=" + lhFrac.ToString("0.000"));
                // What the game does when the real player count changes to 1: max = init,
                // keeping the fraction. Start from 50% health.
                ScaleHealthByPlayerCountCD s = em.GetComponentData<ScaleHealthByPlayerCountCD>(_stGlurch);
                HealthCD h = em.GetComponentData<HealthCD>(_stGlurch);
                h.maxHealth = s.initialMaxHealth;
                h.health = s.initialMaxHealth / 2;
                em.SetComponentData(_stGlurch, h);
                Drive(world);
                HealthCD g = em.GetComponentData<HealthCD>(_stGlurch);
                int want = Expected(s.initialMaxHealth, s.scalingFactor);
                float frac = (float)g.health / (float)g.maxHealth;
                Check("glurch_rewrite", g.maxHealth == want && frac >= 0.495f && frac <= 0.505f,
                    "max=" + g.maxHealth + " want=" + want + " hp=" + g.health + " frac=" + frac.ToString("0.0000"));
                _stMarkBoss = AdjustCount;
                _stMarkMob = MobAdjustCount;
                Drive(world);
                Drive(world);
                Drive(world);
                Check("stable", AdjustCount == _stMarkBoss && MobAdjustCount == _stMarkMob
                    && MaxOf(em, _stLarva) == wantLarva && MaxOf(em, _stGlurch) == want,
                    "boss_writes=" + (AdjustCount - _stMarkBoss) + " mob_writes=" + (MobAdjustCount - _stMarkMob));
                _stStep = 3;
                return;
            }
            case 3:
            {
                TestAttacks(world);
                TestHealthChanges(world);
                _stStep = 9;
                return;
            }
            case 9:
            {
                foreach (Entity e in new[] { _stGlurch, _stGhorm, _stLarva, _stLarvaHalf })
                {
                    if (e != Entity.Null && em.Exists(e))
                    {
                        em.DestroyEntity(e);
                    }
                }
                St("done pass=" + _stPass + " fail=" + _stFail + " boss_writes=" + AdjustCount + " mob_writes=" + MobAdjustCount
                    + " hits=" + HitBossCount + "/" + HitMobCount + " hc=" + HcBossCount + "/" + HcMobCount);
                _stStep = 99;
                return;
            }
        }
    }

    // Builds attack temp entities the way AttackPlayerServer.Attack does, runs the attack system
    // twice, and checks the damage. alsoCreateForServer = false and the entities are destroyed in
    // the same call, so no game system ever sees them.
    private void TestAttacks(World world)
    {
        EntityManager em = world.EntityManager;
        Entity boss = MakeAttack(em, _stGlurch);
        Entity mob = MakeAttack(em, _stLarva);
        Entity none = MakeAttack(em, Entity.Null);
        _attackSystem.Update();
        int b1 = em.GetComponentData<AttackPlayerRPC>(boss).damage;
        _attackSystem.Update();
        int b2 = em.GetComponentData<AttackPlayerRPC>(boss).damage;
        int m = em.GetComponentData<AttackPlayerRPC>(mob).damage;
        int n = em.GetComponentData<AttackPlayerRPC>(none).damage;
        Check("hit_boss", b1 == 1500, "damage=" + b1);
        Check("hit_mob", m == 1250, "damage=" + m);
        Check("hit_none", n == 1000, "damage=" + n);
        Check("hit_once", b2 == 1500, "damage_after_second_pass=" + b2);
        em.DestroyEntity(boss);
        em.DestroyEntity(mob);
        em.DestroyEntity(none);
        _attackSystem.Update();
    }

    private static Entity MakeAttack(EntityManager em, Entity attacker)
    {
        Entity e = em.CreateEntity();
        em.AddComponentData(e, new AttackPlayerRPC { damage = 1000 });
        em.AddComponentData(e, new SendRpcToNearbyPlayers { distance = 1f, alsoCreateForServer = false });
        em.AddComponentData(e, new AttackPlayerRPCTempEntityRef { Entity = attacker });
        return e;
    }

    // Appends entries to the game's HealthChangeBuffer with a stand-in player entity as target,
    // runs the system, checks, then removes the entries and the stand-in in the same call.
    private void TestHealthChanges(World world)
    {
        EntityManager em = world.EntityManager;
        Entity player = em.CreateEntity();
        em.AddComponentData(player, new PlayerGhost());
        Entity bufferEntity;
        using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadWrite<HealthChangeBuffer>()))
        {
            bufferEntity = q.GetSingletonEntity();
        }
        DynamicBuffer<HealthChangeBuffer> buf = em.GetBuffer<HealthChangeBuffer>(bufferEntity);
        int start = buf.Length;
        buf.Add(new HealthChangeBuffer { healthChange = new HealthChange { entity = player, causedByEntity = _stGlurch, amount = -1000 } });
        buf.Add(new HealthChangeBuffer { healthChange = new HealthChange { entity = player, causedByEntity = _stLarva, amount = -1000 } });
        buf.Add(new HealthChangeBuffer { healthChange = new HealthChange { entity = player, causedByEntity = Entity.Null, amount = -1000 } });
        buf.Add(new HealthChangeBuffer { healthChange = new HealthChange { entity = _stLarvaHalf, causedByEntity = _stGlurch, amount = -1000 } });
        _hcSystem.Update();
        buf = em.GetBuffer<HealthChangeBuffer>(bufferEntity);
        Check("hc_boss", buf[start].healthChange.amount == -1500, "amount=" + buf[start].healthChange.amount);
        Check("hc_mob", buf[start + 1].healthChange.amount == -1250, "amount=" + buf[start + 1].healthChange.amount);
        Check("hc_none", buf[start + 2].healthChange.amount == -1000, "amount=" + buf[start + 2].healthChange.amount);
        Check("hc_nonplayer", buf[start + 3].healthChange.amount == -1000, "amount=" + buf[start + 3].healthChange.amount);
        buf.RemoveRange(start, buf.Length - start);
        em.DestroyEntity(player);
    }

    private static int MaxOf(EntityManager em, Entity e)
    {
        return e != Entity.Null && em.Exists(e) && em.HasComponent<HealthCD>(e) ? em.GetComponentData<HealthCD>(e).maxHealth : -1;
    }

    private Entity Spawn(World world, BlobAssetReference<PugDatabase.PugDatabaseBank> bank, ObjectID id, Vector3 pos)
    {
        Entity e = EntityUtility.CreateEntity(world, pos, id, 1, bank);
        if (e != Entity.Null)
        {
            world.EntityManager.AddComponent<DontSerializeCD>(e);
        }
        return e;
    }

    private void CheckFull(EntityManager em, string name, Entity e)
    {
        if (e == Entity.Null || !em.Exists(e))
        {
            Check(name, false, "gone");
            return;
        }
        ScaleHealthByPlayerCountCD s = em.GetComponentData<ScaleHealthByPlayerCountCD>(e);
        HealthCD h = em.GetComponentData<HealthCD>(e);
        int want = Expected(s.initialMaxHealth, s.scalingFactor);
        Check(name, s.initialMaxHealth > 0 && h.maxHealth == want && h.health == h.maxHealth,
            "init=" + s.initialMaxHealth + " sf=" + s.scalingFactor + " max=" + h.maxHealth + " want=" + want + " hp=" + h.health);
    }
}

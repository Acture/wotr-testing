using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Controllers;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Buffs.Components;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.View;
using Kingmaker.Visual.Particles;
using UnityEngine;

namespace WotR.Testing.Offline
{
    /// <summary>
    /// Preload just the prefab data the summon and its removal will request. Both the action's
    /// radius lookup and the creator's resource handle then use the game's normal cache.
    /// Placement, creation, summoning, buff timing and destruction run in the game.
    /// </summary>
    [HarmonyPatch]
    internal static class BattleSummons
    {
        private static readonly Dictionary<string, UnityEngine.Object> Preloaded = new();
        private static readonly HashSet<object> Instances = new(ReferenceComparer.Instance);
        internal static readonly List<UnitEntityData> Spawned = new();

        private static string Locate(string id)
            => GameBundles.TryLocate(id, out var bundle) ? bundle
                : throw new OfflineEnvironmentMissingException($"No bundle location for summon asset '{id}'.");

        private static void Preload(string id, UnityEngine.Object resource)
        {
            // LoadedResource(Object) holds an already loaded object. It has no native bundle
            // handle to release. Leave resources that the game already held alone.
            var cache = (IDictionary)ResourcesLibrary.LoadedResources;
            var entry = Activator.CreateInstance(cache.GetType().GetGenericArguments()[1], new object[] { resource });
            cache.Add(id, entry);
            Preloaded.Add(id, resource);
            Boundaries.Hit("summon-prefabs");
        }

        [HarmonyPatch(typeof(ContextActionSpawnMonster), nameof(ContextActionSpawnMonster.RunAction)), HarmonyPrefix]
        private static void LoadView(ContextActionSpawnMonster __instance)
        {
            if (!BattleLoop.Running) return;
            var id = __instance.Blueprint.Prefab.AssetId;
            if (ResourcesLibrary.HasLoadedResource(id)) return;
            var bundle = Locate(id);
            var prefab = UnitViewPrefab.Read(id, bundle, GameBundles.PathOf(bundle, "summoned unit view"))
                ?? throw new OfflineEnvironmentMissingException($"No unit view for '{id}' in {bundle}.");
            Preload(id, OfflineUnitView.Instantiate(prefab));
        }

        [HarmonyPatch(typeof(SummonedUnitBuff), "OnRemoved"), HarmonyPrefix]
        private static void LoadRemovalEffect(SummonedUnitBuff __instance)
        {
            if (!BattleLoop.Running) return;
            var unit = (UnitEntityData)AccessTools.Property(typeof(SummonedUnitBuff), "Owner").GetValue(__instance);
            if (unit.Destroyed || !Spawned.Contains(unit)) return;
            var id = unit.Blueprint.Visual.BloodPuddleFx.AssetId;
            if (ResourcesLibrary.HasLoadedResource(id)) return;
            var bundle = Locate(id);
            var prefab = UnityAssetMapper.ReadPrefabComponents(GameBundles.PathOf(bundle, "summon removal effect"), id);
            var field = prefab?.Components.FirstOrDefault(c => c.ClassName == nameof(DismemberUnitFX)).Field;
            if (field == null || field["Delay"].IsDummy)
                throw new OfflineEnvironmentMissingException($"No DismemberUnitFX.Delay for '{id}' in {bundle}.");
            var (effect, components) = OfflineUnitView.CreateDetachedObject(Vector3.zero, Quaternion.identity, typeof(DismemberUnitFX));
            Preload(id, effect);
            UnityAssetMapper.Detached().MapInto(field, components[0]);
            BattleWorker.NoteSummonEffect(id, bundle, ((DismemberUnitFX)components[0]).Delay);
        }

        [HarmonyPatch(typeof(UnityEngine.Object), "Internal_InstantiateSingle_Injected"), HarmonyPrefix]
        private static bool Instantiate(UnityEngine.Object data, ref Vector3 pos, ref Quaternion rot, ref UnityEngine.Object __result)
        {
            if (data is not UnitEntityView prefab || !Preloaded.Values.Any(v => ReferenceEquals(v, prefab))) return true;
            Boundaries.Hit("summon-prefabs");
            __result = OfflineUnitView.ClonePrefab(prefab, pos, rot);
            Instances.Add(__result);
            return false;
        }

        [HarmonyPatch(typeof(EntityCreationController), nameof(EntityCreationController.AddEntity)), HarmonyPrefix]
        private static bool AddEntity(EntityCreationController __instance, EntityDataBase entity, SceneEntitiesState state)
        {
            if (entity is not UnitEntityData unit || !Instances.Contains(unit.View)) return true;
            Boundaries.Hit("summon-prefabs");
            // AddEntity moves the view into the BaseMechanics scene, then queues the entity.
            // There is no scene. Keep the creator's queue and its normal next-tick processing.
            Spawned.Add(unit);
            var queue = (List<EntityCreationController.CreateEntry>)__instance.CreationQueue;
            queue.Add(new EntityCreationController.CreateEntry { Entity = entity, State = state ?? Game.Instance.State.LoadedAreaState.MainState });
            return false;
        }

        internal static void Release()
        {
            Spawned.Clear();
            foreach (UnitEntityView view in Instances) OfflineUnitView.Destroy(view);
            Instances.Clear();
            foreach (var pair in Preloaded)
            {
                if (ResourcesLibrary.HasLoadedResource(pair.Key) && !ResourcesLibrary.TryUnloadResource(pair.Key))
                    throw new InvalidOperationException("Could not unload summon prefab " + pair.Key);
                if (pair.Value is UnitEntityView view) OfflineUnitView.Destroy(view);
                else OfflineUnitView.ReleaseDetachedObject((GameObject)pair.Value);
            }
            Preloaded.Clear();
        }
    }
}

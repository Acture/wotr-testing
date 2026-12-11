using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Controllers;
using Kingmaker.EntitySystem;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.PubSubSystem;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.UnitLogic.Abilities.Components.AreaEffects;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.Utility;
using Kingmaker.View;
using Kingmaker.View.MapObjects;
using Kingmaker.View.MapObjects.SriptZones;
using UnityEngine;

namespace WotR.Testing.Offline
{
    /// <summary>
    /// Area effects while a battle's area is loaded (boundary area-effect-view): a lasting spell area such as Grease, Web or
    /// Stinking Cloud, cast explicitly by a command. The game makes an area effect's view as a GameObject with its
    /// visual effect and an AreaEffectView (AreaEffectsController.Spawn) and moves it into the BaseMechanics scene; a battle
    /// has neither, so the view is a stand-in object that carries what AreaEffectView.InitAtRuntime gives it (blueprint,
    /// context, target, creation time, duration, position and rotation) and its shape: a ScriptZoneCylinder of the area's
    /// radius and 100 m height for a cylinder, a ScriptZoneBox as long as the area's size, 20 feet high and 5 feet thick for a
    /// wall, none for an area that covers everything. From that view the game's own code
    /// creates the AreaEffectEntityData (AreaEffectView.CreateEntityData), adds it with EntityCreationController.AddEntity
    /// and attaches the view, as EntityCreationController.SpawnEntityWithView does, and the game's AreaEffectsController
    /// runs it: which units are inside (EntityBoundsHelper's overlaps on the units' bound spheres), entering, leaving, each
    /// round's effects, the end and disposal. The visual effect, and the name and locator only it uses, are skipped. A
    /// wall finds its units with a box overlap on the units' bound spheres (boundary physics-scene). A pit moves units into
    /// and out of it with UnitInPitController, which evaluates AnimationCurves and reads the model's torso; that does not
    /// run offline, so a pit fails as unity-runtime-required.
    /// </summary>
    internal static class BattleAreaEffects
    {
        private static readonly FieldInfo BlueprintField = AccessTools.Field(typeof(AreaEffectView), "m_Blueprint");
        private static readonly FieldInfo ContextField = AccessTools.Field(typeof(AreaEffectView), "m_Context");
        private static readonly FieldInfo TargetField = AccessTools.Field(typeof(AreaEffectView), "m_Target");
        private static readonly FieldInfo CreationTimeField = AccessTools.Field(typeof(AreaEffectView), "m_CreationTime");
        private static readonly FieldInfo DurationField = AccessTools.Field(typeof(AreaEffectView), "m_Duration");
        private static readonly MethodInfo SetShape = AccessTools.PropertySetter(typeof(AreaEffectView), nameof(AreaEffectView.Shape));
        private static readonly MethodInfo SetData = AccessTools.PropertySetter(typeof(EntityViewBase), nameof(EntityViewBase.Data));
        private static readonly MethodInfo SetTransform = AccessTools.PropertySetter(typeof(EntityViewBase), nameof(EntityViewBase.Transform));

        private static readonly HashSet<object> Views = new(ReferenceComparer.Instance);
        private static readonly List<AreaEffectEntityData> Spawned = new();

        /// <summary>True while a battle's area is the game's loaded area, from its build to its cleanup.</summary>
        internal static bool AreaLoaded { get; set; }

        internal static bool IsStandIn(EntityViewBase view) => view is not null && Views.Contains(view);

        /// <summary>Stand-in views not yet released; cleanup leaves none.</summary>
        internal static int Count => Views.Count;

        internal static AreaEffectEntityData Spawn(MechanicsContext parentContext, BlueprintAbilityAreaEffect blueprint, TargetWrapper target,
            TimeSpan? duration, bool onUnit)
        {
            if (blueprint.GetComponent<AreaEffectPit>() != null)
                throw Unsupported($"{blueprint.name} is a pit: the game's UnitInPitController moves units into and out of it along AnimationCurves, which only Unity's native code evaluates, and scales the move by the model's torso, which battles do not load");
            var state = onUnit
                ? target.Unit.HoldingState ?? ContextData<EntityCreationController.EntityCreationData>.Current?.TargetState
                : Game.Instance.LoadedAreaState.MainState;
            var rotation = UnityMath.FromEulerRad(new Vector3(0f, target.Orientation * (float)(Math.PI / 180.0), 0f));
            var shape = blueprint.Shape switch
            {
                AreaEffectShape.Cylinder => typeof(ScriptZoneCylinder),
                AreaEffectShape.Wall => typeof(ScriptZoneBox),
                _ => null,
            };
            var (_, components) = shape == null
                ? OfflineUnitView.CreateDetachedObject(target.Point, rotation, typeof(AreaEffectView))
                : OfflineUnitView.CreateDetachedObject(target.Point, rotation, typeof(AreaEffectView), shape);
            var view = (AreaEffectView)components[0];
            Views.Add(view);
            view.UniqueId = Game.Instance.Player.GetNewUniqueId();
            view.OnUnit = onUnit;
            // AreaEffectView.InitAtRuntime without the name and the effects locator, which only the visual effect uses.
            BlueprintField.SetValue(view, blueprint.ToReference<BlueprintAbilityAreaEffectReference>());
            ContextField.SetValue(view, parentContext.CloneFor(blueprint));
            TargetField.SetValue(view, target);
            CreationTimeField.SetValue(view, Game.Instance.TimeController.GameTime);
            DurationField.SetValue(view, duration);
            if (components.Length > 1 && components[1] is ScriptZoneCylinder cylinder)
            {
                // InitShape: a cylinder of the area's radius, 100 m high.
                cylinder.Radius = blueprint.Size.Meters;
                cylinder.Height = 100f;
                SetShape.Invoke(view, new object[] { cylinder });
            }
            else if (components.Length > 1 && components[1] is ScriptZoneBox box)
            {
                // InitShape: a box as long as the area's size, 20 feet high and 5 feet thick, centered on the view, which
                // turns with the target's orientation.
                box.Bounds = new Bounds(Vector3.zero, new Vector3(blueprint.Size.Meters, 20.Feet().Meters, 5.Feet().Meters));
                SetShape.Invoke(view, new object[] { box });
            }
            AreaEffectEntityData data;
            using (ContextData<EntityCreationController.EntityCreationData>.Request().Setup(view, state ?? Game.Instance.LoadedAreaState.MainState))
            {
                data = (AreaEffectEntityData)view.CreateEntityData(load: false);
                // Added before the view is attached, so that AddEntity does not move the view's object into the
                // BaseMechanics scene, which battles do not load; the entity joins its state at the creator's next tick.
                Game.Instance.EntityCreator.AddEntity(data, state);
                data.AttachView(view);
            }
            Spawned.Add(data);
            EventBus.RaiseEvent((IAreaEffectHandler h) => h.HandleAreaEffectSpawned(data));
            return data;
        }

        private static NotSupportedException Unsupported(string what)
            => new($"{RuntimeAssemblyRewriter.NativeMarker} {what}.");

        /// <summary>The view's side of the game's AttachView for a stand-in: the data, its id and the view's transform.</summary>
        internal static bool TryAttachToData(EntityViewBase view, EntityDataBase data)
        {
            if (!IsStandIn(view)) return false;
            if (view.Data == data) return true;
            if (view.Data != null) view.DetachFromData();
            SetData.Invoke(view, new object[] { data });
            view.UniqueId = data.UniqueId;
            SetTransform.Invoke(view, new object[] { view.transform });
            Boundaries.Hit("area-effect-view");
            return true;
        }

        internal static bool TryDetachFromData(EntityViewBase view)
        {
            if (!IsStandIn(view)) return false;
            SetData.Invoke(view, new object[] { null });
            return true;
        }

        /// <summary>Releases a stand-in view and its object, after its effect was disposed.</summary>
        internal static void Release(AreaEffectView view)
        {
            if (!Views.Remove(view)) return;
            OfflineUnitView.ReleaseDetachedObject(view.gameObject);
        }

        /// <summary>
        /// Cleanup: the area effects a battle leaves end as the game ends one (AreaEffectEntityData.HandleEnd: the units
        /// inside leave it), then are disposed, removed from their scene state and from the entity creator's queue, and
        /// their stand-in views released. Returns the names of the effects ended.
        /// </summary>
        internal static List<string> EndAll()
        {
            var ended = new List<string>();
            var errors = new List<Exception>();
            foreach (var effect in Spawned.ToList())
            {
                void Step(Action action)
                {
                    try { action(); }
                    catch (Exception error) { errors.Add(error); }
                }

                if (!effect.IsDisposed)
                {
                    ended.Add(effect.Blueprint.name);
                    Step(effect.HandleEnd);
                    Step(effect.Dispose);
                }
                Step(() => Game.Instance.EntityCreator.RemoveEntity(effect));
                Step(() => effect.HoldingState?.RemoveEntityData(effect));
                Spawned.Remove(effect);
            }
            foreach (var view in Views.ToList()) Release((AreaEffectView)view);
            if (errors.Count > 0) throw new AggregateException("Ending the battle's area effects failed.", errors);
            return ended;
        }
    }

    /// <summary>AreaEffectsController.Spawn while a battle's area is loaded: <see cref="BattleAreaEffects.Spawn"/>.</summary>
    [HarmonyPatch(typeof(AreaEffectsController), "Spawn",
        new[] { typeof(MechanicsContext), typeof(BlueprintAbilityAreaEffect), typeof(TargetWrapper), typeof(TimeSpan?), typeof(bool) })]
    internal static class AreaEffectSpawnPatch
    {
        private static bool Prefix(MechanicsContext parentContext, BlueprintAbilityAreaEffect blueprint, TargetWrapper target, TimeSpan? duration,
            bool onUnit, ref AreaEffectEntityData __result)
        {
            if (!BattleAreaEffects.AreaLoaded) return true;
            Boundaries.Hit("area-effect-view");
            __result = BattleAreaEffects.Spawn(parentContext, blueprint, target, duration, onUnit);
            return false;
        }
    }

    /// <summary>The visual effect of a stand-in area effect view is skipped: no prefab, no model.</summary>
    [HarmonyPatch(typeof(AreaEffectView), nameof(AreaEffectView.SpawnFxs))]
    internal static class AreaEffectFxPatch
    {
        private static bool Prefix(AreaEffectView __instance)
        {
            if (!BattleAreaEffects.IsStandIn(__instance)) return true;
            Boundaries.Hit("area-effect-view");
            return false;
        }
    }

    /// <summary>
    /// When the game disposes an area effect with a stand-in view, the view is detached and released as the game destroys
    /// the view's object; the game's own check of the view's scene would read a scene the stand-in does not have.
    /// </summary>
    [HarmonyPatch(typeof(AreaEffectEntityData), "OnDispose")]
    internal static class AreaEffectDisposePatch
    {
        private static void Postfix(AreaEffectEntityData __instance)
        {
            var view = __instance.View;
            if (!BattleAreaEffects.IsStandIn(view)) return;
            __instance.DetachView();
            BattleAreaEffects.Release(view);
            Boundaries.Hit("area-effect-view");
        }
    }

}

using System;
using HarmonyLib;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Parts;

namespace WotR.Testing.Offline
{
    // In 2.7.0 the combat-exit callback removes the part, then still reads the
    // delivery fact's Spellbook and its StickyTouch spell level. Detach now,
    // but keep that one fact alive until the game's own refund has run.
    [HarmonyPatch(typeof(UnitPartTouch), nameof(UnitPartTouch.HandleObjectLeaveCombat))]
    internal static class BattleTouchLifetime
    {
        [ThreadStatic] private static Scope current;

        private sealed class Scope
        {
            internal Scope Parent;
            internal Ability Charge;
            internal bool Deferred;
        }

        private static void Prefix(UnitPartTouch __instance, UnitEntityData unit, out Scope __state)
        {
            __state = null;
            if (unit != __instance.Owner.Unit || unit.IsInCombat || !OfflineUnitView.IsStandIn(unit.View)
                || __instance.Ability?.Spellbook == null) return;
            __state = current = new Scope { Parent = current, Charge = __instance.Ability };
        }

        [HarmonyPatch(typeof(EntityFactsManager), nameof(EntityFactsManager.Remove), typeof(EntityFact), typeof(bool))]
        private static class Detach
        {
            private static void Prefix(EntityFact fact, ref bool dispose)
            {
                if (!dispose || current == null || !ReferenceEquals(fact, current.Charge)) return;
                dispose = false;
                current.Deferred = true;
                Boundaries.Hit("held-touch-lifetime");
            }
        }

        // A void finalizer leaves any exception from the callback intact.
        private static void Finalizer(Scope __state)
        {
            if (__state == null) return;
            current = __state.Parent;
            if (__state.Deferred && !__state.Charge.IsAttached) __state.Charge.Dispose();
        }
    }
}

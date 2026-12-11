using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker.EntitySystem.Entities;

namespace WotR.Testing.Offline
{
    /// <summary>
    /// Hash codes of the units in a battle. <c>UnitEntityData.GetHashCode</c> is the object's, which the game's Mono runtime
    /// derives from the object's address, so the same unit has another hash code in every process and every episode. The
    /// game reads it as a number: <c>UnitMemoryController</c> updates a group's memory of a friendly unit on one frame in
    /// five chosen by it, and the initiative order (<c>UnitCombatPrepareController</c>, turn-based <c>CombatController</c>)
    /// breaks the last tie with it. A unit whose hash code is first asked for while a battle is built or runs (the units
    /// the battle builds and summons) gets one from the order of those first requests instead, spread as Mono spreads
    /// addresses (Knuth's multiplicative hash), and keeps it for its lifetime; the game's own order of play makes the same
    /// battle number its units the same way. A unit that already handed out the object's hash code keeps that one, so no
    /// set or dictionary holds a unit under another hash code. Equality stays the object's.
    /// </summary>
    internal static class BattleUnitHashes
    {
        private static readonly ConditionalWeakTable<UnitEntityData, StrongBox<int>> Numbered = new();
        private static readonly ConditionalWeakTable<UnitEntityData, object> Native = new();
        private static readonly object Marker = new();
        // The current battle's units, looked up first (ConditionalWeakTable is slower).
        private static readonly Dictionary<object, int> Current = new(ReferenceComparer.Instance);
        private static readonly HashSet<object> CurrentNative = new(ReferenceComparer.Instance);
        private static uint requested;
        private static bool active;

        /// <summary>A battle starts building: units first asked for their hash code from now on are numbered from 1.</summary>
        internal static void Begin()
        {
            Current.Clear();
            CurrentNative.Clear();
            requested = 0;
            active = true;
        }

        /// <summary>The battle's cleanup is done: units asked for the first time from now on hand out the object's hash code.</summary>
        internal static void End() => active = false;

        /// <summary>The unit's hash code if it has a number, or numbered now; false when the object's hash code applies.</summary>
        internal static bool TryGet(UnitEntityData unit, out int hash)
        {
            if (Current.TryGetValue(unit, out hash)) return true;
            if (CurrentNative.Contains(unit)) return false;
            if (Numbered.TryGetValue(unit, out var number))
            {
                hash = number.Value;
                return true;
            }
            if (Native.TryGetValue(unit, out _))
            {
                if (active) CurrentNative.Add(unit);
                return false;
            }
            if (!active)
            {
                Native.Add(unit, Marker);
                return false;
            }
            hash = unchecked((int)(++requested * 2654435761u));
            Numbered.Add(unit, new StrongBox<int>(hash));
            Current.Add(unit, hash);
            return true;
        }
    }

    [HarmonyPatch(typeof(UnitEntityData), nameof(UnitEntityData.GetHashCode))]
    internal static class UnitHashPatch
    {
        private static bool Prefix(UnitEntityData __instance, ref int __result)
        {
            if (!BattleUnitHashes.TryGet(__instance, out __result)) return true;
            Boundaries.Hit("unit-hash");
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using WotR.Testing.Offline;

namespace WotR.Testing.Examples
{
    /// <summary>
    /// A deterministic, observation-only teacher. Rank returns alternatives, not promises of success:
    /// Step validates any-point moves and the caller tries the next alternative on rejection.
    /// No game objects, dice, blueprint mutations or predicted outcomes are used.
    /// </summary>
    public sealed class ScriptedTeacher
    {
        private readonly HashSet<string> repositioned = new(StringComparer.Ordinal);

        public void Reset() => repositioned.Clear();

        public void Accepted(BattleAction action)
        {
            if (action.Kind is BattleActionKind.Move or BattleActionKind.MoveTo) repositioned.Add(action.Unit);
        }

        public IEnumerable<BattleAction> Rank(BattleObservation observation, string id)
        {
            var me = observation.Unit(id);
            var enemies = observation.Units.Where(u => u.Side != me.Side && u.Conscious).ToList();
            var mine = observation.Candidates.Where(c => c.Unit == id && !c.IsSwitch).ToList();
            var slots = me.Slots.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var targets = enemies.ToDictionary(u => u.Id, StringComparer.Ordinal);
            var harmful = mine.Where(c => c.Kind == BattleActionKind.UseAbility && !c.AnyPoint
                && c.Target != null && targets.ContainsKey(c.Target) && slots.ContainsKey(c.Ability)).ToList();
            // Max HP / distance is only a fixed threat heuristic, not an engine-computed damage estimate.
            foreach (var hex in harmful.Where(c => slots[c.Ability].Blueprint.IndexOf("EvilEye", StringComparison.OrdinalIgnoreCase) >= 0
                    && !targets[c.Target].Buffs.Any(b => b.Name.IndexOf("EvilEye", StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderByDescending(c => targets[c.Target].MaxHitPoints / (1 + Distance(me.Position, targets[c.Target].Position)))
                .ThenBy(c => c.Target, StringComparer.Ordinal).ThenBy(c => c.Ability, StringComparer.Ordinal))
                yield return hex;

            var weapon = me.Controls.WeaponSets.FirstOrDefault(w => w.Index == me.Controls.WeaponSet)?.Primary ?? "";
            var ranged = weapon.IndexOf("bow", StringComparison.OrdinalIgnoreCase) >= 0
                || weapon.IndexOf("sling", StringComparison.OrdinalIgnoreCase) >= 0;
            var move = mine.FirstOrDefault(c => c.Kind == BattleActionKind.MoveTo && c.AnyPoint && c.Variant == null);
            // One reposition per unit per episode bounds movement churn. Every proposed point still needs Step's check.
            if (move != null && me.CanMove && !repositioned.Contains(id) && enemies.Count > 0)
            {
                if (ranged)
                {
                    var nearest = enemies.OrderBy(u => Distance(me.Position, u.Position)).First();
                    if (Distance(me.Position, nearest.Position) < 3)
                        yield return move.At(Away(nearest.Position, me.Position, 8));
                }
                else
                {
                    var target = enemies.OrderBy(u => u.HitPoints).ThenBy(u => u.Id, StringComparer.Ordinal).First();
                    var ally = observation.Units.FirstOrDefault(u => u.Id != id && u.Side == me.Side && u.Conscious
                        && Distance(u.Position, target.Position) < u.Corpulence + target.Corpulence + 2);
                    if (ally != null && Distance(me.Position, target.Position) < 8)
                    {
                        var opposite = Away(ally.Position, target.Position, me.Corpulence + target.Corpulence + 1);
                        if (Distance(me.Position, opposite) > 1.5) yield return move.At(opposite);
                    }
                }
            }

            // Prefer resource-free single-target spells (usually cantrips; some NPC presets also have at-will spells).
            // Spell level is a fixed ranking heuristic, not a prediction of damage.
            foreach (var spell in harmful.Where(c => slots[c.Ability].Type == "Spell" && !slots[c.Ability].AreaOfEffect
                    && slots[c.Ability].Uses < 0 && slots[c.Ability].Range != "Touch" && slots[c.Ability].EffectOnEnemy == "Harmful")
                .OrderByDescending(c => slots[c.Ability].SpellLevel).ThenBy(c => targets[c.Target].HitPoints)
                .ThenBy(c => c.Target, StringComparer.Ordinal).ThenBy(c => c.Ability, StringComparer.Ordinal))
                yield return spell;
            foreach (var attack in mine.Where(c => c.Kind == BattleActionKind.Attack && c.Variant == null && targets.ContainsKey(c.Target))
                .OrderBy(c => targets[c.Target].HitPoints).ThenBy(c => c.Target, StringComparer.Ordinal))
                yield return attack;
            foreach (var spell in harmful.Where(c => slots[c.Ability].EffectOnEnemy == "Harmful" && !slots[c.Ability].AreaOfEffect)
                .OrderBy(c => slots[c.Ability].SpellLevel).ThenBy(c => targets[c.Target].HitPoints)
                .ThenBy(c => c.Target, StringComparer.Ordinal).ThenBy(c => c.Ability, StringComparer.Ordinal))
                yield return spell;
            foreach (var pass in mine.Where(c => c.Kind == BattleActionKind.EndTurn || c.Kind == BattleActionKind.Wait))
                yield return pass;
        }

        private static double Distance(BattlePoint a, BattlePoint b)
            => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

        private static BattlePoint Away(BattlePoint from, BattlePoint center, double distance)
        {
            var length = Distance(from, center);
            if (length < 0.001) return new BattlePoint(center.X + (float)distance, center.Y, center.Z);
            return new BattlePoint(center.X + (float)((center.X - from.X) / length * distance), center.Y,
                center.Z + (float)((center.Z - from.Z) / length * distance));
        }
    }
}

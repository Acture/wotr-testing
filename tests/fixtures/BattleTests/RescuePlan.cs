using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.UnitLogic.Commands;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    // Privileged, current observations for both policies. No simulated path or future outcome.
    internal sealed class RescueApproach
    {
        public double Distance { get; set; }
        public double Estimate { get; set; }
        public bool Pending { get; set; }
    }

    internal sealed class RescuePlan
    {
        internal Dictionary<string, Dictionary<string, RescueApproach>> Routes { get; } = new();
        internal bool Handling => Orders.Values.Any(a => a.Kind == BattleActionKind.Wait);
        internal Dictionary<string, BattleAction> Orders { get; } = new();
        private static double Distance(BattleUnitObservation a, BattleUnitObservation b)
        {
            var x = b.Position.X - a.Position.X;
            var z = b.Position.Z - a.Position.Z;
            return Math.Sqrt(x * x + z * z);
        }

        private static RescueApproach Estimate(BattleUnitObservation u, BattleUnitObservation patient, bool pending)
        {
            var distance = Distance(u, patient);
            // Allow two feet beyond the two bodies for a potion. A spell also
            // has a delivery leg after casting. Movement can overlap potion cooldown.
            var gap = Math.Max(0, distance - u.Corpulence - patient.Corpulence - 0.6096);
            var travel = gap / Math.Max(0.1, u.Speed);
            var cooldown = Math.Max(0, u.StandardActionCooldown);
            var potion = MixedPolicy.Fighter(u.Id);
            var seconds = potion ? Math.Max(cooldown, travel) : cooldown + travel;
            if (gap > 0 && !u.CanMove) seconds += 6;
            if (!u.Ready && u.Command == "UnitUseAbility") seconds += 1;
            return new RescueApproach { Distance = distance, Pending = pending, Estimate = seconds + 1 };
        }

        internal void Observe(BattleObservation o, OfflineBattle battle, string newlyDown)
        {
            Routes.Clear();
            Orders.Clear();
            var cures = o.Candidates.Where(c => c.Kind == BattleActionKind.UseAbility && !c.IsSwitch
                && c.Target != null && c.Ability.Contains("Cure")).ToArray();
            var busy = new HashSet<string>();
            // Inspect the actual commands, including a touch delivery after the
            // cast has spent its slot and disappeared from the candidates.
            foreach (var patient in o.Units.Where(u => u.Side == "party" && u.LifeState != "Dead")
                .OrderByDescending(u => u.Id == newlyDown))
            {
                var down = patient.LifeState == "Unconscious";
                var routes = new Dictionary<string, RescueApproach>();
                foreach (var actor in o.Units.Where(u => u.Side == "party" && u.Conscious))
                {
                    var unit = battle.Unit(actor.Id);
                    var command = unit.Commands.Raw.OfType<UnitUseAbility>().FirstOrDefault(c =>
                        !c.IsFinished && c.TargetUnit == battle.Unit(patient.Id) && c.Ability.Blueprint.name.Contains("Cure"));
                    if (command == null && (!down || !cures.Any(c => c.Target == patient.Id && c.Unit == actor.Id)))
                        continue;
                    routes[actor.Id] = Estimate(actor, patient, command != null);
                    if (down && command != null) busy.Add(actor.Id);
                }
                if (down || routes.Count > 0) Routes[patient.Id] = routes;
            }

            foreach (var pair in Routes)
            {
                var patient = pair.Key;
                if (!MixedPolicy.Fighter(patient) || o.Unit(patient).LifeState != "Unconscious") continue;
                var routes = pair.Value;
                foreach (var actor in routes.Where(a => a.Value.Pending))
                    Orders[actor.Key] = BattleAction.Wait(actor.Key);
                if (routes.Any(a => a.Value.Pending && o.Unit(a.Key).Commandable)) continue;
                var order = cures.Where(c => c.Target == patient && !busy.Contains(c.Unit)
                        && routes.ContainsKey(c.Unit) && (patient == newlyDown || o.Unit(c.Unit).Ready))
                    .OrderBy(c => routes[c.Unit].Estimate)
                    .ThenByDescending(c => o.Unit(c.Unit).Ready)
                    .ThenByDescending(c => c.Unit == "guard")
                    .ThenByDescending(c => c.Ability.Contains("Serious"))
                    .ThenByDescending(c => c.Ability.Contains("Moderate")).FirstOrDefault();
                if (order == null) continue;
                Orders[order.Unit] = order;
                busy.Add(order.Unit);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.UnitLogic.Commands;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    internal sealed class RescueSettings
    {
        public double ProgressMeters { get; set; } = 0.2;
        public double EmptyPathSeconds { get; set; } = 1;
        public double StationarySeconds { get; set; } = 3;
    }

    internal sealed class RescueStall
    {
        public string Unit { get; set; }
        public string Patient { get; set; }
        public int Step { get; set; }
        public double Distance { get; set; }
        public double Seconds { get; set; }
        public bool EmptyPath { get; set; }
        public string Replacement { get; set; }
        public int? RecoveredStep { get; set; }
    }

    // Privileged, current observations for both policies. No simulated path or future outcome.
    internal sealed class RescueApproach
    {
        public double Distance { get; set; }
        public bool Obstructed { get; set; }
        public bool Grouped { get; set; }
        public double Estimate { get; set; }
        public bool EmptyPath { get; set; }
        public bool Approaching { get; set; }
        public bool Started { get; set; }
        public double Stationary { get; set; }
        public bool Stalled { get; set; }
    }

    internal sealed class RescuePlan
    {
        private readonly RescueSettings settings;
        private double lastProgress, bestDistance;
        private RescueStall stall;
        internal string Actor { get; private set; }
        internal string Patient { get; private set; }
        internal BattleAction Order { get; private set; }
        internal Dictionary<string, RescueApproach> Approaches { get; private set; }
        internal List<RescueStall> Stalls { get; } = new();

        internal RescuePlan(RescueSettings settings)
        {
            if (!(settings.ProgressMeters > 0 && settings.EmptyPathSeconds > 0
                && settings.StationarySeconds >= settings.EmptyPathSeconds))
                throw new ArgumentException("Invalid rescue progress thresholds.");
            this.settings = settings;
        }

        private static double Distance(BattleUnitObservation a, BattleUnitObservation b)
        {
            var x = b.Position.X - a.Position.X;
            var z = b.Position.Z - a.Position.Z;
            return Math.Sqrt(x * x + z * z);
        }

        private RescueApproach Estimate(BattleUnitObservation u, BattleUnitObservation patient, BattleUnitObservation elite,
            bool grouped)
        {
            var distance = Distance(u, patient);
            var dx = patient.Position.X - u.Position.X;
            var dz = patient.Position.Z - u.Position.Z;
            var x = elite.Position.X - u.Position.X;
            var z = elite.Position.Z - u.Position.Z;
            var along = x * dx + z * dz;
            var blocked = elite.Conscious && along > 0 && along < distance * distance
                && Math.Abs(x * dz - z * dx) < (u.Corpulence + elite.Corpulence) * distance;
            // Allow two feet beyond the two bodies for a potion. A spell also
            // has a delivery leg after casting. Movement can overlap potion cooldown.
            var gap = Math.Max(0, distance - u.Corpulence - patient.Corpulence - 0.6096);
            var travel = gap / Math.Max(0.1, u.Speed);
            var cooldown = Math.Max(0, u.StandardActionCooldown);
            var potion = MixedPolicy.Fighter(u.Id);
            var seconds = potion ? Math.Max(cooldown, travel) : cooldown + travel;
            if (gap > 0 && blocked) seconds += settings.EmptyPathSeconds;
            if (gap > 0 && !u.CanMove) seconds += 6;
            if (!u.Ready && u.Command == "UnitUseAbility") seconds += 1;
            return new RescueApproach { Distance = distance, Obstructed = blocked, Grouped = grouped, Estimate = seconds + 1 };
        }

        internal void Observe(BattleObservation o, OfflineBattle battle, string newlyDown)
        {
            Order = null;
            Approaches = null;
            if (Actor != null && (!o.Unit(Actor).Commandable || o.Unit(Actor).Ready
                || o.Unit(Patient).LifeState != "Unconscious"))
                Actor = null;
            if (stall != null && o.Unit(stall.Patient).LifeState != "Unconscious") stall = null;
            if (!o.Units.Any(u => MixedPolicy.Fighter(u.Id) && u.LifeState == "Unconscious"))
            {
                Patient = null;
                return;
            }
            var cures = o.Candidates.Where(c => c.Kind == BattleActionKind.UseAbility && !c.IsSwitch
                && MixedPolicy.Fighter(c.Target) && o.Unit(c.Target).LifeState == "Unconscious"
                && c.Ability.Contains("Cure")).ToArray();
            Patient = Actor != null ? Patient : cures.OrderByDescending(c => c.Target == newlyDown).FirstOrDefault()?.Target;
            if (Patient == null) return;
            var patient = o.Unit(Patient);
            Approaches = cures.Where(c => c.Target == Patient).Select(c => c.Unit)
                .Concat(Actor == null ? Array.Empty<string>() : new[] { Actor }).Distinct()
                .ToDictionary(id => id, id => Estimate(o.Unit(id), patient, o.Unit("elite"),
                    battle.Unit(id).View.AgentASP.ObstaclesGroup?.Count > 1));
            if (Actor != null)
            {
                var unit = battle.Unit(Actor);
                var command = unit.Commands.Raw.OfType<UnitUseAbility>().FirstOrDefault(c =>
                    c.TargetUnit == battle.Unit(Patient) && !c.IsFinished && c.Ability.Blueprint.name.Contains("Cure"));
                if (command != null)
                {
                    var approach = Approaches[Actor];
                    approach.Started = command.IsStarted;
                    approach.Approaching = !command.IsStarted && command.ShouldUnitApproach;
                    approach.EmptyPath = approach.Approaching && !(unit.View.AgentASP.Path?.vectorPath?.Count > 0);
                    var now = o.GameTime.TotalSeconds;
                    if (!approach.Approaching || bestDistance - approach.Distance >= settings.ProgressMeters)
                    {
                        bestDistance = approach.Distance;
                        lastProgress = now;
                        stall = null;
                    }
                    approach.Stationary = now - lastProgress;
                    if (!approach.Approaching || approach.Stationary <
                        (approach.EmptyPath ? settings.EmptyPathSeconds : settings.StationarySeconds)) return;
                    approach.Stalled = true;
                    if (stall == null)
                    {
                        stall = new RescueStall { Unit = Actor, Patient = Patient, Step = o.Step,
                            Distance = approach.Distance, Seconds = approach.Stationary, EmptyPath = approach.EmptyPath };
                        Stalls.Add(stall);
                    }
                }
                else Actor = null;
            }

            // The candidate set already accounts for spell slots, items and target legality.
            Order = cures.Where(c => c.Target == Patient && c.Unit != Actor
                    && (Actor != null || Patient == newlyDown || o.Unit(c.Unit).Ready))
                .OrderBy(c => Approaches[c.Unit].Estimate)
                .ThenByDescending(c => o.Unit(c.Unit).Ready)
                .ThenByDescending(c => c.Unit == "guard")
                .ThenByDescending(c => c.Ability.Contains("Serious"))
                .ThenByDescending(c => c.Ability.Contains("Moderate")).FirstOrDefault();
        }

        internal void Record(BattleObservation o, BattleAction cure)
        {
            if (Actor == cure.Unit && Patient == cure.Target) return;
            if (stall != null && cure.Target == stall.Patient && cure.Unit != stall.Unit)
                stall.Replacement = cure.Unit;
            stall = null;
            Actor = cure.Unit;
            Patient = cure.Target;
            lastProgress = o.GameTime.TotalSeconds;
            bestDistance = Distance(o.Unit(Actor), o.Unit(Patient));
        }

        internal void AfterStep(BattleObservation o)
        {
            foreach (var incident in Stalls)
                if (incident.RecoveredStep == null && o.Unit(incident.Patient).Conscious)
                    incident.RecoveredStep = o.Step;
        }
    }
}

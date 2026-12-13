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
        public double RetryAngleDegrees { get; set; } = 30;
        public double ObstacleChangeMeters { get; set; } = 1;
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
        public double Bearing { get; set; }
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
        public bool Pending { get; set; }
        public bool FailedRoute { get; set; }
        public bool Approaching { get; set; }
        public bool Started { get; set; }
        public double Stationary { get; set; }
        public bool Stalled { get; set; }
    }

    internal sealed class RescuePlan
    {
        private readonly RescueSettings settings;
        // A step has at most one order per actor. A patient can have several actors.
        private sealed class Progress
        {
            internal double Time, Distance;
            internal RescueStall Stall;
        }

        private sealed class Failure
        {
            internal RescueStall Stall;
            internal BattleUnitObservation Elite, Patient;
        }

        private readonly Dictionary<(string Patient, string Actor), Progress> progress = new();
        private readonly List<Failure> failures = new();
        internal Dictionary<string, Dictionary<string, RescueApproach>> Routes { get; } = new();
        internal bool Handling => Orders.Values.Any(a => a.Kind != BattleActionKind.UseAbility)
            || failures.Count != 0;
        internal Dictionary<string, BattleAction> Orders { get; } = new();
        internal List<RescueStall> Stalls { get; } = new();

        internal RescuePlan(RescueSettings settings)
        {
            if (!(settings.ProgressMeters > 0 && settings.EmptyPathSeconds > 0
                && settings.StationarySeconds >= settings.EmptyPathSeconds && settings.ObstacleChangeMeters > 0
                && settings.RetryAngleDegrees > 0 && settings.RetryAngleDegrees <= 180))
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
            // An inner melee unit in a standing group risks losing a decision
            // to a clipped path. Group membership alone is a poor predictor.
            if (potion && gap > 0 && grouped && blocked && Distance(u, elite) < Distance(patient, elite))
                seconds += settings.StationarySeconds;
            if (gap > 0 && !u.CanMove) seconds += 6;
            if (!u.Ready && u.Command == "UnitUseAbility") seconds += 1;
            return new RescueApproach { Distance = distance, Obstructed = blocked, Grouped = grouped, Estimate = seconds + 1 };
        }

        private static double Bearing(BattleUnitObservation actor, BattleUnitObservation patient) =>
            Math.Atan2(actor.Position.Z - patient.Position.Z, actor.Position.X - patient.Position.X) * 180 / Math.PI;

        private bool Failed(BattleUnitObservation actor, BattleUnitObservation patient, BattleUnitObservation elite)
        {
            var bearing = Bearing(actor, patient);
            return failures.Any(f => f.Stall.Patient == patient.Id && f.Stall.Unit == actor.Id
                && Math.Abs(Math.IEEERemainder(f.Stall.Bearing - bearing, 360)) < settings.RetryAngleDegrees
                && Distance(f.Elite, elite) < settings.ObstacleChangeMeters
                && Distance(f.Patient, patient) < settings.ObstacleChangeMeters);
        }

        private void Track(BattleObservation o, OfflineBattle battle, BattleUnitObservation patient,
            BattleUnitObservation actor, RescueApproach route, UnitUseAbility command)
        {
            var key = (patient.Id, actor.Id);
            var now = o.GameTime.TotalSeconds;
            if (!progress.TryGetValue(key, out var p))
                progress[key] = p = new Progress { Time = now, Distance = route.Distance };
            route.Pending = true;
            route.Started = command.IsStarted;
            route.Approaching = !command.IsStarted && command.ShouldUnitApproach;
            route.EmptyPath = route.Approaching && !(battle.Unit(actor.Id).View.AgentASP.Path?.vectorPath?.Count > 0);
            if (!route.Approaching || p.Distance - route.Distance >= settings.ProgressMeters)
            {
                p.Distance = route.Distance;
                p.Time = now;
                p.Stall = null;
            }
            route.Stationary = now - p.Time;
            if (!route.Approaching || route.Stationary <
                (route.EmptyPath ? settings.EmptyPathSeconds : settings.StationarySeconds)) return;
            route.Stalled = true;
            if (patient.LifeState != "Unconscious" || p.Stall != null) return;
            p.Stall = new RescueStall { Unit = actor.Id, Patient = patient.Id, Step = o.Step,
                Distance = route.Distance, Seconds = route.Stationary, EmptyPath = route.EmptyPath,
                Bearing = Bearing(actor, patient) };
            Stalls.Add(p.Stall);
            failures.Add(new Failure { Stall = p.Stall, Elite = o.Unit("elite"), Patient = patient });
        }

        internal void Observe(BattleObservation o, OfflineBattle battle, string newlyDown)
        {
            Routes.Clear();
            Orders.Clear();
            failures.RemoveAll(f => o.Unit(f.Patient.Id).LifeState != "Unconscious");
            var cures = o.Candidates.Where(c => c.Kind == BattleActionKind.UseAbility && !c.IsSwitch
                && c.Target != null && c.Ability.Contains("Cure")).ToArray();
            var elite = o.Unit("elite");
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
                    var route = routes[actor.Id] = Estimate(actor, patient, elite, unit.View.AgentASP.ObstaclesGroup?.Count > 1);
                    if (command != null)
                    {
                        Track(o, battle, patient, actor, route, command);
                        if (down) busy.Add(actor.Id);
                    }
                    route.FailedRoute = Failed(actor, patient, elite);
                }
                if (down || routes.Count > 0) Routes[patient.Id] = routes;
            }
            foreach (var key in progress.Keys.ToArray())
                if (!Routes.TryGetValue(key.Patient, out var routes) || !routes.TryGetValue(key.Actor, out var a) || !a.Pending)
                    progress.Remove(key);

            foreach (var pair in Routes)
            {
                var patient = pair.Key;
                if (!MixedPolicy.Fighter(patient) || o.Unit(patient).LifeState != "Unconscious") continue;
                var routes = pair.Value;
                foreach (var actor in routes.Where(a => a.Value.Pending))
                {
                    // After exhausting the approaches, fight until the geometry changes.
                    var id = actor.Key;
                    Orders[id] = actor.Value.Stalled ? o.Candidates.FirstOrDefault(c => c.Unit == id
                        && c.Kind == BattleActionKind.Attack && c.Target == "elite" && c.Variant == null)
                        ?? BattleAction.Wait(id) : BattleAction.Wait(id);
                }
                if (routes.Any(a => a.Value.Pending && !a.Value.Stalled && o.Unit(a.Key).Commandable)) continue;
                var interrupt = patient == newlyDown || routes.Values.Any(a => a.Stalled);
                var order = cures.Where(c => c.Target == patient && !busy.Contains(c.Unit)
                        && routes.TryGetValue(c.Unit, out var route) && !route.FailedRoute
                        && (interrupt || o.Unit(c.Unit).Ready))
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

        internal void Record(BattleObservation o, BattleAction cure)
        {
            foreach (var p in progress.Values)
                if (p.Stall != null && p.Stall.Patient == cure.Target && p.Stall.Unit != cure.Unit)
                    p.Stall.Replacement ??= cure.Unit;
            var key = (cure.Target, cure.Unit);
            if (!progress.ContainsKey(key))
                progress[key] = new Progress { Time = o.GameTime.TotalSeconds,
                    Distance = Distance(o.Unit(cure.Unit), o.Unit(cure.Target)) };
        }

        internal void AfterStep(BattleObservation o)
        {
            foreach (var key in progress.Keys.ToArray())
                if (o.Unit(key.Patient).Conscious) progress[key].Stall = null;
            foreach (var incident in Stalls)
                if (incident.RecoveredStep == null && o.Unit(incident.Patient).Conscious)
                    incident.RecoveredStep = o.Step;
        }
    }
}

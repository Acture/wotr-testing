using System;
using System.Linq;
using System.Text.Json.Serialization;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules.Damage;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Commands.Base;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    // The schedule and measurements stay on the fixture side of the policy interface.
    internal sealed class MidfightFall : IUnitCommandActHandler, IGlobalRulebookHandler<RuleHealDamage>
    {
        public int Delay { get; }
        public string Preferred { get; }
        public double? CombatAt { get; private set; }
        public string Target { get; private set; }
        public int Damage { get; private set; }
        public int? HpAfter { get; private set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Fatal { get; private set; }
        public double? DownAt { get; private set; }
        public double? EyeBefore { get; private set; }
        public double? AttackBefore { get; private set; }
        public double? Response { get; private set; }
        public string Responder { get; private set; }
        public double? CureAct { get; private set; }
        public double? HealEffect { get; private set; }
        public double? Recovered { get; private set; }
        public double? Resumed { get; private set; }
        public int Wards { get; private set; }
        public int AttackCover { get; private set; }
        private UnitEntityData patient;
        private double downTime;
        private double SinceFall => Game.Instance.Player.GameTime.TotalSeconds - downTime;

        internal MidfightFall(int delay, string preferred)
        {
            Delay = delay;
            Preferred = preferred;
        }

        internal BattleObservation Advance(BattleEnvironment env, BattleObservation o, double start,
            Func<double> eye, Func<double> attack)
        {
            if (Target != null || !Game.Instance.Player.IsInCombat) return o;
            var elapsed = o.GameTime.TotalSeconds - start;
            CombatAt ??= elapsed;
            if (elapsed < CombatAt.Value + Delay) return o;
            var fighter = o.Units.FirstOrDefault(u => u.Id == Preferred && u.Conscious)
                ?? o.Units.FirstOrDefault(u => (u.Id is "fighter" or "fighter2") && u.Conscious);
            if (fighter == null) return o;
            Target = fighter.Id;
            patient = env.Battle.Unit(Target);
            Damage = fighter.HitPoints + 1;
            MixedEncounter.Hit(env.Battle, Target, Damage);
            var after = env.Observe();
            // An attack can land before the life controller ticks in the same frame.
            // Count a direct death as a fall. Target consumes the hit even if the
            // patient stays conscious, in which case there is no recovery to time.
            var settled = after.Unit(Target);
            HpAfter = settled.HitPoints;
            if (settled.Conscious) return after;
            Fatal = settled.LifeState == "Dead";
            downTime = after.GameTime.TotalSeconds;
            DownAt = downTime - start;
            EyeBefore = eye();
            AttackBefore = attack();
            return after;
        }

        internal void Record(BattleAction[] actions)
        {
            if (!DownAt.HasValue || Recovered.HasValue) return;
            foreach (var a in actions.Where(a => a.Kind == BattleActionKind.UseAbility))
            {
                if (a.Target == Target && a.Ability.Contains("Cure") && !Response.HasValue)
                {
                    Response = SinceFall;
                    Responder = a.Unit;
                }
                if (a.Ability.Contains("FalseLifeGreater")) Wards++;
                if (a.Unit == "witch" && a.Ability.Contains("EvilEyeAttackAbility")) AttackCover++;
            }
        }

        internal void AfterStep(BattleObservation o)
        {
            if (DownAt.HasValue && o.Unit(Target).Conscious) Recovered ??= SinceFall;
        }

        public void OnEventAboutToTrigger(RuleHealDamage e) { }

        public void OnEventDidTrigger(RuleHealDamage e)
        {
            // A touch spell can act before the caster reaches the patient.
            if (DownAt.HasValue && !Recovered.HasValue && e.Target == patient
                && !e.IsFake && !e.Interrupted && e.Value > 0)
                HealEffect ??= SinceFall;
        }

        public void HandleUnitCommandDidAct(UnitCommand command)
        {
            if (!DownAt.HasValue || command is not UnitUseAbility use) return;
            var name = use.Ability.Blueprint.name;
            if (!Recovered.HasValue && command.TargetUnit == patient && name.Contains("Cure"))
                CureAct ??= SinceFall;
            if (Recovered.HasValue && name is "WitchHexEvilEyeACAbility" or "WitchHexEvilEyeAttackAbility")
                Resumed ??= SinceFall;
        }
    }
}

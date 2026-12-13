using System;
using System.Linq;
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
            HpAfter = after.Unit(Target).HitPoints;
            if (after.Unit(Target).LifeState != "Unconscious")
                throw new InvalidOperationException("Scenario hit did not cause unconsciousness.");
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

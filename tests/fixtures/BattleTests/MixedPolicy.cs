using System;
using System.Collections.Generic;
using System.Linq;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    // One instance per fight. Both the teacher and clone can see the elite's current target
    // and consecutive short applications observed on the elite. No future rolls or seed.
    internal sealed class MixedPolicy
    {
        public string Focus { get; private set; }
        public int ShortArmor { get; private set; }
        public int ShortAttack { get; private set; }
        public int MissedArmor { get; private set; }
        public int MissedAttack { get; private set; }
        public Dictionary<string, int> Triggers { get; } = new();
        public Dictionary<string, int> Responses { get; } = new();
        public int HarmfulAlly { get; private set; }
        public int HarmfulDown { get; private set; }
        public int Fatigue { get; private set; }
        public int Revivals { get; private set; }
        private readonly HashSet<string> active = new();
        private readonly Dictionary<string, (bool Armor, int Before)> pending = new();
        private int armorCount, attackCount;
        private readonly bool two;

        internal MixedPolicy(bool two) => this.two = two;

        private static bool Low(BattleUnitObservation u) => u.Conscious && u.HitPoints * 100 <= 35 * u.MaxHitPoints;
        private static bool Fighter(string id) => id is "fighter" or "fighter2";
        private static bool Buffed(BattleUnitObservation u) => u.Buffs.Any(b => b.Name == "HeroismBuff");

        internal void Observe(BattleObservation o, OfflineBattle battle, int armor, int attack, int acTotal, int attackTotal)
        {
            var target = battle.Unit("elite").Commands.Raw.FirstOrDefault(c => c?.TargetUnit != null)?.TargetUnit;
            Focus = battle.Units.FirstOrDefault(u => u.Unit == target)?.Id;
            ShortArmor = armor;
            ShortAttack = attack;
            armorCount = acTotal;
            attackCount = attackTotal;
            // A command that returns to ready without an application is distinct from a one-round save.
            foreach (var id in pending.Keys.ToArray())
            {
                if (!o.Unit(id).Ready) continue;
                var cast = pending[id];
                if (cast.Armor) MissedArmor = acTotal == cast.Before ? MissedArmor + 1 : 0;
                else MissedAttack = attackTotal == cast.Before ? MissedAttack + 1 : 0;
                pending.Remove(id);
            }
            void Track(string key, bool value)
            {
                if (!value) active.Remove(key);
                else if (active.Add(key)) Triggers[key] = Triggers.TryGetValue(key, out var n) ? n + 1 : 1;
            }
            var down = o.Units.Any(u => Fighter(u.Id) && !u.Conscious);
            if (!down && active.Contains("down")) Revivals++;
            Track("down", down);
            Track("low", o.Units.Any(u => Fighter(u.Id) && Low(u)));
            Track("short", armor >= 2 || attack >= 2);
            Track("miss", MissedArmor >= 2 || MissedAttack >= 2);
            Track("focus", Focus is "witch" or "guard");
            Track("pressure", o.Units.Any(u => Fighter(u.Id) && u.HitPoints * 4 <= 3 * u.MaxHitPoints));
        }

        internal BattleAction Choose(BattleObservation o, string id, string policy)
        {
            var me = o.Unit(id);
            var free = two ? EvilEyeBenchmark.Choose(o, id, "eye") : DualWitchEncounter.Choose(o, id, "full");
            if (policy == "free") return free;
            if (!me.Ready) return policy == "adaptive" ? free : BattleAction.Wait(id);
            var mine = o.Candidates.Where(c => c.Unit == id && !c.IsSwitch && !c.AnyPoint).ToArray();
            var basic = mine.FirstOrDefault(c => c.Kind == BattleActionKind.Attack && c.Target == "elite" && c.Variant == null)
                ?? mine.First(c => c.Kind == BattleActionKind.Wait);
            if (policy == "basic") return basic;
            BattleAction Spell(string suffix, string target = "elite") => mine.FirstOrDefault(c =>
                c.Kind == BattleActionKind.UseAbility && c.Target == target && c.Ability.EndsWith(suffix, StringComparison.Ordinal));
            BattleAction Cure(string who) => Spell("CureSeriousWoundsCast", who) ?? Spell("CureModerateWoundsCast", who)
                ?? Spell("CureLightWoundsCast", who);
            var adapt = policy == "adaptive";
            var fighters = o.Units.Where(u => Fighter(u.Id)).OrderBy(u => u.HitPoints).ToArray();
            var patient = fighters.FirstOrDefault(u => u.LifeState != "Dead") ?? fighters.First();
            var rescue = !patient.Conscious && patient.LifeState != "Dead";
            if (Fighter(id))
            {
                if (rescue && Cure(patient.Id) is BattleAction aid) return aid;
                if (Low(me) && (Spell("PotionOfCureSeriousWounds", null) ?? Spell("PotionOfCureModerateWounds", null)) is BattleAction potion)
                    return potion;
                return adapt ? free : basic;
            }

            var healer = two || id == "guard" || !o.Unit("guard").Conscious;
            if (rescue && healer && Cure(patient.Id) is BattleAction save) return save;
            if (Focus == id && me.TemporaryHitPoints == 0 && Spell("FalseLifeGreater", null) is BattleAction protect)
                return protect;
            if (Low(patient) && healer && (adapt || policy == "sustain") && Cure(patient.Id) is BattleAction heal)
                return heal;
            var ally = fighters.FirstOrDefault(u => u.Conscious && !Buffed(u));
            var missed = (id == "witch" ? MissedArmor : MissedAttack) >= 2;
            var shortRun = (id == "witch" ? ShortArmor : ShortAttack) >= 2;
            // Once the front line takes a quarter of its health in damage, spend the
            // long failed-save window supporting it instead of chipping with a cantrip.
            var window = active.Contains("pressure") && free.Ability?.EndsWith(":DivineZap", StringComparison.Ordinal) == true;
            // Avoid both witches committing a slot to the same ally on one decision.
            if (ally != null && (id == "witch" || !o.Unit("witch").Conscious)
                && (adapt ? missed || shortRun || window : policy != "burst")
                && Spell(":Heroism", ally.Id) is BattleAction boost) return boost;
            if (adapt && shortRun && id == "guard" && Spell(":Boneshaker") is BattleAction strike)
                return strike;
            if (adapt && !missed && !window && fighters.Any(u => u.Conscious)) return free;
            return Spell(":Boneshaker") ?? Spell(":EarPiercingScream") ?? Spell("HideousLaughterTiefling")
                ?? Spell(":DivineZap") ?? basic;
        }

        internal void Record(BattleObservation o, BattleAction[] chosen)
        {
            foreach (var action in chosen.Where(c => c.Kind == BattleActionKind.UseAbility))
            {
                var slot = o.Unit(action.Unit).Slots.Single(s => s.Id == action.Ability);
                if (action.Target == "elite" && slot.Blueprint.EndsWith("EvilEyeACAbility", StringComparison.Ordinal))
                    pending[action.Unit] = (true, armorCount);
                if (action.Target == "elite" && slot.Blueprint.EndsWith("EvilEyeAttackAbility", StringComparison.Ordinal))
                    pending[action.Unit] = (false, attackCount);
                if (slot.Blueprint.Contains("TouchOfFatigue")) Fatigue++;
                if (action.Target != null && o.Unit(action.Target).Side == "party" && IsHarmful(slot))
                {
                    HarmfulAlly++;
                    if (!o.Unit(action.Target).Conscious) HarmfulDown++;
                }
                foreach (var key in active)
                {
                    var reacts = key switch
                    {
                        "down" => action.Target != null && Fighter(action.Target) && !o.Unit(action.Target).Conscious && action.Ability.Contains("Cure"),
                        "low" => action.Ability.Contains("Cure") && Low(o.Unit(action.Target ?? action.Unit)),
                        "short" => slot.Blueprint is "Heroism" or "Boneshaker",
                        "miss" => slot.Blueprint is "Heroism" or "Boneshaker" or "EarPiercingScream",
                        "focus" => Focus == action.Unit && slot.Blueprint == "FalseLifeGreater",
                        "pressure" => slot.Blueprint is "Heroism" or "Boneshaker" or "EarPiercingScream",
                        _ => false,
                    };
                    if (reacts) Responses[key] = Responses.TryGetValue(key, out var n) ? n + 1 : 1;
                }
            }
        }

        // Cure spells can harm undead enemies but heal this living roster.
        internal static bool IsHarmful(BattleSlotObservation slot) =>
            slot.EffectOnAlly == "Harmful" || (slot.EffectOnEnemy == "Harmful" && !slot.Blueprint.Contains("Cure"));
    }
}

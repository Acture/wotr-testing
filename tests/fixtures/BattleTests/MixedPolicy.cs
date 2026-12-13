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
        public string NewlyDown { get; private set; }
        public string Rescuing { get; private set; }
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
        public string Opening { get; private set; }
        public int DamageAfterHex { get; private set; }
        public int HexAfterDamage { get; private set; }
        public int RushDecisions { get; private set; }
        public int MaintenanceDecisions { get; private set; }
        private readonly HashSet<string> active = new();
        private readonly HashSet<string> standing = new();
        private readonly Dictionary<string, (bool Armor, int Before)> pending = new();
        private int armorCount, attackCount;
        private string patientId;
        private BattleAction firstAid;
        private string lastOrder;

        private static bool Low(BattleUnitObservation u) => u.Conscious && u.HitPoints * 100 <= 35 * u.MaxHitPoints;
        private static bool Fighter(string id) => id is "fighter" or "fighter2";
        private static bool Buffed(BattleUnitObservation u) => u.Buffs.Any(b => b.Name == "HeroismBuff");
        private static bool Hasted(BattleUnitObservation u) => u.Buffs.Any(b => b.Name == "HasteBuff");
        private static bool TwoFighters(BattleObservation o) => o.Units.Any(u => u.Id == "fighter2");
        private static bool Hurt(BattleUnitObservation u) => u.HitPoints * 4 <= 3 * u.MaxHitPoints;

        // A rough damage budget, never a prediction of the next roll. Re-evaluate
        // even during a race: dead casters and spent slots cannot finish the job.
        private bool Rush(BattleObservation o)
        {
            var elite = o.Unit("elite");
            var budget = o.Units.Where(u => u.Side == "party" && u.Conscious)
                .SelectMany(u => u.Slots).Sum(s => Math.Max(0, s.Uses) * (s.Blueprint switch
                {
                    "Boneshaker" => 12,
                    "EarPiercingScream" => 8,
                    _ => 0,
                }));
            var pressing = active.Contains("rush");
            var support = pressing && o.Units.Any(u => Fighter(u.Id) && u.Conscious && (Hasted(u) || Buffed(u)));
            if (budget == 0 || elite.HitPoints > budget + (support ? 36 : 12)) return false;
            if (elite.HitPoints <= 12) return true;
            if (elite.Buffs.Any(b => b.Name is "WitchHexEvilEyeACBuff" or "WitchHexEvilEyeAttackBuff")) return false;
            return pressing || o.Units.Any(u => Fighter(u.Id) && (!u.Conscious || Hurt(u)))
                || (Focus is "witch" or "guard" && Low(o.Unit(Focus)));
        }

        private void AssignRescue(BattleObservation o)
        {
            firstAid = null;
            if (Rescuing != null && !o.Unit(Rescuing).Ready && o.Unit(Rescuing).Commandable
                && o.Unit(patientId).LifeState == "Unconscious") return;
            Rescuing = null;
            // The nearer fighter can stall outside potion reach when the elite
            // blocks the approach. Keep that fighter engaged if a witch can heal.
            var elite = o.Unit("elite").Position;
            float DistanceSquared(string id)
            {
                var p = o.Unit(id).Position;
                var x = p.X - elite.X;
                var z = p.Z - elite.Z;
                return x * x + z * z;
            }

            // A new casualty warrants replacing one in-flight order. Otherwise
            // wait for a ready rescuer. A fighter can administer a potion too.
            firstAid = o.Candidates.Where(c => c.Target != null && Fighter(c.Target)
                    && o.Unit(c.Target).LifeState == "Unconscious"
                    && (c.Target == NewlyDown || o.Unit(c.Unit).Ready)
                    && !c.IsSwitch && c.Kind == BattleActionKind.UseAbility && c.Ability.Contains("Cure"))
                .OrderByDescending(c => c.Target == NewlyDown)
                .ThenBy(c => Fighter(c.Unit) && DistanceSquared(c.Unit) < DistanceSquared(c.Target))
                .ThenByDescending(c => o.Unit(c.Unit).Ready)
                .ThenByDescending(c => c.Unit == "guard")
                .ThenByDescending(c => Fighter(c.Unit))
                .ThenByDescending(c => c.Ability.Contains("Serious"))
                .ThenByDescending(c => c.Ability.Contains("Moderate")).FirstOrDefault();
        }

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
            NewlyDown = o.Units.FirstOrDefault(u => standing.Contains(u.Id) && u.LifeState == "Unconscious")?.Id;
            standing.Clear();
            foreach (var u in o.Units.Where(u => Fighter(u.Id) && u.Conscious)) standing.Add(u.Id);
            AssignRescue(o);
            if (!down && active.Contains("down")) Revivals++;
            Track("down", down);
            Track("low", o.Units.Any(u => Fighter(u.Id) && Low(u)));
            Track("short", armor >= 2 || attack >= 2);
            Track("miss", MissedArmor >= 2 || MissedAttack >= 2);
            Track("focus", Focus is "witch" or "guard");
            var rush = Rush(o);
            Track("rush", rush);
            if (rush) RushDecisions++;
            else MaintenanceDecisions++;
            Track("pressure", o.Units.Any(u => Fighter(u.Id) && Hurt(u)));
        }

        internal BattleAction Choose(BattleObservation o, string id, string policy)
        {
            var me = o.Unit(id);
            var two = TwoFighters(o);
            var free = two ? EvilEyeBenchmark.Choose(o, id, "eye") : DualWitchEncounter.Choose(o, id, "full");
            if (policy == "free") return free;
            // Keep Heroism in a damage race. A low fighter who still has
            // extra attacks is worth an additional healing action.
            if (policy == "adaptive" && active.Contains("rush"))
                policy = o.Units.Any(u => Fighter(u.Id) && Hasted(u) && Low(u)) ? "sustain" : "hero";
            if (policy == "adaptive" && firstAid?.Unit == id) return firstAid;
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
                if (!adapt && rescue && Cure(patient.Id) is BattleAction aid) return aid;
                if (Low(me) && (Spell("PotionOfCureSeriousWounds", null) ?? Spell("PotionOfCureModerateWounds", null)) is BattleAction potion)
                    return potion;
                return adapt ? free : basic;
            }

            var healer = two || id == "guard" || !o.Unit("guard").Conscious;
            if (adapt && rescue)
            {
                // Another unit is handling the cure. Cover the exposed party.
                if (Focus == id && me.TemporaryHitPoints == 0 && Spell("FalseLifeGreater", null) is BattleAction ward)
                    return ward;
                if (!o.Unit("elite").Buffs.Any(b => b.Name == "WitchHexEvilEyeAttackBuff")
                    && Spell("EvilEyeAttackAbility") is BattleAction cover) return cover;
            }
            if (!adapt && rescue && healer && Cure(patient.Id) is BattleAction save) return save;
            // Reserve the refresh and the short wait just before it. The guard
            // can interrupt for a rescue, but a conscious fighter has potions.
            if (adapt && fighters.Any(u => u.Conscious)
                && (free.Kind == BattleActionKind.Wait || free.Ability?.Contains("EvilEye") == true))
                return free;
            if (Focus == id && me.TemporaryHitPoints == 0 && Spell("FalseLifeGreater", null) is BattleAction protect)
                return protect;
            if (Low(patient) && healer && (adapt || policy == "sustain") && Cure(patient.Id) is BattleAction heal)
                return heal;
            var ally = fighters.FirstOrDefault(u => u.Conscious && !Buffed(u));
            // Buff early in a long window. Only one witch commits a slot.
            if (ally != null && (id == "witch" || !o.Unit("witch").Conscious) && policy != "burst"
                && Spell(":Heroism", ally.Id) is BattleAction boost) return boost;
            // A lone witch can protect both fighters once the AC penalty has
            // a full round to spare. Never queue this over a pending refresh.
            if (adapt && two && fighters.Any(u => u.Conscious))
            {
                var elite = o.Unit("elite");
                if (elite.Buffs.Any(b => b.Name == "WitchHexEvilEyeACBuff" && b.Remaining?.TotalSeconds > 6.5)
                    && !elite.Buffs.Any(b => b.Name == "WitchHexEvilEyeAttackBuff")
                    && Spell("EvilEyeAttackAbility") is BattleAction weaken)
                    return weaken;
            }
            if (adapt && !fighters.Any(Hurt) && fighters.Any(u => u.Conscious)) return free;
            return Spell(":Boneshaker") ?? Spell(":EarPiercingScream") ?? Spell("HideousLaughterTiefling")
                ?? Spell(":DivineZap") ?? basic;
        }

        internal void Record(BattleObservation o, BattleAction[] chosen)
        {
            // Count decisions from the actual controller, including the clone.
            // The teacher's hypothetical rush state alone cannot describe them.
            var order = chosen.Any(a => a.Ability?.Contains("EvilEye") == true) ? "hex"
                : chosen.Any(a => a.Ability?.EndsWith(":Boneshaker") == true
                    || a.Ability?.EndsWith(":EarPiercingScream") == true) ? "damage" : "other";
            if (o.Step == 0)
                Opening = order == "other" && chosen.Any(a => a.Ability?.EndsWith(":Heroism") == true
                    || a.Ability?.Contains("Cure") == true) ? "support" : order;
            if (order == "damage" && lastOrder == "hex") DamageAfterHex++;
            if (order == "hex" && lastOrder == "damage") HexAfterDamage++;
            if (order != "other") lastOrder = order;
            foreach (var action in chosen.Where(c => c.Kind == BattleActionKind.Attack && o.Unit(c.Target).Side == "party"))
            {
                HarmfulAlly++;
                if (!o.Unit(action.Target).Conscious) HarmfulDown++;
            }
            foreach (var action in chosen.Where(c => c.Kind == BattleActionKind.UseAbility))
            {
                var slot = o.Unit(action.Unit).Slots.Single(s => s.Id == action.Ability);
                if (action.Target != null && Fighter(action.Target) && !o.Unit(action.Target).Conscious
                    && action.Ability.Contains("Cure"))
                {
                    Rescuing = action.Unit;
                    patientId = action.Target;
                }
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
                        "rush" => slot.Blueprint is "Boneshaker" or "EarPiercingScream",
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

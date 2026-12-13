using System;
using System.Linq;
using Kingmaker.EntitySystem.Stats;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    internal static class DualWitchEncounter
    {
        private const string PlayerFaction = "72f240260881111468db610b6c37c099";
        private const string WitchClass = "1b9873f1e7bfe5449bc84d03e9c8e3cc";
        private const string LightCrossbow = "511c97c1ea111444aa186b1a58496664";
        private const string FastHealing2 = "7ada82367e07da04f9421fa8d2818945";
        private const string FastHealing5 = "37a5e51e9e3a23049a77ba70b4e7b2d2";

        internal static BattleScenario Scenario(int armor = 27, int hp = 53, int strength = 20, MixedEncounter mix = null)
        {
            var s = new BattleScenario(mix?.Name ?? "evil-eye-dual")
            {
                MainCharacter = "fighter", Area = Guids.KenabresBurning,
                StartTime = new TimeSpan(12, 0, 30), Difficulty = Kingmaker.Settings.GameDifficultyOption.Core,
            };
            s.ControlledSides.Add("party");
            void AddFighter(string id, float x, float z)
            {
                var f = s.Unit(id, "party", Guids.Fighter).WithBaseStat(StatType.Strength, 26)
                    .WithBaseStat(StatType.AC, 13).WithBaseStat(StatType.AdditionalDamage, 0)
                    .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(x, 40, z);
                if (mix != null) f.WithClassLevels(Guids.FighterClass, 3);
                var haste = mix?.Haste ?? 15;
                if (haste > 0) f.WithBuff(EvilEyeBenchmark.Haste, haste);
            }
            AddFighter("fighter", 50, -68);

            // WoundedPeasant1 and WoundedPeasant2 start without equipment. Keep their racial variations.
            void AddWitch(string id, string blueprint, float x, float z)
            {
                s.Unit(id, "party", blueprint).WithFaction(PlayerFaction).WithClassLevels(WitchClass, 8)
                    .WithBaseStat(StatType.AC, 22).WithBaseStat(StatType.Intelligence, 20)
                    .WithBaseStat(StatType.Constitution, 14).WithFact(EvilEyeBenchmark.EvilEye)
                    .Equip(BattleSlot.PrimaryHand, LightCrossbow).At(x, 40, z);
                s.Companions.Add(id);
            }
            AddWitch("witch", "08dd814a6f10307488f4f9ad8d1838d4", mix?.WitchX ?? 47.2f, mix?.WitchZ ?? -65.2f);
            if (mix?.TwoFighters == true)
            {
                AddFighter("fighter2", 50, -70.5f);
                s.Companions.Add("fighter2");
            }
            else AddWitch("guard", "abc5e6b2b18ad7d4db8e745eb5543f73", 45.8f, -64.4f);
            var enemy = s.Unit("elite", "enemies", Guids.Cultist).WithBaseStat(StatType.AC, armor)
                .WithBaseStat(StatType.HitPoints, hp).WithBaseStat(StatType.Strength, strength)
                .WithBaseStat(StatType.SaveWill, mix?.Will ?? 30).WithBaseStat(StatType.SaveFortitude, 20)
                .At(52, 40, -68).WithFact((mix?.FastHealing ?? 2) switch
                {
                    2 => FastHealing2,
                    5 => FastHealing5,
                    _ => throw new ArgumentOutOfRangeException(nameof(MixedEncounter.FastHealing)),
                });
            var enemyHaste = mix?.EnemyHaste ?? 18;
            if (enemyHaste > 0) enemy.WithBuff(EvilEyeBenchmark.Haste, enemyHaste);
            if (mix?.SpellResistance19 == true) enemy.WithFact("dcdd4bfe06782d040a577bc917f36cd3");
            return s;
        }

        internal static BattleAction Choose(BattleObservation o, string id, string policy)
        {
            var mine = o.Candidates.Where(c => c.Unit == id && !c.IsSwitch && !c.AnyPoint).ToArray();
            var wait = mine.First(c => c.Kind == BattleActionKind.Wait);
            var me = o.Unit(id);
            if (!me.Ready) return wait;
            var attack = mine.FirstOrDefault(c => c.Kind == BattleActionKind.Attack && c.Target == "elite" && c.Variant == null) ?? wait;
            if (policy == "basic") return attack;
            BattleAction Spell(string suffix, string target = "elite") => mine.FirstOrDefault(c =>
                c.Kind == BattleActionKind.UseAbility && c.Target == target && c.Ability.EndsWith(suffix, StringComparison.Ordinal));

            var fighter = o.Unit("fighter");
            var lowerArmor = policy is "full" or "ac";
            if (id == "fighter")
            {
                if (policy == "potlaugh" && fighter.HitPoints <= 43)
                    return Spell("PotionOfCureSeriousWounds", null) ?? Spell("PotionOfCureModerateWounds", null) ?? attack;
                return o.Step == 0 && lowerArmor ? wait : attack;
            }

            // Only the assigned witch queues a refresh. A long failed-save window leaves time for a cantrip.
            var armorRole = id == "witch";
            if (fighter.Conscious && (armorRole ? lowerArmor : policy is "full" or "atk"))
            {
                var variant = armorRole ? "AC" : "Attack";
                var hex = o.Unit("elite").Buffs.FirstOrDefault(b => b.Name == "WitchHexEvilEye" + variant + "Buff");
                var remaining = hex?.Remaining?.TotalSeconds ?? 0;
                if (remaining <= Math.Max(0, me.StandardActionCooldown) + 1.15)
                    return Spell("EvilEye" + variant + "Ability") ?? wait;
                if (remaining <= 6.5) return wait;
            }
            if (policy == "potlaugh" && Spell("HideousLaughterTiefling") is BattleAction laugh) return laugh;
            return Spell(":DivineZap") ?? Spell(":AcidSplash") ?? Spell(":RayOfFrost") ?? attack;
        }
    }
}

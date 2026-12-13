using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    [Collection("battles")]
    public sealed class DualWitchEncounterTests
    {
        private readonly BattleGame game;
        public DualWitchEncounterTests(BattleGame game) => this.game = game;

        [Fact]
        public void OpeningHasTwoDepletedWitchesAndTemporaryHasteOnBothSides()
        {
            game.RequireGame();
            using var env = BattleEnvironment.Start(DualWitchEncounter.Scenario(), 14001);
            EvilEyeBenchmark.Prepare(env.Battle);
            var o = env.Observe();
            Assert.Equal(new[] { "fighter", "witch", "guard" }, o.Commandable);
            Assert.False(o.Unit("elite").Controlled);
            var fighter = env.Battle.Unit("fighter");
            Assert.Equal(5, fighter.Descriptor.Progression.CharacterLevel);
            Assert.Equal(64, fighter.HPLeft);
            Assert.Equal(26, fighter.Stats.Strength.ModifiedValue);
            Assert.Equal(27, fighter.Stats.AC.ModifiedValue);
            Assert.Contains(o.Unit("fighter").Buffs, b => b.Name == "HasteBuff" && b.Remaining == TimeSpan.FromSeconds(90));
            var elite = env.Battle.Unit("elite");
            Assert.Equal(4, elite.Descriptor.Progression.CharacterLevel);
            Assert.Equal(64, elite.HPLeft);
            Assert.Equal(34, elite.Stats.AC.ModifiedValue);
            Assert.Equal(22, elite.Stats.Strength.ModifiedValue);
            Assert.Equal(32, elite.Stats.SaveWill.ModifiedValue);
            Assert.Equal(21, elite.Stats.SaveFortitude.ModifiedValue);
            Assert.Contains(o.Unit("elite").Buffs, b => b.Name == "HasteBuff" && b.Remaining == TimeSpan.FromSeconds(108));
            Assert.Contains(o.Unit("elite").Buffs, b => b.Name == "FastHealing2" && b.Remaining == null);

            foreach (var id in new[] { "witch", "guard" })
            {
                var witch = env.Battle.Unit(id);
                Assert.Equal(8, witch.Descriptor.Progression.CharacterLevel);
                Assert.Equal(22, witch.Stats.AC.BaseValue);
                Assert.Equal(20, witch.Stats.Intelligence.BaseValue);
                Assert.Equal(14, witch.Stats.Constitution.BaseValue);
                Assert.DoesNotContain(o.Unit(id).Buffs, b => b.Name == "HasteBuff");
                Assert.Equal(4, o.Unit(id).SpellSlots.Count);
                Assert.All(o.Unit(id).SpellSlots.Values, slots => Assert.Equal(0, slots));
                foreach (var variant in new[] { "AC", "Attack", "Saves" })
                    Assert.NotNull(Hex(o, id, variant));
                Assert.EndsWith(":DivineZap", DualWitchEncounter.Choose(o, id, "zap").Ability);
                Assert.Equal(BattleActionKind.Attack, DualWitchEncounter.Choose(o, id, "basic").Kind);
            }
            foreach (var policy in new[] { "full", "ac", "atk", "basic", "zap", "potlaugh" })
            {
                var opening = policy is "full" or "ac" ? BattleActionKind.Wait : BattleActionKind.Attack;
                Assert.Equal(opening, DualWitchEncounter.Choose(o, "fighter", policy).Kind);
            }
            Assert.EndsWith("EvilEyeACAbility", DualWitchEncounter.Choose(o, "witch", "full").Ability);
            Assert.EndsWith("EvilEyeAttackAbility", DualWitchEncounter.Choose(o, "guard", "full").Ability);
            Assert.EndsWith(":DivineZap", DualWitchEncounter.Choose(o, "guard", "ac").Ability);
            Assert.EndsWith(":DivineZap", DualWitchEncounter.Choose(o, "witch", "atk").Ability);
        }

        private static BattleAction Hex(BattleObservation o, string id, string variant) =>
            Assert.Single(o.Candidates, c => c.Unit == id && c.Kind == BattleActionKind.UseAbility &&
                c.Target == "elite" && c.Ability.EndsWith("EvilEye" + variant + "Ability", StringComparison.Ordinal));

        private sealed class Saves : IGlobalRulebookHandler<RuleSavingThrow>
        {
            internal readonly List<RuleSavingThrow> Rolls = new();
            public void OnEventAboutToTrigger(RuleSavingThrow e) { }
            public void OnEventDidTrigger(RuleSavingThrow e) => Rolls.Add(e);
        }

        [Theory]
        [InlineData("AC", StatType.AC)]
        [InlineData("Attack", StatType.AdditionalAttackBonus)]
        [InlineData("Saves", StatType.SaveWill, StatType.SaveFortitude, StatType.SaveReflex)]
        public void EachHexPenalizesUntilExpiryAndCanBeCastAgain(string variant, params StatType[] affected)
        {
            game.RequireGame();
            // Isolate the cast. The elite waits and the game resolves both Will saves.
            var scenario = DualWitchEncounter.Scenario();
            scenario.ControlledSides.Add("enemies");
            using var env = BattleEnvironment.Start(scenario, 14001);
            EvilEyeBenchmark.Prepare(env.Battle);
            var saves = new Saves();
            env.Battle.Subscribe(saves);
            var elite = env.Battle.Unit("elite");
            var caster = variant == "Attack" ? "guard" : "witch";
            var name = "WitchHexEvilEye" + variant + "Buff";
            foreach (var passed in new[] { true, false })
            {
                // After expiry lower the target's base Will for the second cast. Neither roll is overridden.
                if (!passed) elite.Stats.SaveWill.BaseValue = 0;
                var prior = affected.ToDictionary(stat => stat, stat => elite.Stats.GetStat(stat).ModifiedValue);
                var o = env.Step(Hex(env.Observe(), caster, variant)).Observation;
                var roll = Assert.Single(saves.Rolls);
                Assert.Same(elite, roll.Initiator);
                Assert.Equal(SavingThrowType.Will, roll.Type);
                Assert.Equal(passed, roll.Success);
                saves.Rolls.Clear();
                var buff = Assert.Single(o.Unit("elite").Buffs, b => b.Name == name);
                var rounds = passed ? 1 : 3 + env.Battle.Unit(caster).Stats.Intelligence.Bonus;
                var duration = TimeSpan.FromSeconds(rounds * 6);
                Assert.Equal(duration, buff.Remaining);
                foreach (var stat in affected)
                    Assert.Equal(prior[stat] - 4, elite.Stats.GetStat(stat).ModifiedValue);
                env.Battle.Run(duration - TimeSpan.FromSeconds(0.5));
                Assert.Contains(env.Observe().Unit("elite").Buffs, b => b.Name == name);
                env.Battle.Run(TimeSpan.FromSeconds(1));
                Assert.DoesNotContain(env.Observe().Unit("elite").Buffs, b => b.Name == name);
                foreach (var stat in affected)
                    Assert.Equal(prior[stat], elite.Stats.GetStat(stat).ModifiedValue);
            }
        }
    }
}

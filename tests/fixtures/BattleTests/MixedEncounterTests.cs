using System;
using System.Linq;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    [Collection("battles")]
    public sealed class MixedEncounterTests
    {
        private readonly BattleGame game;
        public MixedEncounterTests(BattleGame game) => this.game = game;

        private static MixedEncounter Opening(int hit, bool two = false) => new()
        {
            Name = "opening", Armor = 31, Hp = 120, Strength = 24, Will = 30, Haste = 15, EnemyHaste = 18,
            WitchX = 47.2f, WitchZ = -65.2f, OpeningDamage = hit, TwoFighters = two,
        };

        private static BattleEnvironment Start(MixedEncounter mix)
        {
            var env = BattleEnvironment.Start(mix.Scenario(), 61001, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(3) });
            mix.Prepare(env.Battle);
            return env;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PartyHasEightLevelsAndFullResources(bool two)
        {
            game.RequireGame();
            using var env = Start(Opening(0, two));
            var o = env.Observe();
            var p = new MixedPolicy(two);
            Assert.All(env.Battle.Side("party"), u => Assert.Equal(8, u.Descriptor.Progression.CharacterLevel));
            foreach (var u in o.Units.Where(u => u.Side == "party"))
            {
                if (u.Id is "witch" or "guard")
                    Assert.Equal(new[] { 6, 4, 4, 3 }, u.SpellSlots.Values);
                else Assert.Equal(3, u.ItemUses.Values.Sum());
            }
            Assert.EndsWith("EvilEyeACAbility", p.Choose(o, "witch", "adaptive").Ability);
            if (!two) Assert.EndsWith("EvilEyeAttackAbility", p.Choose(o, "guard", "adaptive").Ability);
            p.Observe(o, env.Battle, 2, 0, 2, 0);
            Assert.EndsWith(":Heroism", p.Choose(o, "witch", "adaptive").Ability);
            foreach (var arm in new[] { "burst", "hero", "sustain", "basic" })
                Assert.DoesNotContain("EvilEye", p.Choose(o, "witch", arm).Ability ?? "");
        }

        [Fact]
        public void DamageKnocksFighterOutAndRealCureBringsHimBack()
        {
            game.RequireGame();
            using var env = Start(Opening(101));
            var o = env.Observe();
            var p = new MixedPolicy(false);
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            Assert.False(o.Unit("fighter").Conscious);
            Assert.Equal(-1, o.Unit("fighter").HitPoints);
            var save = p.Choose(o, "guard", "adaptive");
            Assert.EndsWith("CureSeriousWoundsCast", save.Ability);
            Assert.Equal("fighter", save.Target);
            p.Record(o, new[] { save });
            Assert.Equal(0, p.HarmfulAlly);
            Assert.Equal(1, p.Responses["down"]);
            var zap = o.Candidates.Single(c => c.Unit == "witch" && c.Target == "fighter"
                && c.Kind == BattleActionKind.UseAbility && c.Ability.EndsWith(":DivineZap"));
            p.Record(o, new[] { zap });
            Assert.Equal(1, p.HarmfulAlly);
            Assert.Equal(1, p.HarmfulDown);
            for (var step = 0; step < 12 && !o.Unit("fighter").Conscious; step++)
                o = env.Step(o.Commandable.Select(id => p.Choose(o, id, "adaptive"))).Observation;
            Assert.True(o.Unit("fighter").Conscious);
            Assert.True(o.Unit("guard").SpellSlots["WitchSpellbook:4"] < 3);
        }

        [Fact]
        public void LowHealthUsesARealQuickSlot()
        {
            game.RequireGame();
            using var env = Start(Opening(74));
            var o = env.Observe();
            var p = new MixedPolicy(false);
            Assert.Equal(26, o.Unit("fighter").HitPoints);
            Assert.StartsWith("item:", p.Choose(o, "fighter", "adaptive").Ability);
            Assert.Equal(BattleActionKind.Wait, p.Choose(o, "fighter", "free").Kind);
        }
    }
}

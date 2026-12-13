using System;
using System.Linq;
using Kingmaker.UnitLogic.Parts;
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

        private static BattleEnvironment Start(MixedEncounter mix, int seed = 62799)
        {
            var env = BattleEnvironment.Start(mix.Scenario(), seed, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(3) });
            mix.Prepare(env.Battle);
            return env;
        }

        [Fact]
        public void ResetDoesNotRunThePreviousWitchsPendingConcentrationCheck()
        {
            game.RequireGame();
            var setup = new MixedEncounter
            {
                Name = "lowHit", Armor = 31, Hp = 75, Strength = 22, Will = 6, Haste = 22, EnemyHaste = 18,
                WitchX = 47.2f, WitchZ = -65.2f, OpeningDamage = 74, SpellResistance19 = true,
            };
            using var env = Start(setup, 74794);
            var witch = env.Battle.Unit("witch");
            var policy = new MixedPolicy();
            var o = env.Observe();
            for (var i = 0; i < 100; i++)
            {
                policy.Observe(o, env.Battle, 0, 0, 0, 0);
                var actions = o.Commandable.Select(id => policy.Choose(o, id, "sustain")).ToArray();
                policy.Record(o, actions);
                var result = env.Step(actions);
                o = result.Observation;
                policy.Rescue.AfterStep(o);
                if (result.Ended) break;
            }
            // Damage in the last frame queued a check for the next tick of the old fight.
            Assert.False(o.Unit("elite").Conscious);
            Assert.True(witch.Commands.Standard.IsRunning);
            env.Reset(74795);
            Assert.True(witch.IsDisposed);
            setup.Prepare(env.Battle);
            Assert.Equal(26, env.Observe().Unit("fighter").HitPoints);
        }

        [Fact]
        public void LeavingCombatWithAnUndeliveredTouchOfFatigueReleasesTheCharge()
        {
            game.RequireGame();
            var setup = Opening(0);
            using var env = BattleEnvironment.Start(setup.Scenario(), 5001, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(1.0 / 30) });
            setup.Prepare(env.Battle);
            var witch = env.Battle.Unit("witch");
            var o = env.Observe();
            var cast = o.Candidates.Single(c => c.Unit == "witch" && c.Target == "elite"
                && c.Ability?.EndsWith(":TouchOfFatigueCast") == true && c.Kind == BattleActionKind.UseAbility);
            env.Step(o.Commandable.Select(id => id == "witch" ? cast : BattleAction.Wait(id)));
            for (var i = 0; i < 300 && witch.Get<UnitPartTouch>() == null; i++)
                env.Battle.Run(TimeSpan.FromSeconds(1.0 / 30));
            Assert.True(witch.IsInCombat);
            var charge = Assert.IsType<UnitPartTouch>(witch.Get<UnitPartTouch>()).Ability;
            Assert.NotNull(charge.Spellbook);
            Assert.Equal(0, charge.Data.SpellLevel);
            long Hits() => Boundaries.Snapshot().Single(b => b.Id == "held-touch-lifetime").Hits;
            var before = Hits();
            RuleScope.Run("leave combat with held cantrip", () => witch.CombatState.LeaveCombat());
            Assert.Equal(before + 1, Hits());
            Assert.Null(witch.Get<UnitPartTouch>());
            Assert.True(charge.IsDisposed);
            Assert.Null(charge.Spellbook);
            Assert.Equal(o.Unit("witch").SpellSlots, env.Observe().Unit("witch").SpellSlots);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PartyHasEightLevelsAndFullResources(bool two)
        {
            game.RequireGame();
            var setup = Opening(0, two);
            if (two) setup.FastHealing = 5;
            using var env = Start(setup);
            var o = env.Observe();
            var p = new MixedPolicy();
            Assert.Contains(o.Unit("elite").Buffs, b => b.Name == "FastHealing" + setup.FastHealing);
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
            Assert.EndsWith("EvilEyeACAbility", p.Choose(o, "witch", "adaptive").Ability);
            foreach (var arm in new[] { "burst", "hero", "sustain", "basic" })
                Assert.DoesNotContain("EvilEye", p.Choose(o, "witch", arm).Ability ?? "");
        }

        [Fact]
        public void LowFighterDrinksWhileBothWitchesKeepTheirAssignments()
        {
            game.RequireGame();
            var setup = Opening(74);
            setup.Hp = 144;
            using var env = Start(setup);
            var o = env.Observe();
            var p = new MixedPolicy();
            p.Observe(o, env.Battle, 2, 2, 2, 2);
            Assert.Equal(26, o.Unit("fighter").HitPoints);
            Assert.Equal(BattleActionKind.Wait, p.Choose(o, "fighter", "free").Kind);
            Assert.EndsWith("EvilEyeACAbility", p.Choose(o, "witch", "adaptive").Ability);
            Assert.EndsWith("EvilEyeAttackAbility", p.Choose(o, "guard", "adaptive").Ability);
            Assert.StartsWith("item:", p.Choose(o, "fighter", "adaptive").Ability);
        }

        [Fact]
        public void AHealthyOpeningAndThenAShockChangeThePlanAgainstTheSameElite()
        {
            game.RequireGame();
            var setup = Opening(0);
            setup.Hp = 75;
            using var env = Start(setup, 63501);
            var p = new MixedPolicy();
            var o = env.Observe();
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            Assert.EndsWith("EvilEyeACAbility", p.Choose(o, "witch", "adaptive").Ability);
            for (var i = 0; i < 90 && !Kingmaker.Game.Instance.Player.IsInCombat; i++)
                env.Battle.Run(TimeSpan.FromSeconds(1.0 / 30));
            Assert.True(Kingmaker.Game.Instance.Player.IsInCombat);
            // Hurt enough to press the attack, above the emergency cure threshold.
            MixedEncounter.Hit(env.Battle, "fighter", 50);
            o = env.Observe();
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            Assert.Contains("rush", p.Triggers.Keys);
            Assert.EndsWith(":Boneshaker", p.Choose(o, "guard", "adaptive").Ability);
            EvilEyeBenchmark.Prepare(env.Battle);
            o = env.Observe();
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            Assert.EndsWith("EvilEyeAttackAbility", p.Choose(o, "guard", "adaptive").Ability);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ASeededFallHappensOnceAfterCombatBegins(bool two)
        {
            game.RequireGame();
            var setup = Opening(0, two);
            setup.Hp = 144;
            setup.FallMinSeconds = 9;
            setup.FallMaxSeconds = 15;
            var fall = RunToRecovery(setup, 63501);
            Assert.True(fall.DownAt >= fall.CombatAt + fall.Delay);
            Assert.Equal(-1, fall.HpAfter);
            Assert.True(fall.Response >= 0 && fall.CureAct >= fall.Response);
            Assert.True(fall.Recovered >= fall.CureAct);
            Assert.Equal(3, fall.EyeBefore);
        }

        private static MixedEncounter CrowdedMelee() => new()
        {
            Name = "blocked-approach", TwoFighters = true, Armor = 33, Hp = 140, Strength = 22, Will = 5,
            Haste = 25, EnemyHaste = 20, WitchX = 44, WitchZ = -68, FastHealing = 5,
            SpellResistance19 = true, FallMinSeconds = 9, FallMaxSeconds = 15,
        };

        [Theory]
        [InlineData(68009, "fighter2", "witch")]
        [InlineData(68010, "fighter2", "witch")]
        [InlineData(68002, "fighter", "fighter2")]
        [InlineData(68003, "fighter2", "fighter")]
        public void RescueKeepsTheFasterApproachInEitherDirection(int seed, string patient, string rescuer)
        {
            game.RequireGame();
            var p = new MixedPolicy();
            var fall = RunToRecovery(CrowdedMelee(), seed, p);
            Assert.Equal(patient, fall.Target);
            Assert.Equal(0, fall.Response);
            Assert.Equal(rescuer, fall.Responder);
            Assert.NotNull(fall.CureAct);
            Assert.True(fall.HealEffect >= fall.CureAct);
            Assert.True(fall.Recovered >= fall.HealEffect);
            Assert.Empty(p.Stalls);
        }

        [Theory]
        [InlineData(68009, "fighter")]
        [InlineData(68010, "fighter")]
        [InlineData(64591, "fighter2")]
        public void AStalledPotionOrderHandsOffToALegalCure(int seed, string fighter)
        {
            game.RequireGame();
            var p = new MixedPolicy();
            var fall = RunToRecovery(CrowdedMelee(), seed, p, fighter);
            Assert.Equal(fighter, fall.Responder);
            var stall = Assert.Single(p.Stalls);
            Assert.Equal(fighter, stall.Unit);
            Assert.True(stall.EmptyPath);
            Assert.True(stall.Distance > 1.61);
            Assert.Equal("witch", stall.Replacement);
            Assert.True(stall.RecoveredStep > stall.Step);
            Assert.True(fall.HealEffect >= fall.CureAct);
            Assert.True(fall.Recovered >= fall.HealEffect);
        }

        [Fact]
        public void TwoCuresForTheSamePatientHaveIndependentProgress()
        {
            game.RequireGame();
            var setup = Opening(101);
            using var env = BattleEnvironment.Start(setup.Scenario(), 63501, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(1.0 / 30) });
            setup.Prepare(env.Battle);
            var p = new MixedPolicy();
            var o = env.Observe();
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            var cures = o.Commandable.Select(id => o.Candidates.First(c => c.Unit == id
                && c.Kind == BattleActionKind.UseAbility && c.Target == "fighter"
                && c.Ability.Contains("CureSeriousWoundsCast"))).ToArray();
            Assert.Equal(2, cures.Length);
            p.Record(o, cures);
            o = env.Step(cures).Observation;
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            foreach (var id in new[] { "guard", "witch" })
            {
                Assert.True(p.Rescue.Routes["fighter"][id].Pending);
                Assert.Equal(BattleActionKind.Wait, p.Choose(o, id, "adaptive").Kind);
            }
        }

        [Fact]
        public void TwoFailedApproachesDoNotSendTheOriginalHealerBack()
        {
            game.RequireGame();
            var p = new MixedPolicy();
            RunToRecovery(CrowdedMelee(), 64524, p, "fighter");
            Assert.True(p.Stalls.Count >= 2);
            Assert.Equal("witch", p.Stalls[0].Replacement);
            Assert.Equal("witch", p.Stalls[1].Unit);
            Assert.Null(p.Stalls[1].Replacement);
        }

        [Fact]
        public void InvalidRetryGeometryFailsBeforeTheFirstOrder()
        {
            Assert.Throws<ArgumentException>(() => new MixedPolicy(new RescueSettings { RetryAngleDegrees = 0 }));
            Assert.Throws<ArgumentException>(() => new MixedPolicy(new RescueSettings { ObstacleChangeMeters = 0 }));
        }

        private static MidfightFall RunToRecovery(MixedEncounter setup, int seed, MixedPolicy p = null,
            string firstPotion = null)
        {
            using var env = Start(setup, seed);
            var o = env.Observe();
            var start = o.GameTime.TotalSeconds;
            var fall = setup.Schedule(o.Seed);
            env.Battle.Subscribe(fall);
            Assert.Equal(setup.Schedule(o.Seed).Delay, fall.Delay);
            Assert.InRange(fall.Delay, 9, 15);
            p ??= new MixedPolicy();
            for (var i = 0; i < 80 && !fall.Recovered.HasValue; i++)
            {
                o = fall.Advance(env, o, start, () => 3, () => 2);
                p.Observe(o, env.Battle, 0, 0, 0, 0);
                var actions = o.Commandable.Select(id => p.Choose(o, id, "adaptive")).ToArray();
                // Reproduce the old order even when the current teacher prefers the witch.
                if (firstPotion != null && fall.DownAt.HasValue && !fall.Response.HasValue)
                {
                    var potion = o.Candidates.First(c => c.Unit == firstPotion && c.Target == fall.Target
                        && c.Kind == BattleActionKind.UseAbility && c.Ability.Contains("CureSeriousWoundsCast"));
                    actions = o.Commandable.Select(id => id == firstPotion ? potion : BattleAction.Wait(id)).ToArray();
                }
                fall.Record(actions);
                p.Record(o, actions);
                var result = env.Step(actions);
                o = result.Observation;
                p.Rescue.AfterStep(o);
                fall.AfterStep(o);
                if (result.Ended) break;
            }
            Assert.Same(o, fall.Advance(env, o, start, () => 0, () => 0));
            return fall;
        }

        [Theory]
        [InlineData(74, 0)]
        [InlineData(74, 15)]
        [InlineData(101, 15)]
        public void SmallEliteAndWoundedFrontLineFavorDirectSpells(int damage, int haste)
        {
            game.RequireGame();
            var setup = Opening(damage);
            setup.Hp = 75;
            setup.Haste = haste;
            using var env = Start(setup);
            var o = env.Observe();
            var p = new MixedPolicy();
            p.Observe(o, env.Battle, 0, 0, 0, 0);
            Assert.Contains("rush", p.Triggers.Keys);
            var witch = p.Choose(o, "witch", "adaptive");
            var boost = damage < 100;
            Assert.EndsWith(boost ? ":Heroism" : ":Boneshaker", witch.Ability);
            Assert.Equal(boost ? "fighter" : "elite", witch.Target);
            var guard = p.Choose(o, "guard", "adaptive");
            var heal = damage > 100 || haste > 0;
            Assert.EndsWith(heal ? "CureSeriousWoundsCast" : ":Boneshaker", guard.Ability);
            Assert.Equal(heal ? "fighter" : "elite", guard.Target);
            p.Record(o, new[] { witch, guard });
            Assert.Equal(boost && heal ? "support" : "damage", p.Opening);
        }

        [Fact]
        public void DamageKnocksFighterOutAndRealCureBringsHimBack()
        {
            game.RequireGame();
            using var env = Start(Opening(101));
            var o = env.Observe();
            var p = new MixedPolicy();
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
            o = env.Step(o.Commandable.Select(id => id == "guard" ? save : BattleAction.Wait(id))).Observation;
            for (var step = 0; step < 12 && !o.Unit("fighter").Conscious; step++)
            {
                p.Observe(o, env.Battle, 0, 0, 0, 0);
                var actions = o.Commandable.Select(id => p.Choose(o, id, "adaptive")).ToArray();
                p.Record(o, actions);
                o = env.Step(actions).Observation;
            }
            Assert.True(o.Unit("fighter").Conscious);
            Assert.True(o.Unit("guard").SpellSlots["WitchSpellbook:4"] < 3);
        }
    }
}

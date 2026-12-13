using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.PubSubSystem;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Commands.Base;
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
            // Keep the original layout that leaves a concentration check at shutdown.
            var layout = DualWitchEncounter.Scenario(setup.Armor, setup.Hp, setup.Strength, setup);
            using var env = BattleEnvironment.Start(layout, 74794, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(3) });
            setup.Prepare(env.Battle);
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
            Assert.False(fall.Fatal);
            Assert.True(fall.Response >= 0 && fall.CureAct >= fall.Response);
            Assert.True(fall.Recovered >= fall.CureAct);
            Assert.Equal(3, fall.EyeBefore);
        }

        private static MixedEncounter CrowdedMelee() => new()
        {
            Name = "crowded-melee", TwoFighters = true, Armor = 33, Hp = 140, Strength = 22, Will = 5,
            Haste = 25, EnemyHaste = 20, WitchX = 44, WitchZ = -68, FastHealing = 5,
            SpellResistance19 = true, FallMinSeconds = 9, FallMaxSeconds = 15,
        };

        private static MixedEncounter Split() => new()
        {
            Name = "split", Armor = 31, Hp = 144, Strength = 22, Will = 6, Haste = 22, EnemyHaste = 18,
            WitchX = 47.2f, WitchZ = -65.2f, SpellResistance19 = true,
        };

        [Theory]
        [InlineData(64491, false, 20, -18)]
        [InlineData(78114, true, 13, -19)]
        public void ASecondHitInTheSettlementFrameCanKillThePatient(int seed, bool twins, int hit, int hp)
        {
            game.RequireGame();
            var setup = twins ? CrowdedMelee() : Split();
            if (twins) setup.Hp = 200;
            setup.FallMinSeconds = 9;
            setup.FallMaxSeconds = 15;
            var fall = RunToRecovery(setup, seed);
            Assert.Equal("fighter", fall.Target);
            Assert.Equal(hit, fall.Damage);
            Assert.Equal(hp, fall.HpAfter);
            Assert.True(fall.Fatal);
            Assert.True(fall.DownAt >= fall.CombatAt + fall.Delay);
            Assert.Null(fall.Recovered);
        }

        private sealed class SummonAttacks : IUnitCommandActHandler
        {
            internal readonly HashSet<UnitEntityData> Attackers = new();

            public void HandleUnitCommandDidAct(UnitCommand command)
            {
                if (command is UnitAttack && command.Executor.Get<UnitPartSummonedMonster>() != null)
                    Attackers.Add(command.Executor);
            }
        }

        [Theory]
        [InlineData("witch", 64020, "Single", "LeopardSummoned", 1, 1f)]
        [InlineData("guard", 64027, "d3", "GiantFrogSummoned", 2, 0.9f)]
        [InlineData("witch", 64020, "d4plus1", "MiteSummoned", 2, 0.5f)]
        public void AasimarSummonsActAndLeaveBeforeReset(string caster, int seed, string variant,
            string blueprint, int count, float corpulence)
        {
            game.RequireGame();
            using var env = Start(Split(), seed);
            var attacks = new SummonAttacks();
            env.Battle.Subscribe(attacks);
            var o = env.Observe();
            var cast = o.Candidates.Single(c => c.Unit == caster && c.Target == "elite"
                && c.Ability == "ability:SummonNaturesAllyAasimar" + variant);
            env.Step(o.Commandable.Select(id => id == caster ? cast
                : id == "fighter" ? BattleAction.Attack(id, "elite") : BattleAction.Wait(id)));
            env.Battle.Run(TimeSpan.FromSeconds(1));
            var summons = Kingmaker.Game.Instance.State.Units.All
                .Where(u => u.Get<UnitPartSummonedMonster>() != null).ToArray();
            Assert.Equal(count, summons.Length);
            var prefab = summons[0].Blueprint.Prefab.AssetId;
            var effect = summons[0].Blueprint.Visual.BloodPuddleFx.AssetId;
            Assert.True(ResourcesLibrary.HasLoadedResource(prefab));
            env.Battle.Run(TimeSpan.FromSeconds(6));
            Assert.All(summons, u =>
            {
                Assert.Equal(blueprint, u.Blueprint.name);
                Assert.True(u.View && u.View.AgentASP);
                Assert.Equal(corpulence, u.View.Corpulence, 4);
                Assert.Contains(u, attacks.Attackers);
                Assert.True(u.State.IsConscious);
            });
            for (var i = 0; i < 75 && summons.Any(u => !u.IsDisposed); i++)
                env.Battle.Run(TimeSpan.FromSeconds(1));
            Assert.All(summons, u => Assert.True(u.IsDisposed));
            Assert.True(ResourcesLibrary.HasLoadedResource(effect));
            env.Reset(seed + 1);
            Assert.False(ResourcesLibrary.HasLoadedResource(prefab));
            Assert.False(ResourcesLibrary.HasLoadedResource(effect));
            Assert.True(env.Battle.LastCleanup.Clean);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SummonedFrogsLeaveWithTheirBuffOrWithTheBattle(bool resetImmediately)
        {
            game.RequireGame();
            // Replay the original 70107 opening and orders, including the order issued
            // two decisions before the spawn. No model or saved observations required.
            var setup = CrowdedMelee();
            setup.Name = "fallTwins";
            var layout = DualWitchEncounter.Scenario(setup.Armor, setup.Hp, setup.Strength, setup);
            using var env = BattleEnvironment.Start(layout, 70107, new BattleEnvironmentOptions
                { IncludeUnitPaths = false, DecisionInterval = TimeSpan.FromSeconds(3) });
            setup.Prepare(env.Battle);
            var o = env.Observe();
            var start = o.GameTime.TotalSeconds;
            var fall = setup.Schedule(o.Seed);
            env.Battle.Subscribe(fall);
            for (var i = 0; i < 60; i++)
            {
                o = fall.Advance(env, o, start, () => 0, () => 0);
                var actions = o.Commandable.Select(id => SummonReplayOrder(o, id, i)).ToArray();
                o = env.Step(actions).Observation;
            }
            var frogs = Kingmaker.Game.Instance.State.Units.All.Where(u => u.Blueprint.name == "GiantFrogSummoned").ToArray();
            Assert.Equal(2, frogs.Length);
            Assert.All(frogs, u =>
            {
                Assert.NotNull(u.Get<UnitPartSummonedMonster>());
                Assert.True(u.View && u.View.AgentASP);
                Assert.Equal(0.9f, u.View.Corpulence, 4);
            });
            var prefab = frogs[0].Blueprint.Prefab.AssetId;
            Assert.True(Kingmaker.Blueprints.ResourcesLibrary.HasLoadedResource(prefab));
            if (!resetImmediately)
            {
                for (var i = 0; i < 75 && frogs.Any(u => !u.IsDisposed); i++)
                    env.Battle.Run(TimeSpan.FromSeconds(1));
                Assert.All(frogs, u => Assert.True(u.IsDisposed));
                Assert.Contains(Boundaries.Snapshot(), b => b.Id == "summon-prefabs" && b.Hits > 0);
            }
            env.Reset(70108);
            Assert.All(frogs, u => Assert.True(u.IsDisposed));
            Assert.False(Kingmaker.Blueprints.ResourcesLibrary.HasLoadedResource(prefab));
            Assert.True(env.Battle.LastCleanup.Clean);
        }

        private static BattleAction SummonReplayOrder(BattleObservation o, string id, int step)
        {
            BattleAction Cast(string name, string target = null) => o.Candidates.Single(c => c.Unit == id
                && c.Kind == BattleActionKind.UseAbility && c.Ability.EndsWith(name, StringComparison.Ordinal)
                && c.Target == target && !c.AnyPoint && c.Point == null);
            return (id, step) switch
            {
                ("fighter", 0 or 1 or 6 or 10) => BattleAction.Attack(id, "elite"),
                ("fighter", 11) => Cast("item:0:PotionOfCureSeriousWounds>CureSeriousWoundsCast", "fighter2"),
                ("fighter2", 1 or 2 or 8 or 14 or 15 or 18 or 24 or 25 or 28 or 34 or 35 or 38 or 41 or 44 or 47 or 50 or 53 or 56 or 59)
                    => BattleAction.Attack(id, "elite"),
                ("fighter2", 13) => Cast("item:0:PotionOfCureSeriousWounds"),
                ("fighter2", 21) => Cast("item:1:PotionOfCureSeriousWounds"),
                ("fighter2", 31) => Cast("item:2:PotionOfCureModerateWounds"),
                ("witch", 0 or 1 or 2 or 26 or 52 or 54) => Cast("EvilEyeACAbility", "elite"),
                ("witch", 16 or 23 or 33 or 40 or 46) => Cast("EvilEyeAttackAbility", "elite"),
                ("witch", 3 or 5) => Cast(":Heroism", step == 3 ? "fighter" : "fighter2"),
                ("witch", 9 or 12) => Cast(":FalseLifeGreater"),
                ("witch", 11 or 19) => Cast(":CureSeriousWoundsCast", "fighter2"),
                ("witch", 29) => Cast(":CureModerateWoundsCast", "fighter2"),
                ("witch", 36 or 42 or 48) => Cast(":CureLightWoundsCast", "fighter2"),
                ("witch", 57) => Cast(":SummonNaturesAllyAasimard3", "fighter2"),
                _ => BattleAction.Wait(id),
            };
        }

        [Theory]
        [InlineData(false, 47.2f, -65.2f)]
        [InlineData(false, 51f, -67f)]
        [InlineData(true, 44f, -68f)]
        public void MixedOpeningsFitOnTheWalkableMesh(bool two, float x, float z)
        {
            game.RequireGame();
            var setup = Opening(0, two);
            setup.WitchX = x;
            setup.WitchZ = z;
            using var env = Start(setup);
            foreach (var member in env.Battle.Units)
            {
                var unit = member.Unit;
                Assert.True(Kingmaker.View.ObstacleAnalyzer.IsPointInsideNavMesh(unit.Position), member.Id);
                var agent = unit.View.AgentASP;
                Assert.DoesNotContain(agent.NavmeshContacts ?? new(), c => c.Distance < unit.Corpulence);
            }
        }

        [Theory]
        [InlineData(68009, "fighter")]
        [InlineData(68010, "fighter")]
        [InlineData(64591, "fighter2")]
        public void AFrontLinePotionReachesThePatientWithoutAnotherOrder(int seed, string fighter)
        {
            game.RequireGame();
            var fall = RunToRecovery(CrowdedMelee(), seed, fighter);
            Assert.Equal(fighter, fall.Responder);
            Assert.Equal(0, fall.Response);
            Assert.True(fall.HealEffect >= fall.CureAct);
            Assert.True(fall.Recovered >= fall.HealEffect);
        }

        [Fact]
        public void TwoPendingCuresForTheSamePatientAreBothVisible()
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

        private static MidfightFall RunToRecovery(MixedEncounter setup, int seed, string firstPotion = null)
        {
            using var env = Start(setup, seed);
            var o = env.Observe();
            var start = o.GameTime.TotalSeconds;
            var fall = setup.Schedule(o.Seed);
            env.Battle.Subscribe(fall);
            Assert.Equal(setup.Schedule(o.Seed).Delay, fall.Delay);
            Assert.InRange(fall.Delay, 9, 15);
            var p = new MixedPolicy();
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
                else if (firstPotion != null && fall.Response.HasValue)
                    actions = o.Commandable.Select(BattleAction.Wait).ToArray();
                fall.Record(actions);
                p.Record(o, actions);
                var result = env.Step(actions);
                o = result.Observation;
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

using System;
using System.Linq;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    /// <summary>
    /// Area effects in battles: a lasting spell area run by the game's AreaEffectsController on a
    /// stand-in view (boundary area-effect-view).
    /// </summary>
    [Collection("battles")]
    public sealed class AreaEffectTests
    {
        private const string StinkingCloud = "68a9e6d7256f1354289a39003a46d826";
        private const string Web = "134cb6d492269aa4f8662700ef57449f";
        private const string BladeBarrier = "36c8971e91f1745418cc3ffdfac17b74";

        private readonly BattleGame game;

        public AreaEffectTests(BattleGame game) => this.game = game;

        private static long Hits(string boundary) => Boundaries.Snapshot().Single(b => b.Id == boundary).Hits;

        /// <summary>A caster of the party with the spell as an ability, two cultists close together and one apart.</summary>
        private static BattleScenario Cast(string name, string spell)
        {
            var scenario = new BattleScenario(name)
            {
                MainCharacter = "caster",
                Area = Guids.KenabresBurning,
                StartTime = new TimeSpan(12, 0, 30),
                ControlledSides = { "party", "enemies" },
            };
            scenario.Unit("caster", "party", Guids.Fighter).WithBaseStat(StatType.Strength, 16)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).WithAbility(spell).At(47.2f, 40, -65.2f);
            scenario.Unit("cultist", "enemies", Guids.Cultist).At(52, 40, -68);
            scenario.Unit("cultist2", "enemies", Guids.Cultist).At(52.5f, 40, -69);
            scenario.Unit("cultist3", "enemies", Guids.Cultist).At(56.5f, 40, -75);
            return scenario;
        }

        /// <summary>The caster's spell, aimed at the first cultist's position.</summary>
        private static BattleAction Spell(BattleObservation observation, string name)
            => observation.Candidates.First(c => c.Unit == "caster" && c.Kind == BattleActionKind.UseAbility && c.Ability == "ability:" + name && c.Target == "cultist");

        private static BattleAction[] Waiting(BattleObservation observation, params string[] except)
            => observation.Ready.Where(id => !except.Contains(id)).Select(BattleAction.Wait).ToArray();

        [Fact]
        public void ACloudCastOnTheEnemiesHoldsThoseInsideUntilItsDurationEnds()
        {
            game.RequireGame();
            const string spell = "StinkingCloud";
            using var environment = BattleEnvironment.Start(Cast("cloud", StinkingCloud), seed: 3, new BattleEnvironmentOptions { MaxSteps = 60 });
            var hits = Hits("area-effect-view");
            var observation = environment.Observe();
            var cast = Spell(observation, spell);
            var result = environment.Step(new[] { cast }.Concat(Waiting(observation, "caster")));
            for (var i = 0; i < 5 && !result.Ended && !Game.Instance.State.AreaEffects.Any(); i++)
                result = environment.Step(Waiting(result.Observation));

            // The game's area effect, on a stand-in view, holds the two cultists the cloud covers and not the third.
            Assert.True(Game.Instance.State.AreaEffects.Count() == 1, environment.Record.ToString());
            var cloud = Game.Instance.State.AreaEffects.Single();
            Assert.True(Hits("area-effect-view") > hits);
            Assert.Equal(environment.Battle.Unit("caster"), cloud.Context.MaybeCaster);
            result = environment.Step(Waiting(result.Observation));
            var inside = cloud.InGameUnitsInside.ToList();
            Assert.Contains(environment.Battle.Unit("cultist"), inside);
            Assert.Contains(environment.Battle.Unit("cultist2"), inside);
            Assert.DoesNotContain(environment.Battle.Unit("cultist3"), inside);

            // It lasts its rounds, then the game ends and disposes it, and the stand-in goes with it.
            for (var i = 0; i < 40 && !result.Ended && Game.Instance.State.AreaEffects.Any(); i++)
                result = environment.Step(Waiting(result.Observation));
            Assert.Empty(Game.Instance.State.AreaEffects);
            Assert.True(cloud.IsDisposed);
        }

        [Fact]
        public void AWallHoldsTheUnitsInItsBoxAlongItsLengthAndNotThoseBesideIt()
        {
            game.RequireGame();
            // Blade Barrier's area (BladeBarrierArea) is a wall: AreaEffectView.InitShape gives it a ScriptZoneBox 60 feet long,
            // 20 feet high and 5 feet thick, turned with the target's orientation, and EntityBoundsHelper.FindUnitsInShape finds
            // the units in it with a box overlap, answered from the units' bound spheres (boundary physics-scene).
            var scenario = Cast("wall", BladeBarrier);
            foreach (var spec in scenario.Units.Where(u => u.Side == "enemies")) spec.WithBaseStat(StatType.Constitution, 60);
            using var environment = BattleEnvironment.Start(scenario, seed: 3, new BattleEnvironmentOptions { MaxSteps = 60 });
            var observation = environment.Observe();
            var result = environment.Step(new[] { Spell(observation, "BladeBarrier") }.Concat(Waiting(observation, "caster")));
            for (var i = 0; i < 5 && !result.Ended && !Game.Instance.State.AreaEffects.Any(a => a.Blueprint.name == "BladeBarrierArea"); i++)
                result = environment.Step(Waiting(result.Observation));
            var wall = Game.Instance.State.AreaEffects.SingleOrDefault(a => a.Blueprint.name == "BladeBarrierArea");
            Assert.True(wall != null, environment.Record.ToString());
            var box = Assert.IsType<Kingmaker.View.MapObjects.SriptZones.ScriptZoneBox>(wall.View.Shape);
            Assert.Equal(60 * 0.3048f, box.Bounds.size.x, 3);
            Assert.Equal(5 * 0.3048f, box.Bounds.size.z, 3);

            // Seven meters from the wall's center along its length is inside its box; seven meters beside it is not.
            var center = wall.View.transform.position;
            var rotation = wall.View.transform.rotation;
            var along = environment.Battle.Unit("cultist2");
            var beside = environment.Battle.Unit("cultist3");
            along.Position = center + rotation * UnityEngine.Vector3.right * 7f;
            beside.Position = center + rotation * UnityEngine.Vector3.forward * 7f;
            result = environment.Step(Waiting(result.Observation));
            var inside = wall.InGameUnitsInside.ToList();
            var report = $"wall at {center} turned {rotation.eulerAngles}; inside: {string.Join(", ", inside.Select(u => u.UniqueId + "@" + u.Position))}; "
                + string.Join(", ", environment.Battle.Units.Select(u => u.Id + "@" + u.Unit.Position + (u.Unit.Descriptor.State.IsConscious ? "" : " down")));
            Assert.True(inside.Contains(along), report);
            Assert.False(inside.Contains(beside), report);
            environment.Reset();
            Assert.True(environment.Battle.LastCleanup.Clean, environment.Battle.LastCleanup.ToString());
        }

        [Fact]
        public void AnAreaStillThereWhenTheBattleEndsIsEndedByItsCleanup()
        {
            game.RequireGame();
            // Web lasts minutes: cleanup ends it, the units inside leave it, and the next battle starts without it.
            using (var environment = BattleEnvironment.Start(Cast("web", Web), seed: 3, new BattleEnvironmentOptions { MaxSteps = 20 }))
            {
                var observation = environment.Observe();
                var cast = Spell(observation, "Web");
                var result = environment.Step(new[] { cast }.Concat(Waiting(observation, "caster")));
                for (var i = 0; i < 5 && !result.Ended && !Game.Instance.State.AreaEffects.Any(); i++)
                    result = environment.Step(Waiting(result.Observation));
                Assert.True(Game.Instance.State.AreaEffects.Count() == 1, environment.Record.ToString());
            }
            using var next = OfflineBattle.Start(Cast("after-web", Web), seed: 1);
            Assert.Empty(Game.Instance.State.AreaEffects);
        }

    }
}

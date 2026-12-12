using System;
using System.Collections.Generic;
using System.Linq;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    [Collection("battles")]
    public sealed class BattleIdentityTests
    {
        private readonly BattleGame game;
        public BattleIdentityTests(BattleGame game) => this.game = game;

        [Fact]
        public void ResetKeepsUnitHashNumbersAndTiedInitiativeReplayStable()
        {
            game.RequireGame();
            using var environment = BattleEnvironment.Start(TrainingServer.Scenario("2v3", true), 21);
            var hashes = environment.Battle.Units.Select(u => u.Unit.GetHashCode()).ToArray();
            var oldUnits = environment.Battle.Units.Select(u => u.Unit).ToArray();
            var table = oldUnits.ToDictionary(u => u, u => u.GetHashCode());
            var observation = environment.Observe();
            for (var i = 0; i < 8; i++)
            {
                var actions = observation.Commandable.Select(id => observation.Candidates.FirstOrDefault(c => c.Unit == id
                    && c.Kind == BattleActionKind.Attack && c.Variant == null)
                    ?? observation.Candidates.First(c => c.Unit == id && (c.Kind == BattleActionKind.EndTurn || c.Kind == BattleActionKind.Wait)));
                var result = environment.Step(actions);
                observation = result.Observation;
                if (result.Ended) break;
            }
            var record = environment.Record;
            GC.Collect();
            Assert.Empty(environment.Replay(record));
            Assert.Equal(hashes, environment.Battle.Units.Select(u => u.Unit.GetHashCode()).ToArray());
            Assert.All(oldUnits, u => Assert.Equal(table[u], u.GetHashCode()));
            Assert.True(environment.Battle.LastCleanup.Clean, environment.Battle.LastCleanup.ToString());
            Assert.True(Boundaries.Snapshot().Single(b => b.Id == "unit-hash").Hits > 0);
        }
    }
}

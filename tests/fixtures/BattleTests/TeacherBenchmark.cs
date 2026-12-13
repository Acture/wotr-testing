using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kingmaker;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.PubSubSystem;
using Kingmaker.UI.UnitSettings;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Commands.Base;
using WotR.Testing.Examples;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    /// <summary>Opt-in local benchmark; no learning and no game/player launch.</summary>
    [Collection("battles")]
    public sealed class TeacherBenchmark
    {
        private readonly BattleGame game;
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() },
        };
        public TeacherBenchmark(BattleGame game) => this.game = game;

        private static BattleScenario Scenario(bool teacher)
        {
            // Both arms use exactly the same roster, equipment, difficulty, positions and built-in brains.
            // Native party AI does not act on player turns in 2.7.0, so this comparison uses real-time combat.
            var s = new BattleScenario("teacher-fighter-sorcerer-vs-three-cultists")
            {
                MainCharacter = "fighter", Area = Guids.KenabresBurning,
                StartTime = new TimeSpan(12, 0, 30), TurnBased = false,
                Difficulty = Kingmaker.Settings.GameDifficultyOption.Core, LimitedAI = false,
            };
            if (teacher) s.ControlledSides.Add("party");
            var fighter = s.Unit("fighter", "party", Guids.Fighter).WithBaseStat(StatType.Strength, 16)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(47.2f, 40, -65.2f);
            var caster = s.Unit("sorcerer", "party", "4bc313c5872248cb81a6ed6f826a8e2c")
                .WithBrain("7766d49bcb873db42b82d638897b2575").At(45.8f, 40, -64.4f);
            s.Companions.Add("sorcerer");
            if (!teacher) { fighter.WithAI(true); caster.WithAI(true); }
            s.Unit("cultist1", "enemies", Guids.Cultist).At(52, 40, -68);
            s.Unit("cultist2", "enemies", Guids.Cultist).At(52, 40, -70);
            s.Unit("cultist3", "enemies", Guids.Cultist).At(53.5f, 40, -69);
            return s;
        }

        internal static Dictionary<string, int> Resources(OfflineBattle battle)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in battle.Units.Where(u => u.Side == "party"))
            {
                var unit = entry.Unit.Descriptor;
                foreach (var resource in unit.Resources)
                    result[entry.Id + "/resource/" + resource.name] = unit.Resources.GetResourceAmount(resource);
                foreach (var book in unit.Spellbooks)
                    for (var level = 1; level <= book.MaxSpellLevel; level++)
                        result[entry.Id + "/spell/" + book.Blueprint.name + ":" + level] = book.Blueprint.Spontaneous
                            ? book.GetSpontaneousSlots(level) : book.GetMemorizedSpells(level).Count(s => s.Available);
                foreach (var slot in entry.Unit.Body.QuickSlots)
                    if (slot.HasItem && slot.Item is Kingmaker.Items.ItemEntityUsable item)
                    {
                        var key = entry.Id + "/item/" + item.Blueprint.name;
                        var available = new MechanicActionBarSlotItem { Item = item, Unit = entry.Unit }.GetResource();
                        result.TryGetValue(key, out var previous);
                        result[key] = available < 0 || previous < 0 ? -1 : previous + available;
                    }
            }
            return result;
        }

        internal sealed class Actions : IUnitCommandActHandler
        {
            private readonly OfflineBattle battle;
            private readonly Kingmaker.EntitySystem.Entities.UnitEntityData executor;
            internal readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
            internal int Offensive, AtWill, FreeAction, ByAi;
            internal Actions(OfflineBattle battle, string unit = null)
            {
                this.battle = battle;
                executor = unit == null ? null : battle.Unit(unit);
            }
            public void HandleUnitCommandDidAct(UnitCommand command)
            {
                if (executor != null ? command.Executor != executor : !battle.Side("party").Contains(command.Executor)) return;
                var name = command.GetType().Name;
                if (command.AiAction != null) ByAi++;
                if (command is UnitAttack) { Offensive++; AtWill++; }
                if (command is UnitUseAbility use)
                {
                    name += ":" + use.Ability.Blueprint.name;
                    Offensive++;
                    var uses = new MechanicActionBarSlotAbility { Ability = use.Ability, Unit = command.Executor }.GetResource();
                    if (uses < 0 && (use.Ability.Spellbook == null || use.Ability.SpellLevel == 0)) AtWill++;
                    if (use.Ability.RuntimeActionType == UnitCommand.CommandType.Free) FreeAction++;
                }
                Counts[name] = Counts.TryGetValue(name, out var n) ? n + 1 : 1;
            }
        }

        private static string Winner(OfflineBattle battle)
        {
            var alive = battle.Units.Where(u => u.Unit.Descriptor.State.IsConscious).Select(u => u.Side).Distinct().ToList();
            return alive.Count > 1 ? null : alive.Count == 1 ? alive[0] : "draw";
        }

        [Fact]
        public void TeacherFillsTheGamesMoveToCandidateAndTheUnitActuallyWalks()
        {
            game.RequireGame();
            var scenario = Scenario(true);
            scenario.Units.First(u => u.Id == "cultist1").At(47.8f, 40, -64.4f);
            using var environment = BattleEnvironment.Start(scenario, 71);
            var teacher = new ScriptedTeacher();
            var observation = environment.Observe();
            var action = teacher.Rank(observation, "sorcerer").First();
            Assert.Equal(BattleActionKind.MoveTo, action.Kind);
            Assert.NotNull(action.Point);
            Assert.False(action.AnyPoint);
            Assert.Contains(observation.Candidates, c => c.Kind == action.Kind && c.Unit == action.Unit && c.AnyPoint);
            var result = environment.Step(action);
            Assert.True(result.Walked.TryGetValue("sorcerer", out var distance) && distance > 1, result.Decision);
            teacher.Accepted(action);
            Assert.DoesNotContain(teacher.Rank(environment.Observe(), "sorcerer"), c => c.Kind == BattleActionKind.MoveTo);
        }

        [Fact]
        public void Measure()
        {
            var destination = Environment.GetEnvironmentVariable("WOTR_TEACHER_OUT");
            if (string.IsNullOrEmpty(destination)) return;
            game.RequireGame();
            Directory.CreateDirectory(destination);
            var count = int.Parse(Environment.GetEnvironmentVariable("WOTR_TEACHER_EPISODES") ?? "200");
            var first = int.Parse(Environment.GetEnvironmentVariable("WOTR_TEACHER_SEED0") ?? "1001");
            var policy = Environment.GetEnvironmentVariable("WOTR_TEACHER_POLICY") ?? "teacher";
            Assert.Contains(policy, new[] { "teacher", "game-ai" });
            var teacher = policy == "teacher";
            var scripted = new ScriptedTeacher();
            using var episodes = new StreamWriter(Path.Combine(destination, policy + ".episodes.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            using var demos = new StreamWriter(Path.Combine(destination, policy + ".demonstrations.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            using var rejects = new StreamWriter(Path.Combine(destination, policy + ".rejections.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            BattleEnvironment environment = null;
            OfflineBattle battle = null;
            try
            {
                if (teacher) { environment = BattleEnvironment.Start(Scenario(true), first, new BattleEnvironmentOptions { MaxSteps = 500 }); battle = environment.Battle; }
                else battle = OfflineBattle.Start(Scenario(false), first);
                for (var i = 0; i < count; i++)
                {
                    var seed = first + i;
                    scripted.Reset();
                    var rows = new List<string>();
                    var selected = new Dictionary<string, int>(StringComparer.Ordinal);
                    var actions = new Actions(battle);
                    battle.Subscribe(actions);
                    var initial = Resources(battle);
                    var start = Game.Instance.Player.GameTime;
                    var hp = battle.Side("party").Sum(u => u.HPLeft);
                    var error = (string)null;
                    var truncated = false;
                    var rejected = 0;
                    var steps = 0;
                    try
                    {
                        if (teacher)
                        {
                            var observation = environment.Observe();
                            while (Winner(battle) == null && (Game.Instance.Player.GameTime - start).TotalSeconds < 180)
                            {
                                // In real time an existing command is left alone, exactly as the native AI can keep it.
                                var ranks = observation.Commandable.Select(id => observation.Unit(id).Ready
                                    ? scripted.Rank(observation, id).Distinct().ToList()
                                    : observation.Candidates.Where(c => c.Unit == id && c.Kind == BattleActionKind.Wait).ToList()).ToList();
                                if (ranks.Any(r => r.Count == 0)) throw new InvalidOperationException("No legal fallback for a commandable unit.");
                                var offsets = new int[ranks.Count];
                                BattleStepResult result;
                                BattleAction[] chosen;
                                while (true)
                                {
                                    chosen = ranks.Select((r, index) => r[offsets[index]]).ToArray();
                                    try { result = environment.Step(chosen); break; }
                                    catch (BattleActionRejectedException e)
                                    {
                                        rejected++;
                                        rejects.WriteLine(JsonSerializer.Serialize(new { seed, step = steps, actions = chosen, error = e.Message }, Json));
                                        // Rejection is pre-mutation. Try the next combination; never convert it into a successful action.
                                        var index = offsets.Length - 1;
                                        while (index >= 0 && ++offsets[index] >= ranks[index].Count) { offsets[index] = 0; index--; }
                                        if (index < 0) throw;
                                    }
                                }
                                foreach (var action in chosen)
                                {
                                    scripted.Accepted(action);
                                    var label = action.Kind.ToString() + (action.Ability == null ? "" : ":" + action.Ability);
                                    selected[label] = selected.TryGetValue(label, out var n) ? n + 1 : 1;
                                }
                                rows.Add(JsonSerializer.Serialize(new { schema = 1, policy, seed, step = steps,
                                    observation, action = chosen, decision = result.Decision }, Json));
                                steps++;
                                observation = result.Observation;
                                if (result.Ended) { truncated = result.Truncated; break; }
                            }
                        }
                        else
                        {
                            // Same victory predicate, checked after each native frame, without replacing AI choices.
                            while (Winner(battle) == null && (Game.Instance.Player.GameTime - start).TotalSeconds < 180)
                            { battle.Run(TimeSpan.FromSeconds(1.0 / 30)); steps++; }
                        }
                    }
                    catch (Exception e) { error = e.ToString(); }
                    var winner = Winner(battle);
                    truncated |= winner == null && error == null;
                    var duration = (Game.Instance.Player.GameTime - start).TotalSeconds;
                    var end = Resources(battle);
                    var consumed = initial.ToDictionary(p => p.Key, p => p.Value < 0 ? 0 : Math.Max(0, p.Value - (end.TryGetValue(p.Key, out var v) ? v : 0)));
                    var hpLost = hp - battle.Side("party").Sum(u => u.HPLeft);
                    var brains = battle.Units.Where(u => u.Side == "party").ToDictionary(u => u.Id, u => u.Unit.Brain.Blueprint.name);
                    var cleanupFailed = false;
                    try
                    {
                        if (i + 1 < count) { if (teacher) environment.Reset(seed + 1); else battle.Reset(seed + 1); }
                        else { if (teacher) environment.Dispose(); else battle.Dispose(); }
                        if (!battle.LastCleanup.Clean) throw new InvalidOperationException(battle.LastCleanup.ToString());
                    }
                    catch (Exception e) { cleanupFailed = true; error = (error ?? "") + "\nCleanup: " + e; }
                    var valid = error == null && !truncated;
                    episodes.WriteLine(JsonSerializer.Serialize(new { schema = 1, policy, seed, scenario = battle.Scenario.Name,
                        mode = "real-time", difficulty = "Core", brains, valid, winner = valid ? winner : null,
                        truncated, error, cleanupFailed, steps, rejected, gameSeconds = duration, rounds = duration / 6.0,
                        consumed, hpLost, selected, acted = actions.Counts, offensive = actions.Offensive,
                        atWill = actions.AtWill, freeAction = actions.FreeAction, byAi = actions.ByAi,
                        demonstrations = valid ? rows.Count : 0 }, Json));
                    // A failed, truncated or dirty episode never enters the behavior-cloning dataset.
                    if (valid) foreach (var row in rows) demos.WriteLine(row);
                    if (cleanupFailed) break;
                }
            }
            finally { if (environment != null) environment.Dispose(); else battle?.Dispose(); }
        }
    }
}

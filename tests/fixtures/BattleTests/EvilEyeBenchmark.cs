using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kingmaker;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.PubSubSystem;
using Kingmaker.UnitLogic.Buffs;
using WotR.Testing.Offline;
using Xunit;

namespace WotR.Testing.BattleTests
{
    [Collection("battles")]
    public sealed class EvilEyeBenchmark
    {
        private readonly BattleGame game;
        public EvilEyeBenchmark(BattleGame game) => this.game = game;
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() } };

        private static int Setting(string name, int fallback) => int.Parse(Environment.GetEnvironmentVariable(name) ?? fallback.ToString());

        private static BattleScenario Scenario(bool controlled)
        {
            var s = new BattleScenario("evil-eye-elite") { MainCharacter = "fighter", Area = Guids.KenabresBurning,
                StartTime = new TimeSpan(12, 0, 30), Difficulty = Kingmaker.Settings.GameDifficultyOption.Core };
            if (controlled) s.ControlledSides.Add("party");
            var f = s.Unit("fighter", "party", Guids.Fighter).WithBaseStat(StatType.Strength, 16)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(49, 40, -68);
            var f2 = s.Unit("fighter2", "party", Guids.Fighter).WithBaseStat(StatType.Strength, 16)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(50, 40, -70.5f);
            var w = s.Unit("witch", "party", "f788399ee58cbed408e9f87608ca8460")
                .WithFact("a977bcfb36169d447914f084793cac2c")
                .At(44, 40, -68);
            s.Companions.Add("witch");
            s.Companions.Add("fighter2");
            if (!controlled) { f.WithAI(true); f2.WithAI(true); w.WithAI(true); }
            s.Unit("elite", "enemies", Guids.Cultist).WithBaseStat(StatType.AC, Setting("WOTR_EYE_AC", 25))
                .WithBaseStat(StatType.HitPoints, Setting("WOTR_EYE_HP", 15))
                .WithBaseStat(StatType.Strength, Setting("WOTR_EYE_STR", 20))
                .WithBaseStat(StatType.SaveWill, 30).At(52, 40, -68);
            return s;
        }

        private static void Prepare(OfflineBattle battle)
        {
            // An encounter after the witch has spent her finite spells. Use the spellbook's spending API.
            foreach (var book in battle.Unit("witch").Spellbooks)
                for (var level = 1; level <= book.MaxSpellLevel; level++)
                {
                    if (book.Blueprint.Spontaneous)
                    {
                        var spell = book.GetKnownSpells(level).FirstOrDefault();
                        while (book.GetSpontaneousSlots(level) > 0)
                            if (spell == null || !book.Spend(spell)) throw new InvalidOperationException("Cannot deplete witch spell slots.");
                    }
                    else foreach (var slot in book.GetMemorizedSpells(level)) slot.Available = false;
                }
        }

        private static BattleAction Choose(BattleObservation o, string id, bool eye)
        {
            var mine = o.Candidates.Where(c => c.Unit == id && !c.IsSwitch && !c.AnyPoint).ToArray();
            var wait = mine.First(c => c.Kind == BattleActionKind.Wait);
            var me = o.Unit(id);
            if (eye && id == "witch")
            {
                var hex = mine.FirstOrDefault(c => c.Kind == BattleActionKind.UseAbility && c.Target == "elite"
                    && c.Ability.Contains("EvilEyeACAbility"));
                if (hex != null && me.StandardActionCooldown <= 0 && !o.Unit("elite").Buffs.Any(b => b.Name == "WitchHexEvilEyeACBuff")) return hex;
                // Stay ready for the next expiry; no cackle or duration modification.
                return wait;
            }
            if (!me.Ready) return wait;
            return mine.Where(c => c.Kind == BattleActionKind.Attack && c.Variant == null && o.Unit(c.Target).Side != me.Side)
                .OrderBy(c => o.Unit(c.Target).HitPoints).ThenBy(c => c.Target, StringComparer.Ordinal).FirstOrDefault() ?? wait;
        }

        private sealed class Coverage : IUnitBuffHandler
        {
            private readonly Kingmaker.EntitySystem.Entities.UnitEntityData target;
            internal Coverage(OfflineBattle battle) => target = battle.Unit("elite");
            internal double Seconds;
            internal int Applications;
            private double? since;
            private static double Now => Game.Instance.Player.GameTime.TotalSeconds;
            public void HandleBuffDidAdded(Buff buff)
            {
                if (buff.Owner.Unit != target || buff.Blueprint.name != "WitchHexEvilEyeACBuff") return;
                Applications++;
                since ??= Now;
            }
            public void HandleBuffDidRemoved(Buff buff)
            {
                if (buff.Owner.Unit != target || buff.Blueprint.name != "WitchHexEvilEyeACBuff" || !since.HasValue) return;
                Seconds += Now - since.Value;
                since = null;
            }
            internal double Total => Seconds + (since.HasValue ? Now - since.Value : 0);
        }

        private static string Winner(OfflineBattle battle)
        {
            var sides = battle.Units.Where(u => u.Unit.Descriptor.State.IsConscious).Select(u => u.Side).Distinct().ToArray();
            return sides.Length > 1 ? null : sides.Length == 1 ? sides[0] : "draw";
        }

        [Fact]
        public void EvilEyeReducesRealArmorClassExpiresAndCanBeReapplied()
        {
            game.RequireGame();
            var scenario = Scenario(true);
            scenario.ControlledSides.Add("enemies");
            using var env = BattleEnvironment.Start(scenario, 4001);
            Prepare(env.Battle);
            var target = env.Battle.Unit("elite");
            var armor = target.Stats.AC.ModifiedValue;
            var o = env.Observe();
            Assert.All(o.Unit("witch").SpellSlots.Values, slots => Assert.Equal(0, slots));
            for (var cast = 0; cast < 2; cast++)
            {
                var hex = o.Candidates.First(c => c.Unit == "witch" && c.Kind == BattleActionKind.UseAbility
                    && c.Target == "elite" && c.Ability.Contains("EvilEyeACAbility"));
                o = env.Step(new[] { hex }.Concat(o.Commandable.Where(id => id != "witch").Select(BattleAction.Wait))).Observation;
                Assert.Contains(o.Unit("elite").Buffs, b => b.Name == "WitchHexEvilEyeACBuff");
                Assert.Equal(armor - 4, target.Stats.AC.ModifiedValue);
                for (var step = 0; step < 20 && o.Unit("elite").Buffs.Any(b => b.Name == "WitchHexEvilEyeACBuff"); step++)
                    o = env.Step(o.Commandable.Select(BattleAction.Wait)).Observation;
                Assert.DoesNotContain(o.Unit("elite").Buffs, b => b.Name == "WitchHexEvilEyeACBuff");
                Assert.Equal(armor, target.Stats.AC.ModifiedValue);
            }
        }

        [Fact]
        public void Measure()
        {
            var destination = Environment.GetEnvironmentVariable("WOTR_EYE_OUT");
            if (string.IsNullOrEmpty(destination)) return;
            game.RequireGame();
            Directory.CreateDirectory(destination);
            var policy = Environment.GetEnvironmentVariable("WOTR_EYE_POLICY") ?? "eye";
            Assert.Contains(policy, new[] { "eye", "no-eye", "game-ai", "bc" });
            var count = Setting("WOTR_EYE_EPISODES", 20);
            var first = Setting("WOTR_EYE_SEED", 4101);
            var controlled = policy != "game-ai";
            using var episodes = new StreamWriter(Path.Combine(destination, policy + ".episodes.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            using var demos = new StreamWriter(Path.Combine(destination, policy + ".demonstrations.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            using var socket = policy == "bc" ? new TcpClient("127.0.0.1", Setting("WOTR_BC_PORT", 18942)) : null;
            using var input = socket == null ? null : new StreamReader(socket.GetStream(), Encoding.UTF8);
            using var output = socket == null ? null : new StreamWriter(socket.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            BattleEnvironment env = null;
            OfflineBattle battle = null;
            try
            {
                if (controlled) { env = BattleEnvironment.Start(Scenario(true), first, new BattleEnvironmentOptions { MaxSteps = 1000, DecisionInterval = TimeSpan.FromSeconds(3) }); battle = env.Battle; }
                else battle = OfflineBattle.Start(Scenario(false), first);
                for (var index = 0; index < count; index++)
                {
                    var seed = first + index;
                    Prepare(battle);
                    if (index == 0) File.WriteAllText(Path.Combine(destination, policy + ".initial.txt"), battle.Observe().ToString());
                    var initial = TeacherBenchmark.Resources(battle);
                    var hp = battle.Side("party").Sum(u => u.HPLeft);
                    var start = Game.Instance.Player.GameTime.TotalSeconds;
                    var coverage = new Coverage(battle);
                    var acts = new TeacherBenchmark.Actions(battle);
                    battle.Subscribe(coverage);
                    battle.Subscribe(acts);
                    var rows = new List<string>();
                    var steps = 0;
                    var agreement = 0;
                    var comparisons = 0;
                    string error = null;
                    var truncated = false;
                    try
                    {
                        if (controlled)
                        {
                            var o = env.Observe();
                            while (Winner(battle) == null && Game.Instance.Player.GameTime.TotalSeconds - start < 360)
                            {
                                var teacher = o.Commandable.Select(id => Choose(o, id, true)).ToArray();
                                BattleAction[] chosen;
                                if (policy == "bc")
                                {
                                    output.WriteLine(JsonSerializer.Serialize(o, Json));
                                    var indices = JsonSerializer.Deserialize<int[]>(input.ReadLine() ?? throw new IOException("BC service disconnected"));
                                    chosen = indices.Select(i => o.Candidates[i]).ToArray();
                                }
                                else chosen = policy == "eye" ? teacher : o.Commandable.Select(id => Choose(o, id, false)).ToArray();
                                foreach (var action in chosen)
                                {
                                    comparisons++;
                                    if (teacher.Contains(action)) agreement++;
                                }
                                var result = env.Step(chosen);
                                if (policy == "eye") rows.Add(JsonSerializer.Serialize(new { schema = 1, policy, seed, step = steps, observation = o, action = chosen, decision = result.Decision }, Json));
                                steps++;
                                o = result.Observation;
                                if (result.Ended) { truncated = result.Truncated; break; }
                            }
                        }
                        else while (Winner(battle) == null && Game.Instance.Player.GameTime.TotalSeconds - start < 360)
                        { battle.Run(TimeSpan.FromSeconds(1.0 / 30)); steps++; }
                    }
                    catch (Exception e) { error = e.ToString(); }
                    var winner = Winner(battle);
                    truncated |= winner == null && error == null;
                    var duration = Game.Instance.Player.GameTime.TotalSeconds - start;
                    var covered = coverage.Total;
                    var end = TeacherBenchmark.Resources(battle);
                    var consumed = initial.ToDictionary(p => p.Key, p => p.Value < 0 ? 0 : Math.Max(0, p.Value - (end.TryGetValue(p.Key, out var v) ? v : 0)));
                    var hpLost = hp - battle.Side("party").Sum(u => u.HPLeft);
                    var cleanupFailed = false;
                    try
                    {
                        if (index + 1 < count) { if (controlled) env.Reset(seed + 1); else battle.Reset(seed + 1); }
                        else { if (controlled) env.Dispose(); else battle.Dispose(); }
                        if (!battle.LastCleanup.Clean) throw new InvalidOperationException(battle.LastCleanup.ToString());
                    }
                    catch (Exception e) { cleanupFailed = true; error = (error ?? "") + "\nCleanup: " + e; }
                    var valid = error == null && !truncated;
                    episodes.WriteLine(JsonSerializer.Serialize(new { schema = 1, policy, seed, valid, winner = valid ? winner : null,
                        truncated, error, cleanupFailed, steps, gameSeconds = duration, rounds = duration / 6,
                        consumed, hpLost, acted = acts.Counts, byAi = acts.ByAi, eyeApplications = coverage.Applications,
                        eyeSeconds = covered, eyeCoverage = duration > 0 ? covered / duration : 0, agreement, comparisons,
                        demonstrations = valid ? rows.Count : 0 }, Json));
                    if (valid) foreach (var row in rows) demos.WriteLine(row);
                    if (cleanupFailed) break;
                }
            }
            finally { if (env != null) env.Dispose(); else battle?.Dispose(); }
        }

    }
}

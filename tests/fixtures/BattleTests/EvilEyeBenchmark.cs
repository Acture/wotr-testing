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
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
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

        internal const string Haste = "03464790f40c3c24aa684b57155f3280";
        internal const string EvilEye = "a977bcfb36169d447914f084793cac2c";
        private const string ArmorHex = "WitchHexEvilEyeACBuff";
        private const string AttackHex = "WitchHexEvilEyeAttackBuff";

        private static BattleScenario Scenario(bool controlled, bool hasted = true)
        {
            var s = new BattleScenario(hasted ? "evil-eye-hasted" : "evil-eye-elite") { MainCharacter = "fighter", Area = Guids.KenabresBurning,
                StartTime = new TimeSpan(12, 0, 30), Difficulty = Kingmaker.Settings.GameDifficultyOption.Core };
            if (controlled) s.ControlledSides.Add("party");
            var strength = hasted ? 26 : 16;
            var f = s.Unit("fighter", "party", Guids.Fighter).WithBaseStat(StatType.Strength, strength)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(49, 40, -68);
            var f2 = s.Unit("fighter2", "party", Guids.Fighter).WithBaseStat(StatType.Strength, strength)
                .Equip(BattleSlot.PrimaryHand, Guids.StandardLongsword).At(50, 40, -70.5f);
            // A short window for the fighters to exploit lower AC. The witch keeps all her cantrips.
            if (hasted)
            {
                f.WithBuff(Haste, 12);
                f2.WithBuff(Haste, 12);
            }
            var w = s.Unit("witch", "party", "f788399ee58cbed408e9f87608ca8460")
                .WithFact(EvilEye)
                .At(44, 40, -68);
            s.Companions.Add("witch");
            s.Companions.Add("fighter2");
            if (!controlled) { f.WithAI(true); f2.WithAI(true); w.WithAI(true); }
            s.Unit("elite", "enemies", Guids.Cultist).WithBaseStat(StatType.AC, Setting("WOTR_EYE_AC", hasted ? 30 : 25))
                .WithBaseStat(StatType.HitPoints, Setting("WOTR_EYE_HP", hasted ? 93 : 19))
                .WithBaseStat(StatType.Strength, Setting("WOTR_EYE_STR", 20))
                .WithBaseStat(StatType.SaveWill, 30).At(52, 40, -68);
            return s;
        }

        internal static void Prepare(OfflineBattle battle)
        {
            // Spend finite spells on every reset. Leave cantrips, hexes and items available.
            var witches = battle.Units.Where(u => u.Id is "witch" or "guard");
            foreach (var book in witches.SelectMany(u => u.Unit.Spellbooks))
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

        internal static BattleAction Choose(BattleObservation o, string id, string policy)
        {
            var mine = o.Candidates.Where(c => c.Unit == id && !c.IsSwitch && !c.AnyPoint).ToArray();
            var wait = mine.First(c => c.Kind == BattleActionKind.Wait);
            var me = o.Unit(id);
            if (o.Step == 0 && id == "fighter2" && policy is "eye" or "banned" or "zap-held" or "hex-only")
                return wait;
            if (id == "witch")
            {
                BattleAction Spell(string suffix) => mine.FirstOrDefault(c => c.Kind == BattleActionKind.UseAbility
                    && c.Target == "elite" && c.Ability.EndsWith(suffix, StringComparison.Ordinal));
                if (policy is "zap" or "zap-held")
                    return me.Ready ? Spell(":DivineZap") ?? wait : wait;
                var target = o.Unit("elite");
                var hex = target.Buffs.FirstOrDefault(b => b.Name == ArmorHex);
                var remaining = hex?.Remaining?.TotalSeconds ?? 0;
                if (me.Ready && (policy is "eye" or "banned") &&
                    ((!o.Unit("fighter").Conscious && !o.Unit("fighter2").Conscious)
                     || target.HitPoints <= 2 || (policy == "eye" && remaining > 6.5)))
                {
                    var zap = Spell(":DivineZap");
                    if (zap != null) return zap;
                }
                if (policy is "eye" or "hex-only" or "original-eye")
                {
                    // Queue the command just before expiry to allow for its cast time.
                    var refresh = policy != "original-eye" && me.Ready && remaining <= Math.Max(0, me.StandardActionCooldown) + 1.15;
                    if (refresh || (hex == null && me.StandardActionCooldown <= 0))
                        return Spell("EvilEyeACAbility") ?? wait;
                    return wait;
                }
            }
            if (!me.Ready) return wait;
            return mine.Where(c => c.Kind == BattleActionKind.Attack && c.Variant == null && o.Unit(c.Target).Side != me.Side)
                .OrderBy(c => o.Unit(c.Target).HitPoints).ThenBy(c => c.Target, StringComparer.Ordinal).FirstOrDefault() ?? wait;
        }

        private sealed class Coverage : IUnitBuffHandler, IGlobalRulebookHandler<RuleSavingThrow>
        {
            private readonly Kingmaker.EntitySystem.Entities.UnitEntityData target;
            private readonly string name;
            internal Coverage(OfflineBattle battle, string name)
            {
                target = battle.Unit("elite");
                this.name = name;
            }
            internal double Seconds;
            internal int Applications;
            internal int ShortApplications;
            internal int Saves;
            internal int Passed;
            internal int ConsecutiveShort;
            private double? since;
            private static double Now => Game.Instance.Player.GameTime.TotalSeconds;
            public void OnEventAboutToTrigger(RuleSavingThrow e) { }
            public void OnEventDidTrigger(RuleSavingThrow e)
            {
                if (e.Initiator != target || e.Type != SavingThrowType.Will) return;
                var ability = e.Reason?.Context?.SourceAbility ?? e.Reason?.Ability?.Blueprint;
                if (ability?.name != (name == ArmorHex ? "WitchHexEvilEyeACAbility" : "WitchHexEvilEyeAttackAbility")) return;
                Saves++;
                if (e.Success) Passed++;
            }
            public void HandleBuffDidAdded(Buff buff)
            {
                if (buff.Owner.Unit != target || buff.Blueprint.name != name) return;
                Applications++;
                var shortEffect = buff.EndTime.TotalSeconds - Now <= 6.01;
                if (shortEffect) ShortApplications++;
                ConsecutiveShort = shortEffect ? ConsecutiveShort + 1 : 0;
                since ??= Now;
            }
            public void HandleBuffDidRemoved(Buff buff)
            {
                if (buff.Owner.Unit != target || buff.Blueprint.name != name || !since.HasValue) return;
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
        public void HasteIsTemporaryAndEveryControlCanSeeTheSameSpells()
        {
            game.RequireGame();
            var scenario = Scenario(true);
            scenario.ControlledSides.Add("enemies");
            using var env = BattleEnvironment.Start(scenario, 5001, new BattleEnvironmentOptions {
                IncludeUnitPaths = false, IncludeSlotDetails = false });
            Prepare(env.Battle);
            var o = env.Observe();
            Assert.Empty(o.Paths);
            Assert.Empty(o.Unit("witch").Slots);
            Assert.Contains(o.Candidates, c => c.Kind == BattleActionKind.MoveTo && c.AnyPoint);
            foreach (var id in new[] { "fighter", "fighter2" })
            {
                Assert.Equal(26, env.Battle.Unit(id).Stats.Strength.ModifiedValue);
                Assert.Contains(o.Unit(id).Buffs, b => b.Name == "HasteBuff" && b.Remaining == TimeSpan.FromSeconds(72));
            }
            Assert.DoesNotContain(o.Unit("witch").Buffs, b => b.Name == "HasteBuff");
            Assert.EndsWith("EvilEyeACAbility", Choose(o, "witch", "eye").Ability);
            Assert.EndsWith(":DivineZap", Choose(o, "witch", "zap").Ability);
            Assert.Equal(BattleActionKind.Attack, Choose(o, "witch", "banned").Kind);
            Assert.Equal(BattleActionKind.Attack, Choose(o, "witch", "attacks").Kind);
            Assert.Equal(BattleActionKind.Wait, Choose(o, "fighter2", "eye").Kind);
            Assert.Equal(BattleActionKind.Wait, Choose(o, "fighter2", "banned").Kind);
            Assert.Equal(BattleActionKind.Attack, Choose(o, "fighter2", "zap").Kind);
            env.Battle.Run(TimeSpan.FromSeconds(73));
            foreach (var id in new[] { "fighter", "fighter2" })
                Assert.DoesNotContain(env.Observe().Unit(id).Buffs, b => b.Name == "HasteBuff");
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
            var encounter = Environment.GetEnvironmentVariable("WOTR_EYE_ENCOUNTER") ?? "hasted";
            MixedEncounter mix = null;
            if (encounter == "mixed")
            {
                mix = JsonSerializer.Deserialize<MixedEncounter>(Environment.GetEnvironmentVariable("WOTR_EYE_MIX"), Json);
                encounter = mix.Name;
            }
            else Assert.Contains(encounter, new[] { "hasted", "original", "3v1" });
            var dual = mix != null ? !mix.TwoFighters : encounter == "3v1";
            var teacherPolicy = mix != null ? "adaptive" : dual ? "full" : "eye";
            var policy = Environment.GetEnvironmentVariable("WOTR_EYE_POLICY") ?? teacherPolicy;
            Assert.Contains(policy, mix != null
                ? new[] { "adaptive", "free", "burst", "hero", "sustain", "basic", "bc" }
                : dual
                ? new[] { "full", "ac", "atk", "basic", "zap", "potlaugh", "bc" }
                : new[] { "eye", "banned", "zap", "attacks", "zap-held", "hex-only", "original-eye", "no-eye", "game-ai", "bc" });
            Func<BattleObservation, string, string, BattleAction> choose = dual ? DualWitchEncounter.Choose : Choose;
            var compact = Setting("WOTR_EYE_COMPACT", 0) != 0;
            Assert.False(compact && (policy == "bc" || mix != null), "Cloning and mixed fights require slot details.");
            var count = Setting("WOTR_EYE_EPISODES", 20);
            var first = Setting("WOTR_EYE_SEED", 4101);
            var controlled = policy != "game-ai";
            using var episodes = new StreamWriter(Path.Combine(destination, policy + ".episodes.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            var mineGap = Setting("WOTR_EYE_ANNOTATE", 0);
            var annotate = mix != null && policy == "bc" && mineGap > 0;
            using var demos = compact || (!annotate && policy != teacherPolicy) || Setting("WOTR_EYE_NO_DEMOS", 0) != 0 ? null :
                new StreamWriter(Path.Combine(destination, policy + ".demonstrations.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            using var socket = policy == "bc" ? new TcpClient("127.0.0.1", Setting("WOTR_BC_PORT", 18942)) : null;
            using var input = socket == null ? null : new StreamReader(socket.GetStream(), Encoding.UTF8);
            using var output = socket == null ? null : new StreamWriter(socket.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            BattleEnvironment env = null;
            OfflineBattle battle = null;
            try
            {
                var scenario = mix != null ? mix.Scenario() : dual
                    ? DualWitchEncounter.Scenario(Setting("WOTR_EYE_AC", 27), Setting("WOTR_EYE_HP", 53), Setting("WOTR_EYE_STR", 20))
                    : Scenario(controlled, encounter == "hasted");
                if (controlled)
                {
                    env = BattleEnvironment.Start(scenario, first, new BattleEnvironmentOptions {
                        MaxSteps = 1000, DecisionInterval = TimeSpan.FromSeconds(3),
                        IncludeUnitPaths = !compact && mix == null, IncludeSlotDetails = !compact });
                    battle = env.Battle;
                }
                else battle = OfflineBattle.Start(scenario, first);
                for (var index = 0; index < count; index++)
                {
                    var seed = first + index;
                    // An opening can run real frames. Keep a failed settlement with this
                    // seed and require exactly the same cleanup as for a failed step.
                    string error = null;
                    if (mix == null) Prepare(battle);
                    else
                    {
                        try { mix.Prepare(battle); }
                        catch (RuleSettlementException e) { error = "Opening: " + e; }
                    }
                    var tactics = mix == null ? null : new MixedPolicy();
                    var fall = mix?.Schedule(seed);
                    if (fall != null) battle.Subscribe(fall);
                    if (tactics != null) choose = tactics.Choose;
                    if (index == 0) File.WriteAllText(Path.Combine(destination, policy + ".initial.txt"), battle.Observe().ToString());
                    var initial = TeacherBenchmark.Resources(battle);
                    var hp = battle.Side("party").Sum(u => u.HPLeft);
                    var start = Game.Instance.Player.GameTime.TotalSeconds;
                    var coverage = new Coverage(battle, ArmorHex);
                    var defense = new Coverage(battle, AttackHex);
                    var acts = new TeacherBenchmark.Actions(battle);
                    var witch = new TeacherBenchmark.Actions(battle, "witch");
                    var guard = dual ? new TeacherBenchmark.Actions(battle, "guard") : null;
                    battle.Subscribe(coverage);
                    battle.Subscribe(defense);
                    battle.Subscribe(acts);
                    battle.Subscribe(witch);
                    if (guard != null) battle.Subscribe(guard);
                    var rows = new List<string>();
                    var steps = 0;
                    var agreement = 0;
                    var comparisons = 0;
                    var truncated = false;
                    try
                    {
                        if (error == null && controlled)
                        {
                            var o = env.Observe();
                            while (Winner(battle) == null && Game.Instance.Player.GameTime.TotalSeconds - start < 360)
                            {
                                if (fall != null)
                                {
                                    o = fall.Advance(env, o, start, () => coverage.Total, () => defense.Total);
                                    if (Winner(battle) != null) break;
                                }
                                tactics?.Observe(o, battle, coverage.ConsecutiveShort, defense.ConsecutiveShort, coverage.Applications, defense.Applications);
                                var context = tactics == null ? null : new { tactics.Focus, tactics.ShortArmor, tactics.ShortAttack,
                                    tactics.MissedArmor, tactics.MissedAttack, tactics.NewlyDown, tactics.Rescue.Routes };
                                var teacher = o.Commandable.Select(id => choose(o, id, teacherPolicy)).ToArray();
                                BattleAction[] chosen;
                                double?[] allyGaps = null;
                                if (policy == "bc")
                                {
                                    output.WriteLine(context == null ? JsonSerializer.Serialize(o, Json) :
                                        JsonSerializer.Serialize(new { observation = o, context, annotate }, Json));
                                    var reply = input.ReadLine() ?? throw new IOException("BC service disconnected");
                                    int[] indices;
                                    if (annotate)
                                    {
                                        using var doc = JsonDocument.Parse(reply);
                                        indices = doc.RootElement.GetProperty("indices").Deserialize<int[]>();
                                        allyGaps = doc.RootElement.GetProperty("allyGaps").Deserialize<double?[]>();
                                    }
                                    else indices = JsonSerializer.Deserialize<int[]>(reply);
                                    chosen = indices.Select(i => o.Candidates[i]).ToArray();
                                }
                                else chosen = policy == teacherPolicy ? teacher : o.Commandable.Select(id => choose(o, id, policy)).ToArray();
                                foreach (var action in chosen)
                                {
                                    comparisons++;
                                    if (teacher.Contains(action)) agreement++;
                                }
                                tactics?.Record(o, chosen);
                                fall?.Record(chosen);
                                var result = env.Step(chosen);
                                if (demos != null && (!annotate || allyGaps.Any(gap => gap <= mineGap)))
                                    rows.Add(JsonSerializer.Serialize(new { schema = 1, policy = teacherPolicy, seed,
                                        step = steps, observation = o, context, action = teacher,
                                        executed = annotate ? chosen : null, allyGaps, decision = result.Decision }, Json));
                                steps++;
                                o = result.Observation;
                                fall?.AfterStep(o);
                                if (result.Ended) { truncated = result.Truncated; break; }
                            }
                        }
                        else if (error == null) while (Winner(battle) == null && Game.Instance.Player.GameTime.TotalSeconds - start < 360)
                        { battle.Run(TimeSpan.FromSeconds(1.0 / 30)); steps++; }
                    }
                    catch (Exception e) { error = e.ToString(); }
                    var winner = Winner(battle);
                    truncated |= winner == null && error == null;
                    var duration = Game.Instance.Player.GameTime.TotalSeconds - start;
                    var covered = coverage.Total;
                    var protectedTime = defense.Total;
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
                    var valid = error == null && !truncated && (mix == null || winner != "draw");
                    episodes.WriteLine(JsonSerializer.Serialize(new { schema = 1, encounter, policy, seed, valid, winner = valid ? winner : null,
                        truncated, error, cleanupFailed, steps, gameSeconds = duration, rounds = duration / 6,
                        consumed, hpLost, acted = acts.Counts, witchActed = witch.Counts, guardActed = guard?.Counts, byAi = acts.ByAi,
                        attackApplications = defense.Applications, attackSeconds = protectedTime, attackCoverage = duration > 0 ? protectedTime / duration : 0,
                        eyeApplications = coverage.Applications,
                        eyeShort = coverage.ShortApplications, attackShort = defense.ShortApplications,
                        eyeSaves = coverage.Saves, eyePassed = coverage.Passed,
                        attackSaves = defense.Saves, attackPassed = defense.Passed,
                        eyeSeconds = covered, eyeCoverage = duration > 0 ? covered / duration : 0, agreement, comparisons,
                        draw = winner == "draw", tactics, fall, demonstrations = valid ? rows.Count : 0 }, Json));
                    if (valid) foreach (var row in rows) demos.WriteLine(row);
                    if (cleanupFailed) break;
                }
            }
            finally { if (env != null) env.Dispose(); else battle?.Dispose(); }
        }

    }
}

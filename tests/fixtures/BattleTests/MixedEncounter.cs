using System;
using System.Linq;
using Kingmaker.Enums.Damage;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.RuleSystem.Rules.Damage;
using WotR.Testing.Offline;

namespace WotR.Testing.BattleTests
{
    internal sealed class MixedEncounter
    {
        public string Name { get; set; }
        public int Armor { get; set; }
        public int Hp { get; set; }
        public int Strength { get; set; }
        public int Will { get; set; }
        public int Haste { get; set; }
        public int EnemyHaste { get; set; }
        public bool SpellResistance19 { get; set; }
        public int FastHealing { get; set; } = 2;
        public bool TwoFighters { get; set; }
        public float WitchX { get; set; }
        public float WitchZ { get; set; }
        public int OpeningDamage { get; set; }
        public int FallMinSeconds { get; set; }
        public int FallMaxSeconds { get; set; }

        internal MidfightFall Schedule(int seed)
        {
            if (FallMinSeconds == 0 && FallMaxSeconds == 0) return null;
            if (FallMinSeconds <= 0 || FallMaxSeconds < FallMinSeconds || FallMaxSeconds >= 360 || OpeningDamage != 0)
                throw new ArgumentException("Choose one opening or a positive mid-fight interval below the time limit.");
            // Independent of how many rolls a particular policy consumed.
            var random = new Random(seed ^ 0x1a63c);
            return new MidfightFall(random.Next(FallMinSeconds, FallMaxSeconds + 1),
                TwoFighters && random.Next(2) == 1 ? "fighter2" : "fighter");
        }

        internal BattleScenario Scenario()
        {
            var scenario = DualWitchEncounter.Scenario(Armor, Hp, Strength, this);
            // Translate the entire formation on KenabresBurning. The original front fighter
            // was outside the walkable mesh. This patch fits every mixed opening and leaves
            // the elite's 2.5 m standing-obstacle search clear of mesh edges.
            foreach (var unit in scenario.Units)
            {
                var p = unit.Position.Value;
                unit.At(p.X + 7.5f, p.Y, p.Z - 9f);
            }
            return scenario;
        }

        // Look up each spell on the witch's own list at its witch level. Fill the actual daily allotment.
        private static readonly string[][] Prepared =
        {
            new[] { "EarPiercingScream", "CureLightWoundsCast" },
            new[] { "Boneshaker", "CureModerateWoundsCast", "Boneshaker" },
            new[] { "Heroism" },
            new[] { "CureSeriousWoundsCast", "FalseLifeGreater", "CureSeriousWoundsCast" },
        };

        internal void Prepare(OfflineBattle battle)
        {
            foreach (var witch in battle.Units.Where(u => u.Id is "witch" or "guard"))
            {
                var book = witch.Unit.Spellbooks.Single();
                book.Rest();
                for (var level = 1; level <= book.MaxSpellLevel; level++)
                {
                    var names = Prepared[level - 1];
                    var slots = book.GetSpellsPerDay(level);
                    for (var i = 0; i < slots; i++)
                    {
                        var spell = book.Blueprint.SpellList.GetSpells(level).Single(s => s.name == names[i % names.Length]);
                        var known = book.GetKnownSpells(level).FirstOrDefault(a => a.Blueprint == spell) ?? book.AddKnown(level, spell);
                        if (!book.Memorize(known)) throw new InvalidOperationException($"Failed to prepare {spell.name}");
                    }
                }
                book.Rest();
            }
            if (OpeningDamage == 0) return;
            // Out of combat the game can automatically revive a downed party member.
            for (var frame = 0; frame < 90 && !Kingmaker.Game.Instance.Player.IsInCombat; frame++)
                battle.Run(TimeSpan.FromSeconds(1.0 / 30));
            if (!Kingmaker.Game.Instance.Player.IsInCombat) throw new InvalidOperationException("Opening never entered combat.");
            Hit(battle, "fighter", OpeningDamage);
        }

        internal static void Hit(OfflineBattle battle, string target, int damage)
        {
            RuleScope.Run("scenario hit", () => Rulebook.Trigger(new RuleDealDamage(battle.Unit("elite"), battle.Unit(target),
                new PhysicalDamage(new ModifiableDiceFormula(new DiceFormula(0, DiceType.Zero)), damage, PhysicalDamageForm.Bludgeoning))));
            battle.Run(TimeSpan.FromSeconds(1.0 / 30));
        }
    }
}

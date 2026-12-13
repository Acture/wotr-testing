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

        internal BattleScenario Scenario() => DualWitchEncounter.Scenario(Armor, Hp, Strength, this);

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
            RuleScope.Run("opening hit", () => Rulebook.Trigger(new RuleDealDamage(battle.Unit("elite"), battle.Unit("fighter"),
                new PhysicalDamage(new ModifiableDiceFormula(new DiceFormula(0, DiceType.Zero)), OpeningDamage, PhysicalDamageForm.Bludgeoning))));
            battle.Run(TimeSpan.FromSeconds(1.0 / 30));
        }
    }
}

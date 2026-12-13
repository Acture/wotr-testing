"""Failed and dirty runs cannot enter the Evil Eye benchmark denominator."""

import importlib.util
import sys
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[1] / "examples/training"
sys.path.insert(0, str(SOURCE))
SPEC = importlib.util.spec_from_file_location("eye_summary", SOURCE / "eye_summary.py")
assert SPEC and SPEC.loader
SUMMARY = importlib.util.module_from_spec(SPEC)


class EyeSummaryTests(unittest.TestCase):
	@classmethod
	def setUpClass(cls):
		assert SPEC and SPEC.loader
		SPEC.loader.exec_module(SUMMARY)

	def test_environment_errors_truncation_and_dirty_cleanup_are_excluded(self):
		rows = [
			dict(
				seed=i, valid=True, winner="party", error=None, truncated=False, cleanupFailed=False
			)
			for i in range(5)
		]
		rows[1]["winner"] = "enemies"
		rows[2]["error"] = "native"
		rows[3]["truncated"] = True
		rows[4]["cleanupFailed"] = True
		result = SUMMARY.summarize(rows)
		self.assertEqual(result["attempted"], 5)
		self.assertEqual(result["valid"], 2)
		self.assertEqual(result["wins"], 1)
		self.assertEqual(result["win_rate"], 0.5)

	def test_duplicate_seeds_fail(self):
		with self.assertRaisesRegex(ValueError, "Duplicate"):
			SUMMARY.summarize([{"seed": 1}, {"seed": 1}])

	def test_paired_attempts_require_every_policy_seed_and_same_encounter(self):
		arms = ["eye", "zap"]
		rows = {arm: [dict(seed=i, encounter="hasted") for i in (11, 10)] for arm in arms}
		SUMMARY.check_attempts(rows, arms, 2, 10)
		with self.assertRaisesRegex(ValueError, "policies"):
			SUMMARY.check_attempts(rows, [*arms, "banned"], 2, 10)
		rows["zap"][0]["seed"] = 12
		with self.assertRaisesRegex(ValueError, "seed set"):
			SUMMARY.check_attempts(rows, arms, 2, 10)
		del rows["zap"][0]["encounter"]
		with self.assertRaisesRegex(ValueError, "encounters"):
			SUMMARY.check_attempts(rows, arms, 2, None)

	def test_witch_commands_are_separate_from_fighter_attacks(self):
		zap = "UnitUseAbility:DivineZap"
		row = dict(
			seed=10,
			valid=True,
			winner="enemies",
			truncated=False,
			cleanupFailed=False,
			error=None,
			acted={zap: 7, "UnitAttack": 20},
			witchActed={zap: 7},
		)
		result = SUMMARY.summarize([row, dict(row, seed=11, truncated=True)])
		self.assertEqual(result["witch_acted"], {zap: 7})
		self.assertEqual(result["episodes_using_zap"], 1)
		self.assertEqual(result["mean_zap_casts"], 7)
		self.assertEqual(result["episodes_using_eye"], 0)
		del row["witchActed"]
		self.assertIsNone(SUMMARY.summarize([row])["witch_acted"])

	def test_dual_witches_have_separate_casts_and_coverage_in_decisive_fights(self):
		ac = "UnitUseAbility:WitchHexEvilEyeACAbility"
		attack = "UnitUseAbility:WitchHexEvilEyeAttackAbility"
		row = dict(
			encounter="3v1",
			seed=1,
			valid=True,
			winner="party",
			truncated=False,
			cleanupFailed=False,
			error=None,
			gameSeconds=12,
			acted={ac: 2, attack: 1},
			witchActed={ac: 2},
			guardActed={attack: 1},
			eyeCoverage=0.5,
			eyeSeconds=6,
			attackCoverage=0.5,
			attackSeconds=6,
			attackApplications=1,
		)
		result = SUMMARY.summarize(
			[
				row,
				dict(row, seed=2, winner="enemies", gameSeconds=6, eyeSeconds=3, attackCoverage=1),
				dict(row, seed=3, winner="draw"),
				dict(row, seed=4, truncated=True),
			]
		)
		self.assertEqual(result["valid"], 2)
		self.assertEqual(result["draws"], 1)
		self.assertEqual(result["win_rate"], 0.5)
		self.assertEqual(result["mean_eye_casts"], 3)
		self.assertEqual(result["mean_ac_casts"], 2)
		self.assertEqual(result["mean_attack_casts"], 1)
		self.assertEqual(result["mean_attack_applications"], 1)
		self.assertEqual(result["mean_eye_coverage"], 0.5)
		self.assertEqual(result["mean_attack_coverage"], 0.75)
		self.assertEqual(result["time_weighted_attack_coverage"], 12 / 18)
		self.assertEqual(result["witch_acted"], {ac: 4})
		self.assertEqual(result["guard_acted"], {attack: 2})


if __name__ == "__main__":
	unittest.main()

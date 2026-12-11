"""Outcome accounting must not treat invalid episodes as losses."""

import importlib.util
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[1] / "examples/training/teacher_summary.py"
SPEC = importlib.util.spec_from_file_location("teacher_summary", SOURCE)
assert SPEC and SPEC.loader
SUMMARY = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(SUMMARY)


class TeacherSummaryTests(unittest.TestCase):
	def test_wilson_endpoints_and_empty(self):
		self.assertIsNone(SUMMARY.wilson(0, 0))
		self.assertAlmostEqual(SUMMARY.wilson(0, 10)[1], 0.2775328, places=6)
		self.assertAlmostEqual(SUMMARY.wilson(10, 10)[0], 0.7224672, places=6)

	def test_failures_and_truncations_do_not_change_denominator(self):
		def row(seed, winner="party", error=None, truncated=False):
			return dict(
				seed=seed,
				winner=winner,
				valid=not error and not truncated,
				error=error,
				truncated=truncated,
				acted={},
				selected={},
				consumed={},
				offensive=2,
				atWill=1,
				freeAction=0,
				rounds=3,
				hpLost=4,
				rejected=0,
				demonstrations=0,
			)

		result = SUMMARY.summarize(
			[row(1), row(2, "enemies"), row(3, error="native"), row(4, truncated=True)]
		)
		self.assertEqual(result["valid"], 2)
		self.assertEqual(result["win_rate"], 0.5)
		self.assertEqual(result["environment_failures"], 1)
		self.assertEqual(result["truncated_without_error"], 1)
		self.assertEqual(result["resource_free_fraction"], 0.5)

	def test_duplicate_seeds_are_rejected(self):
		with self.assertRaisesRegex(ValueError, "Duplicate"):
			SUMMARY.summarize([{"seed": 1}, {"seed": 1}])


if __name__ == "__main__":
	unittest.main()

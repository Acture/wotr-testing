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


if __name__ == "__main__":
	unittest.main()

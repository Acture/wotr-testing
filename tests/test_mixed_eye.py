"""Mixed scenarios keep paired seeds, clean outcomes, and harmful choices separate."""

import importlib
import json
import sys
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[1] / "examples/training"
sys.path.insert(0, str(SOURCE))

mixed_eye = importlib.import_module("mixed_eye")
mixed_summary = importlib.import_module("mixed_summary")


def episode(seed, win=True, **updates):
	row = dict(
		seed=seed,
		encounter="test",
		winner="party" if win else "enemies",
		valid=True,
		error=None,
		truncated=False,
		cleanupFailed=False,
		draw=False,
		acted={},
		eyeApplications=0,
		attackApplications=0,
		eyeShort=0,
		attackShort=0,
		eyeSaves=0,
		eyePassed=0,
		attackSaves=0,
		attackPassed=0,
		consumed={"witch/spell/book:2": 3, "fighter/item/potion": 1},
		tactics=dict(
			triggers={"low": 2},
			responses={"low": 1},
			harmfulAlly=0,
			harmfulDown=0,
			fatigue=0,
			revivals=1,
		),
	)
	row.update(updates)
	return row


class MixedTests(unittest.TestCase):
	def setUp(self):
		self.config = json.loads((SOURCE / "mixed_eye.json").read_text())

	def test_family_mix_and_seed_partition(self):
		c = self.config
		test = mixed_eye.plan(c, "evaluation")
		demos = mixed_eye.plan(c, "synthesis")
		train = {i for job in demos for i in range(job["seed"], job["seed"] + job["episodes"])}
		self.assertGreater(min(train), c["calibration"]["limit"])
		self.assertEqual(len(train), sum(j["episodes"] for j in demos))
		for f in c["families"]:
			quota = (
				sum(j["episodes"] for j in demos if j["family"] == f) - c["synthesis"]["reserve"]
			)
			self.assertEqual(quota * 100, c["synthesis"]["episodes"] * f["weight"])
			arms = {}
			for j in test:
				if j["family"] == f:
					arms.setdefault(j["policy"], []).extend(
						range(j["seed"], j["seed"] + j["episodes"])
					)
			self.assertEqual(set(arms), {"free", "adaptive", "bc", "basic", f["challenger"]})
			for seeds in arms.values():
				self.assertEqual(seeds, arms["adaptive"])
				self.assertGreaterEqual(len(set(seeds)), 200)
				self.assertTrue(train.isdisjoint(seeds))

	def test_overlapping_seeds_and_fractional_episodes_fail(self):
		self.config["synthesis"]["episodes"] = 13
		with self.assertRaisesRegex(ValueError, "whole episodes"):
			mixed_eye.plan(self.config, "synthesis")
		self.config["evaluation"]["seed"] = self.config["synthesis"]["seed"]
		with self.assertRaisesRegex(ValueError, "overlapping"):
			mixed_eye.plan(self.config, "evaluation")

	def test_paired_difference_uses_valid_intersection(self):
		a = [episode(1), episode(2, False), episode(3, truncated=True)]
		b = [episode(3), episode(2, False), episode(1, False)]
		stats = mixed_summary.paired(a, b)
		self.assertEqual(stats["pairs"], 2)
		self.assertEqual(stats["delta"], 0.5)
		self.assertLess(stats["interval95"][0], 0)
		with self.assertRaisesRegex(ValueError, "Unpaired"):
			mixed_summary.paired(a, b[1:])
		with self.assertRaisesRegex(ValueError, "Duplicate"):
			mixed_summary.paired(a, b + [episode(1)])

	def test_errors_excluded_but_unsafe_choices_still_count(self):
		bad = episode(5, error="UnitPartTouch.HandleObjectLeaveCombat")
		bad["tactics"].update(fatigue=1, harmfulAlly=2, harmfulDown=1)
		stats = mixed_summary.summarize(
			[
				episode(1),
				episode(2, False),
				episode(3, draw=True),
				episode(4, cleanupFailed=True),
				bad,
				episode(6, truncated=True),
			]
		)
		self.assertEqual(stats["valid"], 2)
		self.assertEqual(stats["wins"], 1)
		self.assertEqual(stats["touch_exit_errors"], 1)
		self.assertEqual(stats["harmfulAlly"], dict(choices=2, fights=1))
		self.assertEqual(stats["spell"]["per_fight"], 3)
		self.assertEqual(stats["item"]["per_fight"], 1)
		self.assertEqual(stats["triggers"]["low"]["onsets"], 4)
		self.assertEqual(stats["triggers"]["low"]["reacted"]["wins"], 1)
		self.assertIsNone(stats["triggers"]["down"]["reacted"]["wilson95"])

	def test_casts_and_one_round_applications_have_different_denominators(self):
		casts = {"UnitUseAbility:WitchHexEvilEyeACAbility": 4}
		rows = [
			episode(1, acted=casts, eyeApplications=3, eyeShort=2, eyeSaves=4, eyePassed=3),
			episode(2, False),
			episode(3, acted=casts, eyeApplications=4, eyeShort=1, truncated=True),
		]
		hexes = mixed_summary.summarize(rows)["hexes"]
		self.assertEqual(hexes["AC"]["per_fight"], 2)
		self.assertEqual(hexes["AC"]["short_fraction"], 2 / 3)
		self.assertEqual(hexes["AC"]["save_fraction"], 3 / 4)
		self.assertIsNone(hexes["Attack"]["save_fraction"])
		self.assertEqual(hexes["Attack"]["per_fight"], 0)
		self.assertIsNone(hexes["Attack"]["short_fraction"])
		del rows[0]["eyeShort"]
		self.assertIsNone(mixed_summary.summarize(rows)["hexes"]["AC"]["short_fraction"])

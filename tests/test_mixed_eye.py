"""Mixed scenarios keep paired seeds, clean outcomes, and harmful choices separate."""

import importlib
import importlib.util
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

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
			settings = f
			quota = (
				sum(j["episodes"] for j in demos if j["family"] == settings)
				- c["synthesis"]["reserve"]
			)
			self.assertEqual(quota * 100, c["synthesis"]["episodes"] * f["weight"])
			arms = {}
			for j in test:
				if j["family"] == settings:
					arms.setdefault(j["policy"], []).extend(
						range(j["seed"], j["seed"] + j["episodes"])
					)
			self.assertEqual(set(arms), {"free", "adaptive", "bc", "basic", f["challenger"]})
			for seeds in arms.values():
				self.assertEqual(seeds, arms["adaptive"])
				self.assertGreaterEqual(len(set(seeds)), 200)
				self.assertTrue(train.isdisjoint(seeds))

	def test_dagger_replays_the_same_training_mixture(self):
		def pool(jobs):
			return {s for j in jobs for s in range(j["seed"], j["seed"] + j["episodes"])}

		demos = mixed_eye.plan(self.config, "synthesis")
		jobs = mixed_eye.aggregation_jobs(self.config)
		self.assertTrue(all(j["demo"] and j["policy"] == "bc" for j in jobs))
		self.assertEqual(len({j["key"] for j in jobs}), len(jobs))
		self.assertEqual(
			[(j["family"], j["seed"], j["episodes"]) for j in jobs],
			[(j["family"], j["seed"], j["episodes"]) for j in demos],
		)
		totals = {
			f["name"]: sum(j["episodes"] for j in jobs if j["family"] == f)
			for f in self.config["families"]
		}
		for name in ("fallSplit", "fallTwins"):
			self.assertGreater(
				totals[name], max(n for k, n in totals.items() if not k.startswith("fall"))
			)
		self.assertTrue(pool(jobs).isdisjoint(pool(mixed_eye.plan(self.config, "evaluation"))))

	def test_dagger_preserves_teacher_labels_and_excludes_holdout_seeds(self):
		job = mixed_eye.aggregation_jobs(self.config)[0]
		rows = [episode(s, steps=2, demonstrations=2) for s in (1, 5)]
		annotation = dict(
			policy="adaptive",
			observation=dict(
				scenario=job["family"]["name"],
				units=[dict(id=u, commandable=True) for u in ("witch", "guard", "fighter")],
			),
			action=[dict(unit=u, kind="UseAbility") for u in ("witch", "guard", "fighter")],
			executed=[
				dict(unit="witch", kind="Wait"),
				dict(unit="guard", kind="UseAbility"),
				dict(unit="fighter", kind="UseAbility"),
			],
		)
		with (
			tempfile.TemporaryDirectory() as temp,
			patch.object(mixed_eye, "read_runs", return_value=[(job, rows)]),
		):
			directory = Path(temp) / "rollout"
			out = directory / job["key"]
			out.mkdir(parents=True)
			labels = out / "bc.demonstrations.jsonl"
			labels.write_text(
				"".join(
					json.dumps(dict(annotation, seed=s, step=i)) + "\n"
					for s in (1, 5)
					for i in range(2)
				)
			)
			data = mixed_eye.aggregate(directory, [job], "checkpoint")
			saved = [json.loads(line) for line in data.read_text().splitlines()]
			self.assertEqual(saved, [dict(annotation, seed=1, step=i) for i in range(2)])
			manifest = json.loads(data.with_suffix(".json").read_text())
			self.assertEqual(manifest["sha256"], mixed_eye.digest(data))
			self.assertEqual(manifest["counts"]["commands"], 6)
			self.assertEqual(manifest["counts"]["corrections"], 2)

	def test_dagger_rejects_partial_annotations(self):
		job = mixed_eye.aggregation_jobs(self.config)[0]
		rows = [episode(1, steps=2, demonstrations=1)]
		with (
			tempfile.TemporaryDirectory() as temp,
			patch.object(mixed_eye, "read_runs", return_value=[(job, rows)]),
			self.assertRaisesRegex(ValueError, "every clean decision"),
		):
			mixed_eye.aggregate(Path(temp) / "rollout", [job], "checkpoint")

	@unittest.skipUnless(importlib.util.find_spec("torch"), "CPU PyTorch is optional")
	def test_ally_loss_includes_wait_and_inference_can_still_choose_harm(self):
		clone = importlib.import_module("clone_teacher")
		torch = clone.torch
		wait = clone.KINDS.index("Wait")
		features = torch.zeros((2, 3, clone.CANDIDATE_FEATURES))
		features[:, 0, wait] = 1
		features[0, 2, clone.HARMFUL_ALLY] = 1
		labels = torch.tensor([1, 0])
		logits = torch.tensor([[0.0, 3, 3.25], [4, 0, 0]], requires_grad=True)
		self.assertEqual(logits.argmax(1).tolist(), [2, 0])
		loss = clone.ally_ranking_loss(logits, features, labels, 5)
		self.assertEqual(loss.item(), 8.25 / 2)
		loss.backward()
		self.assertEqual(logits.grad.tolist(), [[-0.5, 0, 0.5], [0, 0, 0]])

	def test_overlapping_seeds_and_fractional_episodes_fail(self):
		self.config["synthesis"]["episodes"] = 13
		with self.assertRaisesRegex(ValueError, "whole episodes"):
			mixed_eye.plan(self.config, "synthesis")
		self.config["evaluation"]["seed"] = self.config["synthesis"]["seed"]
		with self.assertRaisesRegex(ValueError, "overlapping"):
			mixed_eye.plan(self.config, "evaluation")

	def test_cross_changes_only_hp_and_hit_and_falls_share_their_parent_encounter(self):
		families = {f["name"]: f for f in self.config["families"]}

		def setup(name):
			metadata = {"name", "weight", "challenger", "fallMinSeconds", "fallMaxSeconds"}
			return {k: v for k, v in families[name].items() if k not in metadata}

		for name, hp, hit in [("lowFresh", 75, 0), ("highHit", 144, 74), ("lowHit", 75, 74)]:
			self.assertEqual(setup(name), dict(setup("split"), hp=hp, openingDamage=hit))
		for parent in ("split", "twins"):
			name = "fall" + parent.title()
			self.assertEqual(setup(name), setup(parent))
			self.assertGreater(families[name]["fallMinSeconds"], 0)
		for low, high, hit in [(0, 12, 0), (24, 12, 0), (12, 360, 0), (12, 24, 74)]:
			families["fallSplit"].update(fallMinSeconds=low, fallMaxSeconds=high, openingDamage=hit)
			with self.assertRaisesRegex(ValueError, "mid-fight"):
				mixed_eye.plan(self.config, "evaluation")

	def test_fall_conditioning_and_coverage_across_the_hit(self):
		def event(seed, down, response, recovery):
			return episode(
				seed,
				gameSeconds=30,
				eyeSeconds=15,
				attackSeconds=12,
				fall=dict(
					downAt=down,
					eyeBefore=5,
					attackBefore=4,
					response=response,
					cureAct=None,
					healEffect=None,
					recovered=recovery,
					resumed=None,
					wards=1,
					attackCover=0,
				),
			)

		ok = event(1, 10, 0, 8)
		ok["fall"]["cureAct"] = 4
		ok["fall"]["healEffect"] = 6
		late = event(2, 15, 3, None)
		early_end = event(3, None, None, None)
		bad = event(4, 10, 2, 9)
		bad["truncated"] = True
		stats = mixed_summary.summarize([ok, late, early_end, bad])
		self.assertEqual(stats["valid"], 3)
		fall = stats["fall"]
		self.assertEqual(fall["observed"]["valid"], 2)
		self.assertEqual(fall["missing"], 1)
		self.assertEqual(fall["immediate"], 1)
		self.assertEqual(fall["response"]["mean"], 1.5)
		self.assertEqual(fall["cure_act"]["mean"], 4)
		self.assertEqual(fall["heal_effect"]["n"], 1)
		self.assertEqual(fall["heal_effect"]["mean"], 6)
		del late["fall"]["healEffect"]
		self.assertIsNone(mixed_summary.summarize([late])["fall"]["heal_effect"])
		self.assertEqual(fall["recovery_rate"], 0.5)
		self.assertEqual(fall["coverage"]["eye"], dict(before=10 / 25, after=20 / 35))
		self.assertEqual(fall["coverage"]["attack"], dict(before=8 / 25, after=16 / 35))
		self.assertIsNone(mixed_summary.summarize([early_end])["fall"]["recovery_rate"])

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

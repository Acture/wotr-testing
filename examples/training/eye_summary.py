"""Summarize disjoint local Evil Eye benchmark shards without counting failed runs as losses."""

from __future__ import annotations

import argparse
import json
from collections import Counter
from pathlib import Path

from teacher_summary import wilson


def summarize(rows: list[dict]) -> dict:
	seeds = [r["seed"] for r in rows]
	if len(seeds) != len(set(seeds)):
		raise ValueError("Duplicate seeds in one policy")
	valid = [
		r
		for r in rows
		if r["valid"] and not r["error"] and not r["truncated"] and not r["cleanupFailed"]
	]
	n = len(valid)
	wins = sum(r["winner"] == "party" for r in valid)
	acts: Counter = Counter()
	resources: Counter = Counter()
	for row in valid:
		acts.update(row.get("acted", {}))
		resources.update(row.get("consumed", {}))

	def mean(key: str) -> float | None:
		return sum(r.get(key, 0) for r in valid) / n if n else None

	comparisons = sum(r.get("comparisons", 0) for r in valid)
	seconds = sum(r.get("gameSeconds", 0) for r in valid)
	eyes = sum(v for k, v in acts.items() if "EvilEye" in k)
	eye_episodes = sum(
		any("EvilEye" in k and v > 0 for k, v in r.get("acted", {}).items()) for r in valid
	)
	offensive = sum(
		v for k, v in acts.items() if k == "UnitAttack" or k.startswith("UnitUseAbility:")
	)
	return {
		"attempted": len(rows),
		"valid": n,
		"wins": wins,
		"losses": sum(r["winner"] == "enemies" for r in valid),
		"win_rate": wins / n if n else None,
		"wilson95": wilson(wins, n),
		"environment_errors": sum(bool(r["error"]) for r in rows),
		"truncations": sum(r["truncated"] and not r["error"] for r in rows),
		"dirty_cleanups": sum(r["cleanupFailed"] for r in rows),
		"mean_rounds": mean("rounds"),
		"mean_hp_lost": mean("hpLost"),
		"resources_per_episode": {k: v / n for k, v in resources.items()} if n else {},
		"mean_eye_casts": eyes / n if n else None,
		"episodes_using_eye": eye_episodes,
		"eye_episode_rate": eye_episodes / n if n else None,
		"mean_eye_applications": mean("eyeApplications"),
		"mean_eye_coverage": mean("eyeCoverage"),
		"time_weighted_eye_coverage": sum(r.get("eyeSeconds", 0) for r in valid) / seconds
		if seconds
		else None,
		"eye_fraction_of_attack_or_ability_acts": eyes / offensive if offensive else None,
		"teacher_agreement": sum(r.get("agreement", 0) for r in valid) / comparisons
		if comparisons
		else None,
		"agreement_comparisons": comparisons,
		"acted": dict(acts),
		"native_ai_acts": sum(r.get("byAi", 0) for r in valid),
		"seeds": seeds,
	}


def main() -> None:
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("directories", type=Path, nargs="+")
	parser.add_argument("--output", type=Path)
	parser.add_argument("--expected", type=int)
	args = parser.parse_args()
	by_policy: dict[str, list[dict]] = {}
	for directory in args.directories:
		for path in directory.glob("*.episodes.jsonl"):
			for line in path.read_text(encoding="utf-8").splitlines():
				r = json.loads(line)
				by_policy.setdefault(r["policy"], []).append(r)
	if not by_policy:
		raise ValueError("No episode files found")
	for policy, rows in by_policy.items():
		if args.expected is not None and len(rows) != args.expected:
			raise ValueError(f"{policy}: expected {args.expected} attempts; found {len(rows)}")
	text = json.dumps({p: summarize(rows) for p, rows in by_policy.items()}, indent=2)
	if args.output:
		args.output.write_text(text + "\n", encoding="utf-8")
	print(text)


if __name__ == "__main__":
	main()

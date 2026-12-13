"""Summarize disjoint local Evil Eye benchmark shards without counting failed runs as losses."""

from __future__ import annotations

import argparse
import json
from collections import Counter
from pathlib import Path

from teacher_summary import wilson


def check_attempts(
	by_policy: dict[str, list[dict]],
	policies: list[str] | None,
	expected: int | None,
	first_seed: int | None,
) -> None:
	if not by_policy:
		raise ValueError("No episode files found")
	if policies and set(by_policy) != set(policies):
		raise ValueError(f"Expected policies {policies}, found {list(by_policy)}")
	if first_seed is not None and expected is None:
		raise ValueError("--first-seed requires --expected")
	encounters = {r.get("encounter", "original") for rows in by_policy.values() for r in rows}
	if len(encounters) != 1:
		raise ValueError("Cannot pool different encounters")
	for policy, rows in by_policy.items():
		if expected is not None and len(rows) != expected:
			raise ValueError(f"{policy}: expected {expected} attempts, found {len(rows)}")
		if first_seed is not None:
			if sorted(r["seed"] for r in rows) != list(range(first_seed, first_seed + len(rows))):
				raise ValueError(f"{policy}: wrong seed set")


def summarize(rows: list[dict]) -> dict:
	seeds = [r["seed"] for r in rows]
	if len(seeds) != len(set(seeds)):
		raise ValueError("Duplicate seeds in one policy")
	complete = [
		r
		for r in rows
		if r["valid"] and not r["error"] and not r["truncated"] and not r["cleanupFailed"]
	]
	# The dual-witch comparison scores only decisive fights. Preserve the older denominator.
	dual = bool(rows) and rows[0].get("encounter") == "3v1"
	valid = [r for r in complete if r["winner"] in ("party", "enemies")] if dual else complete
	n = len(valid)
	wins = sum(r["winner"] == "party" for r in valid)
	acts: Counter = Counter()
	witch_acts: Counter = Counter()
	guard_acts: Counter = Counter()
	resources: Counter = Counter()
	for row in valid:
		acts.update(row.get("acted", {}))
		witch_acts.update(row.get("witchActed", {}))
		guard_acts.update(row.get("guardActed") or {})
		resources.update(row.get("consumed", {}))

	def mean(key: str) -> float | None:
		return sum(r.get(key, 0) for r in valid) / n if n else None

	comparisons = sum(r.get("comparisons", 0) for r in valid)
	seconds = sum(r.get("gameSeconds", 0) for r in valid)
	eyes = sum(v for k, v in acts.items() if "EvilEye" in k)
	zap = "UnitUseAbility:DivineZap"
	eye_episodes = sum(
		any("EvilEye" in k and v > 0 for k, v in r.get("acted", {}).items()) for r in valid
	)
	offensive = sum(
		v for k, v in acts.items() if k == "UnitAttack" or k.startswith("UnitUseAbility:")
	)
	return {
		"encounter": rows[0].get("encounter", "original") if rows else None,
		"attempted": len(rows),
		"valid": n,
		"wins": wins,
		"losses": sum(r["winner"] == "enemies" for r in valid),
		"draws": sum(r["winner"] == "draw" for r in complete),
		"win_rate": wins / n if n else None,
		"wilson95": wilson(wins, n),
		"environment_errors": sum(bool(r["error"]) for r in rows),
		"truncations": sum(r["truncated"] and not r["error"] for r in rows),
		"dirty_cleanups": sum(r["cleanupFailed"] for r in rows),
		"mean_rounds": mean("rounds"),
		"mean_hp_lost": mean("hpLost"),
		"resources_per_episode": {k: v / n for k, v in resources.items()} if n else {},
		"mean_eye_casts": eyes / n if n else None,
		"mean_ac_casts": acts["UnitUseAbility:WitchHexEvilEyeACAbility"] / n if n else None,
		"mean_attack_casts": acts["UnitUseAbility:WitchHexEvilEyeAttackAbility"] / n if n else None,
		"mean_zap_casts": acts[zap] / n if n else None,
		"episodes_using_zap": sum(r.get("acted", {}).get(zap, 0) > 0 for r in valid),
		"episodes_using_eye": eye_episodes,
		"eye_episode_rate": eye_episodes / n if n else None,
		"mean_eye_applications": mean("eyeApplications"),
		"mean_eye_coverage": mean("eyeCoverage"),
		"time_weighted_eye_coverage": sum(r.get("eyeSeconds", 0) for r in valid) / seconds
		if seconds
		else None,
		"mean_attack_applications": mean("attackApplications"),
		"mean_attack_coverage": mean("attackCoverage"),
		"time_weighted_attack_coverage": sum(r.get("attackSeconds", 0) for r in valid) / seconds
		if seconds
		else None,
		"eye_fraction_of_attack_or_ability_acts": eyes / offensive if offensive else None,
		"teacher_agreement": sum(r.get("agreement", 0) for r in valid) / comparisons
		if comparisons
		else None,
		"agreement_comparisons": comparisons,
		"acted": dict(acts),
		"witch_acted": dict(witch_acts) if n and all("witchActed" in r for r in valid) else None,
		"guard_acted": dict(guard_acts)
		if n and all(r.get("guardActed") is not None for r in valid)
		else None,
		"native_ai_acts": sum(r.get("byAi", 0) for r in valid),
		"seeds": seeds,
	}


def main() -> None:
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("directories", type=Path, nargs="+")
	parser.add_argument("--output", type=Path)
	parser.add_argument("--expected", type=int)
	parser.add_argument("--first-seed", type=int)
	parser.add_argument("--policies", nargs="+")
	args = parser.parse_args()
	by_policy: dict[str, list[dict]] = {}
	for directory in args.directories:
		for path in directory.glob("*.episodes.jsonl"):
			for line in path.read_text(encoding="utf-8").splitlines():
				r = json.loads(line)
				by_policy.setdefault(r["policy"], []).append(r)
	check_attempts(by_policy, args.policies, args.expected, args.first_seed)
	text = json.dumps({p: summarize(rows) for p, rows in by_policy.items()}, indent=2)
	if args.output:
		args.output.write_text(text + "\n", encoding="utf-8")
	print(text)


if __name__ == "__main__":
	main()

"""Summarize local ScriptedTeacher benchmark episodes; requires only Python's standard library."""

from __future__ import annotations

import argparse
import json
import math
from collections import Counter
from pathlib import Path


def wilson(wins: int, total: int) -> list[float] | None:
	"""Two-sided 95% Wilson score interval; absent when there are no valid outcomes."""
	if not total:
		return None
	z = 1.959963984540054
	p = wins / total
	d = 1 + z * z / total
	center = (p + z * z / (2 * total)) / d
	radius = z * math.sqrt(p * (1 - p) / total + z * z / (4 * total * total)) / d
	return [max(0.0, center - radius), min(1.0, center + radius)]


def summarize(rows: list[dict]) -> dict:
	seeds = [r["seed"] for r in rows]
	if len(seeds) != len(set(seeds)):
		raise ValueError("Duplicate seeds in one policy's episodes")
	valid = [r for r in rows if r["valid"] and not r["error"] and not r["truncated"]]
	wins = sum(r["winner"] == "party" for r in valid)
	acted: Counter = Counter()
	selected: Counter = Counter()
	resources: Counter = Counter()
	for row in valid:
		acted.update(row["acted"])
		selected.update(row["selected"])
		resources.update(row["consumed"])
	offensive = sum(r["offensive"] for r in valid)
	at_will = sum(r["atWill"] for r in valid)
	free_action = sum(r["freeAction"] for r in valid)
	n = len(valid)
	return {
		"attempted": len(rows),
		"valid": n,
		"wins": wins,
		"losses": sum(r["winner"] == "enemies" for r in valid),
		"draws": sum(r["winner"] == "draw" for r in valid),
		"environment_failures": sum(bool(r["error"]) for r in rows),
		"truncated_without_error": sum(r["truncated"] and not r["error"] for r in rows),
		"win_rate": wins / n if n else None,
		"win_rate_wilson95": wilson(wins, n),
		"mean_rounds_6_game_seconds": sum(r["rounds"] for r in valid) / n if n else None,
		"mean_hp_lost": sum(r["hpLost"] for r in valid) / n if n else None,
		"resources_per_valid_episode": {key: value / n for key, value in resources.items()},
		"acted_commands": dict(acted),
		"selected_actions": dict(selected),
		"attack_or_ability_acts": offensive,
		"resource_free_acts": at_will,
		"resource_free_fraction": at_will / offensive if offensive else None,
		"free_action_acts": free_action,
		"free_action_fraction": free_action / offensive if offensive else None,
		"rejected_actions_all_episodes": sum(r["rejected"] for r in rows),
		"demonstration_rows": sum(r["demonstrations"] for r in valid),
	}


def main() -> None:
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("directory", type=Path)
	parser.add_argument("--expected", type=int)
	args = parser.parse_args()
	result = {}
	seed_sets = []
	for policy in ("teacher", "game-ai"):
		path = args.directory / f"{policy}.episodes.jsonl"
		rows = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
		if args.expected is not None and len(rows) != args.expected:
			raise ValueError(f"{policy}: expected {args.expected} episodes, got {len(rows)}")
		seed_sets.append({r["seed"] for r in rows})
		result[policy] = summarize(rows)
	if seed_sets[0] != seed_sets[1]:
		raise ValueError("Policy arms have different seed sets")
	text = json.dumps(result, indent=2, ensure_ascii=False) + "\n"
	(args.directory / "summary.json").write_text(text, encoding="utf-8")
	print(text)


if __name__ == "__main__":
	main()

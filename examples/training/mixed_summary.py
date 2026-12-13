"""Win, exposure and matched-seed statistics for level-eight Evil Eye fights."""

from collections import defaultdict
from math import sqrt
from statistics import mean, median

from teacher_summary import wilson

TRIGGERS = ("down", "low", "short", "miss", "focus", "pressure", "rush")


def decisive(row):
	return (
		row["valid"]
		and not row["error"]
		and not row["cleanupFailed"]
		and not row["truncated"]
		and not row["draw"]
		and row["winner"] in ("party", "enemies")
	)


def wins(rows):
	n = len(rows)
	w = sum(r["winner"] == "party" for r in rows)
	return dict(wins=w, valid=n, win_rate=w / n if n else None, wilson95=wilson(w, n))


def paired(left, right):
	"""Matched risk difference with a conservative joint interval on discordant cells."""

	def index(rows):
		seeds = {r["seed"]: r for r in rows}
		if len(seeds) != len(rows):
			raise ValueError("Duplicate seeds")
		return seeds

	a, b = index(left), index(right)
	if set(a) != set(b):
		raise ValueError("Unpaired arms")
	if len({r["encounter"] for r in [*left, *right]}) != 1:
		raise ValueError("Different families")
	diffs = [
		(a[s]["winner"] == "party") - (b[s]["winner"] == "party")
		for s in a
		if decisive(a[s]) and decisive(b[s])
	]
	n = len(diffs)
	if not n:
		return dict(pairs=0, delta=None, interval95=None)

	# Bonferroni: two two-sided 97.5% Wilson score intervals on the paired +/- cells.
	def bounds(k):
		z = 2.241402727604947
		p = k / n
		mid = (k + z * z / 2) / (n + z * z)
		half = z * sqrt(k * (1 - p) + z * z / 4) / (n + z * z)
		return max(0, mid - half), min(1, mid + half)

	pos, neg = diffs.count(1), diffs.count(-1)
	lo, hi = bounds(pos)
	other_lo, other_hi = bounds(neg)
	return dict(
		pairs=n,
		better=pos,
		worse=neg,
		delta=(pos - neg) / n,
		interval95=[lo - other_hi, hi - other_lo],
	)


def fall_summary(rows):
	"""Use the scheduled patient's first observed recovery, even if someone else is down."""
	events = [r for r in rows if r.get("fall") and r["fall"]["downAt"] is not None]
	falls = [r["fall"] for r in events]

	def latency(key):
		values = [f[key] for f in falls if f[key] is not None]
		return dict(
			n=len(values),
			mean=mean(values) if values else None,
			median=median(values) if values else None,
			max=max(values, default=None),
		)

	before = sum(f["downAt"] for f in falls)
	after = sum(r["gameSeconds"] - r["fall"]["downAt"] for r in events)
	coverage = {}
	for field in ("eye", "attack"):
		pre = sum(f[field + "Before"] for f in falls)
		post = sum(r[field + "Seconds"] for r in events) - pre
		coverage[field] = dict(
			before=pre / before if before else None,
			after=post / after if after else None,
		)
	recovered = latency("recovered")
	return dict(
		observed=wins(events),
		missing=len(rows) - len(events),
		response=latency("response"),
		immediate=sum(f["response"] == 0 for f in falls),
		cure_act=latency("cureAct"),
		# Older records only timed the command and the next observation.
		heal_effect=latency("healEffect") if all("healEffect" in f for f in falls) else None,
		recovered=recovered,
		recovery_rate=recovered["n"] / len(falls) if falls else None,
		recovery_wilson95=wilson(recovered["n"], len(falls)),
		resumed=latency("resumed"),
		wards=sum(f["wards"] for f in falls),
		attack_cover=sum(f["attackCover"] for f in falls),
		before_seconds=before,
		after_seconds=after,
		coverage=coverage,
	)


def summarize(rows):
	valid = [r for r in rows if decisive(r)]

	# Older fixtures measured coverage without counting short applications or saves.
	def count(key):
		return sum(r[key] for r in valid) if all(key in r for r in valid) else None

	result = wins(valid)
	if any(r.get("fall") for r in rows):
		result["fall"] = fall_summary(valid)
	# Opening orders and executed actions refer to the evaluated policy.
	# The rush trigger below is always the teacher's assessment of that state.
	result["opening"] = {
		key: wins([r for r in valid if r["tactics"].get("opening") == key])
		for key in ("hex", "damage", "support", "other")
	}
	result["damage_casts"] = sum(
		r["acted"].get("UnitUseAbility:" + name, 0)
		for r in valid
		for name in ("Boneshaker", "EarPiercingScream")
	)
	result.update(
		attempts=len(rows),
		errors=sum(bool(r["error"]) for r in rows),
		dirty=sum(r["cleanupFailed"] for r in rows),
		truncated=sum(r["truncated"] for r in rows),
		draws=sum(r["draw"] for r in rows),
		touch_exit_errors=sum(
			"UnitPartTouch.HandleObjectLeaveCombat" in (r["error"] or "") for r in rows
		),
		revivals=sum(r["tactics"]["revivals"] for r in valid),
	)
	for kind in ("spell", "item"):
		total = sum(v for r in valid for k, v in r["consumed"].items() if f"/{kind}/" in k)
		result[kind] = dict(total=total, per_fight=total / len(valid) if valid else None)
	result["hexes"] = {}
	for variant, field in (("AC", "eye"), ("Attack", "attack")):
		command = f"UnitUseAbility:WitchHexEvilEye{variant}Ability"
		casts = sum(r["acted"].get(command, 0) for r in valid)
		applied = sum(r[field + "Applications"] for r in valid)
		short = count(field + "Short")
		saves = count(field + "Saves")
		passed = count(field + "Passed")
		result["hexes"][variant] = dict(
			casts=casts,
			per_fight=casts / len(valid) if valid else None,
			applied=applied,
			short=short,
			short_fraction=short / applied if applied and short is not None else None,
			saves=saves,
			passed=passed,
			save_fraction=passed / saves if saves and passed is not None else None,
		)
	for kind in ("harmfulAlly", "harmfulDown", "fatigue"):
		# Include even rejected/failed trajectories in the safety audit.
		result[kind] = dict(
			choices=sum(r["tactics"][kind] for r in rows),
			fights=sum(bool(r["tactics"][kind]) for r in rows),
		)
	result["triggers"] = {}
	for key in TRIGGERS:
		triggered = [r for r in valid if key in r["tactics"]["triggers"]]
		reacted = [r for r in triggered if key in r["tactics"]["responses"]]
		result["triggers"][key] = dict(
			onsets=sum(r["tactics"]["triggers"][key] for r in triggered),
			choices=sum(r["tactics"]["responses"][key] for r in reacted),
			triggered=wins(triggered),
			reacted=wins(reacted),
		)
	return result


def report(runs):
	groups = defaultdict(lambda: defaultdict(list))
	for job, rows in runs:
		groups[job["family"]["name"]][job["policy"]].extend(rows)
	results = {}
	for name, arms in groups.items():
		stats = {p: summarize(rows) for p, rows in arms.items()}
		deltas = {}
		for p in arms:
			if p == "adaptive":
				continue
			if p == "bc":
				deltas["bc-adaptive"] = paired(arms[p], arms["adaptive"])
			else:
				deltas[f"adaptive-{p}"] = paired(arms["adaptive"], arms[p])
		results[name] = dict(arms=stats, paired=deltas)
	return results

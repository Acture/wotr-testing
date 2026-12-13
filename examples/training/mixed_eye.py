"""Run the mixed Evil Eye exercise from the repository root on Windows."""

from __future__ import annotations

import argparse
import collections
import hashlib
import json
import os
import socket
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROJECT = "tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj"
CLONE = HERE / "clone_teacher.py"
CHALLENGERS = ("sustain", "hero", "burst")


def digest(path):
	h = hashlib.sha256()
	with path.open("rb") as f:
		for chunk in iter(lambda: f.read(1024 * 1024), b""):
			h.update(chunk)
	return h.hexdigest()


def launch(root, jobs, cap, port=0):
	import psutil

	psutil.Process().nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
	live = {}
	failures = []
	root.mkdir(parents=True)
	(root / "jobs.json").write_text(json.dumps(jobs, indent=2))
	pending = list(jobs)
	while pending or live:
		for child in list(live):
			if child.poll() is None:
				continue
			directory = live.pop(child)
			print(time.ctime(), directory.name, child.returncode, flush=True)
			if child.returncode:
				failures.append(directory.name)
		for proc in psutil.Process().children(recursive=True):
			try:
				if proc.nice() not in (
					psutil.BELOW_NORMAL_PRIORITY_CLASS,
					psutil.IDLE_PRIORITY_CLASS,
				):
					proc.nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
			except psutil.Error:
				pass
		cpu = psutil.cpu_percent(1)
		free = psutil.virtual_memory().available / 2**30
		with (root / "load.jsonl").open("a") as log:
			print(
				json.dumps(dict(time=time.time(), cpu=cpu, free=free, running=len(live))), file=log
			)
		if not pending or len(live) >= cap or cpu >= 58 or free <= 16:
			time.sleep(2)
			continue
		job = pending.pop(0)
		out = (root / job["key"]).resolve()
		out.mkdir()
		env = dict(
			os.environ,
			WOTR_EYE_OUT=str(out),
			WOTR_EYE_ENCOUNTER="mixed",
			WOTR_EYE_POLICY=job["policy"],
			WOTR_EYE_SEED=str(job["seed"]),
			WOTR_EYE_EPISODES=str(job["episodes"]),
			WOTR_EYE_COMPACT="0",
			WOTR_EYE_NO_DEMOS="0" if job["demo"] else "1",
			WOTR_EYE_ANNOTATE=str(job.get("miningGap", 0)),
			WOTR_EYE_MIX=json.dumps(job["family"]),
			WOTR_BC_PORT=str(port),
		)
		cmd = [
			"dotnet",
			"test",
			PROJECT,
			"-c",
			"Release",
			"--no-build",
			"--no-restore",
			"-m:1",
			"-nr:false",
			"--filter",
			"FullyQualifiedName~EvilEyeBenchmark.Measure",
			f"-p:WotrReportDirectory={out / 'r'}",
			"-p:WotrTestTimeoutSeconds=14400",
			"--nologo",
		]
		with (out / "run.log").open("w") as log:
			child = subprocess.Popen(
				cmd,
				env=env,
				stdout=log,
				stderr=subprocess.STDOUT,
				creationflags=subprocess.BELOW_NORMAL_PRIORITY_CLASS | subprocess.CREATE_NO_WINDOW,
			)
		live[child] = out
		print(time.ctime(), "start", out.name, cpu, free, flush=True)
		time.sleep(1)
	if failures:
		raise RuntimeError(f"Failed runs: {failures}")


def plan(config, stage):
	families = config["families"]
	if len({f["name"] for f in families}) != len(families):
		raise ValueError("Duplicate families")
	if sum(f["weight"] for f in families) != 100:
		raise ValueError("Mixture weights must sum to 100")
	cal, demo, test = (config[k] for k in ("calibration", "synthesis", "evaluation"))
	if (
		min(config["batch"], cal["episodes"], demo["episodes"], test["episodes"]) <= 0
		or demo["reserve"] < 0
	):
		raise ValueError("Invalid episode counts")
	if not (
		cal["seed"] <= cal["screen"] <= cal["limit"] - cal["episodes"] + 1
		and cal["limit"] < demo["seed"]
		and demo["seed"] + demo["episodes"] + demo["reserve"] * len(families) <= test["seed"]
	):
		raise ValueError("Invalid or overlapping seed ranges")
	jobs = []
	first = demo["seed"]
	for i, f in enumerate(families):
		if f["challenger"] not in CHALLENGERS or f["weight"] <= 0:
			raise ValueError("Bad challenger or weight")
		if not f["name"].isascii() or not f["name"].isalnum():
			raise ValueError("Use alphanumeric family names")
		if "fallMinSeconds" in f or "fallMaxSeconds" in f:
			low, high = f.get("fallMinSeconds"), f.get("fallMaxSeconds")
			if (
				type(low) is not int
				or type(high) is not int
				or not 0 < low <= high < 360
				or f["openingDamage"]
			):
				raise ValueError("Invalid mid-fight interval or conflicting opening")
		if stage == "screen":
			start, n, policies = cal["screen"], cal["episodes"], ("adaptive", *CHALLENGERS)
		elif stage == "synthesis":
			target, remainder = divmod(demo["episodes"] * f["weight"], 100)
			if not target or remainder:
				raise ValueError("Weights must allocate whole episodes")
			start, n, policies = first, target + demo["reserve"], ("adaptive",)
			first += n
		else:
			n = test["episodes"]
			start = test["seed"] + n * i
			policies = ("adaptive", "free", f["challenger"], "basic", "bc")
		for offset in range(0, n, config["batch"]):
			for policy in policies:
				jobs.append(
					dict(
						key=f"{f['name']}-{policy}-{start + offset}",
						policy=policy,
						seed=start + offset,
						episodes=min(config["batch"], n - offset),
						family=f,
						demo=stage == "synthesis",
					)
				)
	if stage == "screen":
		jobs.sort(key=lambda job: (job["policy"] != "adaptive", job["seed"]))
	if stage == "evaluation":
		# Share the inference service between shards and interleave families.
		jobs.sort(
			key=lambda job: ((job["seed"] - test["seed"]) % test["episodes"], job["policy"] != "bc")
		)
	return jobs


def read_runs(root, jobs):
	if json.loads((root / "jobs.json").read_text()) != jobs:
		raise ValueError("Run configuration changed")
	for job in jobs:
		out = root / job["key"]
		(report,) = out.glob("r/*/environment.json")
		env = json.loads(report.read_text(encoding="utf-8-sig"))
		b = env["battles"]
		if (
			env["startupError"]
			or b["dirty"]
			or b["builds"] != job["episodes"]
			or b["cleanups"] != b["builds"]
		):
			raise ValueError(f"Incomplete battle report: {out}")
		p = job["policy"]
		rows = [
			json.loads(line)
			for line in (out / f"{p}.episodes.jsonl").read_text(encoding="utf8").splitlines()
		]
		if [r["seed"] for r in rows] != list(range(job["seed"], job["seed"] + job["episodes"])):
			raise ValueError(f"Wrong seed set: {out}")
		for r in rows:
			if r["byAi"] or r["policy"] != p or r["encounter"] != job["family"]["name"]:
				raise ValueError(f"Wrong party policy: {out}")
			if p in CHALLENGERS and (
				any("EvilEye" in key for key in r["acted"])
				or r["eyeApplications"]
				or r["attackApplications"]
			):
				raise ValueError(f"Unexpected hex: {out}")
			if p == "free" and any(v for k, v in r["consumed"].items() if "/resource/" not in k):
				raise ValueError(f"Free policy spent resources: {out}")
			if p == "basic" and any(k.startswith("UnitUseAbility") for k in r["acted"]):
				raise ValueError(f"Unexpected ability: {out}")
		yield job, rows


def combine(root, config):
	"""Keep an exact episode mix, never selecting on the winner."""
	from mixed_summary import decisive

	quota = {
		f["name"]: config["synthesis"]["episodes"] * f["weight"] // 100 for f in config["families"]
	}
	selected = {}
	counts = collections.Counter()
	data = root / "mixed.jsonl"
	with data.open("xb") as dest:
		for job, rows in read_runs(root / "synthesis", plan(config, "synthesis")):
			name = job["family"]["name"]
			for row in rows:
				if decisive(row) and quota[name]:
					if row["tactics"]["harmfulAlly"] or row["steps"] != row["demonstrations"]:
						raise ValueError("Invalid demonstration")
					selected[row["seed"]] = (name, row["steps"])
					quota[name] -= 1
			path = root / "synthesis" / job["key"] / "adaptive.demonstrations.jsonl"
			with path.open("rb") as stream:
				for line in stream:
					r = json.loads(line)
					seed = r["seed"]
					if seed not in selected:
						continue
					if (
						r["step"] != counts[seed]
						or r["observation"]["scenario"] != selected[seed][0]
						or r["policy"] != "adaptive"
					):
						raise ValueError("Wrong episode or missing decision")
					counts[seed] += 1
					dest.write(line)
	if any(quota.values()) or any(counts[s] != n or not n for s, (_, n) in selected.items()):
		raise ValueError("Insufficient clean demonstrations")
	(root / "dataset.json").write_text(
		json.dumps(dict(sha256=digest(data), episodes=selected), indent=2)
	)


def cpu_process(cmd, log):
	import psutil

	while psutil.cpu_percent(1) >= 58 or psutil.virtual_memory().available <= 16 * 2**30:
		time.sleep(5)
	env = dict(
		os.environ,
		CUDA_VISIBLE_DEVICES="",
		OMP_NUM_THREADS="2",
		MKL_NUM_THREADS="2",
		OPENBLAS_NUM_THREADS="1",
		PYTHONUTF8="1",
	)
	with log.open("w") as stream:
		return subprocess.Popen(
			cmd,
			env=env,
			stdout=stream,
			stderr=subprocess.STDOUT,
			creationflags=subprocess.BELOW_NORMAL_PRIORITY_CLASS | subprocess.CREATE_NO_WINDOW,
		)


def fit(root, config, python, datasets, model, *, rank=True):
	if model.exists() or (root / "freeze.json").exists():
		raise ValueError("Use a fresh output directory")
	for data in datasets:
		manifest = (
			root / "dataset.json" if data.name == "mixed.jsonl" else data.with_suffix(".json")
		)
		if digest(data) != json.loads(manifest.read_text())["sha256"]:
			raise ValueError("Dataset changed")
	settings = config["training"]
	proc = cpu_process(
		[
			python,
			"-u",
			CLONE,
			"train",
			"--device",
			"cpu",
			"--data",
			*datasets,
			"--output",
			model,
			"--epochs",
			str(settings["epochs"]),
			"--seed",
			str(settings["seed"]),
			"--ally-margin",
			str(settings["allyMargin"] if rank else 0),
		],
		model.with_suffix(".log"),
	)
	if proc.wait() or not model.exists():
		raise RuntimeError(f"Training failed. Inspect {model.with_suffix('.log')}")


def rollout(directory, jobs, model, python, cap):
	with socket.socket() as sock:
		sock.bind(("127.0.0.1", 0))
		port = sock.getsockname()[1]
	log = directory.with_suffix(".service.log")
	server = cpu_process([python, "-u", CLONE, "serve", "--model", model, "--port", str(port)], log)
	try:
		for _ in range(90):
			if "BC ready" in log.read_text():
				break
			if server.poll() is not None:
				raise RuntimeError("Clone service failed to start")
			time.sleep(1)
		else:
			raise TimeoutError("Clone service")
		launch(directory, jobs, cap, port)
	finally:
		if server.poll() is None:
			server.terminate()
		server.wait(timeout=15)


def aggregation_jobs(config):
	"""Visit the original training scenarios under the learner's own actions."""
	gap = config["training"]["miningGap"]
	if type(gap) is not int or gap <= 0:
		raise ValueError("Expected a positive integer mining gap")
	return [
		dict(job, policy="bc", key=f"{job['family']['name']}-bc-{job['seed']}", miningGap=gap)
		for job in plan(config, "synthesis")
	]


def aggregate(directory, jobs, model_hash):
	"""Append teacher labels for clean learner states, keeping holdout seeds out."""
	from mixed_summary import decisive

	data = directory.with_suffix(".jsonl")
	counts = collections.Counter()
	with data.open("xb") as dest:
		for job, rows in read_runs(directory, jobs):
			expected = {r["seed"]: r["demonstrations"] for r in rows if decisive(r)}
			seen = collections.Counter()
			last = {}
			counts["attempts"] += len(rows)
			counts["clean"] += len(expected)
			path = directory / job["key"] / "bc.demonstrations.jsonl"
			with path.open("rb") as stream:
				for line in stream:
					r = json.loads(line)
					seed = r["seed"]
					obs = r["observation"]
					gaps = r["allyGaps"]
					if (
						seed not in expected
						or r["step"] <= last.get(seed, -1)
						or obs["scenario"] != job["family"]["name"]
						or len(gaps) != len(r["action"])
						or not any(g is not None and g <= job["miningGap"] for g in gaps)
						or r["policy"] != "adaptive"
						or "executed" not in r
						or [a["unit"] for a in r["action"]]
						!= [u["id"] for u in obs["units"] if u["commandable"]]
					):
						raise ValueError("Invalid teacher annotation")
					last[seed] = r["step"]
					seen[seed] += 1
					if seed % 5 == 0:
						continue
					counts["steps"] += 1
					mine = [
						i for i, g in enumerate(gaps) if g is not None and g <= job["miningGap"]
					]
					counts["commands"] += len(mine)
					for i in mine:
						counts["corrections"] += r["action"][i] != r["executed"][i]
						counts["harmful_at_or_above_safe"] += gaps[i] <= 0
					for key in ("action", "executed", "allyGaps"):
						r[key] = [r[key][i] for i in mine]
					dest.write((json.dumps(r) + "\n").encode("utf-8"))
			if any(seen[s] != n for s, n in expected.items()):
				raise ValueError("Missing teacher annotations")
			counts["episodes"] += sum(s % 5 != 0 for s in seen)
	if not counts["commands"]:
		raise ValueError("No harmful candidates near the best safe action")
	data.with_suffix(".json").write_text(
		json.dumps(dict(sha256=digest(data), rollout_model=model_hash, counts=counts), indent=2)
	)
	return data


def train(root, config, python, cap, initial=None):
	datasets = [root / "mixed.jsonl"]
	rounds = config["training"].get("aggregationRounds", 0)
	if rounds not in (0, 1, 2):
		raise ValueError("Expected zero, one or two aggregation rounds")
	for i in range(rounds):
		directory = root / f"dagger-{i + 1}"
		if initial is None:
			initial = root / f"learner-{i}.pt"
			fit(root, config, python, datasets, initial, rank=False)
		jobs = aggregation_jobs(config)
		checksum = digest(initial)
		rollout(directory, jobs, initial, python, cap)
		if digest(initial) != checksum:
			raise ValueError("Rollout model changed")
		datasets.append(aggregate(directory, jobs, checksum))
		initial = None
	fit(root, config, python, datasets, root / "policy.pt")


def evaluate(root, config, python, cap):
	model = root / "policy.pt"
	jobs = plan(config, "evaluation")
	ref = Path("artifacts/bin/WotR.Testing.BattleTests/Release/net48")
	files = [
		model,
		root / "dataset.json",
		*sorted(root.glob("dagger-*.json")),
		root / "policy.json",
		CLONE,
		Path(__file__),
		HERE / "mixed_summary.py",
		ref / "WotR.Testing.BattleTests.dll",
		ref / "WotR.Testing.Offline.dll",
	]
	freeze = dict(
		time=time.time(), config=config, jobs=jobs, sha256={f.name: digest(f) for f in files}
	)
	with (root / "freeze.json").open("x") as f:
		json.dump(freeze, f, indent=2)
	rollout(root / "evaluation", jobs, model, python, cap)
	if freeze["sha256"] != {f.name: digest(f) for f in files}:
		raise RuntimeError("Inputs changed during evaluation")


def main():
	from mixed_summary import report

	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument(
		"stage", choices=("screen", "synthesis", "train", "evaluation", "summary", "all")
	)
	parser.add_argument("--rollout-model", type=Path, help="Optional initial DAgger checkpoint")
	parser.add_argument("--config", type=Path, default=HERE / "mixed_eye.json")
	parser.add_argument("--out", type=Path, required=True)
	parser.add_argument("--python", default=sys.executable, help="Python with NumPy and PyTorch")
	parser.add_argument("--workers", type=int, default=4, choices=range(1, 7))
	args = parser.parse_args()
	root, config = args.out, json.loads(args.config.read_text())
	root.mkdir(parents=True, exist_ok=True)
	plan(config, "synthesis")
	if args.stage == "screen":
		jobs = plan(config, "screen")
		launch(root / "screen", jobs, args.workers)
		summary = report(read_runs(root / "screen", jobs))
		for record in summary.values():
			eligible = [p for p in CHALLENGERS if record["arms"][p]["valid"]]
			if not eligible:
				raise ValueError("No valid no-eye control")
			record["selected"] = max(eligible, key=lambda p: record["arms"][p]["win_rate"])
		(root / "screen.json").write_text(json.dumps(summary, indent=2))
		return
	if args.stage in ("synthesis", "all"):
		with (root / "config.json").open("x") as f:
			json.dump(config, f, indent=2)
		launch(root / "synthesis", plan(config, "synthesis"), args.workers)
		combine(root, config)
	if config != json.loads((root / "config.json").read_text()):
		raise ValueError("Configuration changed since synthesis")
	if args.stage in ("train", "all"):
		train(root, config, args.python, args.workers, args.rollout_model)
	if args.stage in ("evaluation", "all"):
		evaluate(root, config, args.python, args.workers)
	if args.stage in ("summary", "evaluation", "all"):
		jobs = plan(config, "evaluation")
		result = report(read_runs(root / "evaluation", jobs))
		(root / "results.json").write_text(json.dumps(result, indent=2))


if __name__ == "__main__":
	main()

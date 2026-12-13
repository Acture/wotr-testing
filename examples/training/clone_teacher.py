"""Small entity Transformer and candidate scorer for clean teacher JSONL episodes.

Training consumes full observations (including privileged enemy state). It does not
use rewards, future states or rollout search. The loopback service scores the same
finite candidate set as training; arbitrary ground points are outside this warm-up.
"""

from __future__ import annotations

import argparse
import json
import math
import random
import socketserver
import time
from collections import Counter
from pathlib import Path

import numpy as np
import torch
from torch import nn

KINDS = ["Wait", "Attack", "UseAbility", "Move", "MoveTo", "EndTurn", "Delay"]
ENTITY_FEATURES = 57
CANDIDATE_FEATURES = 37
HARMFUL_ALLY = 25


def duration(value: str | None) -> float:
	if not value:
		return 0.0
	parts = value.split(":")
	return float(parts[-1]) + 60 * int(parts[-2]) + 3600 * float(parts[-3])


def identity(action: dict) -> tuple:
	return tuple(action.get(k) for k in ("kind", "unit", "target", "path", "ability", "variant"))


def options(obs: dict, unit: str) -> list[int]:
	return [
		i
		for i, c in enumerate(obs["candidates"])
		if c["unit"] == unit
		and not c.get("isSwitch", c.get("switch", False))
		and not c.get("anyPoint")
	]


def rescue_features(routes: dict, actor: str) -> list[float]:
	"""Compare approaches to a single patient without passing in a teacher action."""
	route = routes.get(actor, {})
	other = [v for k, v in routes.items() if k != actor]
	available = [v["estimate"] for v in other if not v["failedRoute"] and not v["pending"]]
	gap = min(available) - route["estimate"] if available and route else 0
	return [
		float(route.get("pending", False)),
		float(route.get("failedRoute", False)),
		float(any(v["pending"] and not v["stalled"] for v in other)),
		float(any(v["stalled"] for v in other)),
		float(bool(available)),
		float(gap > 0) - float(gap < 0),
	]


def encode(
	obs: dict,
	unit: str,
	vocabulary: dict[str, int],
	context: dict | None = None,
	*,
	inputs: int = ENTITY_FEATURES,
) -> tuple:
	context = context or {}
	units = obs["units"]
	ids = {u["id"]: i for i, u in enumerate(units)}
	me = units[ids[unit]]
	entities = []
	routes = context.get("routes", {})
	for u in units:
		uid = u["id"]
		# Preserve every rescuer's own command even with simultaneous casualties.
		patient = next(
			(k for k, v in routes.items() if v.get(uid, {}).get("pending")),
			next((k for k, v in routes.items() if uid in v), None),
		)
		team = routes.get(patient, context.get("approaches") or {})
		approach = team.get(uid, {})
		# Keep the historical inputs for old checkpoints. In new mixed fights the
		# elite exposes current HP only, including in the low-health indicator.
		hide_max = inputs >= 40 and "newlyDown" in context and u["side"] != me["side"]
		burst = {
			s["blueprint"]: max(0, s["uses"])
			for s in u["slots"]
			if s["blueprint"] in ("Boneshaker", "EarPiercingScream")
		}
		eye = [b for b in u["buffs"] if b["name"] == "WitchHexEvilEyeACBuff"]
		attack = [b for b in u["buffs"] if b["name"] == "WitchHexEvilEyeAttackBuff"]
		weapon = u["controls"]["weaponSets"][u["controls"]["weaponSet"]].get("primary") or ""
		entities.append(
			[
				float(u["id"] == unit),
				float(u["side"] == me["side"]),
				u["hitPoints"] / 100,
				0 if hide_max else u["maxHitPoints"] / 100,
				0 if hide_max else u["hitPoints"] / max(1, u["maxHitPoints"]),
				float(u["conscious"]),
				float(u["ready"]),
				float(u["canAct"]),
				float(u["canMove"]),
				float(u["inCombat"]),
				(u["position"]["x"] - me["position"]["x"]) / 20,
				(u["position"]["z"] - me["position"]["z"]) / 20,
				u["standardActionCooldown"] / 6,
				u["moveActionCooldown"] / 6,
				float(bool(eye)),
				min(10, max((duration(b["remaining"]) / 6 for b in eye), default=0)),
				len(u["buffs"]) / 10,
				sum(u["spellSlots"].values()) / 30,
				float("bow" in weapon.lower() or "sling" in weapon.lower()),
				float(any("EvilEyeACAbility" in s["blueprint"] for s in u["slots"])),
				float(u["id"] == "witch"),
				float(u["id"] == "guard"),
				float(obs["step"] == 0),
				float(bool(attack)),
				min(10, max((duration(b["remaining"]) / 6 for b in attack), default=0)),
				float(u["id"] in ("fighter", "fighter2")),
				float(u["id"] == "fighter2"),
				float(
					not hide_max and u["hitPoints"] <= 0.35 * u["maxHitPoints"] and u["conscious"]
				),
				float(u.get("temporaryHitPoints", 0) > 0),
				float(any(b["name"] == "HeroismBuff" for b in u["buffs"])),
				float(context.get("focus") == u["id"]),
				float(context.get("shortArmor", 0) >= 2),
				float(context.get("shortAttack", 0) >= 2),
				float(context.get("missedArmor", 0) >= 2),
				float(context.get("missedAttack", 0) >= 2),
				float(any(b["name"] == "HasteBuff" for b in u["buffs"])),
				float(context.get("newlyDown") == u["id"]),
				burst.get("Boneshaker", 0) / 3,
				burst.get("EarPiercingScream", 0) / 3,
				float(approach.get("pending", context.get("rescuing") == uid)),
				float(uid in routes or context.get("patient") == uid),
				float(bool(approach)),
				approach.get("distance", 0) / 6,
				float(approach.get("obstructed", False)),
				float(approach.get("grouped", False)),
				approach.get("estimate", 0) / 6,
				float(approach.get("emptyPath", False)),
				float(approach.get("approaching", False)),
				float(approach.get("started", False)),
				min(2, approach.get("stationary", 0) / 3),
				float(approach.get("stalled", False)),
				*(rescue_features(team, uid) if routes else [0.0] * 6),
			]
		)
	indices = options(obs, unit)
	slots = {s["id"]: s for s in me["slots"]}
	features, tokens, targets = [], [], []
	for index in indices:
		c = obs["candidates"][index]
		s = slots.get(c.get("ability"), {})
		target = units[ids[c["target"]]] if c.get("target") in ids else me
		ally = target["side"] == me["side"]
		cure = "Cure" in s.get("blueprint", "")
		harmful = s.get("effectOnAlly") == "Harmful" or (
			s.get("effectOnEnemy") == "Harmful" and not cure
		)
		distance = math.hypot(
			target["position"]["x"] - me["position"]["x"],
			target["position"]["z"] - me["position"]["z"],
		)
		team = routes.get(c.get("target"), {}) if cure else {}
		approach = team.get(unit, {})
		features.append(
			[float(c["kind"] == k) for k in KINDS]
			+ [
				float(c.get("target") is not None),
				float(target["side"] != me["side"]),
				distance / 20,
				float(s.get("type") == "Spell"),
				float(s.get("type") == "Supernatural"),
				float(s.get("uses", 0) < 0),
				max(0, s.get("uses", 0)) / 10,
				s.get("spellLevel", 0) / 10,
				float(s.get("effectOnEnemy") == "Harmful"),
				float(s.get("areaOfEffect", False)),
				float(s.get("range") == "Touch"),
				s.get("dc", 0) / 30,
				(s.get("rangeMeters") or 0) / 30,
				float("EvilEyeACAbility" in s.get("blueprint", "")),
				float("EvilEyeAttackAbility" in s.get("blueprint", "")),
				float(cure),
				float(cure and ally and not target["conscious"]),
				float(cure and ally and target["hitPoints"] <= 0.35 * target["maxHitPoints"]),
				float(ally and harmful and c.get("target") is not None),
				float(target["id"] == unit),
				float((c.get("ability") or "").startswith("item:")),
				*rescue_features(team, unit),
				float(approach.get("stalled", False)),
				approach.get("estimate", 0) / 6,
				float(context.get("newlyDown") == target["id"] and bool(approach)),
			]
		)
		tokens.append(vocabulary.get(s.get("blueprint", c["kind"]), 0))
		targets.append(ids[target["id"]])
	return entities, features, tokens, targets, ids[unit], indices


class Policy(nn.Module):
	def __init__(
		self, vocabulary_size: int, width: int = 48, *, inputs: int = ENTITY_FEATURES
	) -> None:
		super().__init__()
		# New entity features are appended so existing checkpoints can read their prefix.
		self.entity = nn.Linear(inputs, width)
		self.candidate_features = {
			20: 21,
			25: 22,
			35: 28,
			36: 28,
			40: 28,
			51: 28,
			ENTITY_FEATURES: CANDIDATE_FEATURES,
		}[inputs]
		layer = nn.TransformerEncoderLayer(
			width, 4, width * 2, dropout=0, batch_first=True, norm_first=True
		)
		self.encoder = nn.TransformerEncoder(layer, 2, enable_nested_tensor=False)
		self.ability = nn.Embedding(vocabulary_size, 16)
		input_size = width * 3 + self.candidate_features + self.ability.embedding_dim
		self.scorer = nn.Sequential(nn.Linear(input_size, 64), nn.GELU(), nn.Linear(64, 1))

	def forward(self, batch: tuple) -> torch.Tensor:
		entities, features, tokens, targets, active, entity_mask, candidate_mask = batch
		entities = entities[..., : self.entity.in_features]
		features = features[..., : self.candidate_features]
		hidden = self.encoder(self.entity(entities), src_key_padding_mask=entity_mask)
		pool = (hidden * (~entity_mask).unsqueeze(-1)).sum(1) / (~entity_mask).sum(1, keepdim=True)
		actor = hidden[torch.arange(len(hidden), device=hidden.device), active]
		target = hidden.gather(1, targets.unsqueeze(-1).expand(-1, -1, hidden.shape[-1]))
		n = features.shape[1]
		joined = torch.cat(
			[
				actor[:, None].expand(-1, n, -1),
				target,
				pool[:, None].expand(-1, n, -1),
				features,
				self.ability(tokens),
			],
			dim=-1,
		)
		return self.scorer(joined).squeeze(-1).masked_fill(candidate_mask, -1e9)


def collate(rows: list[tuple], device: str) -> tuple:
	b, n, c = len(rows), max(len(r[0]) for r in rows), max(len(r[1]) for r in rows)
	entities = np.zeros((b, n, ENTITY_FEATURES), np.float32)
	features = np.zeros((b, c, CANDIDATE_FEATURES), np.float32)
	tokens = np.zeros((b, c), np.int64)
	targets = np.zeros((b, c), np.int64)
	active = np.zeros(b, np.int64)
	emask, cmask = np.ones((b, n), bool), np.ones((b, c), bool)
	for i, r in enumerate(rows):
		nu, nc = len(r[0]), len(r[1])
		entities[i, :nu], features[i, :nc] = r[0], r[1]
		tokens[i, :nc], targets[i, :nc], active[i] = r[2:5]
		emask[i, :nu], cmask[i, :nc] = False, False
	return tuple(
		torch.as_tensor(x, device=device)
		for x in (entities, features, tokens, targets, active, emask, cmask)
	)


def train(args: argparse.Namespace) -> None:
	random.seed(args.seed)
	np.random.seed(args.seed)
	torch.manual_seed(args.seed)
	torch.set_num_threads(2)
	device = "cuda" if args.device == "cuda" and torch.cuda.is_available() else "cpu"
	if device == "cuda":
		torch.cuda.set_per_process_memory_fraction(0.12)
	vocab = {"<unknown>": 0}
	for source in args.data:
		with Path(source).open(encoding="utf-8") as stream:
			for line in stream:
				r = json.loads(line)
				for u in r["observation"]["units"]:
					for s in u["slots"]:
						vocab.setdefault(s["blueprint"], len(vocab))
	for kind in KINDS:
		vocab.setdefault(kind, len(vocab))
	train_rows, validation, counts, skipped, seeds = [], [], Counter(), Counter(), set()
	for source in args.data:
		with Path(source).open(encoding="utf-8") as stream:
			for line in stream:
				r = json.loads(line)
				obs = r["observation"]
				seeds.add((obs["scenario"], r["seed"]))
				for action in r["action"]:
					if action.get("point") is not None:
						skipped["continuous_ground_point"] += 1
						continue
					row = encode(obs, action["unit"], vocab, r.get("context"))
					matches = [
						j
						for j, i in enumerate(row[-1])
						if identity(obs["candidates"][i]) == identity(action)
					]
					if len(matches) != 1:
						raise ValueError(f"Teacher action has {len(matches)} matching candidates")
					label = matches[0]
					counts[(obs["scenario"], action["kind"])] += 1
					context = r.get("context") or {}
					teams = context.get("routes", {}).values() or [context.get("approaches") or {}]
					stalled = any(a["stalled"] for team in teams for a in team.values())
					item = (
						row,
						label,
						action["kind"],
						action.get("ability") or "",
						r["seed"],
						stalled,
					)
					(validation if r["seed"] % 5 == 0 else train_rows).append(item)
	model = Policy(len(vocab)).to(device)
	optimizer = torch.optim.AdamW(model.parameters(), lr=0.001, weight_decay=0.0001)
	frequency = Counter((x[2], "EvilEye" in x[3]) for x in train_rows)
	weights = [
		# Handoffs are rare. Sample both the new healer and the relieved unit.
		(6 if x[5] else 1)
		* (2 if "Cure" in x[3] else 1)
		/ math.sqrt(frequency[(x[2], "EvilEye" in x[3])])
		for x in train_rows
	]
	started = time.monotonic()
	history = []
	for epoch in range(args.epochs):
		model.train()
		chosen = random.choices(train_rows, weights=weights, k=min(len(train_rows), 12000))
		losses = []
		for offset in range(0, len(chosen), 96):
			part = chosen[offset : offset + 96]
			batch = collate([r[0] for r in part], device)
			labels = torch.tensor([r[1] for r in part], device=device)
			logits = model(batch)
			loss = nn.functional.cross_entropy(logits, labels)
			if args.ally_margin:
				# Teach a margin against harmful friendly targets. Inference uses raw scores.
				bad = batch[1][:, :, HARMFUL_ALLY].bool()
				positive = logits.gather(1, labels[:, None]).squeeze(1)
				negative = logits.masked_fill(~bad, -1e9).max(1).values
				loss = loss + nn.functional.relu(negative - positive + args.ally_margin).mean()
			optimizer.zero_grad()
			loss.backward()
			nn.utils.clip_grad_norm_(model.parameters(), 1)
			optimizer.step()
			losses.append(float(loss.detach()))
		model.eval()
		correct = total = eye_correct = eye_total = harmful_ally = 0
		with torch.no_grad():
			for offset in range(0, len(validation), 128):
				part = validation[offset : offset + 128]
				pred = model(collate([r[0] for r in part], device)).argmax(1).tolist()
				for guess, row in zip(pred, part, strict=True):
					total += 1
					correct += guess == row[1]
					harmful_ally += int(row[0][1][guess][HARMFUL_ALLY])
					if "EvilEye" in row[3]:
						eye_total += 1
						eye_correct += guess == row[1]
		metric = {
			"epoch": epoch + 1,
			"loss": float(np.mean(losses)),
			"validation_accuracy": correct / max(1, total),
			"eye_accuracy": eye_correct / max(1, eye_total),
			"harmful_ally_choices": harmful_ally,
		}
		history.append(metric)
		print(json.dumps(metric), flush=True)
	output = Path(args.output)
	output.parent.mkdir(parents=True, exist_ok=True)
	torch.save({"model": model.cpu().state_dict(), "vocabulary": vocab}, output)
	report = {
		"device": device,
		"ally_margin": args.ally_margin,
		"parameters": sum(p.numel() for p in model.parameters()),
		"seconds": time.monotonic() - started,
		"train_decisions": len(train_rows),
		"train_stalled": sum(r[5] for r in train_rows),
		"validation_stalled": sum(r[5] for r in validation),
		"validation_decisions": len(validation),
		"seed_split": "seed % 5 == 0 validation; other input seeds training",
		"seeds": sorted(seeds),
		"skipped": dict(skipped),
		"counts": {str(k): v for k, v in counts.items()},
		"history": history,
		"peak_gpu_bytes": torch.cuda.max_memory_allocated() if device == "cuda" else 0,
	}
	output.with_suffix(".json").write_text(json.dumps(report, indent=2), encoding="utf-8")


def serve(args: argparse.Namespace) -> None:
	torch.set_num_threads(1)
	checkpoint = torch.load(args.model, map_location="cpu", weights_only=True)
	vocab = checkpoint["vocabulary"]
	model = Policy(len(vocab), inputs=checkpoint["model"]["entity.weight"].shape[1])
	model.load_state_dict(checkpoint["model"])
	model.eval()

	class Handler(socketserver.StreamRequestHandler):
		def handle(self) -> None:
			for line in self.rfile:
				message = json.loads(line)
				obs = message.get("observation", message)
				rows = [
					encode(
						obs, unit, vocab, message.get("context"), inputs=model.entity.in_features
					)
					for unit in obs["commandable"]
				]
				with torch.no_grad():
					pred = model(collate(rows, "cpu")).argmax(1).tolist() if rows else []
				choices = [row[-1][j] for row, j in zip(rows, pred, strict=True)]
				self.wfile.write((json.dumps(choices) + "\n").encode("utf-8"))
				self.wfile.flush()

	with socketserver.ThreadingTCPServer(("127.0.0.1", args.port), Handler) as server:
		server.daemon_threads = True
		print(f"BC ready on 127.0.0.1:{args.port}", flush=True)
		server.serve_forever()


def main() -> None:
	parser = argparse.ArgumentParser(description=__doc__)
	sub = parser.add_subparsers(dest="command", required=True)
	p = sub.add_parser("train")
	p.add_argument("--data", nargs="+", required=True)
	p.add_argument("--output", required=True)
	p.add_argument("--epochs", type=int, default=12)
	p.add_argument("--ally-margin", type=float, default=0)
	p.add_argument("--seed", type=int, default=482)
	p.add_argument("--device", choices=["cpu", "cuda"], default="cuda")
	p = sub.add_parser("serve")
	p.add_argument("--model", required=True)
	p.add_argument("--port", type=int, default=18942)
	args = parser.parse_args()
	(train if args.command == "train" else serve)(args)


if __name__ == "__main__":
	main()

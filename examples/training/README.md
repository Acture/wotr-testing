# Training examples

Python training programs for the offline battle environment
([docs/offline.md](../../docs/offline.md#battle-environment)). The battle runs in a
test process inside the offline runtime; these programs connect to it over a local
TCP port (`BattleEnvironmentServer`, one JSON object per line) and only send
decisions. They need a local WotR installation, as the battle tests do.

## Running

Start the server: the battle fixture's `TrainingServer` test serves one client while
`WOTR_TRAIN_PORT` is set, and does nothing otherwise.

```powershell
$env:WOTR_TRAIN_PORT = 47511
pwsh -NoProfile -File scripts/Invoke-WotrOfflineTests.ps1 `
  -Project tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj `
  -Filter "FullyQualifiedName~TrainingServer" -TimeoutMinutes 300
```

Then, from this directory, run one program; it waits for the server and closes it
when it ends. The scenarios (`1v1`, `1v3`, `2v3`, `2v4`: party fighters against
cultists on the Kenabres mesh) are defined in
`tests/fixtures/BattleTests/TrainingServer.cs`.

```powershell
uv run --no-project --with numpy python reinforce.py --scenario 2v3
uv run --no-project --with numpy python planner.py --scenario 1v3
uv run --no-project --with numpy python opd.py --scenario 1v3
uv run --no-project --python 3.12 --with sb3-contrib==2.4.0 --with gymnasium==1.0.0 --with numpy --with sentence-transformers python ppo.py --scenario 1v3
uv run --no-project --python 3.12 --with sb3-contrib==2.4.0 --with gymnasium==1.0.0 --with numpy --with sentence-transformers python grpo.py --scenario 1v1
```

`ppo.py` and `grpo.py` embed ability and buff texts with a local model
(`sentence-transformers`); its first run downloads the model's public weights. The game's
text stays on this machine.

A warm start takes two server runs: one to collect demonstrations, one to train from
them.

```powershell
uv run --no-project --with numpy python demos.py --scenario 2v3 --policy random --seeds 100 --per-seed 5
uv run --no-project --python 3.12 --with sb3-contrib==2.4.0 --with gymnasium==1.0.0 --with numpy --with sentence-transformers python ppo.py --scenario 2v3 --warm demos.jsonl
```

| File | What it is |
| --- | --- |
| `client.py` | The connection: `start`, `reset` (optionally on another difficulty level), `step` with candidate indices and an optional random seed, `record` (the episode's record), `replay` (the differences when the episode is played again), `close`; `by_unit` groups the candidates of the units that take a command, and a policy that picks one per unit takes a switch on its own |
| `seeds.py` | Separate seeds for training and held-out evaluation episodes, each rollout's own random seed, and each battle step's seed under fixed dice |
| `texts.py` | Text embeddings of abilities, toggles and buffs: their in-game name and description (the server's `describe`) embedded by a local sentence embedding model; the table is game-derived, keep it local |
| `rewards.py` | Rewards from observations: per-step reward (damage dealt, health lost, units downed, resources spent: ability resources, spell slots by level, item uses; the outcome; a step-limit cutoff counts as a loss with every own unit downed) and a win-based value |
| `features.py` | Features of one candidate action relative to the unit that takes it: its kind, target and, for an action bar slot, which slot (its row in the text table, `texts.TABLE`, 0 for one it has not seen) and what it does (the server's `slots`: action, range, targets, effects, area, level, descriptors, save, DC, uses, ...); the weapon set a candidate switches to, and the auto-use ability a unit has chosen |
| `policy.py` | A linear softmax policy over candidate features |
| `reinforce.py` | REINFORCE with the linear policy and the per-step reward |
| `planner.py` | Random-rollout planning compared with a random and an attack-the-nearest policy on the same held-out seeds |
| `opd.py` | On-policy distillation: the linear student plays, a rollout teacher scores the candidates of the states it reaches |
| `demos.py` | Demonstrations for a warm start: episodes on training seeds, of which those in the best tenth by return that won are kept |
| `warm.py` | Behavior cloning from demonstrations; `reinforce.py`, `opd.py` and `ppo.py` take `--warm` |
| `gym_env.py` | A Gymnasium environment with action masks: one decision per unit that takes a command (in real time also busy units), in two levels, what to do (wait, attack, one action bar slot, move, delay, a switch) and then on whom or where, every choice offered (a level with more than `MAX_CHOICES` raises); switches (toggles, the hold, stop and stealth keys, auto use, weapon sets, grip) go with the unit's command; the observation includes the battle's difficulty settings, and with several levels each episode draws one from its seed |
| `grpo.py` | Group relative policy optimization with fixed dice: a group of episodes per training seed meets the same dice at the same step, each episode's return against its group's is the advantage, clipped policy gradient without a value network; evaluates the baselines and the policy with fixed dice; `--ports` runs episodes in parallel, one worker per server (keep it to a few on a shared machine), `--threads` limits torch threads per process |
| `ppo.py` | MaskablePPO with a policy that scores each candidate with one shared network; rewards are discounted per combat round (`--gamma`), not per decision, so switches that take no game time cannot push a loss away; `--rounds` sets the training budget in combat rounds played, and the rollout that reaches it still trains; the evaluation plays the random and attack-the-nearest baselines and the policy, greedy and sampled, on the same held-out seeds, and reports how decisive the policy is; `--difficulties` mixes game difficulty levels in training and evaluates each |

## Limits

- One client per server run; start the server again for the next program.
- The environment has no save and restore. Rollouts rebuild a state by resetting to
  the episode's seed and replaying its choices, which the environment's determinism
  makes exact, so a rollout costs more the longer the episode has run.
- The replay also reaches the episode's random state. A rollout's first step
  therefore restarts the game's random numbers from a seed of its own
  (`seeds.branch`); otherwise it would roll the dice the episode's next step rolls
  and the planner or teacher would know which attack hits. The k-th rollouts of all
  candidates share a seed and their sampled actions, so candidates are compared on
  the same draws; the episode's real step rolls from none of them.
- Training episodes use seeds from 1 up, evaluation episodes seeds from 1,000,000
  up (`seeds.py`), so an evaluation never repeats a training battle.
- Rollouts cost time in proportion to their number (`--rollouts`, 8 per candidate by
  default), and each one replays the episode so far.
- Demonstrations from a planner with `--dice episode` come from a search that knows
  the dice of each fixed seed. It finds wins where honest rollouts find none, but its
  choices fit those dice; a policy warm-started from them still has to be trained,
  and is evaluated on held-out seeds.
- Candidates that stand for any point on the ground (`MoveToAnyPoint`,
  `UseAbilityAtAnyPoint`) are left out: the policies here choose among listed
  candidates only.
- The candidates change from step to step, so policies score each candidate from its
  features; a trainer's default network over candidate positions does not fit them.


## Fixed scripted teacher

`ScriptedTeacher.cs` ranks the current `BattleObservation.Candidates` without
reading game objects or future dice. It applies Evil Eye to an enemy without its
buff, using maximum HP and distance as a threat heuristic; tries one reposition
per unit per episode (opposite an engaged ally for melee, away from a nearby enemy
for bow/crossbow users); uses resource-free single-target spells; and focuses
legal attacks on the lowest-HP enemy. Any-point moves are filled from that
candidate and validated by `Step`. Rejected batches try the next alternatives;
rejection is never recorded as successful execution. These are simple heuristics,
not proofs of optimal threat, weapon reach or flanking.

Run a fixed local comparison with the game's AI (Windows and installed game inputs):

```powershell
pwsh -NoProfile -File examples/training/Measure-ScriptedTeacher.ps1 -Episodes 200 -Seed 1001
```

The fixture uses a level-5 fighter and DLC3 level-8 sorcerer against three
Deskari cultists, Core difficulty, on the Kenabres navigation mesh. Both arms use
the same roster and the game's `Character_Brain` / `WizardPregen_Brain`; only
control changes. Native player-party AI does not act on player turns in 2.7.0,
so **both arms use real-time combat**. Reported rounds are elapsed game seconds
/ 6, not turn-based turn counts. The sorcerer preset has some at-will spells,
including Magic Missile, in addition to its spellbook; actual slot/resource
consumption is measured. This roster does not exercise the Evil Eye branch.

Output goes to a new directory under `artifacts/`:

- `teacher.episodes.jsonl` and `game-ai.episodes.jsonl`: each attempted seed,
  outcome or failure, time, finite resource consumption, selected actions and
  commands the game actually reported as acted.
- `teacher.demonstrations.jsonl`: schema 1, `seed`, `step`, full pre-action
  `observation`, accepted `action` batch and the resulting `decision`. Only
  normally completed episodes with successful cleanup are exported, including
  losses. Point actions carry the filled point. The schema uses camel-case C#
  observation fields; it is not the existing Gym feature-array replay format.
- `*.rejections.jsonl`: refused actions and reasons, separate from demonstrations.
- `summary.json`: victory rate with a 95% Wilson interval, invalid counts,
  resource consumption, average duration and action distributions. Resource-free
  attacks/spells and the game's `Free` action type are reported separately.

The native AI arm runs the game's controller directly and records its command
notifications. It does not substitute a hand-written attack policy. Observations
include full enemy state, so these are privileged-information demonstrations.
The driver refuses to overwrite an existing output directory; it never installs
mods, starts the player, or uploads data. Keep reports and demonstrations local.

## Mixed Evil Eye training

Use [mixed_eye.py](mixed_eye.py) for one supervised policy across nine
real-time Core encounters. The [configuration](mixed_eye.json) sets the family
weights, episode counts, seeds, enemy base stats, Haste durations in rounds,
witch positions, opening damage, knockout delays and selected no-hex opponents. The historical
single-encounter runs below have separate rosters and resource settings.

Run at the repository root on Windows with the [offline inputs](../../docs/offline.md#inputs),
PowerShell 7, Python 3.11+, psutil, NumPy and PyTorch. For example, with uv
and a local game installation, use a new output directory for each experiment.

```powershell
dotnet build tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj -c Release -m:1 -nr:false
$out = 'artifacts/mixed'
uv run --no-project --python 3.12 --with psutil --with numpy --with torch==2.5.1 python examples/training/mixed_eye.py screen --out $out --workers 6
uv run --no-project --python 3.12 --with psutil --with numpy --with torch==2.5.1 python examples/training/mixed_eye.py all --out $out --workers 6
```

The optional `screen` command compares the adaptive teacher with three
resource-using controls on calibration seeds. It writes the highest valid win
rate per family to `screen.json` (tie order `sustain`, `hero`, `burst`). When
designing a new exercise, set each `challenger` to that selection before
running `all`. The checked-in choices are fixed for reproduction.

`all` runs `synthesis`, `train` and `evaluation` in order. These commands also
work individually with the same arguments. Use `summary` to recompute
`results.json` from complete evaluation runs. Use `--python` for a separate
interpreter with NumPy and PyTorch. Training and inference run on CPU.
The driver starts up to six below-normal-priority shards, admitting a new one
below 58% CPU load with more than 16 GiB available. Keep the local output,
including the dataset and weights, out of Git and public artifacts.

### Level-eight party

The fighter preset gains three fighter levels and keeps its three quick-slot
potions. Each witch gets eight witch levels and prepares her daily slots from
the game's witch list. The choices include cures, Ear-Piercing Scream,
Boneshaker, Heroism and Greater False Life. The elite has temporary Haste
and Fast Healing 2 (5 against two fighters). Regular encounters also use
the game's Spell Resistance 19 feature. Racial modifiers can vary by seed.

| Family | Party and opening | Share of demonstrations |
| --- | --- | ---: |
| `split` | One hasted fighter, one witch reducing AC and one reducing attacks | 10% |
| `twins` | Two hasted fighters and one witch prioritizing the AC penalty | 10% |
| `rescue` | Split roles, fighter knocked unconscious at combat entry | 10% |
| `ambush` | Split roles, unhasted fighter at low health and the AC witch near the elite | 10% |
| `fallSplit` | Same as split, with a mid-fight knockout | 15% |
| `fallTwins` | Same as twins, with a mid-fight knockout | 15% |
| `lowFresh` | Split with elite base HP reduced from 144 to 75 | 10% |
| `highHit` | Split with 74 damage at entry | 10% |
| `lowHit` | Split with both changes | 10% |

For openings with damage the fixture waits for the game to enter combat,
then calls `RuleDealDamage` once from the elite to the fighter for 101 or 74
points of bludgeoning damage. It runs a frame for the life controller before
the first decision. The fixed hit is a scenario event. The game determines HP,
consciousness, command availability, healing, and getting up.

For a mid-fight knockout the fixture draws a whole-second delay between
`fallMinSeconds` and `fallMaxSeconds` inclusive, and a preferred fighter,
using a separate random stream seeded from the episode. The default range
is 9 to 15 seconds. The fixture starts the timer at
the first decision observing combat. At the first decision at or after the
deadline with a conscious fighter in combat, it uses the same rule for that
fighter's current HP plus one. A conscious teammate takes the hit if the
preferred fighter is already down. The fixture checks for unconsciousness
after a frame and takes a fresh observation before requesting orders.
The schedule stays outside the observation. Different orders can change the
exact decision time. Battles ending before the event still count toward
overall win rates and appear separately in the event summary.

### Decisions and measurements

`free` reuses the old `full` or `eye` script. `basic` requests ordinary attacks.
`adaptive` estimates remaining damage from the conscious party's spell
uses, allowing 12 per Boneshaker and 8 per Ear-Piercing Scream, plus 12
for follow-up attacks. During a rush a conscious fighter with Heroism or
Haste raises the follow-up allowance to 36. These are decision heuristics.
The game rolls damage.
Direct spells take priority only with burst spells left and the elite's
current HP within that budget. At 12 HP or less the teacher goes for the
finish. Otherwise it requires both hexes to be absent and a fighter down
or at most 75% healthy, a targeted witch at most 35% healthy, or a rush
already under way. The teacher rechecks these conditions at every decision.
While pressing the attack it retains Heroism and uses `hero` priorities.
If a conscious fighter still has Haste and at most 35% HP it uses
`sustain` priorities to keep those extra attacks.

Otherwise the AC witch and attack witch each reserve their refresh and
the wait immediately before it. Fighters drink potions at or below 35% HP.
For a newly unconscious fighter the teacher can replace a running order
with a cure. It ranks available potions and spells by estimated time to
treatment. It uses the gap to reach, speed, standard action cooldown,
movement restrictions, a busy caster and whether the elite intersects the
approach. A fighter can walk during potion cooldown. A witch may need to
deliver a touch after casting. For a potion user outside reach in a standing
obstacle group, the estimate includes one extra stationary interval if the
elite blocks the line and the user is closer to the elite than the patient.
This accounts for a possible failed approach. The estimate never changes
the game's path, cooldown or settlement.

The `rescue` settings in `mixed_eye.json` control when to reconsider a
pending approach. Closing by `progressMeters` (0.2 m) resets the timer.
That exceeds the small initial movement seen on blocked paths. An empty
path gets `emptyPathSeconds` (1 s) to refill. A nonempty path gets
`stationarySeconds` (3 s), one normal decision interval. The teacher checks
at decisions, so detection may come later. It leaves an action that has
started or reached range alone.

The observation groups approaches by patient and actor in `context.routes`.
Each pending cure has its own timer, including simultaneous orders for the
same patient and the delivery of an already cast touch. The teacher waits
while any rescuer is making progress on a downed fighter. On a stall, it
asks the blocked actor to attack the elite if possible. If another cure is
needed it selects a legal alternative. When all approaches have failed the
party keeps fighting. For that casualty the teacher can retry a failed
actor's route when the approach bearing differs by `retryAngleDegrees`
(30 degrees) or the elite or patient has moved by `obstacleChangeMeters`
(1 m) from the recorded failure. Recovery clears that patient's history.
Episode `tactics.stalls` records the actor, patient, bearing, distance,
time without progress, empty path flag, replacement and first subsequent
recovery step. A later recovery alone does not identify which action caused it.

While a rescue is under way another witch can ward herself or take over
the attack penalty. After
recovery the normal assignments apply again. Between refreshes a targeted
witch can use Greater False Life, the healer can cure a low-HP fighter,
and the AC witch can cast Heroism early. With two fighters the lone witch
also casts the attack penalty if it is missing and the AC penalty has more
than 6.5 seconds left. At or below 75% fighter HP the witches can spend
spare actions on damage spells.

The three controls skip Evil Eye. All can rescue, drink potions, protect
themselves and spend slots on damage. `hero` adds Heroism, `sustain` also
heals conscious low-HP fighters, and `burst` prioritizes direct damage.
The winner of this finite comparison gives a tested baseline. Other spell
preparations, movement and timings may do better.

All arms retain ability slots, use the same three-second decision interval
and omit path queries to units. The clone scores the available discrete
commands with the same switches and arbitrary ground points excluded as below.
It observes Haste, the elite's current command target, recent hex counts,
changes in consciousness, rescue orders and remaining burst spell uses.
The mixed clone also observes the patient, available approaches, distance,
obstruction, obstacle group membership, estimated time, current path
emptiness, approach and action state, time without progress, failed routes,
other pending orders and relative time to treatment. It chooses its own
commands, including whether to change rescuers.
The new mixed model omits enemy maximum HP and HP fractions. It receives
neither the teacher's rush decision nor the encounter name or seed as features.
The driver takes the first clean decisive fights in seed order, keeping
wins and losses. Each family has 15 reserve attempts above its quota of
80 or 120 demonstrations. The driver assembles one `mixed.jsonl`
and records selected seeds and a checksum in `dataset.json`. The seed modulo
five split holds out entire fights for imitation accuracy.

During `train`, `training.aggregationRounds` sets the number of DAgger
rounds (0 to 2, default configuration 1). The first learner trains on the
demonstrations unless you supply an existing checkpoint with
`--rollout-model path/to/policy.pt`. Each round plays the two-fighter
knockout on the whole synthesis seed pool and the split knockout on its
own synthesis seeds. The learner acts. The teacher labels the observed
states with an unconscious ally. Only clean, decisive training fights
contribute labels. The driver writes each round to `dagger-N.jsonl`
with teacher orders in `action` and learner orders in `executed`.
Its JSON manifest records the rollout checkpoint hash, dataset hash,
corrections and stall counts. Training starts afresh on the combined
data after each round. Holdout and evaluation seeds supply no training
labels.

The trainer samples cures at twice their usual weight and decisions during stalls at six times
their usual weight. The factors multiply. It uses a score margin against harmful
friendly targets during training. Inference uses the learned scores without
blocking those targets.

Before independent evaluation, `freeze.json` records the config, assignments,
code, fixture and model hashes. Each arm attempts 200 paired seeds per family.
Only clean wins and losses enter win rates and 95% Wilson intervals. Paired
differences use the common decisive seeds and subtract simultaneous 97.5%
Wilson bounds for the two discordant outcomes (Bonferroni 95% interval).
Actions can change later dice rolls. Errors, truncations, dirty cleanups and
draws are separate. Failed shards or missing seeds stop the driver.

For each hex, `results.json` reports executed casts per decisive fight,
successful Will saves per roll and one-round applications per application.
The latter uses the initial buff duration (up to 6.01 seconds). A missing
denominator yields `null`. A successful save still applies the hex for one round.

`opening` groups first orders by either hex, direct damage, support
(Heroism or healing) or other, in that order of precedence.
A direct damage order here means Boneshaker or
Ear-Piercing Scream. The rush trigger always describes the teacher's
assessment of a visited state. For mid-fight events, `fall` gives the time
from confirmed unconsciousness to the first cure order for that fighter,
the first cure command acting on that target, the first positive healing
resolved by `RuleHealDamage` on that fighter (`heal_effect`), the first
decision observing recovery, and the first subsequent Evil Eye cast.
A touch spell can act before it delivers healing. Each delay has its own
sample count. A zero order delay means a response at the same decision.
Coverage splits cumulative time with the hex active at the knockout,
including the portions of effects spanning it. The denominator is total
game time in the corresponding window across clean decisive fights with
a confirmed knockout.

Each episode records resource deltas, acted commands, trigger onsets and
response choices. Response win rates condition on a choice and do not measure
its causal effect. The safety audit counts choices and affected fights over
all attempts, including harmful abilities aimed at unconscious allies. It uses
the slot's harmful ally or enemy effect, exempting cures of living party members.
Scripts still avoid Touch of Fatigue to keep their spell choices comparable.
The clone can select it. The summary counts choices and any combat-exit
errors. The offline library now defers disposal of an undelivered charge
through the game's combat-exit callback.

## Evil Eye encounters and behavior cloning

`Measure-EvilEye.ps1` runs `EvilEyeBenchmark` against one elite cultist on Core,
in real time. Choose `hasted` to study how two fighters exploit a short window
of lower AC. Choose `3v1` to test whether a second witch can keep one fighter
alive by lowering the elite's attack bonus. Each witch starts with zero finite
spell slots. Setup spends spontaneous slots and marks prepared slots unavailable
after each reset. The game still offers cantrips, hexes, items and basic attacks.

Run these commands from the repository root in PowerShell 7 on Windows with
the [offline inputs](../../docs/offline.md#inputs) and Python 3.11+. Each command
runs six policies on the same 20 consecutive seeds, starting at `-Seed`. Use a
fresh output directory for each run.

```powershell
./examples/training/Measure-EvilEye.ps1 -Encounter hasted -Seed 13001 -Episodes 20 `
    -Policies eye,banned,zap,attacks,zap-held,hex-only -SummaryOnly `
    -OutputDirectory artifacts/eye-hasted
./examples/training/Measure-EvilEye.ps1 -Encounter 3v1 -Seed 14001 -Episodes 20 `
    -NoDemonstrations -NoBuild -OutputDirectory artifacts/eye-3v1
```

`-Policies` selects a subset or adds optional policies. Omit it to use the
encounter defaults. The driver rejects duplicate or incompatible policies before
building. `-NoBuild` reuses the Release fixture from a previous build.
`-EnemyBaseAC`, `-EnemyBaseHP` and `-EnemyBaseStrength` override the elite's
base stats. Freeze these settings before evaluating fresh seeds.

### Two fighters and one witch (`hasted`, the default)

Both level-5 fighters start at Strength 26 with 12 rounds of Haste.
The extra attacks give the party a limited window to exploit the AC penalty.
The elite's larger HP pool makes small amounts of direct damage less effective.
Its base AC 30, HP 93, Strength 20 and Will 30 become AC 36, HP 104, Strength 22
and Will 32 with the preset's modifiers on game 2.7.0. The level-8 Ember preset
supplies the witch.

The four default policies use identical units and seeds. Both fighters use
basic attacks. For `eye` and `banned` the second fighter waits at the first decision.

| Policy | Witch decisions |
| --- | --- |
| `eye` | Apply the AC hex and queue a refresh near expiry. Cast Divine Zap when more than 6.5 seconds of the hex remain, both fighters are down or the elite has at most 2 HP. |
| `banned` | Keep the same opening and finishing conditions. Without a hex, the witch uses basic attacks until both fighters are down or the elite has at most 2 HP, then tries Divine Zap. |
| `zap` | Cast only Divine Zap when ready and legal. Wait otherwise. |
| `attacks` | Use only basic attacks. |

Optional policies include `zap-held` (Divine Zap with the same opening wait),
`hex-only` (the improved hex timing and opening without Divine Zap) and
`game-ai` (the preset brains choose abilities and items). The restrictions
apply to the script's commands. The game still resolves automatic reactions.
To reproduce the previous comparison, use `-Encounter original` and pass
`-Policies original-eye,no-eye,game-ai` when calling the script from PowerShell.
That encounter has unbuffed Strength 16 fighters and base enemy AC 25 and HP 19.
`original-eye` waits for the hex to expire and uses no cantrips. The legacy
`no-eye` name remains an alias for `attacks`.

### One fighter and two witches (`3v1`)

The level-5 fighter starts at Strength 26, AC 27 and 64 HP with 15 rounds of
Haste. Two different peasant blueprints gain eight witch levels, a light
crossbow and Evil Eye. Both have base AC 22, Intelligence 20 and Constitution 14.
Racial modifiers can vary with the seed. The elite starts with 18 rounds of
Haste and Fast Healing 2. Its base AC 27, HP 53, Strength 20, Will 30 and
Fortitude 20 become AC 34, HP 64, Strength 22, Will 32 and Fortitude 21.

At level 8 the AC and attack variants each impose a penalty of 4. The third
variant lowers all three saves by 4 and remains available to both witches.
A successful Will save shortens the hex to one round. On failure it lasts
three rounds plus the witch's Intelligence modifier. The witches queue a refresh
when the remaining time falls to the standard action cooldown plus 1.15 seconds.
They use Divine Zap during longer gaps (over 6.5 seconds) and when the fighter
falls. The fighter waits once at the opening of `full` and `ac`, then attacks.
In the other policies the fighter attacks immediately.

| Default policy | Witch A (`witch`) | Witch B (`guard`) |
| --- | --- | --- |
| `full` | Maintain the AC penalty | Maintain the attack penalty |
| `ac` | Maintain the AC penalty | Divine Zap |
| `atk` | Divine Zap | Maintain the attack penalty |
| `basic` | Basic attacks | Basic attacks |
| `zap` | Divine Zap | Divine Zap |
| `potlaugh` | Racial Hideous Laughter when available, otherwise Divine Zap | Same as A |

In `potlaugh` the fighter prioritizes a Cure Serious Wounds potion, then a
Cure Moderate Wounds potion, at 43 HP or less. This is the strongest of the
tested non-hex alternatives in calibration. Other tactics may perform better.
In this encounter the cantrip fallback order is Divine Zap, Acid Splash,
Ray of Frost, then a basic attack, subject to legal candidates.

### Observations and results

Each policy writes `*.episodes.jsonl`. Failed, truncated and dirty episodes stay
separate from victories and losses. The `3v1` summary also counts draws separately
and uses only decisive fights for its win rate. Scripted battles stop at 1,000
steps or 360 game seconds, checked at decision boundaries. The
summary includes Wilson 95% intervals, elapsed seconds / 6 as rounds, HP lost,
finite resources consumed and actual commands per witch. `mean_eye_casts` counts
all Evil Eye variants. `mean_eye_coverage` measures the AC hex and
`mean_attack_coverage` measures the attack hex. Each is the mean fraction of
game time the elite had that buff, from the game's buff-added/removed events.

`-NoDemonstrations` keeps the full observations. `-SummaryOnly` also omits paths
to other units and slot descriptions. Keep this mode fixed within a comparison
because path queries can drain the A* queue. Omit both switches to export
`eye` or `full` demonstrations from clean completed episodes, including losses.
Evaluating `bc` requires full observations. Keep all reports, demonstrations
and models local.

### Train and evaluate a clone

Train a small clone from one or more clean teacher demonstration files (requires
PyTorch and NumPy in the selected Python environment):

```powershell
./examples/training/Measure-EvilEye.ps1 -Encounter hasted -Policies eye `
    -Seed 5001 -Episodes 50 -OutputDirectory artifacts/eye
./examples/training/Measure-EvilEye.ps1 -Encounter 3v1 -Policies full `
    -Seed 32001 -Episodes 50 -NoBuild -OutputDirectory artifacts/dual
python examples/training/clone_teacher.py train `
    --data artifacts/eye/eye.demonstrations.jsonl artifacts/dual/full.demonstrations.jsonl `
    --output artifacts/clone/model.pt --epochs 18 --seed 482 --device cpu
python examples/training/clone_teacher.py serve --model artifacts/clone/model.pt
```

To repeat the dual-witch training mix, replace the first input above with
`teacher.demonstrations.jsonl` from `Measure-ScriptedTeacher.ps1 -Seed 2001 -Episodes 200`.
The trainer also accepts a single input, including demonstrations from
`-Encounter original`. The service can load earlier single-witch checkpoints.

While that loopback service runs, evaluate the clone in another terminal.
Choose `-Encounter hasted` to compare against `eye` or `-Encounter 3v1` for `full`.

```powershell
./examples/training/Measure-EvilEye.ps1 -Encounter 3v1 `
    -Policies bc -Episodes 20 -Seed 14001 -BcPort 18942
```

The model has a two-layer, width-48, four-head entity Transformer and a shared
candidate scoring MLP with ability embeddings. It trains by cross-entropy;
there is no value head, PPO, search or future-state input. It excludes switches
and arbitrary ground-point actions, counts skipped continuous demonstrations,
and rejects ambiguous candidate labels. Input seeds divisible by five form the
validation split; the remainder train. Use entirely new seeds for the final
closed-loop evaluation. The model report records the split, skipped examples,
validation accuracy, training duration and GPU memory. The saved model is the
last epoch. Training uses two CPU threads; `--device cuda` enables a small GPU
allocation when available. Serving uses CPU inference with one PyTorch thread.

The benchmark compares clone actions with the scripted teacher on the clone's
own visited states. This agreement includes waits, and is distinct from
validation accuracy on recorded demonstrations. Reports also count actual hex
use and coverage; high imitation accuracy alone does not establish win rate.
The model uses full enemy state, witch role and opening-step flags, the presence
and remaining duration of each assigned hex, and flags for AC and attack hex
candidates. Legal targets can include allies, so a clone may direct a harmful
ability at a teammate. These constructed encounters only test offline behavior.
The native AI's command schedule differs from the three-second scripted/clone
decision interval. Seed-matched battles do not force the same random draws once
policies take different actions.

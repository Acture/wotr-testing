# Changelog

## Unreleased

- Offline battles can resolve all three Aasimar nature summons in the
  mixed Evil Eye encounters (leopard, giant frogs and mites).
  The installation supplies the view and removal effect bundles. A snapshot
  alone lacks them. The game places and expires the summons, and reset
  removes any still present.
- Mixed Evil Eye battles now keep episodes where another attack kills
  the fighter in the frame of a scheduled hit. These falls record
  `fall.fatal` and count toward the recovery statistics.
- Offline battles reset the game mode factory on cleanup. A concentration
  check queued on the final frame could otherwise run on a disposed caster
  during the next battle's opening.
- Train one Evil Eye behavior clone across nine level-eight encounters with
  [the mixed training example](examples/training/README.md#mixed-evil-eye-training).
  It prepares daily spells, keeps potions available, exercises emergency
  decisions and reports paired outcomes, resource use and harmful ally targets.
  The teacher weighs current HP against remaining spells under pressure.
  Seeded mid-fight knockouts test rescue and returning to hex maintenance.
  Mixed encounters start on walkable ground with room for the elite.
  The two-fighter encounters use 200 base enemy HP on this layout.
  Each patient can have several pending cures. The teacher leaves them
  in place. The clone learns from teacher labels for every actor at each
  decision it reaches in clean training fights. Regenerate older partial
  DAgger annotations. The trainer also ranks waiting above
  harmful orders. All candidates remain selectable during play.
  Four openings vary enemy HP and opening damage independently. Reports
  separate response times, recovery, coverage, casts, successful Will saves
  and one-round applications.
  Mixed checkpoints with 51 or 57 entity features require fresh
  demonstrations and retraining. Single- and dual-witch weights still load.
- Offline battles keep an undelivered spellbook touch alive through combat-exit
  settlement. This fixes a null reference when leaving combat with Touch of
  Fatigue. Reports count deferred disposals under `held-touch-lifetime`.
- The Evil Eye benchmark now defaults to a tougher elite and two temporarily
  hasted fighters. It pairs the improved teacher with hex-banned, Divine Zap
  and basic attack controls. The original encounter and script remain available.
- Use `Measure-EvilEye.ps1 -Encounter 3v1` for one fighter and two witches
  maintaining separate AC and attack penalties. Compare six scripted policies
  with per-witch command counts and coverage for both hexes. Use
  `-NoDemonstrations` to keep full observations without exporting training data.
  The cloning example learns both roles and can load earlier checkpoints.
- Added optional `BattleEnvironmentOptions.IncludeUnitPaths` and
  `IncludeSlotDetails` for scripts that can omit those observations. Both
  default to true.

- Offline spell targeting reads the unit prefab's real GameObject layer, so a
  point-targeting spell clicked on a unit does not fail on `get_layer`. Explicit
  persistent cylinder and wall areas run with stand-in views and clean up on
  Reset; pits still require Unity and automatic aura initialization is not added.
- Battle unit hashes and Unity frame-cycle starts are deterministic across
  resets and processes, including the game's initiative tie-breaks. Existing
  unit hash values remain stable for the unit's lifetime.
- Added an observation-only scripted teacher and a local benchmark against
  native game AI, with JSONL demonstrations that exclude failed, truncated and
  dirty episodes. See `examples/training/README.md`.
- Added a depleted-spell-slot Evil Eye encounter, paired scripted and native-AI
  benchmarks, buff-duration coverage measurements, and a small entity Transformer
  for behavior cloning from teacher JSONL. The clone selects finite candidates;
  it does not generate arbitrary ground points or implement PPO.
- Benchmark resource accounting sums separate quick-slot items of the same type
  instead of retaining only the last item's charges.

- New `WotrAllowMissingInputs` build property for the offline targets: a test
  project that must build and run without the game reports the missing inputs as
  a warning instead of a build error, and leaves out the game references, the
  module initializer and the offline run.
- `dotnet test` at the repository root now runs every test scope in
  `WotR.Testing.slnx`: the game-independent fuzzing scope, the offgame scope
  and the in-game scope. The offgame scope runs the fuzz targets and the
  FsCheck properties on the game's own Unity Mono runtime; without a WotR
  installation it reports itself as skipped, so the run neither fails nor
  passes the scope silently. The in-game scope
  (`tests/WotR.Testing.InGame.Tests/`) covers the host protocol, the
  main-thread dispatcher, run planning and the client without the game (also
  on .NET Framework 4.8 on Windows); public CI runs it and the fuzzing scope
  from their explicit project paths, as the runners have no WotR installation
  and their SDK does not read `.slnx`.
- The offgame scope moved from `tests/fixtures/FuzzTests/` to
  `tests/WotR.Testing.Offline.Tests/`: it is a default scope now, not an opt-in
  fixture. A failed fuzz run leaves its report, with the seed and the minimized
  replay case, next to the run report.
- New `tests/headless_launch.py`: a muted, recoverable headless launch harness
  for in-game test runs (OSS-23). One command deploys the test assembly and its
  dependency mods into the game's `Mods` folder (quarantining every other mod
  for the run), mutes the game's audio settings, launches the game through
  Steam (`-applaunch`, so no launch options dialog appears) or directly, waits
  with a timeout, collects the JSON test report and restores everything it
  touched on success, failure, timeout and interruption. Pre-existing game
  processes are never managed; the run is refused while they exist unless
  `--allow-existing-game` is passed. The manifest records the game version, the
  test assembly hash and the launch mode. Verified offline with a fake process
  gateway; the first authorized live launch still has to confirm the mute
  entries, the launch-options behavior and the report contract.

- New `WotR.Testing.Sdk` template package and the `templates/WotR.Testing.Sdk/`
  template it carries: a .NET Framework 4.8 xUnit v2 test project with every
  dependency pinned as a `PackageReference` (`WotR.Testing`, the test SDK, xUnit
  v2 and Xunit.SkippableFact), the game path settings, the session fixture, the
  example tests and a GitHub Actions workflow. No dependency is downloaded,
  unzipped or copied by hand. The template is available as a copy from this
  repository and as a locally built package (`dotnet pack
  src/WotR.Testing.Sdk/WotR.Testing.Sdk.csproj`, then `dotnet new install` of
  the built `.nupkg` and `dotnet new wotr-test -n MyMod -o
  tests/MyMod.OfflineTests` with a plain, dot-free name); the package is not
  published to a public feed yet.
- The template's generated project imports an untracked `GamePath.props` next
  to itself, so the guide's local game path setup works without copying the
  setting into the project file; a command-line property still wins. The
  template's GitHub Actions workflow skips pull requests from forks, so a
  fork's code never runs on the game-owning self-hosted runner; maintainers
  test a fork contribution by pushing its commits to a branch of the mod's
  repository first.
- New [mod test SDK guide](docs/sdk.md): the supported game, Unity, Mono and
  UnityModManager versions (including the ones this repository does not know),
  the game path configuration, how to write synchronous and time-dependent
  assertions, how to skip paths that need the Unity engine, how to run the
  tests locally, how to connect GitHub Actions and how to read a failed run's
  report.
- The template package holds no game files, and the repository's package check
  fails the build if it ever does.
- The battle environment's conversation with a program outside the test process
  is `BattleEnvironmentProtocol`: a JSON request per line in, a JSON answer per
  line out. `BattleEnvironmentServer.Serve` speaks it over a local TCP port; a
  consumer that drives the battle in its own process speaks it without a socket.
- **Breaking:** the observation reports its paths as a list of records instead of
  a map of id to distance. Each path has its stable id, its source
  (`game:UnitMovementAgent.FindPath` for the game's, the scenario's own source
  otherwise), the unit it starts at, the unit it leads to, its waypoints, its
  destination, the distance and the cost the source gave with the unit of the
  distance, and why it cannot be chosen now. What the source gave none of stays
  null.
- **Breaking:** a step answers with the outcome as an object (`outcome`: the side
  that won, or null, and why the episode was decided) instead of a flat `winner`,
  and adds the reason an episode was cut off (`truncation`), the changes of the
  battle's key state (`effects`) and the meters each unit actually walked
  (`walked`). The observation answers with the outcome and the truncation too.
- The episode's record is available to the client (`record`) and can be replayed
  by the server (`replay`), which resets to the record's seed, takes its steps
  again and lists every difference. The record names the mod under test and its
  version besides the game and library versions.
- `-Harmony game` (the game's Harmony 2.0.4) applies the library's patches.
  `UnityEngine.Random.set_state_Injected` is patched with a by-ref `State`
  argument. Harmony 2.0.4 emits invalid IL (`call 0x00000001`) when a prefix
  takes a by-ref struct argument by value, which failed startup as
  `[INIT_FAILED] harmony`. Later Harmony copies accept either form.
- The battle environment's default outcome check reads the sides and the
  consciousness of the battle's units, without collecting the action bars of
  every controlled unit after each frame; a consumer's own
  `BattleEnvironmentOptions.Outcome` still gets the full observation.
- A controlled unit the player does not control (an enemy in self-play) reports
  its action bar slots as usable only while the game would give it the command:
  in turn-based combat on its own turn, and while the command can still act it.
  Before, a slot was reported usable whenever the unit had the resources, while
  the offered actions excluded it.
- Training examples: the features tell the weapon sets apart (the set a
  candidate switches to) and mark the auto-use ability a unit has chosen, so the
  policy can tell the states apart. The feature vector grew, so a policy saved
  before this cannot be loaded into a program of this version.
- Training examples: the PPO example's warm start registers the demonstrations'
  abilities and buffs in the text table before it encodes them, so the behavior
  cloning trains on the observations live play produces.
- Training examples: the PPO example's round budget finishes the rollout that
  reached it and trains it; the training stops after that update, so a budget
  reached within the first rollout still trains once and a larger budget does not
  lose its last rollout.
- Training examples: the PPO example discounts the bootstrap of a step that was
  cut off at the step limit by the combat rounds that step took, as its other
  transitions are discounted.
- New `WotR.Testing.InGame` package (included by `WotR.Testing`): xUnit v2 tests
  marked `[Trait("WotrMode", "ingame")]` (or `both`) run inside the running game on
  Unity's main thread through `InGameFixture.OnMainThread`, with frame waits,
  reverse-order cleanup (`Own`, `Defer`), `LoadSave`, `SpawnUnit`, `Blueprint<T>`
  and distinct `[ASSET_MISSING]`, `[SCENARIO_REQUIRED]` and `[CLEANUP_FAILED]`
  failures. Install the development host once with
  `dotnet build -t:InstallWotrInGameHost`; runs never install it. See
  [in-game testing](docs/ingame.md).
- One `dotnet test` plans offgame tests, offgame fuzz targets, in-game tests and
  in-game fuzz targets from the test assembly's metadata and by default runs every
  declared partition. `WotrTestMode` (`auto`, `offgame`, `ingame`) and
  `WotrTestKind` (`all`, `tests`, `fuzz`) only narrow it; contradictions, unknown
  values and empty selections fail with `[PLAN]` before anything runs. Projects
  without in-game cases or registrations run exactly as before. Each run writes
  `wotr-run.json` with the partitions run, excluded and run by VSTest's own adapter.
- In-game partitions start their own game by default, which loads in the
  background (focus handed back, never minimized) and is closed afterwards; when the
  game is already open, the run fails with `[game-running]` instead of using it.
  `WotrInGameConnection=attach` runs in the open game and `auto` attaches or starts.
  A changed test assembly, a different mod build, a busy host or a dirty session
  fail with their cause instead of starting another game.
- `[WotrFuzz]` registrations run from `dotnet test` in the environments they name;
  findings save a replay file, and `WotrFuzzSeed`/`WotrFuzzReplay` set the seed or
  replay a case exactly. Async fuzzing (`Fuzz.RunAsync`, `FuzzTargets`) supports
  targets whose calls wait for game frames.
- With .NET 10 and `"test": { "runner": "Microsoft.Testing.Platform" }` in
  `global.json`, `dotnet test` starts a WotR test application with `--mode`,
  `--tests`, `--fuzz`, `--fuzz-seed`, `--fuzz-replay`, `--list-tests`,
  `--treenode-filter` and `--report-trx`. Option mistakes appear as failed nodes
  with their message.
- The VSTest bootstrap works from folders whose path the SDK reports with the
  `\\?\` prefix.


## 0.1.0-preview.4 - 2026-11-18

- Offline `UnityEngine.Random` now uses one `System.Random` (startup seed 1) with
  `GameRandom.Init`, `Save`, `Restore` and `Record`. Integer results are
  `[min, max)`; float `Range` and `value` are `[min, max)`. This is not the Unity
  player's sequence. `Random.state` values are valid only in the same process.
- `ActionSampleRandom` is a separate stream and does not read or write the game
  RNG. `game.Fuzz` saves and restores the game RNG around each execution.
  `FuzzOptions.BeforeExecution` and `AfterExecution` run inside that pair.
  Argument generation still uses the fuzzer's own stream.
- `system-random-observe` counts `System.Random` constructors without replacing
  the game's own instances. `RuleScope` fails an operation when that operation
  logs an error the game caught. `environment.json` records `gameRandom`.
- ScriptableObjects mapped from `blueprint.assets` now read as alive under Unity's
  checks (`if (asset)`, `asset != null`), as loaded assets do; before, the game's code
  treated them as missing (for example an area's bounds). `Bounds` and `LayerMask`
  values in assets now keep their extents and masks (Unity serializes them as
  `m_Extent` and `m_Bits`). Their `Object.name` is the asset's name (boundary
  `asset-names`).
- Battle fixtures: `BattleScenario` describes units on each side by blueprint, with
  faction, class levels, base stats, equipment, facts, abilities, buffs, resources,
  positions, an optional main character and paths that already exist.
  `OfflineBattle.Start(scenario, seed)` applies each entry through the game's API
  and checks it; equipment the game refuses and errors logged while building fail
  the build. `Reset()` rebuilds the same initial state in the same process and
  compares game-wide state (EventBus and Rulebook subscriptions, entities, party
  inventory, main character, game time, game RNG and more) with the state before
  the build. A cleanup that leaves anything, or logs an error the game caught,
  marks the process dirty: it refuses further battles and the run fails. A battle
  never disposed fails the run as well. `environment.json` records `battles`.
- Battle game loop: with `BattleScenario.Area` set, a battle loads the area and its
  real navigation graph (read from the game's `.nav` bundle as `NavMeshManager`
  does) and runs part of the game's default mode on its units:
  `battle.RunUntilIdle(limit)` and `battle.Run(duration)` run the game's default
  mode as `Game.StartMode` starts it, with every controller except presentation
  (input, pause, camera, fog of war, effects, animation, UI windows, game over):
  the game's AI, initiative, abilities, projectiles, area effects, buffs and life
  and death among them. `BattleScenario.ControlledSides` names sides the game's AI
  never decides for, so their units act only on the commands given to them. Units walk A* paths with the
  game's own `UnitMovementAgent`, see and remember each other, join combat, and
  provoke attacks of opportunity when they leave an enemy's reach. Frames follow
  the game's time scales and fail when those pause the game. Units have a
  view stand-in without a model. Fog of war, animations, level colliders and sight
  blockers are not supported (see the known limits). A* takes the settings of the area's own `AstarPath`
  from its mechanics scene bundle, read on demand. Snapshots do not copy the scene
  bundles: `New-WotrSnapshot.ps1` writes the `AstarPath` settings of every mechanics
  scene to `navigation-settings.json` (with `src/WotR.Testing.Snapshot`, which needs
  the .NET SDK), and battles read them from there. Without either, A* keeps its class
  defaults and the report warns.
- `BattleEnvironment` runs a battle as a decision loop for an external decision
  maker such as a training program: `Reset(seed)`, `Observe()` (units, the game's
  paths to other units and every action the game allows), `Step(actions)` (the
  game's attack and move commands for units of controlled sides, then frames until
  the next decision point while the game's AI fights for the other sides),
  self-play by controlling every side, turn-based combat through the game's own
  turns and the player's input (`BattleScenario.TurnBased`, `BattleAction.EndTurn`),
  every entry of a unit's action bar (`BattleAction.UseAbility` for spells with their
  spontaneous conversions and metamagic, abilities and their variants, and usable
  items in quick slots; `BattleAction.Toggle` for toggles), moves to and abilities at
  points on the ground the decision maker gives (`MoveToAnyPoint`, `UseAbilityAtAnyPoint`,
  checked by the game), the turn-based smart cursor's variants and movement limits
  (`BattleAction.Attack(unit, target, variant)`, `Move(unit, path, limit)`) and
  delaying a turn (`BattleAction.Delay`), spell slots, item uses and toggles in the
  observation,
  configurable outcome and reward, a step
  limit, records per episode and `Replay(record)`. Errors during a step are
  environment failures with the episode and step, never outcomes; a turn-based
  surprise round in which the game's own code starts no turn fails the step at once
  with `TurnBasedStallException`.
- `BattleScenario.Companions` puts player-faction units into the player's party with the
  game's `Player.AddCompanion`; the player commands them as party members.
  `BattleScenario.StartTime` sets the game time at which the battle starts. New
  boundary `occlusion-clipping`. The training scenarios use both: their turn-based
  battles had ended in the surprise-round dead end in every episode, because battles
  start at game time zero and the second fighter was not in the party.
- A battle unit that stands up from prone, for example when a potion wakes it, no
  longer fails the step on the view's missing weapon models (new boundary
  `unit-get-up-visuals`); the get-up time the rules read is kept.
- Battles run ranged weapon attacks and rays, effects that buffs and actions spawn
  (for example a barbarian's rage) and the "crippled" notice of a player unit at
  death's door: projectile hit effects and `ContextActionSpawnFx` load prefabs from
  asset bundles a battle does not load, and are skipped (boundaries
  `unit-hit-effects`, `fx`); the notice goes to a bark player that shows nothing
  (new boundary `bark`). Summoned creatures (`ContextActionSpawnMonster`) are not
  supported yet.
- Battle units can wield enchanted weapons: the enchantment's glow
  (`ItemEnchantment.RespawnFx`, which loads a prefab from the asset bundles while
  the unit is built) is skipped under the `fx` boundary; the enchantment applies.
- `BattleUnitSpec.WithBrain` gives a unit another game brain as the game's
  `ChangeBrain` does, and `WithAutoUseAbility` chooses a party unit's auto-use
  ability with a right click on its action bar slot, as the player does. The game's
  AI acts for party units in real time while their AI is on (the default); in
  turn-based combat it never acts for units the player controls.
- `BattleUnitSpec.WithAI` switches a party unit's AI button as the player does
  (`UnitEntityData.IsAIEnabled`), after a turn-based battle switches to turn-based
  mode. The game keeps that setting separately for turn-based mode and, unmodded,
  never acts on it there; a mod that plays those turns with the game's AI is loaded
  like any other.
- Units whose blueprint body puts a second weapon into a hand slot the game refuses
  (a dretch's claws) build as in the game: `UnitBody.TryInsertItem` logs it and
  puts the item in the inventory; the log is a known game log for battle setup,
  counted in `battles.allowedSetupLogs`.
- Battle units of blueprints whose customization preset lists them (zombie lords,
  for example) spawn as one of its variations, as the game's `SpawnUnit` selects it:
  the variation's prefab, race and gender. Before, they kept the blueprint's own
  prefab, which for some is in no bundle. Blueprints their preset does not list keep
  their own prefab, as in the game.
- A position the game writes to a battle unit's view transform is read back until the
  unit's position changes, as in the game, where the two are separate values the
  game sets together. Before, the write was dropped: a turn-based unit snapped onto
  its path's end still read its position from before the snap, and could stop on a
  node an ally occupies ("TBM: Stop: stopping in a bad state (ally blocked)").
- `BattleScenario.Difficulty` chooses the game's difficulty level for a battle as a
  player chooses it in the options (the game fills in the level's preset), and
  `BattleScenario.LimitedAI` sets the limited-AI option; cleanup restores both and
  the baseline compares them. Battles without them keep the session's settings,
  the game's default preset Normal (enemy damage to the party ×0.8, weakened enemy
  stats). The training scenarios fight on Unfair (enemy damage ×2, strongly
  improved enemy stats, the AI's additional behaviours) without limited AI.
- Battle observations report the difficulty settings (`BattleObservation.Difficulty`,
  server field `difficulty`), `BattleEnvironment.Reset(seed, difficulty)` and the
  server's `reset` can switch the level between episodes, and episode records keep
  it for `Replay`. The PPO example takes the difficulty as input and mixes levels
  (`--difficulties`).
- Training examples: an episode cut off at the step limit now counts as lost with
  every own unit downed (`rewards.step_reward`); before, a hopeless battle paid more
  for being dragged out than for being fought.
- `BattleEnvironment.Step(actions, randomSeed)` restarts the game's random numbers
  from a seed before the step (server: `randomSeed`); the record keeps it and
  `Replay` repeats it. The examples' rollouts use it: a rollout rebuilds a state by
  replaying the episode, which reaches the episode's random state, so before this it
  rolled exactly the dice the episode's next step would, and the rollout planner and
  the on-policy distillation teacher chose with that knowledge. Rollouts now draw
  from fixed seeds per decision, shared by all candidates (`seeds.branch`). Training
  and held-out evaluation episodes use separate seeds (`seeds.train`,
  `seeds.evaluation`); the PPO example had evaluated on seeds it also trained on.
  Rollouts default to 8 per candidate.
- Training examples: `demos.py` collects demonstrations (the episodes on training
  seeds in the best tenth by return that won, from a random policy or the rollout
  planner) and `--warm` in `reinforce.py`, `opd.py` and `ppo.py` starts the policy
  from them by behavior cloning.
- `BattleEnvironmentServer` serves the battle environment to a training program in
  another process (one client on a local TCP port, JSON lines);
  `examples/training` has Python clients (REINFORCE, rollout planning, on-policy
  distillation, MaskablePPO through a Gymnasium interface).
- The battle environment's decision maker has the controls a character exposes to
  the player besides its commands, as switches (`BattleAction.IsSwitch`): the hold,
  stop and stealth keys of a party member (`Hold`, `Stop`, `Stealth`), the right click
  that chooses its auto-use ability (`AutoUse`), its weapon sets (`WeaponSet`) and the
  grip of the current set (`Grip`), next to the action bar's toggles. In combat a
  weapon set change takes the game's action for it, the move action or else the
  standard action, with the hands busy until the unit has one (new boundary
  `weapon-set-change`). Observations report them (`BattleUnitObservation.Controls`;
  server fields `autoUse`, `hold`, `stop`, `stealth`, `weaponSet`, `weaponSets`, and
  `switch` on candidates), and the key state has lines for them. The AI button is not
  offered: the decision maker takes the place of the game's AI for its units.
- Breaking: in real time a busy controlled unit now takes commands, which replace its
  running one as the player's click does (`BattleUnitObservation.Commandable`,
  `BattleObservation.Commandable`, server field `commandable`); before, only idle
  units were offered actions. `Wait` for a busy unit keeps its command. A step
  rejects two switches of one kind for a unit; in turn-based combat a waiting unit
  given nothing decides again after a frame instead of running into
  `TurnBasedStepLimit`. Episode records from earlier versions replay with the new key
  state lines as differences. The training examples decide for every unit that takes
  a command (`client.deciders`), treat every switch as going with the unit's command,
  and have more candidate and unit features; models saved by earlier versions do not
  load.
- Observations report a controlled unit's action bar with what each slot does, as the
  game's ability tooltip shows it (`BattleUnitObservation.Slots`,
  `BattleSlotObservation`; server field `slots`): blueprint, type, action, range,
  targets, effect on enemies and allies, area, spell level, school, descriptors,
  saving throw, spell resistance, DC, caster level, whether it provokes, uses, whether
  it is usable now and whether a toggle is on. The server also sends the slot's
  blueprint guid (`guid`), each unit's buff guids (`buffGuids`) and action cooldowns
  (`cooldown`). A new server request, `describe` with `guids`, answers each ability,
  toggle or buff blueprint's in-game name and description from the loaded
  localization pack.
- Training examples: a choice tells what its action bar slot does (the fields above)
  and which ability it is by its text: each blueprint's in-game name and description
  (`describe`) embedded once by a local sentence embedding model (`texts.py`,
  `sentence-transformers/all-MiniLM-L6-v2`), so an ability a model never trained on
  still lands next to the ones its text resembles. Unit features add action cooldowns
  and the text embeddings of their buffs. The text table is saved with a model
  (`*.texts.npz`, game-derived: keep it local) and nothing is sent anywhere. Before,
  every ability a unit used on a target looked the same to a policy, which could learn
  when to use an ability but not which one. A battle that ends with no side standing
  now ends the gym episode; before, `BattleEnv` stepped on and failed with an
  `IndexError`. Models saved by earlier versions do not load.
- Training examples: fixed dice (`BattleEnv(fixed_dice=True)`, `ppo.py --fixed-dice`)
  restart the game's random numbers at every battle step from a seed of the episode's
  seed and the step's number (`seeds.dice`), so episodes from one seed meet the same
  dice at the same step whatever was chosen before. New `grpo.py` trains by group
  relative policy optimization with fixed dice: a group of episodes per training seed,
  each episode's return against its group's as the advantage of its decisions, and the
  clipped policy gradient without a value network; its evaluation plays the baselines
  and the policy with fixed dice on the same held-out seeds. `--ports` runs the
  episodes in parallel, one worker process per server. `ppo.py` and `grpo.py` limit
  torch's threads (`--threads`, 2 by default); before, each process took one per core.
- Training examples: `BattleEnv` asks in two levels, what to do (waiting, attacking,
  one action bar slot, moving, delaying, a switch) and then, when that has several
  targets, on whom or where; choosing what to do is a step that takes no game time.
  Every choice is offered, and a level with more than `MAX_CHOICES` (64) raises.
  Before, a unit's candidates were one flat list of every action and target cut to
  the first 48 without a warning, which left out the last ones (moves first).
- Training examples: the PPO example discounts rewards per combat round instead of per
  decision (with many switches per decision, a policy had learned to pile them up to
  discount a coming loss away), takes a budget in combat rounds (`--rounds`), and its
  evaluation reports the random and attack-the-nearest baselines and the policy played
  greedily and sampled on the same seeds. A greedy evaluation alone had matched the
  baseline before any training: a nearly uniform policy's most probable candidate was
  an attack.
- Known game logs: a command that waits more than 5 seconds for hands busy with a
  weapon set change, and the game's own NullReferenceException in
  `UnitImpatienceController` after an offensive ability is interrupted before it acts,
  are allowed with their reasons and counted. An allowed exception also allows the
  "Exception occured!" header Owlcat's `LogChannel.Exception` logs before it.
- `BattleSlot.QuickSlot1` to `QuickSlot5` put usable items in a battle unit's quick
  slots. `BattleScenario.FrameLogAllowances` allows errors the game logs during
  battle frames that the scenario explains; the game's own known logs (a touch
  spell's duplicate EventBus subscription) are allowed with their reason and counted
  in `battles.allowedFrameLogs`.
- Battle units take their view's serialized fields from their real view prefab,
  read on demand from the game's `.unit` bundle as `Instantiate` does: corpulence
  (used by reach, engagement, attacks of opportunity, spacing and vision), the size
  override and the movement agent's acceleration, speeds and avoidance. New
  `BattleScenario.CorpulenceOverrideBySize` replaces only the corpulence of units
  of a size; `CorpulenceFallbackBySize` gives a corpulence used only when the
  inputs lack a unit's bundle. A unit whose bundle is missing and whose size has
  neither fails the build as environment-missing. The game's `AttachView` attaches
  the view, so fact, part and view-attached hooks run. A polymorph swaps the view
  for one of its own prefab and back, as the game's `Polymorph` does. The game's
  `EntityBoundsController` keeps the units' bound spheres, and its
  `GarbageEntityController` disposes items left without an owner. Units with doll
  data from character creation need a corpulence override or fallback.
- Snapshots now include `Bundles/locationlist.json` and the `.nav` bundles (about
  95 MB) for battle navigation; make a new snapshot to use battles with an area.
  Unit view prefabs (`.unit`, about 7.5 GB) are not copied; with a snapshot, set a
  corpulence override or fallback for each size a battle uses.
- New boundaries `navigation-graph`, `physics-scene`, `unit-view-stand-in`,
  `unit-weapon-visuals`, `unit-hit-effects`, `unit-death-visuals`, `unit-highlight`,
  `ability-cast-fx`, `fx`, `sound`, `camera`, `debug-draw`, `move-target-marker`,
  `game-mode`, `external-control`, `frame-clock`, `pathfinding-clock`, `projectile-view`, `asset-names`,
  `loading-process`, `main-thread-dispatcher`, `pointer`, `path-preview`,
  `selection-ui`, `cursor` and `input` for battles. With `pathfinding-clock`, a battle
  frame does all of A*'s path work instead of stopping at its limits on the
  computer's clock, so episodes do not depend on the machine's speed or load.
- New boundary `unity-math`: managed versions of Unity's native quaternion, matrix
  and vector math. Code that reached these functions failed as
  `unity-runtime-required` before and now runs, also outside battles; the results
  are the same computation, not an assumed scene. `Debug.DrawLine` is skipped
  everywhere, as a player build draws nothing. Physics queries, `Time.frameCount`
  and `Time.realtimeSinceStartup` are answered only while a battle runs its game
  loop; outside battles they still fail as `unity-runtime-required`.
- New boundary `profiling-counters`: Owlcat profiling counters no longer reach
  Unity's native `Time.frameCount`, so setting a unit's `Position` works offline.
- Documented why character-creation pregens such as `MC_Human_M_Cavalier_Base`
  have character level 0, Angel mythic levels and no starting gear equipped
  offline.

## 0.1.0-preview.3 - 2026-10-18

- New `WotR.Testing.Fuzzing` component: mod authors register an interface and an
  instance factory with `Fuzz.Check<IMyApi>(...)`; the library automatically
  generates method calls, argument values and stateful sequences. Failures are
  shrunk and saved for exact replay. Supports FsCheck generators and explicit
  codecs for custom argument types, inherited interfaces, overloads and Task
  methods; fresh targets are disposed after each sequence or shrink attempt.
- `WotrGameFixture.Fuzz<IMyApi>(...)` records results in `environment.json` and
  classifies unavailable Unity paths separately. All-unavailable runs fail.
  Fuzzing detects unexpected exceptions; gameplay invariants need assertions in
  the selected API or separate property tests. See [interface fuzzing](docs/fuzzing.md).
- `WotR.Testing` also includes FsCheck.Xunit 3.5.0 for author-written `[Property]`
  tests with generated inputs, custom generators, shrinking and seed replay.
- Mono installs the offline assembly resolver before SDK test discovery. This
  prevents an early game-typed field in a test adapter from caching an unresolved
  game assembly reference before the test assembly's module initializer runs.
  SDK and game method instructions remain unchanged; reports record the managed
  bootstrap's path and hash.

## 0.1.0-preview.2 - 2026-10-18

- `dotnet test` is the default entry point, including for NuGet-only consumers.
  The package automatically starts VSTest's ordinary testhost on the game's Unity
  Mono runtime and uses the project's existing adapter; discovery, Theory rows,
  filters, user runsettings, `--no-build` and standard loggers such as TRX work
  through VSTest. PowerShell is no longer required to run tests. Requires .NET SDK
  8 or later on Windows; verified with SDK 10.0.401 and xUnit v2.
- The local Mono VSTest host isolates its Json.NET assembly identity so it cannot
  replace the game's incompatible Json.NET. SDK method instructions and game
  method bodies are unchanged; both copies and host-file hashes are recorded in
  `environment.json.testHost`. No SDK cache or game files are packaged.
- `WotrRuntime=netfx` explicitly selects .NET Framework. `WotrTestTimeoutSeconds`
  (default 900) and `WotrMinimumPassed` (default 1) configure the run. Fresh reports
  are checked for the selected runtime, initialization errors, unexplained skips,
  zero passing tests and missing files. The existing PowerShell runner is retained
  for compatibility. Migration: replace script-path lookup and invocation with
  `dotnet test <project>`; replace `-Runtime netfx` with `-p:WotrRuntime=netfx`.

## 0.1.0-preview.1 - 2026-10-16

- Harmony copies: `-Harmony` (`WotrHarmony`, `WOTR_HARMONY`) chooses the
  `0Harmony.dll` a run loads: `umm` (default, as before), `game` (the game's own
  2.0.4), a file, or on the runner a `Lib.Harmony` NuGet version (`2.2.2`,
  `2.2.2/net35`). Mods and their libraries are compared with `-HarmonyReference`
  copies (default `game`); members a copy lacks are warned and listed in
  `environment.json` (`harmony`). A mod calling `CodeInstruction.LoadArgument`
  passed with UnityModManager's 2.3.6 but fails at `mod-load` with `-Harmony game`,
  as it does in such a game.
- The library's own patches work on Harmony 2.0.4: the Unity log boundary no longer
  uses `__args`, and rewritten internal calls end with an unreachable return. Runtime
  folders are rebuilt once.

- NuGet packages (first preview `0.1.0-preview.1`): `WotR.Testing`, a meta-package
  that references the components, and `WotR.Testing.Offline` with the library, its
  build targets (imported automatically, also through `WotR.Testing`), and in
  `tools/` the runner, the snapshot script and `wotr-mono-host.exe`;
  `WotrToolsDirectory` locates them. Built on a maintainer machine with
  `dotnet pack`; a package holding any file outside its allowlist is deleted. Git
  submodules keep working.

- `WotR.Testing.Offline` extracted from the AttributeFeats offline tests: real WotR
  2.7.0 assemblies, blueprint pack, settings and enGB localization; mods loaded
  through their `Info.json` entry method; classified results and `environment.json`
  reports. Available as preview NuGet packages or a Git submodule.
- Tests run on the game's own Unity Mono runtime by default (`-Runtime mono`,
  through `WotR.Testing.MonoHost` and the xUnit v2 console runner); `-Runtime netfx`
  keeps the .NET Framework mode. **Breaking:** projects that used another test
  framework must pass `-Runtime netfx`.
- Dependency mods (`WotrDependencyMod`), loaded in `Requirements`/`LoadAfter` order
  with version checks. `ModEntry` now has `Assembly`, started/active state and a
  per-run copy of the mod folder as `Path`, and is registered with UnityModManager.
- New `runtime-images` boundary: images a mod builds at run time are null.
- On .NET Framework, mod copies have `beforefieldinit` cleared so type initializers
  run in Mono's order; method bodies are unchanged. Projects that asserted the mod
  copy is byte-identical should compare method bodies with `IlComparison` instead.
- `Application` path boundaries return `/`-separated paths, as Unity does.
- Runner: `-MinimumPassed` (default 1; skipped tests do not count), arguments passed
  without quoting problems, old runtime and per-run folders cleaned up.
- `New-WotrSnapshot.ps1` refuses a destination that overlaps the installation and
  includes `MonoBleedingEdge` for the Mono runtime.
- DLC availability is a declared boundary (`dlc-availability`) chosen with `WotrDlc`
  (`all` by default, `none`, `local` or a list); the report shows which DLCs were
  asked about and which mod blueprints are DLC-gated. No store is contacted.
- UnityModManager log lines are captured as written (`umm-log`), written per source
  to `logs/` (gzip above 5 MB) and summarized in `environment.json`; the
  installation's `Log.txt` is never touched.
- Mods shipping different copies of one library no longer fail the run: the first
  copy in load order is used, with a warning that the game may use another copy. The runner
  warns when BlueprintCore is older than the latest release. Warnings never fail a
  run.
- Verification records moved from root `STATUS.md` to the optional private
  `notes/` submodule. Public builds and repository checks do not require it.
- NuGet release workflow: locally built packages are checked again and published
  through GitHub OIDC trusted publishing, without uploading game files or using
  a long-lived API key.

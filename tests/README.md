# Tests

`check_repository.py` checks required entries, public links, instruction aliases,
private-material boundaries and that no game files are tracked;
`test_check_repository.py` covers those rules. CI runs both.

## Test scopes

`WotR.Testing.slnx` lists the repository's test scopes, and `dotnet test` at the
repository root runs every scope it finds:

| Scope | Project | Needs |
|---|---|---|
| Fuzzing | `WotR.Testing.Fuzzing.Tests/` | nothing; .NET 8 |
| Offgame | `WotR.Testing.Offline.Tests/` | a WotR installation; the game's Unity Mono runtime |
| In-game | `WotR.Testing.InGame.Tests/` | nothing; .NET 8 (and .NET Framework 4.8 on Windows) |

The fuzzing scope covers automatic interface method discovery, generated call
sequences, custom argument generators, shrinking, exact replay, cleanup and
failure classification. The offgame scope runs the same fuzz targets and the
FsCheck properties on the game's own Unity Mono runtime, through the offline
harness. Without the game inputs the offgame scope reports itself as skipped:
the run neither fails nor passes silently. The in-game scope covers the
protocol, dispatcher, planning and client without the game; it does not show
that anything works inside the player.

```powershell
dotnet test
```

The offgame scope's dependencies follow the game inputs: the meta-project and
the offline library need them. Restore the scope again after the inputs
appear or disappear; a build without a restore then says so instead of failing
with missing types.

A failed fuzz run leaves its report, with the seed and the minimized replay
case, next to the run report in `artifacts/`.

`WotR.Testing.InGame.Tests/` tests the in-game infrastructure without the game:
message framing (partial reads, combined messages, invalid lengths, versions and
JSON, disconnects), session checks (sequence gaps and duplicates, missing final
events, unfinished tests, count mismatches, dirty cleanup), the main-thread
dispatcher driven by a simulated update loop (main-thread continuations,
next-frame semantics, wall-clock waits, the per-update budget, cancellation and
shutdown), the metadata scan of `fixtures/ScopeSamples/` (custom `Fact`
attributes, FsCheck properties, class and method traits, misspelled modes, fuzz
registrations), run planning and its conflicts, replay files, run manifests, report
JSON and the client handshake and idle timeout against a fake host. It runs on
.NET 8, and also on .NET Framework 4.8 on Windows, whose serializer implementation
the game's Mono shares. It does not show that anything works inside the player:

```powershell
dotnet test tests/WotR.Testing.InGame.Tests/WotR.Testing.InGame.Tests.csproj
```

## Repository checks

`test_dotnet_test.py` has opt-in CLI integration tests using the synthetic
`fixtures/MonoTests/` project and the locally installed game's Mono runtime. They
check discovery, Theory rows, filtering, runsettings, TRX, explicit netfx, host
dependency isolation, unchanged SDK method instructions, fresh reports,
initialization inputs, skips, crashes, timeouts and concurrent invocations. The
fixture contains no game rules or data. Public CI skips these tests because it
has no game installation.

On Windows with .NET SDK 8+, set the game path as for the library, then run:

```powershell
dotnet restore tests/fixtures/MonoTests/MonoTests.csproj
$env:WOTR_TEST_INTEGRATION = '1'
python -m unittest discover -s tests -p 'test_dotnet_test.py' -v
```

Diagnostics stay in ignored `artifacts/`; do not publish runtime or SDK caches.

`test_fuzzing.py` uses the offgame scope to check FsCheck.Xunit received through
the meta-project, plus the automatic interface fuzzer: native discovery,
generated samples, constrained generators, shrinking, replay, exhausted
preconditions, environment errors and native-only skips on Mono/netfx. Restore
that scope as well, then use the same opt-in flag:

```powershell
dotnet restore tests/WotR.Testing.Offline.Tests/WotR.Testing.Offline.Tests.csproj
$env:WOTR_TEST_INTEGRATION = '1'
python -m unittest discover -s tests -p 'test_*.py' -v
```

`test_rules.py` uses `fixtures/RuleTests/` and `fixtures/RuleMod/` to boot a
session and run real skill checks, saving throws, unarmed attacks and damage,
plus the game random boundary. Restore that fixture, then use the same opt-in
flag:

```powershell
dotnet restore tests/fixtures/RuleTests/WotR.Testing.RuleTests.csproj
$env:WOTR_TEST_INTEGRATION = '1'
python -m unittest discover -s tests -p 'test_rules.py' -v
```

`test_battles.py` uses `fixtures/BattleTests/` (with game-derived handlers in
`fixtures/BattleSupport/`) to build battles from vanilla blueprints on both
runtimes: verified equipment, class levels, factions, buffs and resources, real
attacks and damage, attack and move commands on a real navigation mesh (including
a detour around an obstacle), automatic combat join, action cooldowns, attacks of
opportunity, corpulence from view prefabs (with overrides, fallbacks, size changes
and polymorph view swaps), the game's time scales, repeated resets with one seed,
failures in the middle of an effect or a command, stat recalculation, paths and
the missing-main-character error. It checks that every fixture test ran and
passed. With `WOTR_TEST_SCENARIO=dirty-battle` it checks that a leaked
subscription makes the worker dirty and fails the run, and with
`WOTR_TEST_SCENARIO=undisposed-battle` that a battle never disposed does too.
Restore that fixture, then use the same opt-in flag:

```powershell
dotnet restore tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj
$env:WOTR_TEST_INTEGRATION = '1'
python -m unittest discover -s tests -p 'test_battles.py' -v
```

`test_ingame.py` uses `fixtures/InGameTests/` (offgame, in-game and `both` cases,
fuzz targets on both sides) for planned runs through VSTest and
Microsoft.Testing.Platform: offgame-only runs and their run reports, listing,
`[PLAN]` failures for contradictory or invalid selections, empty tree filters and
`attach` without a game. Restore that fixture too. With `WOTR_TEST_INGAME=1` it also
starts the installed game with the test host (install it once with
`-t:InstallWotrInGameHost`): a default run of every partition that closes the game
afterwards, while a second default run refuses that open game with
`[game-running]`, and a fuzz finding that is saved, fails on replay and passes once the
defect is gone. These skip when a game is already running.

```powershell
dotnet restore tests/fixtures/InGameTests/InGameTests.csproj
$env:WOTR_TEST_INTEGRATION = '1'
$env:WOTR_TEST_INGAME = '1'   # optional: starts and closes the game
python -m unittest discover -s tests -p 'test_ingame.py' -v
```

`fixtures/InGameScenarios/` holds in-game scenarios that need a local save (an icon
texture, a spawned unit's view, a prerequisite, deliberate failures). Run them by
hand with `dotnet test`; they load the save named in `wotr-test-scenario.json` beside
the built assembly, for example `{"save": "latest"}`.

`headless_launch.py` is the muted, recoverable harness for in-game test runs
(OSS-23): one command prepares the game installation, launches the game, waits
with a timeout, collects the report and restores everything it touched. It
deploys the test assembly and its dependency mods into the game's `Mods`
folder, quarantines every other mod for the run (a crashed run's quarantine is
restored by the next run), mutes the game's audio settings before launch, and
passes the report path to the game as `--wotr-headless-report=<path>` (also in
the `WOTR_HEADLESS_REPORT` environment variable). A run without a fresh report
fails. Pre-existing game processes are detected and never managed; by default
the run is refused while they exist. Cleanup restores the settings file and the
`Mods` folder byte for byte on success, failure, timeout and interruption, and
`wotr-headless-manifest.json` records the game version, the test assembly hash,
the launch mode and the managed processes. The game is launched through Steam
(`steam.exe -applaunch 2201390 ...`, which passes the arguments so no launch
options dialog appears) or directly with `--launch-mode direct`; Steam
re-launching the game is handled by tracking the process that appears after the
launch request, not the launcher. Example:

```powershell
python tests/headless_launch.py --game-dir "C:/Games/Pathfinder Second Adventure" `
    --test-assembly artifacts/MyMod.InGameTests.dll --mod artifacts/DepMod `
    --results-dir artifacts/headless --timeout 900
```

`--dry-run` prepares, prints the launch command and restores without starting
the game. `test_headless_launch.py` covers the harness offline with a fake
process gateway: argument and config resolution, launch command construction,
backup/restore, quarantine self-healing, muting, report collection, and cleanup
on success, failure, timeout and interruption. Launching the real game is not
covered: it needs the owner's authorization, and the mute entries, the
launch-options behavior and the report contract still have to be confirmed
against a live game.

Real game behavior is also verified through a consumer mod's offline tests (see
[CLAUDE.md](../CLAUDE.md)).

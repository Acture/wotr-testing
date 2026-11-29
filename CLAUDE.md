# wotr-testing development

Test tooling for Pathfinder: Wrath of the Righteous mods. Public repository,
AGPL-3.0. Read [README.md](README.md),
[docs/README.md](docs/README.md), [docs/offline.md](docs/offline.md) and
[docs/ingame.md](docs/ingame.md) before changing behavior. CLAUDE.md is the single real instruction file: `AGENTS.md` points
to it and `.github/copilot-instructions.md` points to `../CLAUDE.md`.

## Layout

- `src/WotR.Testing/`: `WotR.Testing` meta-package (no code; depends on the
  components). `src/WotR.Testing.Offline/`: offline library, its `build/*.targets`
  and README. `src/WotR.Testing.Sdk/`: the `WotR.Testing.Sdk` template package.
- `templates/WotR.Testing.Sdk/`: the SDK template for a mod's test project
  (pinned `PackageReference` dependencies, game path settings, session fixture,
  example tests, CI workflow); packed into `src/WotR.Testing.Sdk/`.
- `src/WotR.Testing.Fuzzing/`: game-independent automatic interface fuzzer;
  `tests/WotR.Testing.Fuzzing.Tests/` runs on .NET 8 without game inputs.
- `src/WotR.Testing.MonoHost/`: `wotr-mono-host`, starts the game's own Unity Mono
  runtime (the default test runtime) from the inputs.
  `src/WotR.Testing.VSTest/`, `src/WotR.Testing.VSTestBootstrap/` and
  `src/WotR.Testing.Build/` integrate it with `dotnet test`, isolate SDK host
  dependencies and validate reports. `src/WotR.Testing.Snapshot/` (`wotr-snapshot`)
  reads the A* settings of the mechanics scenes for `New-WotrSnapshot.ps1`. These
  tools contain no game files.
- In-game testing: `src/WotR.Testing.InGame/` (test API, host install target;
  packed by `src/WotR.Testing.InGame.Package/`), `src/WotR.Testing.InGame.Host/`
  (the UMM host mod), `src/WotR.Testing.InGame.Protocol/` (messages, framing,
  sessions, TCP client), `src/WotR.Testing.Runner*/` (run server and xUnit/fuzz
  bridges), `src/WotR.Testing.Client/` (planning, connection, partitions, reports),
  `src/WotR.Testing.TestAdapter/` (VSTest `.wotrtests` source) and
  `src/WotR.Testing.Platform/` (Microsoft.Testing.Platform application).
  `tests/WotR.Testing.InGame.Tests/` covers what needs no game.
- `scripts/`: `Invoke-WotrOfflineTests.ps1` (generic runner) and
  `New-WotrSnapshot.ps1` (game-file snapshot). Consumers call these paths through
  the submodule; moving them is a breaking change.
- `examples/training/`: Python training programs for the battle environment, which
  connect to `BattleEnvironmentServer` in a battle fixture test; no game files.
- `tests/`: the test scopes of this repository, the repository checks and the
  CLI integration fixtures.
  - `tests/WotR.Testing.Fuzzing.Tests/`: the fuzzing scope; .NET 8, no game
    inputs.
  - `tests/WotR.Testing.Offline.Tests/`: the offgame scope; the game's Unity
    Mono runtime. Without the game inputs it reports itself as skipped.
  - `tests/WotR.Testing.InGame.Tests/`: the in-game scope; protocol,
    dispatcher, planning and client, no game inputs (also net48 on Windows).
  - `tests/fixtures/`: small synthetic fixtures (`MonoTests/`, `InGameTests/`,
    `InGameScenarios/`, `ScopeSamples/`) for the CLI integration tests.
  `WotR.Testing.slnx` lists the scopes: `dotnet test` at the repository root runs
  every scope it finds. `tests/test_sdk_template.py` keeps the SDK template's
  pinned versions and the template package's allowlist in step with the
  repository. `tests/headless_launch.py` is the muted, recoverable headless
  game-launch harness for in-game test runs (OSS-23); checks never launch the
  game — its process/Steam edge is faked in `tests/test_headless_launch.py`.

- `docs/`: public documentation. `data/`: no datasets; game files never go there.
- `.github/`: CI, pull request template and CODEOWNERS.
- `notes/`: optional private notes submodule; public builds and checks must not
  require it.
- Build outputs go to ignored `artifacts/`. Keep the local `GamePath.props`
  (`WrathInstallDir`) at the root and untracked.

## Game files

- Never commit, package, upload or publish game DLLs, bundles, localization files
  or snapshots of them, including in issues, PRs, CI artifacts or test reports.
  `tests/check_repository.py` rejects tracked game files.
- Game assemblies are compile-time references only; the offline runtime folder is
  generated on the test machine.

## Offline testing rules

- Adapt only at the environment edge (Unity native calls, paths, logging,
  telemetry, graphics, audio, scene lookups, assets). Never replace game rules,
  bonuses, targeting, buff lifetimes or rulebook calculations with expected values.
- Register every adaptation in `Boundaries` with a hit count and document it in
  `docs/offline.md`. Remove boundaries that are no longer reached.
- Game method bodies in rewritten assemblies must stay unchanged; widened fields
  must not change the blueprint serializer's field set.
- Paths that reach Unity native code are `unity-runtime-required` (skipped), never
  passed. Zero tests, missing reports, timeouts and startup failures fail the run.
- Keep the runtime differences (.NET Framework vs Unity Mono, rewritten Unity
  copies) visible in documentation and reports.

## In-game testing rules

- Defaults run every partition the test assembly declares; selections only narrow
  it. Unmarked cases stay offgame. Contradictions and empty selections fail with
  `[PLAN]` before anything runs.
- The host never runs tests on its own, never installs or updates itself during a
  run, and refuses runs it cannot run faithfully (changed test assembly, different
  mod build, dirty session) with the cause. Never retry with substitutes.
- By default a run starts its own game and fails with `[game-running]` when one is
  open; only an explicit `attach` or `auto` runs in an open game. A game the run
  starts loads in the background (focus handed back, never minimized) and is closed
  afterwards; a game that was already running stays open.

## Verification

- Toolchain: Windows, .NET SDK, PowerShell 7. `dotnet build WotR.Testing.slnx`
  needs a WotR installation (`GamePath.props`).
- Repository checks (Python 3.11+ and uv; CI runs them on every push):
  ```powershell
  python tests/check_repository.py
  python -m unittest discover -s tests -p 'test_*.py'
  uvx ruff==0.16.10 check --config .ruff.toml tests examples
  uvx ruff==0.16.10 format --check --config .ruff.toml tests examples
  uvx ty==0.0.82 check tests
  ```
- Opt-in runner integration tests: restore `tests/fixtures/MonoTests/MonoTests.csproj`,
  and `tests/fixtures/InGameTests/InGameTests.csproj` for planned runs,
  set `WOTR_TEST_INTEGRATION=1`, then run the Python suite above. They need local
  game inputs and skip in public CI. `WOTR_TEST_INGAME=1` also starts and closes the
  installed game with the host (install it once with `-t:InstallWotrInGameHost`).
- Verify real game behavior by running a consumer mod's offline tests, such as
  AttributeFeats, against this branch packed under a local-only version. Only run its
  tests: point a temporary copy at the local package and leave the consumer's
  repository unchanged. Use a fresh, isolated NuGet package cache for each
  verification (point `NUGET_PACKAGES` or `globalPackagesFolder` at a clean empty
  directory) and restore the temporary copy with it before running its tests;
  otherwise NuGet may restore an earlier cached build and passing tests would not
  verify this branch. Check changes to mod loading with a mod that has a dependency
  mod (TabletopTweaks-Base with -Core). Do not claim untested behavior has passed.
- Run `dotnet test` at the repository root for the default scope: every scope in
  `WotR.Testing.slnx`. This is the full-scope entry point for Windows with a
  WotR installation; it needs a .NET SDK that reads `.slnx` (9.0.2xx+ / 10) and
  game inputs for the net48 projects. The fuzzing scope needs no game inputs;
  the offgame scope runs on the game's Unity Mono runtime and reports itself as
  skipped without the inputs; the in-game scope covers the protocol, dispatcher,
  planning and client without the game (also net48 on Windows) and does not show
  that anything works inside the player. Public CI runs the game-independent
  fuzzing and in-game scopes with explicit project paths (SDK 8.0.x, ubuntu, no
  game installation):
  `dotnet test tests/WotR.Testing.Fuzzing.Tests/WotR.Testing.Fuzzing.Tests.csproj`
  and
  `dotnet test tests/WotR.Testing.InGame.Tests/WotR.Testing.InGame.Tests.csproj`.
  Building the offline and in-game libraries still needs game files.
- Use CLI and code; do not use computer use. Do not launch the game for offline
  work; in-game work launches it only through the test runner.

## Changes

- Verified game version: 2.7.0.
- Write verified outcomes and their limits to `notes/STATUS.md` when the private
  notes submodule is available; user-visible changes,
  breaking changes and migration steps to `CHANGELOG.md`.
- Focused branches and concrete diffs. Do not add AI co-author lines. Obtain
  authorization for commits, pushes, PRs, history rewrites and branch deletion.

# wotr-testing

Test tooling for Pathfinder: Wrath of the Righteous mods.

| Component | Status |
|---|---|
| [`WotR.Testing.Offline`](src/WotR.Testing.Offline/README.md) | Runs UnityModManager mods against the real game assemblies, vanilla blueprint pack and settings on the game's own Unity Mono runtime (or .NET Framework), without starting the game or the Unity player |
| [`WotR.Testing.Fuzzing`](src/WotR.Testing.Fuzzing/README.md) | Automatically generates method calls and argument values for interfaces selected by a mod author, shrinks failures and replays saved cases |
| [`WotR.Testing.Sdk`](src/WotR.Testing.Sdk/README.md) | Template for a mod's test project: pinned `PackageReference` dependencies, the game path settings, the session fixture, the examples and a CI workflow |
| [`WotR.Testing.InGame`](src/WotR.Testing.InGame/README.md) | Runs xUnit tests and registered fuzz targets inside the running game, on Unity's main thread, from the same `dotnet test` |

The repository contains no game files. Game assemblies are referenced at compile
time from your own installation, and the offline runtime is prepared on the test
machine. Never commit, package or publish game files or snapshots of them.

Status: early. Verified with WotR 2.7.0, the
[AttributeFeats](https://github.com/Acture/attribute-feats) mod (BlueprintCore) and
TabletopTweaks-Base with TabletopTweaks-Core as a dependency mod. The NuGet package
is a preview and the API may change.

## Quick start

Create a .NET Framework 4.8 (or 4.8.1) xUnit v2 project, add the `WotR.Testing`
NuGet package (preview), set `WotrModAssembly` to your built mod and add a
`WotrDependencyMod` item for each mod it requires. `WotR.Testing` references the
components (`WotR.Testing.Offline`, which carries the build targets, test runner
and Mono host, and `WotR.Testing.Fuzzing`); the packages contain no game files.

```powershell
dotnet test tests/MyMod.OfflineTests/MyMod.OfflineTests.csproj
```

A mod author starts from the [SDK template](docs/sdk.md): a .NET Framework 4.8
xUnit v2 project with every dependency pinned as a `PackageReference`, the game
path settings, the session fixture, the examples and a CI workflow. Copy
[`templates/WotR.Testing.Sdk/`](templates/WotR.Testing.Sdk/README.md) from this
repository, or build the template package locally (`dotnet pack
src/WotR.Testing.Sdk/WotR.Testing.Sdk.csproj -o artifacts/packages`, then
`dotnet new install artifacts/packages/WotR.Testing.Sdk.0.1.0-preview.4.nupkg`;
the package is not on a public feed).

To follow unreleased changes, use this repository as a Git submodule instead: import
`external/wotr-testing/src/WotR.Testing.Offline/build/WotR.Testing.Offline.targets`,
reference `WotR.Testing.Offline.csproj` and use the same `dotnet test` command. See the
[library README](src/WotR.Testing.Offline/README.md) for complete projects and the
API, and [docs/offline.md](docs/offline.md) for how it works, every environment
adaptation and the known limits.

The tests run on the game's own Mono runtime by default. Standard `--list-tests`,
`--filter`, `--settings`, `--no-build` and `--logger trx` work through VSTest and the
test framework's adapter. `-p:WotrRuntime=netfx` uses .NET Framework instead, with the differences listed in
[docs/offline.md](docs/offline.md#runtimes).
The previous PowerShell runner remains available for existing consumers.

Mod authors can register an interface and factory to fuzz their API automatically:

```csharp
[Fact]
public void FuzzMyApi() => Fuzz.Check<IMyModApi>(() => new MyModApi());
```

`WotR.Testing.Fuzzing.Fuzz` discovers the selected interface's methods, generates
arguments and call sequences, shrinks failures and saves replayable cases. Use
`game.Fuzz<IMyModApi>(...)` to include the results in the offline environment
report, or register the factory with `[WotrFuzz]` so `dotnet test` runs it in the
environments it names. See [interface fuzzing](docs/fuzzing.md) for custom
generators and limits. The meta-package also includes FsCheck.Xunit for
author-written `[Property]` tests.

Cases marked `[Trait("WotrMode", "ingame")]` run inside the game through a small
development host mod; `dotnet test` starts its own game in the background (and
refuses to use one that is already open unless asked to), and by default runs
every offgame and in-game case and fuzz target the assembly declares.
`-p:WotrTestMode=offgame|ingame` and `-p:WotrTestKind=tests|fuzz` narrow the run.
Unmarked cases stay offgame, so existing projects are unchanged. See [in-game
testing](docs/ingame.md).

`OfflineBattle` builds both sides of a fight from real unit blueprints through the
game's API, runs them in an area with the game's own movement, vision, combat and
command controllers on the area's real navigation mesh, and resets it to the same
initial state, checking that the previous build left no game state behind.
`BattleEnvironment` runs such a battle as a reset, observe and step loop for an
external decision maker, in real time or in the game's own turn-based combat, for
the party against the game's AI or with every side controlled, and speaks it to
training programs in another process over a protocol of JSON lines
(`BattleEnvironmentProtocol`, [examples/training](examples/training/README.md)).
See [battles](docs/offline.md#battles) and the
[battle environment](docs/offline.md#battle-environment).
The [mixed Evil Eye example](examples/training/README.md#mixed-evil-eye-training)
collects demonstrations from four encounters, trains one policy on CPU and
compares its decisions in new battles with scripts on the same seeds.

## Building

Requires Windows, .NET SDK 8 or later and a WotR installation. Set `WrathInstallDir` with
`/p:WrathInstallDir=...`, the `WrathPath`/`WRATH_PATH` environment variable, or an
ignored `GamePath.props` at the repository root:

```xml
<Project>
  <PropertyGroup>
    <WrathInstallDir>C:/Games/Pathfinder Second Adventure</WrathInstallDir>
  </PropertyGroup>
</Project>
```

```powershell
dotnet build WotR.Testing.slnx
```

Outputs go to the ignored `artifacts/` directory. Public CI runs the independent
fuzzing library's tests and the game-free in-game infrastructure tests; building
the offline and in-game libraries needs game files.

## Tests

`dotnet test` at the repository root runs every test scope in
`WotR.Testing.slnx`: the game-independent fuzzing scope, the offgame scope,
which runs the fuzz targets and the FsCheck properties on the game's own Unity
Mono runtime, and the in-game scope, which covers the protocol, dispatcher,
planning and client without the game. The offgame scope reports itself as
skipped when no WotR installation is available, so the run neither fails nor
passes silently. See [tests/README.md](tests/README.md) for the scopes and the
opt-in CLI integration tests.

```powershell
dotnet test
```

## Repository layout

| Path | Owns |
| --- | --- |
| `src/` | Libraries and their MSBuild targets ([overview](src/README.md)) |
| `templates/` | The SDK template for a mod's test project ([WotR.Testing.Sdk](templates/WotR.Testing.Sdk/README.md)) |
| `scripts/` | Test runner and game-file snapshot scripts, called by consumers through the submodule |
| `tests/` | Test scopes, repository checks and synthetic fixtures for native runtime, FsCheck and in-game integration |
| `docs/` | Public documentation ([index](docs/README.md)) |
| `data/` | No datasets; game files never belong in this repository |
| `.github/` | CI, pull request template and CODEOWNERS |
| `notes/` | Optional private verification records; not required to build or test |
| [`CHANGELOG.md`](CHANGELOG.md) | User-visible changes |

Report bugs and request features in GitHub Issues; see [contributing](CONTRIBUTING.md)
and [security reporting](SECURITY.md). Development rules are in [CLAUDE.md](CLAUDE.md).

## Repository checks

CI runs these on every push and pull request; they need Python 3.11+ and uv, not
the game:

```powershell
python tests/check_repository.py
python -m unittest discover -s tests -p 'test_*.py'
uvx ruff==0.16.10 check --config .ruff.toml tests examples
uvx ruff==0.16.10 format --check --config .ruff.toml tests examples
uvx ty==0.0.82 check tests
```

They check required files, public links, instruction aliases and that no game files
or local game paths are tracked. They do not build or test the library.

## License

[GNU Affero General Public License v3.0](LICENSE), with an
[additional permission](LICENSE-EXCEPTION.md) to link and convey it together with
the proprietary game and Unity engine assemblies. The repository scaffolding
(checks, CI and contribution files) is adapted from Acture's open-source project
template, MIT License, Copyright (c) 2026 Acture.

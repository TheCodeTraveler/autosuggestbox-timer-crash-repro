# AutoSuggestBox timer crash repro

A .NET MAUI `SearchBar` on Windows can crash the app with an access violation (`0xC0000005`) in `Microsoft.UI.Xaml.dll` when it is released right after its text changed.
WinUI's `AutoSuggestBox` restarts a 150 ms timer on every text change; the suspected cause is that the timer is not stopped when the control is destroyed.

Status: **discovery run.** The expectations in `eng/expected.json` marked `observe` are not decided yet. Whether plain WinUI crashes without MAUI is answered by the `winui-*` scenarios; this README is rewritten from the CI results.

Upstream issue: _link added once filed_. Found while fixing [CommunityToolkit/Maui#3516](https://github.com/CommunityToolkit/Maui/pull/3516).
Gating CI run: _link added once the run is green_.

## Run it

Windows x64, the .NET SDK from `global.json`, and for the MAUI app `dotnet workload install maui-windows`.
One command builds the app, runs every scenario and compares the results with `eng/expected.json`:

```powershell
./eng/repro.ps1 -Job maui-11.0.20
```

Jobs are the keys of `eng/expected.json`, which also holds each job's project and build arguments. CI calls the same script (`-Stage Build`, `Run`, `Assert`).

Each scenario runs in its own process (`--scenario <name> --rounds <n> --results <dir>`) and writes `progress.log` (one flushed line per step, so a crash shows where it died), `result.json` and `process.json` (exit code and Windows crash event). Debugger frames of a crash dump are in `cdb.txt`.

### Package feeds

MAUI 11.0.20 and 11.0.30 packages require `Microsoft.Extensions.*` 11.0.1, which is not on nuget.org yet (newest is 11.0.0). Those jobs add the .NET `darc-pub-dotnet-dotnet-81e781b0` feed through `RestoreAdditionalProjectSources` (the first .NET feed in MAUI's own `NuGet.config` at the 11.0.20 build commit `4858add2c0fdb0fc6ccfff39ee2dfde40b61e78d`); the inflight job adds the `dotnet11` feed too. The feed is dropped once nuget.org lists 11.0.1.

### Versions

Runner image `windows-2025-vs2026` 20261129.326.1, .NET SDK 11.0.100, MAUI workload set 11.0.100.1, Windows App SDK 2.5.1 (WinUI component 2.3.9) and 2.7.0. The MAUI package versions and their build commits are in the job table and in each job's `versions.txt` artifact.

## What each CI job proves

Every job builds one app against exact versions and runs the scenarios in `eng/expected.json`. A job is green only when every scenario matches its expectation.

| Job | App | Versions |
|---|---|---|
| `maui 11.0.10 (WinAppSDK 2.5.1)` | MAUI SearchBar | MAUI 11.0.10, the version CommunityToolkit.Maui pins |
| `maui 11.0.20 (WinAppSDK 2.5.1)` | MAUI SearchBar | MAUI 11.0.20, latest release; its SearchBar code equals `main` |
| `maui 11.0.30-ci.inflight.26601.19 (WinAppSDK 2.5.1)` | MAUI SearchBar | newest public MAUI build (dnceng `dotnet11` feed) |
| `maui 11.0.20 (WinAppSDK 2.7.0)` | MAUI SearchBar | latest stable Windows App SDK |
| `winui (WinAppSDK 2.5.1)` | plain WinUI 3, no MAUI | the WinUI version MAUI ships |
| `winui (WinAppSDK 2.7.0)` | plain WinUI 3, no MAUI | latest stable Windows App SDK |

Scenarios:

| Scenario | What it does | Role |
|---|---|---|
| `maui-bug` | Set `Text` after `Loaded`, release the control the moment the timer starts | The bug |
| `maui-text-at-construction`, `maui-page-pop` | `Text` set at construction; page popped (MAUI disconnects handlers) | Real-app paths |
| `maui-await-textchanged`, `maui-delay` | Wait for the timer's `TextChanged` (or 450 ms) before release | Control: no crash |
| `maui-fix-keepalive` | A `SearchBarHandler` subclass keeps the platform view alive for 300 ms | Fix from user code |
| `maui-template-count` | Counts how often WinUI re-applied the template (new template root, `Template` property changes) | Diagnosis |
| `winui-*` | The same triggers on a plain `AutoSuggestBox`, plus an approximate replay of MAUI's platform calls (`winui-maui-replay`) and per-call template re-application counts | Is it WinUI alone? |

Vacuity guards: a crash expectation fails if every round released 120 ms or more after the timer started. A clean expectation fails unless at least 90% of the controls were collected.

## Root cause and fix

See the upstream issue. Suspected cause, to be confirmed by the results: `AutoSuggestBox::~AutoSuggestBox` never stops the 150 ms `DispatcherTimer` or detaches its `Tick` handler, so a tick after destruction runs `OnTextChangedEventTimerTick` on freed state.

## License

MIT

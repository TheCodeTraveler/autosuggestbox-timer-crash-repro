# AutoSuggestBox timer crash repro

A .NET MAUI `SearchBar` on Windows can crash the app with an access violation (`0xC0000005`) in `Microsoft.UI.Xaml.dll`.
It is shown when a `SearchBar` is hosted in its own `Window` that is then closed, and the `SearchBar` is disconnected and collected about 130-180 ms after WinUI's 150 ms `AutoSuggestBox` text-changed timer started (`maui-bug`).
The cause is **unconfirmed**: the leading suspect is a teardown that overlaps the timer tick.

Status: **round 3, results pending.** The gating workflow (`repro.yml`) holds expectations that earlier runs observed; the discovery workflow (`discovery.yml`) holds open questions and is red by design. This README is rewritten from the CI results.

Upstream issue: _link added once filed_. Found while fixing [CommunityToolkit/Maui#3516](https://github.com/CommunityToolkit/Maui/pull/3516).
Gating CI run: _link added once the run is green_.

## What does not crash

Run 47978133782 (round 2) released the control 2-38 ms after its timer started, 2,100 rounds in all, with 0 crashes, on `Microsoft.UI.Xaml.dll` 3.2.3.2609 (Windows App SDK 2.5.1) and 3.3.0.0 (2.7.0).
So an early release alone does not crash, and neither does a plain `AutoSuggestBox` hosted that way.
The scenarios that crashed in the toolkit's device tests open a new `Window` per round and tear it down on a slower timeline; `maui-bug` replays that timeline, and `winui-window*` runs it without MAUI.
`maui-release-at-timer-start` keeps the round-2 trigger as a documented negative result.

## Run it

Windows x64, the .NET SDK from `global.json`, and for the MAUI app `dotnet workload install maui-windows`.
One command builds the app, runs every scenario and compares the results with `eng/expected.json`:

```powershell
./eng/repro.ps1 -Job maui-11.0.20
./eng/repro.ps1 -Job winui-2.5.1 -ExpectedFile eng/discovery.json
```

Jobs are the keys of `eng/expected.json`, which also holds each job's project and build arguments. CI calls the same script (`-Stage Build`, `Run`, `Assert`).

Each scenario runs in its own process (`--scenario <name> --rounds <n> --results <dir>`) and writes `progress.log` (one flushed line per step, so a crash shows where it died), `result.json` and `process.json` (exit code and Windows crash event). Debugger frames of a crash dump are in `cdb.txt`.

### Package feeds

MAUI 11.0.20 and 11.0.30 packages require `Microsoft.Extensions.*` 11.0.1, which is not on nuget.org yet (newest is 11.0.0). Those jobs add the .NET `darc-pub-dotnet-dotnet-81e781b0` feed through `RestoreAdditionalProjectSources` (the first .NET feed in MAUI's own `NuGet.config` at the 11.0.20 build commit `4858add2c0fdb0fc6ccfff39ee2dfde40b61e78d`); the inflight job adds the `dotnet11` feed too. The feed is dropped once nuget.org lists 11.0.1.

### Versions

Runner image `windows-2025-vs2026` 20261129.326.1, .NET SDK 11.0.100, MAUI workload set 11.0.100.1 (pinned in both workflows), Windows App SDK 2.5.1 (WinUI component 2.3.9) and 2.7.0. The MAUI package versions and their build commits are in the job table and in each job's `versions.txt` artifact.

## What each CI job proves

`repro.yml` (gating) builds one app per job against exact versions and is green only when every scenario matches `eng/expected.json`.
`discovery.yml` runs the open questions from `eng/discovery.json`. Every entry is `observe`, so it stays red by design and is never linked as proof.

| Job | App | Versions |
|---|---|---|
| `maui 11.0.10 (WinAppSDK 2.5.1)` | MAUI SearchBar | MAUI 11.0.10, the version CommunityToolkit.Maui pins |
| `maui 11.0.20 (WinAppSDK 2.5.1)` | MAUI SearchBar | MAUI 11.0.20, latest release; its SearchBar code equals `main` |
| `maui 11.0.30-ci.inflight.26601.19 (WinAppSDK 2.5.1)` | MAUI SearchBar | newest public MAUI build (dnceng `dotnet11` feed) |
| `maui 11.0.20 (WinAppSDK 2.7.0)` | MAUI SearchBar | latest stable Windows App SDK |
| `winui (WinAppSDK 2.5.1)` | plain WinUI 3, no MAUI | the WinUI version MAUI ships |
| `winui (WinAppSDK 2.7.0)` | plain WinUI 3, no MAUI | latest stable Windows App SDK |

Scenarios (a window scenario logs times since the control's `Loaded`; the others since the timer start):

| Scenario | What it does | Role |
|---|---|---|
| `maui-bug` | A parentless `SearchBar` (`Text` set) in a new `Window` per round; 50 ms after `Loaded`, close the `Window`, then disconnect the handler and collect | The bug |
| `maui-window-delay`, `maui-window-await-textchanged` | The same, after waiting 450 ms or for `TextChanged` | Control: no crash |
| `maui-window-fix-keepalive` | A `SearchBarHandler` subclass keeps the platform view alive for 300 ms | Fix from user code |
| `maui-release-at-timer-start` | Round 2's trigger: release in a long-lived page the moment the timer starts | Negative result |
| `maui-window-kept-open`, `maui-window-template-count` | One `Window` that is never closed; template re-application counts | Bisection |
| `maui-release-sweep`, `maui-page-pop-sweep` | Release 110-170 ms after the timer start in a long-lived page | Is teardown at the tick enough? |
| `winui-window*`, `winui-release-sweep` | The same timelines on a plain `AutoSuggestBox`, optionally with an approximate replay of MAUI's platform calls | Is it WinUI alone? |
| other `winui-*` | Round-2 triggers on a plain `AutoSuggestBox` | Negative results |

Vacuity guards: a crash expectation fails unless some round released no later than the scenario's `maxReleaseMs` (default 120 ms) after its start point. A clean expectation fails unless at least 90% of the controls were collected.

## Root cause and fix

Unconfirmed; see the upstream issue once it exists. The README is rewritten after round 3 with results and links.

## License

MIT

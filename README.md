# AutoSuggestBox timer crash repro

> **Work in progress: this repro does NOT reproduce the crash yet.**
> Do not treat any job here as proof of a bug. The `maui-bug` scenario has never crashed (0 of 600 rounds).

## The problem being chased

A .NET MAUI `SearchBar` on Windows crashed the **CommunityToolkit.Maui device tests** with an access violation (`0xC0000005`) in `Microsoft.UI.Xaml.dll`:
`DirectUI::AutoSuggestBox::OnTextChangedEventTimerTick` reads a null member on the UI thread.
That crash is proven only in the toolkit's CI harness. Hand-off issue: https://github.com/CommunityToolkit/Maui/issues/3520.
Found while fixing [CommunityToolkit/Maui#3516](https://github.com/CommunityToolkit/Maui/pull/3516).
Prior art: [microsoft/microsoft-ui-reactor#1302](https://github.com/microsoft/microsoft-ui-reactor/pull/1302) hit the same timer tick (as a 0xC000027B fail-fast) and has a deterministic GC recipe that this repro has not tried yet.

The cause is **unknown**. The leading suspect is a `SearchBar` released right around WinUI's 150 ms text-changed timer, but this repro has not shown that this is enough.

## What this repo tries

A MAUI app and a plain WinUI 3 app (no MAUI) host an `AutoSuggestBox` / `SearchBar`, release it at different moments around the timer, force a GC, and watch for a crash.
Hosting tries to follow the toolkit's: a new `Window` per round, closed, then the handler disconnected and collected.

## Results so far: no crash

- **Round 2**, run 47978133782: 2,700 early-release rounds, 0 crashes. The control was released 0.4-29 ms after its timer started. Plain WinUI clean too.
- **Round 3**, gating run 47981711306 and discovery run 47981711314: window-per-round hosting. `maui-bug` 0 of 600 rounds on MAUI 11.0.10, 11.0.20, 11.0.30-ci.inflight.26601.19 and 11.0.20 on Windows App SDK 2.7.0. Release sweeps 110-184 ms after the timer start, a page-pop sweep, a kept-open window and every plain-WinUI scenario: 0 crashes.
- The template is applied once (one root, one template change at every checkpoint), so the "handler attached twice" path has no support in this hosting (it never arranges the control off-tree).
- Same `Microsoft.UI.Xaml.dll` builds as the crashing toolkit runs: 3.2.3.x (Windows App SDK 2.5.1) and 3.3.0.0 (2.7.0).

So an early release alone does not crash, and neither does a plain `AutoSuggestBox` in this hosting. The toolkit harness crashes where this repro does not.

## What remains: toolkit steps not replayed yet

In the toolkit's device tests a `SearchBar` without any toolkit code crashed 4 of 4 Windows jobs ([CTM run 47946814182](https://github.com/TheCodeTraveler/CTM/actions/runs/47946814182)). Differences this repro does not replay, most likely first:

1. The GC recipe from microsoft/microsoft-ui-reactor#1302: box out of the tree, references dropped, GC / UI tick / GC / UI tick / GC before the timer tick, with a managed `TextChanged` handler. CTM's `WaitForGCAsync` loops similarly; the repro collects once.
1. `view.ToHandler(MauiContext)` + `InitializeViewHandler`, which arranges the **parentless** control (`view.Arrange(new Rect(0, 0, 200, -1))`, then `PlatformArrange(view.Frame)`) before it enters the window. WinUI may apply the template off-tree there.
1. Rounds driven from the test runner thread with dispatch to the UI thread (the repro runs everything on the UI thread).
1. Back-to-back rounds with one 500 ms wait at the end (the repro waits after every round).
1. The toolkit's `WaitForGCAsync` (collect on a new thread, return as soon as the references are dead; the repro adds a 50 ms delay).

Next step: add these to `maui-bug` (and an off-tree-arrange scenario on plain WinUI), one Windows job at a time, until the bug job crashes. Only then file upstream.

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

## What each CI job does

`repro.yml` (gating) builds one app per job against exact versions and is meant to be green only when every scenario matches `eng/expected.json`. **Today the four MAUI jobs are red** because `maui-bug` does not crash.
`discovery.yml` runs the open questions from `eng/discovery.json`. Every entry is `observe`, so it stays red by design and is never proof.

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
| `maui-bug` | A parentless `SearchBar` (`Text` set) in a new `Window` per round; 50 ms after `Loaded`, close the `Window`, then disconnect the handler and collect | The intended bug trigger. **Does not crash.** |
| `maui-window-delay`, `maui-window-await-textchanged` | The same, after waiting 450 ms or for `TextChanged` | Control: no crash |
| `maui-window-fix-keepalive` | A `SearchBarHandler` subclass keeps the platform view alive for 300 ms | Fix from user code |
| `maui-release-at-timer-start` | Round 2's trigger: release in a long-lived page the moment the timer starts | Negative result |
| `maui-window-kept-open`, `maui-window-template-count` | One `Window` that is never closed; template re-application counts | Bisection |
| `maui-release-sweep`, `maui-page-pop-sweep` | Release aimed at 110-170 ms after the timer start (measured 113-182 ms; page pop 118-199 ms) in a long-lived page | Is teardown at the tick enough? |
| `winui-window*`, `winui-release-sweep` | The same timelines on a plain `AutoSuggestBox`, optionally with an approximate replay of MAUI's platform calls | Is it WinUI alone? |
| other `winui-*` | Round-2 triggers on a plain `AutoSuggestBox` | Negative results |

Vacuity guards (known weak spots): a crash expectation fails unless some round released no later than the scenario's `maxReleaseMs` after its start point. For window scenarios that limit is measured from `Loaded`, so it is weak. A clean expectation fails unless at least 90% of the controls were collected.
Note: the "crash" and "fix" rows prove nothing while `maui-bug` does not crash, because the controls and fix are clean in a hosting that never crashes.

## Root cause and fix

Unknown. See https://github.com/CommunityToolkit/Maui/issues/3520 for the crash dump analysis and the WinUI source notes.

## License

MIT

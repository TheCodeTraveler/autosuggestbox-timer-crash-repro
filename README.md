# AutoSuggestBox timer crash repro

A WinUI `AutoSuggestBox` (the platform view of a .NET MAUI `SearchBar`) restarts a 150 ms timer on every text change and never stops it when the control is destroyed.
If the control is released inside that 150 ms window, the pending tick calls into the dead control and the app dies with an access violation (`0xC0000005`) in `Microsoft.UI.Xaml.dll`.

Upstream issue: _link added once filed_. Found while fixing [CommunityToolkit/Maui#3516](https://github.com/CommunityToolkit/Maui/pull/3516).

## Run it

Windows x64, the .NET SDK from `global.json`, and for the MAUI app `dotnet workload install maui-windows`.

```powershell
dotnet build src/MauiSearchBarRepro/MauiSearchBarRepro.csproj -c Release -o artifacts/app -p:ReproMauiVersion=11.0.20
./eng/run-job.ps1 -Job maui-11.0.20
./eng/assert-results.ps1 -Job maui-11.0.20
```

Each scenario runs in its own process (`--scenario <name> --rounds <n> --results <dir>`) and writes `progress.log` (one flushed line per step, so a crash shows where it died), `result.json` and `process.json` (exit code, Windows crash event, dump frames).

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
| `maui-template-count` | Counts `OnApplyTemplate` calls | Diagnosis |
| `winui-*` | The same triggers on a plain `AutoSuggestBox`, plus a replay of MAUI's platform calls (`winui-maui-replay`) and per-call template counts | Is it WinUI alone? |

Vacuity guards: a crash expectation fails if every round released 120 ms or more after the timer started. A clean expectation fails unless at least 90% of the controls were collected.

## Root cause and fix

See the upstream issue. In short: `AutoSuggestBox::~AutoSuggestBox` never stops the 150 ms `DispatcherTimer` or detaches its `Tick` handler, so a tick after destruction runs `OnTextChangedEventTimerTick` on freed state.

## License

MIT

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinUIAutoSuggestBoxRepro;

sealed class Harness
{
	static readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	readonly string progressPath;
	readonly string resultPath;
	readonly List<double> msTimerStartToRelease = [];
	readonly List<double> msTimerStartToGcEnd = [];
	readonly List<TemplateApplication> templateApplications = [];
	readonly List<WeakReference> trackedPlatformViews = [];

	Harness(string scenario, int rounds, string resultsDirectory)
	{
		Scenario = scenario;
		Rounds = rounds;
		Directory.CreateDirectory(resultsDirectory);
		progressPath = Path.Combine(resultsDirectory, "progress.log");
		resultPath = Path.Combine(resultsDirectory, "result.json");
	}

	public string Scenario { get; }
	public int Rounds { get; }
	public int RoundsCompleted { get; set; }
	public int CollectedInRound { get; set; }
	public int TextChangedSeenBeforeRelease { get; set; }
	public int TemplateRootChanged { get; set; }

	public static string ReadArgument(string name, string fallback)
	{
		var arguments = Environment.GetCommandLineArgs();
		var index = Array.IndexOf(arguments, name);
		return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : fallback;
	}

	public static Harness FromCommandLine() => new(
		ReadArgument("--scenario", string.Empty),
		int.Parse(ReadArgument("--rounds", "50"), CultureInfo.InvariantCulture),
		Path.GetFullPath(ReadArgument("--results", "results")));

	// Flushed per line (File.AppendAllText) so that a crash leaves the exact step where the process died.
	public void Log(string line) =>
		File.AppendAllText(progressPath, $"{line}{Environment.NewLine}");

	public void RecordTemplateCount(int round, string checkpoint, TemplateTracker? tracker)
	{
		tracker?.Sample();
		var roots = tracker?.TemplateRootsSeen ?? -1;
		var templateChanges = tracker?.TemplateChanges ?? -1;
		templateApplications.Add(new TemplateApplication($"round {round}: {checkpoint}", roots, templateChanges));
		Log($"round {round} template-count {checkpoint} roots={roots.ToString(CultureInfo.InvariantCulture)} templateChanges={templateChanges.ToString(CultureInfo.InvariantCulture)}");
	}

	public void RecordTimerStartToRelease(long timerStart, long releasedAt) =>
		msTimerStartToRelease.Add(Stopwatch.GetElapsedTime(timerStart, releasedAt).TotalMilliseconds);

	public void RecordTimerStartToGcEnd(long timerStart, long gcEnd) =>
		msTimerStartToGcEnd.Add(Stopwatch.GetElapsedTime(timerStart, gcEnd).TotalMilliseconds);

	public void TrackPlatformView(WeakReference platformView) => trackedPlatformViews.Add(platformView);

	public static string Milliseconds(long from, long to) =>
		Stopwatch.GetElapsedTime(from, to).TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);

	public async Task FinishAsync(IReadOnlyDictionary<string, string> appVersions)
	{
		// The UI thread must stay free: a tick that is still pending when the last round ends can only fire (and crash) if it can run.
		await Task.Delay(500);
		await CollectAsync();
		var collectedByEnd = trackedPlatformViews.Count(static reference => !reference.IsAlive);

		var versions = new Dictionary<string, string>(appVersions)
		{
			["dotnetRuntime"] = RuntimeInformation.FrameworkDescription,
			["osVersion"] = Environment.OSVersion.VersionString,
		};
		AddLoadedModuleVersions(versions);

		var result = new RunResult(
			Scenario, Rounds, RoundsCompleted, CollectedInRound, collectedByEnd, TextChangedSeenBeforeRelease, TemplateRootChanged,
			msTimerStartToRelease, msTimerStartToGcEnd, templateApplications, versions, null);
		File.WriteAllText(resultPath, JsonSerializer.Serialize(result, jsonOptions));
		Log("finished");
	}

	public void Fail(Exception exception)
	{
		var result = new RunResult(
			Scenario, Rounds, RoundsCompleted, CollectedInRound, 0, TextChangedSeenBeforeRelease, TemplateRootChanged,
			msTimerStartToRelease, msTimerStartToGcEnd, templateApplications, new Dictionary<string, string>(), exception.ToString());
		File.WriteAllText(resultPath, JsonSerializer.Serialize(result, jsonOptions));
		Log($"error {exception.GetType().Name}: {exception.Message}");
	}

	// Finalizers run on their own thread, so the UI thread is free to dispatch a pending timer tick during the GC.
	public static Task CollectAsync() =>
		Task.Run(static () =>
		{
			for (var pass = 0; pass < 3; pass++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
		});

	static void AddLoadedModuleVersions(Dictionary<string, string> versions)
	{
		foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
		{
			if (string.Equals(module.ModuleName, "Microsoft.UI.Xaml.dll", StringComparison.OrdinalIgnoreCase))
			{
				versions["microsoftUiXamlFileVersion"] = module.FileVersionInfo.FileVersion ?? string.Empty;
				versions["microsoftUiXamlPath"] = module.FileName;
			}
		}
	}

	sealed record TemplateApplication(string Checkpoint, int Roots, int TemplateChanges);

	sealed record RunResult(
		string Scenario,
		int RoundsRequested,
		int RoundsCompleted,
		int CollectedInRound,
		int CollectedByEnd,
		int TextChangedSeenBeforeRelease,
		int TemplateRootChanged,
		IReadOnlyList<double> MsTimerStartToRelease,
		IReadOnlyList<double> MsTimerStartToGcEnd,
		IReadOnlyList<TemplateApplication> TemplateApplications,
		IReadOnlyDictionary<string, string> Versions,
		string? Error);
}

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinUIAutoSuggestBoxRepro;

static class Scenario
{
	public const string TextAtConstruction = "winui-text-at-construction";
	public const string ReleaseAtTimerStart = "winui-release-at-timer-start";
	public const string Window = "winui-window";
	public const string WindowMauiReplay = "winui-window-maui-replay";
	public const string WindowAwaitTextChanged = "winui-window-await-textchanged";
	public const string WindowKeepAlive = "winui-window-keepalive";
	public const string WindowTemplateCount = "winui-window-template-count";
	public const string ReleaseSweep = "winui-release-sweep";
	public const string MauiReplay = "winui-maui-replay";
	public const string ThemeRefresh = "winui-theme-refresh";
	public const string EventSubscriptions = "winui-event-subscriptions";
	public const string AwaitTextChanged = "winui-await-textchanged";
	public const string KeepAlive = "winui-keepalive";
	public const string TemplateCount = "winui-template-count";
	public const string MauiReplayTemplateCount = "winui-maui-replay-template-count";
}

readonly record struct RoundOutcome(WeakReference PlatformView, long TimerStart, long ReleasedAt, bool DidSeeTextChanged, bool DidTemplateRootChange);

static class ScenarioRunner
{
	const string SampleText = "hello world";
	static readonly TimeSpan stepTimeout = TimeSpan.FromSeconds(5);
	static readonly TimeSpan pastTimerInterval = TimeSpan.FromMilliseconds(450);
	static readonly TimeSpan keepAliveDuration = TimeSpan.FromMilliseconds(300);

	// Only the keep-alive scenario writes here: a strong reference that outlives the removal from the tree.
	static readonly List<AutoSuggestBox> keptAlive = [];

	public static async Task RunAndExitAsync(Grid host)
	{
		var harness = Harness.FromCommandLine();
		try
		{
			harness.Log($"start {harness.Scenario}");
			await Task.Delay(1000);

			for (var round = 1; round <= harness.Rounds; round++)
			{
				if (WindowPerRoundHost.IsWindowScenario(harness.Scenario))
				{
					await RunWindowRoundAsync(harness, round);
					continue;
				}

				var outcome = await RunRoundAsync(host, harness, round);
				harness.RecordTimerStartToRelease(outcome.TimerStart, outcome.ReleasedAt);
				harness.Log($"round {round} released +{Harness.Milliseconds(outcome.TimerStart, outcome.ReleasedAt)} ms");
				harness.TrackPlatformView(outcome.PlatformView);
				if (outcome.DidSeeTextChanged)
				{
					harness.TextChangedSeenBeforeRelease++;
				}

				if (outcome.DidTemplateRootChange)
				{
					harness.TemplateRootChanged++;
				}

				await Harness.CollectAsync();
				var gcEnd = Stopwatch.GetTimestamp();
				harness.RecordTimerStartToGcEnd(outcome.TimerStart, gcEnd);
				var didCollect = !outcome.PlatformView.IsAlive;
				if (didCollect)
				{
					harness.CollectedInRound++;
				}

				harness.Log($"round {round} collected={didCollect} +{Harness.Milliseconds(outcome.TimerStart, gcEnd)} ms");

				// A pending tick must fire inside this round, not in the next one.
				await Task.Delay(500);
				harness.RoundsCompleted++;
				harness.Log($"round {round} survived-window");
			}

			await harness.FinishAsync(new Dictionary<string, string>
			{
				["winAppSdk"] = typeof(AutoSuggestBox).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty,
			});
			Environment.Exit(0);
		}
		catch (Exception exception)
		{
			harness.Fail(exception);
			Environment.Exit(3);
		}
	}

	// Milliseconds in the window scenarios are measured from the platform view's Loaded event, not from the timer start.
	static async Task RunWindowRoundAsync(Harness harness, int round)
	{
		var outcome = await WindowPerRoundHost.RunRoundAsync(harness, round);
		harness.RecordTimerStartToRelease(outcome.LoadedAt, outcome.ReleasedAt);
		harness.Log($"round {round} released +{Harness.Milliseconds(outcome.LoadedAt, outcome.ReleasedAt)} ms");
		harness.TrackPlatformView(outcome.PlatformView);
		if (outcome.DidSeeTextChanged)
		{
			harness.TextChangedSeenBeforeRelease++;
		}

		await WindowPerRoundHost.WaitUntilCollectedAsync(outcome.PlatformView);
		var gcEnd = Stopwatch.GetTimestamp();
		harness.RecordTimerStartToGcEnd(outcome.LoadedAt, gcEnd);
		var didCollect = !outcome.PlatformView.IsAlive;
		if (didCollect)
		{
			harness.CollectedInRound++;
		}

		harness.Log($"round {round} collected={didCollect} +{Harness.Milliseconds(outcome.LoadedAt, gcEnd)} ms");

		await Task.Delay(500);
		harness.RoundsCompleted++;
		harness.Log($"round {round} survived-window");
	}

	// NoInlining and returning only weak references keep every strong reference to the control inside this method's state machine.
	[MethodImpl(MethodImplOptions.NoInlining)]
	static async Task<RoundOutcome> RunRoundAsync(Grid host, Harness harness, int round)
	{
		var scenario = harness.Scenario;
		var usesReplay = scenario is Scenario.MauiReplay or Scenario.KeepAlive or Scenario.MauiReplayTemplateCount;
		var usesTracker = scenario is Scenario.TemplateCount or Scenario.MauiReplayTemplateCount;

		var platformView = CreateControl(scenario);
		var platformViewReference = new WeakReference(platformView);
		var tracker = usesTracker ? new TemplateTracker() : null;
		tracker?.Attach(platformView);

		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		platformView.Loaded += (_, _) => loadedSource.TrySetResult();

		if (scenario is Scenario.MauiReplayTemplateCount)
		{
			await ApplyStepsOneAtATimeAsync(harness, round, platformView, tracker, MauiReplay.BeforeTreeSteps);
		}
		else if (usesReplay)
		{
			ApplySteps(platformView, MauiReplay.BeforeTreeSteps);
			platformView.Loaded += (sender, _) => ApplySteps((AutoSuggestBox)sender, MauiReplay.OnLoadedSteps);
		}

		if (scenario is Scenario.TextAtConstruction)
		{
			platformView.Text = SampleText;
		}

		if (scenario is Scenario.EventSubscriptions)
		{
			MauiReplay.SubscribeEvents(platformView);
		}

		host.Children.Add(platformView);
		await loadedSource.Task.WaitAsync(stepTimeout);
		await Task.Yield();

		if (scenario is Scenario.MauiReplayTemplateCount)
		{
			harness.RecordTemplateCount(round, "after-loaded", tracker);
			await ApplyStepsOneAtATimeAsync(harness, round, platformView, tracker, MauiReplay.OnLoadedSteps);
		}
		else if (scenario is Scenario.TemplateCount)
		{
			harness.RecordTemplateCount(round, "after-loaded", tracker);
		}

		var templateRootAtLoaded = GetTemplateRoot(platformView);

		long timerStart;
		var didSeeTextChanged = false;
		if (scenario is Scenario.TextAtConstruction or Scenario.TemplateCount)
		{
			timerStart = Stopwatch.GetTimestamp();
		}
		else
		{
			if (scenario is Scenario.ThemeRefresh)
			{
				MauiReplay.RefreshThemeResources(platformView);
			}
			else if (scenario is Scenario.EventSubscriptions)
			{
				MauiReplay.SubscribeSelectionChanged(platformView);
			}

			var innerTextBox = MauiReplay.FindFirstTextBox(platformView) ?? throw new InvalidOperationException("The template has no inner TextBox after Loaded");
			var innerTextChangedSource = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
			var platformTextChangedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			TextChangedEventHandler onInnerTextChanged = (_, _) => innerTextChangedSource.TrySetResult(Stopwatch.GetTimestamp());
			TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> onPlatformTextChanged = (_, _) => platformTextChangedSource.TrySetResult();
			innerTextBox.TextChanged += onInnerTextChanged;
			platformView.TextChanged += onPlatformTextChanged;

			// WinUI raises TextChanged asynchronously and AutoSuggestBox's own handler runs first, so by now its 150 ms timer has just restarted.
			platformView.Text = SampleText;
			timerStart = await innerTextChangedSource.Task.WaitAsync(stepTimeout);
			innerTextBox.TextChanged -= onInnerTextChanged;
			harness.Log($"round {round} timer-started");

			if (scenario is Scenario.AwaitTextChanged)
			{
				didSeeTextChanged = await WaitForAsync(platformTextChangedSource.Task, stepTimeout);
			}
			else if (scenario is Scenario.MauiReplayTemplateCount)
			{
				await Task.Delay(pastTimerInterval);
				harness.RecordTemplateCount(round, "after-text-and-delay", tracker);
			}
			else if (scenario is Scenario.ReleaseSweep)
			{
				// Steps the release through 110-170 ms after the timer start, around the 150 ms tick.
				var sweepMilliseconds = 110 + ((round - 1) % 16) * 4;
				harness.Log($"round {round} sweep={sweepMilliseconds.ToString(CultureInfo.InvariantCulture)}");
				await Task.Delay(sweepMilliseconds);
			}

			platformView.TextChanged -= onPlatformTextChanged;
		}

		if (scenario is Scenario.TextAtConstruction)
		{
			harness.Log($"round {round} timer-start-approx (after Loaded)");
		}

		if (scenario is Scenario.TemplateCount)
		{
			await Task.Delay(pastTimerInterval);
			harness.RecordTemplateCount(round, "after-delay", tracker);
		}

		var didTemplateRootChange = !ReferenceEquals(templateRootAtLoaded, GetTemplateRoot(platformView));

		tracker?.Sample();
		tracker?.Detach();

		if (usesReplay || scenario is Scenario.EventSubscriptions)
		{
			MauiReplay.UnsubscribeEvents(platformView);
		}

		harness.Log($"round {round} releasing");
		host.Children.Remove(platformView);

		if (scenario is Scenario.KeepAlive)
		{
			HoldAliveBriefly(platformView);
		}

		return new RoundOutcome(platformViewReference, timerStart, Stopwatch.GetTimestamp(), didSeeTextChanged, didTemplateRootChange);
	}

	static AutoSuggestBox CreateControl(string scenario)
	{
		var isReplay = scenario is Scenario.MauiReplay or Scenario.KeepAlive or Scenario.MauiReplayTemplateCount;
		return isReplay ? MauiReplay.CreatePlatformView() : new AutoSuggestBox();
	}

	static void ApplySteps(AutoSuggestBox platformView, IReadOnlyList<MauiReplay.Step> steps)
	{
		foreach (var step in steps)
		{
			step.Apply(platformView);
		}
	}

	static async Task ApplyStepsOneAtATimeAsync(Harness harness, int round, AutoSuggestBox platformView, TemplateTracker? tracker, IReadOnlyList<MauiReplay.Step> steps)
	{
		foreach (var step in steps)
		{
			step.Apply(platformView);
			// Template application needs the UI thread to run layout, so give it a turn before counting.
			await Task.Delay(30);
			harness.RecordTemplateCount(round, $"after-{step.Name}", tracker);
		}
	}

	static void HoldAliveBriefly(AutoSuggestBox platformView)
	{
		lock (keptAlive)
		{
			keptAlive.Add(platformView);
		}

		_ = Task.Delay(keepAliveDuration).ContinueWith(static (_, state) =>
		{
			lock (keptAlive)
			{
				keptAlive.Remove((AutoSuggestBox)state!);
			}
		}, platformView, TaskScheduler.Default);
	}

	static async Task<bool> WaitForAsync(Task task, TimeSpan timeout)
	{
		try
		{
			await task.WaitAsync(timeout);
			return true;
		}
		catch (TimeoutException)
		{
			return false;
		}
	}

	static object? GetTemplateRoot(AutoSuggestBox platformView) =>
		VisualTreeHelper.GetChildrenCount(platformView) > 0 ? VisualTreeHelper.GetChild(platformView, 0) : null;
}

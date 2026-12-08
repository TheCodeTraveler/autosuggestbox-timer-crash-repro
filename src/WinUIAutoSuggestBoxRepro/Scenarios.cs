using System.Diagnostics;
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
	public const string Bug = "winui-bug";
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

	// NoInlining and returning only weak references keep every strong reference to the control inside this method's state machine.
	[MethodImpl(MethodImplOptions.NoInlining)]
	static async Task<RoundOutcome> RunRoundAsync(Grid host, Harness harness, int round)
	{
		var scenario = harness.Scenario;
		var usesReplay = scenario is Scenario.MauiReplay or Scenario.KeepAlive or Scenario.MauiReplayTemplateCount;
		var usesCounting = scenario is Scenario.TemplateCount or Scenario.MauiReplayTemplateCount;

		var platformView = CreateControl(scenario, usesCounting);
		var platformViewReference = new WeakReference(platformView);
		var counting = platformView as CountingAutoSuggestBox;

		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		platformView.Loaded += (_, _) => loadedSource.TrySetResult();

		if (scenario is Scenario.MauiReplayTemplateCount)
		{
			await ApplyStepsOneAtATimeAsync(harness, round, platformView, counting, MauiReplay.BeforeTreeSteps);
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

		host.Children.Add(platformView);
		await loadedSource.Task.WaitAsync(stepTimeout);
		await Task.Yield();

		if (scenario is Scenario.MauiReplayTemplateCount)
		{
			harness.RecordTemplateCount(round, "after-loaded", counting!.TemplateApplyCount);
			await ApplyStepsOneAtATimeAsync(harness, round, platformView, counting, MauiReplay.OnLoadedSteps);
		}
		else if (scenario is Scenario.TemplateCount)
		{
			harness.RecordTemplateCount(round, "after-loaded", counting!.TemplateApplyCount);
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
				MauiReplay.SubscribeEvents(platformView);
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
				harness.RecordTemplateCount(round, "after-text-and-delay", counting!.TemplateApplyCount);
			}

			platformView.TextChanged -= onPlatformTextChanged;
		}

		if (scenario is Scenario.TextAtConstruction)
		{
			harness.Log($"round {round} timer-started");
		}

		if (scenario is Scenario.TemplateCount)
		{
			await Task.Delay(pastTimerInterval);
			harness.RecordTemplateCount(round, "after-delay", counting!.TemplateApplyCount);
		}

		var didTemplateRootChange = !ReferenceEquals(templateRootAtLoaded, GetTemplateRoot(platformView));

		if (usesReplay || scenario is Scenario.EventSubscriptions)
		{
			MauiReplay.UnsubscribeEvents(platformView);
		}

		host.Children.Remove(platformView);

		if (scenario is Scenario.KeepAlive)
		{
			HoldAliveBriefly(platformView);
		}

		return new RoundOutcome(platformViewReference, timerStart, Stopwatch.GetTimestamp(), didSeeTextChanged, didTemplateRootChange);
	}

	static AutoSuggestBox CreateControl(string scenario, bool usesCounting)
	{
		if (scenario is Scenario.MauiReplayTemplateCount)
		{
			return new CountingAutoSuggestBox { AutoMaximizeSuggestionArea = false, QueryIcon = new SymbolIcon(Symbol.Find) };
		}

		if (usesCounting)
		{
			return new CountingAutoSuggestBox();
		}

		var isReplay = scenario is Scenario.MauiReplay or Scenario.KeepAlive;
		return isReplay ? MauiReplay.CreatePlatformView() : new AutoSuggestBox();
	}

	static void ApplySteps(AutoSuggestBox platformView, IReadOnlyList<MauiReplay.Step> steps)
	{
		foreach (var step in steps)
		{
			step.Apply(platformView);
		}
	}

	static async Task ApplyStepsOneAtATimeAsync(Harness harness, int round, AutoSuggestBox platformView, CountingAutoSuggestBox? counting, IReadOnlyList<MauiReplay.Step> steps)
	{
		foreach (var step in steps)
		{
			step.Apply(platformView);
			// Template application needs the UI thread to run layout, so give it a turn before counting.
			await Task.Delay(30);
			harness.RecordTemplateCount(round, $"after-{step.Name}", counting?.TemplateApplyCount ?? -1);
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

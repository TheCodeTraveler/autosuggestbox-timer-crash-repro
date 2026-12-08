using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MauiSearchBarRepro;

static class Scenario
{
	public const string Bug = "maui-bug";
	public const string ReleaseAtTimerStart = "maui-release-at-timer-start";
	public const string WindowDelay = "maui-window-delay";
	public const string WindowAwaitTextChanged = "maui-window-await-textchanged";
	public const string WindowFixKeepAlive = "maui-window-fix-keepalive";
	public const string WindowTemplateCount = "maui-window-template-count";
	public const string WindowKeptOpen = "maui-window-kept-open";
	public const string ReleaseSweep = "maui-release-sweep";
	public const string PagePopSweep = "maui-page-pop-sweep";
	public const string TextAtConstruction = "maui-text-at-construction";
	public const string PagePop = "maui-page-pop";
	public const string AwaitTextChanged = "maui-await-textchanged";
	public const string Delay = "maui-delay";
	public const string FixKeepAlive = "maui-fix-keepalive";
	public const string TemplateCount = "maui-template-count";
}

readonly record struct RoundOutcome(WeakReference PlatformView, long TimerStart, long ReleasedAt, bool DidSeeTextChanged, bool DidTemplateRootChange);

static class ScenarioRunner
{
	const string SampleText = "hello world";
	static readonly TimeSpan stepTimeout = TimeSpan.FromSeconds(5);
	static readonly TimeSpan pastTimerInterval = TimeSpan.FromMilliseconds(450);

	public static async Task RunAndExitAsync(HarnessPage page)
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
					await RunWindowRoundAsync(page, harness, round);
					continue;
				}

				var outcome = await RunRoundAsync(page, harness, round);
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
				["mauiControls"] = typeof(SearchBar).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty,
				["winUi"] = typeof(AutoSuggestBox).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty,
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
	static async Task RunWindowRoundAsync(HarnessPage page, Harness harness, int round)
	{
		var outcome = await WindowPerRoundHost.RunRoundAsync(page, harness, round);
		harness.RecordTimerStartToRelease(outcome.LoadedAt, outcome.ReleasedAt);
		harness.Log($"round {round} released +{Harness.Milliseconds(outcome.LoadedAt, outcome.ReleasedAt)} ms");
		harness.TrackPlatformView(outcome.PlatformView);
		if (outcome.DidSeeTextChanged)
		{
			harness.TextChangedSeenBeforeRelease++;
		}

		await WindowPerRoundHost.WaitUntilCollectedAsync(outcome.SearchBar);
		var gcEnd = Stopwatch.GetTimestamp();
		harness.RecordTimerStartToGcEnd(outcome.LoadedAt, gcEnd);
		var didCollectPlatformView = !outcome.PlatformView.IsAlive;
		if (didCollectPlatformView)
		{
			harness.CollectedInRound++;
		}

		harness.Log($"round {round} collected={didCollectPlatformView} +{Harness.Milliseconds(outcome.LoadedAt, gcEnd)} ms");

		await Task.Delay(500);
		harness.RoundsCompleted++;
		harness.Log($"round {round} survived-window");
	}

	// NoInlining and returning only weak references keep every strong reference to the control inside this method's state machine.
	[MethodImpl(MethodImplOptions.NoInlining)]
	static async Task<RoundOutcome> RunRoundAsync(HarnessPage page, Harness harness, int round)
	{
		var scenario = harness.Scenario;
		var isPagePop = scenario is Scenario.PagePop or Scenario.PagePopSweep;
		var isSweep = scenario is Scenario.ReleaseSweep or Scenario.PagePopSweep;
		var searchBar = new SearchBar { Text = scenario is Scenario.TextAtConstruction ? SampleText : null };
		var hostPage = isPagePop ? new ContentPage { Content = new VerticalStackLayout { Children = { searchBar } } } : null;

		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		searchBar.Loaded += (_, _) => loadedSource.TrySetResult();

		if (hostPage is null)
		{
			page.Host.Add(searchBar);
		}
		else
		{
			await page.Navigation.PushAsync(hostPage, false);
		}

		var tracker = searchBar.Handler?.PlatformView is AutoSuggestBox createdPlatformView ? TemplateTrackingSearchBarHandler.FindTracker(createdPlatformView) : null;
		if (scenario is Scenario.TemplateCount)
		{
			harness.RecordTemplateCount(round, "after-handler-created", tracker);
		}

		await loadedSource.Task.WaitAsync(stepTimeout);
		// One yield lets MAUI's own Loaded handler (SearchBarHandler.OnLoaded) finish first.
		await Task.Yield();

		var platformView = (AutoSuggestBox)(searchBar.Handler?.PlatformView ?? throw new InvalidOperationException("SearchBar has no platform view after Loaded"));
		var platformViewReference = new WeakReference(platformView);
		var templateRootAtLoaded = GetTemplateRoot(platformView);

		long timerStart;
		var didSeeTextChanged = false;
		if (scenario is Scenario.TextAtConstruction)
		{
			timerStart = Stopwatch.GetTimestamp();
			harness.Log($"round {round} timer-start-approx (after Loaded)");
		}
		else
		{
			var innerTextBox = FindFirstTextBox(platformView) ?? throw new InvalidOperationException("The template has no inner TextBox after Loaded");
			var innerTextChangedSource = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
			var platformTextChangedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			TextChangedEventHandler onInnerTextChanged = (_, _) => innerTextChangedSource.TrySetResult(Stopwatch.GetTimestamp());
			Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> onPlatformTextChanged = (_, _) => platformTextChangedSource.TrySetResult();
			innerTextBox.TextChanged += onInnerTextChanged;
			platformView.TextChanged += onPlatformTextChanged;

			// WinUI raises TextChanged asynchronously and AutoSuggestBox's own handler runs first, so by now its 150 ms timer has just restarted.
			searchBar.Text = SampleText;
			timerStart = await innerTextChangedSource.Task.WaitAsync(stepTimeout);
			innerTextBox.TextChanged -= onInnerTextChanged;
			harness.Log($"round {round} timer-started");

			if (scenario is Scenario.AwaitTextChanged)
			{
				didSeeTextChanged = await WaitForAsync(platformTextChangedSource.Task, stepTimeout);
			}
			else if (scenario is Scenario.Delay or Scenario.TemplateCount)
			{
				await Task.Delay(pastTimerInterval);
			}
			else if (isSweep)
			{
				// Steps the release through 110-170 ms after the timer start, around the 150 ms tick.
				var sweepMilliseconds = 110 + ((round - 1) % 16) * 4;
				harness.Log($"round {round} sweep={sweepMilliseconds.ToString(CultureInfo.InvariantCulture)}");
				await Task.Delay(sweepMilliseconds);
			}

			platformView.TextChanged -= onPlatformTextChanged;
		}

		if (scenario is Scenario.TemplateCount)
		{
			harness.RecordTemplateCount(round, "after-text-and-delay", tracker);
		}

		var didTemplateRootChange = !ReferenceEquals(templateRootAtLoaded, GetTemplateRoot(platformView));
		tracker?.Sample();
		tracker?.Detach();

		harness.Log($"round {round} releasing");
		if (hostPage is null)
		{
			page.Host.Remove(searchBar);
			searchBar.Handler?.DisconnectHandler();
		}
		else
		{
			await page.Navigation.PopAsync(false);
		}

		return new RoundOutcome(platformViewReference, timerStart, Stopwatch.GetTimestamp(), didSeeTextChanged, didTemplateRootChange);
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

	static TextBox? FindFirstTextBox(Microsoft.UI.Xaml.DependencyObject parent)
	{
		var childCount = VisualTreeHelper.GetChildrenCount(parent);
		for (var index = 0; index < childCount; index++)
		{
			var child = VisualTreeHelper.GetChild(parent, index);
			if (child is TextBox textBox)
			{
				return textBox;
			}

			if (FindFirstTextBox(child) is TextBox descendant)
			{
				return descendant;
			}
		}

		return null;
	}
}

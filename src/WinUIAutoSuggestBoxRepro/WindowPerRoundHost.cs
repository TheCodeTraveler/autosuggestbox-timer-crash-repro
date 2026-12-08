using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinUIAutoSuggestBoxRepro;

readonly record struct WindowRoundOutcome(WeakReference PlatformView, long LoadedAt, long ReleasedAt, bool DidSeeTextChanged);

// The same timeline as the MAUI app's WindowPerRoundHost, on a plain AutoSuggestBox: a new Window per round, 50 ms after Loaded,
// the Window closed after the control unloaded, 50 ms later the control is released and collected.
// Only this timeline matches the CommunityToolkit.Maui device test that crashed (CommunityToolkit/Maui#3516); a bare removal from a long-lived Window is much faster.
static class WindowPerRoundHost
{
	const string SampleText = "hello world";
	static readonly TimeSpan stepTimeout = TimeSpan.FromSeconds(5);
	static readonly TimeSpan pastTimerInterval = TimeSpan.FromMilliseconds(450);
	static readonly TimeSpan keepAliveDuration = TimeSpan.FromMilliseconds(300);

	// Only the keep-alive scenario writes here: a strong reference that outlives the release.
	static readonly List<AutoSuggestBox> keptAlive = [];

	public static bool IsWindowScenario(string scenario) =>
		scenario is Scenario.Window or Scenario.WindowMauiReplay or Scenario.WindowAwaitTextChanged or Scenario.WindowKeepAlive or Scenario.WindowTemplateCount;

	// NoInlining and returning only a weak reference keep every strong reference to the control inside this method's state machine.
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static async Task<WindowRoundOutcome> RunRoundAsync(Harness harness, int round)
	{
		var scenario = harness.Scenario;
		var usesReplay = scenario is Scenario.WindowMauiReplay;
		var platformView = usesReplay ? MauiReplay.CreatePlatformView() : new AutoSuggestBox();
		var platformViewReference = new WeakReference(platformView);
		var tracker = scenario is Scenario.WindowTemplateCount ? new TemplateTracker() : null;
		tracker?.Attach(platformView);

		if (usesReplay)
		{
			foreach (var step in MauiReplay.BeforeTreeSteps)
			{
				step.Apply(platformView);
			}

			platformView.Loaded += OnLoadedApplyReplaySteps;
		}

		platformView.Text = SampleText;
		platformView.Width = 200;

		var textChangedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		if (scenario is Scenario.WindowAwaitTextChanged)
		{
			platformView.TextChanged += OnTextChanged;
		}

		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		RoutedEventHandler? onLoaded = null;
		onLoaded = (_, _) =>
		{
			platformView.Loaded -= onLoaded;
			loadedSource.TrySetResult();
		};
		platformView.Loaded += onLoaded;

		var window = new Window();
		Grid viewContainer;
		window.Content = new Grid
		{
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Children =
			{
				(viewContainer = new Grid
				{
					Width = platformView.Width,
					Height = platformView.Height,
					Children = { platformView },
				}),
			},
		};
		window.Activate();

		await loadedSource.Task.WaitAsync(stepTimeout);
		var loadedAt = Stopwatch.GetTimestamp();
		harness.Log($"round {round} loaded");

		var unloadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		RoutedEventHandler? onUnloaded = null;
		onUnloaded = (_, _) =>
		{
			platformView.Unloaded -= onUnloaded;
			unloadedSource.TrySetResult();
		};
		platformView.Unloaded += onUnloaded;

		var didSeeTextChanged = false;
		try
		{
			await Task.Delay(50);
			if (tracker is not null)
			{
				harness.RecordTemplateCount(round, "after-loaded", tracker);
			}

			if (scenario is Scenario.WindowTemplateCount)
			{
				await Task.Delay(pastTimerInterval);
				harness.RecordTemplateCount(round, "after-hook", tracker);
			}
			else if (scenario is Scenario.WindowAwaitTextChanged)
			{
				didSeeTextChanged = await WaitForAsync(textChangedSource.Task, TimeSpan.FromSeconds(3));
			}
		}
		finally
		{
			window.Content = null;
			viewContainer.Children.Clear();

			await unloadedSource.Task.WaitAsync(stepTimeout);
			await Task.Delay(10);
			window.Close();

			harness.Log($"round {round} window-closed +{Harness.Milliseconds(loadedAt, Stopwatch.GetTimestamp())} ms");
			if (tracker is not null)
			{
				harness.RecordTemplateCount(round, "after-window-closed", tracker);
				tracker.Detach();
			}
		}

		await Task.Delay(50);

		if (usesReplay)
		{
			MauiReplay.UnsubscribeEvents(platformView);
		}

		var releasedAt = Stopwatch.GetTimestamp();
		if (scenario is Scenario.WindowKeepAlive)
		{
			HoldAliveBriefly(platformView);
		}

		return new WindowRoundOutcome(platformViewReference, loadedAt, releasedAt, didSeeTextChanged);

		void OnLoadedApplyReplaySteps(object sender, RoutedEventArgs e)
		{
			platformView.Loaded -= OnLoadedApplyReplaySteps;
			foreach (var step in MauiReplay.OnLoadedSteps)
			{
				step.Apply(platformView);
			}
		}

		void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
		{
			sender.TextChanged -= OnTextChanged;
			textChangedSource.TrySetResult();
		}
	}

	// Every pass runs on its own long-running thread so the UI thread stays free for a pending tick.
	public static async Task WaitUntilCollectedAsync(WeakReference platformView)
	{
		var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 15.0);
		do
		{
			await Task.Factory.StartNew(static () =>
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect(2, GCCollectionMode.Forced, true);
				GC.WaitForPendingFinalizers();
				GC.Collect(2, GCCollectionMode.Forced, true);
				GC.WaitForPendingFinalizers();
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
			await Task.Delay(50);
		}
		while (platformView.IsAlive && Stopwatch.GetTimestamp() < deadline);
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
}

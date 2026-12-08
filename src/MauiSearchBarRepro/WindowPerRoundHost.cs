using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Platform;
using Microsoft.UI.Xaml.Controls;
using WinGrid = Microsoft.UI.Xaml.Controls.Grid;
using WinRoutedEventHandler = Microsoft.UI.Xaml.RoutedEventHandler;
using WinWindow = Microsoft.UI.Xaml.Window;

namespace MauiSearchBarRepro;

readonly record struct WindowRoundOutcome(WeakReference SearchBar, WeakReference PlatformView, long LoadedAt, long ReleasedAt, bool DidSeeTextChanged);

// Replays the timeline of the CommunityToolkit.Maui device test that crashed (CommunityToolkit/Maui#3516): a SearchBar without a MAUI parent
// is hosted in a new Window, the Window is closed, then the handler is disconnected and the SearchBar is collected.
// Every delay and step order below comes from the toolkit's AttachAndRun, OnLoadedAsync and OnUnloadedAsync.
static class WindowPerRoundHost
{
	const string SampleText = "hello world";
	static readonly TimeSpan stepTimeout = TimeSpan.FromSeconds(5);
	static readonly TimeSpan loadedStateTimeout = TimeSpan.FromSeconds(2);
	static readonly TimeSpan pastTimerInterval = TimeSpan.FromMilliseconds(450);

	// The kept-open scenario never closes its Window, to tell whether Window.Close is part of the trigger.
	static WinWindow? keptOpenWindow;

	public static bool IsWindowScenario(string scenario) =>
		scenario is Scenario.Bug or Scenario.WindowDelay or Scenario.WindowAwaitTextChanged or Scenario.WindowFixKeepAlive or Scenario.WindowTemplateCount or Scenario.WindowKeptOpen;

	// NoInlining and returning only weak references keep every strong reference to the SearchBar inside this method's state machine.
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static async Task<WindowRoundOutcome> RunRoundAsync(HarnessPage page, Harness harness, int round)
	{
		var scenario = harness.Scenario;
		var isKeptOpen = scenario is Scenario.WindowKeptOpen;
		var searchBar = new SearchBar { Text = SampleText, WidthRequest = 200 };

		var textChangedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		if (scenario is Scenario.WindowAwaitTextChanged)
		{
			searchBar.HandlerChanged += OnHandlerChanged;
		}

		IMauiContext mauiContext = new MauiContext(IPlatformApplication.Current!.Services);
		try
		{
			searchBar.ToHandler(mauiContext);
		}
		catch (Exception exception)
		{
			// The toolkit's test context has no window, so the page's context is only a fallback if building one from the app services fails.
			harness.Log($"round {round} ToHandler failed with {exception.GetType().Name}; using the page's MauiContext");
			mauiContext = page.Handler?.MauiContext ?? throw new InvalidOperationException("The harness page has no MauiContext", exception);
			searchBar.ToHandler(mauiContext);
		}

		var platformView = (AutoSuggestBox)searchBar.ToPlatform(mauiContext);
		var platformViewReference = new WeakReference(platformView);
		var tracker = scenario is Scenario.WindowTemplateCount ? TemplateTrackingSearchBarHandler.FindTracker(platformView) : null;

		var window = isKeptOpen ? keptOpenWindow ??= new WinWindow() : new WinWindow();
		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		WinRoutedEventHandler? onPlatformViewLoaded = null;
		onPlatformViewLoaded = (_, _) =>
		{
			platformView.Loaded -= onPlatformViewLoaded;
			loadedSource.TrySetResult();
		};
		platformView.Loaded += onPlatformViewLoaded;

		WinGrid viewContainer;
		window.Content = new WinGrid
		{
			HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
			VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
			Children =
			{
				(viewContainer = new WinGrid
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
		WinRoutedEventHandler? onPlatformViewUnloaded = null;
		onPlatformViewUnloaded = (_, _) =>
		{
			platformView.Unloaded -= onPlatformViewUnloaded;
			unloadedSource.TrySetResult();
		};
		platformView.Unloaded += onPlatformViewUnloaded;

		var didSeeTextChanged = false;
		try
		{
			await WaitForLoadedAsync(harness, round, searchBar, platformView);
			if (tracker is not null)
			{
				harness.RecordTemplateCount(round, "after-loaded", tracker);
			}


			if (scenario is Scenario.WindowDelay or Scenario.WindowTemplateCount)
			{
				await Task.Delay(pastTimerInterval);
			}
			else if (scenario is Scenario.WindowAwaitTextChanged)
			{
				didSeeTextChanged = await WaitForTextChangedAsync(textChangedSource.Task);
			}

			if (tracker is not null)
			{
				harness.RecordTemplateCount(round, "after-hook", tracker);
			}
		}
		finally
		{
			window.Content = null;
			viewContainer.Children.Clear();

			await unloadedSource.Task.WaitAsync(stepTimeout);
			await Task.Delay(10);

			if (!isKeptOpen)
			{
				window.Close();
			}

			harness.Log($"round {round} window-closed +{Harness.Milliseconds(loadedAt, Stopwatch.GetTimestamp())} ms");
			if (tracker is not null)
			{
				harness.RecordTemplateCount(round, "after-window-closed", tracker);
				tracker.Detach();
			}
		}

		await WaitForUnloadedAsync(harness, round, searchBar, platformView);

		((IElementHandler?)searchBar.Handler)?.DisconnectHandler();
		searchBar.Handler = null;

		return new WindowRoundOutcome(new WeakReference(searchBar), platformViewReference, loadedAt, Stopwatch.GetTimestamp(), didSeeTextChanged);

		void OnHandlerChanged(object? sender, EventArgs e)
		{
			searchBar.HandlerChanged -= OnHandlerChanged;

			if (searchBar.Handler?.PlatformView is AutoSuggestBox autoSuggestBox)
			{
				autoSuggestBox.TextChanged += OnTextChanged;
			}
		}

		void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
		{
			sender.TextChanged -= OnTextChanged;
			textChangedSource.TrySetResult();
		}
	}

	// Same CTM-style collection loop as the toolkit's WaitForGCAsync: every pass runs on its own long-running thread so the UI thread stays free for a pending tick.
	public static async Task WaitUntilCollectedAsync(WeakReference searchBar)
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
		while (searchBar.IsAlive && Stopwatch.GetTimestamp() < deadline);
	}

	static async Task WaitForLoadedAsync(Harness harness, int round, SearchBar searchBar, AutoSuggestBox platformView)
	{
		if (searchBar.IsLoaded && platformView.IsLoaded)
		{
			await Task.Delay(50);
			return;
		}

		var loadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		EventHandler? onLoaded = null;
		onLoaded = (_, _) =>
		{
			searchBar.Loaded -= onLoaded;
			loadedSource.TrySetResult();
		};
		searchBar.Loaded += onLoaded;

		if (await WaitForAsync(loadedSource.Task, loadedStateTimeout))
		{
			await Task.Yield();
			return;
		}

		searchBar.Loaded -= onLoaded;
		harness.Log($"round {round} searchbar-loaded-timeout");
	}

	static async Task WaitForUnloadedAsync(Harness harness, int round, SearchBar searchBar, AutoSuggestBox platformView)
	{
		if (!searchBar.IsLoaded && !platformView.IsLoaded)
		{
			await Task.Delay(50);
			return;
		}

		var unloadedSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		EventHandler? onUnloaded = null;
		onUnloaded = (_, _) =>
		{
			searchBar.Unloaded -= onUnloaded;
			unloadedSource.TrySetResult();
		};
		searchBar.Unloaded += onUnloaded;

		if (await WaitForAsync(unloadedSource.Task, loadedStateTimeout))
		{
			await Task.Yield();
			return;
		}

		searchBar.Unloaded -= onUnloaded;
		harness.Log($"round {round} searchbar-unloaded-timeout");
	}

	static Task<bool> WaitForTextChangedAsync(Task textChanged) => WaitForAsync(textChanged, TimeSpan.FromSeconds(3));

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

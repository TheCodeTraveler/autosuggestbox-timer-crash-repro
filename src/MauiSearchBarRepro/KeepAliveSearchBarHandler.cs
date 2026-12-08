using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Controls;

namespace MauiSearchBarRepro;

// The suggested mitigation for MAUI's SearchBarHandler, applied from user code.
public sealed class KeepAliveSearchBarHandler : SearchBarHandler
{
	// AutoSuggestBox restarts a 150 ms timer on every text change and never stops it when destroyed.
	// Twice that interval guarantees the pending tick fires on a live control.
	static readonly TimeSpan keepAliveDuration = TimeSpan.FromMilliseconds(300);

	protected override void DisconnectHandler(AutoSuggestBox platformView)
	{
		base.DisconnectHandler(platformView);
		_ = Task.Delay(keepAliveDuration).ContinueWith(static (_, platformViewToKeep) => GC.KeepAlive(platformViewToKeep), platformView, TaskScheduler.Default);
	}
}

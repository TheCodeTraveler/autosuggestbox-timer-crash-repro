using System.Runtime.CompilerServices;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Controls;

namespace MauiSearchBarRepro;

// MAUI's own platform view, unchanged, plus a tracker attached before the control enters the visual tree.
public sealed class TemplateTrackingSearchBarHandler : SearchBarHandler
{
	static readonly ConditionalWeakTable<AutoSuggestBox, TemplateTracker> trackers = new();

	internal static TemplateTracker? FindTracker(AutoSuggestBox platformView) =>
		trackers.TryGetValue(platformView, out var tracker) ? tracker : null;

	protected override AutoSuggestBox CreatePlatformView()
	{
		var platformView = base.CreatePlatformView();
		var tracker = new TemplateTracker();
		tracker.Attach(platformView);
		trackers.Add(platformView, tracker);
		return platformView;
	}
}

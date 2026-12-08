using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Controls;

namespace MauiSearchBarRepro;

public sealed class CountingAutoSuggestBox : AutoSuggestBox
{
	public int TemplateApplyCount { get; private set; }

	protected override void OnApplyTemplate()
	{
		TemplateApplyCount++;
		base.OnApplyTemplate();
	}
}

// Same platform view as MAUI's CreatePlatformView, plus a counter for how often WinUI applies the template.
public sealed class CountingSearchBarHandler : SearchBarHandler
{
	protected override AutoSuggestBox CreatePlatformView() => new CountingAutoSuggestBox
	{
		AutoMaximizeSuggestionArea = false,
		QueryIcon = new SymbolIcon(Symbol.Find),
	};
}

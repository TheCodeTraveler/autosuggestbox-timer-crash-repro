using Microsoft.UI.Xaml.Controls;

namespace WinUIAutoSuggestBoxRepro;

public sealed class CountingAutoSuggestBox : AutoSuggestBox
{
	public int TemplateApplyCount { get; private set; }

	protected override void OnApplyTemplate()
	{
		TemplateApplyCount++;
		base.OnApplyTemplate();
	}
}

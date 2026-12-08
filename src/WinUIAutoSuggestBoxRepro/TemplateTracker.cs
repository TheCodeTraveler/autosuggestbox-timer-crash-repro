using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinUIAutoSuggestBoxRepro;

// Counts how often WinUI re-applies the AutoSuggestBox template without subclassing it (AutoSuggestBox is sealed).
// Holds the control only between Attach and Detach, so it never keeps a released control alive.
sealed class TemplateTracker
{
	AutoSuggestBox? autoSuggestBox;
	long templatePropertyCallbackToken;
	object? lastTemplateRoot;

	public int TemplateChanges { get; private set; }
	public int TemplateRootsSeen { get; private set; }

	public void Attach(AutoSuggestBox box)
	{
		autoSuggestBox = box;
		templatePropertyCallbackToken = box.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.TemplateProperty, OnTemplatePropertyChanged);
		box.LayoutUpdated += OnLayoutUpdated;
	}

	public void Sample()
	{
		if (autoSuggestBox is null)
		{
			return;
		}

		var templateRoot = VisualTreeHelper.GetChildrenCount(autoSuggestBox) > 0 ? VisualTreeHelper.GetChild(autoSuggestBox, 0) : null;
		if (templateRoot is not null && !ReferenceEquals(templateRoot, lastTemplateRoot))
		{
			TemplateRootsSeen++;
			lastTemplateRoot = templateRoot;
		}
	}

	public void Detach()
	{
		if (autoSuggestBox is null)
		{
			return;
		}

		autoSuggestBox.UnregisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.TemplateProperty, templatePropertyCallbackToken);
		autoSuggestBox.LayoutUpdated -= OnLayoutUpdated;
		lastTemplateRoot = null;
		autoSuggestBox = null;
	}

	void OnTemplatePropertyChanged(DependencyObject sender, DependencyProperty property) => TemplateChanges++;

	void OnLayoutUpdated(object? sender, object e) => Sample();
}

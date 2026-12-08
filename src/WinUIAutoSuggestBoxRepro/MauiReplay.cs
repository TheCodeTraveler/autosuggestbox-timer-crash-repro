using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinUIAutoSuggestBoxRepro;

// The platform calls that .NET MAUI's SearchBarHandler (Windows) makes on its AutoSuggestBox, in the same order,
// copied from SearchBarHandler.Windows.cs, SearchBarExtensions.cs and FrameworkElementExtensions.cs (MAUI 11.0.20).
// Each step is separate so that one run can tell which call, if any, makes WinUI apply the template a second time.
static class MauiReplay
{
	static readonly string[] backgroundKeys = ["TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled"];
	static readonly string[] placeholderForegroundKeys = ["TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused", "TextControlPlaceholderForegroundDisabled"];
	static readonly string[] foregroundKeys = ["TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlForegroundDisabled"];

	public sealed record Step(string Name, Action<AutoSuggestBox> Apply);

	public static AutoSuggestBox CreatePlatformView() => new()
	{
		AutoMaximizeSuggestionArea = false,
		QueryIcon = new SymbolIcon(Symbol.Find),
	};

	public static IReadOnlyList<Step> BeforeTreeSteps { get; } =
	[
		new("connect-subscribe-events", SubscribeEvents),
		new("map-background", asb => { RemoveKeys(asb, backgroundKeys); RefreshThemeResources(asb); }),
		new("map-is-enabled", asb => asb.IsEnabled = true),
		new("map-placeholder", asb => asb.PlaceholderText = string.Empty),
		new("map-font", asb => { asb.FontSize = 14; asb.FontStyle = Windows.UI.Text.FontStyle.Normal; asb.FontWeight = Microsoft.UI.Text.FontWeights.Normal; }),
		new("map-character-spacing", asb => asb.CharacterSpacing = 0),
		new("map-placeholder-color", asb => { RemoveKeys(asb, placeholderForegroundKeys); RefreshThemeResources(asb); }),
		new("map-text-color", MapTextColor),
		new("map-text-alignment", asb => { asb.HorizontalContentAlignment = HorizontalAlignment.Left; asb.VerticalContentAlignment = VerticalAlignment.Center; }),
		new("map-text", asb => asb.Text = string.Empty),
	];

	public static IReadOnlyList<Step> OnLoadedSteps { get; } =
	[
		new("onloaded-text-color", MapTextColor),
		new("onloaded-placeholder-color", asb => { RemoveKeys(asb, placeholderForegroundKeys); RefreshThemeResources(asb); }),
		new("onloaded-text-alignment", asb => asb.HorizontalContentAlignment = HorizontalAlignment.Left),
		new("onloaded-max-length", asb => { if (FindFirstTextBox(asb) is TextBox textBox) { textBox.MaxLength = 0; } }),
		new("onloaded-text-prediction", asb => { if (FindFirstTextBox(asb) is TextBox textBox) { textBox.IsTextPredictionEnabled = true; } }),
		new("onloaded-spell-check", asb => { if (FindFirstTextBox(asb) is TextBox textBox) { textBox.IsSpellCheckEnabled = true; } }),
		new("onloaded-cancel-button-color", RefreshThemeResources),
		new("onloaded-search-icon-color", RefreshThemeResources),
		new("onloaded-subscribe-selection-changed", SubscribeSelectionChanged),
	];

	public static void SubscribeEvents(AutoSuggestBox asb)
	{
		asb.Loaded += OnRoutedEvent;
		asb.QuerySubmitted += OnQuerySubmitted;
		asb.TextChanged += OnTextChanged;
		asb.GotFocus += OnRoutedEvent;
		asb.LostFocus += OnRoutedEvent;
	}

	public static void UnsubscribeEvents(AutoSuggestBox asb)
	{
		asb.Loaded -= OnRoutedEvent;
		asb.QuerySubmitted -= OnQuerySubmitted;
		asb.TextChanged -= OnTextChanged;
		asb.GotFocus -= OnRoutedEvent;
		asb.LostFocus -= OnRoutedEvent;
		if (FindFirstTextBox(asb) is TextBox textBox)
		{
			textBox.SelectionChanged -= OnRoutedEvent;
		}
	}

	public static void SubscribeSelectionChanged(AutoSuggestBox asb)
	{
		if (FindFirstTextBox(asb) is TextBox textBox)
		{
			textBox.SelectionChanged += OnRoutedEvent;
		}
	}

	// Same toggle as MAUI's RefreshThemeResources (workaround for dotnet/maui#7820).
	public static void RefreshThemeResources(FrameworkElement element)
	{
		var previous = element.RequestedTheme;
		element.RequestedTheme = element.ActualTheme switch
		{
			ElementTheme.Dark => ElementTheme.Light,
			_ => ElementTheme.Dark,
		};
		element.RequestedTheme = previous;
	}

	public static TextBox? FindFirstTextBox(DependencyObject parent)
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

	static void MapTextColor(AutoSuggestBox asb)
	{
		RemoveKeys(asb, foregroundKeys);
		asb.Foreground = null;
		RefreshThemeResources(asb);
	}

	static void RemoveKeys(FrameworkElement element, string[] keys)
	{
		foreach (var key in keys)
		{
			element.Resources.Remove(key);
		}
	}

	static void OnRoutedEvent(object sender, RoutedEventArgs e)
	{
	}

	static void OnQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e)
	{
	}

	static void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
	{
	}
}

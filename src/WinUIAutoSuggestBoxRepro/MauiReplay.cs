using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinUIAutoSuggestBoxRepro;

// Approximates the platform calls that .NET MAUI's SearchBarHandler (Windows) makes on its AutoSuggestBox for a default SearchBar,
// in the same order, copied from SearchBarHandler.Windows.cs, SearchBarExtensions.cs, TextBoxExtensions.cs, ButtonExtensions.cs
// and MauiAutoSuggestBox.cs (MAUI 11.0.20, commit 4858add2).
// Left out: the background-image request and MAUI's internal attached property bookkeeping.
// Each step is separate so that one run can tell which call, if any, makes WinUI apply the template a second time.
static class MauiReplay
{
	static readonly string[] backgroundKeys = ["TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled"];
	static readonly string[] placeholderForegroundKeys = ["TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused", "TextControlPlaceholderForegroundDisabled"];
	static readonly string[] cancelButtonColorKeys = ["TextControlButtonForeground", "TextControlButtonForegroundPointerOver", "TextControlButtonForegroundPressed"];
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
		new("map-character-spacing", MapCharacterSpacing),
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
		new("onloaded-max-length", asb => { if (FindFirstTextBox(asb) is TextBox textBox) { textBox.MaxLength = int.MaxValue; } }),
		new("onloaded-is-read-only", asb => { if (FindDescendantByName<TextBox>(asb, "TextBox") is TextBox textBox) { textBox.IsReadOnly = false; } }),
		new("onloaded-text-prediction", UpdateInputScope),
		new("onloaded-spell-check", UpdateInputScope),
		new("onloaded-cancel-button-color", UpdateCancelButtonColor),
		new("onloaded-search-icon-color", UpdateSearchIconColor),
		new("onloaded-keyboard", UpdateInputScope),
		new("onloaded-return-type", UpdateInputScope),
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

	static void MapCharacterSpacing(AutoSuggestBox asb)
	{
		asb.CharacterSpacing = 0;
		RunWhenLoaded(asb, () =>
		{
			if (FindDescendantByName<ContentControl>(asb, "PlaceholderTextContentPresenter")?.ContentTemplateRoot is TextBlock textBlock)
			{
				textBlock.CharacterSpacing = 0;
			}
		});
	}

	// The calls TextBoxExtensions.UpdateInputScope makes for a default Keyboard and ReturnType.
	static void UpdateInputScope(AutoSuggestBox asb)
	{
		if (FindFirstTextBox(asb) is not TextBox textBox)
		{
			return;
		}

		textBox.IsTextPredictionEnabled = true;
		textBox.IsSpellCheckEnabled = true;
		var inputScope = new InputScope();
		inputScope.Names.Add(new InputScopeName(InputScopeNameValue.Default));
		textBox.InputScope = inputScope;
	}

	// ButtonExtensions.UpdateTextColor(null, ...) on the template's DeleteButton, as SearchBarExtensions.UpdateCancelButtonColor does.
	static void UpdateCancelButtonColor(AutoSuggestBox asb)
	{
		if (FindDescendantByName<Button>(asb, "DeleteButton") is not Button cancelButton)
		{
			return;
		}

		RemoveKeys(cancelButton, cancelButtonColorKeys);
		cancelButton.ClearValue(Control.ForegroundProperty);
		RefreshThemeResources(cancelButton);
	}

	static void UpdateSearchIconColor(AutoSuggestBox asb)
	{
		if (asb.QueryIcon is SymbolIcon queryIcon)
		{
			queryIcon.ClearValue(SymbolIcon.ForegroundProperty);
		}

		RefreshThemeResources(asb);
	}

	static void RunWhenLoaded(FrameworkElement element, Action action)
	{
		if (element.IsLoaded)
		{
			action();
			return;
		}

		RoutedEventHandler? onLoaded = null;
		onLoaded = (_, _) =>
		{
			element.Loaded -= onLoaded;
			action();
		};
		element.Loaded += onLoaded;
	}

	public static T? FindDescendantByName<T>(DependencyObject parent, string name) where T : FrameworkElement
	{
		var childCount = VisualTreeHelper.GetChildrenCount(parent);
		for (var index = 0; index < childCount; index++)
		{
			var child = VisualTreeHelper.GetChild(parent, index);
			if (child is T match && match.Name == name)
			{
				return match;
			}

			if (FindDescendantByName<T>(child, name) is T descendant)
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

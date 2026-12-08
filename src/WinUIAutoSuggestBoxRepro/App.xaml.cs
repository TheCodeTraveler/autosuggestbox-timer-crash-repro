using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinUIAutoSuggestBoxRepro;

public partial class App : Application
{
	Window? window;

	public App()
	{
		InitializeComponent();
	}

	protected override void OnLaunched(LaunchActivatedEventArgs args)
	{
		var host = new Grid();
		host.Loaded += OnHostLoaded;
		window = new Window { Content = host };
		window.Activate();
	}

	async void OnHostLoaded(object sender, RoutedEventArgs e)
	{
		var host = (Grid)sender;
		host.Loaded -= OnHostLoaded;
		await ScenarioRunner.RunAndExitAsync(host);
	}
}

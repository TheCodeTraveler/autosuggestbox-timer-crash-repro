namespace MauiSearchBarRepro;

public sealed class HarnessPage : ContentPage
{
	bool hasStarted;

	public HarnessPage()
	{
		Content = Host;
		Loaded += OnLoaded;
	}

	public VerticalStackLayout Host { get; } = new();

	async void OnLoaded(object? sender, EventArgs e)
	{
		if (hasStarted)
		{
			return;
		}

		hasStarted = true;
		await ScenarioRunner.RunAndExitAsync(this);
	}
}

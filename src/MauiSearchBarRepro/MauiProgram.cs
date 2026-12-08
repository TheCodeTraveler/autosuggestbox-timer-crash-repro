using Microsoft.Maui.Handlers;

namespace MauiSearchBarRepro;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder().UseMauiApp<App>();

		// Handlers are registered per scenario, so every other scenario runs MAUI's own, unmodified SearchBarHandler.
		switch (Harness.ReadArgument("--scenario", string.Empty))
		{
			case Scenario.FixKeepAlive:
				builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<SearchBar, KeepAliveSearchBarHandler>());
				break;
			case Scenario.TemplateCount:
				builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<SearchBar, TemplateTrackingSearchBarHandler>());
				break;
		}

		return builder.Build();
	}
}

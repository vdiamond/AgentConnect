namespace AgentConnect;

/// <summary>
/// REST API host.
/// </summary>
public partial class Program
{
    /// <summary>
    /// Starts the REST API.
    /// </summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>A task.</returns>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddAgentConnect(builder.Configuration, builder.Environment);
        var app = builder.Build();
        UseRestPipeline(app);
        await app.RunAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Adds the REST middleware and endpoints. Dot-segment rejection runs before authentication and routing.
    /// </summary>
    /// <param name="app">The application.</param>
    public static void UseRestPipeline(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseMiddleware<DotSegmentMiddleware>();
        app.UseMiddleware<CallerMiddleware>();
        ApiEndpoints.Map(app);
    }
}

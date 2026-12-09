using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using V12.MCP;

// The MCP client launches this process and speaks JSON-RPC over stdin/stdout.
// Everything else (logs, diagnostics) must go to stderr or it corrupts the
// protocol stream.

try
{
    ProbeClient.Configure(ProbeClient.FromEnvironment(args));
}
catch (Exception ex)
{
    // A configuration failure should still produce a usable MCP server: the
    // first tool call reports why the probe could not be reached, including the
    // candidate list when several games are running. Exiting here would leave
    // the client with only a closed pipe.
    Console.Error.WriteLine("[V12.MCP] " + ex.Message);
    ProbeClient.Configure(ProbeClient.Unavailable(ex.Message));
}

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
return 0;

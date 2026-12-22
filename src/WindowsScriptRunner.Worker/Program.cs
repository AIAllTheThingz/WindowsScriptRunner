using WindowsScriptRunner.Application;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Infrastructure;
using WindowsScriptRunner.Worker;

var builder = Host.CreateApplicationBuilder(args);

var configurationPath = Environment.GetEnvironmentVariable("WindowsScriptRunnerConfig");
if (!string.IsNullOrWhiteSpace(configurationPath))
{
    if (!Path.IsPathFullyQualified(configurationPath) ||
        !string.Equals(Path.GetExtension(configurationPath), ".json", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "WindowsScriptRunnerConfig must be an absolute path to a JSON file.");
    }

    builder.Configuration.AddJsonFile(configurationPath, optional: false, reloadOnChange: false);
    builder.Configuration.AddEnvironmentVariables();
    builder.Configuration.AddCommandLine(args);
}

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "WindowsScriptRunner.Worker";
});
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddProductionAutomation(builder.Configuration);
builder.Services.AddWorkerServices(builder.Configuration);

var host = builder.Build();
host.Run();

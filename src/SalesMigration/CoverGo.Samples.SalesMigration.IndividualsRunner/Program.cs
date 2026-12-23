using CoverGo.Samples.SalesMigration.Application;
using CoverGo.Samples.SalesMigration.Application.Reverting;
using CoverGo.Samples.SalesMigration.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Settings and the sample extract are copied next to the binary, so resolve them from there
// rather than from whichever directory the program was started in.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

//   dotnet run                       reads individuals.sample.json
//   dotnet run -- --source <path>    reads a different extract
//   dotnet run -- --in-code          builds one individual in code instead
//   dotnet run -- --revert <batch id>            shows what reverting that import would delete
//   dotnet run -- --revert <batch id> --apply    deletes it
var filePath = args.Contains("--in-code") ? null : builder.Configuration["source"] ?? Path.Combine(AppContext.BaseDirectory, "individuals.sample.json");

// Decided by the argument itself, so a missing batch id stops the run instead of starting an import
var revert = args.Any(arg => arg.StartsWith("--revert", StringComparison.OrdinalIgnoreCase));

builder.Services
    .AddCoverGoAuthentication(builder.Configuration)
    .AddGatewayV1()
    .AddBatchRunner(builder.Configuration);

if (revert)
{
    builder.Services.AddIndividualsRevert(builder.Configuration.GetValue<int>("revert"), args.Contains("--apply"));
}
else
{
    builder.Services.AddIndividualImport(builder.Configuration, filePath);
}

using var host = builder.Build();

// Starting the host runs the ValidateOnStart checks, so a missing setting stops the run before any call is made.
await host.StartAsync();

var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
if (revert)
{
    await host.Services.GetRequiredService<IRevertRunner>().RunAsync(lifetime.ApplicationStopping);
}
else
{
    await host.Services.GetRequiredService<IMigrationRunner>().RunAsync(lifetime.ApplicationStopping);
}

await host.StopAsync();

using CoverGo.Samples.SalesMigration.Application;
using CoverGo.Samples.SalesMigration.Infrastructure;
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
var filePath = args.Contains("--in-code") ? null : builder.Configuration["source"] ?? Path.Combine(AppContext.BaseDirectory, "individuals.sample.json");

builder.Services
    .AddCoverGoAuthentication(builder.Configuration)
    .AddGatewayV1()
    .AddBatchRunner(builder.Configuration)
    .AddIndividualImport(builder.Configuration, filePath);

using var host = builder.Build();

// Starting the host runs the ValidateOnStart checks, so a missing setting stops the run before any call is made.
await host.StartAsync();

var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
var migrationRunner = host.Services.GetRequiredService<IMigrationRunner>();
await migrationRunner.RunAsync(lifetime.ApplicationStopping);

await host.StopAsync();

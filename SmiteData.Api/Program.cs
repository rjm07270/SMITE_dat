using Microsoft.Extensions.Options;
using SmiteData.Api;
using SmiteData.Api.Collection;
using SmiteData.Api.Data;
using SmiteData.Api.Smite;
using SmiteData.Api.Smite2;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SmiteOptions>(builder.Configuration.GetSection(SmiteOptions.Section));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.Section));
builder.Services.Configure<CollectionOptions>(builder.Configuration.GetSection(CollectionOptions.Section));

builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddHttpClient(SmiteSessionManager.HttpClientName, (sp, http) =>
{
    var o = sp.GetRequiredService<IOptions<SmiteOptions>>().Value;
    http.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
    http.Timeout = TimeSpan.FromSeconds(o.RequestTimeoutSeconds);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("SmiteData/1.0");
});

builder.Services.AddSingleton(sp =>
{
    var path = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Path;
    var env = sp.GetRequiredService<IHostEnvironment>();
    return new SmiteDb(Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path));
});
builder.Services.AddSingleton<StaticDataRepository>();
builder.Services.AddSingleton<UsageRepository>();
builder.Services.AddSingleton<MatchRepository>();

builder.Services.AddSingleton<RequestBudget>();
builder.Services.AddSingleton<RequestGate>();
builder.Services.AddSingleton<SmiteSessionManager>();
builder.Services.AddSingleton<SmiteClient>();

builder.Services.AddSingleton<MatchCollector>();
builder.Services.AddSingleton<CollectionRunner>();
builder.Services.AddHostedService<CollectionScheduler>();

// SMITE 2
builder.Services.Configure<Smite2Options>(builder.Configuration.GetSection(Smite2Options.Section));
builder.Services.AddSingleton<ISmite2DataSource>(sp =>
{
    var name = sp.GetRequiredService<IOptions<Smite2Options>>().Value.Source;
    return name.ToLowerInvariant() switch
    {
        // TODO when we get the smite2.live API add the source class here like
        // "smite2live" => ActivatorUtilities.CreateInstance<Smite2LiveSource>(sp),
        "none" or "" => new UnconfiguredSmite2Source(),
        _ => throw new InvalidOperationException($"Unknown Smite2:Source '{name}'."),
    };
});
builder.Services.AddSingleton<Smite2Repository>();
builder.Services.AddSingleton<Smite2Collector>();
builder.Services.AddHostedService<Smite2SyncScheduler>();

builder.Services.AddProblemDetails();

// swagger is at /swagger, dev only
builder.Services.AddOpenApi();

var app = builder.Build();

// make any missing tables and load how many requests we already used today
var db = app.Services.GetRequiredService<SmiteDb>();
app.Logger.LogInformation("Using database {Path} (first start on a large existing DB may take a moment to add an index)", db.FullPath);
await db.InitializeAsync();
await app.Services.GetRequiredService<Smite2Repository>().InitializeAsync();
var budget = app.Services.GetRequiredService<RequestBudget>();
var today = budget.Snapshot().Day;
if (await app.Services.GetRequiredService<UsageRepository>().LoadAsync(today, default) is int usedToday)
    budget.Restore(today, usedToday);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o =>
    {
        o.SwaggerEndpoint("/openapi/v1.json", "SmiteData API");
        o.DocumentTitle = "SmiteData API";
    });
}

app.MapSmiteEndpoints();
app.MapSmite2Endpoints();
app.Run();

public partial class Program;

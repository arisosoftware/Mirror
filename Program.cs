using System.Data;
using mirror.Handlers;
using mirror.Models;
using mirror.Services;
using Npgsql;
using Dapper;

var builder = WebApplication.CreateBuilder(args);

// Let Dapper map snake_case columns (task_type) to PascalCase props (TaskType).
DefaultTypeMap.MatchNamesWithUnderscores = true;

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddScoped<IDbConnection>(sp =>
{
    var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString("Mirror");
    return new NpgsqlConnection(cs);
});

// Keyed handlers (routing by tasks.next_handler)
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzFetchHandler>("fetcher-discuz:v1");
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzListParser>("parser-discuz-list:v1");

// Worker definitions (handler + concurrency)
var defs = builder.Configuration.GetSection("Workers").Get<List<WorkerDefinition>>() ??
    new List<WorkerDefinition>
    {
        new("fetcher-discuz:v1", 1),
        new("parser-discuz-list:v1", 1)
    };
builder.Services.AddSingleton<IEnumerable<WorkerDefinition>>(defs);

builder.Services.AddSingleton<TaskHasher>();
builder.Services.AddSingleton<SqlStatements>();
builder.Services.AddHostedService<WorkerOrchestrator>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseDefaultFiles(); // serves wwwroot/index.html at "/"
app.UseStaticFiles();
app.MapControllers();

app.Run();

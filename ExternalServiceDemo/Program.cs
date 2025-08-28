using Humanizer;
using Microsoft.AspNetCore.Http.HttpResults;
using Serilog;
using System.Linq;

var builder = WebApplication.CreateBuilder(args);

// Configure Serilog as early as possible
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .CreateLogger();

// Add Serilog as the logging provider
builder.Host.UseSerilog();

var app = builder.Build();

app.MapGet("/ext-service/list", async () => {
    Log.Information("Received get list request");
    await Task.Delay(100); // simulate some processing time
    var result = Enumerable.Range(1, 5).Select(i => new { Id = Guid.NewGuid(), Title = $"Item {i}", Status = "New" });
    return Results.Ok(result);
});
app.MapPost("/ext-service/{id:guid}", async (Guid id, UpdateDto dto) => {
    Log.Information($"Received add request with Id:{id}, Data:{dto}");
    await Task.Delay(100); // simulate some processing time
    return Results.Accepted();
});
app.MapPut("/ext-service/{id:guid}", async (Guid id, UpdateDto dto) => {
    Log.Information($"Received update request with Id:{id}, Data:{dto}");
    await Task.Delay(100); // simulate some processing time
    return Results.Accepted();
});
app.MapDelete("/ext-service/{id:guid}", async (Guid id) => {
    Log.Information($"Received delete request with Id:{id}");
    await Task.Delay(100); // simulate some processing time
    return Results.Accepted();
});

try {
    Log.Information("Starting ServiceURL application");
    app.Run();
} catch (Exception ex) {
    Log.Fatal(ex, "Application terminated unexpectedly");
} finally {
    Log.CloseAndFlush();
}

public record UpdateDto(string? Title, string? Status);

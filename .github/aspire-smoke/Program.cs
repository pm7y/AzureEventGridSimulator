// Starts the simulator from an AppHost, the way the hosting package's README shows, and publishes
// an event to it. The dashboard is left on, because its web server is part of what can break.
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

const string Simulator = "eventgrid";
const string Topic = "orders";
const int Port = 60101;

var builder = DistributedApplication.CreateBuilder(args);
builder.AddAzureEventGridSimulator(Simulator).AddTopic(Topic, Port);

using var app = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));

await app.StartAsync(timeout.Token);

try
{
    await app.ResourceNotifications.WaitForResourceHealthyAsync(Topic, timeout.Token);

    using var client = new HttpClient();
    using var response = await client.PostAsJsonAsync(
        $"https://localhost:{Port}/api/events",
        new[]
        {
            new
            {
                id = "smoke-test",
                subject = "/orders/1",
                eventType = "Order.Created",
                eventTime = DateTimeOffset.UtcNow,
                dataVersion = "1.0",
                data = new { total = 1 },
            },
        },
        timeout.Token
    );
    response.EnsureSuccessStatusCode();
}
catch
{
    Console.WriteLine($"Logs from '{Simulator}':");
    var logs = app.Services.GetRequiredService<ResourceLoggerService>();
    await foreach (var lines in logs.GetAllAsync(Simulator))
    {
        foreach (var line in lines)
        {
            Console.WriteLine(line.Content);
        }
    }

    throw;
}

await app.StopAsync();
Console.WriteLine($"PASSED on .NET {Environment.Version}");

# Azure Event Grid Simulator

![GitHub Workflow Status](https://img.shields.io/github/actions/workflow/status/pm7y/AzureEventGridSimulator/ci.yml)
![License](https://img.shields.io/github/license/pm7y/AzureEventGridSimulator)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Platform](https://img.shields.io/badge/platform-windows%20%7C%20macos%20%7C%20linux-lightgrey)

![NuGet Version](https://img.shields.io/nuget/v/AzureEventGridSimulator)
![NuGet Downloads](https://img.shields.io/nuget/dt/AzureEventGridSimulator)
![Docker Pulls](https://img.shields.io/docker/pulls/pmcilreavy/azureeventgridsimulator)
![Docker Image Size](https://img.shields.io/docker/image-size/pmcilreavy/azureeventgridsimulator)

![GitHub Stars](https://img.shields.io/github/stars/pm7y/AzureEventGridSimulator)
![GitHub contributors](https://img.shields.io/github/contributors-anon/pm7y/AzureEventGridSimulator)
![GitHub tag (latest SemVer)](https://img.shields.io/github/v/tag/pm7y/AzureEventGridSimulator?label=latest)
![GitHub all releases](https://img.shields.io/github/downloads/pm7y/AzureEventGridSimulator/total)
![Last Commit](https://img.shields.io/github/last-commit/pm7y/AzureEventGridSimulator)

A simulator that provides HTTPS endpoints to
mimic [Azure Event Grid](https://azure.microsoft.com/en-au/services/event-grid/) topics and subscribers. Compatible with
the `Azure.Messaging.EventGrid` SDK (and the legacy `Microsoft.Azure.EventGrid` client) and supports both EventGrid and
CloudEvents v1.0 schemas.

> **Note:** This simulator is intended for **local development and testing only**.

## Installation

### .NET Tool (Recommended)

Requires the .NET 10 runtime. If only a newer major version is installed, the tool rolls forward to it. See the
[.NET Tool](https://github.com/pm7y/AzureEventGridSimulator/wiki/DotNet-Tool) wiki page for details.

```bash
# Global install
dotnet tool install -g AzureEventGridSimulator
azure-eventgrid-simulator

# Or local install
dotnet new tool-manifest
dotnet tool install AzureEventGridSimulator
dotnet tool run azure-eventgrid-simulator
```

### Docker

```bash
docker pull pmcilreavy/azureeventgridsimulator:latest
```

### Binary

Download from [GitHub Releases](https://github.com/pm7y/AzureEventGridSimulator/releases).

## Local Development with Aspire

For an improved local development experience with Azure emulators and built-in observability, use .NET Aspire.
Install the Aspire CLI 17.0.0 first (`dotnet tool install --global Aspire.Cli --version 17.0.0`):

```bash
cd src
dotnet run --project AzureEventGridSimulator.AppHost
```

This starts the simulator along with Azure Storage (Azurite), Service Bus, Event Hubs, and SQL Server emulators. The
Aspire Dashboard provides distributed traces, logs, and metrics.

See the [Aspire](https://github.com/pm7y/AzureEventGridSimulator/wiki/Aspire) wiki page for details.

### Using the simulator from your own AppHost

The `AzureEventGridSimulator.Aspire.Hosting` package adds the simulator to any Aspire AppHost, as a container:

```csharp
var orders = builder
    .AddAzureEventGridSimulator("eventgrid")
    .AddTopic("orders", port: 60101, key: key)
    .WithWebhookSubscriber("api-webhook", api, path: "/api/events");

builder.AddProject<Projects.Publisher>("publisher").WithReference(orders).WaitFor(orders);
```

See the [package README](src/AzureEventGridSimulator.Aspire.Hosting/README.md) for subscribers and the settings a referencing application receives.

## Quick Start

Create an `appsettings.json` file:

```json
{
  "topics": [
    {
      "name": "MyTopic",
      "port": 60101,
      "key": "TheLocal+DevelopmentKey=",
      "subscribers": {
        "http": [
          {
            "name": "MySubscriber",
            "endpoint": "http://localhost:7071/api/MyFunction",
            "disableValidation": true
          }
        ]
      }
    }
  ]
}
```

Run the simulator, then post events:

```bash
curl -k -X POST "https://localhost:60101/api/events?api-version=2018-01-01" \
  -H "Content-Type: application/json" \
  -H "aeg-sas-key: TheLocal+DevelopmentKey=" \
  -d '[{"id":"1","subject":"/test","eventType":"Test","eventTime":"2024-01-01T00:00:00Z","data":{"message":"Hello"},"dataVersion":"1"}]'
```

## Dashboard

Access the built-in dashboard at `https://localhost:<port>/dashboard` to view event history and delivery status.

## Documentation

For detailed documentation, see the **[Wiki](https://github.com/pm7y/AzureEventGridSimulator/wiki)**:

- [Configuration](https://github.com/pm7y/AzureEventGridSimulator/wiki/Configuration) - Topics, subscribers, and app
  settings
- [HTTP Subscribers](https://github.com/pm7y/AzureEventGridSimulator/wiki/HTTP-Subscribers) - Webhook configuration
- [Service Bus Subscribers](https://github.com/pm7y/AzureEventGridSimulator/wiki/Service-Bus-Subscribers) - Azure
  Service Bus
- [Storage Queue Subscribers](https://github.com/pm7y/AzureEventGridSimulator/wiki/Storage-Queue-Subscribers) - Azure
  Storage Queues
- [Event Hub Subscribers](https://github.com/pm7y/AzureEventGridSimulator/wiki/Event-Hub-Subscribers) - Azure Event Hubs
- [Filtering](https://github.com/pm7y/AzureEventGridSimulator/wiki/Filtering) - Event filtering
- [Retry and Dead-Letter](https://github.com/pm7y/AzureEventGridSimulator/wiki/Retry-and-Dead-Letter) - Retry policies
- [Dashboard](https://github.com/pm7y/AzureEventGridSimulator/wiki/Dashboard) - Web-based monitoring
- [Docker](https://github.com/pm7y/AzureEventGridSimulator/wiki/Docker) - Container deployment
- [Schema Support](https://github.com/pm7y/AzureEventGridSimulator/wiki/Schema-Support) - EventGrid and CloudEvents
- [Architecture](https://github.com/pm7y/AzureEventGridSimulator/wiki/Architecture) - System design and internals

## Contributing

See the [Architecture](https://github.com/pm7y/AzureEventGridSimulator/wiki/Architecture) page for system design details
and the [Wiki](https://github.com/pm7y/AzureEventGridSimulator/wiki) for development guidelines.

## Star History

This is a small project but has seen steady growth over time. Thank you to everyone who has starred the repository!

[![Star History Chart](https://api.star-history.com/svg?repos=pm7y/AzureEventGridSimulator&type=date&legend=bottom-right)](https://www.star-history.com/#pm7y/AzureEventGridSimulator&type=date&legend=bottom-right)

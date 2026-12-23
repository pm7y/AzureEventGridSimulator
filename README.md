# Azure Event Grid Simulator

[![CI](https://img.shields.io/github/actions/workflow/status/pm7y/AzureEventGridSimulator/ci.yml?label=CI)](https://github.com/pm7y/AzureEventGridSimulator/actions/workflows/ci.yml)
[![NuGet Version](https://img.shields.io/nuget/v/AzureEventGridSimulator)](https://www.nuget.org/packages/AzureEventGridSimulator)
[![NuGet Downloads](https://img.shields.io/nuget/dt/AzureEventGridSimulator)](https://www.nuget.org/packages/AzureEventGridSimulator)
[![Docker Pulls](https://img.shields.io/docker/pulls/pmcilreavy/azureeventgridsimulator)](https://hub.docker.com/r/pmcilreavy/azureeventgridsimulator)
[![License](https://img.shields.io/github/license/pm7y/AzureEventGridSimulator)](https://github.com/pm7y/AzureEventGridSimulator/blob/master/LICENSE)

A local emulator for [Azure Event Grid](https://learn.microsoft.com/azure/event-grid/overview) custom topics. Publish
events with the `Azure.Messaging.EventGrid` SDK or plain HTTPS, and the simulator filters, delivers and retries them
like Azure does. You don't need an Azure subscription.

![The dashboard, showing events, the delivery status for each subscriber and one event's details](https://raw.githubusercontent.com/pm7y/AzureEventGridSimulator/master/docs/images/dashboard.png)

- **Subscribers:** webhooks, Service Bus queues and topics, Storage Queues and Event Hubs
- **Schemas:** Event Grid and CloudEvents v1.0
- **Filtering:** event type, subject and advanced filters
- **Retries:** Azure's backoff schedule, with optional dead-lettering to local files
- **Authentication:** SAS keys and tokens, checked on every topic that has a `key`
- **Dashboard:** every event, its payload and its delivery status
- **Runs on:** Windows, macOS and Linux, as a .NET tool, a Docker image or an Aspire resource

> **Note:** The simulator is for **local development and testing only**.

## Quick Start

### 1. Create an `appsettings.json` file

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

### 2. Run the simulator from the same folder

With the .NET 10 SDK or later:

```bash
dotnet dev-certs https --trust
dotnet tool install -g AzureEventGridSimulator
azure-eventgrid-simulator
```

Prefer a container? See [Run with Docker](#run-with-docker).

### 3. Publish an event

```csharp
var client = new EventGridPublisherClient(
    new Uri("https://localhost:60101/api/events"),
    new AzureKeyCredential("TheLocal+DevelopmentKey="));

await client.SendEventAsync(
    new EventGridEvent("/orders/1", "Order.Created", "1.0", new { orderId = 1 }));
```

Or with curl:

```bash
curl -k -X POST "https://localhost:60101/api/events?api-version=2018-01-01" \
  -H "Content-Type: application/json" \
  -H "aeg-sas-key: TheLocal+DevelopmentKey=" \
  -d '[{"id":"1","subject":"/test","eventType":"Test","eventTime":"2024-01-01T00:00:00Z","data":{"message":"Hello"},"dataVersion":"1"}]'
```

### 4. See what happened

Open `https://localhost:60101/dashboard`. If nothing is listening at the subscriber's endpoint yet, the event shows as
retrying.

## Installation

| Option | How |
| ------ | --- |
| .NET tool | `dotnet tool install -g AzureEventGridSimulator` ([guide](https://github.com/pm7y/AzureEventGridSimulator/wiki/DotNet-Tool)) |
| Docker | `docker pull pmcilreavy/azureeventgridsimulator:latest` ([guide](https://github.com/pm7y/AzureEventGridSimulator/blob/master/docker/README.md)) |
| Aspire | `dotnet add package AzureEventGridSimulator.Aspire.Hosting` ([guide](https://github.com/pm7y/AzureEventGridSimulator/blob/master/src/AzureEventGridSimulator.Aspire.Hosting/README.md)) |
| Binary | [GitHub Releases](https://github.com/pm7y/AzureEventGridSimulator/releases) |

The .NET tool requires the .NET 10 runtime. If only a newer major version is installed, the tool rolls forward to it.

## Run with Docker

The container needs a certificate for HTTPS, so export your .NET developer certificate first. Run this from the folder
with the `appsettings.json` from the [Quick Start](#quick-start):

```bash
mkdir -p certs
dotnet dev-certs https --export-path ./certs/eventgrid.pfx --password password123
chmod a+r ./certs/eventgrid.pfx

docker run --rm \
  -p 127.0.0.1:60101:60101 \
  -v "$(pwd)/certs:/certs:ro" \
  -v "$(pwd)/appsettings.json:/config/appsettings.json:ro" \
  -e ASPNETCORE_Kestrel__Certificates__Default__Path=/certs/eventgrid.pfx \
  -e ASPNETCORE_Kestrel__Certificates__Default__Password=password123 \
  -e AEGS_ConfigFile=/config/appsettings.json \
  pmcilreavy/azureeventgridsimulator:latest
```

From inside the container, `localhost` is the container itself. To reach a subscriber on your machine with Docker
Desktop, use `http://host.docker.internal:7071/api/MyFunction` as the endpoint. The
[Docker guide](https://github.com/pm7y/AzureEventGridSimulator/blob/master/docker/README.md) covers Compose and more.

## Aspire

The `AzureEventGridSimulator.Aspire.Hosting` package adds the simulator to any Aspire AppHost, as a container:

```csharp
var orders = builder
    .AddAzureEventGridSimulator("eventgrid")
    .AddTopic("orders", port: 60101, key: key)
    .WithWebhookSubscriber("api-webhook", api, path: "/api/events");

builder.AddProject<Projects.Publisher>("publisher").WithReference(orders).WaitFor(orders);
```

See the [package README](https://github.com/pm7y/AzureEventGridSimulator/blob/master/src/AzureEventGridSimulator.Aspire.Hosting/README.md)
for the other subscribers and the settings a referencing application receives.

## How it compares

Some emulators cover many Azure services in one container, Event Grid included. This one only does Event Grid custom
topics.

| Custom topics | This simulator | [floci-az](https://floci.io/floci-az/services/event-grid/) | [LocalStack for Azure](https://docs.localstack.cloud/azure/services/event-grid/) |
| --- | --- | --- | --- |
| Subscribers | Webhook, Service Bus, Storage Queue, Event Hubs | Webhook | Webhook, Service Bus, Storage Queue, Event Hubs |
| Retries | Yes | Yes | No |
| Dead-lettering | Local files | Blob Storage | No |
| Advanced filters | Yes | Accepted, not evaluated | Yes |
| Checks the access key | Yes | No | Yes, 401 without one |
| Create topics through Azure's management API | No, uses a config file | Yes | Yes |

_From each project's documentation, December 2026._

Choose one of the others if you create topics with Bicep or Terraform, or want several Azure services from one
container. LocalStack also raises system topic events, such as blob created, which this simulator doesn't. See
[Known Limitations](https://github.com/pm7y/AzureEventGridSimulator/wiki/Known-Limitations) for everything else that
differs from Azure.

## Documentation

The **[Wiki](https://github.com/pm7y/AzureEventGridSimulator/wiki)** has the details:

- [Configuration](https://github.com/pm7y/AzureEventGridSimulator/wiki/Configuration) - Topics, subscribers and app
  settings
- [HTTP](https://github.com/pm7y/AzureEventGridSimulator/wiki/HTTP-Subscribers),
  [Service Bus](https://github.com/pm7y/AzureEventGridSimulator/wiki/Service-Bus-Subscribers),
  [Storage Queue](https://github.com/pm7y/AzureEventGridSimulator/wiki/Storage-Queue-Subscribers) and
  [Event Hub](https://github.com/pm7y/AzureEventGridSimulator/wiki/Event-Hub-Subscribers) subscribers
- [Filtering](https://github.com/pm7y/AzureEventGridSimulator/wiki/Filtering) - Event type, subject and advanced filters
- [Retry and Dead-Letter](https://github.com/pm7y/AzureEventGridSimulator/wiki/Retry-and-Dead-Letter) - Retry policies
- [Schema Support](https://github.com/pm7y/AzureEventGridSimulator/wiki/Schema-Support) - Event Grid and CloudEvents
- [Dashboard](https://github.com/pm7y/AzureEventGridSimulator/wiki/Dashboard) - Features, API and security
- [Troubleshooting](https://github.com/pm7y/AzureEventGridSimulator/wiki/Troubleshooting) - Common problems and fixes
- [Architecture](https://github.com/pm7y/AzureEventGridSimulator/wiki/Architecture) - System design and internals

## Contributing

Bug reports and feature requests are welcome in
[Issues](https://github.com/pm7y/AzureEventGridSimulator/issues). To work on the code, start with the
[contributing guide](https://github.com/pm7y/AzureEventGridSimulator/blob/master/.github/CONTRIBUTING.md).

The repository has its own AppHost, which runs the simulator with the Azure Storage (Azurite), Service Bus, Event Hubs
and SQL Server emulators. Install the Aspire CLI 17.0.2 first
(`dotnet tool install --global Aspire.Cli --version 17.0.2`):

```bash
cd src
dotnet run --project AzureEventGridSimulator.AppHost
```

See the [Aspire](https://github.com/pm7y/AzureEventGridSimulator/wiki/Aspire) wiki page for details.

If the simulator saves you some time, a star helps other people find it.

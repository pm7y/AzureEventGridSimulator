using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Asp.Versioning;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Domain.Commands;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Dashboard;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Domain.Services.Retry;
using AzureEventGridSimulator.Infrastructure;
using AzureEventGridSimulator.Infrastructure.Dashboard;
using AzureEventGridSimulator.Infrastructure.Extensions;
using AzureEventGridSimulator.Infrastructure.Mediator;
using AzureEventGridSimulator.Infrastructure.Middleware;
using AzureEventGridSimulator.Infrastructure.Settings;
using Microsoft.AspNetCore.Diagnostics;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Hosting;

[assembly: InternalsVisibleTo("AzureEventGridSimulator.Tests")]

namespace AzureEventGridSimulator;

public class Program
{
    public static async Task Main(string[] args)
    {
        try
        {
            // Build it and fire it up
            var app = CreateWebHostBuilder(args).Build();

            // First, so an exception from anywhere in the pipeline gets an Azure-style 500
            // rather than an empty 500 (or the developer exception page in Development)
            app.UseExceptionHandler(
                new ExceptionHandlerOptions { ExceptionHandler = WriteUnhandledExceptionResponse }
            );

            app.UseSerilogRequestLogging(options =>
            {
                options.GetLevel = (_, _, _) => LogEventLevel.Debug;
            });

#if ASPIRE_ENABLED
            // Aspire health checks (/health, /alive) must run before the Event Grid middleware,
            // which answers every path it doesn't recognise with a 404
            app.MapDefaultEndpoints();
#endif

            app.UseEventGridMiddleware();

            // Conditionally enable dashboard based on settings
            var simulatorSettings = app.Services.GetRequiredService<SimulatorSettings>();
            if (simulatorSettings.DashboardEnabled)
            {
                app.UseDashboard();
            }

            app.UseRouting();
            app.MapControllers();

            if (simulatorSettings.DashboardEnabled)
            {
                app.MapDashboardEndpoints();
            }

            await StartSimulator(app);
        }
        // HostAbortedException is how host-resolving tooling (HostFactoryResolver) stops Main
        // once it has the built host; it isn't a failed start, so let it propagate.
        catch (Exception ex) when (ex is not HostAbortedException)
        {
            Log.Fatal(ex, "Failed to start the Azure Event Grid Simulator");
            Environment.ExitCode = 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    /// <summary>
    ///     Writes the response for a request that threw an exception nothing else handled. The
    ///     exception handler middleware has already logged the exception and cleared the response.
    ///     Requests Kestrel itself rejects keep Kestrel's status and empty body.
    /// </summary>
    internal static Task WriteUnhandledExceptionResponse(HttpContext context)
    {
        // Kestrel throws BadHttpRequestException for requests it rejects, such as a 413 for a body
        // over MaxRequestBodySize or a 408 for one that arrives too slowly. Keep that status: a 500
        // would also make Azure SDK clients retry a request that can never succeed.
        if (
            context.Features.Get<IExceptionHandlerFeature>()?.Error
            is BadHttpRequestException rejection
        )
        {
            context.Response.StatusCode = rejection.StatusCode;
            return Task.CompletedTask;
        }

        return context.WriteErrorResponse(
            HttpStatusCode.InternalServerError,
            $"The simulator encountered an unexpected error while processing the request.{context.GenerateReportSuffix()}",
            null
        );
    }

    public static async Task StartSimulator(WebApplication host, CancellationToken token = default)
    {
        try
        {
            await host.StartAsync(token).ConfigureAwait(false);
            await OnApplicationStarted(host, host.Lifetime).ConfigureAwait(false);
            await host.WaitForShutdownAsync(token).ConfigureAwait(false);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task OnApplicationStarted(
        IApplicationBuilder app,
        IHostApplicationLifetime lifetime
    )
    {
        try
        {
            Log.Verbose("Started");

            var simulatorSettings = app.ApplicationServices.GetRequiredService<SimulatorSettings>();

            if (simulatorSettings.Topics.Length == 0)
            {
                DisplayConfigurationHelp();
                lifetime.StopApplication();
                return;
            }

            if (simulatorSettings.Topics.All(o => o.Disabled))
            {
                Log.Fatal(
                    "All of the configured topics are disabled. The application will now exit"
                );
                Environment.ExitCode = 1;
                lifetime.StopApplication();
                return;
            }

            var mediator = app.ApplicationServices.GetRequiredService<IMediator>();

            // Pass the stopping token so Ctrl-C isn't held up by a subscriber that doesn't answer.
            // This waits for the first attempts only: SubscriptionValidationRetryService runs the rest
            await mediator.Send(
                new ValidateAllSubscriptionsCommand(),
                lifetime.ApplicationStopping
            );

            // Log all configured subscribers
            foreach (var topic in simulatorSettings.Topics.Where(t => !t.Disabled))
            {
                var allSubscribers = topic.Subscribers.All.ToList();
                Log.Information(
                    "Topic '{TopicName}' (port {Port}) has {Count} subscriber(s)",
                    topic.Name,
                    topic.Port,
                    allSubscribers.Count
                );

                foreach (var sub in allSubscribers)
                {
                    Log.Information(
                        "  - {SubscriberName} ({SubscriberType}){Disabled}",
                        sub.Name,
                        sub.SubscriberType,
                        sub.Disabled ? " [DISABLED]" : ""
                    );
                }
            }

            // Log dashboard availability
            // Note: Validation ensures DashboardPort is set or at least one topic is enabled
            if (simulatorSettings.DashboardEnabled)
            {
                var dashboardPort = simulatorSettings.DashboardPort
                    ?? simulatorSettings.Topics.First(t => !t.Disabled).Port;

                Log.Information(
                    "Dashboard available at https://localhost:{Port}/dashboard",
                    dashboardPort
                );
            }

            Log.Information("It's alive !");
        }
        catch (Exception e)
        {
            Log.Fatal(e, "It died !");
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }

    private static void DisplayConfigurationHelp()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        Console.WriteLine();
        Console.WriteLine($"Azure Event Grid Simulator v{version}");
        Console.WriteLine(new string('=', 50));
        Console.WriteLine();
        Console.WriteLine(
            "No topics configured. To get started, provide configuration using one of these methods:"
        );
        Console.WriteLine();
        Console.WriteLine("1. Create an appsettings.json file in the current directory:");
        Console.WriteLine();
        Console.WriteLine("   {");
        Console.WriteLine("     \"topics\": [");
        Console.WriteLine("       {");
        Console.WriteLine("         \"name\": \"MyTopic\",");
        Console.WriteLine("         \"port\": 60101,");
        Console.WriteLine("         \"key\": \"MyAccessKey=\",");
        Console.WriteLine("         \"subscribers\": [");
        Console.WriteLine("           {");
        Console.WriteLine("             \"name\": \"MySubscriber\",");
        Console.WriteLine("             \"endpoint\": \"https://localhost:5000/api/events\",");
        Console.WriteLine("             \"disableValidation\": true");
        Console.WriteLine("           }");
        Console.WriteLine("         ]");
        Console.WriteLine("       }");
        Console.WriteLine("     ]");
        Console.WriteLine("   }");
        Console.WriteLine();
        Console.WriteLine("2. Use the --ConfigFile argument to specify a config file path:");
        Console.WriteLine();
        Console.WriteLine("   azure-eventgrid-simulator --ConfigFile=/path/to/config.json");
        Console.WriteLine();
        Console.WriteLine("3. Use environment variables with the AEGS_ prefix:");
        Console.WriteLine();
        Console.WriteLine(
            "   AEGS_topics__0__name=MyTopic AEGS_topics__0__port=60101 azure-eventgrid-simulator"
        );
        Console.WriteLine();
        Console.WriteLine(
            "For more information, visit: https://github.com/pm7y/AzureEventGridSimulator"
        );
        Console.WriteLine();
    }

    private static WebApplicationBuilder CreateWebHostBuilder(string[] args)
    {
        // Set up basic Console logger we can use to log to until we've finished building everything
        Log.Logger = CreateBasicConsoleLogger();

        // First thing's first. Build the configuration.
        var configuration = BuildConfiguration(args);

        // Configure the web host builder
        return ConfigureWebHost(args, configuration);
    }

    private static ReloadableLogger CreateBasicConsoleLogger()
    {
        return new LoggerConfiguration()
            .MinimumLevel.Is(LogEventLevel.Verbose)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Error)
            .MinimumLevel.Override("System", LogEventLevel.Error)
            .WriteTo.Console()
            .CreateBootstrapLogger();
    }

    private static IConfigurationRoot BuildConfiguration(string[] args)
    {
        var environmentAndCommandLineConfiguration = new ConfigurationBuilder()
            .AddEnvironmentVariablesAndCommandLine(args)
            .Build();

        var environmentName = environmentAndCommandLineConfiguration.EnvironmentName();

        var builder = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", true, false)
            .AddJsonFile($"appsettings.{environmentName}.json", true, false)
            .AddCustomSimulatorConfigFileIfSpecified(environmentAndCommandLineConfiguration)
            .AddEnvironmentVariablesAndCommandLine(args)
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AEGS_Serilog__Using__0"] = "Serilog.Sinks.Console",
                    ["AEGS_Serilog__Using__1"] = "Serilog.Sinks.File",
                    ["AEGS_Serilog__Using__2"] = "Serilog.Sinks.Seq",
                }
            );

        return builder.Build();
    }

    private static WebApplicationBuilder ConfigureWebHost(
        string[] args,
        IConfiguration configuration
    )
    {
        var builder = WebApplication.CreateBuilder(args);

        // Serilog replaces the default logging providers. Clear them before AddServiceDefaults()
        // so that, under Aspire, the OpenTelemetry logger provider it registers survives.
        builder.Logging.ClearProviders();

#if ASPIRE_ENABLED
        // Add Aspire service defaults (OpenTelemetry, health checks, service discovery)
        builder.AddServiceDefaults();
#endif

        builder.Services.AddSimulatorSettings(configuration);
        builder.Services.AddMediator(Assembly.GetExecutingAssembly());

        // Register TimeProvider for testability
        builder.Services.AddSingleton(TimeProvider.System);

        // Register event schema services (stateless, can be singletons)
        builder.Services.AddSingleton<EventSchemaDetector>();
        builder.Services.AddSingleton<EventGridSchemaParser>();
        builder.Services.AddSingleton<CloudEventSchemaParser>();
        builder.Services.AddSingleton<EventSchemaParserFactory>();
        builder.Services.AddSingleton<EventGridSchemaFormatter>();
        builder.Services.AddSingleton<CloudEventSchemaFormatter>();
        builder.Services.AddSingleton<EventSchemaFormatterFactory>();

        // Register validation services (routing and validation pipeline)
        builder.Services.AddEventGridValidation();

        // Register delivery services
        builder.Services.AddSingleton<DeliveryPropertyResolver>();
        builder.Services.AddSingleton<ServiceBusEventDeliveryService>();
        builder.Services.AddSingleton<StorageQueueEventDeliveryService>();
        builder.Services.AddSingleton<EventHubEventDeliveryService>();
        builder.Services.AddSingleton<HttpEventDeliveryService>();

        // Register retry and dead-letter services
        builder.Services.AddSingleton<RetryScheduler>();
        builder.Services.AddSingleton<IDeliveryQueue, InMemoryDeliveryQueue>();
        builder.Services.AddSingleton<DeadLetterService>();
        builder.Services.AddHostedService<RetryDeliveryBackgroundService>();

        // Register dashboard services
        AddEventHistoryServices(builder.Services);

        // One named client for webhook delivery and subscription validation, so the timeout
        // and the optional certificate bypass below apply to both
        var httpClientBuilder = builder.Services.AddHttpClient(Constants.HttpClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(60)
        );
        if (configuration.GetValue<bool>("dangerousAcceptAnyServerCertificateValidator"))
        {
            Log.Warning(
                "DangerousAcceptAnyServerCertificateValidator is enabled. This should only be used for testing purposes"
            );
            httpClientBuilder.ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback =
                        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                }
            );
        }

        builder.Services.AddScoped<SasKeyValidator>();
        builder.Services.AddSingleton<ValidationIpAddressProvider>();
        builder.Services.AddSingleton<SubscriptionValidationRetryService>();
        builder.Services.AddHostedService(sp =>
            sp.GetRequiredService<SubscriptionValidationRetryService>()
        );

        builder
            .Services.AddControllers(options =>
            {
                options.EnableEndpointRouting = false;
            })
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.WriteIndented = true;
            });

        builder
            .Services.AddApiVersioning(options =>
            {
                options.DefaultApiVersion = new ApiVersion(
                    DateOnly.Parse(Constants.SupportedApiVersion, CultureInfo.InvariantCulture)
                );
                options.AssumeDefaultVersionWhenUnspecified = true;
                // Don't auto-add api-supported-versions header - we add it manually where needed to match Azure behavior
                options.ReportApiVersions = false;
            })
            .AddMvc();

#if ASPIRE_ENABLED
        // Also pass Serilog events on to the OpenTelemetry logger provider from AddServiceDefaults()
        const bool writeToProviders = true;
#else
        const bool writeToProviders = false;
#endif
        builder.Host.UseSerilog(
            (context, loggerConfiguration) =>
            {
                var hasAtLeastOneLogSinkBeenConfigured =
                    context
                        .Configuration.GetSection("Serilog:WriteTo")
                        .GetChildren()
                        .ToArray()
                        .Length != 0;

                loggerConfiguration
                    .Enrich.FromLogContext()
                    .Enrich.WithProperty("MachineName", Environment.MachineName)
                    .Enrich.WithProperty("Environment", context.Configuration.EnvironmentName())
                    .Enrich.WithProperty("Application", nameof(AzureEventGridSimulator))
                    .Enrich.WithProperty(
                        "Version",
                        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0"
                    )
                    // The sensible defaults
                    .MinimumLevel.Is(LogEventLevel.Information)
                    .MinimumLevel.Override("Microsoft", LogEventLevel.Error)
                    .MinimumLevel.Override("System", LogEventLevel.Error)
                    // Override defaults from settings if any
                    .ReadFrom.Configuration(context.Configuration)
                    .WriteTo.Conditional(
                        _ => !hasAtLeastOneLogSinkBeenConfigured,
                        sinkConfiguration => sinkConfiguration.Console()
                    );
            },
            writeToProviders: writeToProviders
        );

        builder.Configuration.AddConfiguration(configuration);
        builder.WebHost.UseKestrel(options =>
        {
            // Mask topic keys, connection strings, passwords and delivery property values (the
            // configuration includes the AEGS_ and ASPNETCORE_ environment variables)
            var debugView = ((IConfigurationRoot)configuration)
                .GetDebugView(context =>
                    SecretRedactor.IsSecretKey(context.Path) ? "***" : context.Value ?? string.Empty
                )
                .Normalize();
            // ReSharper disable once TemplateIsNotCompileTimeConstantProblem
            Log.Verbose(debugView);

            options.ConfigureSimulatorCertificate();

            foreach (var port in GetListenPorts(options.ApplicationServices.SimulatorSettings()))
            {
                options.Listen(IPAddress.Any, port, listenOptions => listenOptions.UseHttps());
            }
        });

        return builder;
    }

    /// <summary>
    ///     Registers the dashboard's event history. When the dashboard is disabled nothing reads
    ///     the history, so a <see cref="NullEventHistoryService" /> that records nothing is used.
    /// </summary>
    /// <remarks>
    ///     The choice is made when the service is first resolved, not here: the settings bound by
    ///     AddSimulatorSettings aren't in scope, and tests replace the SimulatorSettings singleton
    ///     after this registration.
    /// </remarks>
    internal static void AddEventHistoryServices(IServiceCollection services)
    {
        services.AddSingleton<EventHistoryStore>();
        services.AddSingleton<IEventHistoryService>(sp =>
            sp.GetRequiredService<SimulatorSettings>().DashboardEnabled
                ? ActivatorUtilities.CreateInstance<EventHistoryService>(sp)
                : new NullEventHistoryService()
        );
    }

    /// <summary>
    ///     The ports Kestrel listens on over HTTPS: the port of each enabled topic, plus the
    ///     dedicated dashboard port when one is configured.
    /// </summary>
    internal static IEnumerable<int> GetListenPorts(SimulatorSettings settings)
    {
        var ports = settings.Topics.Where(t => !t.Disabled).Select(t => t.Port);

        if (settings.DashboardEnabled && settings.DashboardPort is { } dashboardPort)
        {
            ports = ports.Append(dashboardPort);
        }

        // The dashboard port may also be a topic's port, and Kestrel can't listen on a port twice
        return ports.Distinct();
    }
}

# OpenTelemetry.Instrumentation.MongoDbClient

[![codecov](https://codecov.io/gh/DevComputaria/OpenTelemetry.Instrumentation.MongoDbClient/branch/main/graph/badge.svg)](https://codecov.io/gh/DevComputaria/OpenTelemetry.Instrumentation.MongoDbClient)

This project provides auto-instrumentation for the MongoDB client using OpenTelemetry. It allows developers to easily integrate tracing capabilities into their applications that use MongoDB, enabling better observability and monitoring.

## Features

- Automatic tracing of MongoDB operations.
- Configuration options to enable or disable specific features.
- Integration with OpenTelemetry for seamless observability.
- MongoDB operation metrics collection.
- Support for filtering and enriching telemetry data.

## Getting Started

### Prerequisites

- .NET 8 SDK or later
- MongoDB.Driver NuGet package (version 2.22.0 or later recommended for .NET 8)

### Installation

To install the MongoDB client instrumentation, add the following package references to your project:

```xml
<PackageReference Include="OpenTelemetry.Instrumentation.MongoDbClient" Version="1.0.0" />
<PackageReference Include="MongoDB.Driver" Version="2.22.0" />
```

### Usage

#### Tracing Configuration

Configure the tracer provider to include MongoDB client instrumentation:

```csharp
using OpenTelemetry;
using OpenTelemetry.Trace;

var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .AddMongoDbClientInstrumentation(options =>
    {
        // Configure options here
    })
    .Build();
```

Configure each `MongoClientSettings` once, before creating the client. The instrumentation then
creates and ends spans automatically for MongoDB commands; no manual tracing is needed around each
operation. The MongoDB .NET driver's event subscription is configured per client, so registering the
provider alone does not instrument clients.

```csharp
using MongoDB.Driver;
using OpenTelemetry.Instrumentation.MongoDbClient;

var settings = MongoClientSettings.FromConnectionString("mongodb://localhost:27017");
MongoDbInstrumentation.ConfigureClientSettings(settings);
var client = new MongoClient(settings);
```

The options configured on the tracer provider (filter, enrichment, exception recording and command
text capture) apply to these clients.

#### Metrics Configuration

Configure the meter provider to collect MongoDB client metrics:

```csharp
using OpenTelemetry;
using OpenTelemetry.Metrics;

var meterProvider = Sdk.CreateMeterProviderBuilder()
    .AddMongoDbClientInstrumentation(options =>
    {
        options.Filter = (command, database, collection) => collection != "sensitive_data";
    })
    .Build();
```

Configure each MongoDB client as shown above, even when using metrics without tracing. Command
durations are recorded for successful and failed operations independently of tracing and sampling.
The metrics filter is independent of the tracing filter and receives the command, database, and
collection names.

#### Advanced Configuration Options

##### Filtering Operations

You can filter which MongoDB operations generate telemetry:

```csharp
.AddMongoDbClientInstrumentation(options =>
{
    options.Filter = (command, database, collection) =>
    {
        // Skip tracing for certain collections
        if (collection == "sensitive_data")
            return false;
            
        // Skip specific commands
        if (command == "isMaster")
            return false;
            
        return true;
    };
})
```

> **Note**: Filtering allows you to reduce the volume of telemetry data by excluding operations you don't need to monitor.

##### Enriching Spans with Custom Attributes

Add custom attributes to your MongoDB operation spans:

```csharp
.AddMongoDbClientInstrumentation(options =>
{
    options.EnrichActivity = (activity, command, database, collection) =>
    {
        // Add custom attributes
        activity.SetTag("tenant.id", GetCurrentTenantId());
        activity.SetTag("environment", "production");
        
        // You can add attributes based on the operation details
        if (collection == "users")
        {
            activity.SetTag("user.operation", true);
        }
    };
})
```

> **Note**: Enrichment enables you to add business context to your telemetry data, making it more valuable for troubleshooting and analysis.

##### Recording Exceptions

Configure whether and how exceptions are recorded:

```csharp
.AddMongoDbClientInstrumentation(options =>
{
    // Enable capturing of exceptions as span events
    options.RecordException = true;
})
```

> **Note**: Recording exceptions provides valuable information for diagnosing failures, but may increase the size of your telemetry data.

##### Complete Example

Here's a complete example combining multiple configuration options:

```csharp
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;
using OpenTelemetry.Instrumentation.MongoDbClient;

// Create shared resource
var resource = ResourceBuilder.CreateDefault()
    .AddService("MyServiceName", serviceVersion: "1.0.0")
    .AddAttributes(new Dictionary<string, object>
    {
        ["deployment.environment"] = "production"
    });

// Configure tracing
var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .SetResourceBuilder(resource)
    .AddMongoDbClientInstrumentation(options =>
    {
        options.RecordException = true;
        
        options.Filter = (command, database, collection) => 
            collection != "sensitive_data";
            
        options.EnrichActivity = (activity, command, database, collection) =>
        {
            activity.SetTag("db.operation.priority", 
                command == "find" ? "high" : "normal");
        };
    })
    .AddConsoleExporter()
    .Build();

// Configure metrics
var meterProvider = Sdk.CreateMeterProviderBuilder()
    .SetResourceBuilder(resource)
    .AddMongoDbClientInstrumentation()
    .AddConsoleExporter()
    .Build();

// Your application code that uses MongoDB
var settings = MongoClientSettings.FromConnectionString("mongodb://localhost:27017");
MongoDbInstrumentation.ConfigureClientSettings(settings);
var client = new MongoClient(settings);
var database = client.GetDatabase("mydb");
var collection = database.GetCollection<BsonDocument>("mycollection");
var result = collection.Find(FilterDefinition<BsonDocument>.Empty).ToList();

// Clean up providers when done
tracerProvider.Dispose();
meterProvider.Dispose();
```

Use the configured MongoDB client as usual; spans are created for its database operations.

When an application owns a provider and may dispose it concurrently, route all disposal through a
single owner. For example, an owner with a `TracerProvider? provider` field can use:

```csharp
System.Threading.Interlocked.Exchange(ref provider, null)?.Dispose();
```

Do not also dispose the same provider through other references. Providers managed by dependency
injection should be disposed by the container.

### Compatibility

This instrumentation package has been tested with the following MongoDB driver versions:

| MongoDB.Driver Version | .NET Version | Compatibility Status |
|------------------------|--------------|----------------------|
| 2.22.0+                | .NET 8.0+    | Fully supported      |
| 2.19.0 - 2.21.0        | .NET 8.0+    | Supported            |
| 2.15.0 - 2.18.0        | .NET 6.0+    | Limited support*     |

*Limited support means basic functionality works but some advanced features may not be available.

### Test coverage

The CI runs the .NET tests with AltCover and uploads an OpenCover report for each OS and framework, as well as sending it to Codecov. The report covers the instrumentation assembly, not the test or dependency assemblies.

To reproduce the coverage run locally:

```shell
dotnet test test/OpenTelemetry.Instrumentation.MongoDbClient.Tests --configuration Release /p:AltCover=true '/p:AltCoverAssemblyExcludeFilter=^(?!OpenTelemetry[.]Instrumentation[.]MongoDbClient$)'
```

Tests use xUnit, Moq and FsCheck (property-based tests). The integration tests send real commands to MongoDB and check driver events, spans, and duration metrics for successful and failed operations. [Testcontainers](https://dotnet.testcontainers.org/) starts MongoDB automatically when Docker with Linux containers is available; set `MONGODB_TEST_CONNECTION_STRING` to use an existing server instead. With neither, these tests are reported as skipped, except in Linux CI, where they fail. The Windows CI job skips them.

Linux CI requires Docker and verifies that all four MongoDB integration tests passed. Windows still runs the remaining tests; hosted Windows runners do not provide Linux containers.

AltCover reports statement and branch coverage; these metrics do not establish MC/DC. No coverage threshold is currently enforced.

### Concurrency testing

The separate Coyote project explores 1,000 schedules per test, including command completion,
concurrent disposal and provider lifecycle. It must rewrite the test, library and sample assemblies before
running, using the .NET 8 Coyote host:

```shell
dotnet tool restore --tool-manifest dotnet-tools.json
dotnet build test/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests -c Release
output=test/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests/bin/Release/net8.0
coyote="${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.coyote.cli/1.8.0/tools/net8.0/any/coyote.dll"
dotnet "$coyote" rewrite "$output/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests.dll"
dotnet "$coyote" rewrite "$output/OpenTelemetry.Instrumentation.MongoDbClient.dll"
dotnet "$coyote" rewrite "$output/MongoDbClientSample.dll"
dotnet test test/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests -c Release --no-build --no-restore \
  /p:AltCover=true '/p:AltCoverAssemblyExcludeFilter=^(?!OpenTelemetry[.]Instrumentation[.]MongoDbClient$)'
python3 test/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests/verify_coverage.py \
  test/OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests/coverage.xml
```

The rewritten assemblies are only in the concurrency test output; normal builds and AltCover use unmodified binaries.
CI publishes this experimental Coyote-specific OpenCover report separately as the
`altcover-coyote-net8.0` artifact and shows its summary in the Coyote job. The percentages measure
code executed by the concurrency tests, not the proportion of possible thread schedules explored.

### Fuzz testing

The SharpFuzz harness exercises synthetic MongoDB command start, success, and failure events.
It checks span counts, metric counts, valid duration domains, and filter metadata. The harness does not
connect to a MongoDB server.

Replay the corpus locally:

```bash
dotnet run --project test/OpenTelemetry.Instrumentation.MongoDbClient.Fuzzing -c Release -- \
  test/OpenTelemetry.Instrumentation.MongoDbClient.Fuzzing/corpus/success
```

CI runs a short libFuzzer smoke test and uploads crashes, if any, as the
`sharpfuzz-mongodb-events` artifact.

### Mutation testing

[Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/) is pinned in the local tool manifest. It is run on demand, not in CI:

```shell
dotnet tool restore
cd test/OpenTelemetry.Instrumentation.MongoDbClient.Tests
dotnet tool run dotnet-stryker
```

Integration tests are included when Docker is available. Reports are written to `StrykerOutput/`. Stryker leaves files in `bin/` that make a later AltCover run fail; delete the test project's `bin/` and `obj/` first.

### Contributing

Contributions are welcome! Please follow these steps to contribute:

1. Fork the repository.
2. Create a new branch for your feature or bug fix.
3. Make your changes and commit them.
4. Submit a pull request.

### License

This project is licensed under the MIT License. See the LICENSE file for more details.
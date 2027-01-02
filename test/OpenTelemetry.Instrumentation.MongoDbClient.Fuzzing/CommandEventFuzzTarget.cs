using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Servers;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Fuzzing;

internal static class CommandEventFuzzTarget
{
    private const string InstrumentationName = "OpenTelemetry.Instrumentation.MongoDbClient";

    internal static void Run(ReadOnlySpan<byte> data)
    {
        var flags = data.Length > 0 ? data[0] : 0;
        var shape = data.Length > 1 ? data[1] : 0;
        var requestId = data.Length > 2 ? data[2] + 1 : 1;
        var text = data.Length > 3 ? Encoding.UTF8.GetString(data.Slice(3, Math.Min(data.Length - 3, 256))) : string.Empty;
        var commandName = (shape % 4) switch
        {
            0 => "find",
            1 => "insert",
            2 => "aggregate",
            _ => "ping",
        };
        var databaseName = "fuzz" + (requestId % 10);
        var command = CreateCommand(commandName, shape, text);
        var connection = CreateConnection(shape);
        var start = new CommandStartedEvent(commandName, command, new DatabaseNamespace(databaseName), null, requestId, connection);
        var duration = TimeSpan.FromMilliseconds(requestId);
        var success = new CommandSucceededEvent(commandName, new BsonDocument("ok", 1), null, requestId, connection, duration);
        var failure = new CommandFailedEvent(commandName, new InvalidOperationException(text), null, requestId, connection, duration);
        var spans = 0;
        var measurements = 0;
        var filterCalls = 0;
        var traceEnabled = (flags & 1) != 0;
        var sampled = (flags & 2) != 0;
        var traceFiltered = (flags & 4) != 0;
        var metricsFiltered = (flags & 8) != 0;

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => traceEnabled && source.Name == InstrumentationName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampled ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = _ => spans++,
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == InstrumentationName && instrument.Name == "db.client.operation.duration")
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<double>((_, value, _, _) =>
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 1)
                throw new InvalidOperationException($"The duration measurement was outside the valid range: {value:R}");
            measurements++;
        });
        meterListener.Start();

        using var metrics = new MongoDbClientMetricsInstrumentation(new()
        {
            Filter = (name, database, _) =>
            {
                if (name != commandName || database != databaseName)
                    throw new InvalidOperationException("The metrics filter received incorrect command metadata.");
                filterCalls++;
                return !metricsFiltered;
            },
        });
        using var listener = new MongoDbClientDiagnosticListener(new()
        {
            CaptureCommandText = (flags & 128) != 0,
            RecordException = true,
            Filter = (_, _, _) => !traceFiltered,
        });

        if ((flags & 32) != 0)
            listener.OnCommandSucceeded(new CommandSucceededEvent(commandName, new BsonDocument("ok", 1), null, requestId + 1, connection, duration));

        listener.OnCommandStarted(start);
        if ((flags & 16) != 0)
            listener.OnCommandFailed(failure);
        else
            listener.OnCommandSucceeded(success);

        if ((flags & 64) != 0)
            listener.OnCommandSucceeded(success);

        if (spans != (traceEnabled && sampled && !traceFiltered ? 1 : 0))
            throw new InvalidOperationException("The number of completed spans was incorrect.");
        if (filterCalls != 1 || measurements != (metricsFiltered ? 0 : 1))
            throw new InvalidOperationException("The metrics filter or measurement count was incorrect.");
    }

    private static BsonDocument CreateCommand(string name, int shape, string text)
    {
        BsonValue value = (shape % 6) switch
        {
            0 => new BsonString(text),
            1 => BsonNull.Value,
            2 => new BsonInt32(text.Length),
            3 => new BsonDocument("nested", text),
            4 => new BsonArray { text },
            _ => new BsonString(string.Empty),
        };
        return (shape & 8) != 0 ? new BsonDocument("other", value) : new BsonDocument(name, value);
    }

    private static ConnectionId CreateConnection(int shape)
    {
        EndPoint endpoint = (shape % 3) switch
        {
            0 => new IPEndPoint(IPAddress.Loopback, 27017),
            1 => new IPEndPoint(IPAddress.IPv6Loopback, 27018),
            _ => new DnsEndPoint("localhost", 27019),
        };
        return new ConnectionId(new ServerId(new ClusterId(), endpoint));
    }
}

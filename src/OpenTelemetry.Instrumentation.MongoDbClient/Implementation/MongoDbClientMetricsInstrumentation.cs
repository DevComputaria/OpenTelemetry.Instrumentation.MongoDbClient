using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Threading;
using MongoDB.Driver.Core.Events;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Implementation
{
    internal sealed class MongoDbClientMetricsInstrumentation : IDisposable
    {
        private static readonly Meter Meter = new("OpenTelemetry.Instrumentation.MongoDbClient");
        private static readonly Histogram<double> DbClientOperationDuration = Meter.CreateHistogram<double>(
            name: "db.client.operation.duration",
            unit: "s",
            description: "Duration of database client operations.");

        private readonly MongoDbClientMetricsInstrumentationOptions options;
        private int disposed;

        public MongoDbClientMetricsInstrumentation(MongoDbClientMetricsInstrumentationOptions? options = null)
        {
            this.options = options ?? new MongoDbClientMetricsInstrumentationOptions();
            MongoDbClientDiagnosticListener.OnCommandSucceededMetrics += OnCommandSucceeded;
            MongoDbClientDiagnosticListener.OnCommandFailedMetrics += OnCommandFailed;
        }

        private static void RecordDuration(double durationSeconds, string commandName, EndPoint? endPoint, string? statusCode, string? errorType)
        {
            var tags = new TagList();
            var (host, serverPort) = EndPointHelper.Split(endPoint);
            var serverAddress = host ?? "unknown";

            var emitNew = DatabaseSemanticConventionHelper.ShouldEmitNewAttributes();
            var emitOld = DatabaseSemanticConventionHelper.ShouldEmitOldAttributes();

            if (emitNew)
            {
                tags.Add(SemanticConventions.AttributeDbSystemName, "mongodb");
                tags.Add(SemanticConventions.AttributeDbOperationName, commandName);
                tags.Add(SemanticConventions.AttributeServerAddress, serverAddress);
                if (serverPort != null)
                    tags.Add(SemanticConventions.AttributeServerPort, serverPort.Value);

                if (statusCode != null)
                    tags.Add(SemanticConventions.AttributeDbResponseStatusCode, statusCode);
                if (errorType != null)
                    tags.Add(SemanticConventions.AttributeErrorType, errorType);
            }

            if (emitOld)
            {
                tags.Add(SemanticConventions.AttributeDbSystem, "mongodb");
                tags.Add(SemanticConventions.AttributeDbOperation, commandName);
                tags.Add(SemanticConventions.AttributeNetPeerName, endPoint?.ToString() ?? "unknown");
            }

            DbClientOperationDuration.Record(durationSeconds, tags);
        }

        private void OnCommandSucceeded(CommandSucceededEvent @event, string database, string collection)
        {
            if (!ShouldRecord(@event.CommandName, database, collection))
                return;

            RecordDuration(
                durationSeconds: @event.Duration.TotalSeconds,
                commandName: @event.CommandName,
                endPoint: @event.ConnectionId?.ServerId?.EndPoint,
                statusCode: "OK",
                errorType: null);
        }

        private void OnCommandFailed(CommandFailedEvent @event, string database, string collection)
        {
            if (!ShouldRecord(@event.CommandName, database, collection))
                return;

            RecordDuration(
                durationSeconds: @event.Duration.TotalSeconds,
                commandName: @event.CommandName,
                endPoint: @event.ConnectionId?.ServerId?.EndPoint,
                statusCode: @event.Failure?.GetType()?.Name ?? "ERROR",
                errorType: @event.Failure?.GetType()?.FullName ?? "_OTHER");
        }

        private bool ShouldRecord(string command, string database, string collection)
        {
            try
            {
                return options.Filter == null || options.Filter(command, database, collection);
            }
            catch (Exception ex)
            {
                MongoDbClientInstrumentationEventSource.Log.MongoInstrumentationException(ex.ToString());
                return false;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            MongoDbClientDiagnosticListener.OnCommandSucceededMetrics -= OnCommandSucceeded;
            MongoDbClientDiagnosticListener.OnCommandFailedMetrics -= OnCommandFailed;
        }
    }
}

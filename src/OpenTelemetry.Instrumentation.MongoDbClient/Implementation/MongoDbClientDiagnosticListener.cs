using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Events;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Implementation;

internal class MongoDbClientDiagnosticListener : IDisposable
{
    private readonly Func<MongoDbClientTraceInstrumentationOptions> _optionsAccessor;
    private readonly ConcurrentDictionary<int, (Activity Activity, MongoDbClientTraceInstrumentationOptions Options)> _activeActivities = new();
    private readonly ConcurrentDictionary<int, (string Database, string Collection)> _activeMetricCommands = new();
    private static readonly ActivitySource ActivitySource = new("OpenTelemetry.Instrumentation.MongoDbClient");
    private const string MongoDbSystemName = "mongodb";

    internal static event Action<CommandSucceededEvent, string, string>? OnCommandSucceededMetrics;
    internal static event Action<CommandFailedEvent, string, string>? OnCommandFailedMetrics;

    public MongoDbClientDiagnosticListener(MongoDbClientTraceInstrumentationOptions options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));

        _optionsAccessor = () => options;
    }

    private MongoDbClientDiagnosticListener(Func<MongoDbClientTraceInstrumentationOptions> optionsAccessor)
    {
        _optionsAccessor = optionsAccessor;
    }

    public static void ConfigureMongoClientSettings(object settings)
    {
        try
        {
            var settingsType = settings.GetType();
            var clusterConfigProp = settingsType.GetProperty("ClusterConfigurator")
                ?? throw new ArgumentException("The settings must expose a ClusterConfigurator property.", nameof(settings));
            if (clusterConfigProp.PropertyType != typeof(Action<ClusterBuilder>) || !clusterConfigProp.CanRead || !clusterConfigProp.CanWrite)
                throw new ArgumentException("The ClusterConfigurator property must be a readable and writable Action<ClusterBuilder>.", nameof(settings));

            var capturer = new Capturer();
            // Resolved per event, so the provider may be built before or after the client is configured.
            var listener = new MongoDbClientDiagnosticListener(() => MongoDbClientInstrumentation.TracingOptions);
            capturer.CommandStarted += listener.OnCommandStarted;
            capturer.CommandSucceeded += listener.OnCommandSucceeded;
            capturer.CommandFailed += listener.OnCommandFailed;

            var existing = (Action<ClusterBuilder>?)clusterConfigProp.GetValue(settings);
            Action<ClusterBuilder> configurator = builder =>
            {
                existing?.Invoke(builder);
                builder.Subscribe(capturer);
            };

            clusterConfigProp.SetValue(settings, configurator);
            MongoDbClientInstrumentationEventSource.Log.MongoDbDiagnosticListenerSubscribed();
        }
        catch (Exception ex)
        {
            MongoDbClientInstrumentationEventSource.Log.MongoDbDiagnosticListenerSubscribeError(ex);
            throw;
        }
    }

    internal void OnCommandStarted(CommandStartedEvent @event)
    {
        var metricsEnabled = OnCommandSucceededMetrics != null || OnCommandFailedMetrics != null;
        if (!metricsEnabled && !ActivitySource.HasListeners())
            return;

        var commandName = @event.CommandName;
        var databaseName = @event.DatabaseNamespace?.DatabaseName ?? "unknown";
        var collectionName = GetCollectionName(@event);
        var requestId = @event.RequestId;

        if (metricsEnabled)
            _activeMetricCommands.TryAdd(requestId, (databaseName, collectionName));

        if (!ActivitySource.HasListeners())
            return;

        var options = _optionsAccessor();
        if (options.Filter != null && !options.Filter(commandName, databaseName, collectionName))
            return;

        var spanName = $"{commandName} {collectionName}";
        var activity = ActivitySource.StartActivity(spanName, ActivityKind.Client);

        if (activity == null)
            return;

        var emitNew = DatabaseSemanticConventionHelper.ShouldEmitNewAttributes();
        var emitOld = DatabaseSemanticConventionHelper.ShouldEmitOldAttributes();
        var (host, port) = EndPointHelper.Split(@event.ConnectionId?.ServerId?.EndPoint);

        if (emitNew)
        {
            activity.SetTag(SemanticConventions.AttributeDbSystemName, MongoDbSystemName);
            activity.SetTag(SemanticConventions.AttributeDbNamespace, databaseName);
            activity.SetTag(SemanticConventions.AttributeDbOperationName, commandName);
            activity.SetTag(SemanticConventions.AttributeDbCollectionName, collectionName);

            if (!string.IsNullOrEmpty(host))
            {
                activity.SetTag(SemanticConventions.AttributeServerAddress, host);
                if (port != null)
                    activity.SetTag(SemanticConventions.AttributeServerPort, port.Value);
            }

            if (@event.Command != null && options.CaptureCommandText)
            {
                activity.SetTag(SemanticConventions.AttributeDbQueryText, @event.Command.ToString());
                activity.SetTag(SemanticConventions.AttributeDbQuerySummary, $"{commandName} {collectionName}");
            }
        }

        if (emitOld)
        {
            activity.SetTag(SemanticConventions.AttributeDbSystem, MongoDbSystemName);
            activity.SetTag(SemanticConventions.AttributeDbName, databaseName);
            activity.SetTag(SemanticConventions.AttributeDbOperation, commandName);
            activity.SetTag(SemanticConventions.AttributeDbMongoDbCollection, collectionName);
            var legacyHost = @event.ConnectionId?.ServerId?.EndPoint?.ToString();
            if (!string.IsNullOrEmpty(legacyHost))
                activity.SetTag(SemanticConventions.AttributeNetPeerName, legacyHost);
        }

        activity.SetTag("mongodb.request_id", requestId);

        options.EnrichActivity?.Invoke(activity, commandName, databaseName, collectionName);
        options.EnrichWithCommand?.Invoke(activity, commandName, @event);

        _activeActivities.TryAdd(requestId, (activity, options));
    }

    internal void OnCommandSucceeded(CommandSucceededEvent @event)
    {
        if (_activeMetricCommands.TryRemove(@event.RequestId, out var metricCommand))
            OnCommandSucceededMetrics?.Invoke(@event, metricCommand.Database, metricCommand.Collection);

        if (_activeActivities.TryRemove(@event.RequestId, out var operation))
        {
            var activity = operation.Activity;
            activity.SetStatus(ActivityStatusCode.Ok);
            activity.SetTag("mongodb.request_duration_ms", @event.Duration.TotalMilliseconds);
            operation.Options.EnrichWithCommand?.Invoke(activity, "CommandSucceeded", @event);
            activity.Stop();
        }
    }

    internal void OnCommandFailed(CommandFailedEvent @event)
    {
        if (_activeMetricCommands.TryRemove(@event.RequestId, out var metricCommand))
            OnCommandFailedMetrics?.Invoke(@event, metricCommand.Database, metricCommand.Collection);

        if (_activeActivities.TryRemove(@event.RequestId, out var operation))
        {
            var activity = operation.Activity;
            activity.SetStatus(ActivityStatusCode.Error, @event.Failure?.Message);
            activity.SetTag("mongodb.request_duration_ms", @event.Duration.TotalMilliseconds);

            var emitNew = DatabaseSemanticConventionHelper.ShouldEmitNewAttributes();
            var emitOld = DatabaseSemanticConventionHelper.ShouldEmitOldAttributes();

            if (emitNew)
            {
                activity.SetTag(SemanticConventions.AttributeErrorType, @event.Failure?.GetType()?.FullName ?? "_OTHER");
            }

            var options = operation.Options;
            if (options.RecordException && @event.Failure != null)
            {
                if (emitOld)
                {
                    activity.SetTag(SemanticConventions.AttributeExceptionType, @event.Failure.GetType().FullName);
                    activity.SetTag(SemanticConventions.AttributeExceptionMessage, @event.Failure.Message);
                    if (@event.Failure.StackTrace != null)
                        activity.SetTag(SemanticConventions.AttributeExceptionStacktrace, @event.Failure.StackTrace);
                }

                activity.RecordException(@event.Failure);
            }

            options.EnrichWithCommand?.Invoke(activity, "CommandFailed", @event);
            activity.Stop();
        }
    }

    private static string GetCollectionName(CommandStartedEvent @event)
    {
        try
        {
            var commandName = @event.CommandName;
            if (@event.Command != null && @event.Command.Contains(commandName))
            {
                var value = @event.Command[commandName];
                if (value != null && !value.IsBsonNull)
                    return value.AsString;
            }

            if (@event.DatabaseNamespace != null)
            {
                var dbName = @event.DatabaseNamespace.DatabaseName;
                if (!string.IsNullOrEmpty(dbName))
                    return commandName;
            }
        }
        catch
        {
        }

        return "unknown";
    }

    public void Dispose()
    {
        foreach (var kvp in _activeActivities)
        {
            kvp.Value.Activity.SetStatus(ActivityStatusCode.Error, "Instrumentation disposed before activity completion");
            kvp.Value.Activity.Stop();
        }

        _activeActivities.Clear();
        _activeMetricCommands.Clear();
    }

    private sealed class Capturer : IEventSubscriber
    {
        private readonly Dictionary<Type, Delegate> _handlers = new();

        public event Action<CommandStartedEvent>? CommandStarted;
        public event Action<CommandSucceededEvent>? CommandSucceeded;
        public event Action<CommandFailedEvent>? CommandFailed;

        public Capturer()
        {
            _handlers[typeof(CommandStartedEvent)] = new Action<CommandStartedEvent>(e => CommandStarted?.Invoke(e));
            _handlers[typeof(CommandSucceededEvent)] = new Action<CommandSucceededEvent>(e => CommandSucceeded?.Invoke(e));
            _handlers[typeof(CommandFailedEvent)] = new Action<CommandFailedEvent>(e => CommandFailed?.Invoke(e));
        }

        public bool TryGetEventHandler<TEvent>(out Action<TEvent> handler)
        {
            if (_handlers.TryGetValue(typeof(TEvent), out var del))
            {
                handler = (Action<TEvent>)del;
                return true;
            }

            handler = null!;
            return false;
        }
    }
}

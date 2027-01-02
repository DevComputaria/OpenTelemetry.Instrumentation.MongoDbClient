using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    // Collects spans and duration measurements under a given semantic convention opt-in.
    internal sealed class TelemetryScope : IDisposable
    {
        private const string Name = "OpenTelemetry.Instrumentation.MongoDbClient";
        private const string OptInVariable = "OTEL_SEMCONV_STABILITY_OPT_IN";

        private readonly string? previousOptIn = Environment.GetEnvironmentVariable(OptInVariable);
        private readonly ActivityListener activityListener;
        private readonly MeterListener meterListener = new();

        public TelemetryScope(string? optIn = null)
        {
            Environment.SetEnvironmentVariable(OptInVariable, optIn);
            DatabaseSemanticConventionHelper.ResetCache();

            activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Activities.Add,
            };
            ActivitySource.AddActivityListener(activityListener);

            meterListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == Name)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            meterListener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
                Measurements.Add((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
            meterListener.Start();
        }

        public List<Activity> Activities { get; } = new();

        public List<(double Value, Dictionary<string, object?> Tags)> Measurements { get; } = new();

        public void Dispose()
        {
            activityListener.Dispose();
            meterListener.Dispose();
            Environment.SetEnvironmentVariable(OptInVariable, previousOptIn);
            DatabaseSemanticConventionHelper.ResetCache();
        }
    }
}

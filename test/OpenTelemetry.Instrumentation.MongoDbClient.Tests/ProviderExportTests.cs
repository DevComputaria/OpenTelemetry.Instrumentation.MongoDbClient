using System.Diagnostics;
using Moq;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class ProviderExportTests
    {
        [Fact]
        public void TracerProvider_DeliversMongoSpansToProcessor()
        {
            var processor = new Mock<BaseProcessor<Activity>> { CallBase = true };
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddMongoDbClientInstrumentation()
                .AddProcessor(processor.Object)
                .Build();
            var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            processor.Verify(p => p.OnEnd(It.Is<Activity>(a => a.DisplayName == "find items")), Times.Once);
        }

        [Fact]
        public void MeterProvider_DeliversDurationToExporter()
        {
            var exporter = new Mock<BaseExporter<Metric>> { CallBase = false };
            using var provider = Sdk.CreateMeterProviderBuilder()
                .AddMongoDbClientInstrumentation()
                .AddReader(new BaseExportingMetricReader(exporter.Object))
                .Build();
            using var telemetry = new TelemetryScope();
            var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());
            provider.ForceFlush();

            exporter.Verify(e => e.Export(in It.Ref<Batch<Metric>>.IsAny), Times.Once);
        }

        [Fact]
        public void MeterProvider_ExportsMeasurementsWithoutTracing()
        {
            var exporter = new HistogramExporter();
            using var provider = Sdk.CreateMeterProviderBuilder()
                .AddMongoDbClientInstrumentation()
                .AddReader(new BaseExportingMetricReader(exporter))
                .Build();
            using var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started(requestId: 1));
            listener.OnCommandSucceeded(DriverEvents.Succeeded(requestId: 1));
            listener.OnCommandStarted(DriverEvents.Started(requestId: 2));
            listener.OnCommandFailed(DriverEvents.Failed(new System.TimeoutException(), requestId: 2));
            Assert.True(provider.ForceFlush());

            Assert.Equal(2, exporter.Count);
        }

        private sealed class HistogramExporter : BaseExporter<Metric>
        {
            public long Count { get; private set; }

            public override ExportResult Export(in Batch<Metric> batch)
            {
                foreach (var metric in batch)
                {
                    if (metric.Name != "db.client.operation.duration")
                        continue;

                    foreach (ref readonly var point in metric.GetMetricPoints())
                        Count += point.GetHistogramCount();
                }

                return ExportResult.Success;
            }
        }
    }
}

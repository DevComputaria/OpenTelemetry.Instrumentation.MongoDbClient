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
    }
}

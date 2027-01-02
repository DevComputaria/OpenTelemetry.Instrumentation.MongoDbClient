using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using OpenTelemetry.Metrics;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class MetricsTests
    {
        [Theory]
        [InlineData(null, true, false)]
        [InlineData("database", false, true)]
        [InlineData("database/dup", true, true)]
        public void Durations_AreRecordedWithConventionTags(string? optIn, bool old, bool stable)
        {
            using var telemetry = new TelemetryScope(optIn);
            using var metrics = new MongoDbClientMetricsInstrumentation();
            var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded(milliseconds: 1500));
            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandFailed(DriverEvents.Failed(new TimeoutException(), milliseconds: 250));

            Assert.Collection(
                telemetry.Measurements,
                success =>
                {
                    Assert.Equal(1.5, success.Value);
                    Assert.Equal(old ? "mongodb" : null, success.Tags.GetValueOrDefault("db.system"));
                    Assert.Equal(old ? "find" : null, success.Tags.GetValueOrDefault("db.operation"));
                    Assert.Equal(old ? "127.0.0.1:27017" : null, success.Tags.GetValueOrDefault("net.peer.name"));
                    Assert.Equal(stable ? "mongodb" : null, success.Tags.GetValueOrDefault("db.system.name"));
                    Assert.Equal(stable ? "find" : null, success.Tags.GetValueOrDefault("db.operation.name"));
                    Assert.Equal(stable ? "127.0.0.1" : null, success.Tags.GetValueOrDefault("server.address"));
                    Assert.Equal(stable ? 27017 : null, success.Tags.GetValueOrDefault("server.port"));
                    Assert.Equal(stable ? "OK" : null, success.Tags.GetValueOrDefault("db.response.status_code"));
                    Assert.False(success.Tags.ContainsKey("error.type"));
                },
                failure =>
                {
                    Assert.Equal(0.25, failure.Value);
                    Assert.Equal(stable ? nameof(TimeoutException) : null, failure.Tags.GetValueOrDefault("db.response.status_code"));
                    Assert.Equal(stable ? typeof(TimeoutException).FullName : null, failure.Tags.GetValueOrDefault("error.type"));
                });
        }

        [Fact]
        public void Dispose_UnsubscribesOnce()
        {
            using var telemetry = new TelemetryScope();
            var metrics = new MongoDbClientMetricsInstrumentation();
            using var other = new MongoDbClientMetricsInstrumentation();

            metrics.Dispose();
            metrics.Dispose();
            var listener = new MongoDbClientDiagnosticListener(new());
            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            Assert.Single(telemetry.Measurements);
        }

        [Fact]
        public void AddInstrumentation_AcceptsConfigurationAndRecords()
        {
            using var telemetry = new TelemetryScope();
            var configured = false;
            using var provider = Sdk.CreateMeterProviderBuilder()
                .AddMongoDbClientInstrumentation(_ => configured = true)
                .Build();
            var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            Assert.True(configured);
            Assert.Single(telemetry.Measurements);
        }

        [Fact]
        public void AddInstrumentation_RejectsNullBuilder() =>
            Assert.Throws<ArgumentNullException>(() => MeterProviderBuilderExtensions.AddMongoDbClientInstrumentation(null!));
    }
}

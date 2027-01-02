using System;
using MongoDB.Driver;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using OpenTelemetry.Trace;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class TracingRegistrationTests
    {
        [Fact]
        public void TracerProvider_AppliesConfigurationAndReleasesInstanceOnDispose()
        {
            MongoDbClientTraceInstrumentationOptions? configured = null;
            var provider = Sdk.CreateTracerProviderBuilder()
                .AddMongoDbClientInstrumentation(o => configured = o)
                .Build();

            Assert.NotNull(configured);
            Assert.Same(configured, MongoDbClientInstrumentation.TracingOptions);

            provider.Dispose();

            Assert.NotSame(configured, MongoDbClientInstrumentation.TracingOptions);
        }

        [Fact]
        public void TracingHandles_AreReferenceCounted()
        {
            var first = MongoDbClientInstrumentation.AddTracingHandle();
            var second = MongoDbClientInstrumentation.AddTracingHandle();
            var instance = MongoDbClientInstrumentation.GetInstance();

            first.Dispose();
            first.Dispose();
            Assert.Same(instance, MongoDbClientInstrumentation.GetInstance());

            second.Dispose();
            using var third = MongoDbClientInstrumentation.AddTracingHandle();
            Assert.NotSame(instance, MongoDbClientInstrumentation.GetInstance());
        }

        [Fact]
        public void AddInstrumentation_RejectsNullBuilder() =>
            Assert.Throws<ArgumentNullException>(() => ((TracerProviderBuilder)null!).AddMongoDbClientInstrumentation());

        [Fact]
        public void ConfigureClientSettings_RejectsNull() =>
            Assert.Throws<ArgumentNullException>(() => MongoDbInstrumentation.ConfigureClientSettings(null!));

        [Fact]
        public void ConfigureClientSettings_RejectsUnsupportedSettings() =>
            Assert.Throws<ArgumentException>(() => MongoDbInstrumentation.ConfigureClientSettings(new object()));

        [Fact]
        public void ConfigureClientSettings_PreservesExistingConfigurator()
        {
            var calls = 0;
            var settings = new MongoClientSettings
            {
                ClusterConfigurator = _ => calls++,
                // A unique application name avoids reusing a cached cluster.
                ApplicationName = Guid.NewGuid().ToString("N"),
            };

            MongoDbInstrumentation.ConfigureClientSettings(settings);
            _ = new MongoClient(settings).Cluster;

            Assert.Equal(1, calls);
        }
    }
}

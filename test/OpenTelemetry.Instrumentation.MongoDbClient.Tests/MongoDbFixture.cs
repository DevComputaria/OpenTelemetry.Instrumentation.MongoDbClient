using System;
using System.Threading.Tasks;
using Testcontainers.MongoDb;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    // Starts one MongoDB container for the integration tests, unless an external server is configured.
    public sealed class MongoDbFixture : IAsyncLifetime
    {
        private const string Image = "mongo:7.0@sha256:2e7d41a1f44c2298ee549ab9be485f1e09fc80864b39d55b2a738d7bd8651208";

        private MongoDbContainer? container;

        public string ConnectionString { get; private set; } = string.Empty;

        public async Task InitializeAsync()
        {
            var external = Environment.GetEnvironmentVariable(MongoDbFactAttribute.Variable);
            if (!string.IsNullOrWhiteSpace(external))
            {
                ConnectionString = external;
            }
            else if (MongoDbFactAttribute.CanStartContainer)
            {
                container = new MongoDbBuilder(Image).Build();
                await container.StartAsync();
                ConnectionString = container.GetConnectionString();
            }
        }

        public async Task DisposeAsync()
        {
            if (container != null)
            {
                await container.DisposeAsync();
            }
        }
    }
}

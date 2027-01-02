using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    [CollectionDefinition(Name)]
    public class MongoDbCollection : ICollectionFixture<MongoDbFixture>
    {
        public const string Name = "MongoDb";
    }
}

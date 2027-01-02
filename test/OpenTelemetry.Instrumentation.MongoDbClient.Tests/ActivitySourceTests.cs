using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class ActivitySourceTests
    {
        [Theory]
        [InlineData(null, true, false)]
        [InlineData("database", false, true)]
        [InlineData("database/dup", true, true)]
        public void StartMongoActivity_SetsConventionTags(string? optIn, bool old, bool stable)
        {
            using var telemetry = new TelemetryScope(optIn);

            using var activity = MongoDbClientActivitySource.StartMongoActivity("find", "db", "items");

            Assert.NotNull(activity);
            Assert.Equal("find items", activity!.DisplayName);
            Assert.Equal(old ? "mongodb" : null, activity.GetTagItem("db.system"));
            Assert.Equal(old ? "db" : null, activity.GetTagItem("db.name"));
            Assert.Equal(old ? "items" : null, activity.GetTagItem("db.mongodb.collection"));
            Assert.Equal(old ? "find" : null, activity.GetTagItem("db.operation"));
            Assert.Equal(stable ? "mongodb" : null, activity.GetTagItem("db.system.name"));
            Assert.Equal(stable ? "db" : null, activity.GetTagItem("db.namespace"));
            Assert.Equal(stable ? "items" : null, activity.GetTagItem("db.collection.name"));
            Assert.Equal(stable ? "find" : null, activity.GetTagItem("db.operation.name"));
        }

        [Fact]
        public void StartMongoActivity_WithoutListeners_ReturnsNull() =>
            Assert.Null(MongoDbClientActivitySource.StartMongoActivity("find", "db", "items"));
    }
}

using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class MongoDbClientTests
    {
        [Fact]
        public void Test_InstrumentationOptions_AreApplied()
        {
            // Arrange
            var options = new MongoDbClientTraceInstrumentationOptions
            {
                CaptureCommandText = true
            };

            // Act
            var isFeatureEnabled = options.CaptureCommandText;

            // Assert
            Assert.True(isFeatureEnabled);
        }
    }
}

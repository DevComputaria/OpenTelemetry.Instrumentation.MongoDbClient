using System.Net;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Implementation
{
    internal static class EndPointHelper
    {
        public static (string? Address, int? Port) Split(EndPoint? endPoint) => endPoint switch
        {
            DnsEndPoint dns => (dns.Host, dns.Port),
            IPEndPoint ip => (ip.Address.ToString(), ip.Port),
            _ => (endPoint?.ToString(), null),
        };
    }
}

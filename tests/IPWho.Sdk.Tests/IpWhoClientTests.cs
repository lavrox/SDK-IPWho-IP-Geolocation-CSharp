using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IPWho;
using Xunit;

namespace IPWho.Sdk.Tests
{
    /// <summary>
    /// A stub handler answers every request with a recorded API response,
    /// so these tests need no API key and no network access.
    /// </summary>
    public class IpWhoClientTests
    {
        private const string Key = "sk.test_secret_value";

        private sealed class StubHandler : HttpMessageHandler
        {
            public HttpStatusCode Status = HttpStatusCode.OK;
            public string Body = Fixture("lookup");
            public string MediaType = "application/json";
            public readonly List<(string Url, string? Authorization)> Requests = new();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
                return Task.FromResult(new HttpResponseMessage(Status)
                {
                    Content = new StringContent(Body, Encoding.UTF8, MediaType)
                });
            }
        }

        private readonly StubHandler _stub = new();
        private readonly HttpClient _http;
        private readonly IpWhoClient _client;

        public IpWhoClientTests()
        {
            _http = new HttpClient(_stub);
            _client = new IpWhoClient(Key, httpClient: _http);
        }

        private static string Fixture(string name) =>
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".json"));

        [Fact]
        public async Task KeyIsInTheHeaderAndNeverInTheUrl()
        {
            await _client.LookupAsync("8.8.8.8");
            await _client.MeAsync();
            _stub.Body = Fixture("bulk");
            await _client.BulkAsync(new List<string> { "8.8.8.8", "1.1.1.1" });

            Assert.Equal(3, _stub.Requests.Count);
            Assert.All(_stub.Requests, request =>
            {
                Assert.Equal("Bearer " + Key, request.Authorization);
                Assert.DoesNotContain(Key, request.Url);
                Assert.DoesNotContain("apikey", request.Url, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("?", request.Url);
            });
            Assert.Null(_http.DefaultRequestHeaders.Authorization);
        }

        [Fact]
        public async Task LookupMapsTheResponse()
        {
            var data = (await _client.LookupAsync("8.8.8.8")).Data!;
            Assert.Equal("8.8.8.8", data.Ip);
            Assert.Equal("United States", data.GeoLocation!.Country);
            Assert.Equal("US", data.GeoLocation.CountryCode);
            Assert.Equal("+1", data.GeoLocation.DialCode);
            Assert.Equal(15169, data.Connection!.AsnNumber);
            Assert.Equal("America/Chicago", data.Timezone!.TimeZone);
            Assert.Equal("USD", data.Currency!.Code);
        }

        [Fact]
        public async Task LookupAcceptsANullCurrency()
        {
            _stub.Body = Fixture("lookup-null-currency");
            var data = (await _client.LookupAsync("1.1.1.1")).Data!;
            Assert.Equal("1.1.1.1", data.Ip);
            Assert.Null(data.Currency);
        }

        [Fact]
        public async Task BulkReturnsTheDataForEveryAddress()
        {
            _stub.Body = Fixture("bulk");
            var ips = new List<string> { "8.8.8.8", "1.1.1.1", "192.168.0.1", "9.9.9.9" };
            var rows = await _client.BulkAsync(ips);

            Assert.Equal(ips, rows.Select(row => row.Data!.Ip));

            Assert.True(rows[0].Success);
            Assert.Equal("United States", rows[0].Data!.GeoLocation!.Country);
            Assert.Equal(15169, rows[0].Data!.Connection!.AsnNumber);

            Assert.True(rows[1].Success);
            Assert.Null(rows[1].Data!.Currency);

            Assert.False(rows[2].Success);
            Assert.Null(rows[2].Data!.GeoLocation);
            Assert.Equal("Reserved range/Invalid IP address", rows[2].Message);

            Assert.False(rows[3].Success);
            Assert.Contains("quota", rows[3].Message);
        }

        [Fact]
        public async Task FieldsAndFormatAreTheOnlyQueryParameters()
        {
            await _client.LookupAsync("8.8.8.8", fields: "geoLocation,timezone");
            Assert.EndsWith("/ip/8.8.8.8?get=geoLocation%2Ctimezone", _stub.Requests[0].Url);
            _stub.Body = "ip,8.8.8.8";
            var response = await _client.LookupAsync("8.8.8.8", format: "csv");
            Assert.Equal("ip,8.8.8.8", response.Data!.Ip);
            Assert.EndsWith("/ip/8.8.8.8?format=csv", _stub.Requests[1].Url);
        }

        [Theory]
        [InlineData(404, "{\"success\":false,\"message\":\"nope\"}", typeof(NotFoundException), "nope")]
        [InlineData(429, "{\"error\":\"burst_limit_exceeded\",\"message\":\"Retry shortly\"}",
            typeof(RateLimitException), "burst_limit_exceeded: Retry shortly")]
        [InlineData(401, "{\"error\":\"invalid_api_key\"}", typeof(IpWhoException), "invalid_api_key")]
        public async Task HttpErrorsThrow(int status, string body, Type expected, string message)
        {
            _stub.Status = (HttpStatusCode)status;
            _stub.Body = body;
            var error = await Assert.ThrowsAsync(expected, () => _client.LookupAsync("8.8.8.8"));
            Assert.Equal(status, ((IpWhoException)error).StatusCode);
            Assert.DoesNotContain(Key, error.Message);
            Assert.Equal(message, error.Message);
        }

        [Fact]
        public async Task JsonResponsesAreDecodedWhenAnotherFormatWasRequested()
        {
            var me = await _client.MeAsync(format: "csv", fields: "timezone");
            var lookup = await _client.LookupAsync("8.8.8.8", format: "JSON");

            Assert.Equal("8.8.8.8", me.Data?.Ip);
            Assert.Equal("America/Chicago", me.Data?.Timezone?.TimeZone);
            Assert.Equal("8.8.8.8", lookup.Data?.Ip);
            Assert.EndsWith("/me?format=csv&get=timezone", _stub.Requests[0].Url);
        }

        [Fact]
        public async Task BulkPreservesMixedRowsAndDuplicateIpsInResponseOrder()
        {
            _stub.Body = """
                {"success":true,"data":{"responseArray":[
                    {"success":true,"ip":"192.0.2.2","currency":null,"geoLocation":{"country":"Canada"}},
                    {"success":false,"ip":"192.0.2.1","message":"Quota reached","error":"daily_quota_exceeded"},
                    {"success":true,"data":{"ip":"192.0.2.2","geoLocation":{"country":"United States"}}},
                    {"success":false,"data":{"ip":"2001:db8::1"},"error":"reserved"}
                ]}}
                """;

            var rows = await _client.BulkAsync(new List<string>
                { "192.0.2.1", "192.0.2.2", "192.0.2.2", "2001:db8::1" });

            Assert.Equal(new[] { "192.0.2.2", "192.0.2.1", "192.0.2.2", "2001:db8::1" },
                rows.Select(row => row.Data?.Ip));
            Assert.Equal(new[] { true, false, true, false }, rows.Select(row => row.Success));
            Assert.Equal("Canada", rows[0].Data?.GeoLocation?.Country);
            Assert.Null(rows[0].Data?.Currency);
            Assert.Null(rows[1].Data?.GeoLocation);
            Assert.Equal("Quota reached", rows[1].Message);
            Assert.Equal("daily_quota_exceeded", rows[1].Error);
            Assert.Equal("United States", rows[2].Data?.GeoLocation?.Country);
            Assert.Equal("reserved", rows[3].Error);
        }

        [Fact]
        public async Task BulkReadsCaseInsensitiveRowsAndIgnoresUnusedFlatFailureFields()
        {
            _stub.Body = """
                {"success":true,"data":{"responseArray":[
                    {"Success":false,"IP":"192.0.2.1","Message":"invalid","GeoLocation":"ignored"},
                    {"Success":false,"Data":null,"Error":"reserved"},
                    {"Success":true,"Data":{"IP":"192.0.2.4","Currency":null}}
                ]}}
                """;

            var rows = await _client.BulkAsync(new List<string> { "192.0.2.1", "192.0.2.2", "192.0.2.4" });

            Assert.Collection(rows,
                flat =>
                {
                    Assert.False(flat.Success);
                    Assert.Equal("192.0.2.1", flat.Data?.Ip);
                    Assert.Null(flat.Data?.GeoLocation);
                    Assert.Equal("invalid", flat.Message);
                },
                failedLegacy =>
                {
                    Assert.False(failedLegacy.Success);
                    Assert.Null(failedLegacy.Data);
                    Assert.Equal("reserved", failedLegacy.Error);
                },
                successfulLegacy =>
                {
                    Assert.True(successfulLegacy.Success);
                    Assert.Equal("192.0.2.4", successfulLegacy.Data?.Ip);
                    Assert.Null(successfulLegacy.Data?.Currency);
                });
        }

        [Fact]
        public async Task HttpOkEnvelopesKeepFailureDetails()
        {
            _stub.Body = """{"success":false,"error":"policy","message":"Denied"}""";

            var me = await Assert.ThrowsAsync<IpWhoException>(() => _client.MeAsync(format: "xml"));
            var bulk = await Assert.ThrowsAsync<IpWhoException>(
                () => _client.BulkAsync(new List<string> { "192.0.2.1" }));

            Assert.Equal(200, me.StatusCode);
            Assert.Equal(200, bulk.StatusCode);
            Assert.Equal("policy: Denied", me.Message);
            Assert.Equal(me.Message, bulk.Message);
        }

        [Fact]
        public async Task ServerEchoesAreRedactedFromExceptionAndBulkDiagnostics()
        {
            const string key = "sk.fixture+token";
            using var client = new IpWhoClient(key, httpClient: _http);
            var echo = $"{key} or {Uri.EscapeDataString(key)}";
            var failedEnvelope = JsonSerializer.Serialize(new { success = false, error = "rejected", message = echo });

            _stub.Status = HttpStatusCode.Forbidden;
            _stub.Body = failedEnvelope;
            var jsonError = await Assert.ThrowsAsync<IpWhoException>(() => client.LookupAsync("192.0.2.1"));
            Assert.Equal("rejected: [REDACTED] or [REDACTED]", jsonError.Message);
            Assert.Null(jsonError.InnerException);

            _stub.Status = HttpStatusCode.BadGateway;
            _stub.MediaType = "text/plain";
            _stub.Body = echo;
            var textError = await Assert.ThrowsAsync<IpWhoException>(() => client.LookupAsync("192.0.2.1"));
            Assert.Equal("HTTP 502", textError.Message);

            _stub.Status = HttpStatusCode.OK;
            _stub.MediaType = "application/json";
            _stub.Body = failedEnvelope;
            var envelopeError = await Assert.ThrowsAsync<IpWhoException>(() => client.MeAsync());
            Assert.Equal(jsonError.Message, envelopeError.Message);

            _stub.Body = JsonSerializer.Serialize(new
            {
                success = true,
                data = new
                {
                    responseArray = new[] { new { success = false, ip = "192.0.2.1", message = echo, error = key } }
                }
            });
            var row = Assert.Single(await client.BulkAsync(new List<string> { "192.0.2.1" }));
            Assert.False(row.Success);
            Assert.Equal("[REDACTED] or [REDACTED]", row.Message);
            Assert.Equal("[REDACTED]", row.Error);
        }

        [Fact]
        public async Task MalformedSuccessResponsesReportSafeSdkErrors()
        {
            _stub.Body = """{"success":true,"data":{"ip":42}}""";
            var lookup = await Assert.ThrowsAsync<IpWhoException>(() => _client.LookupAsync("192.0.2.1"));
            Assert.Equal(200, lookup.StatusCode);
            Assert.Equal("Invalid JSON response from IPWho", lookup.Message);
            Assert.Null(lookup.InnerException);

            var ips = new List<string> { "192.0.2.1" };
            foreach (var rows in new[] { "{}", "[null]", "[1]" })
            {
                _stub.Body = """{"success":true,"data":{"responseArray":""" + rows + "}}";
                var error = await Assert.ThrowsAsync<IpWhoException>(() => _client.BulkAsync(ips));
                Assert.Equal(200, error.StatusCode);
                Assert.Equal("Invalid JSON response from IPWho", error.Message);
                Assert.Null(error.InnerException);
            }

            foreach (var data in new[] { "null", """{"responseArray":null}""", "{}" })
            {
                _stub.Body = """{"success":true,"data":""" + data + "}";
                var error = await Assert.ThrowsAsync<IpWhoException>(() => _client.BulkAsync(ips));
                Assert.Equal(200, error.StatusCode);
                Assert.Equal("Bulk response data is null", error.Message);
            }
        }

        [Fact]
        public async Task KeyWithSurroundingWhitespaceIsTrimmed()
        {
            await new IpWhoClient($"  {Key}\n", httpClient: new HttpClient(_stub)).LookupAsync("8.8.8.8");
            Assert.Equal("Bearer " + Key, _stub.Requests[0].Authorization);
        }

        [Fact]
        public void KeyWithInvalidCharactersIsRejectedWithoutRepeatingIt()
        {
            var error = Assert.Throws<ArgumentException>(() => new IpWhoClient("sk.secret_part\nmore"));
            Assert.DoesNotContain("secret_part", error.Message);
            Assert.Throws<ArgumentException>(() => new IpWhoClient("  \n"));
        }
    }
}

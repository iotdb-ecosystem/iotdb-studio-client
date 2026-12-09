using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using Iotdb.Studio.Client;
using Xunit;

namespace Iotdb.Studio.Client.Tests;

public sealed class StudioDataClientTests
{
    [Fact]
    public async Task TreeQueryMapsColumnsIntoGridFriendlyDataTable()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(IoTDBModel.Tree, capture,
            "{\"code\":200,\"data\":{\"columns\":[\"root.sg.d1.temperature\",\"enabled\"],\"dataTypeList\":[\"DOUBLE\",\"BOOLEAN\"],\"timestamps\":[1700000000000,1700000001000],\"values\":[[20.5,21.5],[true,false]]}}");

        var result = await client.QueryAsync("SELECT temperature, enabled FROM root.sg.d1");

        Assert.Equal("/gateway/rest/v1/query", capture.Path);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(typeof(long), result.Columns["Time"]!.DataType);
        Assert.Equal(1700000001000L, result.Rows[1]["Time"]);
        Assert.Equal(21.5d, result.Rows[1]["root.sg.d1.temperature"]);
        Assert.False((bool)result.Rows[1]["enabled"]);
    }

    [Fact]
    public async Task TableQueryIncludesDatabaseContextAndStrongColumnTypes()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(IoTDBModel.Table, capture,
            "{\"code\":200,\"column_names\":[\"time\",\"temperature\",\"count\"],\"column_types\":[\"TIMESTAMP\",\"FLOAT\",\"INT32\"],\"values\":[[100,22.25,3]]}", "telemetry");

        var result = await client.QueryAsync("SELECT time, temperature, count FROM sensor_data");

        Assert.Equal("/gateway/rest/table/v1/query", capture.Path);
        Assert.Equal("telemetry", capture.Database);
        Assert.Equal(typeof(float), result.Columns["temperature"]!.DataType);
        Assert.Equal(22.25f, result.Rows[0]["temperature"]);
        Assert.Equal(3, result.Rows[0]["count"]);
    }

    [Fact]
    public async Task CommandsAndMetadataUseModelSpecificEndpoints()
    {
        var capture = new RequestCapture();
        using var tableClient = CreateClient(IoTDBModel.Table, capture, "{\"code\":200}", "telemetry");

        await tableClient.ExecuteCommandAsync("INSERT INTO sensor_data(time, temperature) VALUES (1, 20.0)");

        Assert.Equal("/gateway/rest/table/v1/nonQuery", capture.Path);
        Assert.Equal("INSERT INTO sensor_data(time, temperature) VALUES (1, 20.0)", capture.Sql);

        using var treeClient = CreateClient(IoTDBModel.Tree, capture, "{\"code\":200,\"column_names\":[\"timeseries\"],\"values\":[[\"root.sg.d1.temperature\"]]}", "sg");
        await treeClient.BrowseMetadataAsync();
        Assert.Equal("/gateway/rest/v1/query", capture.Path);
        Assert.Equal("SHOW TIMESERIES root.sg.**", capture.Sql);
    }

    [Fact]
    public async Task TableMetadataAndPagedQueriesSendExpectedStatements()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(IoTDBModel.Table, capture,
            "{\"code\":200,\"column_names\":[\"table_name\"],\"values\":[]}", "telemetry", pageSize: 25);

        await client.BrowseMetadataAsync();
        Assert.Equal("SHOW TABLES", capture.Sql);
        await client.QueryPageAsync("SELECT time FROM sensor_data", pageNumber: 3);
        Assert.Equal("SELECT time FROM sensor_data LIMIT 25 OFFSET 75", capture.Sql);
    }

    [Fact]
    public async Task ServerErrorsAreReportedWithoutCredentials()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(IoTDBModel.Tree, capture, "{\"code\":600,\"message\":\"invalid statement\"}");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.QueryAsync("SHOW DATABASES"));

        Assert.Contains("600", error.Message);
        Assert.Contains("invalid statement", error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsEndpointWithEmbeddedCredentials()
    {
        Assert.Throws<ArgumentException>(() => new StudioRestOptions(
            new Uri("https://user:secret@server.example"), "viewer", "secret", IoTDBModel.Tree));
    }

    private static StudioDataClient CreateClient(IoTDBModel model, RequestCapture capture, string response,
        string? database = null, int pageSize = 100)
    {
        var options = new StudioRestOptions(new Uri("https://server.example/gateway/rest/v1/query"), "viewer", "secret",
            model, database, pageSize: pageSize);
        return new StudioDataClient(options, new HttpClient(new CaptureHandler(capture, response)));
    }

    private sealed class RequestCapture
    {
        public string? Path { get; set; }
        public string? Sql { get; set; }
        public string? Database { get; set; }
        public string? Authorization { get; set; }
    }

    private sealed class CaptureHandler(RequestCapture capture, string responseBody) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture.Path = request.RequestUri?.AbsolutePath;
            capture.Authorization = request.Headers.Authorization?.ToString();
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            capture.Sql = document.RootElement.GetProperty("sql").GetString();
            if (document.RootElement.TryGetProperty("database", out var database))
            {
                capture.Database = database.GetString();
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}

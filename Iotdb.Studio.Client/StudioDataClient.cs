using System.Data;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Iotdb.Studio.Client;

public sealed class StudioDataClient : IDisposable
{
    private const int MaximumResponseBytes = 32 * 1024 * 1024;
    private static readonly Regex TreeIdentifier = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly StudioRestOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public StudioDataClient(StudioRestOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpClient = httpClient ?? new HttpClient();
        _ownsClient = httpClient is null;
    }

    public Task<DataTable> QueryAsync(string sql, CancellationToken cancellationToken = default)
    {
        ValidateStatement(sql, expectQuery: true);
        return SendAsync(sql, isQuery: true, cancellationToken);
    }

    public Task ExecuteCommandAsync(string sql, CancellationToken cancellationToken = default)
    {
        ValidateStatement(sql, expectQuery: false);
        return SendAsync(sql, isQuery: false, cancellationToken);
    }

    public Task<DataTable> BrowseMetadataAsync(CancellationToken cancellationToken = default)
    {
        var database = _options.Database;
        if (string.IsNullOrWhiteSpace(database))
        {
            return QueryAsync("SHOW DATABASES", cancellationToken);
        }

        var sql = _options.Model == IoTDBModel.Tree
            ? $"SHOW TIMESERIES {FormatTreeDatabase(database)}.**"
            : "SHOW TABLES";
        return SendAsync(sql, isQuery: true, cancellationToken);
    }

    public Task<DataTable> QueryPageAsync(string sql, int pageNumber, CancellationToken cancellationToken = default)
    {
        ValidateStatement(sql, expectQuery: true);
        if (pageNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }

        if (!FirstKeyword(sql).Equals("SELECT", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(sql, @"\b(LIMIT|OFFSET)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("Paged queries must be SELECT statements without an existing LIMIT or OFFSET.", nameof(sql));
        }

        var offset = checked(pageNumber * _options.PageSize);
        return SendAsync($"{sql.Trim()} LIMIT {_options.PageSize} OFFSET {offset}", isQuery: true, cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<DataTable> SendAsync(string sql, bool isQuery, CancellationToken cancellationToken)
    {
        var tableModel = _options.Model == IoTDBModel.Table;
        var endpoint = tableModel
            ? isQuery ? "rest/table/v1/query" : "rest/table/v1/nonQuery"
            : isQuery ? "rest/v1/query" : "rest/v1/nonQuery";
        var payload = tableModel
            ? JsonSerializer.Serialize(new { sql, database = _options.Database ?? string.Empty })
            : JsonSerializer.Serialize(new { sql });

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_options.Endpoint, endpoint));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.Username}:{_options.Password}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        var responseBody = await ReadBoundedBodyAsync(response, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"REST request returned HTTP {(int)response.StatusCode}: {ReadMessage(responseBody) ?? response.ReasonPhrase}");
        }

        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;
        ThrowIfServerError(root);
        return isQuery ? ToDataTable(root) : new DataTable("Result");
    }

    private static async Task<string> ReadBoundedBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumResponseBytes)
            {
                throw new InvalidDataException("REST response exceeds the 32 MiB client limit.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private DataTable ToDataTable(JsonElement response)
    {
        var payload = response.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object ? nested : response;
        var names = ReadStringArray(payload, "columnNames", "column_names", "columns", "expressions");
        var types = ReadStringArray(payload, "columnTypes", "column_types", "dataTypes", "data_types", "dataTypeList", "data_type_list");
        var values = ReadProperty(payload, "values", "rows");
        var timestamps = ReadProperty(payload, "timestamps");
        var table = new DataTable("Results");
        var valueRows = values.ValueKind == JsonValueKind.Array ? values.EnumerateArray().ToArray() : [];
        var timeValues = timestamps.ValueKind == JsonValueKind.Array ? timestamps.EnumerateArray().ToArray() : [];
        var rowMajor = _options.Model == IoTDBModel.Table ||
            (valueRows.Length > 0 && valueRows[0].ValueKind == JsonValueKind.Object);

        if (rowMajor)
        {
            AddColumns(table, names, types, valueRows.FirstOrDefault());
            foreach (var valueRow in valueRows)
            {
                var row = table.NewRow();
                if (valueRow.ValueKind == JsonValueKind.Object)
                {
                    foreach (DataColumn column in table.Columns)
                    {
                        if (TryGetProperty(valueRow, column.ColumnName, out var cell))
                        {
                            row[column] = ToValue(cell, column.DataType);
                        }
                    }
                }
                else if (valueRow.ValueKind == JsonValueKind.Array)
                {
                    var cells = valueRow.EnumerateArray().ToArray();
                    for (var index = 0; index < Math.Min(cells.Length, table.Columns.Count); index++)
                    {
                        row[index] = ToValue(cells[index], table.Columns[index].DataType);
                    }
                }

                table.Rows.Add(row);
            }

            return table;
        }

        var valueColumns = valueRows;
        var hasTime = names.Any(name => name.Equals("time", StringComparison.OrdinalIgnoreCase));
        var separateTime = timeValues.Length > 0 && !hasTime;
        if (separateTime)
        {
            names.Insert(0, "Time");
            types.Insert(0, "TIMESTAMP");
        }

        AddColumns(table, names, types, default);
        var rowCount = timeValues.Length;
        if (rowCount == 0)
        {
            rowCount = valueColumns.Where(column => column.ValueKind == JsonValueKind.Array)
                .Select(column => column.GetArrayLength()).DefaultIfEmpty().Max();
        }

        var columnOffset = separateTime ? 1 : 0;
        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
        {
            var row = table.NewRow();
            if (separateTime && rowIndex < timeValues.Length)
            {
                row[0] = ToValue(timeValues[rowIndex], table.Columns[0].DataType);
            }

            for (var columnIndex = 0; columnIndex < Math.Min(valueColumns.Length, table.Columns.Count - columnOffset); columnIndex++)
            {
                var valueColumn = valueColumns[columnIndex];
                if (valueColumn.ValueKind == JsonValueKind.Array && valueColumn.GetArrayLength() > rowIndex)
                {
                    row[columnIndex + columnOffset] = ToValue(valueColumn[rowIndex], table.Columns[columnIndex + columnOffset].DataType);
                }
            }

            table.Rows.Add(row);
        }

        return table;
    }

    private static void AddColumns(DataTable table, List<string> names, IReadOnlyList<string> types, JsonElement firstRow)
    {
        if (names.Count == 0 && firstRow.ValueKind == JsonValueKind.Object)
        {
            names.AddRange(firstRow.EnumerateObject().Select(property => property.Name));
        }
        else if (names.Count == 0 && firstRow.ValueKind == JsonValueKind.Array)
        {
            names.AddRange(Enumerable.Range(1, firstRow.GetArrayLength()).Select(index => $"Column{index}"));
        }

        for (var index = 0; index < names.Count; index++)
        {
            var uniqueName = UniqueName(names[index], table);
            table.Columns.Add(uniqueName, TypeFor(index < types.Count ? types[index] : string.Empty));
        }
    }

    private static Type TypeFor(string typeName)
    {
        return typeName.ToUpperInvariant() switch
        {
            "BOOLEAN" => typeof(bool),
            "INT32" => typeof(int),
            "INT64" or "TIMESTAMP" => typeof(long),
            "FLOAT" => typeof(float),
            "DOUBLE" => typeof(double),
            "DATE" => typeof(DateOnly),
            _ => typeof(string)
        };
    }

    private static object ToValue(JsonElement value, Type columnType)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return DBNull.Value;
        }

        if (columnType == typeof(string)) return value.ToString();
        if (columnType == typeof(bool)) return value.ValueKind == JsonValueKind.True || bool.Parse(value.ToString());
        if (columnType == typeof(int)) return value.ValueKind == JsonValueKind.Number ? value.GetInt32() : int.Parse(value.ToString(), CultureInfo.InvariantCulture);
        if (columnType == typeof(long)) return value.ValueKind == JsonValueKind.Number ? value.GetInt64() : long.Parse(value.ToString(), CultureInfo.InvariantCulture);
        if (columnType == typeof(float)) return value.ValueKind == JsonValueKind.Number ? value.GetSingle() : float.Parse(value.ToString(), CultureInfo.InvariantCulture);
        if (columnType == typeof(double)) return value.ValueKind == JsonValueKind.Number ? value.GetDouble() : double.Parse(value.ToString(), CultureInfo.InvariantCulture);
        if (columnType == typeof(DateOnly)) return DateOnly.Parse(value.ToString(), CultureInfo.InvariantCulture);
        return value.ToString();
    }

    private static string UniqueName(string name, DataTable table)
    {
        var candidate = string.IsNullOrWhiteSpace(name) ? "Column" + (table.Columns.Count + 1) : name;
        var suffix = 1;
        while (table.Columns.Contains(candidate))
        {
            candidate = $"{name}_{suffix++}";
        }

        return candidate;
    }

    private static List<string> ReadStringArray(JsonElement source, params string[] names)
    {
        foreach (var name in names)
        {
            if (source.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array)
            {
                return values.EnumerateArray().Select(value => value.ToString()).ToList();
            }
        }

        return [];
    }

    private static JsonElement ReadProperty(JsonElement source, params string[] names)
    {
        foreach (var name in names)
        {
            if (source.TryGetProperty(name, out var value)) return value;
        }

        return default;
    }

    private static bool TryGetProperty(JsonElement source, string name, out JsonElement value)
    {
        foreach (var property in source.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static void ThrowIfServerError(JsonElement response)
    {
        if (!response.TryGetProperty("code", out var code)) return;
        if (!int.TryParse(code.ToString(), out var numericCode) || numericCode == 200) return;
        throw new InvalidOperationException($"REST server returned code {numericCode}: {ReadMessage(response.GetRawText()) ?? "The server rejected the SQL statement."}");
    }

    private static string? ReadMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String) return message.GetString();
            if (root.TryGetProperty("desc", out var description) && description.ValueKind == JsonValueKind.String) return description.GetString();
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string FormatTreeDatabase(string database)
    {
        var value = database.StartsWith("root.", StringComparison.Ordinal) ? database : $"root.{database}";
        if (value.Split('.').Length < 2 || value.Split('.').Any(part => !TreeIdentifier.IsMatch(part)))
        {
            throw new ArgumentException("Tree database paths must contain simple identifiers.", nameof(database));
        }

        return value;
    }

    private static void ValidateStatement(string sql, bool expectQuery)
    {
        if (string.IsNullOrWhiteSpace(sql) || sql.Contains(';'))
        {
            throw new ArgumentException("Provide one non-empty SQL statement without a trailing delimiter.", nameof(sql));
        }

        var keyword = FirstKeyword(sql);
        var isQuery = keyword is "SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "LIST";
        if (expectQuery != isQuery)
        {
            throw new ArgumentException(expectQuery ? "A read query is required." : "A non-query statement is required.", nameof(sql));
        }
    }

    private static string FirstKeyword(string sql)
    {
        var trimmed = Regex.Replace(sql, @"\A(?:\s|--[^\r\n]*(?:\r?\n|$)|/\*.*?\*/)*", string.Empty,
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var match = Regex.Match(trimmed, @"\A([A-Za-z]+)", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }
}

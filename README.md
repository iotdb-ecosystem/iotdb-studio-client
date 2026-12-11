> **Archived.** Consolidated into [`iotdb-data-browser`](https://github.com/iotdb-ecosystem/iotdb-data-browser) and [`iotdb-rest-dashboard`](https://github.com/iotdb-ecosystem/iotdb-rest-dashboard).

# IoTDB Studio Data Client

A .NET data client for desktop workbench result grids. It maps REST responses from both the Tree and Table models into strongly typed `DataTable` instances.

## Features

- Basic authentication with a bounded timeout and response size.
- Tree and Table query, metadata browsing, and non-query statements.
- Table database context and model-specific REST routing.
- Grid-friendly columns and CLR types for timestamps, numbers, booleans, dates, and text.
- Fixed-size `SELECT` pages for incremental result browsing.
- Injectable `HttpClient` to test requests without a live service.

## Usage

```csharp
var options = new StudioRestOptions(
    new Uri("https://localhost:18080"),
    Environment.GetEnvironmentVariable("IOTDB_USER")!,
    Environment.GetEnvironmentVariable("IOTDB_PASSWORD")!,
    IoTDBModel.Tree,
    database: "root.telemetry");

using var client = new StudioDataClient(options);
DataTable result = await client.QueryPageAsync("SELECT * FROM root.telemetry.device", 0);
```

Supply credentials through the host application's secret/configuration provider. `ExecuteCommandAsync` is intended for schema and write statements; SQL values should be prepared or validated by the calling application.

## Build and test

```sh
dotnet test Iotdb.Studio.Client.Tests/Iotdb.Studio.Client.Tests.csproj
```

Tests run against a mocked HTTP handler and require no server.

## Provenance

This project is the Apache IoTDB counterpart of [`maikebing/Taos.Studio`](https://github.com/maikebing/Taos.Studio), a TDengine GUI tool integration. The upstream repository publishes no reusable license, so this is an independent implementation written for Apache IoTDB and referenced for scope and behaviour only; no upstream code is included.

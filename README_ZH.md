> **已归档。** 功能已合并到 [`iotdb-data-browser`](https://github.com/iotdb-ecosystem/iotdb-data-browser) 与 [`iotdb-rest-dashboard`](https://github.com/iotdb-ecosystem/iotdb-rest-dashboard)。

# IoTDB Studio 数据客户端

面向桌面工作台结果网格的 .NET 数据客户端，可将树模型和表模型的 REST 响应映射为强类型 `DataTable`。

## 功能

- Basic 认证，并限制请求超时和响应大小。
- 支持树/表模型的查询、元数据浏览与非查询语句。
- 支持表模型数据库上下文和模型专属 REST 路由。
- 将时间戳、数字、布尔、日期和文本映射为适合网格展示的列类型。
- 固定大小的 `SELECT` 分页，便于增量浏览结果。
- 可注入 `HttpClient`，无需连接真实服务即可测试请求。

## 用法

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

凭据应由宿主应用的配置或密钥提供方注入。`ExecuteCommandAsync` 用于建模和写入语句；调用方应自行准备或校验 SQL 中的值。

## 构建与测试

```sh
dotnet test Iotdb.Studio.Client.Tests/Iotdb.Studio.Client.Tests.csproj
```

测试使用模拟 HTTP handler，不需要服务端。

## 上游来源

本项目是 [`maikebing/Taos.Studio`](https://github.com/maikebing/Taos.Studio) 的 Apache IoTDB 对应实现，该上游是面向 TDengine 的 GUI 集成。上游仓未声明可复用的开源协议，因此本项目是面向 Apache IoTDB 独立编写的实现，仅参考上游的功能范围与行为，不含上游代码。

namespace Iotdb.Studio.Client;

public sealed record StudioRestOptions
{
    public StudioRestOptions(Uri endpoint, string username, string password, IoTDBModel model, string? database = null,
        TimeSpan? timeout = null, int pageSize = 500)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The endpoint must be an absolute HTTP or HTTPS URI.", nameof(endpoint));
        }

        if (!string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
        {
            throw new ArgumentException("Credentials and query values must not be embedded in the endpoint URI.", nameof(endpoint));
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ArgumentException("A user name is required.", nameof(username));
        }

        if (password is null)
        {
            throw new ArgumentNullException(nameof(password));
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(15);
        if (effectiveTimeout <= TimeSpan.Zero || effectiveTimeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive and at most two minutes.", nameof(timeout));
        }

        if (pageSize is < 1 or > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be between 1 and 10000.");
        }

        Endpoint = NormalizeEndpoint(endpoint);
        Username = username;
        Password = password;
        Model = model;
        Database = database;
        Timeout = effectiveTimeout;
        PageSize = pageSize;
    }

    public Uri Endpoint { get; }

    public string Username { get; }

    public string Password { get; }

    public IoTDBModel Model { get; }

    public string? Database { get; }

    public TimeSpan Timeout { get; }

    public int PageSize { get; }

    private static Uri NormalizeEndpoint(Uri endpoint)
    {
        var path = endpoint.AbsolutePath.TrimEnd('/');
        var suffixes = new[]
        {
            "/rest/table/v1/nonQuery", "/rest/table/v1/query", "/rest/table/v1",
            "/rest/v1/nonQuery", "/rest/v1/query", "/rest/v1"
        };

        foreach (var suffix in suffixes)
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^suffix.Length];
                break;
            }
        }

        return new UriBuilder(endpoint) { Path = string.IsNullOrEmpty(path) ? "/" : path + "/" }.Uri;
    }
}

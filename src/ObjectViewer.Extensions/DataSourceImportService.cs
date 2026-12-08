using ObjectViewer.Core.DataSources;

namespace ObjectViewer.Extensions;

/// <summary>
/// Dispatches imports to registered providers by file extension or explicit format label.
/// One-shot snapshot semantics: after LoadAsync the materialized value is decoupled
/// from the source (PRD FR-142).
/// </summary>
public sealed class DataSourceImportService
{
    private readonly IReadOnlyList<IObjectDataSourceProvider> _providers;

    public DataSourceImportService()
        : this(CreateDefaultProviders())
    {
    }

    public DataSourceImportService(IEnumerable<IObjectDataSourceProvider> providers)
        => _providers = [.. providers];

    public IReadOnlyList<IObjectDataSourceProvider> Providers => _providers;

    public Task<DataSourceLoadResult> ImportFileAsync(string path, DataSourceLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new DataSourceException("文件路径为空");
        return ImportCoreAsync(new DataSourceDescriptor("file", path), options, cancellationToken, Path.GetExtension(path));
    }

    /// <summary>Imports inline text content; formatLabel is e.g. "json", "yaml", "xml", "csv".</summary>
    public Task<DataSourceLoadResult> ImportTextAsync(string formatLabel, string content, string rootName, DataSourceLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(formatLabel))
            throw new DataSourceException("格式标签为空");
        return ImportCoreAsync(new DataSourceDescriptor("text", rootName, content), options, cancellationToken, "." + formatLabel.TrimStart('.'));
    }

    /// <summary>
    /// Executes a user-submitted database query and materializes the result (PRD FR-146).
    /// The connection string never leaves the request payload: the descriptor's location
    /// is a safe "dbquery://" label.
    /// </summary>
    public Task<DataSourceLoadResult> ImportQueryAsync(DatabaseQueryRequest request, DataSourceLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        options ??= DataSourceLoadOptions.Default;
        var descriptor = new DataSourceDescriptor(DatabaseQueryRequest.SourceKind, request.SafeLocation, request);
        var provider = _providers.FirstOrDefault(p => p.CanHandle(descriptor));
        if (provider is null)
        {
            var known = _providers.OfType<AdoNetDataSourceProvider>().Select(p => p.ProviderName);
            throw new DataSourceException(
                $"没有可处理 '{request.ProviderName}' 的数据库 Provider" +
                $"(内置: {string.Join(", ", known)};其他数据库请注册 AdoNetDataSourceProvider + 对应 DbProviderFactory)");
        }
        return provider.LoadAsync(descriptor, options, cancellationToken);
    }

    private Task<DataSourceLoadResult> ImportCoreAsync(DataSourceDescriptor descriptor, DataSourceLoadOptions? options, CancellationToken cancellationToken, string extension)
    {
        options ??= DataSourceLoadOptions.Default;
        var provider = _providers.FirstOrDefault(p =>
            p.SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
        if (provider is null)
            throw new DataSourceException($"不支持的数据源类型: {extension}(支持: {string.Join(", ", _providers.SelectMany(p => p.SupportedExtensions).Distinct())})");

        return provider.LoadAsync(descriptor, options, cancellationToken);
    }

    private static IObjectDataSourceProvider[] CreateDefaultProviders()
        =>
        [
            new JsonDataSourceProvider(),
            new YamlDataSourceProvider(),
            new XmlDataSourceProvider(),
            new CsvDataSourceProvider(),
            new SqliteDataSourceProvider(),
        ];
}

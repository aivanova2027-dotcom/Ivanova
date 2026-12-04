namespace TaskTracker.Api.Storage;

public sealed class LocalAttachmentFileStorage(IWebHostEnvironment environment, IConfiguration configuration) : IAttachmentFileStorage
{
    private readonly string _rootPath = Path.GetFullPath(Path.IsPathRooted(configuration["FileStorage:RootPath"] ?? "uploads")
        ? configuration["FileStorage:RootPath"]!
        : Path.Combine(environment.ContentRootPath, configuration["FileStorage:RootPath"] ?? "uploads"));

    public async Task<string> SaveAsync(Stream content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_rootPath);
        var storageKey = Guid.NewGuid().ToString("N");
        var path = GetPath(storageKey);
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            await content.CopyToAsync(target, cancellationToken);
            return storageKey;
        }
        catch
        {
            if (File.Exists(path)) File.Delete(path);
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(storageKey);
        Stream? stream = File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string GetPath(string storageKey)
    {
        if (storageKey.Length != 32 || !Guid.TryParseExact(storageKey, "N", out _))
            throw new ArgumentException("The attachment storage key is invalid.", nameof(storageKey));

        var path = Path.GetFullPath(Path.Combine(_rootPath, storageKey));
        if (!path.StartsWith(_rootPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The attachment storage key is invalid.", nameof(storageKey));
        return path;
    }
}

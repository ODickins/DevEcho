using System.Collections.Concurrent;
using DevEcho.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace DevEcho.Server.Calls;

/// <summary>Uploaded files for File download processors, cached in memory after the first read.</summary>
public sealed class FileStore(IDbContextFactory<DevEchoDbContext> factory)
{
    private const long MaxCachedBytes = 64 * 1024 * 1024;
    private readonly ConcurrentDictionary<Guid, StoredFile> _cache = new();

    public async Task<StoredFile?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out var cached))
        {
            return cached;
        }

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (file is not null)
        {
            if (_cache.Values.Sum(f => f.Size) + file.Size > MaxCachedBytes)
            {
                _cache.Clear();
            }

            _cache[id] = file;
        }

        return file;
    }

    /// <summary>A stored file with the same name, type and bytes, or a new one.</summary>
    public async Task<StoredFile> FindOrAddAsync(string fileName, string contentType, byte[] data, CancellationToken cancellationToken)
    {
        await using (var db = await factory.CreateDbContextAsync(cancellationToken))
        {
            var size = data.LongLength;
            var candidates = await db.Files.AsNoTracking()
                .Where(f => f.FileName == fileName && f.ContentType == contentType && f.Size == size)
                .OrderBy(f => f.Id)
                .Select(f => f.Id)
                .ToListAsync(cancellationToken);
            foreach (var id in candidates)
            {
                var existing = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
                if (existing is not null && existing.Data.AsSpan().SequenceEqual(data))
                {
                    return existing;
                }
            }
        }

        return await AddAsync(fileName, contentType, data, cancellationToken);
    }

    public async Task<StoredFile> AddAsync(string fileName, string contentType, byte[] data, CancellationToken cancellationToken)
    {
        var file = new StoredFile
        {
            Id = Guid.CreateVersion7(),
            FileName = fileName,
            ContentType = contentType,
            Data = data,
            Size = data.LongLength,
            CreatedAt = DateTime.UtcNow,
        };
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Files.Add(file);
        await db.SaveChangesAsync(cancellationToken);
        return file;
    }
}

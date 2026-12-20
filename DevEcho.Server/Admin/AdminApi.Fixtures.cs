using Microsoft.Extensions.Options;

namespace DevEcho.Server.Admin;

/// <summary>A file in the fixtures folder that Static file steps serve.</summary>
public sealed record FixtureFileDto(string Path, long Size, DateTime ModifiedAt);

public static partial class AdminApi
{
    private const int MaxFixtureListing = 2000;

    /// <summary>The fixtures folder: list it, and upload a file into it from the Static file step.</summary>
    private static void MapFixtures(RouteGroupBuilder fixtures)
    {
        fixtures.MapGet("/", (IOptionsMonitor<DevEchoOptions> options, IHostEnvironment environment) =>
        {
            var root = options.CurrentValue.ResolveFixturesPath(environment.ContentRootPath);
            if (!Directory.Exists(root))
            {
                return Results.Ok(new { root, files = Array.Empty<FixtureFileDto>() });
            }

            var files = new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
                .Take(MaxFixtureListing)
                .Select(f => new FixtureFileDto(Path.GetRelativePath(root, f.FullName).Replace('\\', '/'), f.Length, f.LastWriteTimeUtc))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Results.Ok(new { root, files });
        });

        fixtures.MapPost("/", async (HttpRequest request, IOptionsMonitor<DevEchoOptions> options, IHostEnvironment environment, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Send the file as multipart/form-data."] });
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Choose a file to upload."] });
            }

            if (file.Length > MaxUploadBytes)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Files can be at most 50 MB."] });
            }

            var root = options.CurrentValue.ResolveFixturesPath(environment.ContentRootPath);
            if (FixturePath(root, form["folder"].ToString(), Path.GetFileName(file.FileName)) is not { } target)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["folder"] = ["Use a folder inside the fixtures folder, such as users or orders/2026."] });
            }

            var overwrite = string.Equals(form["overwrite"], "true", StringComparison.OrdinalIgnoreCase);
            if (File.Exists(target.Full) && !overwrite)
            {
                return Results.Conflict(new { errorMessage = $"{target.Relative} already exists. Upload again with overwrite to replace it.", path = target.Relative });
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target.Full)!);
            var temp = target.Full + ".uploading";
            await using (var stream = File.Create(temp))
            {
                await file.CopyToAsync(stream, ct);
            }

            File.Move(temp, target.Full, overwrite: true);
            return Results.Ok(new FixtureFileDto(target.Relative, file.Length, DateTime.UtcNow));
        }).DisableAntiforgery();

        // DELETE {admin}/api/fixtures?path=users/1.json removes one file (never a folder, never outside the fixtures folder).
        fixtures.MapDelete("/", (string? path, IOptionsMonitor<DevEchoOptions> options, IHostEnvironment environment) =>
        {
            var root = options.CurrentValue.ResolveFixturesPath(environment.ContentRootPath);
            var parts = (path ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || FixturePath(root, string.Join('/', parts[..^1]), parts[^1]) is not { } target)
            {
                return ValidationProblem(new Dictionary<string, string[]> { ["path"] = ["Give the path of a file inside the fixtures folder."] });
            }

            if (!File.Exists(target.Full))
            {
                return Results.NotFound(new { errorMessage = $"{target.Relative} doesn't exist." });
            }

            File.Delete(target.Full);
            return Results.Ok(new { deleted = target.Relative });
        });
    }

    /// <summary>
    /// Where an uploaded fixture goes: inside the fixtures folder, never outside it (no "..", rooted paths, drive letters
    /// or odd characters). Null when the folder or name isn't allowed.
    /// </summary>
    internal static (string Full, string Relative)? FixturePath(string root, string? folder, string? fileName)
    {
        var name = fileName?.Trim() ?? string.Empty;
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':']) >= 0
            || name.EndsWith(".uploading", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var parts = (folder ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Contains(':')))
        {
            return null;
        }

        var relative = string.Join('/', parts.Append(name));
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSeparator, StringComparison.Ordinal) ? (full, relative) : null;
    }
}

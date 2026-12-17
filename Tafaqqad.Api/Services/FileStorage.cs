namespace Tafaqqad.Api.Services;

public interface IFileStorage
{
    /// Saves the file under Uploads/{folder} and returns a relative path like "office-requests/abc/xyz.pdf".
    Task<string> SaveAsync(IFormFile file, string folder);
    void DeleteFolder(string folder);
    string? ResolvePath(string relativePath);
    void DeleteFile(string relativePath);

    // C1c: saves ready-made bytes (e.g. a generated PDF) as Uploads/{folder}/{fileName}
    Task<string> SaveBytesAsync(byte[] data, string folder, string fileName);
    // S2: copies a stored file into Uploads/{folder} under a new name. Null if the source file is missing.
    string? CopyFile(string relativePath, string folder);
}

public class LocalFileStorage : IFileStorage
{
    private readonly string _root;

    // Uploads live next to the app, NOT in wwwroot, so they are never served publicly.
    public LocalFileStorage(IWebHostEnvironment env) =>
        _root = Path.Combine(env.ContentRootPath, "Uploads");

    public async Task<string> SaveAsync(IFormFile file, string folder)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var name = $"{Guid.NewGuid():N}{ext}";           // we choose the name, never the user
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);

        await using var stream = File.Create(Path.Combine(dir, name));
        await file.CopyToAsync(stream);

        return $"{folder}/{name}";
    }

    // C1c: the caller picks a safe file name; the file is written to a temp name first and then
    // moved into place, so a reader never sees a half-written PDF
    public async Task<string> SaveBytesAsync(byte[] data, string folder, string fileName)
    {
        if (Path.GetFileName(fileName) != fileName)
            throw new ArgumentException("The file name must not contain a path.", nameof(fileName));

        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir, $"{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(tempPath, data);
        File.Move(tempPath, Path.Combine(dir, fileName), overwrite: true);

        return $"{folder}/{fileName}";
    }
    public string? CopyFile(string relativePath, string folder)
    {
        var source = ResolvePath(relativePath);   // only files that exist inside Uploads/
        if (source is null) return null;

        var ext = Path.GetExtension(source).ToLowerInvariant();
        var name = $"{Guid.NewGuid():N}{ext}";
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);

        File.Copy(source, Path.Combine(dir, name));
        return $"{folder}/{name}";
    }

    public void DeleteFolder(string folder)
    {
        var dir = Path.Combine(_root, folder);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    // Returns the full path only if the file exists AND is inside the Uploads folder
    // (blocks tricks like "../../appsettings.json").
    public string? ResolvePath(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relativePath));
        var rootWithSeparator = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) && File.Exists(full)
            ? full
            : null;
    }

    public void DeleteFile(string relativePath)
    {
        var path = ResolvePath(relativePath);
        if (path is not null) File.Delete(path);
    }
}
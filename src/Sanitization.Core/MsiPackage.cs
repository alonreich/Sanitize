using System.Runtime.InteropServices;

namespace Sanitization.Core;

internal static partial class MsiPackage
{
    private const long MaxPartBytes = 300L * 1024 * 1024;
    private const long MaxTotalBytes = 1024L * 1024 * 1024;

    [LibraryImport("msi.dll", EntryPoint = "MsiOpenDatabaseW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint OpenDatabase(string path, nint persist, out nint handle);

    [LibraryImport("msi.dll", EntryPoint = "MsiDatabaseOpenViewW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint OpenView(nint database, string query, out nint view);

    [LibraryImport("msi.dll", EntryPoint = "MsiViewExecute")]
    private static partial uint Execute(nint view, nint record);

    [LibraryImport("msi.dll", EntryPoint = "MsiViewFetch")]
    private static partial uint Fetch(nint view, out nint record);

    [LibraryImport("msi.dll", EntryPoint = "MsiRecordDataSize")]
    private static partial uint DataSize(nint record, uint field);

    [LibraryImport("msi.dll", EntryPoint = "MsiRecordReadStream")]
    private static partial uint ReadStream(nint record, uint field, [Out] byte[] buffer, ref uint size);

    [LibraryImport("msi.dll", EntryPoint = "MsiCloseHandle")]
    private static partial uint Close(nint handle);

    internal static bool IsCabinet(ReadOnlySpan<byte> data) => data.Length > 36 && data[..4].SequenceEqual("MSCF"u8);

    internal static List<byte[]> Streams(string msiPath)
    {
        var result = new List<byte[]>();
        if (OpenDatabase(msiPath, 0, out var db) != 0) return result;
        try
        {
            if (OpenView(db, "SELECT `Data` FROM `_Streams`", out var view) != 0) return result;
            try
            {
                if (Execute(view, 0) != 0) return result;
                long total = 0;
                while (Fetch(view, out var record) == 0)
                {
                    try
                    {
                        var size = DataSize(record, 1);
                        if (size == 0 || size > MaxPartBytes || (total += size) > MaxTotalBytes) continue;
                        var buffer = new byte[size];
                        var read = size;
                        if (ReadStream(record, 1, buffer, ref read) == 0) result.Add(read == size ? buffer : buffer[..(int)read]);
                    }
                    finally { Close(record); }
                }
            }
            finally { Close(view); }
        }
        finally { Close(db); }
        return result;
    }

    internal static async Task<List<(string Name, byte[] Data)>> PartsAsync(string msiPath, CancellationToken ct)
    {
        var parts = new List<(string, byte[])> { ("installer tables", await File.ReadAllBytesAsync(msiPath, ct)) };
        var temp = Path.Combine(Path.GetTempPath(), "sanitize-msi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var n = 0;
            long total = 0;
            foreach (var stream in Streams(msiPath))
            {
                ct.ThrowIfCancellationRequested();
                if (!IsCabinet(stream)) { parts.Add(("embedded file " + ++n, stream)); continue; }
                var cab = Path.Combine(temp, "c" + ++n + ".cab");
                var outDir = Path.Combine(temp, "x" + n);
                Directory.CreateDirectory(outDir);
                await File.WriteAllBytesAsync(cab, stream, ct);
                var extract = Path.Combine(Environment.SystemDirectory, "extrac32.exe");
                var r = await Proc.RunAsync(extract, temp, ["/Y", "/E", "/L", outDir, cab], ct);
                if (r.ExitCode != 0) continue;
                var root = Path.GetFullPath(outDir).TrimEnd('\\') + "\\";
                foreach (var file in Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories))
                {
                    var full = Path.GetFullPath(file);
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    var length = new FileInfo(full).Length;
                    if (length > MaxPartBytes || (total += length) > MaxTotalBytes) continue;
                    parts.Add((Path.GetFileName(full), await File.ReadAllBytesAsync(full, ct)));
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
        return parts;
    }
}

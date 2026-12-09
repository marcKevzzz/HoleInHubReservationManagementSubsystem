namespace HoleInHubReservationManagementSubsystem.ViewModels;

internal static class EditorImageUploads
{
    public static string[] FileNames(IEnumerable<IFormFile> files) => files
        .Select(file => Path.GetFileName(file.FileName.Replace('\\', '/')))
        .Select(name => new string(name.Where(character => !char.IsControl(character)).Take(255).ToArray()))
        .ToArray();

    public static async Task<IReadOnlyList<byte[]>> ReadAsync(IReadOnlyList<IFormFile> files, CancellationToken ct)
    {
        if (files.Count > 8 || files.Any(file => file.Length > 12 * 1024 * 1024)
            || files.Sum(file => file.Length) > 20 * 1024 * 1024)
        { throw new ArgumentException("Choose up to eight files, 4 MB per photo, 12 MB per MP4, and 20 MB in total."); }

        var uploads = new List<byte[]>();
        foreach (var file in files)
        {
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            uploads.Add(stream.ToArray());
        }
        return uploads;
    }
}

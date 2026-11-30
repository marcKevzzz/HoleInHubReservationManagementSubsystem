namespace HoleInHub.Business.Services;

public sealed record BookingClip(string Id, string Name, string Source, string Poster);
public sealed record BookingMediaItem(string Src, string Type, string? Poster = null);

public static class BookingGallery
{
    public const string Fallback = "/media/facebook/venue-overview.webp";
    public static IReadOnlyList<BookingClip> Clips { get; } = [
        Clip("bays-1-2-3-a", "Bays 1–3 · View 1"), Clip("bays-1-2-3-b", "Bays 1–3 · View 2"),
        Clip("bays-4-5-a", "Bays 4–5 · View 1"), Clip("bays-4-5-b", "Bays 4–5 · View 2"),
        Clip("vip-a", "VIP bays · View 1"), Clip("vip-b", "VIP bays · View 2")
    ];

    private static BookingClip Clip(string id, string name) => new(id, name, $"/media/bays/{id}.mp4", $"/media/bays/{id}.webp");

    public static void Validate(string[] clips, string? cover)
    {
        if (clips.Length > Clips.Count || clips.Distinct().Count() != clips.Length
            || clips.Any(id => !Clips.Any(clip => clip.Id == id)))
        { throw new ArgumentException("Choose distinct videos from the venue library."); }
        if (!string.IsNullOrEmpty(cover) && !clips.Contains(cover))
        { throw new ArgumentException("Choose a cover from the selected videos."); }
    }

    public static string Cover(string[] photos, string? cover) =>
        Clips.FirstOrDefault(clip => clip.Id == cover)?.Poster ?? photos.FirstOrDefault() ?? Fallback;

    public static BookingMediaItem[] Items(string[] photos, string[] clips)
    {
        var items = photos.Select(photo => new BookingMediaItem(photo, "image"))
            .Concat(clips.Select(id => Clips.FirstOrDefault(clip => clip.Id == id)).OfType<BookingClip>()
                .Select(clip => new BookingMediaItem(clip.Source, "video", clip.Poster))).ToArray();
        return items.Length == 0 ? [new(Fallback, "image")] : items;
    }
}

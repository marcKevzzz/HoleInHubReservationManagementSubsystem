using HoleInHub.Business.Services;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public static class BayBookingMedia
{
    public static string[] DefaultPhotos(IConfiguration configuration, string id, string? coverClip)
    {
        var photos = ConfiguredPaths(configuration, id).Where(path => !BookingGallery.IsVideo(path)).ToArray();
        if (photos.Length > 0) { return photos; }
        var cover = configuration[$"BookingMedia:BayCovers:{id}"];
        if (coverClip is not null && (cover is null || BookingGallery.Cover([], coverClip) == cover)) { return []; }
        return SafePath(cover) && !BookingGallery.IsVideo(cover!) ? [cover!] : [BookingGallery.Fallback];
    }

    public static (string[] Clips, string? Cover) DefaultVideos(IConfiguration configuration, string id, bool hasPhotos)
    {
        var paths = ConfiguredPaths(configuration, id).ToArray();
        var clips = paths
            .Select(path => BookingGallery.Clips.FirstOrDefault(clip => clip.Source == path))
            .OfType<BookingClip>().ToArray();
        var coverPath = configuration[$"BookingMedia:BayCovers:{id}"];
        var cover = clips.FirstOrDefault(clip => clip.Poster == coverPath)
            ?? (!hasPhotos && paths.All(BookingGallery.IsVideo) ? clips.FirstOrDefault() : null);
        return (clips.Select(clip => clip.Id).ToArray(), cover?.Id);
    }

    public static bool SafePath(string? path) => path is not null && path.StartsWith("/media/", StringComparison.Ordinal)
        && !path.Contains("..") && !path.Contains('\\') && !path.Contains('?') && !path.Contains('#') && !path.Any(char.IsControl);

    private static IEnumerable<string> ConfiguredPaths(IConfiguration configuration, string id) =>
        (configuration.GetSection($"BookingMedia:Bays:{id}").Get<string[]>() ?? []).Where(SafePath).Distinct();
}

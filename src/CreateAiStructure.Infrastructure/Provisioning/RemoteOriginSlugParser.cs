using System.Buffers;

namespace CreateAiStructure.Infrastructure.Provisioning;

/// <summary>
/// Parses a Git remote URL (URL form or SCP form) into an <c>owner/repo</c> slug. Host-agnostic, so it also
/// works for GitHub Enterprise hosts.
/// </summary>
internal static class RemoteOriginSlugParser
{
    private const string GitSuffix = ".git";

    private static readonly SearchValues<char> AllowedSegmentCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._-");

    /// <summary>Attempts to extract the <c>owner/repo</c> slug from a remote URL.</summary>
    /// <param name="remoteUrl">The raw remote URL, for example the output of <c>git remote get-url origin</c>.</param>
    /// <param name="slug">The <c>owner/repo</c> slug on success; otherwise <see cref="string.Empty"/>.</param>
    /// <returns><see langword="true"/> if a slug was extracted; otherwise <see langword="false"/>.</returns>
    public static bool TryParse(string? remoteUrl, out string slug)
    {
        slug = string.Empty;

        if (string.IsNullOrWhiteSpace(remoteUrl))
        {
            return false;
        }

        var path = ExtractPath(remoteUrl.Trim());
        if (path is null)
        {
            return false;
        }

        path = path.Trim('/');
        if (path.EndsWith(GitSuffix, StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^GitSuffix.Length];
        }

        path = path.Trim('/');

        // Leading/trailing slashes are trimmed, so an empty segment always yields more than two segments.
        var segments = path.Split('/');
        if (segments.Length != 2 || !IsValidSegment(segments[0]) || !IsValidSegment(segments[1]))
        {
            return false;
        }

        slug = $"{segments[0]}/{segments[1]}";
        return true;
    }

    /// <summary>
    /// Attempts to validate a bare <c>owner/repo</c> slug, such as the <c>full_name</c> returned by <c>gh api</c>.
    /// Surrounding whitespace is trimmed and case is preserved; URL/SCP forms and a <c>.git</c> suffix are not accepted.
    /// </summary>
    /// <param name="candidate">The raw candidate slug.</param>
    /// <param name="slug">The normalized <c>owner/repo</c> slug on success; otherwise <see cref="string.Empty"/>.</param>
    /// <returns><see langword="true"/> if the candidate is a valid slug; otherwise <see langword="false"/>.</returns>
    internal static bool TryParseSlug(string? candidate, out string slug)
    {
        slug = string.Empty;

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var segments = candidate.Trim().Split('/');
        if (segments.Length != 2 || !IsValidSegment(segments[0]) || !IsValidSegment(segments[1]))
        {
            return false;
        }

        slug = $"{segments[0]}/{segments[1]}";
        return true;
    }

    /// <summary>
    /// An owner or repository name: non-empty, only ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>; never
    /// starting with <c>-</c> (option injection) and never a <c>.</c>/<c>..</c> path segment. Not trimmed.
    /// </summary>
    /// <param name="segment">The candidate segment.</param>
    /// <returns><see langword="true"/> if the segment is a safe owner or repository name; otherwise <see langword="false"/>.</returns>
    internal static bool IsValidSegment(string? segment) =>
        !string.IsNullOrEmpty(segment)
        && !segment.StartsWith('-')
        && segment is not ("." or "..")
        && !segment.AsSpan().ContainsAnyExcept(AllowedSegmentCharacters);

    private static string? ExtractPath(string remote)
    {
        if (remote.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(remote, UriKind.Absolute, out var uri) ? uri.AbsolutePath : null;
        }

        var colonIndex = remote.IndexOf(':', StringComparison.Ordinal);
        return colonIndex > 0 ? remote[(colonIndex + 1)..] : null;
    }
}

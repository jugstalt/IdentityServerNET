using System;
using System.IO;

namespace IdentityServerNET.Services.DbContext;

/// <summary>
/// Guards file names built from (possibly user-supplied) ids in the FileBlob stores against
/// path traversal: an id must be a single path segment without separators or "..".
/// </summary>
internal static class FileBlobPathGuard
{
    private static readonly char[] _forbiddenChars = { '/', '\\', ':', '\0' };

    public static bool IsSafeFileNameSegment(string? segment)
    {
        if (String.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        if (segment.IndexOfAny(_forbiddenChars) >= 0 ||
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            segment.Contains(".."))
        {
            return false;
        }

        return true;
    }
}

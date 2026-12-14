namespace EzPocket.Services;

internal static class TargetPaths
{
    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static bool Equal(string? left, string? right) => string.Equals(left, right, Comparison);

    /// <summary>Returns whether a path sits directly inside a root, including drive roots such as <c>E:\</c>.</summary>
    public static bool IsDirectChild(string root, string path) =>
        Equal(Path.GetDirectoryName(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));

    public static bool Contains(string root, string path)
    {
        string normalizedRoot = Path.GetFullPath(root);
        string normalizedPath = Path.GetFullPath(path);
        string prefix = Path.EndsInDirectorySeparator(normalizedRoot)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return Equal(normalizedRoot, normalizedPath) || normalizedPath.StartsWith(prefix, Comparison);
    }
}

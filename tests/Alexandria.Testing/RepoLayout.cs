namespace Alexandria.Testing;

/// <summary>Finds the repository on disk, for the files tests read directly.</summary>
public static class RepoLayout
{
    private static readonly Lazy<string> RootDirectory = new(FindRoot);

    /// <summary>The directory that holds <c>Alexandria.slnx</c>.</summary>
    public static string Root => RootDirectory.Value;

    /// <summary>The <c>tests</c> directory.</summary>
    public static string Tests => Path.Combine(Root, "tests");

    /// <summary>The <c>src</c> directory.</summary>
    public static string Source => Path.Combine(Root, "src");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Alexandria.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Alexandria.slnx was not found in or above '{AppContext.BaseDirectory}'.");
    }
}

using System.Diagnostics;

namespace CreateAiStructure.Tests.Shared;

/// <summary>
/// Creates and removes directory reparse points for real-disk tests without requiring elevation or Developer Mode.
/// On Windows an NTFS junction is created with <c>cmd /c mklink /J</c>; elsewhere a directory symbolic link is used.
/// </summary>
/// <remarks>
/// Kept dependency-free so other test projects can link this file (see the <c>TestSupport</c> link convention in the
/// test <c>.csproj</c> files).
/// </remarks>
internal static class DirectoryJunction
{
    private static readonly TimeSpan MklinkTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Creates a directory junction (Windows) or directory symbolic link (other platforms).</summary>
    /// <param name="linkPath">The path of the link to create; it must not exist.</param>
    /// <param name="targetPath">The directory the link points to.</param>
    /// <exception cref="InvalidOperationException">The link could not be created.</exception>
    public static void Create(string linkPath, string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(linkPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }

        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(targetPath);

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink /J.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(MklinkTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"mklink /J timed out creating '{linkPath}'.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"mklink /J '{linkPath}' -> '{targetPath}' failed with exit code {process.ExitCode}: {stdout.Result}{stderr.Result}");
        }
    }

    /// <summary>
    /// Removes the link itself, never recursing into (or deleting) its target. Missing links are ignored.
    /// </summary>
    /// <param name="linkPath">The path of the link to remove.</param>
    public static void Delete(string linkPath)
    {
        try
        {
            Directory.Delete(linkPath, recursive: false);
        }
        catch (DirectoryNotFoundException)
        {
            // Already gone.
        }
        catch (FileNotFoundException)
        {
            // Already gone.
        }
    }
}

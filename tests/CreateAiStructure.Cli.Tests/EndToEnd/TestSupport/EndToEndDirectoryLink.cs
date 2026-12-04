using System.Diagnostics;

namespace CreateAiStructure.Cli.Tests.EndToEnd.TestSupport;

/// <summary>
/// Creates and removes directory reparse points for the end-to-end tests without elevation or Developer Mode:
/// an NTFS junction via <c>cmd /c mklink /J</c> on Windows, a directory symbolic link elsewhere.
/// </summary>
internal static class EndToEndDirectoryLink
{
    private static readonly TimeSpan MklinkTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Creates a junction (Windows) or directory symbolic link (other platforms) at <paramref name="linkPath"/>.</summary>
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
        foreach (var argument in new[] { "/c", "mklink", "/J", linkPath, targetPath })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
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

    /// <summary>Removes the link itself (non-recursive), never touching its target. A missing link is ignored.</summary>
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

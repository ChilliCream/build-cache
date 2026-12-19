using System.Security.Cryptography;

namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// The plugin files this tool carries: the plugin assembly and its MSBuild imports.
/// </summary>
internal static class PluginPayload
{
    public const string AssemblyFileName = "ChilliCream.Build.Cache.dll";
    public const string TargetsFileName = "ChilliCream.Build.Cache.targets";
    public const string UserLevelTargetsFileName = "ChilliCream.Build.Cache.UserLevel.targets";

    public const string ConfigurationFileName = "ChilliCream.Build.Cache.Configuration.xml";

    private static readonly string[] s_fileNames =
        [AssemblyFileName, TargetsFileName, UserLevelTargetsFileName, ConfigurationFileName];

    /// <summary>
    /// Copies the plugin into a subfolder of <paramref name="pluginsDirectory"/> named after the
    /// content of the files, and returns that subfolder. A running MSBuild server keeps a loaded
    /// plugin assembly, so a changed plugin must be loaded from a new path.
    /// </summary>
    public static string Install(string pluginsDirectory)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "plugin");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var name in s_fileNames)
        {
            var file = Path.Combine(source, name);
            if (!File.Exists(file))
            {
                throw new ToolException($"the tool is incomplete: {file} is missing.");
            }

            hash.AppendData(File.ReadAllBytes(file));
        }

        var target = Path.Combine(pluginsDirectory, Convert.ToHexStringLower(hash.GetHashAndReset())[..16]);
        Directory.CreateDirectory(target);
        foreach (var name in s_fileNames)
        {
            var destination = Path.Combine(target, name);
            if (!File.Exists(destination))
            {
                File.Copy(Path.Combine(source, name), destination);
            }
        }

        return target;
    }
}

/// <summary>
/// An error to show the user without a stack trace.
/// </summary>
internal sealed class ToolException(string message) : Exception(message);

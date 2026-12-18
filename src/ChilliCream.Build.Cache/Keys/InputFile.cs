namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// A file that is an input of a project build.
/// </summary>
/// <param name="FullPath">The file path.</param>
/// <param name="HashContent">
/// Whether the content is hashed. Files of the .NET SDK and of the NuGet package folder are
/// immutable for a given path (the path contains the version), so only their path is recorded.
/// </param>
internal readonly record struct InputFile(string FullPath, bool HashContent);

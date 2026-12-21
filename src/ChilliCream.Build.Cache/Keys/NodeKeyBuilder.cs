using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Computes node keys.
/// </summary>
/// <remarks>
/// A key covers, in this order: the schema version, the toolchain, the checkout root
/// (or common git directory when sharing is enabled), the salt, the allowlisted environment
/// variables, the project path, the included evaluated properties, the evaluated items, the
/// content of every input file and the keys of all referenced nodes. Keys are built from inputs
/// only, so a dependency that changes changes every dependent key.
/// </remarks>
internal sealed class NodeKeyBuilder
{
    private readonly KeyContext _context;
    private readonly bool _recordProperties;
    private readonly string? _sharedRoot;

    public NodeKeyBuilder(KeyContext context, bool recordProperties, string? sharedRoot = null)
    {
        _context = context;
        _sharedRoot = sharedRoot;
        _recordProperties = recordProperties;
    }

    /// <summary>
    /// Global properties left out of labels. Solution builds set them globally on every project;
    /// a project built on its own evaluates the same values as ordinary properties, which the
    /// key covers through the property hash.
    /// </summary>
    public static readonly IReadOnlySet<string> UnlabeledGlobalProperties =
        new HashSet<string>(["Configuration", "Platform"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Item types left out of the key, both from the item hash and from the input files.
    /// <c>ProjectCachePlugin</c> carries this plugin's own settings as metadata (mode, store root,
    /// explain), and its include is the plugin assembly; switching from ReadWrite to Verify,
    /// turning on explanations or loading the same plugin from another path must find the same
    /// entries. The plugin's identity is part of the key through the toolchain line.
    /// </summary>
    public static readonly IReadOnlySet<string> UnhashedItemTypes =
        new HashSet<string>(["ProjectCachePlugin"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The SDK property that makes a build read the commit from <c>.git</c>.
    /// </summary>
    public const string SourceControlQueriesProperty = "EnableSourceControlManagerQueries";

    /// <summary>
    /// The name the commit has among a key's environment values.
    /// </summary>
    public const string SourceRevisionName = "git HEAD";

    /// <summary>
    /// Returns the label of a node: its project path relative to the repository root, followed
    /// by the global properties that tell nodes of the same project apart, such as
    /// <c>TargetFramework</c>. The label is part of the key.
    /// </summary>
    public string GetLabel(ProjectSnapshot project)
    {
        var path = _context.Files.ToRelative(project.FullPath) ?? project.FullPath;
        var globals = project.GlobalProperties
            .Where(property => !UnlabeledGlobalProperties.Contains(property.Key))
            .Where(property => _context.Properties.Includes(property.Key, property.Value))
            .OrderBy(property => property.Key, StringComparer.OrdinalIgnoreCase)
            .Select(property => $"{property.Key}={(_sharedRoot is null ? property.Value : Canonicalize(property.Value, property.Key))}")
            .ToArray();
        return globals.Length == 0 ? path : $"{path} ({string.Join(", ", globals)})";
    }

    /// <summary>
    /// Computes the key of one node.
    /// </summary>
    /// <param name="project">The node's evaluated state.</param>
    /// <param name="dependencies">The labels and keys of the nodes this node references.</param>
    public NodeKey Compute(ProjectSnapshot project, IEnumerable<KeyValuePair<string, string>> dependencies)
    {
        var label = GetLabel(project);

        var includedProperties = project.Properties
            .Where(property => _context.Properties.Includes(property.Key, property.Value))
            .Select(property => new KeyValuePair<string, string>(property.Key, Canonicalize(property.Value, property.Key)))
            .OrderBy(property => property.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var propertiesHash = HashPairs(includedProperties);
        var itemsHash = HashItems(project.Items.Where(item => !UnhashedItemTypes.Contains(item.ItemType)));

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var stamps = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        var assets = _sharedRoot is null ? null : project.GetFullPathProperty("ProjectAssetsFile");
        foreach (var input in InputFileCollector.Collect(project, _context.Files, _context.OutputRoots))
        {
            var display = _context.Files.ToRelative(input.FullPath) ?? input.FullPath;
            if (input.HashContent)
            {
                files[display] = _context.Hashes.GetHash(input.FullPath, out var stamp);
                if (stamp != FileStamp.Missing && input.FullPath == assets)
                {
                    files[display] = ContentHash.OfText(WorkTreePaths.Normalize(File.ReadAllText(assets), _context.RepositoryRoot));
                }

                stamps[input.FullPath] = stamp;
            }
            else
            {
                files[display] = "path";
            }
        }

        var sortedDependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (dependencyLabel, dependencyKey) in dependencies)
        {
            // Two references can share a label when they differ only in Configuration or Platform.
            var name = sortedDependencies.ContainsKey(dependencyLabel) ? $"{dependencyLabel} #{dependencyKey[..12]}" : dependencyLabel;
            sortedDependencies[name] = dependencyKey;
        }

        var environment = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in _context.EnvironmentValues)
        {
            if (value is not null)
            {
                environment[name] = value;
            }
        }

        if (string.Equals(project.GetProperty(SourceControlQueriesProperty), "true", StringComparison.OrdinalIgnoreCase))
        {
            environment[SourceRevisionName] = _context.SourceRevision ?? "none";
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Line(string name, string value)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name));
            hash.AppendData("\0"u8);
            hash.AppendData(Encoding.UTF8.GetBytes(value));
            hash.AppendData("\n"u8);
        }

        Line("schema", KeyContext.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        Line("toolchain", _context.Toolchain);
        // Windows spells the common directory in whatever casing git or the build was given.
        Line(
            _sharedRoot is null ? "root" : "shared-root",
            _sharedRoot is { } shared && OperatingSystem.IsWindows() ? shared.ToUpperInvariant() : _sharedRoot ?? _context.RepositoryRoot);
        Line("salt", _context.Salt);
        foreach (var (name, value) in _context.EnvironmentValues)
        {
            Line("env:" + name, value ?? "\u0001unset");
        }

        if (environment.TryGetValue(SourceRevisionName, out var sourceRevision))
        {
            Line("source-revision", sourceRevision);
        }

        Line("project", label);
        Line("properties", propertiesHash);
        Line("items", itemsHash);
        foreach (var (path, fileHash) in files)
        {
            Line("file:" + path, fileHash);
        }

        foreach (var (dependencyLabel, dependencyKey) in sortedDependencies)
        {
            Line("dependency:" + dependencyLabel, dependencyKey);
        }

        var components = new KeyComponents(
            label,
            _context.Toolchain,
            environment,
            propertiesHash,
            itemsHash,
            files,
            sortedDependencies,
            _recordProperties
                ? includedProperties.ToDictionary(property => property.Key, property => property.Value, StringComparer.OrdinalIgnoreCase)
                : null);

        return new NodeKey(Convert.ToHexStringLower(hash.GetHashAndReset()), components, stamps) { Shared = _sharedRoot is not null };
    }

    /// <summary>
    /// Replaces <c>\</c> with <c>/</c> outside Windows. MSBuild treats both as path separators
    /// there, and evaluates some path properties with either depending on how the build was
    /// started (<c>bin\</c> in a solution build, <c>bin/</c> when building a project).
    /// </summary>
    internal static string NormalizeValue(string value)
        => OperatingSystem.IsWindows() ? value : value.Replace('\\', '/');

    private static string HashPairs(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, value) in pairs)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()));
            hash.AppendData("\0"u8);
            hash.AppendData(Encoding.UTF8.GetBytes(value));
            hash.AppendData("\n"u8);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private string Canonicalize(string value, string? property = null)
    {
        var normalized = NormalizeValue(value);
        var root = _context.RepositoryRoot;
        if (property == "MSBuildProjectDirectoryNoRoot")
        {
            // MSBuild drops the drive root on Windows (C:\) and the leading separator elsewhere.
            root = OperatingSystem.IsWindows() ? root[(Path.GetPathRoot(root)?.Length ?? 0)..] : root.TrimStart('/');
        }

        if (_sharedRoot is null)
        {
            return normalized;
        }

        var shared = WorkTreePaths.Normalize(normalized, root);

        // A path outside the worktree is spelled the way the build's working directory was typed
        // (the SDK probes every ancestor folder for .globalconfig); Windows paths ignore case.
        return OperatingSystem.IsWindows() && Path.IsPathFullyQualified(shared) ? shared.ToUpperInvariant() : shared;
    }

    private string HashItems(IEnumerable<ItemSnapshot> items)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var item in items)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(item.ItemType));
            hash.AppendData("\0"u8);
            hash.AppendData(Encoding.UTF8.GetBytes(Canonicalize(item.EvaluatedInclude)));
            foreach (var (name, value) in item.Metadata)
            {
                hash.AppendData("\0"u8);
                hash.AppendData(Encoding.UTF8.GetBytes(name));
                hash.AppendData("="u8);
                hash.AppendData(Encoding.UTF8.GetBytes(Canonicalize(value)));
            }

            hash.AppendData("\n"u8);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

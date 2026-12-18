namespace ChilliCream.Build.Cache.Git;

/// <summary>
/// git could not be run or reported an error.
/// </summary>
internal sealed class GitException : Exception
{
    public GitException(string message)
        : base(message)
    {
    }

    public GitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

using ChilliCream.Build.Cache.Tool;

if (args is ["daemon", "run" or "status", "--socket", var path])
{
    return await BuildDaemon.RunCommandAsync(args[1], path);
}

return new BuildCacheTool(Environment.CurrentDirectory, Console.Out).Run(args);

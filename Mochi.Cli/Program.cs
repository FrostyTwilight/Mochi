using Mochi.Cli;

try
{
    return await AgentCli.RunAsync(args);
}
catch (Exception exception)
{
    AgentCli.WriteError(exception);
    return 1;
}

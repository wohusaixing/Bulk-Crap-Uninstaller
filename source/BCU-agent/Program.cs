namespace BCU_agent;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        return await new CliFrontend().RunAsync(args).ConfigureAwait(false);
    }
}

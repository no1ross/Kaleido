namespace Kaleido.Transport.Contracts.Process;

internal static class ProcessContractUrls
{
    internal const string ProcessesPrefix = "/processes";

    public static string ExecuteStep(string stepName) =>
        $"{ProcessesPrefix}/steps/{stepName}";

    public static string Execute() =>
        $"{ProcessesPrefix}/execute";

    public static string ProcessState(Guid processId) =>
        $"{ProcessesPrefix}/{processId}";

    internal static string ProcessStateTemplate() =>
        $"{ProcessesPrefix}/{{processId}}";
}

namespace Mozg.Core;

public sealed record ActionExecutionResult(bool Succeeded, string Message)
{
    public static ActionExecutionResult Success(string message) => new(true, message);
    public static ActionExecutionResult Failure(string message) => new(false, message);
}

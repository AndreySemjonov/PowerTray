using PowerTray.Models;

namespace PowerTray.Services;

public static class DellThermalCompatibility
{
    private const string UltraPerformanceArgument = "--thermalmanagement=ultraperformance";
    private const string PerformanceArgument = "--thermalmanagement=performance";

    public static async Task<CommandResult> ExecuteAsync(string argument, Func<string, Task<CommandResult>> run)
    {
        CommandResult result = await run(argument);
        // Newer Dell systems expose Performance instead of UltraPerformance.
        // Retry only an unsupported value, preserving any password argument.
        if (result.ExitCode == 147 &&
            argument.StartsWith(UltraPerformanceArgument, StringComparison.OrdinalIgnoreCase) &&
            (argument.Length == UltraPerformanceArgument.Length || char.IsWhiteSpace(argument[UltraPerformanceArgument.Length])))
        {
            return await run(PerformanceArgument + argument[UltraPerformanceArgument.Length..]);
        }

        return result;
    }
}

using System.IO;
using System.Text.RegularExpressions;

namespace PowerTray.Services;

// Programs that run other people's work: "PowerShell" alone says nothing, the script does.
public static class ScriptNames
{
    // The name to show, and the options that are followed by a value.
    private static readonly Dictionary<string, (string Name, string[] ValueOptions)> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["powershell"] = ("PowerShell", []),
        ["pwsh"] = ("PowerShell", []),
        ["cmd"] = ("Command Prompt", []),
        ["bash"] = ("Bash", ["-O", "-o", "--rcfile", "--init-file"]),
        ["sh"] = ("Bash", ["-o"]),
        ["python"] = ("Python", ["-X", "-W"]),
        ["node"] = ("Node.js", ["-r", "--require", "--import", "--loader", "--experimental-loader", "-C", "--conditions", "--env-file"]),
        ["bun"] = ("Bun", ["-r", "--preload"]),
        ["deno"] = ("Deno", []),
        ["dotnet"] = (".NET", ["--runtimeconfig", "--depsfile", "--additionalprobingpath", "--fx-version", "--roll-forward"]),
        ["java"] = ("Java", ["-cp", "-classpath", "--class-path", "-p", "--module-path", "--add-modules", "--add-opens", "--add-exports"]),
        ["ruby"] = ("Ruby", ["-I", "-r"]),
        ["perl"] = ("Perl", []),
        ["Rscript"] = ("R", []),
        ["wscript"] = ("Windows Script Host", []),
        ["cscript"] = ("Windows Script Host", [])
    };

    private static readonly Regex Python = new(@"^pythonw?[\d.]*$", RegexOptions.IgnoreCase);
    private static readonly Regex PowerShellFile = new(@"[^\\/""'\s;&|()=]+\.ps1\b", RegexOptions.IgnoreCase);
    private static readonly Regex SafeName = new(@"^[\w.@+\- ]{1,60}$");
    private static readonly Regex InlineShellCode = new(@"^(-|-c.*|-\w+c)$");
    private static readonly Regex InlineCode = new(@"^(-|-e|-p|-pe|--eval|--print|eval)$");

    // "PowerShell" for pwsh.exe and so on; null for programs that do their own work.
    public static string? HostName(string fileName)
    {
        string host = Python.IsMatch(fileName) ? "python" : fileName.Equals("javaw", StringComparison.OrdinalIgnoreCase) ? "java" : fileName;
        return Hosts.TryGetValue(host, out var known) ? known.Name : null;
    }

    // Only the file, module or class name: full command lines can hold passwords and private paths.
    public static string? Parse(string fileName, string commandLine)
    {
        string host = Python.IsMatch(fileName) ? "python" : fileName.Equals("javaw", StringComparison.OrdinalIgnoreCase) ? "java" : fileName.ToLowerInvariant();
        string[] arguments = Regex.Matches(commandLine, "(?:\"[^\"]*\"|[^\\s\"])+")
            .Select(match => match.Value.Replace("\"", ""))
            .Skip(1)
            .ToArray();
        string? name = host switch
        {
            "powershell" or "pwsh" => arguments.FirstOrDefault(argument => argument.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) && argument.IndexOfAny(['\'', ';', '&', '|']) < 0)
                ?? (PowerShellFile.Match(string.Join(' ', arguments)) is { Success: true } file ? file.Value : null),
            "cmd" => arguments.FirstOrDefault(argument => Regex.IsMatch(argument, @"^[^&|<>]+\.(bat|cmd)$", RegexOptions.IgnoreCase)),
            _ => FirstPositional(host, arguments)
        };
        name = name is null ? null : host == "java" && !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? name.Split('.', '/')[^1] : Path.GetFileName(name);
        return name is not null && SafeName.IsMatch(name) ? name : null;
    }

    private static string? FirstPositional(string host, string[] arguments)
    {
        string[] valueOptions = Hosts[host].ValueOptions;
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i];
            if (argument == "-m" && host is "python" or "java" || argument == "-jar")
            {
                return arguments.ElementAtOrDefault(i + 1);
            }

            if (valueOptions.Contains(argument))
            {
                i++;
            }
            else if (host is not ("java" or "dotnet") && (host is "python" or "bash" or "sh" ? InlineShellCode : InlineCode).IsMatch(argument))
            {
                return null;
            }
            else if (!argument.StartsWith('-') && !(host is "wscript" or "cscript" && argument.StartsWith('/')) && !(host is "dotnet" && argument == "exec") && !(host is "deno" or "bun" && argument == "run"))
            {
                return argument;
            }
        }

        return null;
    }
}

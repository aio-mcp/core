using System.Text.Json;
using AIO.Core.Utilities;

namespace AIO.Core.Mcp;

public sealed partial class CoreTools
{
    private static string RequireString(JsonElement args, string name)
    {
        var value = JsonUtil.GetString(args, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AioToolException("invalid_arguments", $"The '{name}' argument is required and must be a non-empty string.");
        }

        return value;
    }

    private string ResolveProjectPath(string path)
    {
        try
        {
            return _runtime.Project.ResolvePath(path);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AioToolException("path_outside_project", ex.Message);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AioToolException("invalid_path", ex.Message);
        }
    }
}

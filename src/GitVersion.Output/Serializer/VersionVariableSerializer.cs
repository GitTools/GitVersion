using System.IO.Abstractions;
using GitVersion.Extensions;
using GitVersion.Helpers;

namespace GitVersion.OutputVariables;

internal class VersionVariableSerializer(IFileSystem fileSystem) : IVersionVariableSerializer
{
    internal static GitVersionVariables FromSnapshot(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a complete variables JSON object from 'gitversion calculate'.");
        }

        var properties = VersionVariablesJsonContext.Custom.VersionVariablesJsonModel.Properties;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in root.EnumerateObject())
        {
            var property = properties.FirstOrDefault(p => p.Name == field.Name);
            if (property == null || !seen.Add(field.Name) || !IsValid(field, property.PropertyType))
            {
                throw new JsonException($"Invalid, unknown or duplicate version variable '{field.Name}'.");
            }
        }

        foreach (var property in properties)
        {
            if (!seen.Contains(property.Name) && property.Name is not ("SemVerSourceSemVer" or "SemVerSourceSha" or "SemVerSourceIncrement" or "CommitCountSourceSha" or "CommitCountSourceDistance"))
            {
                throw new JsonException($"Missing version variable '{property.Name}'. Use the complete JSON from 'gitversion calculate'.");
            }
        }

        var variables = FromJson(json);
        if (root.TryGetProperty("CommitCountSourceDistance", out var distance) && distance.ToString() != variables.VersionSourceDistance
            || root.TryGetProperty("CommitCountSourceSha", out var sha) && sha.GetString() != variables.CommitCountSourceSha)
        {
            throw new JsonException("Commit count source fields disagree with their version source aliases.");
        }
        return variables;
    }

    private static bool IsValid(JsonProperty field, Type type)
    {
        var value = field.Value;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return field.Name is "BuildMetaData" or "PreReleaseNumber" or "VersionSourceDistance" or "UncommittedChanges"
                or "CommitCountSourceDistance" or "CommitCountSourceSha" or "SemVerSourceSemVer" or "SemVerSourceSha" or "SemVerSourceIncrement";
        }
        return type == typeof(string)
            ? value.ValueKind == JsonValueKind.String
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _);
    }

    public static GitVersionVariables FromJson(string json)
    {
        var variablePairs = JsonSerializer.Deserialize(json, VersionVariablesJsonContext.Custom.DictionaryStringString);
        return FromDictionary(variablePairs);
    }

    public string ToJson(GitVersionVariables gitVersionVariables)
    {
        var variablesType = typeof(VersionVariablesJsonModel);
        var variables = new VersionVariablesJsonModel();

        foreach (var (key, value) in gitVersionVariables.OrderBy(x => x.Key))
        {
            var propertyInfo = variablesType.GetProperty(key);
            propertyInfo?.SetValue(variables, ChangeType(value, propertyInfo.PropertyType));
        }

        return JsonSerializer.Serialize(variables, VersionVariablesJsonContext.Custom.VersionVariablesJsonModel);
    }

    public GitVersionVariables FromFile(string filePath)
    {
        try
        {
            var retryAction = new RetryAction<IOException, GitVersionVariables>();
            return retryAction.Execute(() => FromFileInternal(filePath));
        }
        catch (AggregateException ex)
        {
            var lastException = ex.InnerExceptions.LastOrDefault() ?? ex.InnerException;
            if (lastException != null)
            {
                throw lastException;
            }

            throw;
        }
    }

    public void ToFile(GitVersionVariables gitVersionVariables, string filePath)
    {
        try
        {
            var retryAction = new RetryAction<IOException>();
            retryAction.Execute(() => ToFileInternal(gitVersionVariables, filePath));
        }
        catch (AggregateException ex)
        {
            var lastException = ex.InnerExceptions.LastOrDefault() ?? ex.InnerException;
            if (lastException != null)
            {
                throw lastException;
            }

            throw;
        }
    }

    private static GitVersionVariables FromDictionary(IEnumerable<KeyValuePair<string, string>>? properties)
    {
        var values = properties?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.InvariantCultureIgnoreCase);
        var type = typeof(GitVersionVariables);
        var constructors = type.GetConstructors();

        var ctor = constructors.Single();
        var ctorArgs = ctor.GetParameters()
            .Select(p => values?[p.Name!])
            .Cast<object>()
            .ToArray();
        var instance = Activator.CreateInstance(type, ctorArgs).NotNull();
        return (GitVersionVariables)instance with
        {
            SemVerSourceSemVer = NullIfEmpty(values?.GetValueOrDefault(nameof(GitVersionVariables.SemVerSourceSemVer))),
            SemVerSourceSha = NullIfEmpty(values?.GetValueOrDefault(nameof(GitVersionVariables.SemVerSourceSha))),
            SemVerSourceIncrement = NullIfEmpty(values?.GetValueOrDefault(nameof(GitVersionVariables.SemVerSourceIncrement)))
        };
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private GitVersionVariables FromFileInternal(string filePath)
    {
        var json = fileSystem.File.ReadAllText(filePath);
        return FromJson(json);
    }

    private void ToFileInternal(GitVersionVariables gitVersionVariables, string filePath)
    {
        var json = ToJson(gitVersionVariables);
        fileSystem.File.WriteAllText(filePath, json);
    }

    private static object? ChangeType(object? value, Type type)
    {
        if (Nullable.GetUnderlyingType(type) is not { } underlyingType)
        {
            return Convert.ChangeType(value, type);
        }

        if (value == null || value.ToString()?.Length == 0)
        {
            return null;
        }

        return Convert.ChangeType(value, underlyingType);
    }
}

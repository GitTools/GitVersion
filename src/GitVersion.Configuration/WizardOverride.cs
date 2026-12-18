using System.Globalization;
using GitVersion.VersionCalculation;

namespace GitVersion.Configuration;

// Retain the supplied value independently of the resolved one. A setter can
// normalize it (next-version), and finalization can add inferred source branches.
internal sealed record WizardOverride(string[] Path, object? Value)
{
    internal void Apply(GitVersionConfiguration configuration)
    {
        if (Path[1] == "merge-message-formats")
        {
            configuration.MergeMessageFormats[Path[2]] = (string)Value!;
            return;
        }

        if (Path[1] == "branches" && !configuration.Branches.ContainsKey(Path[2]))
        {
            configuration.Branches.Add(Path[2], (BranchConfiguration)BranchConfigurationBuilder.New.Build());
        }

        var target = Target(configuration, Path)!;
        var property = Property(target, Path[^1]);
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        object? value = Value switch
        {
            string text when type.IsEnum => Enum.Parse(type, text),
            IList items when type == typeof(VersionStrategies[]) =>
                new ConfigurationSerializer().Deserialize<VersionStrategies[]>(ConfigurationSerializer.SerializeLegacy(items)),
            IList items when type == typeof(HashSet<string>) => items.Cast<object>().Select(item =>
                Convert.ToString(item, CultureInfo.InvariantCulture)!).ToHashSet(StringComparer.Ordinal),
            _ => Value
        };
        try
        {
            property.SetValue(target, value);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is FormatException)
        {
            throw new ConfigurationValidationException("GVCONFIG_VALUE", string.Join('.', Path), "Invalid value format.");
        }
    }

    internal static object? Inherited(GitVersionConfiguration configuration, string[] path)
    {
        if (path[1] == "merge-message-formats")
        {
            return configuration.MergeMessageFormats.GetValueOrDefault(path[2]);
        }

        var target = Target(configuration, path);
        return target == null ? null : Property(target, path[^1]).GetValue(target);
    }

    private static object? Target(GitVersionConfiguration configuration, string[] path)
    {
        if (path[1] == "ignore")
        {
            return configuration.Ignore;
        }

        if (path[1] == "branches")
        {
            var branch = configuration.Branches.GetValueOrDefault(path[2]);
            return path[3] == "prevent-increment" ? branch?.PreventIncrement : branch;
        }
        return path[1] == "prevent-increment" ? configuration.PreventIncrement : configuration;
    }

    private static PropertyInfo Property(object target, string name) =>
        ConfigurationModelMetadata.GetProperties(target.GetType())
            .Single(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name == name);
}

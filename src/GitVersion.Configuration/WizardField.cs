using GitVersion.Configuration.Attributes;

namespace GitVersion.Configuration;

// Use the same trimmed model graph and public section rules as the v7 loader.
internal sealed record WizardField(string Name, Type Type, string Description = "")
{
    internal static readonly WizardField[] Sections = [new("calculation", typeof(GitVersionConfiguration)), new("output", typeof(GitVersionConfiguration))];

    internal bool IsMap => Type.IsGenericType && Type.GetGenericTypeDefinition() == typeof(Dictionary<,>);
    internal bool IsGroup => Type == typeof(GitVersionConfiguration) || Type == typeof(BranchConfiguration)
        || Type == typeof(PreventIncrementConfiguration) || Type == typeof(IgnoreConfiguration);

    internal WizardField Entry(string key) => new(key, Type.GenericTypeArguments[1]);

    internal IEnumerable<WizardField> Fields(string section)
    {
        foreach (var property in ConfigurationModelMetadata.GetProperties(Type))
        {
            if (property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name is not { } name || name == "workflow")
            {
                continue;
            }

            var output = section == "output";
            if (Type == typeof(GitVersionConfiguration) && name != "branches" && ConfigurationDocumentMapper.IsOutputProperty(name) != output
                || Type == typeof(BranchConfiguration) && ConfigurationDocumentMapper.IsOutputBranchProperty(name) != output)
            {
                continue;
            }

            yield return new(name, property.PropertyType, property.GetCustomAttribute<JsonPropertyDescriptionAttribute>()?.Description ?? "");
        }
    }

    internal static WizardField At(params string[] path)
    {
        var field = Sections.Single(item => item.Name == path[0]);
        foreach (var name in path.Skip(1))
        {
            field = field.IsMap ? field.Entry(name) : field.Fields(path[0]).Single(item => item.Name == name);
        }
        return field;
    }
}

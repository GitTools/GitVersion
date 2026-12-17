using GitVersion.Git;

namespace GitVersion;

internal class Arguments
{
    internal ExecutionMode Mode;
    internal string? InputFile;
    public AuthenticationInfo Authentication = new();

    public string? ConfigurationFile;
    public IReadOnlyDictionary<object, object?> OverrideConfiguration = new Dictionary<object, object?>();
    public bool ShowConfiguration;
    internal bool ValidateConfiguration;
    internal bool ValidationJson;
    internal string[] ValidationOverrides = [];
    internal string? ValidationError;
    public string? ConfigurationPropertyPath;
    public bool IsConfigurationMigration;
    public string? MigrationInputFile;
    public string? MigrationOutputFile;
    public bool MigrationInPlace;
    public bool MigrationForce;

    public string? TargetPath;

    public string? TargetUrl;
    public string? TargetBranch;
    public string? CommitId;
    public string? ClonePath;
    public bool UsePartialClone = true;

    public bool Diag;
    public bool IsVersion;
    public bool IsHelp;
    internal bool IsCliSchema;

    public bool NoFetch;
    public bool NoCache;
    internal bool TelemetryOptOut;
    public bool NoNormalize;
    public bool AllowShallow;

    public string? LogFilePath;
    public string? ShowVariable;
    public string? Format;
    public string? OutputFile;
    public ISet<OutputType> Output = new HashSet<OutputType>();

    public bool UpdateWixVersionFile;
    public bool UpdateProjectFiles;
    public bool UpdateAssemblyInfo;
    public bool EnsureAssemblyInfo;
    public ISet<string> UpdateAssemblyInfoFileName = new HashSet<string>();

    public GitVersionOptions ToOptions()
    {
        var gitVersionOptions = new GitVersionOptions
        {
            Mode = this.Mode,
            InputFile = this.InputFile,
            AssemblySettingsInfo =
            {
                UpdateProjectFiles = this.UpdateProjectFiles,
                UpdateAssemblyInfo = this.UpdateAssemblyInfo,
                EnsureAssemblyInfo = this.EnsureAssemblyInfo,
                Files = this.UpdateAssemblyInfoFileName
            },

            AuthenticationInfo =
            {
                Username = this.Authentication.Username,
                Password = this.Authentication.Password,
                Token = this.Authentication.Token
            },

            ConfigurationInfo =
            {
                ConfigurationFile = this.ConfigurationFile,
                Validate = this.ValidateConfiguration,
                ValidationJson = this.ValidationJson,
                ValidationOverrides = this.ValidationOverrides,
                ValidationError = this.ValidationError,
                OverrideConfiguration = this.OverrideConfiguration,
                ShowConfiguration = this.ShowConfiguration,
                PropertyPath = this.ConfigurationPropertyPath
            },

            ConfigurationMigrationInfo =
            {
                IsMigration = this.IsConfigurationMigration,
                InputFile = this.MigrationInputFile,
                OutputFile = this.MigrationOutputFile,
                InPlace = this.MigrationInPlace,
                Force = this.MigrationForce
            },

            RepositoryInfo =
            {
                TargetUrl = this.TargetUrl,
                TargetBranch = this.TargetBranch,
                CommitId = this.CommitId,
                ClonePath = this.ClonePath,
                UsePartialClone = this.UsePartialClone
            },

            Settings =
            {
                NoFetch = this.NoFetch,
                NoCache = this.NoCache,
                NoNormalize = this.NoNormalize,
                AllowShallow = this.AllowShallow
            },

            WixInfo =
            {
                UpdateWixVersionFile = this.UpdateWixVersionFile
            },

            Diag = this.Diag,
            IsCliSchema = this.IsCliSchema,
            IsVersion = this.IsVersion,
            IsHelp = this.IsHelp,

            LogFilePath = this.LogFilePath,
            ShowVariable = this.ShowVariable,
            Format = this.Format,
            Output = this.Output,
            OutputFile = this.OutputFile
        };

        var workingDirectory = this.ValidateConfiguration || this.Mode != ExecutionMode.Combined ? this.TargetPath : this.TargetPath?.TrimEnd('/', '\\');
        if (workingDirectory != null)
        {
            try
            {
                gitVersionOptions.WorkingDirectory = Path.GetFullPath(workingDirectory);
            }
            catch (Exception exception) when (this.ValidateConfiguration && exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                gitVersionOptions.ConfigurationInfo.ValidationError ??= "The selected directory path is invalid.";
            }
        }

        return gitVersionOptions;
    }
}

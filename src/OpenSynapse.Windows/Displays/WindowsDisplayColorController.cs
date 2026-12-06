namespace OpenSynapse.Windows.Displays;

public sealed record DisplayColorProfile(string FileName, bool IsAssociatedWithCurrentUser);

public sealed record DisplayColorCalibrationSnapshot(
    string SourceName,
    string? DefaultProfile,
    IReadOnlyList<DisplayColorProfile> Profiles,
    bool FactoryCalibrationFilesPresent)
{
    internal DisplayPathIdentity DisplayIdentity { get; init; }
    public IReadOnlyList<string> MissingFactoryFiles { get; init; } = Array.Empty<string>();
}

/// <summary>Reads and selects local SDR display profiles, and recovers this machine's factory calibration.</summary>
public sealed class WindowsDisplayColorController
{
    private readonly IWindowsDisplayApi _displayApi;
    private readonly IWindowsColorProfileApi _colorApi;
    private readonly string _factoryCalibrationDirectory;
    private readonly IPortraitCalibrationRecovery _factoryRecovery;

    public WindowsDisplayColorController() : this(
        new WindowsDisplayApi(), new WindowsColorProfileApi(),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Portrait Displays", "Razer"))
    {
    }

    internal WindowsDisplayColorController(
        IWindowsDisplayApi displayApi, IWindowsColorProfileApi colorApi, string factoryCalibrationDirectory,
        IPortraitCalibrationRecovery? factoryRecovery = null)
    {
        _displayApi = displayApi;
        _colorApi = colorApi;
        _factoryCalibrationDirectory = factoryCalibrationDirectory;
        _factoryRecovery = factoryRecovery ?? new PortraitCalibrationRecovery(factoryCalibrationDirectory);
    }

    public DisplayColorCalibrationSnapshot Read()
    {
        var (path, sourceName) = ResolveInternalDisplay();
        var associated = _colorApi.GetAssociatedProfiles(path.Identity)
            .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var profiles = _colorApi.EnumerateDisplayProfiles()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => new DisplayColorProfile(name, associated.Contains(name)))
            .ToArray();
        var snapshot = new DisplayColorCalibrationSnapshot(
            sourceName, _colorApi.GetDefaultProfile(path.Identity), profiles,
            File.Exists(Path.Combine(_factoryCalibrationDirectory, "cvt_DisplayP3.csv")) &&
            File.Exists(Path.Combine(_factoryCalibrationDirectory, "Native.bin")))
        {
            DisplayIdentity = path.Identity,
            MissingFactoryFiles = PortraitCalibrationRecovery.RequiredDataFiles
                .Select(name => Path.Combine(_factoryCalibrationDirectory, name))
                .Where(path => !File.Exists(path))
                .Concat(!File.Exists(PortraitCalibrationRecovery.CtrPath) &&
                    PortraitCalibrationRecovery.FactoryProfiles.Any(name => !profiles.Any(profile =>
                        StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, name)))
                    ? [PortraitCalibrationRecovery.CtrPath, PortraitCalibrationRecovery.OfficialComponentUri]
                    : Array.Empty<string>()).ToArray(),
        };
        var (confirmedPath, confirmedSource) = ResolveInternalDisplay();
        RequireSameDisplay(snapshot, confirmedPath.Identity, confirmedSource);
        return snapshot;
    }

    public DisplayColorCalibrationSnapshot AssociateProfile(
        DisplayColorCalibrationSnapshot expected, string fileName)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (!StringComparer.Ordinal.Equals(fileName, Path.GetFileName(fileName)) ||
            !expected.Profiles.Any(profile =>
                StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, fileName)))
        {
            throw new InvalidOperationException(
                "Choose an existing local display ICC/ICM profile and refresh before applying it.");
        }

        // Revalidate both the panel and the local file after a GPU switch or a stale picker.
        var current = Read();
        RequireSameDisplay(expected, current.DisplayIdentity, current.SourceName);
        var profile = current.Profiles.FirstOrDefault(profile =>
            StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, fileName))
            ?? throw new FileNotFoundException(
                "The selected local display profile is no longer available.", fileName);
        if (profile.IsAssociatedWithCurrentUser &&
            StringComparer.OrdinalIgnoreCase.Equals(current.DefaultProfile, fileName)) return current;

        var previous = _colorApi.CaptureSelection(current.DisplayIdentity);
        try
        {
            RequireSameDisplay(current);
            if (!profile.IsAssociatedWithCurrentUser)
                _colorApi.AssociateProfile(current.DisplayIdentity, profile.FileName);
            RequireSameDisplay(current);
            _colorApi.SetDefaultProfile(current.DisplayIdentity, current.SourceName, profile.FileName);
            var readback = Read();
            RequireSameDisplay(current, readback.DisplayIdentity, readback.SourceName);
            if (!readback.Profiles.Any(profile => profile.IsAssociatedWithCurrentUser &&
                    StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, fileName)) ||
                !StringComparer.OrdinalIgnoreCase.Equals(readback.DefaultProfile, fileName))
                throw new InvalidOperationException(
                    "Windows did not confirm the selected SDR profile as the internal display default.");
            return readback;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            RestoreSelection(current, previous, failure);
            throw;
        }
    }

    public DisplayColorCalibrationSnapshot RestoreFactoryCalibration(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var before = Read();
        var previous = _colorApi.CaptureSelection(before.DisplayIdentity);
        var names = PortraitCalibrationRecovery.FactoryProfiles;
        Exception? failure = null;
        try
        {
            if (names.Any(name => !before.Profiles.Any(profile =>
                    StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, name))))
            {
                _factoryRecovery.RestoreDataFiles(cancellationToken);
                var afterData = Read();
                RequireSameDisplay(before, afterData.DisplayIdentity, afterData.SourceName);
                if (!afterData.FactoryCalibrationFilesPresent)
                    throw new FileNotFoundException(
                        "Factory calibration is incomplete: " + string.Join(", ", afterData.MissingFactoryFiles));
                _factoryRecovery.LoadProfiles(
                    () => Read().Profiles.Select(profile => profile.FileName).ToArray(),
                    () =>
                    {
                        RequireSameDisplay(before);
                        cancellationToken.ThrowIfCancellationRequested();
                    });
            }

            var loaded = Read();
            RequireSameDisplay(before, loaded.DisplayIdentity, loaded.SourceName);
            var missing = names.Where(name => !loaded.Profiles.Any(profile =>
                StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, name))).ToArray();
            if (missing.Length != 0)
                throw new FileNotFoundException(
                    "The factory component did not produce valid local display profiles: " + string.Join(", ", missing));
            foreach (var profile in loaded.Profiles.Where(profile => !profile.IsAssociatedWithCurrentUser &&
                         names.Contains(profile.FileName, StringComparer.OrdinalIgnoreCase)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireSameDisplay(before);
                _colorApi.AssociateProfile(before.DisplayIdentity, profile.FileName);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failure = exception;
            throw;
        }
        finally
        {
            // CTR and first-time association can change the default while restoring profiles.
            RestoreSelection(before, previous, failure);
        }
        var readback = Read();
        RequireSameDisplay(before, readback.DisplayIdentity, readback.SourceName);
        if (names.Any(name => !readback.Profiles.Any(profile => profile.IsAssociatedWithCurrentUser &&
                StringComparer.OrdinalIgnoreCase.Equals(profile.FileName, name))))
            throw new InvalidOperationException(
                "Windows did not confirm all factory profile associations. Refresh Windows Color Management.");
        return readback;
    }

    private void RequireSameDisplay(DisplayColorCalibrationSnapshot expected)
    {
        var (path, source) = ResolveInternalDisplay();
        RequireSameDisplay(expected, path.Identity, source);
    }

    private void RestoreSelection(
        DisplayColorCalibrationSnapshot before, DisplayColorSelection previous, Exception? failure)
    {
        try
        {
            var (path, source) = ResolveInternalDisplay();
            RequireSameDisplay(before, path.Identity, source);
            if (_colorApi.CaptureSelection(path.Identity) == previous) return;
            _colorApi.RestoreSelection(before.DisplayIdentity, before.SourceName, previous);
        }
        catch (Exception restoreFailure) when (restoreFailure is not OutOfMemoryException)
        {
            throw new InvalidOperationException(
                (failure is null ? string.Empty : failure.Message + " ") +
                "The previous display color selection could not be restored: " + restoreFailure.Message,
                failure ?? restoreFailure);
        }
    }

    private (DisplayPath Path, string SourceName) ResolveInternalDisplay()
    {
        var paths = _displayApi.QueryActivePaths();
        var internalPaths = paths.Where(path => path.IsActive && path.TargetAvailable &&
            path.OutputTechnology is WindowsDisplayApi.OutputTechnologyLvds or
                WindowsDisplayApi.OutputTechnologyDisplayPortEmbedded or
                WindowsDisplayApi.OutputTechnologyUdiEmbedded or
                WindowsDisplayApi.OutputTechnologyInternal).ToArray();
        if (internalPaths.Length == 0)
            throw new OpenSynapse.Core.Displays.NoActiveInternalDisplayException();
        if (internalPaths.Length != 1)
            throw new InvalidOperationException(
                "Windows reported multiple active internal panels; no color profile was associated.");
        var path = internalPaths[0];
        if (paths.Any(other => other.IsActive && other.Identity != path.Identity &&
                other.SourceAdapterId == path.SourceAdapterId && other.SourceId == path.SourceId))
            throw new InvalidOperationException(
                "The internal panel shares a source with another display. Extend the displays before associating a profile.");
        var sourceName = _displayApi.GetSourceName(path.SourceAdapterId, path.SourceId);
        if (string.IsNullOrWhiteSpace(sourceName))
            throw new InvalidOperationException(
                "Windows did not identify the internal panel; no color profile was associated.");
        return (path, sourceName);
    }

    private static void RequireSameDisplay(
        DisplayColorCalibrationSnapshot expected, DisplayPathIdentity identity, string sourceName)
    {
        if (expected.DisplayIdentity != identity ||
            !StringComparer.OrdinalIgnoreCase.Equals(expected.SourceName, sourceName))
            throw new InvalidOperationException(
                "The internal display route changed. Refresh the color profiles before retrying.");
    }
}

internal interface IWindowsColorProfileApi
{
    IReadOnlyList<string> EnumerateDisplayProfiles();
    IReadOnlyList<string> GetAssociatedProfiles(DisplayPathIdentity display);
    string? GetDefaultProfile(DisplayPathIdentity display);
    void AssociateProfile(DisplayPathIdentity display, string fileName);
    DisplayColorSelection CaptureSelection(DisplayPathIdentity display);
    void SetDefaultProfile(DisplayPathIdentity display, string sourceName, string fileName);
    void RestoreSelection(DisplayPathIdentity display, string sourceName, DisplayColorSelection selection);
}

internal sealed record DisplayColorSelection(bool UsePerUserProfiles, string? UserDefaultProfile);

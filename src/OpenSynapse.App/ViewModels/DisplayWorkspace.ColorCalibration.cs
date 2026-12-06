using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DisplayWorkspace
{
    private readonly WindowsDisplayColorController _colorCalibrationController = new();
    private DisplayColorCalibrationSnapshot? _colorCalibrationSnapshot;
    private IReadOnlyList<string> _colorProfileOptions = Array.Empty<string>();
    private int _colorProfileIndex = -1;
    private bool _colorCalibrationBusy;
    private string _colorCalibrationStatusText = AppStrings.Text("DisplayColorProfilesNotRead");

    public IReadOnlyList<string> ColorProfileOptions => _colorProfileOptions;
    public int ColorProfileIndex
    {
        get => _colorProfileIndex;
        set
        {
            if (SetField(ref _colorProfileIndex, value))
                OnPropertyChanged(nameof(CanApplyColorProfile));
        }
    }

    public string ColorCalibrationStatusText => _colorCalibrationStatusText;
    public string FactoryColorRecoveryText
    {
        get
        {
            var text = AppStrings.Text(_colorCalibrationSnapshot is null
                ? "DisplayColorFactoryRecoveryGuidance"
                : _colorCalibrationSnapshot.FactoryCalibrationFilesPresent
                    ? "DisplayColorFactoryFilesPresent" : "DisplayColorFactoryFilesMissing");
            return _colorCalibrationSnapshot is { MissingFactoryFiles.Count: > 0 } snapshot
                ? text + Environment.NewLine + string.Join(Environment.NewLine, snapshot.MissingFactoryFiles)
                : text;
        }
    }
    public Visibility ColorCalibrationVisibility => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)
        ? Visibility.Visible : Visibility.Collapsed;
    public bool CanRefreshColorCalibration => !_colorCalibrationBusy && !_isDisposed();
    public bool CanApplyColorProfile => CanRefreshColorCalibration &&
        _colorCalibrationSnapshot is { } snapshot &&
        ColorProfileIndex >= 0 && ColorProfileIndex < snapshot.Profiles.Count &&
        (!snapshot.Profiles[ColorProfileIndex].IsAssociatedWithCurrentUser ||
            !StringComparer.OrdinalIgnoreCase.Equals(
                snapshot.DefaultProfile, snapshot.Profiles[ColorProfileIndex].FileName));

    public async Task RefreshColorCalibrationAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRefreshColorCalibration) return;
        var selected = ColorProfileIndex >= 0 && ColorProfileIndex < ColorProfileOptions.Count
            ? ColorProfileOptions[ColorProfileIndex] : null;
        SetColorCalibrationBusy(true);
        try
        {
            var snapshot = await Task.Run(_colorCalibrationController.Read, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _isDisposed()) return;
            ApplyColorCalibrationSnapshot(snapshot, selected);
            SetColorCalibrationStatus(snapshot.Profiles.Count == 0
                ? AppStrings.Text("DisplayColorProfilesMissing")
                : AppStrings.FormatText("DisplayColorCurrentProfile",
                    snapshot.DefaultProfile ?? AppStrings.Text("DisplayColorWindowsDefault")));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsColorCalibrationError(exception))
        {
            ClearColorCalibrationSnapshot();
            ReportColorCalibrationError(exception);
        }
        finally
        {
            SetColorCalibrationBusy(false);
        }
    }

    public async Task ApplyColorProfileAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanApplyColorProfile || _colorCalibrationSnapshot is not { } expected) return;
        var fileName = expected.Profiles[ColorProfileIndex].FileName;
        SetColorCalibrationBusy(true);
        try
        {
            var snapshot = await Task.Run(
                () => _colorCalibrationController.AssociateProfile(expected, fileName), cancellationToken);
            if (cancellationToken.IsCancellationRequested || _isDisposed()) return;
            ApplyColorCalibrationSnapshot(snapshot, fileName);
            SetColorCalibrationStatus(AppStrings.FormatText("DisplayColorProfileAssociated", fileName));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsColorCalibrationError(exception))
        {
            ClearColorCalibrationSnapshot();
            ReportColorCalibrationError(exception);
        }
        finally
        {
            SetColorCalibrationBusy(false);
        }
    }

    public Task OpenWindowsColorManagementAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return OpenColorCalibrationTool(Path.Combine(Environment.SystemDirectory, "colorcpl.exe"));
    }

    public async Task RestoreFactoryColorProfilesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRefreshColorCalibration) return;
        SetColorCalibrationBusy(true);
        try
        {
            var snapshot = await Task.Run(
                () => _colorCalibrationController.RestoreFactoryCalibration(cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested || _isDisposed()) return;
            ApplyColorCalibrationSnapshot(snapshot, null);
            SetColorCalibrationStatus(AppStrings.FormatText("DisplayColorFactoryRestored",
                snapshot.DefaultProfile ?? AppStrings.Text("DisplayColorWindowsDefault")));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsColorCalibrationError(exception))
        {
            try
            {
                var snapshot = await Task.Run(_colorCalibrationController.Read, cancellationToken);
                if (_isDisposed()) return;
                ApplyColorCalibrationSnapshot(snapshot, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception readFailure) when (IsColorCalibrationError(readFailure))
            {
                ClearColorCalibrationSnapshot();
                _diagnosticLog.TryWrite("display-color", readFailure.ToString());
            }
            // The official entry is only a way to obtain missing original data/components.
            await OpenColorCalibrationTool("https://www.portrait.com/razer/");
            ReportColorCalibrationError(exception);
        }
        finally
        {
            SetColorCalibrationBusy(false);
        }
    }

    private Task OpenColorCalibrationTool(string target)
    {
        if (_isDisposed()) return Task.CompletedTask;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception) when (IsColorCalibrationError(exception))
        {
            ReportColorCalibrationError(exception);
        }
        return Task.CompletedTask;
    }

    private void ApplyColorCalibrationSnapshot(DisplayColorCalibrationSnapshot snapshot, string? selected)
    {
        _colorCalibrationSnapshot = snapshot;
        var options = snapshot.Profiles.Select(profile => profile.FileName).ToArray();
        _colorProfileOptions = options;
        OnPropertyChanged(nameof(ColorProfileOptions));
        var selection = Array.FindIndex(options,
            name => StringComparer.OrdinalIgnoreCase.Equals(name, selected ?? snapshot.DefaultProfile));
        ColorProfileIndex = selection;
        OnPropertyChanged(nameof(FactoryColorRecoveryText));
        OnPropertyChanged(nameof(CanApplyColorProfile));
    }

    private void ClearColorCalibrationSnapshot()
    {
        _colorCalibrationSnapshot = null;
        _colorProfileOptions = Array.Empty<string>();
        OnPropertyChanged(nameof(ColorProfileOptions));
        ColorProfileIndex = -1;
        OnPropertyChanged(nameof(FactoryColorRecoveryText));
    }

    private void SetColorCalibrationBusy(bool busy)
    {
        _colorCalibrationBusy = busy;
        OnPropertyChanged(nameof(CanRefreshColorCalibration));
        OnPropertyChanged(nameof(CanApplyColorProfile));
    }

    private void SetColorCalibrationStatus(string text)
    {
        _colorCalibrationStatusText = text;
        OnPropertyChanged(nameof(ColorCalibrationStatusText));
    }

    private void ReportColorCalibrationError(Exception exception)
    {
        _diagnosticLog.TryWrite("display-color", exception.ToString());
        SetColorCalibrationStatus(exception is NoActiveInternalDisplayException
            ? AppStrings.Text("DisplayColorNoInternalPanel")
            : AppStrings.FormatText("DisplayColorOperationFailed", exception.Message));
    }

    private static bool IsColorCalibrationError(Exception exception) =>
        RuntimeErrors.IsExpected(exception) ||
        exception is COMException or DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or CryptographicException;
}

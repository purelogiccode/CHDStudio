using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CHDStudio.Utilities;

namespace CHDStudio.Models;

/// <summary>
///     Represents a file item in the conversion/verification/extraction lists.
///     Implements INotifyPropertyChanged for data binding support.
/// </summary>
internal class FileItem : INotifyPropertyChanged
{
    private string _displaySize = string.Empty;
    private string _fileName = string.Empty;
    private long _fileSize;
    private string _fullPath = string.Empty;
    private bool _isSelected = true;
    private string _status = string.Empty;
    private string _failureReason = string.Empty;
    private string _chdType = string.Empty;
    private string _chdDetails = string.Empty;
    private string _chdToolTip = string.Empty;

    /// <summary>
    ///     Gets or sets whether this file is selected for processing.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the file name without path.
    /// </summary>
    public string FileName
    {
        get => _fileName;
        set
        {
            if (string.Equals(_fileName, value, StringComparison.Ordinal)) return;

            _fileName = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the full path to the file.
    /// </summary>
    public string FullPath
    {
        get => _fullPath;
        set
        {
            if (string.Equals(_fullPath, value, StringComparison.Ordinal)) return;

            _fullPath = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the file size in bytes.
    /// </summary>
    public long FileSize
    {
        get => _fileSize;
        set
        {
            if (_fileSize == value) return;

            _fileSize = value;
            OnPropertyChanged();
            DisplaySize = FormatSize(value);
        }
    }

    /// <summary>
    ///     Gets or sets the formatted display size (e.g., "1.5 GB").
    /// </summary>
    public string DisplaySize
    {
        get => _displaySize;
        set
        {
            if (string.Equals(_displaySize, value, StringComparison.Ordinal)) return;

            _displaySize = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the outcome shown in the file list for the current or last batch
    ///     (for example <c>Pending</c>, <c>Converting</c>, <c>OK</c> or <c>Failed</c>).
    /// </summary>
    public string Status
    {
        get => _status;
        set
        {
            if (string.Equals(_status, value, StringComparison.Ordinal)) return;

            _status = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the reason the last conversion attempt failed. Empty for files that did not
    ///     fail; populated from the error or warning the converter logged for the file.
    /// </summary>
    public string FailureReason
    {
        get => _failureReason;
        set
        {
            if (string.Equals(_failureReason, value, StringComparison.Ordinal)) return;

            _failureReason = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the short CHD type label shown in file lists (for example CD or DVD).
    /// </summary>
    public string ChdType
    {
        get => _chdType;
        set
        {
            if (string.Equals(_chdType, value, StringComparison.Ordinal)) return;

            _chdType = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the compact header-only CHD details shown in file lists.
    /// </summary>
    public string ChdDetails
    {
        get => _chdDetails;
        set
        {
            if (string.Equals(_chdDetails, value, StringComparison.Ordinal)) return;

            _chdDetails = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Gets or sets the full header-only CHD details tooltip for file list rows.
    /// </summary>
    public string ChdToolTip
    {
        get => _chdToolTip;
        set
        {
            if (string.Equals(_chdToolTip, value, StringComparison.Ordinal)) return;

            _chdToolTip = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Applies a header-only CHD quick-info summary to this row.</summary>
    /// <param name="info">The quick-info summary to apply.</param>
    internal void ApplyQuickInfo(ChdQuickInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        ChdType = info.Type;
        ChdDetails = info.Details;
        ChdToolTip = info.ToolTip;
    }

    /// <summary>
    ///     Occurs when a property value changes.
    /// </summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    ///     Raises <see cref="PropertyChanged" /> for the given property.
    /// </summary>
    /// <param name="propertyName">Name of the changed property (supplied by the compiler).</param>
    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    /// <summary>
    ///     Formats a byte count as a human-readable size (e.g. "1.5 GB").
    /// </summary>
    /// <param name="bytes">The size in bytes.</param>
    /// <returns>The formatted size.</returns>
    private static string FormatSize(long bytes)
    {
        string[] suffix = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        double size = bytes;
        while (size >= 1024 && i < suffix.Length - 1)
        {
            size /= 1024;
            i++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{size:0.##} {suffix[i]}");
    }
}
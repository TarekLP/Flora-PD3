using FModel.Framework;
using FModel.Settings;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CUE4Parse.Compression;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.VirtualFileSystem;

namespace FModel.ViewModels;

public class FileItem : ViewModel
{
    private string _name;
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>Full path of the archive on disk (empty for non-archive items such as AES keys).</summary>
    public string ArchivePath { get; }

    /// <summary>Stable key used to store whether this archive is a game file pak.</summary>
    public string ArchiveKey { get; }

    public bool IsGameFilePak { get; }

    public bool IsModdedPak { get; }

    private long _length;
    public long Length
    {
        get => _length;
        private set => SetProperty(ref _length, value);
    }

    private int _fileCount;
    public int FileCount
    {
        get => _fileCount;
        set => SetProperty(ref _fileCount, value);
    }

    private string _mountPoint;
    public string MountPoint
    {
        get => _mountPoint;
        set => SetProperty(ref _mountPoint, value);
    }

    private bool _isEncrypted;
    public bool IsEncrypted
    {
        get => _isEncrypted;
        set => SetProperty(ref _isEncrypted, value);
    }

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    private string _key;
    public string Key
    {
        get => _key;
        set => SetProperty(ref _key, value);
    }

    private FGuid _guid;
    public FGuid Guid
    {
        get => _guid;
        set => SetProperty(ref _guid, value);
    }

    private CompressionMethod[] _compressionMethods;
    public CompressionMethod[] CompressionMethods
    {
        get => _compressionMethods;
        set => SetProperty(ref  _compressionMethods, value);
    }

    public FileItem(string name, long length)
    {
        Name = name;
        Length = length;
    }

    public FileItem(IAesVfsReader reader)
    {
        Name = reader.Name;
        Length = reader.Length;
        Guid = reader.EncryptionKeyGuid;
        IsEncrypted = reader.IsEncrypted;
        IsEnabled = false;
        Key = string.Empty;
        FileCount = reader is IoStoreReader storeReader ? (int) storeReader.TocResource.Header.TocEntryCount - 1 : 0;
        CompressionMethods = reader.CompressionMethods;

        var settings = UserSettings.Default.CurrentDir;
        ArchivePath = reader.Path;
        ArchiveKey = GameFilePaks.GetArchiveKey(settings?.GameDirectory, reader.Path);
        IsGameFilePak = GameFilePaks.IsMarked(settings, ArchiveKey);
        IsModdedPak = !IsGameFilePak && GameFilePaks.HasMarks(settings);
    }

    public override string ToString()
    {
        return $"{Name} | {Key}";
    }
}

public class GameDirectoryViewModel : ViewModel
{
    public bool HasNoFile => DirectoryFiles.Count < 1;
    public readonly ObservableCollection<FileItem> DirectoryFiles;
    public ICollectionView DirectoryFilesView { get; }

    public GameDirectoryViewModel()
    {
        DirectoryFiles = new ObservableCollection<FileItem>();
        DirectoryFilesView = new ListCollectionView(DirectoryFiles) { SortDescriptions = { new SortDescription("Name", ListSortDirection.Ascending) } };
    }

    public void Clear()
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            dispatcher.Invoke(() => DirectoryFiles.Clear());
        else
            DirectoryFiles.Clear();
    }

    public void Add(IAesVfsReader reader)
    {
        if (!GameFilePaks.IsVisibleArchive(reader.Name)) return;

        var fileItem = new FileItem(reader);
        Application.Current.Dispatcher.Invoke(() => DirectoryFiles.Add(fileItem));
    }

    public void Verify(IAesVfsReader reader)
    {
        if (Find(reader) is not { } file) return;

        file.IsEnabled = true;
        file.MountPoint = reader.MountPoint;
        file.FileCount = reader.FileCount;
    }

    public void Disable(IAesVfsReader reader)
    {
        if (Find(reader) is not { } file) return;
        file.IsEnabled = false;
    }

    private FileItem Find(IAesVfsReader reader)
    {
        return DirectoryFiles.FirstOrDefault(x => !string.IsNullOrEmpty(x.ArchivePath)
            ? string.Equals(x.ArchivePath, reader.Path, StringComparison.OrdinalIgnoreCase)
            : string.Equals(x.Name, reader.Name, StringComparison.OrdinalIgnoreCase));
    }
}

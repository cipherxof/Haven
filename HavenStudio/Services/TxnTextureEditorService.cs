using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Services;

public sealed class TxnTextureEditorService
{
    private readonly Endianness _endianness;
    private readonly WorkspacePath _txnWorkspacePath;
    private readonly IWorkspaceCatalog _workspace;
    private readonly TxnFile _txn;
    private readonly List<ContainerRef> _containers = new();
    private readonly List<TxnTextureEntry> _entries = new();

    /// <summary>What the images and texture data of the game have.</summary>
    private const ushort NewImageFlag = 0xF1;
    private const byte PayloadType = 2;
    /// <summary>See <see cref="SetData"/>.</summary>
    private const uint AllLevels = 0b1111;

    public IReadOnlyList<TxnTextureEntry> Entries => _entries;
    public IReadOnlyList<ContainerRef> Containers => _containers;

    public TxnTextureEditorService(WorkspacePath txnPath, IWorkspaceCatalog workspace)
    {
        ArgumentNullException.ThrowIfNull(txnPath);
        ArgumentNullException.ThrowIfNull(workspace);
        _txnWorkspacePath = txnPath;
        _workspace = workspace;
        _endianness = workspace.Endianness;
        using var stream = workspace.OpenRead(txnPath);
        _txn = new TxnFile(stream, _endianness);

        LoadContainers();
        RebuildEntries();
    }

    public void ReplaceTexture(int entryIndex, string ddsPath)
    {
        if (entryIndex < 0 || entryIndex >= _entries.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(entryIndex));
        }

        var dds = DdsFile.Read(ddsPath);
        var entry = _entries[entryIndex];

        if (!TryGetTxnFourCc(dds.FourCc, out var txnFourCc))
        {
            throw new InvalidDataException($"Unsupported DDS format '{dds.FourCc}'.");
        }

        byte[] current = [.. entry.MainTexture?.Data ?? [], .. entry.MipTexture?.Data ?? []];
        if (entry.Image.FourCC == txnFourCc && entry.Image.Width == dds.Width && entry.Image.Height == dds.Height &&
            current.AsSpan().SequenceEqual([.. dds.MainData, .. dds.MipData]))
        {
            // Packing the archives again would change them without need.
            return;
        }

        if (entry is { MainTexture: null, MipTexture: { } single, MipContainer: { } container })
        {
            // Small textures have all their levels together.
            SetData(single, DldPriority.Mipmaps, [.. dds.MainData, .. dds.MipData], 0);
            single.MipmapCount = AllLevels;
            container.IsDirty = true;
        }
        else
        {
            var mainContainer = entry.MainContainer
                ?? _containers.FirstOrDefault()
                ?? throw new InvalidOperationException("No DLD/DLZ containers were found.");
            RemoveData(entry.Info.TriId, entry.ImageIndex, priority => priority is not (DldPriority.Main or DldPriority.Mipmaps));
            UpsertDldTexture(mainContainer, entry.Info.TriId, entry.ImageIndex, DldPriority.Main, dds.MainData, 0);

            if (dds.MipData.Length > 0)
            {
                var mipContainer = entry.MipContainer ?? mainContainer;
                UpsertDldTexture(mipContainer, entry.Info.TriId, entry.ImageIndex, DldPriority.Mipmaps, dds.MipData, dds.MainData.Length);
            }
            else
            {
                RemoveData(entry.Info.TriId, entry.ImageIndex, priority => priority == DldPriority.Mipmaps);
            }
        }
        entry.Image.FourCC = txnFourCc;
        Resize(entry.ImageIndex, dds.Width, dds.Height);

        RebuildEntries();
    }

    /// <summary>Several textures can be parts of the same image. They keep their parts of it.</summary>
    private void Resize(int imageIndex, int width, int height)
    {
        var image = _txn.Images[imageIndex];
        foreach (var info in _txn.ImageInfo.Where(info => _txn.GetIndex(info) == imageIndex))
        {
            info.Width = Scale(info.Width, image.Width, width);
            info.OffsetX = Scale(info.OffsetX, image.Width, width);
            info.Height = Scale(info.Height, image.Height, height);
            info.OffsetY = Scale(info.OffsetY, image.Height, height);
        }
        image.Width = (ushort)width;
        image.Height = (ushort)height;

        static ushort Scale(ushort value, int before, int after) =>
            before == 0 ? value : (ushort)Math.Clamp((long)value * after / before, 0, ushort.MaxValue);
    }

    public void DeleteTexture(int entryIndex)
    {
        if (entryIndex < 0 || entryIndex >= _entries.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(entryIndex));
        }

        var entry = _entries[entryIndex];
        var removedInfo = _txn.ImageInfo[entryIndex];
        _txn.ImageInfo.RemoveAt(entryIndex);
        _txn.IndexLookup.Remove(removedInfo);

        if (!_txn.ImageInfo.Any(info => _txn.GetIndex(info) == entry.ImageIndex))
        {
            RemoveData(removedInfo.TriId, entry.ImageIndex, _ => true);
            RemoveImage(entry.ImageIndex);
        }

        RebuildEntries();
    }

    /// <summary>Removes an image. The ones behind it move up, and so do the numbers of their data.</summary>
    private void RemoveImage(int imageIndex)
    {
        var moved = _txn.ImageInfo.Where(info => _txn.GetIndex(info) > imageIndex).ToArray();
        var keys = moved.Select(info => (info.TriId, (uint)_txn.GetIndex(info))).ToHashSet();
        foreach (var container in _containers)
        {
            foreach (var texture in container.Dld.Textures.Where(texture => keys.Contains((texture.HashId, texture.EntryNumber))))
            {
                texture.EntryNumber--;
                container.IsDirty = true;
            }
        }
        foreach (var info in moved)
        {
            _txn.IndexLookup[info]--;
        }
        _txn.Images.RemoveAt(imageIndex);
    }

    /// <summary>The file that has most data of this list with a priority, where new data belongs too.</summary>
    public ContainerRef? FindContainer(DldPriority priority)
    {
        var listId = GetListId();
        return _containers
            .Select(container => (Container: container, Count: container.Dld.Textures.Count(texture =>
                texture.HashId == listId && texture.Priority == (byte)priority)))
            .Where(candidate => candidate.Count > 0)
            .OrderByDescending(candidate => candidate.Count)
            .FirstOrDefault().Container;
    }

    /// <summary>
    /// Adds the DDS files, or replaces the textures that already have their names. See
    /// <see cref="ResolveTextureId"/> for the names.
    /// </summary>
    public (int Added, int Replaced) AddOrReplace(
        IEnumerable<string> ddsPaths, string mainContainerPath, string? mipContainerPath)
    {
        var (added, replaced) = (0, 0);
        foreach (var path in ddsPaths)
        {
            var id = ResolveTextureId(Path.GetFileNameWithoutExtension(path));
            var index = _entries.FindIndex(entry => entry.Info.TexId == id);
            if (index >= 0)
            {
                ReplaceTexture(index, path);
                replaced++;
            }
            else
            {
                AddTexture(path, id, mainContainerPath, mipContainerPath);
                added++;
            }
        }
        return (added, replaced);
    }

    public void AddTexture(string ddsPath, uint texId, string mainContainerPath, string? mipContainerPath)
    {
        var listId = GetListId();
        var dds = DdsFile.Read(ddsPath);
        if (!TryGetTxnFourCc(dds.FourCc, out var txnFourCc))
        {
            throw new InvalidDataException($"Unsupported DDS format '{dds.FourCc}'.");
        }

        var mainContainer = ResolveContainer(mainContainerPath);
        var mipContainer = string.IsNullOrWhiteSpace(mipContainerPath) ? null : ResolveContainer(mipContainerPath);

        var image = new TxnImage((ushort)dds.Width, (ushort)dds.Height, txnFourCc, NewImageFlag, 0, 0);
        _txn.Images.Add(image);

        var info = new TxnInfo(
            texId,
            listId,
            (ushort)dds.Width,
            (ushort)dds.Height,
            0,
            0,
            0,
            1.0f,
            1.0f,
            0.0f,
            0.0f);
        _txn.ImageInfo.Add(info);
        _txn.IndexLookup[info] = _txn.Images.Count - 1;

        int imageIndex = _txn.Images.Count - 1;
        UpsertDldTexture(mainContainer, listId, imageIndex, DldPriority.Main, dds.MainData, 0);

        if (dds.MipData.Length > 0)
        {
            UpsertDldTexture(mipContainer ?? mainContainer, listId, imageIndex, DldPriority.Mipmaps, dds.MipData, dds.MainData.Length);
        }

        RebuildEntries();
    }

    /// <summary>
    /// Rebuilds the TXN image tables and their DLD/DLZ texture payloads from every
    /// <c>.dds</c> file in <paramref name="folder"/>. A file named with a hexadecimal
    /// hash uses that value as its texture id; any other name is hashed. The caller
    /// must still invoke <see cref="Save"/> to persist the result.
    /// </summary>
    public RestoreSummary RestoreFromFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Folder is required.", nameof(folder));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Folder '{folder}' was not found.");

        var ddsFiles = Directory
            .EnumerateFiles(folder, "*.dds", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ddsFiles.Count == 0)
        {
            throw new InvalidDataException("The selected folder contains no .dds textures.");
        }

        var container = SelectRestoreContainer();
        var listId = GetListId();

        _txn.Images.Clear();
        _txn.ImageInfo.Clear();
        _txn.IndexLookup.Clear();

        var skipped = new List<string>();
        foreach (var ddsPath in ddsFiles)
        {
            var baseName = Path.GetFileNameWithoutExtension(ddsPath);
            var id = ResolveTextureId(baseName);

            DdsTextureData dds;
            try
            {
                dds = DdsFile.Read(ddsPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                skipped.Add($"{Path.GetFileName(ddsPath)}: {ex.Message}");
                continue;
            }

            if (!TryGetTxnFourCc(dds.FourCc, out var txnFourCc))
            {
                skipped.Add($"{Path.GetFileName(ddsPath)}: unsupported format '{dds.FourCc}'");
                continue;
            }

            var image = new TxnImage((ushort)dds.Width, (ushort)dds.Height, txnFourCc, NewImageFlag, 0, 0);
            _txn.Images.Add(image);

            var info = new TxnInfo(
                id,
                listId,
                (ushort)dds.Width,
                (ushort)dds.Height,
                0,
                0,
                0,
                1.0f,
                1.0f,
                0.0f,
                0.0f);
            _txn.ImageInfo.Add(info);
            int entryIndex = _txn.ImageInfo.Count - 1;
            _txn.IndexLookup[info] = _txn.Images.Count - 1;

            UpsertDldTexture(container, listId, entryIndex, DldPriority.Main, dds.MainData, 0);
            if (dds.MipData.Length > 0)
            {
                UpsertDldTexture(container, listId, entryIndex, DldPriority.Mipmaps, dds.MipData, dds.MainData.Length);
            }
        }

        RebuildEntries();
        return new RestoreSummary(ddsFiles.Count, _txn.ImageInfo.Count, skipped);
    }

    /// <summary>A name of hexadecimal digits is the hash itself.</summary>
    public static uint ResolveTextureId(string baseName)
    {
        if (IsHexId(baseName, out var value))
        {
            return value;
        }

        return Utils.String.HashString(baseName);
    }

    private static bool IsHexId(string value, out uint hash)
    {
        hash = 0;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hash);
    }

    private ContainerRef SelectRestoreContainer()
    {
        var sameDirectory = _containers
            .Where(container => container.WorkspacePath.IsSameDirectoryAs(_txnWorkspacePath))
            .ToList();
        var pool = sameDirectory.Count > 0 ? sameDirectory : _containers;
        var chosen = pool.FirstOrDefault(container => !container.IsDlz) ?? pool.FirstOrDefault();
        if (chosen != null)
        {
            return chosen;
        }

        if (_txnWorkspacePath.IsArchiveEntry)
        {
            throw new InvalidOperationException(
                "No DLD/DLZ container was found for this TXN. Add one to the archive before restoring.");
        }

        var directory = Path.GetDirectoryName(_txnWorkspacePath.PhysicalPath)
            ?? throw new InvalidOperationException("The TXN path has no directory.");
        var stem = Path.GetFileNameWithoutExtension(_txnWorkspacePath.PhysicalPath);
        var newContainerPath = WorkspacePath.Physical(Path.Combine(directory, $"{stem}.dld"));
        var newContainer = new ContainerRef(newContainerPath, isDlz: false, new DldFile()) { IsDirty = true };
        _containers.Add(newContainer);
        return newContainer;
    }

    public void Save()
    {
        _workspace.Apply(BuildChanges());
        foreach (var container in _containers)
        {
            container.IsDirty = false;
        }
    }

    /// <summary>What <see cref="Save"/> writes. Packing the data takes seconds.</summary>
    public IReadOnlyList<WorkspaceChange> BuildChanges()
    {
        using var list = new MemoryStream();
        _txn.Save(list, _endianness);
        return _containers
            .Where(container => container.IsDirty)
            .Select(container => new WorkspaceChange(
                container.WorkspacePath, TextureContainer.Build(container.Dld, container.WorkspacePath, _endianness)))
            .Prepend(new WorkspaceChange(_txnWorkspacePath, list.ToArray()))
            .ToArray();
    }

    private void LoadContainers()
    {
        var snapshot = _workspace.Snapshot;
        if (snapshot is null)
        {
            return;
        }

        foreach (var dldFile in snapshot.WithExtension(".dld"))
        {
            _containers.Add(new ContainerRef(
                dldFile.Path,
                isDlz: false,
                TextureContainer.Read(_workspace, dldFile.Path)));
        }

        foreach (var dlzFile in snapshot.WithExtension(".dlz"))
        {
            _containers.Add(new ContainerRef(
                dlzFile.Path,
                isDlz: true,
                TextureContainer.Read(_workspace, dlzFile.Path)));
        }
    }

    private void RebuildEntries()
    {
        _entries.Clear();

        for (int i = 0; i < _txn.ImageInfo.Count; i++)
        {
            var info = _txn.ImageInfo[i];
            int imageIndex = _txn.GetIndex(info);
            if (_txn.Images.Count == 0)
            {
                continue;
            }

            if (imageIndex < 0 || imageIndex >= _txn.Images.Count)
            {
                imageIndex = Math.Clamp(i, 0, _txn.Images.Count - 1);
            }

            var image = _txn.Images[imageIndex];
            var main = FindTexture(info.TriId, imageIndex, DldPriority.Main);
            var mip = FindTexture(info.TriId, imageIndex, DldPriority.Mipmaps);

            _entries.Add(new TxnTextureEntry(
                i,
                info,
                image,
                imageIndex,
                ResolveTextureName(info.TexId),
                main.Texture,
                main.Container,
                mip.Texture,
                mip.Container));
        }
    }

    private string ResolveTextureName(uint hash)
    {
        if (DictionaryFile.TryGetLookupName(hash, out var name))
        {
            return name;
        }

        return hash.ToString("X8");
    }

    private ContainerRef ResolveContainer(string path)
    {
        return _containers.FirstOrDefault(c =>
            string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Container '{path}' is not loaded.");
    }

    private (DldTexture? Texture, ContainerRef? Container) FindTexture(uint hashId, int entryNumber, DldPriority priority)
    {
        foreach (var container in _containers)
        {
            var texture = container.Dld.FindTexture(hashId, entryNumber, priority);
            if (texture != null)
            {
                return (texture, container);
            }
        }

        return (null, null);
    }

    /// <summary>The game finds the data of a texture by the name of its list and the place of its image there.</summary>
    private uint GetListId() => _txn.ImageInfo.Count > 0
        ? _txn.ImageInfo.GroupBy(info => info.TriId).MaxBy(group => group.Count())!.Key
        : Utils.String.HashString(Path.GetFileNameWithoutExtension(_txnWorkspacePath.FileName));

    /// <param name="parentSize">The size of the largest level if <paramref name="data"/> has the smaller ones.</param>
    private static void SetData(DldTexture texture, DldPriority priority, byte[] data, int parentSize)
    {
        texture.Data = data;
        texture.DataSize = (uint)data.Length;
        texture.ParentDataSize = (uint)parentSize;
        // Not a count: one bit for every level that the data has. The last one stands for all smaller levels.
        texture.MipmapCount = priority == DldPriority.Main ? 0b0001u : 0b1110u;
        texture.Alignment = 0x10;
    }

    private void UpsertDldTexture(ContainerRef container, uint hashId, int entryNumber, DldPriority priority, byte[] data, int parentSize)
    {
        var existing = container.Dld.FindTexture(hashId, entryNumber, priority);
        if (existing != null)
        {
            SetData(existing, priority, data, parentSize);
            container.IsDirty = true;
            return;
        }

        var texture = new DldTexture(PayloadType, priority, hashId, 0, 0, 0, (uint)entryNumber, data);
        SetData(texture, priority, data, parentSize);
        container.Dld.Textures.Add(texture);
        container.IsDirty = true;
    }

    private void RemoveData(uint hashId, int entryNumber, Func<DldPriority, bool> isRemoved)
    {
        foreach (var container in _containers)
        {
            container.IsDirty |= container.Dld.Textures.RemoveAll(texture =>
                texture.HashId == hashId && texture.EntryNumber == entryNumber && isRemoved((DldPriority)texture.Priority)) > 0;
        }
    }

    private static bool TryGetTxnFourCc(string fourCc, out ushort value)
    {
        value = fourCc switch
        {
            "DXT1" => 9,
            "DXT3" => 10,
            "DXT5" => 11,
            _ => 0
        };

        return value != 0;
    }

    public sealed record RestoreSummary(int Total, int Restored, IReadOnlyList<string> Skipped);

    public sealed class ContainerRef
    {
        public ContainerRef(WorkspacePath path, bool isDlz, DldFile dld)
        {
            WorkspacePath = path;
            Path = path.ToLegacyString();
            IsDlz = isDlz;
            Dld = dld;
            IsVirtual = path.IsArchiveEntry;
        }

        public WorkspacePath WorkspacePath { get; }
        public string Path { get; }
        public string Name => WorkspacePath.FileName;
        public bool IsDlz { get; }
        public bool IsVirtual { get; }
        public DldFile Dld { get; }
        public bool IsDirty { get; set; }
    }

    public sealed class TxnTextureEntry
    {
        public TxnTextureEntry(
            int index,
            TxnInfo info,
            TxnImage image,
            int imageIndex,
            string displayName,
            DldTexture? mainTexture,
            ContainerRef? mainContainer,
            DldTexture? mipTexture,
            ContainerRef? mipContainer)
        {
            Index = index;
            Info = info;
            Image = image;
            ImageIndex = imageIndex;
            DisplayName = displayName;
            MainTexture = mainTexture;
            MainContainer = mainContainer;
            MipTexture = mipTexture;
            MipContainer = mipContainer;
        }

        public int Index { get; }
        public TxnInfo Info { get; }
        public TxnImage Image { get; }
        public int ImageIndex { get; }
        public string DisplayName { get; }
        public DldTexture? MainTexture { get; }
        public ContainerRef? MainContainer { get; }
        public DldTexture? MipTexture { get; }
        public ContainerRef? MipContainer { get; }

        public string Resolution => $"{(Info.Width > 0 ? Info.Width : Image.Width)}x{(Info.Height > 0 ? Info.Height : Image.Height)}";
        public string Format => Image.FourCC switch
        {
            9 => "DXT1",
            10 => "DXT3",
            11 => "DXT5",
            _ => $"FC{Image.FourCC}"
        };
        public string HashText => $"{Info.TexId:X8} / {Info.TriId:X8}";
        public string MainContainerText => MainContainer?.Name ?? "(none)";
        public string MipContainerText => MipContainer?.Name ?? "(none)";
    }
}

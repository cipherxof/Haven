using System;
using System.Collections.Generic;
using System.IO;
using AvaloniaHex.Document;
using HavenStudio.Formats.Gcx;

namespace HavenStudio.Editors.GcxEditing;

public sealed class GcxScriptEditor
{
    private const int ProcedureTag = 0x80;
    private const int LargestInlineSize = 0x0C;

    private readonly GcxDocumentSession _session;

    public GcxScriptEditor(GcxDocumentSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public GcxScriptNode? SelectedScript { get; private set; }
    public IBinaryDocument? HexDocument { get; private set; }
    public bool HasSelectedScript => SelectedScript != null;
    public byte[] SelectedBytes => SelectedScript?.Script.Bytes ?? Array.Empty<byte>();

    public void Reset()
    {
        SelectedScript = null;
        HexDocument = null;
    }

    public void Select(GcxScriptNode? scriptNode)
    {
        SelectedScript = scriptNode;
        HexDocument = scriptNode == null
            ? null
            : new DynamicBinaryDocument(scriptNode.Script.Bytes ?? Array.Empty<byte>());
    }

    /// <summary>Stores the bytes of the hex editor. Returns false when they are the same as before.</summary>
    public bool CommitHexDocument()
    {
        if (!HasSelectedScript || HexDocument == null)
        {
            return false;
        }

        var bytes = ExtractDocumentBytes(HexDocument);
        if (bytes.AsSpan().SequenceEqual(SelectedBytes))
        {
            return false;
        }

        SelectedScript!.Script.Bytes = bytes;
        UpdateMainProcSize();
        _session.MarkDirty();
        return true;
    }

    public GcxScriptNode? AddProcedure()
    {
        var document = _session.Document;
        if (document == null)
        {
            return null;
        }

        var newProcId = document.ScriptDefinitions.Count + 1;
        var script = new GcxScript([0x8E, 0x01, 0x00, 0x00]);
        document.ScriptDefinitions.Add(new GcxScriptDefinition(type: 0, offset: 0) { Script = script });
        UpdateMainProcSize();
        _session.MarkDirty();

        var node = new GcxScriptNode($"proc{newProcId}", script);
        Select(node);
        return node;
    }

    public bool UpdateSelectedProcedureSize()
    {
        if (!HasSelectedScript)
        {
            return false;
        }

        var bytes = ExtractDocumentBytes(HexDocument);
        if (bytes.Length == 0)
        {
            bytes = SelectedScript!.Script.Bytes ?? Array.Empty<byte>();
        }

        if (UpdateProcSize(bytes) is not { } updated)
        {
            return false;
        }

        bytes = updated;
        SelectedScript!.Script.Bytes = bytes;
        HexDocument = new DynamicBinaryDocument(bytes);
        _session.MarkDirty();
        return true;
    }

    public bool InsertCommandBytes(ReadOnlySpan<byte> commandBytes, bool insertAtStart = false)
    {
        if (!HasSelectedScript || commandBytes.IsEmpty)
        {
            return false;
        }

        var currentBytes = ExtractDocumentBytes(HexDocument);
        if (currentBytes.Length == 0)
        {
            currentBytes = SelectedScript!.Script.Bytes ?? Array.Empty<byte>();
        }

        if (currentBytes.Length == 0)
        {
            return false;
        }

        var insertIndex = insertAtStart
            ? GetHeaderLength(currentBytes)
            : Math.Max(0, currentBytes.Length - 1);
        insertIndex = Math.Clamp(insertIndex, 0, currentBytes.Length);

        var finalBytes = new byte[currentBytes.Length + commandBytes.Length];
        currentBytes.AsSpan(0, insertIndex).CopyTo(finalBytes);
        commandBytes.CopyTo(finalBytes.AsSpan(insertIndex));
        currentBytes.AsSpan(insertIndex).CopyTo(finalBytes.AsSpan(insertIndex + commandBytes.Length));
        finalBytes = UpdateProcSize(finalBytes) ?? finalBytes;

        SelectedScript!.Script.Bytes = finalBytes;
        HexDocument = new DynamicBinaryDocument(finalBytes);
        _session.MarkDirty();
        return true;
    }

    public void ReplaceScriptBytes(GcxScript script, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(bytes);
        script.Bytes = bytes;
        if (ReferenceEquals(SelectedScript?.Script, script))
        {
            HexDocument = new DynamicBinaryDocument(bytes);
        }
    }

    public static byte[] ExtractDocumentBytes(IBinaryDocument? document)
    {
        return document switch
        {
            DynamicBinaryDocument dynamicDocument => dynamicDocument.ToArray(),
            MemoryBinaryDocument memoryDocument => memoryDocument.Memory.ToArray(),
            _ => Array.Empty<byte>()
        };
    }

    /// <summary>
    /// Writes the size of a procedure into its header. The header grows when the size no longer fits, so the result can
    /// be a new array. Returns null for bytes that do not start with a procedure header.
    /// </summary>
    public static byte[]? UpdateProcSize(byte[] bytes)
    {
        var headerLength = GetHeaderLength(bytes);
        if (headerLength == 0)
        {
            return null;
        }

        var size = bytes.Length - headerLength;
        if (size > ushort.MaxValue)
        {
            throw new InvalidDataException(
                $"GCX procedure body is {size} bytes; the format limit is {ushort.MaxValue} bytes.");
        }

        var neededLength = size <= LargestInlineSize ? 1 : size <= byte.MaxValue ? 2 : 3;
        if (neededLength > headerLength)
        {
            var widened = new byte[neededLength + size];
            bytes.AsSpan(headerLength).CopyTo(widened.AsSpan(neededLength));
            bytes = widened;
            headerLength = neededLength;
        }

        switch (headerLength)
        {
            case 1:
                bytes[0] = (byte)(ProcedureTag | size);
                break;
            case 2:
                bytes[0] = ProcedureTag | 0x0D;
                bytes[1] = (byte)size;
                break;
            default:
                bytes[0] = ProcedureTag | 0x0E;
                bytes[1] = (byte)size;
                bytes[2] = (byte)(size >> 8);
                break;
        }
        return bytes;
    }

    /// <summary>Length of a procedure header: the size is part of the tag, or in one or two bytes after it.</summary>
    internal static int GetHeaderLength(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || (bytes[0] & 0xF0) != ProcedureTag)
        {
            return 0;
        }
        var length = (bytes[0] & 0x0F) switch
        {
            <= LargestInlineSize => 1,
            0x0D => 2,
            0x0E => 3,
            _ => 0
        };
        return length <= bytes.Length ? length : 0;
    }

    private void UpdateMainProcSize()
    {
        if (_session.Document?.MainScript is { Bytes: { } bytes } main && UpdateProcSize(bytes) is { } updated)
        {
            main.Bytes = updated;
        }
    }
}

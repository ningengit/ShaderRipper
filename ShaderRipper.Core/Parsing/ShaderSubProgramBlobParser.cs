using System.Buffers.Binary;
using System.Text;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Parsing;

public sealed record BlobDirectoryEntry(uint Offset, uint Length, uint Segment);

public sealed record ParsedSubProgramBlob(
    int Version,
    int RawProgramType,
    uint StatsAlu,
    uint StatsTex,
    uint StatsFlow,
    uint StatsTempRegister,
    IReadOnlyList<string> GlobalKeywords,
    IReadOnlyList<string> LocalKeywords,
    byte[] ProgramCode);

/// <summary>
/// Parses decompressed Unity ShaderSubProgramBlob directories and sub-program entries.
/// </summary>
public static class ShaderSubProgramBlobParser
{
    private const int MaxDirectoryEntries = 1_000_000;
    private const int MaxKeywords = 4_096;

    public static IReadOnlyList<BlobDirectoryEntry> ParseDirectory(ReadOnlySpan<byte> segment0, bool hasSegmentField)
    {
        if (segment0.Length < 4)
        {
            throw new InvalidDataException($"ShaderSubProgramBlob segment 0 too short ({segment0.Length} bytes) for entryCount.");
        }

        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(segment0[..4]);
        if (entryCount > MaxDirectoryEntries)
        {
            throw new InvalidDataException($"Unreasonable ShaderSubProgramBlob entryCount={entryCount}.");
        }

        int stride = hasSegmentField ? 12 : 8;
        long requiredBytes = 4L + (long)entryCount * stride;
        if (requiredBytes > segment0.Length)
        {
            throw new InvalidDataException(
                $"ShaderSubProgramBlob directory claims {entryCount} entries ({requiredBytes} bytes), but segment 0 is {segment0.Length} bytes.");
        }

        var entries = new List<BlobDirectoryEntry>((int)entryCount);
        int pos = 4;
        for (int i = 0; i < entryCount; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(segment0.Slice(pos, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(segment0.Slice(pos + 4, 4));
            uint segment = hasSegmentField ? BinaryPrimitives.ReadUInt32LittleEndian(segment0.Slice(pos + 8, 4)) : 0;
            entries.Add(new BlobDirectoryEntry(offset, length, segment));
            pos += stride;
        }

        return entries;
    }

    public static ParsedSubProgramBlob ParseSubProgram(ReadOnlySpan<byte> entryBytes)
    {
        int pos = 0;
        int version = ReadInt32(entryBytes, ref pos, "ShaderSubProgram.m_Version");
        int rawProgramType = ReadInt32(entryBytes, ref pos, "ShaderSubProgram.m_ProgramType");
        uint statsAlu = ReadUInt32(entryBytes, ref pos, "ShaderSubProgram.m_StatsALU");
        uint statsTex = ReadUInt32(entryBytes, ref pos, "ShaderSubProgram.m_StatsTEX");
        uint statsFlow = ReadUInt32(entryBytes, ref pos, "ShaderSubProgram.m_StatsFlow");
        uint statsTemp = version >= 201608170
            ? ReadUInt32(entryBytes, ref pos, "ShaderSubProgram.m_StatsTempRegister")
            : 0;

        IReadOnlyList<string> globalKeywords = ReadAlignedStringArray(entryBytes, ref pos, "ShaderSubProgram.m_GlobalKeywords");

        IReadOnlyList<string> localKeywords = version >= 201806140 && version < 202012090
            ? ReadAlignedStringArray(entryBytes, ref pos, "ShaderSubProgram.m_LocalKeywords")
            : Array.Empty<string>();

        int codeLength = ReadInt32(entryBytes, ref pos, "ShaderSubProgram.m_ProgramCode.length");
        if (codeLength < 0 || codeLength > entryBytes.Length - pos)
        {
            throw new InvalidDataException(
                $"ShaderSubProgram.m_ProgramCode invalid length {codeLength} at offset {pos - 4} (entry size {entryBytes.Length}).");
        }

        byte[] programCode = codeLength == 0
            ? Array.Empty<byte>()
            : entryBytes.Slice(pos, codeLength).ToArray();

        return new ParsedSubProgramBlob(
            version,
            rawProgramType,
            statsAlu,
            statsTex,
            statsFlow,
            statsTemp,
            globalKeywords,
            localKeywords,
            programCode);
    }

    public static bool IsCombinedStageBackend(GraphicsBackend backend) =>
        backend is GraphicsBackend.Glsl or GraphicsBackend.Gles or GraphicsBackend.Spirv;

    /// <summary>
    /// Parses verified Unity 2021.2+ ParameterBlob entries (magic 202012090).
    /// Fails safely (returns false) if unknown header counts, structs, or bind kinds are encountered
    /// rather than guessing binary offsets.
    /// </summary>
    public static bool TryParseParameterBlob(
        ReadOnlySpan<byte> entryBytes,
        out ShaderProgramParameters? parameters,
        out string? note)
    {
        parameters = null;
        note = null;
        if (entryBytes.Length < 28)
        {
            note = "ParameterBlob too short.";
            return false;
        }

        int pos = 0;
        int version = ReadInt32(entryBytes, ref pos, "ParameterBlob.version");
        if (version != 202012090)
        {
            note = $"Unexpected ParameterBlob version {version}.";
            return false;
        }

        uint cbCountPlusOne = ReadUInt32(entryBytes, ref pos, "ParameterBlob.cbCountPlusOne");
        if (cbCountPlusOne == 0 || cbCountPlusOne > 512)
        {
            note = $"Unexpected ParameterBlob cbCountPlusOne={cbCountPlusOne}.";
            return false;
        }

        // Bytes 8..23: four header ints observed as 0 in verified 2022.3/6000.3 builds.
        for (int i = 0; i < 4; i++)
        {
            uint z = ReadUInt32(entryBytes, ref pos, $"ParameterBlob.reserved[{i}]");
            if (z != 0)
            {
                note = $"ParameterBlob header word [{i}] is non-zero ({z}); layout unverified.";
                return false;
            }
        }

        int cbCount = (int)cbCountPlusOne - 1;
        var cbs = new List<ShaderConstantBuffer>(cbCount);
        for (int i = 0; i < cbCount; i++)
        {
            if (!TryReadAlignedString(entryBytes, ref pos, out string cbName))
            {
                note = $"Failed reading ParameterBlob CB[{i}] name at offset {pos}.";
                return false;
            }
            if (pos + 8 > entryBytes.Length)
            {
                note = $"Unexpected EOF in ParameterBlob CB[{i}] header at offset {pos}.";
                return false;
            }
            int sizeBytes = ReadInt32(entryBytes, ref pos, $"ParameterBlob.CB[{i}].size");
            int memberCount = ReadInt32(entryBytes, ref pos, $"ParameterBlob.CB[{i}].memberCount");
            if (memberCount < 0 || memberCount > 4096)
            {
                note = $"Invalid ParameterBlob CB[{i}] memberCount={memberCount}.";
                return false;
            }

            var mats = new List<ShaderMatrixParam>();
            var vecs = new List<ShaderVectorParam>();
            for (int m = 0; m < memberCount; m++)
            {
                if (!TryReadAlignedString(entryBytes, ref pos, out string memberName))
                {
                    note = $"Failed reading ParameterBlob CB[{i}].member[{m}] name.";
                    return false;
                }
                if (pos + 24 > entryBytes.Length)
                {
                    note = $"Unexpected EOF in ParameterBlob CB[{i}].member[{m}].";
                    return false;
                }
                int dataType = ReadInt32(entryBytes, ref pos, "member.dataType");
                int rows = ReadInt32(entryBytes, ref pos, "member.rows");
                int cols = ReadInt32(entryBytes, ref pos, "member.cols");
                int isMatrix = ReadInt32(entryBytes, ref pos, "member.isMatrix");
                int arraySize = ReadInt32(entryBytes, ref pos, "member.arraySize");
                int byteOffset = ReadInt32(entryBytes, ref pos, "member.byteOffset");

                if (isMatrix != 0)
                {
                    mats.Add(new ShaderMatrixParam(memberName, -1, byteOffset, arraySize, (sbyte)dataType, (sbyte)rows));
                }
                else
                {
                    vecs.Add(new ShaderVectorParam(memberName, -1, byteOffset, arraySize, (sbyte)dataType, (sbyte)cols));
                }
            }

            if (pos + 4 > entryBytes.Length)
            {
                note = $"Unexpected EOF reading ParameterBlob CB[{i}].structCount.";
                return false;
            }
            int structCount = ReadInt32(entryBytes, ref pos, $"ParameterBlob.CB[{i}].structCount");
            if (structCount != 0)
            {
                note = $"ParameterBlob CB[{i}] has structCount={structCount}; struct layout unverified.";
                return false;
            }

            cbs.Add(new ShaderConstantBuffer(cbName, -1, sizeBytes, false, mats, vecs, []));
        }

        if (pos + 4 > entryBytes.Length)
        {
            note = "Unexpected EOF reading ParameterBlob bindingCount.";
            return false;
        }
        int bindingCount = ReadInt32(entryBytes, ref pos, "ParameterBlob.bindingCount");
        if (bindingCount < 0 || bindingCount > 1024)
        {
            note = $"Invalid ParameterBlob bindingCount={bindingCount}.";
            return false;
        }

        var cbBindings = new List<ShaderConstantBufferBinding>();
        var texParams = new List<ShaderTextureParam>();
        for (int b = 0; b < bindingCount; b++)
        {
            if (!TryReadAlignedString(entryBytes, ref pos, out string bindName))
            {
                note = $"Failed reading ParameterBlob binding[{b}] name.";
                return false;
            }
            if (pos + 12 > entryBytes.Length)
            {
                note = $"Unexpected EOF reading ParameterBlob binding[{b}].";
                return false;
            }
            int bindKind = ReadInt32(entryBytes, ref pos, "binding.kind");
            int slot = ReadInt32(entryBytes, ref pos, "binding.slot");
            int field2 = ReadInt32(entryBytes, ref pos, "binding.field2");

            if (bindKind == 1)
            {
                // ConstantBuffer binding (3 int32s after name: kind=1, slot, arraySize)
                cbBindings.Add(new ShaderConstantBufferBinding(bindName, -1, slot, field2));
            }
            else if (bindKind == 0)
            {
                // Texture binding (4 int32s after name: kind=0, slot, samplerSlot/flags, dim)
                if (pos + 4 > entryBytes.Length)
                {
                    note = $"Unexpected EOF reading ParameterBlob texture binding[{b}].dim.";
                    return false;
                }
                int dim = ReadInt32(entryBytes, ref pos, "binding.dim");
                texParams.Add(new ShaderTextureParam(bindName, -1, slot, field2, false, (sbyte)dim));
            }
            else
            {
                note = $"ParameterBlob binding[{b}] ('{bindName}') has unverified kind={bindKind}.";
                return false;
            }
        }

        parameters = new ShaderProgramParameters([], [], texParams, [], cbs, cbBindings, [], []);
        return true;
    }

    private static bool TryReadAlignedString(ReadOnlySpan<byte> data, ref int pos, out string value)
    {
        value = string.Empty;
        if (pos + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        if (len < 0 || len > data.Length - pos || len > 512) return false;
        value = Encoding.UTF8.GetString(data.Slice(pos, len));
        pos += len;
        int rem = pos & 3;
        if (rem != 0)
        {
            int pad = 4 - rem;
            if (pos + pad > data.Length) return false;
            pos += pad;
        }
        return true;
    }

    /// <summary>
    /// Detects Unity 2021.2+ ParameterBlob reflection entries stored inside ShaderSubProgramBlob
    /// (magic version word 202012090 + 16 zero header bytes + printable constant-buffer name).
    /// </summary>
    public static bool LooksLikeParameterBlob(ReadOnlySpan<byte> entryBytes)
    {
        if (entryBytes.Length < 28)
        {
            return false;
        }

        int version = BinaryPrimitives.ReadInt32LittleEndian(entryBytes[..4]);
        if (version != 202012090)
        {
            return false;
        }

        uint cbCount = BinaryPrimitives.ReadUInt32LittleEndian(entryBytes.Slice(4, 4));
        if (cbCount == 0 || cbCount > 4096)
        {
            return false;
        }

        for (int i = 8; i < 24; i++)
        {
            if (entryBytes[i] != 0)
            {
                return false;
            }
        }

        int nameLen = BinaryPrimitives.ReadInt32LittleEndian(entryBytes.Slice(24, 4));
        if (nameLen <= 0 || nameLen > 128 || 28 + nameLen > entryBytes.Length)
        {
            return false;
        }

        for (int i = 0; i < nameLen; i++)
        {
            byte b = entryBytes[28 + i];
            if (b < 0x20 || b > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static int ReadInt32(ReadOnlySpan<byte> data, ref int pos, string field)
    {
        if (pos + 4 > data.Length)
        {
            throw new InvalidDataException($"Unexpected EOF reading {field} at offset {pos} (entry size {data.Length}).");
        }

        int value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        return value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, ref int pos, string field)
    {
        if (pos + 4 > data.Length)
        {
            throw new InvalidDataException($"Unexpected EOF reading {field} at offset {pos} (entry size {data.Length}).");
        }

        uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        return value;
    }

    private static string[] ReadAlignedStringArray(ReadOnlySpan<byte> data, ref int pos, string field)
    {
        int count = ReadInt32(data, ref pos, $"{field}.Count");
        if (count < 0 || count > MaxKeywords)
        {
            throw new InvalidDataException($"{field}.Count invalid ({count}) at offset {pos - 4}.");
        }

        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            int len = ReadInt32(data, ref pos, $"{field}[{i}].Length");
            if (len < 0 || len > data.Length - pos)
            {
                throw new InvalidDataException($"{field}[{i}] string length {len} out of bounds at offset {pos - 4}.");
            }

            result[i] = Encoding.UTF8.GetString(data.Slice(pos, len));
            pos += len;
            int rem = pos & 3;
            if (rem != 0)
            {
                int pad = 4 - rem;
                if (pos + pad > data.Length)
                {
                    throw new InvalidDataException($"Unexpected EOF aligning {field}[{i}] at offset {pos}.");
                }
                pos += pad;
            }
        }

        return result;
    }
}

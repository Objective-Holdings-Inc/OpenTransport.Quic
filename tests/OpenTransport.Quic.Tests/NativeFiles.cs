// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenTransport.Quic.Tests;

/// <summary><c>eng/msquic.json</c> and the staged native files (<c>artifacts/native/&lt;rid&gt;</c>, written by <c>Scripts/FetchNative.cs</c> and <c>Scripts/BuildMsQuic.cs</c>).</summary>
internal static class NativePins
{
    internal static JsonElement Root { get; } =
        JsonElement.Parse(File.ReadAllText(Repository.Path("eng", "msquic.json")));

    internal static string StagedPath(string rid, string fileName) =>
        Repository.Path("artifacts", "native", rid, fileName);

    internal static string Sha256(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}

/// <summary>Reads the machine type and the string file version of a PE file without loading or running it.</summary>
internal static class PeFile
{
    private const int ResourceTypeVersion = 16;

    internal static Machine ReadMachine(byte[] image)
    {
        using var reader = new PEReader(new MemoryStream(image));
        return reader.PEHeaders.CoffHeader.Machine;
    }

    /// <summary>The <c>FileVersion</c> string of the VS_VERSIONINFO resource (the binary version fields hold only 16 bits per part).</summary>
    internal static string ReadFileVersion(byte[] image)
    {
        using var reader = new PEReader(new MemoryStream(image));
        PEHeaders headers = reader.PEHeaders;
        if (!headers.TryGetDirectoryOffset(headers.PEHeader!.ResourceTableDirectory, out int root))
        {
            throw new InvalidDataException("The file has no resource directory.");
        }

        // Resource directory: type (RT_VERSION) -> name -> language -> data entry.
        int typeDirectory = Subdirectory(image, root, root, ResourceTypeVersion);
        int nameDirectory = Subdirectory(image, root, typeDirectory, null);
        int dataEntry = root + (int)(Entry(image, nameDirectory, null) & 0x7FFFFFFF);
        int dataOffset = RvaToOffset(
            headers,
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(dataEntry))
        );
        int dataSize = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(dataEntry + 4));

        return FindString(image.AsSpan(dataOffset, dataSize), "FileVersion");
    }

    private static int Subdirectory(byte[] image, int root, int directory, int? id) =>
        root + (int)(Entry(image, directory, id) & 0x7FFFFFFF);

    /// <summary>The offset field of the entry with the given id (the first entry when null) of a resource directory.</summary>
    private static uint Entry(byte[] image, int directory, int? id)
    {
        int named = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(directory + 12));
        int ids = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(directory + 14));
        for (int i = 0; i < named + ids; i++)
        {
            int entry = directory + 16 + (i * 8);
            uint name = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(entry));
            if (id is null || (i >= named && name == id))
            {
                return BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(entry + 4));
            }
        }

        throw new InvalidDataException("The resource directory has no matching entry.");
    }

    private static int RvaToOffset(PEHeaders headers, int rva)
    {
        foreach (SectionHeader section in headers.SectionHeaders)
        {
            if (
                rva >= section.VirtualAddress
                && rva < section.VirtualAddress + section.SizeOfRawData
            )
            {
                return rva - section.VirtualAddress + section.PointerToRawData;
            }
        }

        throw new InvalidDataException("The resource data is outside every section.");
    }

    // VS_VERSIONINFO: every node is { WORD length, WORD valueLength, WORD type, WCHAR key[], padding to 4, value, padding to 4 }
    // with its children inside its length. Root -> StringFileInfo -> StringTable -> String(key, value).
    private static string FindString(ReadOnlySpan<byte> data, string name)
    {
        const int fixedFileInfoSize = 52;
        int rootLength = ReadLength(data, 0);
        int position = Align(6 + KeyBytes(data, 0)) + fixedFileInfoSize;
        position = Align(position);
        while (position < rootLength)
        {
            int length = ReadLength(data, position);
            if (ReadKey(data, position) == "StringFileInfo")
            {
                int table = position + Align(6 + KeyBytes(data, position));
                while (table < position + length)
                {
                    int tableLength = ReadLength(data, table);
                    int node = table + Align(6 + KeyBytes(data, table));
                    while (node < table + tableLength)
                    {
                        int nodeLength = ReadLength(data, node);
                        if (ReadKey(data, node) == name)
                        {
                            return ReadText(data, node + Align(6 + KeyBytes(data, node)));
                        }

                        node = Align(node + nodeLength);
                    }

                    table = Align(table + tableLength);
                }
            }

            position = Align(position + length);
        }

        throw new InvalidDataException($"The version resource has no {name} string.");
    }

    private static int Align(int offset) => (offset + 3) & ~3;

    private static int ReadLength(ReadOnlySpan<byte> data, int node) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[node..]);

    private static string ReadKey(ReadOnlySpan<byte> data, int node) => ReadText(data, node + 6);

    private static int KeyBytes(ReadOnlySpan<byte> data, int node) =>
        (ReadKey(data, node).Length + 1) * 2;

    private static string ReadText(ReadOnlySpan<byte> data, int offset)
    {
        int end = offset;
        while (BinaryPrimitives.ReadUInt16LittleEndian(data[end..]) != 0)
        {
            end += 2;
        }

        return Encoding.Unicode.GetString(data[offset..end]);
    }
}

/// <summary>What the macOS library guard needs from a 64-bit little-endian Mach-O file, read without loading it.</summary>
internal sealed class MachOFile
{
    private const uint MhMagic64 = 0xFEEDFACF;
    private const uint LcSymtab = 0x2;
    private const uint LcDysymtab = 0xB;
    private const uint LcLoadDylib = 0xC;
    private const uint LcLazyLoadDylib = 0x20;
    private const uint LcLoadWeakDylib = 0x80000018;
    private const uint LcReexportDylib = 0x8000001F;
    private const uint LcLoadUpwardDylib = 0x80000023;
    private const int HeaderSize = 32;
    private const int NlistSize = 16;

    /// <summary>False for a universal (fat) file or anything that is not a 64-bit little-endian Mach-O.</summary>
    internal bool IsSingleArchitecture { get; private init; }

    internal uint CpuType { get; private init; }

    /// <summary>The libraries the file links against (its own install name is not one of them).</summary>
    internal IReadOnlyList<string> Dependencies { get; private init; } = [];

    /// <summary>The external symbols the file defines, as nm -gU prints them (with the leading underscore).</summary>
    internal IReadOnlyList<string> Exports { get; private init; } = [];

    internal static MachOFile Parse(byte[] image)
    {
        if (
            image.Length < HeaderSize
            || BinaryPrimitives.ReadUInt32LittleEndian(image) != MhMagic64
        )
        {
            return new MachOFile();
        }

        uint cpuType = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(4));
        int commandCount = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(16));
        List<string> dependencies = [];
        List<string> exports = [];
        int symbolOffset = 0;
        int symbolCount = 0;
        int stringOffset = 0;
        int firstExport = 0;
        int exportCount = 0;

        int command = HeaderSize;
        for (int i = 0; i < commandCount; i++)
        {
            uint kind = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(command));
            int size = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(command + 4));
            switch (kind)
            {
                case LcLoadDylib
                or LcLazyLoadDylib
                or LcLoadWeakDylib
                or LcReexportDylib
                or LcLoadUpwardDylib:
                    int nameOffset = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 8)
                    );
                    dependencies.Add(CString(image, command + nameOffset));
                    break;
                case LcSymtab:
                    symbolOffset = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 8)
                    );
                    symbolCount = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 12)
                    );
                    stringOffset = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 16)
                    );
                    break;
                case LcDysymtab:
                    firstExport = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 16)
                    );
                    exportCount = BinaryPrimitives.ReadInt32LittleEndian(
                        image.AsSpan(command + 20)
                    );
                    break;
            }

            command += size;
        }

        for (int i = firstExport; i < firstExport + exportCount && i < symbolCount; i++)
        {
            int nameIndex = BinaryPrimitives.ReadInt32LittleEndian(
                image.AsSpan(symbolOffset + (i * NlistSize))
            );
            exports.Add(CString(image, stringOffset + nameIndex));
        }

        return new MachOFile
        {
            IsSingleArchitecture = true,
            CpuType = cpuType,
            Dependencies = dependencies,
            Exports = exports,
        };
    }

    private static string CString(byte[] image, int offset)
    {
        int end = Array.IndexOf(image, (byte)0, offset);
        return Encoding.UTF8.GetString(image, offset, end - offset);
    }
}

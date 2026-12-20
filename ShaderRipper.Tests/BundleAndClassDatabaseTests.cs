using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Models;
using Xunit;
using ExtraUnityVersion = AssetsTools.NET.Extra.UnityVersion;

namespace ShaderRipper.Tests;

public sealed class BundleAndClassDatabaseTests
{
    [Theory]
    [InlineData(AssetBundleCompressionType.LZ4)]
    [InlineData(AssetBundleCompressionType.LZMA)]
    public async Task LoadBundle_WithEmbeddedTypeTree_Lz4AndLzma_ParsesViaTypeTree(AssetBundleCompressionType compression)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sr_bun_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] shaderBytes = ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject();
            byte[] assetsBytes = BuildUnity53AssetsFile(shaderBytes, includeTypeTree: true);
            byte[] bundleBytes = WrapInUnityFsBundle("CAB-testshader", assetsBytes, compression);

            string bundlePath = Path.Combine(tempDir, $"test_{compression}.bundle");
            await File.WriteAllBytesAsync(bundlePath, bundleBytes);

            var loader = new BundleLoader(classDataTpkPath: string.Empty);
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([bundlePath]);

            LoadedFileReport rep = Assert.Single(reports);
            Assert.True(rep.HasTypeTree);
            if (compression == AssetBundleCompressionType.LZ4)
            {
                Assert.StartsWith("LZ4", rep.BundleCompression, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(compression.ToString(), rep.BundleCompression);
            }
            ParsedShader shader = Assert.Single(rep.Shaders);
            Assert.Equal("TypeTree", shader.ParseMode);
            Assert.Equal(ShaderStatus.Ok, shader.Status);
            Assert.Equal("Custom/HandFixture", shader.Name);
            ShaderProgramVariant variant = Assert.Single(shader.Variants);
            Assert.Equal(GraphicsBackend.Gles, variant.GraphicsApi);
            Assert.Equal(["DIRECTIONAL"], variant.Keywords);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadBundle_WithoutTypeTree_UsesClassDatabaseTpk()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sr_cldb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] shaderBytes = ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject();
            byte[] assetsBytes = BuildUnity53AssetsFile(shaderBytes, includeTypeTree: false);
            byte[] bundleBytes = WrapInUnityFsBundle("CAB-strippedshader", assetsBytes, AssetBundleCompressionType.LZ4);

            string bundlePath = Path.Combine(tempDir, "stripped.bundle");
            await File.WriteAllBytesAsync(bundlePath, bundleBytes);

            string tpkPath = Path.Combine(tempDir, "test_classdata.tpk");
            BuildUnity53ShaderTpk(tpkPath);

            var loader = new BundleLoader(classDataTpkPath: tpkPath);
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([bundlePath]);

            LoadedFileReport rep = Assert.Single(reports);
            Assert.False(rep.HasTypeTree);
            ParsedShader shader = Assert.Single(rep.Shaders);
            Assert.Equal("ClassDatabase", shader.ParseMode);
            Assert.Equal(ShaderStatus.Ok, shader.Status);
            Assert.Equal("Custom/HandFixture", shader.Name);
            ShaderProgramVariant variant = Assert.Single(shader.Variants);
            Assert.Equal(["DIRECTIONAL"], variant.Keywords);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadBundle_WithoutTypeTree_NoTpk_FallsBackToBinary()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sr_binfb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] shaderBytes = ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject();
            byte[] assetsBytes = BuildUnity53AssetsFile(shaderBytes, includeTypeTree: false);
            byte[] bundleBytes = WrapInUnityFsBundle("CAB-strippedbin", assetsBytes, AssetBundleCompressionType.LZ4);

            string bundlePath = Path.Combine(tempDir, "stripped.bundle");
            await File.WriteAllBytesAsync(bundlePath, bundleBytes);

            string missingTpk = Path.Combine(tempDir, "does_not_exist.tpk");
            var loader = new BundleLoader(classDataTpkPath: missingTpk);
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([bundlePath]);

            LoadedFileReport rep = Assert.Single(reports);
            Assert.False(rep.HasTypeTree);
            ParsedShader shader = Assert.Single(rep.Shaders);
            Assert.Equal("BinaryFallback", shader.ParseMode);
            Assert.Equal(ShaderStatus.Ok, shader.Status);
            Assert.Equal("Custom/HandFixture", shader.Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    internal static byte[] BuildUnity53AssetsFile(byte[] shaderBytes, bool includeTypeTree)
    {
        var file = new AssetsFile
        {
            Header = new AssetsFileHeader
            {
                MetadataSize = 0,
                FileSize = 0,
                Version = 15,
                DataOffset = 0,
                Endianness = false
            },
            Metadata = new AssetsFileMetadata
            {
                UnityVersion = "5.3.1f1",
                TargetPlatform = 13,
                TypeTreeEnabled = includeTypeTree,
                TypeTreeTypes = includeTypeTree ? [CreateUnity53ShaderTypeTreeType()] : new List<TypeTreeType>(),
                AssetInfos =
                [
                    new AssetFileInfo
                    {
                        PathId = 1,
                        TypeIdOrIndex = 48,
                        TypeId = 48,
                        OldTypeId = 48,
                        ScriptTypeIndex = 0xFFFF,
                        Replacer = new ContentReplacerFromBuffer(shaderBytes)
                    }
                ],
                ScriptTypes = new List<AssetPPtr>(),
                Externals = new List<AssetsFileExternal>(),
                RefTypes = new List<TypeTreeType>(),
                UserInformation = string.Empty
            }
        };

        using var outMs = new MemoryStream();
        file.Write(new AssetsFileWriter(outMs), 0);
        return outMs.ToArray();
    }

    private static byte[] WrapInUnityFsBundle(string cabName, byte[] assetsBytes, AssetBundleCompressionType compression)
    {
        var bundle = new AssetBundleFile
        {
            Header = new AssetBundleHeader
            {
                Signature = "UnityFS",
                Version = 6,
                GenerationVersion = "5.x.x",
                EngineVersion = "5.3.1f1",
                FileStreamHeader = new AssetBundleFSHeader
                {
                    Flags = AssetBundleFSHeaderFlags.HasDirectoryInfo
                }
            },
            BlockAndDirInfo = new AssetBundleBlockAndDirInfo
            {
                Hash = Hash128.NewBlankHash(),
                BlockInfos = Array.Empty<AssetBundleBlockInfo>(),
                DirectoryInfos =
                [
                    new AssetBundleDirectoryInfo
                    {
                        Offset = 0,
                        DecompressedSize = assetsBytes.Length,
                        Flags = 4,
                        Name = cabName,
                        Replacer = new ContentReplacerFromBuffer(assetsBytes)
                    }
                ]
            },
            DataIsCompressed = false
        };

        using var rawBundleMs = new MemoryStream();
        bundle.Write(new AssetsFileWriter(rawBundleMs));
        if (compression == AssetBundleCompressionType.None)
        {
            return rawBundleMs.ToArray();
        }

        rawBundleMs.Position = 0;
        var uncompressedBundle = new AssetBundleFile();
        uncompressedBundle.Read(new AssetsFileReader(rawBundleMs));

        using var packedMs = new MemoryStream();
        uncompressedBundle.Pack(new AssetsFileWriter(packedMs), compression);
        return packedMs.ToArray();
    }

    private static TypeTreeType CreateUnity53ShaderTypeTreeType()
    {
        var stringBytes = new List<byte>();
        var nodes = new List<TypeTreeNode>();

        uint AddStr(string s)
        {
            uint offset = (uint)stringBytes.Count;
            stringBytes.AddRange(Encoding.UTF8.GetBytes(s));
            stringBytes.Add(0);
            return offset;
        }

        void AddNode(byte level, string typeName, string fieldName, int byteSize, TypeTreeNodeFlags flags = TypeTreeNodeFlags.None, uint metaFlags = 0)
        {
            nodes.Add(new TypeTreeNode
            {
                Version = 1,
                Level = level,
                TypeFlags = flags,
                TypeStrOffset = AddStr(typeName),
                NameStrOffset = AddStr(fieldName),
                ByteSize = byteSize,
                Index = (uint)nodes.Count,
                MetaFlags = metaFlags
            });
        }

        AddNode(0, "Shader", "Base", -1);
        AddNode(1, "string", "m_Name", -1, TypeTreeNodeFlags.None, 0x4000);
        AddNode(2, "Array", "Array", -1, TypeTreeNodeFlags.Array, 0x4000);
        AddNode(3, "int", "size", 4);
        AddNode(3, "char", "data", 1);
        AddNode(1, "string", "m_Script", -1, TypeTreeNodeFlags.None, 0x4000);
        AddNode(2, "Array", "Array", -1, TypeTreeNodeFlags.Array, 0x4000);
        AddNode(3, "int", "size", 4);
        AddNode(3, "char", "data", 1);
        AddNode(1, "string", "m_PathName", -1, TypeTreeNodeFlags.None, 0x4000);
        AddNode(2, "Array", "Array", -1, TypeTreeNodeFlags.Array, 0x4000);
        AddNode(3, "int", "size", 4);
        AddNode(3, "char", "data", 1);
        AddNode(1, "unsigned int", "decompressedSize", 4);
        AddNode(1, "TypelessData", "m_SubProgramBlob", -1, TypeTreeNodeFlags.Array, 0x4000);
        AddNode(2, "int", "size", 4);
        AddNode(2, "UInt8", "data", 1);
        AddNode(1, "vector", "m_Dependencies", -1);
        AddNode(2, "Array", "Array", -1, TypeTreeNodeFlags.Array);
        AddNode(3, "int", "size", 4);
        AddNode(3, "PPtr<Shader>", "data", 12);
        AddNode(4, "int", "m_FileID", 4);
        AddNode(4, "SInt64", "m_PathID", 8);
        AddNode(1, "bool", "m_ShaderIsBaked", 1, TypeTreeNodeFlags.None, 0x4000);

        return new TypeTreeType
        {
            TypeId = 48,
            IsStrippedType = false,
            ScriptTypeIndex = 0xFFFF,
            ScriptIdHash = Hash128.NewBlankHash(),
            TypeHash = Hash128.NewBlankHash(),
            ExtTypeHash = Hash128.NewBlankHash(),
            TypeBlobIsDefinition = true,
            TypeBlob = new TypeTreeBlob
            {
                Nodes = nodes,
                StringBufferBytes = stringBytes.ToArray()
            },
            IsRefType = false,
            TypeDependencies = Array.Empty<int>()
        };
    }

    private static void BuildUnity53ShaderTpk(string outPath)
    {
        var strTable = new ClassDatabaseStringTable { Strings = new List<string>() };
        var nodes = new List<ClassPackageTypeNode>();

        ushort AddNode(string typeName, string fieldName, int byteSize, byte typeFlags, uint metaFlag, params ushort[] subNodes)
        {
            ushort idx = (ushort)nodes.Count;
            nodes.Add(new ClassPackageTypeNode
            {
                TypeName = strTable.AddString(typeName),
                FieldName = strTable.AddString(fieldName),
                ByteSize = byteSize,
                Version = 1,
                TypeFlags = typeFlags,
                MetaFlag = metaFlag,
                SubNodes = subNodes
            });
            return idx;
        }

        ushort AddStringNode(string fieldName)
        {
            ushort size = AddNode("int", "size", 4, 0, 0);
            ushort data = AddNode("char", "data", 1, 0, 0);
            ushort arr = AddNode("Array", "Array", -1, (byte)TypeTreeNodeFlags.Array, 0x4000, size, data);
            return AddNode("string", fieldName, -1, 0, 0x4000, arr);
        }

        ushort nName = AddStringNode("m_Name");
        ushort nScript = AddStringNode("m_Script");
        ushort nPath = AddStringNode("m_PathName");
        ushort nDecomp = AddNode("unsigned int", "decompressedSize", 4, 0, 0);

        ushort nBlobSize = AddNode("int", "size", 4, 0, 0);
        ushort nBlobData = AddNode("UInt8", "data", 1, 0, 0);
        ushort nBlob = AddNode("TypelessData", "m_SubProgramBlob", -1, (byte)TypeTreeNodeFlags.Array, 0x4000, nBlobSize, nBlobData);

        ushort nDepFile = AddNode("int", "m_FileID", 4, 0, 0);
        ushort nDepPath = AddNode("SInt64", "m_PathID", 8, 0, 0);
        ushort nDepData = AddNode("PPtr<Shader>", "data", 12, 0, 0, nDepFile, nDepPath);
        ushort nDepSize = AddNode("int", "size", 4, 0, 0);
        ushort nDepArr = AddNode("Array", "Array", -1, (byte)TypeTreeNodeFlags.Array, 0, nDepSize, nDepData);
        ushort nDepVec = AddNode("vector", "m_Dependencies", -1, 0, 0, nDepArr);

        ushort nBaked = AddNode("bool", "m_ShaderIsBaked", 1, 0, 0x4000);
        ushort rootNode = AddNode("Shader", "Base", -1, 0, 0, nName, nScript, nPath, nDecomp, nBlob, nDepVec, nBaked);

        var ver53 = new ExtraUnityVersion("5.3.1f1");
        var tpkType = new ClassPackageType
        {
            ClassId = 48,
            Name = strTable.AddString("Shader"),
            BaseName = strTable.AddString("NamedObject"),
            Flags = ClassFileTypeFlags.HasReleaseRootNode,
            EditorRootNode = ushort.MaxValue,
            ReleaseRootNode = rootNode
        };

        var pkg = new ClassPackageFile
        {
            Header = new ClassPackageHeader
            {
                Magic = "TPK*",
                FileVersion = 2,
                CompressionType = ClassFileCompressionType.Lz4,
                DataType = 0
            },
            TpkTypeTree = new ClassPackageTypeTree
            {
                CreationTime = DateTime.UtcNow,
                Versions = [ver53],
                ClassInformation =
                [
                    new ClassPackageClassInfo
                    {
                        ClassId = 48,
                        Classes = [new KeyValuePair<ExtraUnityVersion, ClassPackageType>(ver53, tpkType)]
                    }
                ],
                CommonString = new ClassPackageCommonString
                {
                    VersionInformation = new List<KeyValuePair<ExtraUnityVersion, ClassPackageCommonStringEntry[]>>()
                },
                Nodes = nodes,
                StringTable = strTable
            }
        };

        pkg.Write(outPath, ClassFileCompressionType.Lz4);
    }
}

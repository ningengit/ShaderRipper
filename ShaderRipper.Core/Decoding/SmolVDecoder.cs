using System.Buffers.Binary;

namespace ShaderRipper.Core.Decoding;

/// <summary>
/// Pure C# SMOL-V to SPIR-V decoder implemented from the public SMOL-V specification
/// (aras-p/smol-v, MIT / Public Domain).
/// </summary>
public static class SmolVDecoder
{
    public const uint SpirvMagic = 0x07230203u;
    public const uint SmolVMagic = 0x534D4F4Cu; // 'S','M','O','L' as little-endian uint32 ("LOMS" bytes)
    public const int MaxSupportedEncodingVersion = 1;
    private const uint MaxDecodedBytes = 64 * 1024 * 1024;

    private const int SpvOpNop = 0;
    private const int SpvOpUndef = 1;
    private const int SpvOpSourceContinued = 2;
    private const int SpvOpSource = 3;
    private const int SpvOpSourceExtension = 4;
    private const int SpvOpString = 7;
    private const int SpvOpLine = 8;
    private const int SpvOpExtension = 10;
    private const int SpvOpExtInstImport = 11;
    private const int SpvOpVectorShuffleCompact = 13;
    private const int SpvOpMemoryModel = 14;
    private const int SpvOpEntryPoint = 15;
    private const int SpvOpVariable = 59;
    private const int SpvOpLoad = 61;
    private const int SpvOpStore = 62;
    private const int SpvOpAccessChain = 65;
    private const int SpvOpDecorate = 71;
    private const int SpvOpMemberDecorate = 72;
    private const int SpvOpVectorShuffle = 79;
    private const int SpvOpFNegate = 127;
    private const int SpvOpFAdd = 129;
    private const int SpvOpFMul = 133;
    private const int SpvOpTypePointer = 32;
    private const int SpvOpControlBarrier = 224;
    private const int SpvOpMemoryBarrier = 225;
    private const int SpvOpLoopMerge = 246;
    private const int SpvOpSelectionMerge = 247;
    private const int SpvOpLabel = 248;
    private const int SpvOpBranch = 249;
    private const int SpvOpBranchConditional = 250;
    private const int SpvOpMemoryNamedBarrier = 329;
    private const int SpvOpModuleProcessed = 330;
    private const int SpvOpGroupNonUniformQuadSwap = 366;

    private readonly record struct OpData(byte HasResult, byte HasType, byte DeltaFromResult, byte VarRest);

    // 367 entries covering SPIR-V opcodes 0..366 per SMOL-V encoding version 0 and 1.
    private static readonly OpData[] SpirvOpTable =
    [
        new(0, 0, 0, 0), // 0 Nop
        new(1, 1, 0, 0), // 1 Undef
        new(0, 0, 0, 0), // 2 SourceContinued
        new(0, 0, 0, 1), // 3 Source
        new(0, 0, 0, 0), // 4 SourceExtension
        new(0, 0, 0, 0), // 5 Name
        new(0, 0, 0, 0), // 6 MemberName
        new(0, 0, 0, 0), // 7 String
        new(0, 0, 0, 1), // 8 Line
        new(1, 1, 0, 0), // 9 #9
        new(0, 0, 0, 0), // 10 Extension
        new(1, 0, 0, 0), // 11 ExtInstImport
        new(1, 1, 0, 1), // 12 ExtInst
        new(1, 1, 2, 1), // 13 VectorShuffleCompact
        new(0, 0, 0, 1), // 14 MemoryModel
        new(0, 0, 0, 1), // 15 EntryPoint
        new(0, 0, 0, 1), // 16 ExecutionMode
        new(0, 0, 0, 1), // 17 Capability
        new(1, 1, 0, 0), // 18 #18
        new(1, 0, 0, 1), // 19 TypeVoid
        new(1, 0, 0, 1), // 20 TypeBool
        new(1, 0, 0, 1), // 21 TypeInt
        new(1, 0, 0, 1), // 22 TypeFloat
        new(1, 0, 0, 1), // 23 TypeVector
        new(1, 0, 0, 1), // 24 TypeMatrix
        new(1, 0, 0, 1), // 25 TypeImage
        new(1, 0, 0, 1), // 26 TypeSampler
        new(1, 0, 0, 1), // 27 TypeSampledImage
        new(1, 0, 0, 1), // 28 TypeArray
        new(1, 0, 0, 1), // 29 TypeRuntimeArray
        new(1, 0, 0, 1), // 30 TypeStruct
        new(1, 0, 0, 1), // 31 TypeOpaque
        new(1, 0, 0, 1), // 32 TypePointer
        new(1, 0, 0, 1), // 33 TypeFunction
        new(1, 0, 0, 1), // 34 TypeEvent
        new(1, 0, 0, 1), // 35 TypeDeviceEvent
        new(1, 0, 0, 1), // 36 TypeReserveId
        new(1, 0, 0, 1), // 37 TypeQueue
        new(1, 0, 0, 1), // 38 TypePipe
        new(0, 0, 0, 1), // 39 TypeForwardPointer
        new(1, 1, 0, 0), // 40 #40
        new(1, 1, 0, 0), // 41 ConstantTrue
        new(1, 1, 0, 0), // 42 ConstantFalse
        new(1, 1, 0, 0), // 43 Constant
        new(1, 1, 9, 0), // 44 ConstantComposite
        new(1, 1, 0, 1), // 45 ConstantSampler
        new(1, 1, 0, 0), // 46 ConstantNull
        new(1, 1, 0, 0), // 47 #47
        new(1, 1, 0, 0), // 48 SpecConstantTrue
        new(1, 1, 0, 0), // 49 SpecConstantFalse
        new(1, 1, 0, 0), // 50 SpecConstant
        new(1, 1, 9, 0), // 51 SpecConstantComposite
        new(1, 1, 0, 0), // 52 SpecConstantOp
        new(1, 1, 0, 0), // 53 #53
        new(1, 1, 0, 1), // 54 Function
        new(1, 1, 0, 0), // 55 FunctionParameter
        new(0, 0, 0, 0), // 56 FunctionEnd
        new(1, 1, 9, 0), // 57 FunctionCall
        new(1, 1, 0, 0), // 58 #58
        new(1, 1, 0, 1), // 59 Variable
        new(1, 1, 0, 0), // 60 ImageTexelPointer
        new(1, 1, 1, 1), // 61 Load
        new(0, 0, 2, 1), // 62 Store
        new(0, 0, 0, 0), // 63 CopyMemory
        new(0, 0, 0, 0), // 64 CopyMemorySized
        new(1, 1, 0, 1), // 65 AccessChain
        new(1, 1, 0, 0), // 66 InBoundsAccessChain
        new(1, 1, 0, 0), // 67 PtrAccessChain
        new(1, 1, 0, 0), // 68 ArrayLength
        new(1, 1, 0, 0), // 69 GenericPtrMemSemantics
        new(1, 1, 0, 0), // 70 InBoundsPtrAccessChain
        new(0, 0, 0, 1), // 71 Decorate
        new(0, 0, 0, 1), // 72 MemberDecorate
        new(1, 0, 0, 0), // 73 DecorationGroup
        new(0, 0, 0, 0), // 74 GroupDecorate
        new(0, 0, 0, 0), // 75 GroupMemberDecorate
        new(1, 1, 0, 0), // 76 #76
        new(1, 1, 1, 1), // 77 VectorExtractDynamic
        new(1, 1, 2, 1), // 78 VectorInsertDynamic
        new(1, 1, 2, 1), // 79 VectorShuffle
        new(1, 1, 9, 0), // 80 CompositeConstruct
        new(1, 1, 1, 1), // 81 CompositeExtract
        new(1, 1, 2, 1), // 82 CompositeInsert
        new(1, 1, 1, 0), // 83 CopyObject
        new(1, 1, 0, 0), // 84 Transpose
        new(1, 1, 0, 0), // 85 #85
        new(1, 1, 0, 0), // 86 SampledImage
        new(1, 1, 2, 1), // 87 ImageSampleImplicitLod
        new(1, 1, 2, 1), // 88 ImageSampleExplicitLod
        new(1, 1, 3, 1), // 89 ImageSampleDrefImplicitLod
        new(1, 1, 3, 1), // 90 ImageSampleDrefExplicitLod
        new(1, 1, 2, 1), // 91 ImageSampleProjImplicitLod
        new(1, 1, 2, 1), // 92 ImageSampleProjExplicitLod
        new(1, 1, 3, 1), // 93 ImageSampleProjDrefImplicitLod
        new(1, 1, 3, 1), // 94 ImageSampleProjDrefExplicitLod
        new(1, 1, 2, 1), // 95 ImageFetch
        new(1, 1, 3, 1), // 96 ImageGather
        new(1, 1, 3, 1), // 97 ImageDrefGather
        new(1, 1, 2, 1), // 98 ImageRead
        new(0, 0, 3, 1), // 99 ImageWrite
        new(1, 1, 1, 0), // 100 Image
        new(1, 1, 1, 0), // 101 ImageQueryFormat
        new(1, 1, 1, 0), // 102 ImageQueryOrder
        new(1, 1, 2, 0), // 103 ImageQuerySizeLod
        new(1, 1, 1, 0), // 104 ImageQuerySize
        new(1, 1, 2, 0), // 105 ImageQueryLod
        new(1, 1, 1, 0), // 106 ImageQueryLevels
        new(1, 1, 1, 0), // 107 ImageQuerySamples
        new(1, 1, 0, 0), // 108 #108
        new(1, 1, 1, 0), // 109 ConvertFToU
        new(1, 1, 1, 0), // 110 ConvertFToS
        new(1, 1, 1, 0), // 111 ConvertSToF
        new(1, 1, 1, 0), // 112 ConvertUToF
        new(1, 1, 1, 0), // 113 UConvert
        new(1, 1, 1, 0), // 114 SConvert
        new(1, 1, 1, 0), // 115 FConvert
        new(1, 1, 1, 0), // 116 QuantizeToF16
        new(1, 1, 1, 0), // 117 ConvertPtrToU
        new(1, 1, 1, 0), // 118 SatConvertSToU
        new(1, 1, 1, 0), // 119 SatConvertUToS
        new(1, 1, 1, 0), // 120 ConvertUToPtr
        new(1, 1, 1, 0), // 121 PtrCastToGeneric
        new(1, 1, 1, 0), // 122 GenericCastToPtr
        new(1, 1, 1, 1), // 123 GenericCastToPtrExplicit
        new(1, 1, 1, 0), // 124 Bitcast
        new(1, 1, 0, 0), // 125 #125
        new(1, 1, 1, 0), // 126 SNegate
        new(1, 1, 1, 0), // 127 FNegate
        new(1, 1, 2, 0), // 128 IAdd
        new(1, 1, 2, 0), // 129 FAdd
        new(1, 1, 2, 0), // 130 ISub
        new(1, 1, 2, 0), // 131 FSub
        new(1, 1, 2, 0), // 132 IMul
        new(1, 1, 2, 0), // 133 FMul
        new(1, 1, 2, 0), // 134 UDiv
        new(1, 1, 2, 0), // 135 SDiv
        new(1, 1, 2, 0), // 136 FDiv
        new(1, 1, 2, 0), // 137 UMod
        new(1, 1, 2, 0), // 138 SRem
        new(1, 1, 2, 0), // 139 SMod
        new(1, 1, 2, 0), // 140 FRem
        new(1, 1, 2, 0), // 141 FMod
        new(1, 1, 2, 0), // 142 VectorTimesScalar
        new(1, 1, 2, 0), // 143 MatrixTimesScalar
        new(1, 1, 2, 0), // 144 VectorTimesMatrix
        new(1, 1, 2, 0), // 145 MatrixTimesVector
        new(1, 1, 2, 0), // 146 MatrixTimesMatrix
        new(1, 1, 2, 0), // 147 OuterProduct
        new(1, 1, 2, 0), // 148 Dot
        new(1, 1, 2, 0), // 149 IAddCarry
        new(1, 1, 2, 0), // 150 ISubBorrow
        new(1, 1, 2, 0), // 151 UMulExtended
        new(1, 1, 2, 0), // 152 SMulExtended
        new(1, 1, 0, 0), // 153 #153
        new(1, 1, 1, 0), // 154 Any
        new(1, 1, 1, 0), // 155 All
        new(1, 1, 1, 0), // 156 IsNan
        new(1, 1, 1, 0), // 157 IsInf
        new(1, 1, 1, 0), // 158 IsFinite
        new(1, 1, 1, 0), // 159 IsNormal
        new(1, 1, 1, 0), // 160 SignBitSet
        new(1, 1, 2, 0), // 161 LessOrGreater
        new(1, 1, 2, 0), // 162 Ordered
        new(1, 1, 2, 0), // 163 Unordered
        new(1, 1, 2, 0), // 164 LogicalEqual
        new(1, 1, 2, 0), // 165 LogicalNotEqual
        new(1, 1, 2, 0), // 166 LogicalOr
        new(1, 1, 2, 0), // 167 LogicalAnd
        new(1, 1, 1, 0), // 168 LogicalNot
        new(1, 1, 3, 0), // 169 Select
        new(1, 1, 2, 0), // 170 IEqual
        new(1, 1, 2, 0), // 171 INotEqual
        new(1, 1, 2, 0), // 172 UGreaterThan
        new(1, 1, 2, 0), // 173 SGreaterThan
        new(1, 1, 2, 0), // 174 UGreaterThanEqual
        new(1, 1, 2, 0), // 175 SGreaterThanEqual
        new(1, 1, 2, 0), // 176 ULessThan
        new(1, 1, 2, 0), // 177 SLessThan
        new(1, 1, 2, 0), // 178 ULessThanEqual
        new(1, 1, 2, 0), // 179 SLessThanEqual
        new(1, 1, 2, 0), // 180 FOrdEqual
        new(1, 1, 2, 0), // 181 FUnordEqual
        new(1, 1, 2, 0), // 182 FOrdNotEqual
        new(1, 1, 2, 0), // 183 FUnordNotEqual
        new(1, 1, 2, 0), // 184 FOrdLessThan
        new(1, 1, 2, 0), // 185 FUnordLessThan
        new(1, 1, 2, 0), // 186 FOrdGreaterThan
        new(1, 1, 2, 0), // 187 FUnordGreaterThan
        new(1, 1, 2, 0), // 188 FOrdLessThanEqual
        new(1, 1, 2, 0), // 189 FUnordLessThanEqual
        new(1, 1, 2, 0), // 190 FOrdGreaterThanEqual
        new(1, 1, 2, 0), // 191 FUnordGreaterThanEqual
        new(1, 1, 0, 0), // 192 #192
        new(1, 1, 0, 0), // 193 #193
        new(1, 1, 2, 0), // 194 ShiftRightLogical
        new(1, 1, 2, 0), // 195 ShiftRightArithmetic
        new(1, 1, 2, 0), // 196 ShiftLeftLogical
        new(1, 1, 2, 0), // 197 BitwiseOr
        new(1, 1, 2, 0), // 198 BitwiseXor
        new(1, 1, 2, 0), // 199 BitwiseAnd
        new(1, 1, 1, 0), // 200 Not
        new(1, 1, 4, 0), // 201 BitFieldInsert
        new(1, 1, 3, 0), // 202 BitFieldSExtract
        new(1, 1, 3, 0), // 203 BitFieldUExtract
        new(1, 1, 1, 0), // 204 BitReverse
        new(1, 1, 1, 0), // 205 BitCount
        new(1, 1, 0, 0), // 206 #206
        new(1, 1, 0, 0), // 207 DPdx
        new(1, 1, 0, 0), // 208 DPdy
        new(1, 1, 0, 0), // 209 Fwidth
        new(1, 1, 0, 0), // 210 DPdxFine
        new(1, 1, 0, 0), // 211 DPdyFine
        new(1, 1, 0, 0), // 212 FwidthFine
        new(1, 1, 0, 0), // 213 DPdxCoarse
        new(1, 1, 0, 0), // 214 DPdyCoarse
        new(1, 1, 0, 0), // 215 FwidthCoarse
        new(1, 1, 0, 0), // 216 #216
        new(1, 1, 0, 0), // 217 #217
        new(0, 0, 0, 0), // 218 EmitVertex
        new(0, 0, 0, 0), // 219 EndPrimitive
        new(0, 0, 0, 0), // 220 EmitStreamVertex
        new(0, 0, 0, 0), // 221 EndStreamPrimitive
        new(1, 1, 0, 0), // 222 #222
        new(1, 1, 0, 0), // 223 #223
        new(0, 0, 3, 0), // 224 ControlBarrier
        new(0, 0, 2, 0), // 225 MemoryBarrier
        new(1, 1, 0, 0), // 226 #226
        new(1, 1, 0, 0), // 227 AtomicLoad
        new(0, 0, 0, 0), // 228 AtomicStore
        new(1, 1, 0, 0), // 229 AtomicExchange
        new(1, 1, 0, 0), // 230 AtomicCompareExchange
        new(1, 1, 0, 0), // 231 AtomicCompareExchangeWeak
        new(1, 1, 0, 0), // 232 AtomicIIncrement
        new(1, 1, 0, 0), // 233 AtomicIDecrement
        new(1, 1, 0, 0), // 234 AtomicIAdd
        new(1, 1, 0, 0), // 235 AtomicISub
        new(1, 1, 0, 0), // 236 AtomicSMin
        new(1, 1, 0, 0), // 237 AtomicUMin
        new(1, 1, 0, 0), // 238 AtomicSMax
        new(1, 1, 0, 0), // 239 AtomicUMax
        new(1, 1, 0, 0), // 240 AtomicAnd
        new(1, 1, 0, 0), // 241 AtomicOr
        new(1, 1, 0, 0), // 242 AtomicXor
        new(1, 1, 0, 0), // 243 #243
        new(1, 1, 0, 0), // 244 #244
        new(1, 1, 0, 0), // 245 Phi
        new(0, 0, 2, 1), // 246 LoopMerge
        new(0, 0, 1, 1), // 247 SelectionMerge
        new(1, 0, 0, 0), // 248 Label
        new(0, 0, 1, 0), // 249 Branch
        new(0, 0, 3, 1), // 250 BranchConditional
        new(0, 0, 0, 0), // 251 Switch
        new(0, 0, 0, 0), // 252 Kill
        new(0, 0, 0, 0), // 253 Return
        new(0, 0, 0, 0), // 254 ReturnValue
        new(0, 0, 0, 0), // 255 Unreachable
        new(0, 0, 0, 0), // 256 LifetimeStart
        new(0, 0, 0, 0), // 257 LifetimeStop
        new(1, 1, 0, 0), // 258 #258
        new(1, 1, 0, 0), // 259 GroupAsyncCopy
        new(0, 0, 0, 0), // 260 GroupWaitEvents
        new(1, 1, 0, 0), // 261 GroupAll
        new(1, 1, 0, 0), // 262 GroupAny
        new(1, 1, 0, 0), // 263 GroupBroadcast
        new(1, 1, 0, 0), // 264 GroupIAdd
        new(1, 1, 0, 0), // 265 GroupFAdd
        new(1, 1, 0, 0), // 266 GroupFMin
        new(1, 1, 0, 0), // 267 GroupUMin
        new(1, 1, 0, 0), // 268 GroupSMin
        new(1, 1, 0, 0), // 269 GroupFMax
        new(1, 1, 0, 0), // 270 GroupUMax
        new(1, 1, 0, 0), // 271 GroupSMax
        new(1, 1, 0, 0), // 272 #272
        new(1, 1, 0, 0), // 273 #273
        new(1, 1, 0, 0), // 274 ReadPipe
        new(1, 1, 0, 0), // 275 WritePipe
        new(1, 1, 0, 0), // 276 ReservedReadPipe
        new(1, 1, 0, 0), // 277 ReservedWritePipe
        new(1, 1, 0, 0), // 278 ReserveReadPipePackets
        new(1, 1, 0, 0), // 279 ReserveWritePipePackets
        new(0, 0, 0, 0), // 280 CommitReadPipe
        new(0, 0, 0, 0), // 281 CommitWritePipe
        new(1, 1, 0, 0), // 282 IsValidReserveId
        new(1, 1, 0, 0), // 283 GetNumPipePackets
        new(1, 1, 0, 0), // 284 GetMaxPipePackets
        new(1, 1, 0, 0), // 285 GroupReserveReadPipePackets
        new(1, 1, 0, 0), // 286 GroupReserveWritePipePackets
        new(0, 0, 0, 0), // 287 GroupCommitReadPipe
        new(0, 0, 0, 0), // 288 GroupCommitWritePipe
        new(1, 1, 0, 0), // 289 #289
        new(1, 1, 0, 0), // 290 #290
        new(1, 1, 0, 0), // 291 EnqueueMarker
        new(1, 1, 0, 0), // 292 EnqueueKernel
        new(1, 1, 0, 0), // 293 GetKernelNDrangeSubGroupCount
        new(1, 1, 0, 0), // 294 GetKernelNDrangeMaxSubGroupSize
        new(1, 1, 0, 0), // 295 GetKernelWorkGroupSize
        new(1, 1, 0, 0), // 296 GetKernelPreferredWorkGroupSizeMultiple
        new(0, 0, 0, 0), // 297 RetainEvent
        new(0, 0, 0, 0), // 298 ReleaseEvent
        new(1, 1, 0, 0), // 299 CreateUserEvent
        new(1, 1, 0, 0), // 300 IsValidEvent
        new(0, 0, 0, 0), // 301 SetUserEventStatus
        new(0, 0, 0, 0), // 302 CaptureEventProfilingInfo
        new(1, 1, 0, 0), // 303 GetDefaultQueue
        new(1, 1, 0, 0), // 304 BuildNDRange
        new(1, 1, 2, 1), // 305 ImageSparseSampleImplicitLod
        new(1, 1, 2, 1), // 306 ImageSparseSampleExplicitLod
        new(1, 1, 3, 1), // 307 ImageSparseSampleDrefImplicitLod
        new(1, 1, 3, 1), // 308 ImageSparseSampleDrefExplicitLod
        new(1, 1, 2, 1), // 309 ImageSparseSampleProjImplicitLod
        new(1, 1, 2, 1), // 310 ImageSparseSampleProjExplicitLod
        new(1, 1, 3, 1), // 311 ImageSparseSampleProjDrefImplicitLod
        new(1, 1, 3, 1), // 312 ImageSparseSampleProjDrefExplicitLod
        new(1, 1, 2, 1), // 313 ImageSparseFetch
        new(1, 1, 3, 1), // 314 ImageSparseGather
        new(1, 1, 3, 1), // 315 ImageSparseDrefGather
        new(1, 1, 1, 0), // 316 ImageSparseTexelsResident
        new(0, 0, 0, 0), // 317 NoLine
        new(1, 1, 0, 0), // 318 AtomicFlagTestAndSet
        new(0, 0, 0, 0), // 319 AtomicFlagClear
        new(1, 1, 0, 0), // 320 ImageSparseRead
        new(1, 1, 0, 0), // 321 SizeOf
        new(1, 1, 0, 0), // 322 TypePipeStorage
        new(1, 1, 0, 0), // 323 ConstantPipeStorage
        new(1, 1, 0, 0), // 324 CreatePipeFromPipeStorage
        new(1, 1, 0, 0), // 325 GetKernelLocalSizeForSubgroupCount
        new(1, 1, 0, 0), // 326 GetKernelMaxNumSubgroups
        new(1, 1, 0, 0), // 327 TypeNamedBarrier
        new(1, 1, 0, 1), // 328 NamedBarrierInitialize
        new(0, 0, 2, 1), // 329 MemoryNamedBarrier
        new(1, 1, 0, 0), // 330 ModuleProcessed
        new(0, 0, 0, 1), // 331 ExecutionModeId
        new(0, 0, 0, 1), // 332 DecorateId
        new(1, 1, 1, 1), // 333 GroupNonUniformElect
        new(1, 1, 1, 1), // 334 GroupNonUniformAll
        new(1, 1, 1, 1), // 335 GroupNonUniformAny
        new(1, 1, 1, 1), // 336 GroupNonUniformAllEqual
        new(1, 1, 1, 1), // 337 GroupNonUniformBroadcast
        new(1, 1, 1, 1), // 338 GroupNonUniformBroadcastFirst
        new(1, 1, 1, 1), // 339 GroupNonUniformBallot
        new(1, 1, 1, 1), // 340 GroupNonUniformInverseBallot
        new(1, 1, 1, 1), // 341 GroupNonUniformBallotBitExtract
        new(1, 1, 1, 1), // 342 GroupNonUniformBallotBitCount
        new(1, 1, 1, 1), // 343 GroupNonUniformBallotFindLSB
        new(1, 1, 1, 1), // 344 GroupNonUniformBallotFindMSB
        new(1, 1, 1, 1), // 345 GroupNonUniformShuffle
        new(1, 1, 1, 1), // 346 GroupNonUniformShuffleXor
        new(1, 1, 1, 1), // 347 GroupNonUniformShuffleUp
        new(1, 1, 1, 1), // 348 GroupNonUniformShuffleDown
        new(1, 1, 1, 1), // 349 GroupNonUniformIAdd
        new(1, 1, 1, 1), // 350 GroupNonUniformFAdd
        new(1, 1, 1, 1), // 351 GroupNonUniformIMul
        new(1, 1, 1, 1), // 352 GroupNonUniformFMul
        new(1, 1, 1, 1), // 353 GroupNonUniformSMin
        new(1, 1, 1, 1), // 354 GroupNonUniformUMin
        new(1, 1, 1, 1), // 355 GroupNonUniformFMin
        new(1, 1, 1, 1), // 356 GroupNonUniformSMax
        new(1, 1, 1, 1), // 357 GroupNonUniformUMax
        new(1, 1, 1, 1), // 358 GroupNonUniformFMax
        new(1, 1, 1, 1), // 359 GroupNonUniformBitwiseAnd
        new(1, 1, 1, 1), // 360 GroupNonUniformBitwiseOr
        new(1, 1, 1, 1), // 361 GroupNonUniformBitwiseXor
        new(1, 1, 1, 1), // 362 GroupNonUniformLogicalAnd
        new(1, 1, 1, 1), // 363 GroupNonUniformLogicalOr
        new(1, 1, 1, 1), // 364 GroupNonUniformLogicalXor
        new(1, 1, 1, 1), // 365 GroupNonUniformQuadBroadcast
        new(1, 1, 1, 1), // 366 GroupNonUniformQuadSwap
    ];

    public static bool TryValidateHeader(
        ReadOnlySpan<byte> smolvData,
        out uint decodedSizeBytes,
        out int smolVersion,
        out uint spirvVersion,
        out string? error)
    {
        decodedSizeBytes = 0;
        smolVersion = 0;
        spirvVersion = 0;

        if (smolvData.Length < 24)
        {
            error = $"SMOL-V payload too short ({smolvData.Length} bytes, minimum 24).";
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(smolvData[..4]);
        if (magic != SmolVMagic)
        {
            error = $"Invalid SMOL-V magic 0x{magic:X8} (expected 0x{SmolVMagic:X8}).";
            return false;
        }

        uint versionWord = BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(4, 4));
        smolVersion = (int)(versionWord >> 24);
        spirvVersion = versionWord & 0x00FFFFFFu;

        if (smolVersion < 0 || smolVersion > MaxSupportedEncodingVersion)
        {
            error = $"Unsupported SMOL-V encoding version {smolVersion} (supported 0..{MaxSupportedEncodingVersion}).";
            return false;
        }

        if (spirvVersion < 0x00010000u || spirvVersion > 0x00010600u)
        {
            error = $"Unsupported SPIR-V version 0x{spirvVersion:X8} in SMOL-V header.";
            return false;
        }

        decodedSizeBytes = BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(20, 4));
        if (decodedSizeBytes < 20 || (decodedSizeBytes & 3u) != 0 || decodedSizeBytes > MaxDecodedBytes)
        {
            error = $"Invalid SMOL-V decoded size {decodedSizeBytes} bytes.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> smolvData,
        out byte[] spirvBytes,
        out string? error,
        bool allowLegacy2016ZeroVersionRetry = true)
    {
        if (allowLegacy2016ZeroVersionRetry &&
            smolvData.Length >= 8 &&
            (BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(4, 4)) >> 24) == 0)
        {
            // Unity 5.6.x - 2019.4.x emit SMOL-V version 0 in the pre-2016-08-31 format
            // (unsigned OpDecorate and OpDeltaFromResult deltas). Try that first and
            // fall back to post-2016-08-31 zigzag v0 only if decoding/bounds fail.
            if (TryDecodeCore(smolvData, use20160831ZeroVersion: true, out spirvBytes, out error, out _))
            {
                return true;
            }

            if (TryDecodeCore(smolvData, use20160831ZeroVersion: false, out spirvBytes, out error, out _))
            {
                return true;
            }

            return false;
        }

        return TryDecodeCore(smolvData, use20160831ZeroVersion: false, out spirvBytes, out error, out _);
    }

    public static bool TryDecodeCore(
        ReadOnlySpan<byte> smolvData,
        bool use20160831ZeroVersion,
        out byte[] spirvBytes,
        out string? error,
        out int smolVersion)
    {
        spirvBytes = Array.Empty<byte>();
        if (!TryValidateHeader(smolvData, out uint decodedSizeBytes, out smolVersion, out uint spirvVersion, out error))
        {
            return false;
        }

        int knownOpsCount = smolVersion == 0
            ? SpvOpModuleProcessed + 1
            : SpvOpGroupNonUniformQuadSwap + 1;

        bool beforeZeroVersion = smolVersion == 0 && use20160831ZeroVersion;

        byte[] output = new byte[decodedSizeBytes];
        int outPos = 0;

        uint generator = BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(8, 4));
        uint bound = BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(12, 4));
        uint schema = BinaryPrimitives.ReadUInt32LittleEndian(smolvData.Slice(16, 4));

        if (!WriteUInt32(output, ref outPos, SpirvMagic) ||
            !WriteUInt32(output, ref outPos, spirvVersion) ||
            !WriteUInt32(output, ref outPos, generator) ||
            !WriteUInt32(output, ref outPos, bound) ||
            !WriteUInt32(output, ref outPos, schema))
        {
            error = "SMOL-V output buffer too small for SPIR-V header.";
            return false;
        }

        int inPos = 24;
        uint prevResult = 0;
        uint prevDecorate = 0;

        while (inPos < smolvData.Length)
        {
            if (!TryReadLengthOp(smolvData, ref inPos, out uint instrLen, out int op))
            {
                error = $"Failed to read instruction length/opcode at input offset {inPos}.";
                return false;
            }

            if (instrLen == 0)
            {
                error = $"Invalid SPIR-V instruction length 0 at input offset {inPos}.";
                return false;
            }

            bool wasSwizzle = op == SpvOpVectorShuffleCompact;
            if (wasSwizzle)
            {
                op = SpvOpVectorShuffle;
            }

            if (!WriteUInt32(output, ref outPos, (instrLen << 16) | (uint)(op & 0xFFFF)))
            {
                error = $"SMOL-V decoded output overflowed expected size {decodedSizeBytes} bytes.";
                return false;
            }

            uint ioffs = 1;

            if (OpHasType(op, knownOpsCount))
            {
                if (!TryReadVarint(smolvData, ref inPos, out uint typeId) ||
                    !WriteUInt32(output, ref outPos, typeId))
                {
                    error = $"Failed decoding TypeId for opcode {op} at offset {inPos}.";
                    return false;
                }
                ioffs++;
            }

            if (OpHasResult(op, knownOpsCount))
            {
                if (!TryReadVarint(smolvData, ref inPos, out uint encodedResult))
                {
                    error = $"Failed decoding ResultId for opcode {op} at offset {inPos}.";
                    return false;
                }

                uint resultId = unchecked(prevResult + (uint)ZigDecode(encodedResult));
                if (bound > 0 && (resultId == 0 || resultId >= bound))
                {
                    error = $"SMOL-V decoded ResultId {resultId} out of bounds [1, {bound}) for opcode {op} at offset {inPos}.";
                    return false;
                }
                if (!WriteUInt32(output, ref outPos, resultId))
                {
                    error = $"SMOL-V decoded output overflowed at ResultId (offset {inPos}).";
                    return false;
                }

                prevResult = resultId;
                ioffs++;
            }

            if (op == SpvOpDecorate || op == SpvOpMemberDecorate)
            {
                if (!TryReadVarint(smolvData, ref inPos, out uint decDelta))
                {
                    error = $"Failed decoding Decorate target ID at offset {inPos}.";
                    return false;
                }

                uint targetId = unchecked(prevDecorate + (beforeZeroVersion ? decDelta : (uint)ZigDecode(decDelta)));
                if (bound > 0 && (targetId == 0 || targetId >= bound))
                {
                    error = $"SMOL-V decoded Decorate target ID {targetId} out of bounds [1, {bound}) at offset {inPos}.";
                    return false;
                }
                if (!WriteUInt32(output, ref outPos, targetId))
                {
                    error = $"SMOL-V decoded output overflowed at Decorate target (offset {inPos}).";
                    return false;
                }

                prevDecorate = targetId;
                ioffs++;
            }

            if (op == SpvOpMemberDecorate && !beforeZeroVersion)
            {
                if (inPos >= smolvData.Length)
                {
                    error = $"Unexpected EOF reading MemberDecorate count at offset {inPos}.";
                    return false;
                }

                int memberCount = smolvData[inPos++];
                uint prevIndex = 0;
                uint prevOffset = 0;

                for (int m = 0; m < memberCount; m++)
                {
                    if (!TryReadVarint(smolvData, ref inPos, out uint memberIndex))
                    {
                        error = $"Unexpected EOF reading MemberDecorate index at offset {inPos}.";
                        return false;
                    }
                    memberIndex = unchecked(memberIndex + prevIndex);
                    prevIndex = memberIndex;

                    if (!TryReadVarint(smolvData, ref inPos, out uint memberDec))
                    {
                        error = $"Unexpected EOF reading MemberDecorate decoration at offset {inPos}.";
                        return false;
                    }

                    int knownExtraOps = DecorationExtraOps((int)memberDec);
                    uint memberLen;
                    if (knownExtraOps == -1)
                    {
                        if (!TryReadVarint(smolvData, ref inPos, out uint extraLen))
                        {
                            error = $"Unexpected EOF reading MemberDecorate length at offset {inPos}.";
                            return false;
                        }
                        memberLen = extraLen + 4;
                    }
                    else
                    {
                        memberLen = (uint)(4 + knownExtraOps);
                    }

                    if (m != 0)
                    {
                        if (!WriteUInt32(output, ref outPos, (memberLen << 16) | (uint)op) ||
                            !WriteUInt32(output, ref outPos, prevDecorate))
                        {
                            error = $"SMOL-V decoded output overflowed inside MemberDecorate (offset {inPos}).";
                            return false;
                        }
                    }

                    if (!WriteUInt32(output, ref outPos, memberIndex) ||
                        !WriteUInt32(output, ref outPos, memberDec))
                    {
                        error = $"SMOL-V decoded output overflowed inside MemberDecorate (offset {inPos}).";
                        return false;
                    }

                    if (memberDec == 35) // Decoration::Offset
                    {
                        if (memberLen != 5)
                        {
                            error = $"Malformed MemberDecorate Offset instruction length {memberLen} (expected 5).";
                            return false;
                        }

                        if (!TryReadVarint(smolvData, ref inPos, out uint offsetVal))
                        {
                            error = $"Unexpected EOF reading MemberDecorate Offset at offset {inPos}.";
                            return false;
                        }

                        offsetVal = unchecked(offsetVal + prevOffset);
                        prevOffset = offsetVal;

                        if (!WriteUInt32(output, ref outPos, offsetVal))
                        {
                            error = $"SMOL-V decoded output overflowed inside MemberDecorate Offset (offset {inPos}).";
                            return false;
                        }
                    }
                    else
                    {
                        for (uint w = 4; w < memberLen; w++)
                        {
                            if (!TryReadVarint(smolvData, ref inPos, out uint extraWord) ||
                                !WriteUInt32(output, ref outPos, extraWord))
                            {
                                error = $"Failed decoding MemberDecorate operand at offset {inPos}.";
                                return false;
                            }
                        }
                    }
                }

                continue;
            }

            int relativeCount = OpDeltaFromResult(op, knownOpsCount);
            bool zigDecodeVals = true;
            if (beforeZeroVersion &&
                op is not (SpvOpControlBarrier or SpvOpMemoryBarrier or SpvOpLoopMerge or SpvOpSelectionMerge or SpvOpBranch or SpvOpBranchConditional or SpvOpMemoryNamedBarrier))
            {
                zigDecodeVals = false;
            }

            for (int r = 0; r < relativeCount && ioffs < instrLen; r++, ioffs++)
            {
                if (!TryReadVarint(smolvData, ref inPos, out uint delta))
                {
                    error = $"Failed reading relative ID for opcode {op} at offset {inPos}.";
                    return false;
                }

                int decodedDelta = zigDecodeVals ? ZigDecode(delta) : unchecked((int)delta);
                uint word = unchecked(prevResult - (uint)decodedDelta);
                if (bound > 0 && (word == 0 || word >= bound))
                {
                    error = $"SMOL-V decoded relative ID {word} out of bounds [1, {bound}) for opcode {op} at offset {inPos}.";
                    return false;
                }
                if (!WriteUInt32(output, ref outPos, word))
                {
                    error = $"SMOL-V decoded output overflowed writing relative ID (offset {inPos}).";
                    return false;
                }
            }

            if (wasSwizzle && instrLen <= 9)
            {
                if (inPos >= smolvData.Length)
                {
                    error = $"Unexpected EOF reading VectorShuffleCompact swizzle at offset {inPos}.";
                    return false;
                }

                uint swizzle = smolvData[inPos++];
                if (instrLen > 5 && !WriteUInt32(output, ref outPos, (swizzle >> 6) & 3u)) { error = "Output overflow in swizzle."; return false; }
                if (instrLen > 6 && !WriteUInt32(output, ref outPos, (swizzle >> 4) & 3u)) { error = "Output overflow in swizzle."; return false; }
                if (instrLen > 7 && !WriteUInt32(output, ref outPos, (swizzle >> 2) & 3u)) { error = "Output overflow in swizzle."; return false; }
                if (instrLen > 8 && !WriteUInt32(output, ref outPos, swizzle & 3u)) { error = "Output overflow in swizzle."; return false; }
            }
            else if (OpVarRest(op, knownOpsCount))
            {
                for (; ioffs < instrLen; ioffs++)
                {
                    if (!TryReadVarint(smolvData, ref inPos, out uint word) ||
                        !WriteUInt32(output, ref outPos, word))
                    {
                        error = $"Failed decoding varint operand for opcode {op} at offset {inPos}.";
                        return false;
                    }
                }
            }
            else
            {
                for (; ioffs < instrLen; ioffs++)
                {
                    if (!TryReadUInt32(smolvData, ref inPos, out uint word) ||
                        !WriteUInt32(output, ref outPos, word))
                    {
                        error = $"Failed reading raw operand for opcode {op} at offset {inPos}.";
                        return false;
                    }
                }
            }
        }

        if (outPos != output.Length)
        {
            error = $"SMOL-V decoded length mismatch: wrote {outPos} of expected {output.Length} bytes.";
            return false;
        }

        spirvBytes = output;
        error = null;
        return true;
    }

    private static bool TryReadLengthOp(ReadOnlySpan<byte> data, ref int pos, out uint len, out int op)
    {
        len = 0;
        op = 0;
        if (!TryReadVarint(data, ref pos, out uint val))
        {
            return false;
        }

        len = ((val >> 20) << 4) | ((val >> 4) & 0xFu);
        op = (int)(((val >> 4) & 0xFFF0u) | (val & 0xFu));

        op = RemapOp(op);
        len = DecodeLen(op, len);
        return true;
    }

    private static int RemapOp(int op) => op switch
    {
        SpvOpDecorate => SpvOpNop,
        SpvOpNop => SpvOpDecorate,
        SpvOpLoad => SpvOpUndef,
        SpvOpUndef => SpvOpLoad,
        SpvOpStore => SpvOpSourceContinued,
        SpvOpSourceContinued => SpvOpStore,
        SpvOpAccessChain => SpvOpSource,
        SpvOpSource => SpvOpAccessChain,
        SpvOpVectorShuffle => SpvOpSourceExtension,
        SpvOpSourceExtension => SpvOpVectorShuffle,
        SpvOpMemberDecorate => SpvOpString,
        SpvOpString => SpvOpMemberDecorate,
        SpvOpLabel => SpvOpLine,
        SpvOpLine => SpvOpLabel,
        SpvOpVariable => 9,
        9 => SpvOpVariable,
        SpvOpFMul => SpvOpExtension,
        SpvOpExtension => SpvOpFMul,
        SpvOpFAdd => SpvOpExtInstImport,
        SpvOpExtInstImport => SpvOpFAdd,
        SpvOpTypePointer => SpvOpMemoryModel,
        SpvOpMemoryModel => SpvOpTypePointer,
        SpvOpFNegate => SpvOpEntryPoint,
        SpvOpEntryPoint => SpvOpFNegate,
        _ => op
    };

    private static uint DecodeLen(int op, uint len)
    {
        len++;
        if (op == SpvOpVectorShuffle || op == SpvOpVectorShuffleCompact) len += 4;
        if (op == SpvOpDecorate) len += 2;
        if (op == SpvOpLoad) len += 3;
        if (op == SpvOpAccessChain) len += 3;
        return len;
    }

    private static bool OpHasResult(int op, int knownOpsCount) =>
        op >= 0 && op < knownOpsCount && SpirvOpTable[op].HasResult != 0;

    private static bool OpHasType(int op, int knownOpsCount) =>
        op >= 0 && op < knownOpsCount && SpirvOpTable[op].HasType != 0;

    private static int OpDeltaFromResult(int op, int knownOpsCount) =>
        op >= 0 && op < knownOpsCount ? SpirvOpTable[op].DeltaFromResult : 0;

    private static bool OpVarRest(int op, int knownOpsCount) =>
        op >= 0 && op < knownOpsCount && SpirvOpTable[op].VarRest != 0;

    private static int DecorationExtraOps(int dec)
    {
        if (dec == 0 || (dec >= 2 && dec <= 5))
        {
            return 0;
        }

        if (dec >= 29 && dec <= 37)
        {
            return 1;
        }

        return -1;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        uint v = 0;
        int shift = 0;
        while (pos < data.Length && shift < 35)
        {
            byte b = data[pos++];
            v |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                value = v;
                return true;
            }
            shift += 7;
        }

        value = 0;
        return false;
    }

    private static int ZigDecode(uint u) =>
        (u & 1u) != 0 ? unchecked((int)(u >> 1) ^ ~0) : (int)(u >> 1);

    private static bool TryReadUInt32(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        if (pos + 4 > data.Length)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        return true;
    }

    private static bool WriteUInt32(byte[] output, ref int pos, uint value)
    {
        if (pos + 4 > output.Length)
        {
            return false;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(pos, 4), value);
        pos += 4;
        return true;
    }
}

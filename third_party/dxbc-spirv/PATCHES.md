# dxbc-spirv Patches

See `../../patches/dxbc-spirv-logical.patch` for the exact diff against unmodified `dxbc-spirv-main.zip`.

Summary of changes:
1. `spirv/spirv_builder.h` & `spirv/spirv_builder.cpp`:
   - Added `SpirvBuilder::Options::logicalAddressing` and `usesPhysicalPointers()`.
   - Scans the IR module for `ir::OpCode::ePointer`, `eMemoryLoad`, `eMemoryStore`, and `eMemoryAtomic`.
   - When `logicalAddressing` is true and no physical pointers are used, emits `OpCapability Shader` and `OpMemoryModel Logical GLSL450` instead of `PhysicalStorageBuffer64 Vulkan` (omitting `CapabilityPhysicalStorageBufferAddresses`, `CapabilityVulkanMemoryModel`, and their `OpExtension` lines).
   - Filters VulkanMemoryModel-only operands (`MemoryAccessNonPrivatePointerMask`, `MakePointerAvailableMask`, `MakePointerVisibleMask`, `ImageOperandsNonPrivateTexelMask`, `ImageOperandsVolatileTexelMask`, `ImageOperandsMakeTexelAvailableMask`, `ImageOperandsMakeTexelVisibleMask`, `MemorySemanticsMakeAvailableMask`, `MemorySemanticsMakeVisibleMask`, `MemorySemanticsOutputMemoryMask`) and maps `spv::ScopeQueueFamily` to `spv::ScopeDevice`.
   - Uses `spv::*` enum constants from `spirv.hpp` (no magic numbers).
2. `tools/dxbc_compiler.cpp`:
   - Added `--logical` CLI flag enabling `logicalAddressing`.
   - Refuses modules that require physical storage buffer pointers with stderr `UNSUPPORTED_PHYSICAL_POINTERS` and non-zero exit code.
   - Added `D3dRegisterResourceMapping` (set 0=CBV, 1=SRV, 2=Sampler, 3=UAV, 4=UavCounter, 5=InputTarget; binding=`regIndex`) so `spirv-cross --hlsl --shader-model 50` emits exact D3D `register(b#/t#/s#/u#)` slots.
   - Propagates `writeSpirvBinary` return value to process exit code.

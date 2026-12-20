cmake_minimum_required(VERSION 3.16)
project(dxbc_spirv_tools LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Static CRT (/MT) on MSVC so dxbc_compiler.exe / dxbc_disasm.exe depend only on KERNEL32.dll.
if(MSVC)
    cmake_policy(SET CMP0091 NEW)
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")
endif()

set(DXBC_SPV_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party/dxbc-spirv")

if(NOT EXISTS "${DXBC_SPV_ROOT}/tools/dxbc_compiler.cpp")
    message(FATAL_ERROR "Vendored dxbc-spirv sources not found at '${DXBC_SPV_ROOT}'.")
endif()

# Exact source list matching third_party/dxbc-spirv/meson.build.
set(DXBC_SPV_SOURCES
    "${DXBC_SPV_ROOT}/sm3/sm3_types.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_parser.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_disasm.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_converter.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_io_map.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_registers.cpp"
    "${DXBC_SPV_ROOT}/sm3/sm3_resources.cpp"

    "${DXBC_SPV_ROOT}/dxbc/dxbc_api.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_container.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_converter.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_disasm.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_interface.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_io_map.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_parser.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_registers.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_resources.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_signature.cpp"
    "${DXBC_SPV_ROOT}/dxbc/dxbc_types.cpp"

    "${DXBC_SPV_ROOT}/spirv/spirv_builder.cpp"
    "${DXBC_SPV_ROOT}/spirv/spirv_mapping.cpp"

    "${DXBC_SPV_ROOT}/ir/ir.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_builder.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_disasm.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_divergence.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_dominance.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_legalize.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_serialize.cpp"
    "${DXBC_SPV_ROOT}/ir/ir_utils.cpp"

    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_arithmetic.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_buffer_indexing.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_buffer_kind.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_cfg_cleanup.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_cfg_convert.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_conditions.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_cse.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_derivative.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_descriptor_indexing.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_eval.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_function.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_lower_consume.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_lower_io.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_lower_min16.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_propagate_resource_types.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_propagate_types.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_remove_unused.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_scalarize.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_scratch.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_ssa.cpp"
    "${DXBC_SPV_ROOT}/ir/passes/ir_pass_sync.cpp"

    "${DXBC_SPV_ROOT}/util/util_float16.cpp"
    "${DXBC_SPV_ROOT}/util/util_log.cpp"
    "${DXBC_SPV_ROOT}/util/util_md5.cpp"
    "${DXBC_SPV_ROOT}/util/util_swizzle.cpp"
)

add_library(dxbc_spv STATIC ${DXBC_SPV_SOURCES})
target_include_directories(dxbc_spv PUBLIC "${DXBC_SPV_ROOT}")
target_compile_definitions(dxbc_spv PUBLIC
    DXBC_SPV_ENABLE_SM3
    DXBC_SPV_ENABLE_SM5
    DXBC_SPV_ENABLE_SPIRV
)

if(MSVC)
    target_compile_options(dxbc_spv PRIVATE /O2 /W2 /EHsc /GR-)
else()
    target_compile_options(dxbc_spv PRIVATE -O2 -fno-exceptions -fno-rtti)
endif()

add_executable(dxbc_compiler "${DXBC_SPV_ROOT}/tools/dxbc_compiler.cpp")
target_link_libraries(dxbc_compiler PRIVATE dxbc_spv)

add_executable(dxbc_disasm "${DXBC_SPV_ROOT}/tools/dxbc_disasm.cpp")
target_link_libraries(dxbc_disasm PRIVATE dxbc_spv)

if(MSVC)
    target_compile_options(dxbc_compiler PRIVATE /O2 /W2 /EHsc /GR-)
    target_compile_options(dxbc_disasm PRIVATE /O2 /W2 /EHsc /GR-)
elseif(UNIX AND NOT APPLE)
    include(CheckCXXCompilerFlag)
    target_compile_options(dxbc_compiler PRIVATE -O2 -fno-exceptions -fno-rtti)
    target_compile_options(dxbc_disasm PRIVATE -O2 -fno-exceptions -fno-rtti)
    # Link libstdc++/libgcc statically on Linux where supported for better distro portability.
    if(CMAKE_CXX_COMPILER_ID STREQUAL "GNU")
        target_link_options(dxbc_compiler PRIVATE -static-libstdc++ -static-libgcc)
        target_link_options(dxbc_disasm PRIVATE -static-libstdc++ -static-libgcc)
    endif()
elseif(APPLE)
    target_compile_options(dxbc_compiler PRIVATE -O2 -fno-exceptions -fno-rtti)
    target_compile_options(dxbc_disasm PRIVATE -O2 -fno-exceptions -fno-rtti)
endif()

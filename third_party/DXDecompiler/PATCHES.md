# DXDecompiler Patches

1. **Thread-safety fix in `src/DXDecompiler/Chunks/EnumExtensions.cs` (Stage 5b):**
   Replaced the outer two non-thread-safe `Dictionary` caches in `AttributeValues` with `ConcurrentDictionary` (`GetOrAdd`) so concurrent `BytecodeContainer.Parse` calls (in `ShaderConversionService` and parallel xUnit tests) do not throw `InvalidOperationException` due to concurrent dictionary mutation.

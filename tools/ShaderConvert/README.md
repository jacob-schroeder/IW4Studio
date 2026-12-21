# ShaderConvert

ShaderConvert is a .NET 11 class library that converts compiled Direct3D 9 vertex and pixel shaders (SM1–SM3) into native PS3 RSX Cg program blobs. MapConverter uses it for extracted IW3 PC shaders.

## Convert a compiled shader

Pass the bytecode filename for diagnostics and the converted shader's program name.

```csharp
using ShaderConvert;

string path = "shader_bin/vs_sm3_0/example.cso";
ShaderCompilation result = ShaderConverter.ConvertBytecode(File.ReadAllBytes(path), path);
File.WriteAllBytes("example.vert.cg", result.Program);
```

The stage and shader model come from the bytecode. `ShaderConversionOptions.TechniquePath` and zero-based `PassIndex` select original IW3 material assignments from an extracted `.tech` file. Without a technique, known engine bindings are inferred by name. The `SignedNormalInputMask` and `DecodedTexCoordInputMask` options apply only to vertex shaders with packed PC inputs. Both default to zero.

## Output and compatibility

`result.Program` is the Cg blob consumed by PS3 material shader assets. `result.Parameters` lists reflected constants and samplers, their resource indices, register counts, and dimensions. Callers supply matching material bindings, vertex declarations, textures, and render targets. When replacing an existing program, update bindings that depend on parameter order.

For vertex programs, `result.VertexCommands` reports the MW2 command-list reservation. Conversion rejects programs above the unmodified engine's 3072-byte SPU merger budget. The RSX backend also checks the 512-instruction and 32-temporary vertex limits after lowering. Unsupported bytecode instructions and bindings fail explicitly.

## Build and distribution

Normal builds use a precompiled shader library on Windows x64, macOS ARM64 and x64, and glibc Linux ARM64 and x64. MSBuild selects the target runtime or defaults to the SDK host, verifies the downloaded ZIP against [the pinned SHA-256 checksums](../NativeDependency.props), and caches its contents under `obj/native`. Build and publish outputs include the library, notices and licenses.

When changing MojoShader, cgcomp or the C interface, compile the local sources explicitly.

```sh
dotnet build tools/ShaderConvert/ShaderConvert.csproj -p:BuildNativeFromSource=true
```

Pass the same property when building Studio or MapConverter to use your changes. LAME still comes from its verified ZIP. Build the shader library on the target OS and, on Linux, the target architecture. Windows source builds require `clang` and `clang++` on PATH, the Windows SDK and C++ build tools. Other previously supported shader targets without a pinned archive still build from source. Setting `BuildNativeFromSource=false` explicitly requires prebuilt libraries.

### Publish a native update

1. Commit the native source or [LAME input](../MapConverter/Native/Lame.targets) changes and push a new tag matching `iw4-native-v*`. Use a new version for each release.
2. The [native workflow](../../.github/workflows/publish-native.yml) compiles the shaders, repackages the verified LAME binaries and corresponding sources, and publishes two ZIPs per runtime plus `SHA256SUMS`.
3. Review the release and update `_NativeRelease` and the matching hashes in [NativeDependency.props](../NativeDependency.props) together. Commit those pins to make the new version the default.
